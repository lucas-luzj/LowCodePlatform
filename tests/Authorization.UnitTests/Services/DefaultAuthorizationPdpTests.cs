using LowCodePlatform.Authorization.Application.Abstractions;
using LowCodePlatform.Authorization.Application.Services;
using LowCodePlatform.Authorization.Contracts;
using Xunit;

namespace LowCodePlatform.Authorization.UnitTests.Services;

public sealed class DefaultAuthorizationPdpTests
{
    private static readonly Guid AppId = Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa");
    private static readonly Guid DeptA = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid DeptB = Guid.Parse("22222222-2222-2222-2222-222222222222");

    [Fact]
    public async Task EvaluateAsync_NullRequest_ThrowsArgumentNullException()
    {
        var pdp = CreatePdp([]);

        await Assert.ThrowsAsync<ArgumentNullException>(() => pdp.EvaluateAsync(null!));
    }

    [Fact]
    public async Task EvaluateAsync_InactivePrincipal_DeniesWithoutQueryingStore()
    {
        var store = new FakePolicyStore([CreatePolicy("sales", "permit")]);
        var pdp = new DefaultAuthorizationPdp(store);

        var decision = await pdp.EvaluateAsync(CreateRequest(principal: CreatePrincipal(isActive: false)));

        Assert.Equal(AuthorizationDecisionType.Deny, decision.Decision);
        Assert.Equal(AuthorizationErrorCodes.Forbidden, Assert.Single(decision.ReasonCodes));
        Assert.Equal(0, store.ListCallCount);
    }

    [Fact]
    public async Task EvaluateAsync_PrincipalWithoutRoles_DeniesWithoutQueryingStore()
    {
        var store = new FakePolicyStore([CreatePolicy("sales", "permit")]);
        var pdp = new DefaultAuthorizationPdp(store);

        var decision = await pdp.EvaluateAsync(CreateRequest(principal: CreatePrincipal(roleCodes: [])));

        Assert.Equal(AuthorizationDecisionType.Deny, decision.Decision);
        Assert.Equal(AuthorizationErrorCodes.Forbidden, Assert.Single(decision.ReasonCodes));
        Assert.Equal(0, store.ListCallCount);
    }

    [Fact]
    public async Task EvaluateAsync_NoMatchingPolicies_DefaultDeny()
    {
        var pdp = CreatePdp([]);

        var decision = await pdp.EvaluateAsync(CreateRequest());

        Assert.Equal(AuthorizationDecisionType.Deny, decision.Decision);
        Assert.Equal(AuthorizationErrorCodes.Forbidden, Assert.Single(decision.ReasonCodes));
        Assert.Equal(RecordScopeAst.KindNone, decision.RecordScope.Kind);
        Assert.Empty(decision.FieldPolicies);
        Assert.Empty(decision.MatchedPolicyIds);
    }

    [Fact]
    public async Task EvaluateAsync_PoliciesForOtherApplicationOrEntityAreIgnored()
    {
        var policies = new[]
        {
            CreatePolicy("sales", "permit", applicationId: Guid.NewGuid()),
            CreatePolicy("sales", "permit", entityCode: "customer"),
            CreatePolicy("manager", "permit"),
            CreatePolicy("sales", "permit", isActive: false)
        };
        var pdp = CreatePdp(policies);

        var decision = await pdp.EvaluateAsync(CreateRequest());

        Assert.Equal(AuthorizationDecisionType.Deny, decision.Decision);
    }

    [Fact]
    public async Task EvaluateAsync_SinglePermitPolicy_ReturnsPermitWithScopeFieldsAndMatchedId()
    {
        var policy = CreatePolicy(
            "sales",
            "permit",
            scope: RecordScopeAst.OwnedBySelf(),
            fieldPolicies: new Dictionary<string, FieldPolicyRule>
            {
                ["phone"] = new(FieldPermissionLevel.Masked, "phone"),
                ["amount"] = new(FieldPermissionLevel.Read)
            });
        var pdp = CreatePdp([policy]);

        var decision = await pdp.EvaluateAsync(CreateRequest());

        Assert.Equal(AuthorizationDecisionType.Permit, decision.Decision);
        Assert.True(decision.IsPermitted);
        Assert.Equal(RecordScopeAst.KindOwnedBySelf, decision.RecordScope.Kind);
        Assert.Equal(policy.Id, Assert.Single(decision.MatchedPolicyIds));
        Assert.False(decision.AllowAggregate);
        Assert.Equal([AuthorizationContractConstants.EffectPermit], decision.ReasonCodes);
        Assert.Equal(FieldPermissionLevel.Masked, decision.FieldPolicies["phone"].Level);
        Assert.Equal("phone", decision.FieldPolicies["phone"].MaskStrategy);
        Assert.Equal(FieldPermissionLevel.Read, decision.FieldPolicies["amount"].Level);
    }

