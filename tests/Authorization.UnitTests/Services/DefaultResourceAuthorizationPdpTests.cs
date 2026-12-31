using LowCodePlatform.Authorization.Application.Abstractions;
using LowCodePlatform.Authorization.Application.Services;
using LowCodePlatform.Authorization.Contracts;
using LowCodePlatform.Authorization.Domain;
using Xunit;

namespace LowCodePlatform.Authorization.UnitTests.Services;

public sealed class DefaultResourceAuthorizationPdpTests
{
    private static readonly Guid AppId = Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa");
    private static readonly Guid PrincipalId = Guid.Parse("bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb");
    private static readonly Guid DeptA = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid DeptB = Guid.Parse("22222222-2222-2222-2222-222222222222");

    [Fact]
    public async Task EvaluateAsync_NoMatchingPolicy_ReturnsNotApplicableDefaultDeny()
    {
        var store = new InMemoryResourcePolicyStore();
        var pdp = new DefaultResourceAuthorizationPdp(store);

        var decision = await pdp.EvaluateAsync(CreateRequest());

        Assert.Equal(AuthorizationDecisionType.NotApplicable, decision.Decision);
        Assert.False(decision.IsPermitted);
        Assert.Equal(AuthorizationContractConstants.ReasonNoMatchingPolicy, Assert.Single(decision.ReasonCodes));
        Assert.Empty(decision.MatchedPolicyIds);
        Assert.Equal(0L, decision.PolicyRevision);
    }

    [Fact]
    public async Task EvaluateAsync_PrincipalWithoutRoles_ReturnsNotApplicableWithAuthoritativeRevision()
    {
        var store = new InMemoryResourcePolicyStore();
        await SeedPolicyAsync(store, roleCode: "sales_employee", effect: AuthorizationContractConstants.EffectPermit);
        var pdp = new DefaultResourceAuthorizationPdp(store);

        var decision = await pdp.EvaluateAsync(CreateRequest(principal: CreatePrincipal(roleCodes: [])));

        Assert.Equal(AuthorizationDecisionType.NotApplicable, decision.Decision);
        Assert.False(decision.IsPermitted);
        Assert.Equal(AuthorizationContractConstants.ReasonNoMatchingPolicy, Assert.Single(decision.ReasonCodes));
        Assert.Equal(1L, decision.PolicyRevision);
    }

    [Fact]
    public async Task EvaluateAsync_ExplicitPermit_ReturnsPermitWithSortedIdsAndAuthoritativeRevision()
    {
        var store = new InMemoryResourcePolicyStore();
        var policy1 = await SeedPolicyAsync(store, roleCode: "role_a", effect: AuthorizationContractConstants.EffectPermit);
        var policy2 = await SeedPolicyAsync(store, roleCode: "role_b", effect: AuthorizationContractConstants.EffectPermit);
        var expectedIds = new[] { policy1.Id, policy2.Id }.OrderBy(id => id).ToArray();

        var pdp = new DefaultResourceAuthorizationPdp(store);
        var decision = await pdp.EvaluateAsync(
            CreateRequest(principal: CreatePrincipal(roleCodes: ["role_a", "role_b"])));

        Assert.Equal(AuthorizationDecisionType.Permit, decision.Decision);
        Assert.True(decision.IsPermitted);
        Assert.Equal(AuthorizationContractConstants.ReasonPermitPolicyMatched, Assert.Single(decision.ReasonCodes));
        Assert.Equal(expectedIds, decision.MatchedPolicyIds);
        Assert.Equal(2L, decision.PolicyRevision);
    }

    [Fact]
    public async Task EvaluateAsync_DenyOverridesPermit_ReturnsDenyWithMatchedDenyIdsOnly()
    {
        var store = new InMemoryResourcePolicyStore();
        var permitPolicy = await SeedPolicyAsync(store, roleCode: "role_a", effect: AuthorizationContractConstants.EffectPermit);
        var denyPolicy = await SeedPolicyAsync(store, roleCode: "role_b", effect: AuthorizationContractConstants.EffectDeny);
        var pdp = new DefaultResourceAuthorizationPdp(store);

        var decision = await pdp.EvaluateAsync(
            CreateRequest(principal: CreatePrincipal(roleCodes: ["role_a", "role_b"])));

        Assert.Equal(AuthorizationDecisionType.Deny, decision.Decision);
        Assert.False(decision.IsPermitted);
        Assert.Equal(AuthorizationContractConstants.ReasonDenyPolicyMatched, Assert.Single(decision.ReasonCodes));
        Assert.Equal([denyPolicy.Id], decision.MatchedPolicyIds);
        Assert.DoesNotContain(permitPolicy.Id, decision.MatchedPolicyIds);
        Assert.Equal(2L, decision.PolicyRevision);
    }

