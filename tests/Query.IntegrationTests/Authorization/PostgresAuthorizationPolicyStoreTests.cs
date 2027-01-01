using LowCodePlatform.Authorization.Contracts;
using LowCodePlatform.Query.IntegrationTests.Support;
using Xunit;

namespace LowCodePlatform.Query.IntegrationTests.Authorization;

public sealed class PostgresAuthorizationPolicyStoreTests : IAsyncLifetime
{
    private readonly AuthorizationTestDatabase _database = new();

    public Task InitializeAsync() => _database.InitializeAsync(GetType());

    public Task DisposeAsync() => _database.DisposeAsync();

    [PostgresFact]
    public async Task SavePolicy_ThenList_RoundTripsScopeFieldPoliciesAndFlags()
    {
        var applicationId = await _database.CreateApplicationAsync("sales_app");
        var departmentA = await _database.CreateDepartmentAsync("east_region", "华东大区");
        var departmentB = await _database.CreateDepartmentAsync("west_region", "华西大区");

        var policy = new EntityAccessPolicy(
            Id: Guid.NewGuid(),
            ApplicationId: applicationId,
            EntityCode: "sales_order",
            RoleCode: "sales_manager",
            Effect: AuthorizationContractConstants.EffectPermit,
            RecordScope: RecordScopeAst.Union(
            [
                RecordScopeAst.SpecificDepartments([departmentA, departmentB]),
                RecordScopeAst.ManagedDepartments()
            ]),
            FieldPolicies: new Dictionary<string, FieldPolicyRule>(StringComparer.Ordinal)
            {
                ["amount"] = new FieldPolicyRule(FieldPermissionLevel.Masked, "default"),
                ["phone"] = new FieldPolicyRule(FieldPermissionLevel.Masked, "phone"),
                ["secret_note"] = new FieldPolicyRule(FieldPermissionLevel.Hidden),
                ["remark"] = new FieldPolicyRule(FieldPermissionLevel.Read)
            },
            AllowAggregate: true,
            Priority: 50,
            IsActive: true);

        await _database.Policies.SavePolicyAsync(policy);

        var policies = await _database.Policies.ListPoliciesAsync(
            applicationId,
            "sales_order",
            ["sales_manager"]);

        var loaded = Assert.Single(policies);
        Assert.Equal(policy.Id, loaded.Id);
        Assert.Equal(applicationId, loaded.ApplicationId);
        Assert.Equal("sales_order", loaded.EntityCode);
        Assert.Equal("sales_manager", loaded.RoleCode);
        Assert.Equal(AuthorizationContractConstants.EffectPermit, loaded.Effect);
        Assert.True(loaded.AllowAggregate);
        Assert.Equal(50, loaded.Priority);
        Assert.True(loaded.IsActive);

        Assert.Equal(RecordScopeAst.KindUnion, loaded.RecordScope.Kind);
        Assert.NotNull(loaded.RecordScope.Children);
        Assert.Equal(2, loaded.RecordScope.Children!.Count);

        var specific = loaded.RecordScope.Children[0];
        Assert.Equal(RecordScopeAst.KindSpecificDepartments, specific.Kind);
        Assert.Equal(new[] { departmentA, departmentB }, specific.DepartmentIds);

        var managed = loaded.RecordScope.Children[1];
        Assert.Equal(RecordScopeAst.KindManagedDepartments, managed.Kind);

        Assert.Equal(4, loaded.FieldPolicies.Count);
        Assert.Equal(FieldPermissionLevel.Masked, loaded.FieldPolicies["amount"].Level);
        Assert.Equal("default", loaded.FieldPolicies["amount"].MaskStrategy);
        Assert.Equal(FieldPermissionLevel.Masked, loaded.FieldPolicies["phone"].Level);
        Assert.Equal("phone", loaded.FieldPolicies["phone"].MaskStrategy);
        Assert.Equal(FieldPermissionLevel.Hidden, loaded.FieldPolicies["secret_note"].Level);
        Assert.Null(loaded.FieldPolicies["secret_note"].MaskStrategy);
        Assert.Equal(FieldPermissionLevel.Read, loaded.FieldPolicies["remark"].Level);

        var rawScopeJson = await _database.GetPolicyRawJsonAsync(policy.Id, "record_scope_json");
        var rawFieldJson = await _database.GetPolicyRawJsonAsync(policy.Id, "field_policies_json");
        Assert.Contains("\"kind\"", rawScopeJson ?? string.Empty, StringComparison.Ordinal);
        Assert.Contains("\"level\"", rawFieldJson ?? string.Empty, StringComparison.Ordinal);
    }