    [Fact]
    public async Task EvaluateAsync_DenyPolicyOverridesPermitPolicy()
    {
        var permit = CreatePolicy("sales", "permit");
        var deny = CreatePolicy("sales", "deny");
        var pdp = CreatePdp([permit, deny]);

        var decision = await pdp.EvaluateAsync(CreateRequest());

        Assert.Equal(AuthorizationDecisionType.Deny, decision.Decision);
        Assert.Equal(AuthorizationErrorCodes.Forbidden, Assert.Single(decision.ReasonCodes));
        Assert.Equal(deny.Id, Assert.Single(decision.MatchedPolicyIds));
    }

    [Fact]
    public async Task EvaluateAsync_DenyOnAnotherRoleOverridesPermitEvenWithLowerPriority()
    {
        var permit = CreatePolicy("sales", "permit", priority: 1000);
        var deny = CreatePolicy("auditor", "deny", priority: 1);
        var pdp = CreatePdp([permit, deny]);

        var decision = await pdp.EvaluateAsync(CreateRequest(principal: CreatePrincipal(roleCodes: ["sales", "auditor"])));

        Assert.Equal(AuthorizationDecisionType.Deny, decision.Decision);
        Assert.Equal(deny.Id, Assert.Single(decision.MatchedPolicyIds));
    }

    [Fact]
    public async Task EvaluateAsync_StoreThrows_ReturnsIndeterminate()
    {
        var store = new FakePolicyStore([]) { ThrowOnList = true };
        var pdp = new DefaultAuthorizationPdp(store);

        var decision = await pdp.EvaluateAsync(CreateRequest());

        Assert.Equal(AuthorizationDecisionType.Indeterminate, decision.Decision);
        Assert.False(decision.IsPermitted);
        Assert.Equal(AuthorizationErrorCodes.Indeterminate, Assert.Single(decision.ReasonCodes));
    }

