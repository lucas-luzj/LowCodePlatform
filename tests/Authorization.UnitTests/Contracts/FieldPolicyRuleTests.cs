using System.Text.Json;
using LowCodePlatform.Authorization.Application.Services;
using LowCodePlatform.Authorization.Contracts;
using Xunit;

namespace LowCodePlatform.Authorization.UnitTests.Contracts;

public sealed class FieldPolicyRuleTests
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.General);

    [Fact]
    public void FieldPolicyRule_SerializeAndDeserialize_RoundTripsUsages()
    {
        var rule = new FieldPolicyRule(
            FieldPermissionLevel.Read,
            "phone",
            ["read", "filter", "sort"]);

        var json = JsonSerializer.Serialize(rule, JsonOptions);

        Assert.Contains("\"usages\"", json, StringComparison.Ordinal);
        var loaded = JsonSerializer.Deserialize<FieldPolicyRule>(json, JsonOptions);
        Assert.NotNull(loaded);
        Assert.Equal(FieldPermissionLevel.Read, loaded!.Level);
        Assert.Equal("phone", loaded.MaskStrategy);
        Assert.Equal(["read", "filter", "sort"], loaded.Usages);
    }

    [Fact]
    public void FieldPolicyRule_Deserialize_LegacyJsonWithoutUsages_YieldsNull()
    {
        const string legacyJson = """{"level":"masked","mask_strategy":"phone"}""";

        var loaded = JsonSerializer.Deserialize<FieldPolicyRule>(legacyJson, JsonOptions);

        Assert.NotNull(loaded);
        Assert.Equal(FieldPermissionLevel.Masked, loaded!.Level);
        Assert.Equal("phone", loaded.MaskStrategy);
        Assert.Null(loaded.Usages);
    }

    [Fact]
    public void FieldPolicyRule_Serialize_WithoutUsages_OmitsUsagesProperty()
    {
        var json = JsonSerializer.Serialize(new FieldPolicyRule(FieldPermissionLevel.Read), JsonOptions);

        Assert.DoesNotContain("\"usages\"", json, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("read")]
    [InlineData("write")]
    [InlineData("filter")]
    [InlineData("sort")]
    [InlineData("aggregate")]
    [InlineData("export")]
    [InlineData("compute")]
    public void FieldPolicyValidation_AllDocumentedUsages_AreAccepted(string usage)
    {
        var policies = new Dictionary<string, FieldPolicyRule>(StringComparer.Ordinal)
        {
            ["amount"] = new(FieldPermissionLevel.Read, null, [usage])
        };

        FieldPolicyValidation.ValidateFieldPolicies(policies);
        Assert.True(FieldPolicyValidation.IsKnownUsage(usage));
    }

    [Theory]
    [InlineData("bogus")]
    [InlineData("READ")]
    [InlineData("")]
    [InlineData(" ")]
    public void FieldPolicyValidation_UnknownUsage_ThrowsPolicyInvalid(string usage)
    {
        var policies = new Dictionary<string, FieldPolicyRule>(StringComparer.Ordinal)
        {
            ["amount"] = new(FieldPermissionLevel.Read, null, [usage])
        };

        var exception = Assert.Throws<AuthorizationException>(
            () => FieldPolicyValidation.ValidateFieldPolicies(policies));
        Assert.Equal(AuthorizationErrorCodes.PolicyInvalid, exception.Code);
        Assert.Equal(422, exception.HttpStatusCode);
    }

    [Fact]
    public void FieldPolicyValidation_NullUsageEntry_ThrowsPolicyInvalid()
    {
        var policies = new Dictionary<string, FieldPolicyRule>(StringComparer.Ordinal)
        {
            ["amount"] = new(FieldPermissionLevel.Read, null, [null!])
        };

        var exception = Assert.Throws<AuthorizationException>(
            () => FieldPolicyValidation.ValidateFieldPolicies(policies));
        Assert.Equal(AuthorizationErrorCodes.PolicyInvalid, exception.Code);
    }

    [Fact]
    public async Task InMemoryStore_SavePolicy_UnknownUsage_ThrowsPolicyInvalid()
    {
        var store = new InMemoryAuthorizationPolicyStore();
        var policy = CreatePolicy(new Dictionary<string, FieldPolicyRule>(StringComparer.Ordinal)
        {
            ["amount"] = new(FieldPermissionLevel.Read, null, ["read", "unknown_usage"])
        });

        var exception = await Assert.ThrowsAsync<AuthorizationException>(
            () => store.SavePolicyAsync(policy));
        Assert.Equal(AuthorizationErrorCodes.PolicyInvalid, exception.Code);
    }

    [Fact]
    public async Task InMemoryStore_SavePolicy_WithUsages_RoundTrips()
    {
        var store = new InMemoryAuthorizationPolicyStore();
        var policy = CreatePolicy(new Dictionary<string, FieldPolicyRule>(StringComparer.Ordinal)
        {
            ["amount"] = new(FieldPermissionLevel.Read, null, ["read", "filter"])
        });
        await store.SavePolicyAsync(policy);

        var loaded = Assert.Single(await store.ListPoliciesAsync(
            policy.ApplicationId,
            policy.EntityCode,
            [policy.RoleCode]));

        Assert.Equal(["read", "filter"], loaded.FieldPolicies["amount"].Usages);
    }

    private static EntityAccessPolicy CreatePolicy(IReadOnlyDictionary<string, FieldPolicyRule> fieldPolicies) =>
        new(
            Id: Guid.NewGuid(),
            ApplicationId: Guid.NewGuid(),
            EntityCode: "order",
            RoleCode: "sales",
            Effect: AuthorizationContractConstants.EffectPermit,
            RecordScope: RecordScopeAst.All(),
            FieldPolicies: fieldPolicies,
            AllowAggregate: false,
            Priority: 100,
            IsActive: true);
}