    [Fact]
    public async Task EvaluateAsync_UnauthenticatedOrEmptyPrincipalId_ReturnsDenyUnauthenticated()
    {
        var store = new CountingResourcePolicyStore(new InMemoryResourcePolicyStore());
        var pdp = new DefaultResourceAuthorizationPdp(store);

        var emptyDecision = await pdp.EvaluateAsync(
            CreateRequest(principal: CreatePrincipal(principalId: Guid.Empty)));
        var nullDecision = await pdp.EvaluateAsync(
            new ResourceAuthorizationRequest(
                null!,
                new AuthorizationResource(AppId, AuthorizationContractConstants.ResourceTypePage, "order_list"),
                AuthorizationContractConstants.ActionRead,
                "corr-null"));

        Assert.Equal(AuthorizationDecisionType.Deny, emptyDecision.Decision);
        Assert.Equal(AuthorizationContractConstants.ReasonInvalidPrincipalContext, Assert.Single(emptyDecision.ReasonCodes));
        Assert.Equal(AuthorizationDecisionType.Deny, nullDecision.Decision);
        Assert.Equal(AuthorizationContractConstants.ReasonInvalidPrincipalContext, Assert.Single(nullDecision.ReasonCodes));
        Assert.Equal(0, store.ListActiveCallCount);
    }

    [Fact]
    public async Task EvaluateAsync_InactivePrincipal_ReturnsDenyPrincipalInactive()
    {
        var store = new InMemoryResourcePolicyStore();
        await SeedPolicyAsync(store, roleCode: "sales_employee", effect: AuthorizationContractConstants.EffectPermit);
        var pdp = new DefaultResourceAuthorizationPdp(store);

        var decision = await pdp.EvaluateAsync(CreateRequest(principal: CreatePrincipal(isActive: false)));

        Assert.Equal(AuthorizationDecisionType.Deny, decision.Decision);
        Assert.Equal(AuthorizationContractConstants.ReasonInvalidPrincipalContext, Assert.Single(decision.ReasonCodes));
    }

    [Fact]
    public async Task EvaluateAsync_BootstrapAdminEvenWithPermitPolicy_ReturnsDenyBootstrapAdminForbidden()
    {
        var store = new InMemoryResourcePolicyStore();
        await SeedPolicyAsync(store, roleCode: "sales_employee", effect: AuthorizationContractConstants.EffectPermit);
        var pdp = new DefaultResourceAuthorizationPdp(store);

        var decision = await pdp.EvaluateAsync(
            CreateRequest(principal: CreatePrincipal(isBootstrapCredential: true)));

        Assert.Equal(AuthorizationDecisionType.Deny, decision.Decision);
        Assert.Equal(AuthorizationContractConstants.ReasonInvalidPrincipalContext, Assert.Single(decision.ReasonCodes));
        Assert.False(decision.IsPermitted);
    }

    [Theory]
    [InlineData(AuthorizationContractConstants.ResourceTypeApplication, "read")]
    [InlineData(AuthorizationContractConstants.ResourceTypePage, "delete")]
    public async Task EvaluateAsync_UnknownAction_ReturnsIndeterminateUnknownAction(string resourceType, string action)
    {
        var store = new InMemoryResourcePolicyStore();
        var pdp = new DefaultResourceAuthorizationPdp(store);

        var decision = await pdp.EvaluateAsync(
            CreateRequest(
                resource: new AuthorizationResource(AppId, resourceType, "sales"),
                action: action));

        Assert.Equal(AuthorizationDecisionType.Indeterminate, decision.Decision);
        Assert.NotEqual(AuthorizationDecisionType.NotApplicable, decision.Decision);
        Assert.Equal(AuthorizationContractConstants.ReasonInvalidAction, Assert.Single(decision.ReasonCodes));
    }

    [Fact]
    public async Task EvaluateAsync_InvalidResource_ReturnsIndeterminateInvalidResource()
    {
        var store = new InMemoryResourcePolicyStore();
        var pdp = new DefaultResourceAuthorizationPdp(store);

        var emptyAppDecision = await pdp.EvaluateAsync(
            CreateRequest(resource: new AuthorizationResource(Guid.Empty, AuthorizationContractConstants.ResourceTypePage, "order_list")));
        var unknownTypeDecision = await pdp.EvaluateAsync(
            CreateRequest(resource: new AuthorizationResource(AppId, "entity", "order")));
        var wildcardDecision = await pdp.EvaluateAsync(
            CreateRequest(resource: new AuthorizationResource(AppId, AuthorizationContractConstants.ResourceTypePage, "order*")));

        Assert.All(
            [emptyAppDecision, unknownTypeDecision, wildcardDecision],
            d =>
            {
                Assert.Equal(AuthorizationDecisionType.Indeterminate, d.Decision);
                Assert.Equal(AuthorizationContractConstants.ReasonInvalidResource, Assert.Single(d.ReasonCodes));
            });
    }