    [PostgresFact]
    public async Task SavePolicy_Upsert_IsIdempotentAndUpdatesInPlace()
    {
        var applicationId = await _database.CreateApplicationAsync("upsert_app");
        var originalId = Guid.NewGuid();

        await _database.Policies.SavePolicyAsync(new EntityAccessPolicy(
            Id: originalId,
            ApplicationId: applicationId,
            EntityCode: "sales_order",
            RoleCode: "sales_rep",
            Effect: AuthorizationContractConstants.EffectPermit,
            RecordScope: RecordScopeAst.OwnedBySelf(),
            FieldPolicies: new Dictionary<string, FieldPolicyRule>(StringComparer.Ordinal)
            {
                ["amount"] = new FieldPolicyRule(FieldPermissionLevel.Read)
            },
            AllowAggregate: true,
            Priority: 100,
            IsActive: true));

        await _database.Policies.SavePolicyAsync(new EntityAccessPolicy(
            Id: Guid.NewGuid(),
            ApplicationId: applicationId,
            EntityCode: "sales_order",
            RoleCode: "sales_rep",
            Effect: AuthorizationContractConstants.EffectDeny,
            RecordScope: RecordScopeAst.None(),
            FieldPolicies: new Dictionary<string, FieldPolicyRule>(StringComparer.Ordinal),
            AllowAggregate: false,
            Priority: 10,
            IsActive: true));

        Assert.Equal(1, await _database.CountRowsAsync("access_policy"));

        var loaded = Assert.Single(await _database.Policies.ListPoliciesAsync(
            applicationId,
            "sales_order",
            ["sales_rep"]));

        Assert.Equal(originalId, loaded.Id);
        Assert.Equal(AuthorizationContractConstants.EffectDeny, loaded.Effect);
        Assert.Equal(RecordScopeAst.KindNone, loaded.RecordScope.Kind);
        Assert.Empty(loaded.FieldPolicies);
        Assert.False(loaded.AllowAggregate);
        Assert.Equal(10, loaded.Priority);
        Assert.True(loaded.IsActive);
    }

    [PostgresFact]
    public async Task ListPolicies_FiltersByApplicationEntityActiveAndRole_OrderedByPriority()
    {
        var applicationId = await _database.CreateApplicationAsync("filter_app");
        var otherApplicationId = await _database.CreateApplicationAsync("other_app");

        var repPolicyId = Guid.NewGuid();
        var managerPolicyId = Guid.NewGuid();
        var inactivePolicyId = Guid.NewGuid();

        await _database.Policies.SavePolicyAsync(CreatePolicy(
            repPolicyId, applicationId, "sales_order", "sales_rep", priority: 100));
        await _database.Policies.SavePolicyAsync(CreatePolicy(
            managerPolicyId, applicationId, "sales_order", "sales_manager", priority: 10));
        await _database.Policies.SavePolicyAsync(CreatePolicy(
            inactivePolicyId, applicationId, "sales_order", "auditor", priority: 1, isActive: false));
        await _database.Policies.SavePolicyAsync(CreatePolicy(
            Guid.NewGuid(), applicationId, "purchase_order", "sales_rep", priority: 5));
        await _database.Policies.SavePolicyAsync(CreatePolicy(
            Guid.NewGuid(), otherApplicationId, "sales_order", "sales_rep", priority: 5));

        var active = await _database.Policies.ListPoliciesAsync(
            applicationId,
            "sales_order",
            ["sales_rep", "sales_manager", "auditor"]);

        Assert.Equal(new[] { managerPolicyId, repPolicyId }, active.Select(static p => p.Id));

        Assert.Empty(await _database.Policies.ListPoliciesAsync(applicationId, "sales_order", ["auditor"]));
        Assert.Empty(await _database.Policies.ListPoliciesAsync(applicationId, "sales_order", []));
        Assert.Empty(await _database.Policies.ListPoliciesAsync(applicationId, "sales_order", ["unknown_role"]));
    }

