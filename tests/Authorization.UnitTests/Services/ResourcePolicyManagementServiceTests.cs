using LowCodePlatform.Authorization.Application.Services;
using LowCodePlatform.Authorization.Contracts;
using Xunit;

namespace LowCodePlatform.Authorization.UnitTests.Services;

public sealed class ResourcePolicyManagementServiceTests
{
    private static readonly Guid AppA = Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa");
    private static readonly Guid AppB = Guid.Parse("bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb");
    private static readonly Guid ActorId = Guid.Parse("cccccccc-cccc-cccc-cccc-cccccccccccc");
    private static readonly Guid DeptId = Guid.Parse("11111111-1111-1111-1111-111111111111");

    [Fact]
    public async Task Lifecycle_CreateListGetUpdateRevoke_WorksAndPreservesRevokedPolicy()
    {
        var store = new InMemoryResourcePolicyStore();
        var cache = new ResourceAuthorizationCache();
        var service = new ResourcePolicyManagementService(store, cache);

        var created = await service.CreatePolicyAsync(CreateCommand(AppA));
        Assert.Equal(1L, created.Revision);
        Assert.Equal(AuthorizationContractConstants.PolicyStatusActive, created.Policy.Status);

        var listAfterCreate = await service.ListPoliciesAsync(AppA);
        Assert.Equal(1L, listAfterCreate.Revision);
        Assert.Single(listAfterCreate.Policies);

        var fetched = await service.GetByIdAsync(AppA, created.Policy.Id);
        Assert.NotNull(fetched);
        Assert.Equal(created.Policy.Id, fetched!.Id);

        var updated = await service.UpdatePolicyAsync(new UpdateResourcePolicyCommand(
            ApplicationId: AppA,
            PolicyId: created.Policy.Id,
            Effect: AuthorizationContractConstants.EffectDeny,
            DepartmentScope: AuthorizationContractConstants.DepartmentScopeExactDepartment,
            DepartmentId: DeptId,
            Status: AuthorizationContractConstants.PolicyStatusActive,
            ExpectedRevision: 1L,
            ActorId: ActorId,
            CorrelationId: "corr-update"));
        Assert.Equal(2L, updated.Revision);
        Assert.Equal(AuthorizationContractConstants.EffectDeny, updated.Policy.Effect);
        Assert.Equal(AuthorizationContractConstants.DepartmentScopeExactDepartment, updated.Policy.DepartmentScope);
        Assert.Equal(DeptId, updated.Policy.DepartmentId);

        var revoked = await service.RevokePolicyAsync(new RevokeResourcePolicyCommand(
            ApplicationId: AppA,
            PolicyId: created.Policy.Id,
            ExpectedRevision: 2L,
            ActorId: ActorId,
            CorrelationId: "corr-revoke"));
        Assert.Equal(3L, revoked.Revision);
        Assert.Equal(AuthorizationContractConstants.PolicyStatusRevoked, revoked.Policy.Status);

        var allPolicies = await service.ListPoliciesAsync(AppA);
        Assert.Equal(3L, allPolicies.Revision);
        var retained = Assert.Single(allPolicies.Policies);
        Assert.Equal(AuthorizationContractConstants.PolicyStatusRevoked, retained.Status);
    }

    [Fact]
    public async Task RevokePolicyAsync_BumpsRevisionAndInvalidatesCache_CallerImmediatelyGetsNotApplicable()
    {
        var store = new InMemoryResourcePolicyStore();
        var cache = new ResourceAuthorizationCache();
        var manager = new ResourcePolicyManagementService(store, cache);
        var pdp = new DefaultResourceAuthorizationPdp(store);
        var authService = new DefaultAuthorizationService(pdp, store, cache);

        var created = await manager.CreatePolicyAsync(CreateCommand(AppA));
        var request = new ResourceAuthorizationRequest(
            new PrincipalContext(ActorId, "alice", "Alice", null, ["sales_employee"], []),
            new AuthorizationResource(AppA, AuthorizationContractConstants.ResourceTypePage, "order_list"),
            AuthorizationContractConstants.ActionRead,
            "corr-eval");

        var permitted = await authService.EvaluateResourceAsync(request);
        Assert.Equal(AuthorizationDecisionType.Permit, permitted.Decision);

        var revoked = await manager.RevokePolicyAsync(new RevokeResourcePolicyCommand(
            ApplicationId: AppA,
            PolicyId: created.Policy.Id,
            ExpectedRevision: created.Revision,
            ActorId: ActorId,
            CorrelationId: "corr-revoke"));
        Assert.Equal(AuthorizationContractConstants.PolicyStatusRevoked, revoked.Policy.Status);
        Assert.Equal(2L, revoked.Revision);

        var retained = await manager.GetByIdAsync(AppA, created.Policy.Id);
        Assert.NotNull(retained);
        Assert.Equal(AuthorizationContractConstants.PolicyStatusRevoked, retained!.Status);

        var afterRevoke = await authService.EvaluateResourceAsync(request);
        Assert.Equal(AuthorizationDecisionType.NotApplicable, afterRevoke.Decision);
        Assert.False(afterRevoke.IsPermitted);
        Assert.Equal(2L, afterRevoke.PolicyRevision);
    }