    [Fact]
    public async Task EvaluateAsync_CaseSensitiveMatching_RejectsDifferentCasing()
    {
        var store = new InMemoryResourcePolicyStore();
        await SeedPolicyAsync(
            store,
            resourceType: AuthorizationContractConstants.ResourceTypeApplication,
            resourceId: "sales",
            action: AuthorizationContractConstants.ActionAccess,
            roleCode: "sales_employee");
        await SeedPolicyAsync(
            store,
            resourceType: AuthorizationContractConstants.ResourceTypePage,
            resourceId: "orderlist",
            action: AuthorizationContractConstants.ActionRead,
            roleCode: "sales_employee");
        var pdp = new DefaultResourceAuthorizationPdp(store);

        var wrongAppCase = await pdp.EvaluateAsync(
            CreateRequest(
                resource: new AuthorizationResource(AppId, AuthorizationContractConstants.ResourceTypeApplication, "Sales"),
                action: AuthorizationContractConstants.ActionAccess));
        var wrongPageCase = await pdp.EvaluateAsync(
            CreateRequest(
                resource: new AuthorizationResource(AppId, AuthorizationContractConstants.ResourceTypePage, "OrderList"),
                action: AuthorizationContractConstants.ActionRead));
        var wrongRoleCase = await pdp.EvaluateAsync(
            CreateRequest(
                principal: CreatePrincipal(roleCodes: ["SalesEmployee"]),
                resource: new AuthorizationResource(AppId, AuthorizationContractConstants.ResourceTypePage, "orderlist"),
                action: AuthorizationContractConstants.ActionRead));

        Assert.All(
            [wrongAppCase, wrongPageCase, wrongRoleCase],
            d => Assert.Equal(AuthorizationDecisionType.NotApplicable, d.Decision));
    }

    [Fact]
    public async Task EvaluateAsync_DepartmentScope_EnforcesGlobalAndExactDepartmentRules()
    {
        var store = new InMemoryResourcePolicyStore();
        await SeedPolicyAsync(
            store,
            resourceId: "global_page",
            departmentScope: AuthorizationContractConstants.DepartmentScopeGlobal,
            departmentId: null);
        await SeedPolicyAsync(
            store,
            resourceId: "dept_page",
            departmentScope: AuthorizationContractConstants.DepartmentScopeExactDepartment,
            departmentId: DeptA);
        var pdp = new DefaultResourceAuthorizationPdp(store);

        var globalWithoutDept = await pdp.EvaluateAsync(
            CreateRequest(
                principal: CreatePrincipal(activeDepartmentId: null),
                resource: new AuthorizationResource(AppId, AuthorizationContractConstants.ResourceTypePage, "global_page")));
        var globalWithDept = await pdp.EvaluateAsync(
            CreateRequest(
                principal: CreatePrincipal(activeDepartmentId: DeptB, memberships: [new DepartmentMembership(DeptB)]),
                resource: new AuthorizationResource(AppId, AuthorizationContractConstants.ResourceTypePage, "global_page")));
        var exactMatching = await pdp.EvaluateAsync(
            CreateRequest(
                principal: CreatePrincipal(activeDepartmentId: DeptA, memberships: [new DepartmentMembership(DeptA)]),
                resource: new AuthorizationResource(AppId, AuthorizationContractConstants.ResourceTypePage, "dept_page")));
        var exactWrongDept = await pdp.EvaluateAsync(
            CreateRequest(
                principal: CreatePrincipal(activeDepartmentId: DeptB, memberships: [new DepartmentMembership(DeptB)]),
                resource: new AuthorizationResource(AppId, AuthorizationContractConstants.ResourceTypePage, "dept_page")));
        var exactMissingDept = await pdp.EvaluateAsync(
            CreateRequest(
                principal: CreatePrincipal(activeDepartmentId: null),
                resource: new AuthorizationResource(AppId, AuthorizationContractConstants.ResourceTypePage, "dept_page")));
        var invalidDeptContext = await pdp.EvaluateAsync(
            CreateRequest(
                principal: CreatePrincipal(activeDepartmentId: DeptB, memberships: [new DepartmentMembership(DeptA)]),
                resource: new AuthorizationResource(AppId, AuthorizationContractConstants.ResourceTypePage, "dept_page")));

        Assert.Equal(AuthorizationDecisionType.Permit, globalWithoutDept.Decision);
        Assert.Equal(AuthorizationDecisionType.Permit, globalWithDept.Decision);
        Assert.Equal(AuthorizationDecisionType.Permit, exactMatching.Decision);
        Assert.Equal(AuthorizationDecisionType.NotApplicable, exactWrongDept.Decision);
        Assert.Equal(AuthorizationDecisionType.NotApplicable, exactMissingDept.Decision);
        Assert.Equal(AuthorizationDecisionType.Indeterminate, invalidDeptContext.Decision);
        Assert.Equal(AuthorizationContractConstants.ReasonInvalidDepartmentContext, Assert.Single(invalidDeptContext.ReasonCodes));
    }