    [PostgresFact]
    public async Task ListPolicies_TreatsInjectionPayloadsAsLiteralParameters()
    {
        var applicationId = await _database.CreateApplicationAsync("safe_app");
        var policyId = Guid.NewGuid();
        await _database.Policies.SavePolicyAsync(CreatePolicy(
            policyId, applicationId, "sales_order", "sales_rep"));

        Assert.Empty(await _database.Policies.ListPoliciesAsync(
            applicationId,
            "sales_order' OR '1'='1",
            ["sales_rep"]));

        Assert.Empty(await _database.Policies.ListPoliciesAsync(
            applicationId,
            "sales_order",
            ["sales_rep' OR '1'='1"]));

        Assert.Empty(await _database.Policies.ListPoliciesAsync(
            Guid.NewGuid(),
            "sales_order",
            ["sales_rep"]));

        Assert.Empty(await _database.Policies.ListPoliciesAsync(
            applicationId,
            "sales_order; DROP TABLE auth.access_policy; --",
            ["sales_rep"]));

        var loaded = Assert.Single(await _database.Policies.ListPoliciesAsync(
            applicationId,
            "sales_order",
            ["sales_rep"]));
        Assert.Equal(policyId, loaded.Id);
        Assert.Equal(1, await _database.CountRowsAsync("access_policy"));
    }

    [PostgresFact]
    public async Task GetPolicyRevisionAsync_TracksEntityPolicyInsertUpdateAndDirectSqlMutation()
    {
        var applicationId = await _database.CreateApplicationAsync("revision_app");
        var initial = await _database.Policies.GetPolicyRevisionAsync(applicationId);

        var policy = CreatePolicy(
            Guid.NewGuid(),
            applicationId,
            "sales_order",
            "sales_rep");
        await _database.Policies.SavePolicyAsync(policy);
        var afterInsert = await _database.Policies.GetPolicyRevisionAsync(applicationId);

        await _database.Policies.SavePolicyAsync(policy with { Priority = 90 });
        var afterUpsert = await _database.Policies.GetPolicyRevisionAsync(applicationId);

        await using (var connection = await _database.OpenConnectionAsync())
        await using (var command = new Npgsql.NpgsqlCommand(
            "UPDATE auth.access_policy SET priority = priority + 1 WHERE id = @id",
            connection))
        {
            command.Parameters.AddWithValue("id", policy.Id);
            Assert.Equal(1, await command.ExecuteNonQueryAsync());
        }

        var afterDirectSql = await _database.Policies.GetPolicyRevisionAsync(applicationId);

        Assert.True(afterInsert > initial);
        Assert.True(afterUpsert > afterInsert);
        Assert.True(afterDirectSql > afterUpsert);
        Assert.True(afterInsert >= 1);
    }

    private static EntityAccessPolicy CreatePolicy(
        Guid id,
        Guid applicationId,
        string entityCode,
        string roleCode,
        int priority = 100,
        bool isActive = true) =>
        new(
            Id: id,
            ApplicationId: applicationId,
            EntityCode: entityCode,
            RoleCode: roleCode,
            Effect: AuthorizationContractConstants.EffectPermit,
            RecordScope: RecordScopeAst.CreatedBySelf(),
            FieldPolicies: new Dictionary<string, FieldPolicyRule>(StringComparer.Ordinal),
            AllowAggregate: false,
            Priority: priority,
            IsActive: isActive);
}