    [Fact]
    public async Task CreatePolicyAsync_DuplicateNineTuple_ThrowsPolicyConflict409()
    {
        var store = new InMemoryResourcePolicyStore();
        var service = new ResourcePolicyManagementService(store, new ResourceAuthorizationCache());

        await service.CreatePolicyAsync(CreateCommand(AppA));

        var ex = await Assert.ThrowsAsync<AuthorizationException>(() =>
            service.CreatePolicyAsync(CreateCommand(AppA)));
        Assert.Equal(AuthorizationErrorCodes.PolicyConflict, ex.Code);
        Assert.Equal(409, ex.HttpStatusCode);
    }

    [Fact]
    public async Task Mutations_WithStaleExpectedRevision_ThrowPolicyConflict409WithoutMutatingStore()
    {
        var store = new InMemoryResourcePolicyStore();
        var service = new ResourcePolicyManagementService(store, new ResourceAuthorizationCache());

        var created = await service.CreatePolicyAsync(CreateCommand(AppA));

        var updateEx = await Assert.ThrowsAsync<AuthorizationException>(() =>
            service.UpdatePolicyAsync(new UpdateResourcePolicyCommand(
                ApplicationId: AppA,
                PolicyId: created.Policy.Id,
                Effect: AuthorizationContractConstants.EffectDeny,
                DepartmentScope: AuthorizationContractConstants.DepartmentScopeGlobal,
                DepartmentId: null,
                Status: AuthorizationContractConstants.PolicyStatusActive,
                ExpectedRevision: 0L,
                ActorId: ActorId,
                CorrelationId: "corr-stale-update")));
        var revokeEx = await Assert.ThrowsAsync<AuthorizationException>(() =>
            service.RevokePolicyAsync(new RevokeResourcePolicyCommand(
                ApplicationId: AppA,
                PolicyId: created.Policy.Id,
                ExpectedRevision: 0L,
                ActorId: ActorId,
                CorrelationId: "corr-stale-revoke")));

        Assert.Equal(AuthorizationErrorCodes.PolicyConflict, updateEx.Code);
        Assert.Equal(409, updateEx.HttpStatusCode);
        Assert.Equal(AuthorizationErrorCodes.PolicyConflict, revokeEx.Code);
        Assert.Equal(409, revokeEx.HttpStatusCode);

        var current = await service.ListPoliciesAsync(AppA);
        Assert.Equal(1L, current.Revision);
        var policy = Assert.Single(current.Policies);
        Assert.Equal(AuthorizationContractConstants.EffectPermit, policy.Effect);
        Assert.Equal(AuthorizationContractConstants.PolicyStatusActive, policy.Status);
    }

    [Fact]
    public async Task Mutations_WithNegativeExpectedRevision_ThrowPolicyInvalid422WithoutMutatingStore()
    {
        var store = new InMemoryResourcePolicyStore();
        var service = new ResourcePolicyManagementService(store, new ResourceAuthorizationCache());
        var created = await service.CreatePolicyAsync(CreateCommand(AppA));

        var createException = await Assert.ThrowsAsync<AuthorizationException>(() =>
            service.CreatePolicyAsync(CreateCommand(AppB, expectedRevision: -1L)));
        var updateException = await Assert.ThrowsAsync<AuthorizationException>(() =>
            service.UpdatePolicyAsync(new UpdateResourcePolicyCommand(
                AppA, created.Policy.Id, AuthorizationContractConstants.EffectDeny,
                AuthorizationContractConstants.DepartmentScopeGlobal, null,
                AuthorizationContractConstants.PolicyStatusActive, -1L, ActorId, "negative-update")));
        var revokeException = await Assert.ThrowsAsync<AuthorizationException>(() =>
            service.RevokePolicyAsync(new RevokeResourcePolicyCommand(AppA, created.Policy.Id, -1L, ActorId, "negative-revoke")));

        foreach (var exception in new[] { createException, updateException, revokeException })
        {
            Assert.Equal(AuthorizationErrorCodes.PolicyInvalid, exception.Code);
            Assert.Equal(422, exception.HttpStatusCode);
        }

        var current = await service.ListPoliciesAsync(AppA);
        Assert.Equal(1L, current.Revision);
        Assert.Equal(AuthorizationContractConstants.EffectPermit, Assert.Single(current.Policies).Effect);
    }

