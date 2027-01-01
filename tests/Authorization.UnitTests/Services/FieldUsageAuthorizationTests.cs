using LowCodePlatform.Authorization.Application.Abstractions;
using LowCodePlatform.Authorization.Application.Services;
using LowCodePlatform.Authorization.Contracts;
using Xunit;

namespace LowCodePlatform.Authorization.UnitTests.Services;

public sealed class FieldUsageAuthorizationTests
{
    private static readonly Guid AppId = Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa");
    private static readonly Guid PrincipalId = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid RecordId = Guid.Parse("dddddddd-dddd-dddd-dddd-dddddddddddd");

    [Fact]
    public async Task Pdp_LegacyRulesWithoutUsages_KeepNullUsages()
    {
        var pdp = new DefaultAuthorizationPdp(new FakePolicyStore(
        [
            CreatePolicy("sales", new Dictionary<string, FieldPolicyRule>(StringComparer.Ordinal)
            {
                ["amount"] = new(FieldPermissionLevel.Read)
            })
        ]));

        var decision = await pdp.EvaluateAsync(CreateRequest(["sales"]));

        Assert.Equal(AuthorizationDecisionType.Permit, decision.Decision);
        Assert.Null(decision.FieldPolicies["amount"].Usages);
    }

    [Fact]
    public async Task Pdp_SinglePolicy_UsagesArePreserved()
    {
        var pdp = new DefaultAuthorizationPdp(new FakePolicyStore(
        [
            CreatePolicy("sales", new Dictionary<string, FieldPolicyRule>(StringComparer.Ordinal)
            {
                ["amount"] = new(FieldPermissionLevel.Read, null, ["read", "filter"])
            })
        ]));

        var decision = await pdp.EvaluateAsync(CreateRequest(["sales"]));

        Assert.Equal(["read", "filter"], decision.FieldPolicies["amount"].Usages);
    }

    [Fact]
    public async Task Pdp_MultiplePermitRoles_UsageWhitelistsAreIntersected()
    {
        var pdp = new DefaultAuthorizationPdp(new FakePolicyStore(
        [
            CreatePolicy("sales", new Dictionary<string, FieldPolicyRule>(StringComparer.Ordinal)
            {
                ["amount"] = new(FieldPermissionLevel.Read, null, ["read", "filter", "sort"])
            }),
            CreatePolicy("manager", new Dictionary<string, FieldPolicyRule>(StringComparer.Ordinal)
            {
                ["amount"] = new(FieldPermissionLevel.Read, null, ["read", "sort"])
            })
        ]));

        var decision = await pdp.EvaluateAsync(CreateRequest(["sales", "manager"]));

        Assert.Equal(FieldPermissionLevel.Read, decision.FieldPolicies["amount"].Level);
        Assert.Equal(["read", "sort"], decision.FieldPolicies["amount"].Usages);
    }

    [Fact]
    public async Task Pdp_NullUsagesRuleDoesNotRestrictAnotherRoleWhitelist()
    {
        var pdp = new DefaultAuthorizationPdp(new FakePolicyStore(
        [
            CreatePolicy("sales", new Dictionary<string, FieldPolicyRule>(StringComparer.Ordinal)
            {
                ["amount"] = new(FieldPermissionLevel.Read, null, ["read"])
            }),
            CreatePolicy("manager", new Dictionary<string, FieldPolicyRule>(StringComparer.Ordinal)
            {
                ["amount"] = new(FieldPermissionLevel.Read)
            })
        ]));

        var decision = await pdp.EvaluateAsync(CreateRequest(["sales", "manager"]));

        Assert.Equal(["read"], decision.FieldPolicies["amount"].Usages);
    }

    [Fact]
    public async Task Pdp_WriteOnlyRule_UsagesArePreserved()
    {
        var pdp = new DefaultAuthorizationPdp(new FakePolicyStore(
        [
            CreatePolicy("sales", new Dictionary<string, FieldPolicyRule>(StringComparer.Ordinal)
            {
                ["phone"] = new(FieldPermissionLevel.WriteOnly, null, ["read"])
            })
        ]));

        var decision = await pdp.EvaluateAsync(CreateRequest(["sales"]));

        Assert.Equal(FieldPermissionLevel.WriteOnly, decision.FieldPolicies["phone"].Level);
        Assert.Equal(["read"], decision.FieldPolicies["phone"].Usages);
    }

    [Fact]
    public async Task Pdp_InvalidUsageFromStore_FailsClosedIndeterminate()
    {
        var pdp = new DefaultAuthorizationPdp(new FakePolicyStore(
        [
            CreatePolicy("sales", new Dictionary<string, FieldPolicyRule>(StringComparer.Ordinal)
            {
                ["amount"] = new(FieldPermissionLevel.Read, null, ["not_a_usage"])
            })
        ]));

        var decision = await pdp.EvaluateAsync(CreateRequest(["sales"]));

        Assert.Equal(AuthorizationDecisionType.Indeterminate, decision.Decision);
        Assert.False(decision.IsPermitted);
    }