    [Fact]
    public async Task EvaluateAsync_InvalidDepartmentMembershipContext_FailsClosedForGlobalPolicy()
    {
        var store = new InMemoryResourcePolicyStore();
        var policy = await SeedPolicyAsync(store, resourceId: "global_page");
        var pdp = new DefaultResourceAuthorizationPdp(store);
        var now = DateTimeOffset.UtcNow;

        var invalidPrincipals = new[]
        {
            CreatePrincipal(activeDepartmentId: DeptA, memberships: []),
            CreatePrincipal(activeDepartmentId: DeptA, memberships: [new DepartmentMembership(DeptB)]),
            CreatePrincipal(activeDepartmentId: DeptA, memberships: [new DepartmentMembership(DeptA, ValidTo: now.AddSeconds(-1))]),
            CreatePrincipal(activeDepartmentId: DeptA, memberships: [new DepartmentMembership(DeptA, ValidFrom: now.AddSeconds(1))])
        };

        foreach (var principal in invalidPrincipals)
        {
            var directDecision = ResourcePolicyEvaluator.Evaluate(
                principal,
                new AuthorizationResource(AppId, AuthorizationContractConstants.ResourceTypePage, "global_page"),
                AuthorizationContractConstants.ActionRead,
                [policy],
                1L);
            var decision = await pdp.EvaluateAsync(CreateRequest(
                principal: principal,
                resource: new AuthorizationResource(AppId, AuthorizationContractConstants.ResourceTypePage, "global_page")));

            Assert.Equal(AuthorizationDecisionType.Indeterminate, directDecision.Decision);
            Assert.Equal(AuthorizationContractConstants.ReasonInvalidDepartmentContext, Assert.Single(directDecision.ReasonCodes));
            Assert.Equal(AuthorizationDecisionType.Indeterminate, decision.Decision);
            Assert.Equal(AuthorizationContractConstants.ReasonInvalidDepartmentContext, Assert.Single(decision.ReasonCodes));
        }
    }

    [Fact]
    public async Task DefaultAuthorizationService_InvalidMembershipCannotReusePreviouslyCachedPermit()
    {
        var store = new InMemoryResourcePolicyStore();
        await SeedPolicyAsync(store, roleCode: "sales_employee");
        var cache = new ResourceAuthorizationCache();
        var service = new DefaultAuthorizationService(new DefaultResourceAuthorizationPdp(store), store, cache);
        var validPrincipal = CreatePrincipal(
            activeDepartmentId: DeptA,
            memberships: [new DepartmentMembership(DeptA)]);
        var resource = new AuthorizationResource(AppId, AuthorizationContractConstants.ResourceTypePage, "order_list");

        var firstDecision = await service.EvaluateResourceAsync(CreateRequest(principal: validPrincipal, resource: resource));
        var invalidDecision = await service.EvaluateResourceAsync(CreateRequest(
            principal: validPrincipal with { DepartmentMemberships = [] },
            resource: resource));

        Assert.Equal(AuthorizationDecisionType.Permit, firstDecision.Decision);
        Assert.Equal(AuthorizationDecisionType.Indeterminate, invalidDecision.Decision);
        Assert.Equal(AuthorizationContractConstants.ReasonInvalidDepartmentContext, Assert.Single(invalidDecision.ReasonCodes));
    }

    [Fact]
    public async Task DefaultAuthorizationService_DoesNotCachePermitWhenMembershipExpiresDuringEvaluation()
    {
        var innerStore = new InMemoryResourcePolicyStore();
        await SeedPolicyAsync(innerStore);
        var countingStore = new CountingResourcePolicyStore(innerStore);
        var memberships = new List<DepartmentMembership> { new(DeptA) };
        var principal = CreatePrincipal(
            activeDepartmentId: DeptA,
            memberships: memberships);
        var mutatingPdp = new MutatingPdp(
            new DefaultResourceAuthorizationPdp(countingStore),
            () => memberships.Clear());
        var service = new DefaultAuthorizationService(
            mutatingPdp,
            countingStore,
            new ResourceAuthorizationCache());
        var request = CreateRequest(principal: principal);

        var first = await service.EvaluateResourceAsync(request);
        Assert.Equal(AuthorizationDecisionType.Indeterminate, first.Decision);
        Assert.Equal(AuthorizationContractConstants.ReasonInvalidDepartmentContext, Assert.Single(first.ReasonCodes));

        // Restore membership and retry. If the first Permit had been cached after the
        // membership was cleared, this request would return it without another PDP read.
        memberships.Add(new DepartmentMembership(DeptA));
        var second = await service.EvaluateResourceAsync(request);

        Assert.Equal(AuthorizationDecisionType.Indeterminate, second.Decision);
        Assert.Equal(AuthorizationContractConstants.ReasonInvalidDepartmentContext, Assert.Single(second.ReasonCodes));
        Assert.Equal(2, countingStore.ListActiveCallCount);
    }

    [Fact]
    public async Task EvaluateAsync_MalformedWildcardStoredPolicy_ReturnsIndeterminatePolicyEvaluationError()
    {
        var malformedPolicy = new ResourcePolicy(
            Id: Guid.NewGuid(),
            ApplicationId: AppId,
            ResourceType: AuthorizationContractConstants.ResourceTypePage,
            ResourceId: "order*",
            Action: AuthorizationContractConstants.ActionRead,
            Effect: AuthorizationContractConstants.EffectPermit,
            SubjectType: AuthorizationContractConstants.SubjectTypeRole,
            SubjectId: "sales_employee",
            DepartmentScope: AuthorizationContractConstants.DepartmentScopeGlobal,
            DepartmentId: null,
            Status: AuthorizationContractConstants.PolicyStatusActive,
            CreatedAt: DateTimeOffset.UtcNow,
            CreatedBy: null,
            UpdatedAt: DateTimeOffset.UtcNow,
            UpdatedBy: null);
        var store = new StubResourcePolicyStore((_, _, _, _, _) =>
            Task.FromResult<(long, IReadOnlyList<ResourcePolicy>)>((1L, [malformedPolicy])));
        var pdp = new DefaultResourceAuthorizationPdp(store);

        var decision = await pdp.EvaluateAsync(CreateRequest());

        Assert.Equal(AuthorizationDecisionType.Indeterminate, decision.Decision);
        Assert.Equal(AuthorizationContractConstants.ReasonPolicyEvaluationFailed, Assert.Single(decision.ReasonCodes));
    }