    [Fact]
    public async Task EvaluateAsync_CanceledStoreCall_PropagatesCancellation()
    {
        var store = new FakePolicyStore([]) { ThrowOnList = true, ThrowCancellation = true };
        var pdp = new DefaultAuthorizationPdp(store);
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => pdp.EvaluateAsync(CreateRequest(), cts.Token));
    }

    [Theory]
    [InlineData("bogus")]
    [InlineData("")]
    public async Task EvaluateAsync_InvalidRecordScopeKind_ReturnsIndeterminate(string kind)
    {
        var policy = CreatePolicy("sales", "permit", scope: new RecordScopeAst(kind));
        var pdp = CreatePdp([policy]);

        var decision = await pdp.EvaluateAsync(CreateRequest());

        Assert.Equal(AuthorizationDecisionType.Indeterminate, decision.Decision);
        Assert.Equal(AuthorizationErrorCodes.Indeterminate, Assert.Single(decision.ReasonCodes));
    }

    [Fact]
    public async Task EvaluateAsync_EmptyUnionScope_ReturnsIndeterminate()
    {
        var policy = CreatePolicy("sales", "permit", scope: new RecordScopeAst(RecordScopeAst.KindUnion, Children: []));
        var pdp = CreatePdp([policy]);

        var decision = await pdp.EvaluateAsync(CreateRequest());

        Assert.Equal(AuthorizationDecisionType.Indeterminate, decision.Decision);
    }

    [Fact]
    public async Task EvaluateAsync_DenyPolicyWithInvalidScope_ReturnsIndeterminateNotPermit()
    {
        var permit = CreatePolicy("sales", "permit");
        var deny = CreatePolicy("sales", "deny", scope: new RecordScopeAst("bogus"));
        var pdp = CreatePdp([permit, deny]);

        var decision = await pdp.EvaluateAsync(CreateRequest());

        Assert.Equal(AuthorizationDecisionType.Indeterminate, decision.Decision);
    }

    [Fact]
    public async Task EvaluateAsync_UnknownEffect_ReturnsIndeterminate()
    {
        var policy = CreatePolicy("sales", "allow");
        var pdp = CreatePdp([policy]);

        var decision = await pdp.EvaluateAsync(CreateRequest());

        Assert.Equal(AuthorizationDecisionType.Indeterminate, decision.Decision);
    }

    [Fact]
    public async Task EvaluateAsync_UndefinedFieldPermissionLevel_ReturnsIndeterminate()
    {
        var policy = CreatePolicy(
            "sales",
            "permit",
            fieldPolicies: new Dictionary<string, FieldPolicyRule>
            {
                ["phone"] = new((FieldPermissionLevel)99)
            });
        var pdp = CreatePdp([policy]);

        var decision = await pdp.EvaluateAsync(CreateRequest());

        Assert.Equal(AuthorizationDecisionType.Indeterminate, decision.Decision);
    }

    [Fact]
    public async Task EvaluateAsync_MultiplePermitRoles_UnionsRecordScopes()
    {
        var sales = CreatePolicy("sales", "permit", scope: RecordScopeAst.OwnedBySelf());
        var manager = CreatePolicy("manager", "permit", scope: RecordScopeAst.ManagedDepartments());
        var pdp = CreatePdp([sales, manager]);

        var decision = await pdp.EvaluateAsync(CreateRequest(principal: CreatePrincipal(roleCodes: ["sales", "manager"])));

        Assert.Equal(AuthorizationDecisionType.Permit, decision.Decision);
        Assert.Equal(RecordScopeAst.KindUnion, decision.RecordScope.Kind);
        Assert.NotNull(decision.RecordScope.Children);
        // Policy ids are random Guids, so permit merge order is deterministic per run but not fixed;
        // assert the union content independent of child order.
        Assert.Equal(
            new[] { RecordScopeAst.KindOwnedBySelf, RecordScopeAst.KindManagedDepartments }
                .OrderBy(kind => kind, StringComparer.Ordinal),
            decision.RecordScope.Children!.Select(child => child.Kind).OrderBy(kind => kind, StringComparer.Ordinal));
        Assert.Equal(2, decision.MatchedPolicyIds.Count);
    }

    [Fact]
    public async Task EvaluateAsync_MultiplePermitRoles_AnyAllScopeSimplifiesToAll()
    {
        var sales = CreatePolicy("sales", "permit", scope: RecordScopeAst.OwnedBySelf());
        var admin = CreatePolicy("admin", "permit", scope: RecordScopeAst.All());
        var pdp = CreatePdp([sales, admin]);

        var decision = await pdp.EvaluateAsync(CreateRequest(principal: CreatePrincipal(roleCodes: ["sales", "admin"])));

        Assert.Equal(AuthorizationDecisionType.Permit, decision.Decision);
        Assert.Equal(RecordScopeAst.KindAll, decision.RecordScope.Kind);
    }

    [Fact]
    public async Task EvaluateAsync_FieldPolicies_HiddenCannotBeElevatedByAnotherRole()
    {
        var sales = CreatePolicy(
            "sales",
            "permit",
            fieldPolicies: new Dictionary<string, FieldPolicyRule>
            {
                ["cost"] = new(FieldPermissionLevel.Hidden)
            });
        var manager = CreatePolicy(
            "manager",
            "permit",
            fieldPolicies: new Dictionary<string, FieldPolicyRule>
            {
                ["cost"] = new(FieldPermissionLevel.Edit)
            });
        var pdp = CreatePdp([sales, manager]);

        var decision = await pdp.EvaluateAsync(CreateRequest(principal: CreatePrincipal(roleCodes: ["sales", "manager"])));

        Assert.Equal(AuthorizationDecisionType.Permit, decision.Decision);
        Assert.Equal(FieldPermissionLevel.Hidden, decision.FieldPolicies["cost"].Level);
    }

    [Fact]
    public async Task EvaluateAsync_FieldPolicies_WriteOnlyCannotBeElevatedByAnotherRole()
    {
        var sales = CreatePolicy(
            "sales",
            "permit",
            fieldPolicies: new Dictionary<string, FieldPolicyRule>
            {
                ["phone"] = new(FieldPermissionLevel.WriteOnly)
            });
        var manager = CreatePolicy(
            "manager",
            "permit",
            fieldPolicies: new Dictionary<string, FieldPolicyRule>
            {
                ["phone"] = new(FieldPermissionLevel.Read)
            });
        var pdp = CreatePdp([sales, manager]);

        var decision = await pdp.EvaluateAsync(CreateRequest(principal: CreatePrincipal(roleCodes: ["sales", "manager"])));

        Assert.Equal(FieldPermissionLevel.WriteOnly, decision.FieldPolicies["phone"].Level);
    }

    [Fact]
    public async Task EvaluateAsync_FieldPolicies_HiddenWinsOverWriteOnly()
    {
        var sales = CreatePolicy(
            "sales",
            "permit",
            fieldPolicies: new Dictionary<string, FieldPolicyRule>
            {
                ["phone"] = new(FieldPermissionLevel.WriteOnly)
            });
        var manager = CreatePolicy(
            "manager",
            "permit",
            fieldPolicies: new Dictionary<string, FieldPolicyRule>
            {
                ["phone"] = new(FieldPermissionLevel.Hidden)
            });
        var pdp = CreatePdp([sales, manager]);

        var decision = await pdp.EvaluateAsync(CreateRequest(principal: CreatePrincipal(roleCodes: ["sales", "manager"])));

        Assert.Equal(FieldPermissionLevel.Hidden, decision.FieldPolicies["phone"].Level);
    }

    [Theory]
    [InlineData(FieldPermissionLevel.Masked, FieldPermissionLevel.Read, FieldPermissionLevel.Read)]
    [InlineData(FieldPermissionLevel.Read, FieldPermissionLevel.Masked, FieldPermissionLevel.Read)]
    [InlineData(FieldPermissionLevel.Masked, FieldPermissionLevel.Edit, FieldPermissionLevel.Edit)]
    [InlineData(FieldPermissionLevel.Read, FieldPermissionLevel.Edit, FieldPermissionLevel.Edit)]
    [InlineData(FieldPermissionLevel.Masked, FieldPermissionLevel.Masked, FieldPermissionLevel.Masked)]
    [InlineData(FieldPermissionLevel.Read, FieldPermissionLevel.Read, FieldPermissionLevel.Read)]
    public async Task EvaluateAsync_FieldPolicies_NoConflict_TakesHigherReadLevel(
        FieldPermissionLevel first,
        FieldPermissionLevel second,
        FieldPermissionLevel expected)
    {
        var sales = CreatePolicy(
            "sales",
            "permit",
            fieldPolicies: new Dictionary<string, FieldPolicyRule> { ["amount"] = new(first) });
        var manager = CreatePolicy(
            "manager",
            "permit",
            fieldPolicies: new Dictionary<string, FieldPolicyRule> { ["amount"] = new(second) });
        var pdp = CreatePdp([sales, manager]);

        var decision = await pdp.EvaluateAsync(CreateRequest(principal: CreatePrincipal(roleCodes: ["sales", "manager"])));

        Assert.Equal(expected, decision.FieldPolicies["amount"].Level);
    }

    [Fact]
    public async Task EvaluateAsync_FieldPolicies_UnlistedFieldsRemainAbsentAndListedFieldsAreMerged()
    {
        var sales = CreatePolicy(
            "sales",
            "permit",
            fieldPolicies: new Dictionary<string, FieldPolicyRule>
            {
                ["phone"] = new(FieldPermissionLevel.Masked, "phone")
            });
        var manager = CreatePolicy(
            "manager",
            "permit",
            fieldPolicies: new Dictionary<string, FieldPolicyRule>
            {
                ["amount"] = new(FieldPermissionLevel.Read)
            });
        var pdp = CreatePdp([sales, manager]);

        var decision = await pdp.EvaluateAsync(CreateRequest(principal: CreatePrincipal(roleCodes: ["sales", "manager"])));

        Assert.Equal(2, decision.FieldPolicies.Count);
        Assert.Equal(FieldPermissionLevel.Masked, decision.FieldPolicies["phone"].Level);
        Assert.Equal("phone", decision.FieldPolicies["phone"].MaskStrategy);
        Assert.Equal(FieldPermissionLevel.Read, decision.FieldPolicies["amount"].Level);
        Assert.False(decision.FieldPolicies.ContainsKey("secret"));
    }

    [Fact]
    public async Task EvaluateAsync_FieldPolicies_SameMaskedLevel_PrefersRuleWithMaskStrategy()
    {
        var sales = CreatePolicy(
            "sales",
            "permit",
            priority: 200,
            fieldPolicies: new Dictionary<string, FieldPolicyRule>
            {
                ["phone"] = new(FieldPermissionLevel.Masked)
            });
        var manager = CreatePolicy(
            "manager",
            "permit",
            priority: 100,
            fieldPolicies: new Dictionary<string, FieldPolicyRule>
            {
                ["phone"] = new(FieldPermissionLevel.Masked, "phone")
            });
        var pdp = CreatePdp([sales, manager]);

        var decision = await pdp.EvaluateAsync(CreateRequest(principal: CreatePrincipal(roleCodes: ["sales", "manager"])));

        Assert.Equal(FieldPermissionLevel.Masked, decision.FieldPolicies["phone"].Level);
        Assert.Equal("phone", decision.FieldPolicies["phone"].MaskStrategy);
    }

    [Fact]
    public async Task EvaluateAsync_AggregateRequiredAndNoPermitAllows_ReturnsAggregateForbidden()
    {
        var sales = CreatePolicy("sales", "permit", allowAggregate: false);
        var pdp = CreatePdp([sales]);

        var decision = await pdp.EvaluateAsync(CreateRequest(requireAggregate: true));

        Assert.Equal(AuthorizationDecisionType.Deny, decision.Decision);
        Assert.Equal(AuthorizationErrorCodes.AggregateForbidden, Assert.Single(decision.ReasonCodes));
        Assert.False(decision.AllowAggregate);
        Assert.Equal(sales.Id, Assert.Single(decision.MatchedPolicyIds));
    }

    [Fact]
    public async Task EvaluateAsync_AggregateRequiredAndAnyPermitAllows_ReturnsPermit()
    {
        var sales = CreatePolicy("sales", "permit", allowAggregate: false);
        var manager = CreatePolicy("manager", "permit", allowAggregate: true);
        var pdp = CreatePdp([sales, manager]);

        var decision = await pdp.EvaluateAsync(
            CreateRequest(principal: CreatePrincipal(roleCodes: ["sales", "manager"]), requireAggregate: true));

        Assert.Equal(AuthorizationDecisionType.Permit, decision.Decision);
        Assert.True(decision.AllowAggregate);
    }

    [Fact]
    public async Task EvaluateAsync_AggregateNotRequired_StillReportsAllowAggregateFromAnyPermit()
    {
        var sales = CreatePolicy("sales", "permit", allowAggregate: false);
        var manager = CreatePolicy("manager", "permit", allowAggregate: true);
        var pdp = CreatePdp([sales, manager]);

        var decision = await pdp.EvaluateAsync(
            CreateRequest(principal: CreatePrincipal(roleCodes: ["sales", "manager"])));

        Assert.Equal(AuthorizationDecisionType.Permit, decision.Decision);
        Assert.True(decision.AllowAggregate);
    }

    [Fact]
    public async Task EvaluateAsync_DenyPolicyWithAllowAggregate_StillDenies()
    {
        var deny = CreatePolicy("sales", "deny", allowAggregate: true);
        var pdp = CreatePdp([deny]);

        var decision = await pdp.EvaluateAsync(CreateRequest(requireAggregate: true));

        Assert.Equal(AuthorizationDecisionType.Deny, decision.Decision);
        Assert.Equal(AuthorizationErrorCodes.Forbidden, Assert.Single(decision.ReasonCodes));
    }

    [Fact]
    public async Task EvaluateAsync_RequestRoleCodesAreMatchedCaseInsensitively()
    {
        var policy = CreatePolicy("SalesRep", "permit");
        var pdp = CreatePdp([policy]);

        var decision = await pdp.EvaluateAsync(CreateRequest(principal: CreatePrincipal(roleCodes: ["salesrep"])));

        Assert.Equal(AuthorizationDecisionType.Permit, decision.Decision);
    }

    [Fact]
    public async Task EvaluateAsync_WithInMemoryStoreAndDirectory_EndToEndPermit()
    {
        var store = new InMemoryAuthorizationPolicyStore();
        var directory = new InMemoryPrincipalDirectory();
        var policy = CreatePolicy(
            "sales",
            "permit",
            scope: RecordScopeAst.OwnedBySelf(),
            fieldPolicies: new Dictionary<string, FieldPolicyRule>
            {
                ["phone"] = new(FieldPermissionLevel.Masked, "phone")
            });
        await store.SavePolicyAsync(policy);
        directory.Register(CreatePrincipal(), "api-key-hash");

        var principal = await directory.FindByApiKeyHashAsync("api-key-hash");
        var pdp = new DefaultAuthorizationPdp(store);

        var decision = await pdp.EvaluateAsync(CreateRequest(principal: principal!));

        Assert.Equal(AuthorizationDecisionType.Permit, decision.Decision);
        Assert.Equal(RecordScopeAst.KindOwnedBySelf, decision.RecordScope.Kind);
        Assert.Equal(FieldPermissionLevel.Masked, decision.FieldPolicies["phone"].Level);
        Assert.Equal(policy.Id, Assert.Single(decision.MatchedPolicyIds));
    }

    private static DefaultAuthorizationPdp CreatePdp(IReadOnlyList<EntityAccessPolicy> policies) =>
        new(new FakePolicyStore(policies));

    private static AuthorizationRequest CreateRequest(
        PrincipalContext? principal = null,
        bool requireAggregate = false) =>
        new(
            principal ?? CreatePrincipal(),
            AppId,
            "sales",
            "order",
            "read",
            requireAggregate);

    private static PrincipalContext CreatePrincipal(
        IReadOnlyList<string>? roleCodes = null,
        bool isActive = true) =>
        new(
            Guid.Parse("99999999-9999-9999-9999-999999999999"),
            "alice",
            "Alice",
            DeptA,
            roleCodes ?? ["sales"],
            [DeptB],
            isActive);

    private static EntityAccessPolicy CreatePolicy(
        string roleCode,
        string effect,
        Guid? applicationId = null,
        string entityCode = "order",
        RecordScopeAst? scope = null,
        IReadOnlyDictionary<string, FieldPolicyRule>? fieldPolicies = null,
        bool allowAggregate = false,
        int priority = 100,
        bool isActive = true) =>
        new(
            Guid.NewGuid(),
            applicationId ?? AppId,
            entityCode,
            roleCode,
            effect,
            scope ?? RecordScopeAst.OwnedBySelf(),
            fieldPolicies ?? new Dictionary<string, FieldPolicyRule>(StringComparer.Ordinal),
            allowAggregate,
            priority,
            isActive);

    private sealed class FakePolicyStore : IAuthorizationPolicyStore
    {
        private readonly IReadOnlyList<EntityAccessPolicy> _policies;

        public FakePolicyStore(IReadOnlyList<EntityAccessPolicy> policies)
        {
            _policies = policies;
        }

        public bool ThrowOnList { get; init; }
        public bool ThrowCancellation { get; init; }
        public int ListCallCount { get; private set; }

        public Task<long> GetPolicyRevisionAsync(
            Guid applicationId,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(1L);

        public Task<IReadOnlyList<EntityAccessPolicy>> ListPoliciesAsync(
            Guid applicationId,
            string entityCode,
            IReadOnlyCollection<string> roleCodes,
            CancellationToken cancellationToken = default)
        {
            ListCallCount++;
            if (ThrowOnList)
            {
                if (ThrowCancellation)
                {
                    throw new OperationCanceledException(cancellationToken);
                }

                throw new InvalidOperationException("Simulated policy store failure.");
            }

            return Task.FromResult(_policies);
        }

        public Task SavePolicyAsync(EntityAccessPolicy policy, CancellationToken cancellationToken = default) =>
            Task.CompletedTask;
    }
}