    [Theory]
    [InlineData(FieldPermissionLevel.Edit, "read")]
    [InlineData(FieldPermissionLevel.Edit, "filter")]
    [InlineData(FieldPermissionLevel.WriteOnly, "read")]
    [InlineData(FieldPermissionLevel.Edit, "read,filter,sort")]
    public void RecordEvaluator_UsageWhitelistWithoutWrite_DeniesWrite(
        FieldPermissionLevel level,
        string usagesCsv)
    {
        var usages = usagesCsv.Split(',');
        var result = EvaluateWrite(new FieldPolicyRule(level, null, usages), "amount");

        Assert.False(result.Allowed);
        Assert.Equal(DefaultRecordAuthorizationEvaluator.FieldForbiddenCode, result.DenyCode);
        Assert.Equal(["amount"], result.DeniedFields);
    }

    [Theory]
    [InlineData(FieldPermissionLevel.Edit, "write")]
    [InlineData(FieldPermissionLevel.Edit, "read,write")]
    [InlineData(FieldPermissionLevel.WriteOnly, "write")]
    public void RecordEvaluator_UsageWhitelistWithWrite_AllowsWrite(
        FieldPermissionLevel level,
        string usagesCsv)
    {
        var usages = usagesCsv.Split(',');
        var result = EvaluateWrite(new FieldPolicyRule(level, null, usages), "amount");

        Assert.True(result.Allowed);
        Assert.Null(result.DenyCode);
        Assert.Empty(result.DeniedFields);
    }

    [Fact]
    public void RecordEvaluator_LegacyRuleWithoutUsages_AllowsEditWrite()
    {
        var result = EvaluateWrite(new FieldPolicyRule(FieldPermissionLevel.Edit), "amount");

        Assert.True(result.Allowed);
    }

    [Fact]
    public void RecordEvaluator_ReadLevelWithWriteUsage_StillDeniesByLevel()
    {
        var result = EvaluateWrite(new FieldPolicyRule(FieldPermissionLevel.Read, null, ["write"]), "amount");

        Assert.False(result.Allowed);
        Assert.Equal(DefaultRecordAuthorizationEvaluator.FieldForbiddenCode, result.DenyCode);
    }

    private static RecordAuthorizationResult EvaluateWrite(FieldPolicyRule rule, string field)
    {
        var evaluator = new DefaultRecordAuthorizationEvaluator();
        var decision = new AuthorizationDecision(
            AuthorizationDecisionType.Permit,
            RecordScopeAst.All(),
            new Dictionary<string, FieldPolicyRule>(StringComparer.Ordinal) { [field] = rule },
            AllowAggregate: false,
            ReasonCodes: [AuthorizationContractConstants.EffectPermit],
            MatchedPolicyIds: []);
        var principal = new PrincipalContext(
            PrincipalId,
            "alice",
            "Alice",
            ActiveDepartmentId: null,
            RoleCodes: ["sales"],
            ManagedDepartmentIds: [],
            IsActive: true);
        return evaluator.Evaluate(new RecordAuthorizationContext(
            principal,
            decision,
            new RecordAuthorizationResource(RecordId, null, PrincipalId, PrincipalId),
            [field]));
    }

    private static AuthorizationRequest CreateRequest(IReadOnlyList<string> roles) =>
        new(
            new PrincipalContext(
                PrincipalId,
                "alice",
                "Alice",
                ActiveDepartmentId: null,
                RoleCodes: roles,
                ManagedDepartmentIds: [],
                IsActive: true),
            AppId,
            "sales",
            "order",
            "read");

    private static EntityAccessPolicy CreatePolicy(
        string roleCode,
        IReadOnlyDictionary<string, FieldPolicyRule> fieldPolicies) =>
        new(
            Id: Guid.NewGuid(),
            ApplicationId: AppId,
            EntityCode: "order",
            RoleCode: roleCode,
            Effect: AuthorizationContractConstants.EffectPermit,
            RecordScope: RecordScopeAst.All(),
            FieldPolicies: fieldPolicies,
            AllowAggregate: false,
            Priority: 100,
            IsActive: true);

    private sealed class FakePolicyStore : IAuthorizationPolicyStore
    {
        private readonly IReadOnlyList<EntityAccessPolicy> _policies;

        public FakePolicyStore(IReadOnlyList<EntityAccessPolicy> policies)
        {
            _policies = policies;
        }

        public Task<long> GetPolicyRevisionAsync(
            Guid applicationId,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(1L);

        public Task<IReadOnlyList<EntityAccessPolicy>> ListPoliciesAsync(
            Guid applicationId,
            string entityCode,
            IReadOnlyCollection<string> roleCodes,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(_policies);

        public Task SavePolicyAsync(EntityAccessPolicy policy, CancellationToken cancellationToken = default) =>
            Task.CompletedTask;
    }
}