    [Fact]
    public async Task CreatePolicyAsync_InvalidFields_ThrowsPolicyInvalid422()
    {
        var store = new InMemoryResourcePolicyStore();
        var service = new ResourcePolicyManagementService(store, new ResourceAuthorizationCache());

        var invalidCommands = new[]
        {
            CreateCommand(AppA, resourceId: "order*"),
            CreateCommand(AppA, action: "delete"),
            CreateCommand(AppA, departmentScope: AuthorizationContractConstants.DepartmentScopeExactDepartment, departmentId: null),
            CreateCommand(AppA, departmentScope: AuthorizationContractConstants.DepartmentScopeGlobal, departmentId: DeptId),
            CreateCommand(AppA, subjectType: "user")
        };

        foreach (var command in invalidCommands)
        {
            var ex = await Assert.ThrowsAsync<AuthorizationException>(() => service.CreatePolicyAsync(command));
            Assert.Equal(AuthorizationErrorCodes.PolicyInvalid, ex.Code);
            Assert.Equal(422, ex.HttpStatusCode);
        }
    }

    [Fact]
    public async Task UpdateAndRevoke_MissingPolicy_ThrowPolicyNotFound404()
    {
        var store = new InMemoryResourcePolicyStore();
        var service = new ResourcePolicyManagementService(store, new ResourceAuthorizationCache());
        var missingId = Guid.NewGuid();

        var updateEx = await Assert.ThrowsAsync<AuthorizationException>(() =>
            service.UpdatePolicyAsync(new UpdateResourcePolicyCommand(
                ApplicationId: AppA,
                PolicyId: missingId,
                Effect: AuthorizationContractConstants.EffectDeny,
                DepartmentScope: AuthorizationContractConstants.DepartmentScopeGlobal,
                DepartmentId: null,
                Status: AuthorizationContractConstants.PolicyStatusActive,
                ExpectedRevision: 0L,
                ActorId: ActorId,
                CorrelationId: "corr-missing-update")));
        var revokeEx = await Assert.ThrowsAsync<AuthorizationException>(() =>
            service.RevokePolicyAsync(new RevokeResourcePolicyCommand(
                ApplicationId: AppA,
                PolicyId: missingId,
                ExpectedRevision: 0L,
                ActorId: ActorId,
                CorrelationId: "corr-missing-revoke")));

        Assert.Equal(AuthorizationErrorCodes.PolicyNotFound, updateEx.Code);
        Assert.Equal(404, updateEx.HttpStatusCode);
        Assert.Equal(AuthorizationErrorCodes.PolicyNotFound, revokeEx.Code);
        Assert.Equal(404, revokeEx.HttpStatusCode);
    }

    [Fact]
    public async Task CrossApplicationAccess_ReturnsNullOnGetAndThrowsPolicyNotFoundOnMutations()
    {
        var store = new InMemoryResourcePolicyStore();
        var service = new ResourcePolicyManagementService(store, new ResourceAuthorizationCache());

        var created = await service.CreatePolicyAsync(CreateCommand(AppA));

        var fetched = await service.GetByIdAsync(AppB, created.Policy.Id);
        Assert.Null(fetched);

        var updateEx = await Assert.ThrowsAsync<AuthorizationException>(() =>
            service.UpdatePolicyAsync(new UpdateResourcePolicyCommand(
                ApplicationId: AppB,
                PolicyId: created.Policy.Id,
                Effect: AuthorizationContractConstants.EffectDeny,
                DepartmentScope: AuthorizationContractConstants.DepartmentScopeGlobal,
                DepartmentId: null,
                Status: AuthorizationContractConstants.PolicyStatusActive,
                ExpectedRevision: 0L,
                ActorId: ActorId,
                CorrelationId: "corr-cross-update")));
        var revokeEx = await Assert.ThrowsAsync<AuthorizationException>(() =>
            service.RevokePolicyAsync(new RevokeResourcePolicyCommand(
                ApplicationId: AppB,
                PolicyId: created.Policy.Id,
                ExpectedRevision: 0L,
                ActorId: ActorId,
                CorrelationId: "corr-cross-revoke")));

        Assert.Equal(AuthorizationErrorCodes.PolicyNotFound, updateEx.Code);
        Assert.Equal(404, updateEx.HttpStatusCode);
        Assert.Equal(AuthorizationErrorCodes.PolicyNotFound, revokeEx.Code);
        Assert.Equal(404, revokeEx.HttpStatusCode);
    }

    private static CreateResourcePolicyCommand CreateCommand(
        Guid applicationId,
        string resourceType = AuthorizationContractConstants.ResourceTypePage,
        string resourceId = "order_list",
        string action = AuthorizationContractConstants.ActionRead,
        string effect = AuthorizationContractConstants.EffectPermit,
        string subjectType = AuthorizationContractConstants.SubjectTypeRole,
        string subjectId = "sales_employee",
        string departmentScope = AuthorizationContractConstants.DepartmentScopeGlobal,
        Guid? departmentId = null,
        long expectedRevision = 0L) =>
        new(
            ApplicationId: applicationId,
            ResourceType: resourceType,
            ResourceId: resourceId,
            Action: action,
            Effect: effect,
            SubjectType: subjectType,
            SubjectId: subjectId,
            DepartmentScope: departmentScope,
            DepartmentId: departmentId,
            ExpectedRevision: expectedRevision,
            ActorId: ActorId,
            CorrelationId: "corr-create");
}