    [Fact]
    public async Task EvaluateAsync_StoreThrowsException_ReturnsIndeterminateServiceUnavailable()
    {
        var store = new StubResourcePolicyStore((_, _, _, _, _) =>
            throw new InvalidOperationException("database offline"));
        var pdp = new DefaultResourceAuthorizationPdp(store);

        var decision = await pdp.EvaluateAsync(CreateRequest());

        Assert.Equal(AuthorizationDecisionType.Indeterminate, decision.Decision);
        Assert.Equal(AuthorizationContractConstants.ReasonPolicyStoreUnavailable, Assert.Single(decision.ReasonCodes));
    }

    [Fact]
    public async Task EvaluateAsync_RecordsSafeAuditEventWithoutPolicyIdsOrOtherRoles()
    {
        var store = new InMemoryResourcePolicyStore();
        var policy = await SeedPolicyAsync(store, roleCode: "sales_employee", effect: AuthorizationContractConstants.EffectPermit);
        var audit = new RecordingAuditTrail();
        var pdp = new DefaultResourceAuthorizationPdp(store, audit);

        var decision = await pdp.EvaluateAsync(
            CreateRequest(
                principal: CreatePrincipal(
                    activeDepartmentId: DeptA,
                    roleCodes: ["sales_employee", "other_secret_role"],
                    memberships: [new DepartmentMembership(DeptA)]),
                correlationId: "corr-audit-1"));

        Assert.Equal(AuthorizationDecisionType.Permit, decision.Decision);
        var entry = Assert.Single(audit.Entries);
        Assert.Equal(AuthorizationContractConstants.AuditEventPageAccessGranted, entry.Action);
        Assert.Equal(PrincipalId, entry.PrincipalId);
        Assert.Equal(DeptA, entry.ActiveDepartmentId);
        Assert.Equal(AuthorizationContractConstants.ResourceTypePage, entry.ResourceType);
        Assert.Equal("order_list", entry.ResourceId);
        Assert.Equal("corr-audit-1", entry.CorrelationId);
        Assert.Equal("permit", entry.Result);

        Assert.NotNull(entry.Details);
        var serializedDetails = string.Join(" ", entry.Details!.Select(kv => $"{kv.Key}={kv.Value}"));
        Assert.DoesNotContain(policy.Id.ToString("D"), serializedDetails, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("other_secret_role", serializedDetails, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("sales_employee", serializedDetails, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData(AuthorizationContractConstants.ResourceTypeApplication, AuthorizationContractConstants.ActionDiscover)]
    [InlineData(AuthorizationContractConstants.ResourceTypeApplication, AuthorizationContractConstants.ActionAccess)]
    [InlineData(AuthorizationContractConstants.ResourceTypePage, AuthorizationContractConstants.ActionRead)]
    [InlineData(AuthorizationContractConstants.ResourceTypePage, AuthorizationContractConstants.ActionInteract)]
    public async Task DefaultAuthorizationService_CacheableActions_HitCacheUntilRevisionOrContextChanges(
        string resourceType,
        string action)
    {
        var innerStore = new InMemoryResourcePolicyStore();
        await SeedPolicyAsync(innerStore, resourceType: resourceType, resourceId: "res_1", action: action);
        var countingStore = new CountingResourcePolicyStore(innerStore);
        var cache = new ResourceAuthorizationCache();
        var pdp = new DefaultResourceAuthorizationPdp(countingStore);
        var service = new DefaultAuthorizationService(pdp, countingStore, cache);

        var resource = new AuthorizationResource(AppId, resourceType, "res_1");
        var principalA = CreatePrincipal(activeDepartmentId: DeptA, roleCodes: ["sales_employee"], memberships: [new DepartmentMembership(DeptA), new DepartmentMembership(DeptB)]);

        var first = await service.EvaluateResourceAsync(CreateRequest(principalA, resource, action));
        var second = await service.EvaluateResourceAsync(CreateRequest(principalA, resource, action));

        Assert.True(first.IsPermitted);
        Assert.True(second.IsPermitted);
        Assert.Equal(1, countingStore.ListActiveCallCount);

        // Changing ActiveDepartmentId causes cache miss.
        var principalDeptB = principalA with { ActiveDepartmentId = DeptB };
        await service.EvaluateResourceAsync(CreateRequest(principalDeptB, resource, action));
        Assert.Equal(2, countingStore.ListActiveCallCount);

        // Changing EffectiveRoleCodes causes cache miss.
        var principalRoleChange = principalA with { RoleCodes = ["sales_employee", "extra_role"] };
        await service.EvaluateResourceAsync(CreateRequest(principalRoleChange, resource, action));
        Assert.Equal(3, countingStore.ListActiveCallCount);

        // Policy revision bump causes cache miss and re-evaluation.
        await SeedPolicyAsync(innerStore, resourceType: resourceType, resourceId: "res_1", action: action, roleCode: "sales_employee", effect: AuthorizationContractConstants.EffectDeny);
        var afterBump = await service.EvaluateResourceAsync(CreateRequest(principalA, resource, action));
        Assert.Equal(AuthorizationDecisionType.Deny, afterBump.Decision);
        Assert.Equal(4, countingStore.ListActiveCallCount);
    }

    [Theory]
    [InlineData(AuthorizationContractConstants.ResourceTypePage, AuthorizationContractConstants.ActionDesign)]
    [InlineData(AuthorizationContractConstants.ResourceTypePage, AuthorizationContractConstants.ActionPublish)]
    [InlineData(AuthorizationContractConstants.ResourceTypeApplication, AuthorizationContractConstants.ActionAdmin)]
    public async Task DefaultAuthorizationService_HighRiskActions_BypassCacheEveryTime(string resourceType, string action)
    {
        var innerStore = new InMemoryResourcePolicyStore();
        await SeedPolicyAsync(innerStore, resourceType: resourceType, resourceId: "res_hr", action: action);
        var countingStore = new CountingResourcePolicyStore(innerStore);
        var cache = new ResourceAuthorizationCache();
        var pdp = new DefaultResourceAuthorizationPdp(countingStore);
        var service = new DefaultAuthorizationService(pdp, countingStore, cache);

        var request = CreateRequest(resource: new AuthorizationResource(AppId, resourceType, "res_hr"), action: action);
        var first = await service.EvaluateResourceAsync(request);
        var second = await service.EvaluateResourceAsync(request);

        Assert.True(first.IsPermitted);
        Assert.True(second.IsPermitted);
        Assert.Equal(2, countingStore.ListActiveCallCount);
    }

    [Fact]
    public async Task DefaultAuthorizationService_IndeterminateDecision_IsNeverCached()
    {
        var calls = 0;
        var store = new StubResourcePolicyStore((_, _, _, _, _) =>
        {
            calls++;
            throw new InvalidOperationException("transient error");
        });
        var cache = new ResourceAuthorizationCache();
        var pdp = new DefaultResourceAuthorizationPdp(store);
        var service = new DefaultAuthorizationService(pdp, store, cache);

        var first = await service.EvaluateResourceAsync(CreateRequest());
        var second = await service.EvaluateResourceAsync(CreateRequest());

        Assert.Equal(AuthorizationDecisionType.Indeterminate, first.Decision);
        Assert.Equal(AuthorizationDecisionType.Indeterminate, second.Decision);
        Assert.Equal(2, calls);
    }

    [Fact]
    public async Task ResourceApplicationAccessEvaluator_MapsAllDecisionTypesCorrectly()
    {
        var principal = CreatePrincipal();

        var permitEval = new ResourceApplicationAccessEvaluator(
            new StubAuthorizationService(ResourceAuthorizationDecision.Permit(1)));
        var denyEval = new ResourceApplicationAccessEvaluator(
            new StubAuthorizationService(ResourceAuthorizationDecision.Deny(AuthorizationContractConstants.ReasonDenyPolicyMatched, 1)));
        var notApplicableEval = new ResourceApplicationAccessEvaluator(
            new StubAuthorizationService(ResourceAuthorizationDecision.NotApplicable(1)));
        var unavailableEval = new ResourceApplicationAccessEvaluator(
            new StubAuthorizationService(ResourceAuthorizationDecision.Indeterminate(AuthorizationContractConstants.ReasonPolicyStoreUnavailable)));
        var unknownActionEval = new ResourceApplicationAccessEvaluator(
            new StubAuthorizationService(ResourceAuthorizationDecision.Indeterminate(AuthorizationContractConstants.ReasonInvalidAction)));

        var permitResult = await permitEval.EvaluateAsync(principal, AppId, "sales");
        var denyResult = await denyEval.EvaluateAsync(principal, AppId, "sales");
        var naResult = await notApplicableEval.EvaluateAsync(principal, AppId, "sales");
        var unavailableResult = await unavailableEval.EvaluateAsync(principal, AppId, "sales");
        var unknownActionResult = await unknownActionEval.EvaluateAsync(principal, AppId, "sales");

        Assert.True(permitResult.Allowed);
        Assert.Equal(AuthorizationContractConstants.ReasonPermitPolicyMatched, permitResult.ReasonCode);

        Assert.False(denyResult.Allowed);
        Assert.Equal(AuthorizationErrorCodes.ApplicationAccessDenied, denyResult.ReasonCode);

        Assert.False(naResult.Allowed);
        Assert.Equal(AuthorizationErrorCodes.ApplicationAccessDenied, naResult.ReasonCode);

        Assert.False(unavailableResult.Allowed);
        Assert.Equal(AuthorizationErrorCodes.ServiceUnavailable, unavailableResult.ReasonCode);

        Assert.False(unknownActionResult.Allowed);
        Assert.Equal(AuthorizationErrorCodes.Indeterminate, unknownActionResult.ReasonCode);
    }

    private static PrincipalContext CreatePrincipal(
        Guid? principalId = null,
        Guid? activeDepartmentId = null,
        IReadOnlyList<string>? roleCodes = null,
        bool isActive = true,
        IReadOnlyList<DepartmentMembership>? memberships = null,
        bool isBootstrapCredential = false) =>
        new(
            PrincipalId: principalId ?? PrincipalId,
            Username: "alice",
            DisplayName: "Alice",
            ActiveDepartmentId: activeDepartmentId,
            RoleCodes: roleCodes ?? ["sales_employee"],
            ManagedDepartmentIds: [],
            IsActive: isActive,
            DepartmentMemberships: memberships,
            IsBootstrapCredential: isBootstrapCredential);

    private static ResourceAuthorizationRequest CreateRequest(
        PrincipalContext? principal = null,
        AuthorizationResource? resource = null,
        string action = AuthorizationContractConstants.ActionRead,
        string correlationId = "corr-1") =>
        new(
            principal ?? CreatePrincipal(),
            resource ?? new AuthorizationResource(AppId, AuthorizationContractConstants.ResourceTypePage, "order_list"),
            action,
            correlationId);

    private static async Task<ResourcePolicy> SeedPolicyAsync(
        IResourcePolicyStore store,
        string resourceType = AuthorizationContractConstants.ResourceTypePage,
        string resourceId = "order_list",
        string action = AuthorizationContractConstants.ActionRead,
        string roleCode = "sales_employee",
        string effect = AuthorizationContractConstants.EffectPermit,
        string departmentScope = AuthorizationContractConstants.DepartmentScopeGlobal,
        Guid? departmentId = null)
    {
        // Each seed mutation must use the store's current revision because ExpectedRevision
        // is now mandatory and every successful mutation advances the revision.
        var expectedRevision = await store.GetPolicyRevisionAsync(AppId);
        var result = await store.CreatePolicyAsync(new CreateResourcePolicyCommand(
            ApplicationId: AppId,
            ResourceType: resourceType,
            ResourceId: resourceId,
            Action: action,
            Effect: effect,
            SubjectType: AuthorizationContractConstants.SubjectTypeRole,
            SubjectId: roleCode,
            DepartmentScope: departmentScope,
            DepartmentId: departmentId,
            ExpectedRevision: expectedRevision,
            ActorId: PrincipalId,
            CorrelationId: "seed"));
        return result.Policy;
    }

    private sealed class CountingResourcePolicyStore(IResourcePolicyStore inner) : IResourcePolicyStore
    {
        public int ListActiveCallCount { get; private set; }

        public Task<long> GetPolicyRevisionAsync(Guid applicationId, CancellationToken cancellationToken = default) =>
            inner.GetPolicyRevisionAsync(applicationId, cancellationToken);

        public Task<(long Revision, IReadOnlyList<ResourcePolicy> Policies)> ListActivePoliciesAsync(
            Guid applicationId,
            string resourceType,
            string resourceId,
            string action,
            IReadOnlyCollection<string> roleCodes,
            CancellationToken cancellationToken = default)
        {
            ListActiveCallCount++;
            return inner.ListActivePoliciesAsync(applicationId, resourceType, resourceId, action, roleCodes, cancellationToken);
        }

        public Task<ResourcePolicyListResult> ListPoliciesByApplicationAsync(
            Guid applicationId,
            string? resourceType = null,
            string? resourceId = null,
            string? status = null,
            CancellationToken cancellationToken = default) =>
            inner.ListPoliciesByApplicationAsync(applicationId, resourceType, resourceId, status, cancellationToken);

        public Task<ResourcePolicy?> GetByIdAsync(Guid applicationId, Guid policyId, CancellationToken cancellationToken = default) =>
            inner.GetByIdAsync(applicationId, policyId, cancellationToken);

        public Task<ResourcePolicyMutationResult> CreatePolicyAsync(CreateResourcePolicyCommand command, CancellationToken cancellationToken = default) =>
            inner.CreatePolicyAsync(command, cancellationToken);

        public Task<ResourcePolicyMutationResult> UpdatePolicyAsync(UpdateResourcePolicyCommand command, CancellationToken cancellationToken = default) =>
            inner.UpdatePolicyAsync(command, cancellationToken);

        public Task<ResourcePolicyMutationResult> RevokePolicyAsync(RevokeResourcePolicyCommand command, CancellationToken cancellationToken = default) =>
            inner.RevokePolicyAsync(command, cancellationToken);
    }

    [Fact]
    public async Task EvaluateAsync_HighRiskAction_WhenAuditFails_FailsClosedWithIndeterminate()
    {
        var store = new InMemoryResourcePolicyStore();
        await SeedPolicyAsync(
            store,
            resourceType: AuthorizationContractConstants.ResourceTypePage,
            resourceId: "order_list",
            action: AuthorizationContractConstants.ActionPublish,
            roleCode: "platform_admin",
            effect: AuthorizationContractConstants.EffectPermit);

        var pdp = new DefaultResourceAuthorizationPdp(store, new ThrowingAuditTrail());
        var decision = await pdp.EvaluateAsync(
            CreateRequest(
                principal: CreatePrincipal(
                    activeDepartmentId: DeptA,
                    roleCodes: ["platform_admin"],
                    memberships: [new DepartmentMembership(DeptA)]),
                resource: new AuthorizationResource(AppId, AuthorizationContractConstants.ResourceTypePage, "order_list"),
                action: AuthorizationContractConstants.ActionPublish));

        Assert.Equal(AuthorizationDecisionType.Indeterminate, decision.Decision);
        Assert.False(decision.IsPermitted);
        Assert.Equal(AuthorizationContractConstants.ReasonPolicyEvaluationFailed, Assert.Single(decision.ReasonCodes));
    }

    [Fact]
    public async Task DefaultAuthorizationService_WhenRevisionLookupFails_ReturnsPolicyRevisionUnavailable()
    {
        var failingRevisionStore = new StubResourcePolicyStore(
            (_, _, _, _, _) => Task.FromResult<(long, IReadOnlyList<ResourcePolicy>)>((1L, [])),
            _ => throw new InvalidOperationException("revision store down"));
        var pdp = new DefaultResourceAuthorizationPdp(failingRevisionStore);
        var service = new DefaultAuthorizationService(pdp, failingRevisionStore, new ResourceAuthorizationCache());

        var decision = await service.EvaluateResourceAsync(
            CreateRequest(
                principal: CreatePrincipal(
                    activeDepartmentId: DeptA,
                    roleCodes: ["sales_employee"],
                    memberships: [new DepartmentMembership(DeptA)]),
                resource: new AuthorizationResource(AppId, AuthorizationContractConstants.ResourceTypeApplication, "sales_demo"),
                action: AuthorizationContractConstants.ActionAccess));

        Assert.Equal(AuthorizationDecisionType.Indeterminate, decision.Decision);
        Assert.False(decision.IsPermitted);
        Assert.Equal(AuthorizationContractConstants.ReasonPolicyRevisionUnavailable, Assert.Single(decision.ReasonCodes));
    }

    private sealed class ThrowingAuditTrail : IAuditTrail
    {
        public Task RecordAsync(AuditEventRecord entry, CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("audit sink unavailable");
    }

    private sealed class MutatingPdp(IResourceAuthorizationPdp inner, Action afterEvaluation) : IResourceAuthorizationPdp
    {
        public async Task<ResourceAuthorizationDecision> EvaluateAsync(
            ResourceAuthorizationRequest request,
            CancellationToken cancellationToken = default)
        {
            var decision = await inner.EvaluateAsync(request, cancellationToken);
            afterEvaluation();
            return decision;
        }
    }

    private sealed class StubResourcePolicyStore(
        Func<Guid, string, string, string, IReadOnlyCollection<string>, Task<(long, IReadOnlyList<ResourcePolicy>)>> listActiveHandler,
        Func<Guid, Task<long>>? revisionHandler = null)
        : IResourcePolicyStore
    {
        public Task<long> GetPolicyRevisionAsync(Guid applicationId, CancellationToken cancellationToken = default) =>
            revisionHandler is not null ? revisionHandler(applicationId) : Task.FromResult(1L);

        public Task<(long Revision, IReadOnlyList<ResourcePolicy> Policies)> ListActivePoliciesAsync(
            Guid applicationId,
            string resourceType,
            string resourceId,
            string action,
            IReadOnlyCollection<string> roleCodes,
            CancellationToken cancellationToken = default) =>
            listActiveHandler(applicationId, resourceType, resourceId, action, roleCodes);

        public Task<ResourcePolicyListResult> ListPoliciesByApplicationAsync(
            Guid applicationId,
            string? resourceType = null,
            string? resourceId = null,
            string? status = null,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<ResourcePolicy?> GetByIdAsync(Guid applicationId, Guid policyId, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<ResourcePolicyMutationResult> CreatePolicyAsync(CreateResourcePolicyCommand command, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<ResourcePolicyMutationResult> UpdatePolicyAsync(UpdateResourcePolicyCommand command, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<ResourcePolicyMutationResult> RevokePolicyAsync(RevokeResourcePolicyCommand command, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
    }

    private sealed class RecordingAuditTrail : IAuditTrail
    {
        public List<AuditEventRecord> Entries { get; } = [];

        public Task RecordAsync(AuditEventRecord entry, CancellationToken cancellationToken = default)
        {
            Entries.Add(entry);
            return Task.CompletedTask;
        }
    }

    private sealed class StubAuthorizationService(ResourceAuthorizationDecision decision) : IAuthorizationService
    {
        public Task<ResourceAuthorizationDecision> EvaluateResourceAsync(
            ResourceAuthorizationRequest request,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(decision);
    }
}
