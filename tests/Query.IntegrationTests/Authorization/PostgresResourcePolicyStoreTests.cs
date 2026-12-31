using LowCodePlatform.Authorization.Application.Services;
using LowCodePlatform.Authorization.Contracts;
using LowCodePlatform.Authorization.Infrastructure.Persistence;
using LowCodePlatform.Query.IntegrationTests.Support;
using Npgsql;
using Xunit;

namespace LowCodePlatform.Query.IntegrationTests.Authorization;

public sealed class PostgresResourcePolicyStoreTests : IAsyncLifetime
{
    private readonly AuthorizationTestDatabase _database = new();
    private PostgresResourcePolicyStore _store = null!;

    public async Task InitializeAsync()
    {
        await _database.InitializeAsync(GetType());
        _store = new PostgresResourcePolicyStore(_database.ConnectionString);
    }

    public Task DisposeAsync() => _database.DisposeAsync();

    [PostgresFact]
    public async Task CreateUpdateRevoke_AtomicallyUpdatesRevisionAndAppendsAuditEvent()
    {
        var applicationId = await _database.CreateApplicationAsync(UniqueCode("app_crud"));
        var departmentId = await _database.CreateDepartmentAsync(UniqueCode("dept"), "CRUD测试部门");
        var actorId = Guid.NewGuid();

        Assert.Equal(0L, await _store.GetPolicyRevisionAsync(applicationId));

        var created = await _store.CreatePolicyAsync(new CreateResourcePolicyCommand(
            ApplicationId: applicationId,
            ResourceType: AuthorizationContractConstants.ResourceTypePage,
            ResourceId: "order_list",
            Action: AuthorizationContractConstants.ActionRead,
            Effect: AuthorizationContractConstants.EffectPermit,
            SubjectType: AuthorizationContractConstants.SubjectTypeRole,
            SubjectId: "sales_rep",
            DepartmentScope: AuthorizationContractConstants.DepartmentScopeGlobal,
            DepartmentId: null,
            ExpectedRevision: 0,
            ActorId: actorId,
            CorrelationId: "corr-create"));

        Assert.Equal(1L, created.Revision);
        Assert.Equal(1L, await _store.GetPolicyRevisionAsync(applicationId));
        Assert.Equal(AuthorizationContractConstants.PolicyStatusActive, created.Policy.Status);

        var createAudit = Assert.Single(await ListAuditEventsForPolicyAsync(created.Policy.Id));
        Assert.Equal(AuthorizationContractConstants.AuditEventResourcePolicyCreated, createAudit.Action);
        Assert.Equal(actorId, createAudit.PrincipalId);
        Assert.Equal("corr-create", createAudit.CorrelationId);
        Assert.Equal("ok", createAudit.Result);

        var updated = await _store.UpdatePolicyAsync(new UpdateResourcePolicyCommand(
            ApplicationId: applicationId,
            PolicyId: created.Policy.Id,
            Effect: AuthorizationContractConstants.EffectDeny,
            DepartmentScope: AuthorizationContractConstants.DepartmentScopeExactDepartment,
            DepartmentId: departmentId,
            Status: AuthorizationContractConstants.PolicyStatusActive,
            ExpectedRevision: 1,
            ActorId: actorId,
            CorrelationId: "corr-update"));

        Assert.Equal(2L, updated.Revision);
        Assert.Equal(2L, await _store.GetPolicyRevisionAsync(applicationId));
        Assert.Equal(AuthorizationContractConstants.EffectDeny, updated.Policy.Effect);
        Assert.Equal(AuthorizationContractConstants.DepartmentScopeExactDepartment, updated.Policy.DepartmentScope);
        Assert.Equal(departmentId, updated.Policy.DepartmentId);

        var revoked = await _store.RevokePolicyAsync(new RevokeResourcePolicyCommand(
            ApplicationId: applicationId,
            PolicyId: created.Policy.Id,
            ExpectedRevision: 2,
            ActorId: actorId,
            CorrelationId: "corr-revoke"));

        Assert.Equal(3L, revoked.Revision);
        Assert.Equal(3L, await _store.GetPolicyRevisionAsync(applicationId));
        Assert.Equal(AuthorizationContractConstants.PolicyStatusRevoked, revoked.Policy.Status);

        var persisted = await _store.GetByIdAsync(applicationId, created.Policy.Id);
        Assert.NotNull(persisted);
        Assert.Equal(AuthorizationContractConstants.PolicyStatusRevoked, persisted!.Status);

        var (activeRevision, activePolicies) = await _store.ListActivePoliciesAsync(
            applicationId,
            AuthorizationContractConstants.ResourceTypePage,
            "order_list",
            AuthorizationContractConstants.ActionRead,
            ["sales_rep"]);
        Assert.Equal(3L, activeRevision);
        Assert.Empty(activePolicies);

        var allEvents = await ListAuditEventsForPolicyAsync(created.Policy.Id);
        Assert.Equal(
            [
                AuthorizationContractConstants.AuditEventResourcePolicyCreated,
                AuthorizationContractConstants.AuditEventResourcePolicyUpdated,
                AuthorizationContractConstants.AuditEventResourcePolicyRevoked
            ],
            allEvents.Select(static e => e.Action));
    }

    [PostgresFact]
    public async Task Create_DuplicateKey_ThrowsPolicyConflict_WithoutBumpingRevision()
    {
        var applicationId = await _database.CreateApplicationAsync(UniqueCode("app_dup"));
        var departmentId = await _database.CreateDepartmentAsync(UniqueCode("dept"), "重复键测试部门");

        var globalCreate = new CreateResourcePolicyCommand(
            ApplicationId: applicationId,
            ResourceType: AuthorizationContractConstants.ResourceTypePage,
            ResourceId: "summary",
            Action: AuthorizationContractConstants.ActionRead,
            Effect: AuthorizationContractConstants.EffectPermit,
            SubjectType: AuthorizationContractConstants.SubjectTypeRole,
            SubjectId: "viewer",
            DepartmentScope: AuthorizationContractConstants.DepartmentScopeGlobal,
            DepartmentId: null,
            ExpectedRevision: 0,
            ActorId: null,
            CorrelationId: "corr-dup-global-1");
        await _store.CreatePolicyAsync(globalCreate);

        var globalDupEx = await Assert.ThrowsAsync<AuthorizationException>(() =>
            _store.CreatePolicyAsync(globalCreate with
            {
                ExpectedRevision = 1,
                CorrelationId = "corr-dup-global-2"
            }));
        Assert.Equal(AuthorizationErrorCodes.PolicyConflict, globalDupEx.Code);
        Assert.Equal(409, globalDupEx.HttpStatusCode);
        Assert.Equal(1L, await _store.GetPolicyRevisionAsync(applicationId));
        Assert.Single(await ListAuditEventsForApplicationAsync(applicationId));

        var deptCreate = new CreateResourcePolicyCommand(
            ApplicationId: applicationId,
            ResourceType: AuthorizationContractConstants.ResourceTypePage,
            ResourceId: "summary",
            Action: AuthorizationContractConstants.ActionRead,
            Effect: AuthorizationContractConstants.EffectPermit,
            SubjectType: AuthorizationContractConstants.SubjectTypeRole,
            SubjectId: "viewer",
            DepartmentScope: AuthorizationContractConstants.DepartmentScopeExactDepartment,
            DepartmentId: departmentId,
            ExpectedRevision: 1,
            ActorId: null,
            CorrelationId: "corr-dup-dept-1");
        await _store.CreatePolicyAsync(deptCreate);

        var deptDupEx = await Assert.ThrowsAsync<AuthorizationException>(() =>
            _store.CreatePolicyAsync(deptCreate with
            {
                ExpectedRevision = 2,
                CorrelationId = "corr-dup-dept-2"
            }));
        Assert.Equal(AuthorizationErrorCodes.PolicyConflict, deptDupEx.Code);
        Assert.Equal(409, deptDupEx.HttpStatusCode);
        Assert.Equal(2L, await _store.GetPolicyRevisionAsync(applicationId));
        Assert.Equal(2, (await ListAuditEventsForApplicationAsync(applicationId)).Count);
    }

    [PostgresFact]
    public async Task ExpectedRevisionMismatch_ThrowsPolicyConflict_WithoutSideEffects()
    {
        var applicationId = await _database.CreateApplicationAsync(UniqueCode("app_rev"));
        var created = await _store.CreatePolicyAsync(new CreateResourcePolicyCommand(
            ApplicationId: applicationId,
            ResourceType: AuthorizationContractConstants.ResourceTypePage,
            ResourceId: "report",
            Action: AuthorizationContractConstants.ActionRead,
            Effect: AuthorizationContractConstants.EffectPermit,
            SubjectType: AuthorizationContractConstants.SubjectTypeRole,
            SubjectId: "analyst",
            DepartmentScope: AuthorizationContractConstants.DepartmentScopeGlobal,
            DepartmentId: null,
            ExpectedRevision: 0,
            ActorId: null,
            CorrelationId: "corr-seed"));

        Assert.Equal(1L, created.Revision);

        var createEx = await Assert.ThrowsAsync<AuthorizationException>(() =>
            _store.CreatePolicyAsync(new CreateResourcePolicyCommand(
                ApplicationId: applicationId,
                ResourceType: AuthorizationContractConstants.ResourceTypePage,
                ResourceId: "other_report",
                Action: AuthorizationContractConstants.ActionRead,
                Effect: AuthorizationContractConstants.EffectPermit,
                SubjectType: AuthorizationContractConstants.SubjectTypeRole,
                SubjectId: "analyst",
                DepartmentScope: AuthorizationContractConstants.DepartmentScopeGlobal,
                DepartmentId: null,
                ExpectedRevision: 0,
                ActorId: null,
                CorrelationId: "corr-stale-create")));
        Assert.Equal(AuthorizationErrorCodes.PolicyConflict, createEx.Code);
        Assert.Equal(409, createEx.HttpStatusCode);

        var updateEx = await Assert.ThrowsAsync<AuthorizationException>(() =>
            _store.UpdatePolicyAsync(new UpdateResourcePolicyCommand(
                ApplicationId: applicationId,
                PolicyId: created.Policy.Id,
                Effect: AuthorizationContractConstants.EffectDeny,
                DepartmentScope: AuthorizationContractConstants.DepartmentScopeGlobal,
                DepartmentId: null,
                Status: AuthorizationContractConstants.PolicyStatusActive,
                ExpectedRevision: 0,
                ActorId: null,
                CorrelationId: "corr-stale-update")));
        Assert.Equal(AuthorizationErrorCodes.PolicyConflict, updateEx.Code);
        Assert.Equal(409, updateEx.HttpStatusCode);

        var revokeEx = await Assert.ThrowsAsync<AuthorizationException>(() =>
            _store.RevokePolicyAsync(new RevokeResourcePolicyCommand(
                ApplicationId: applicationId,
                PolicyId: created.Policy.Id,
                ExpectedRevision: 0,
                ActorId: null,
                CorrelationId: "corr-stale-revoke")));
        Assert.Equal(AuthorizationErrorCodes.PolicyConflict, revokeEx.Code);
        Assert.Equal(409, revokeEx.HttpStatusCode);

        var list = await _store.ListPoliciesByApplicationAsync(applicationId);
        Assert.Equal(1L, list.Revision);
        var persisted = Assert.Single(list.Policies);
        Assert.Equal(created.Policy.Id, persisted.Id);
        Assert.Equal(AuthorizationContractConstants.EffectPermit, persisted.Effect);
        Assert.Equal(AuthorizationContractConstants.PolicyStatusActive, persisted.Status);
        Assert.Single(await ListAuditEventsForApplicationAsync(applicationId));
    }

    [PostgresFact]
    public async Task NegativeExpectedRevision_IsRejectedForCreateUpdateAndRevokeWithoutSideEffects()
    {
        var applicationId = await _database.CreateApplicationAsync(UniqueCode("app_negative_rev"));
        var created = await _store.CreatePolicyAsync(new CreateResourcePolicyCommand(
            applicationId, AuthorizationContractConstants.ResourceTypePage, "existing_page",
            AuthorizationContractConstants.ActionRead, AuthorizationContractConstants.EffectPermit,
            AuthorizationContractConstants.SubjectTypeRole, "viewer",
            AuthorizationContractConstants.DepartmentScopeGlobal, null, 0, null, "negative-seed"));

        var createException = await Assert.ThrowsAsync<AuthorizationException>(() =>
            _store.CreatePolicyAsync(new CreateResourcePolicyCommand(
                applicationId, AuthorizationContractConstants.ResourceTypePage, "new_page",
                AuthorizationContractConstants.ActionRead, AuthorizationContractConstants.EffectPermit,
                AuthorizationContractConstants.SubjectTypeRole, "viewer",
                AuthorizationContractConstants.DepartmentScopeGlobal, null, -1, null, "negative-create")));
        var updateException = await Assert.ThrowsAsync<AuthorizationException>(() =>
            _store.UpdatePolicyAsync(new UpdateResourcePolicyCommand(
                applicationId, created.Policy.Id, AuthorizationContractConstants.EffectDeny,
                AuthorizationContractConstants.DepartmentScopeGlobal, null,
                AuthorizationContractConstants.PolicyStatusActive, -1, null, "negative-update")));
        var revokeException = await Assert.ThrowsAsync<AuthorizationException>(() =>
            _store.RevokePolicyAsync(new RevokeResourcePolicyCommand(
                applicationId, created.Policy.Id, -1, null, "negative-revoke")));

        foreach (var exception in new[] { createException, updateException, revokeException })
        {
            Assert.Equal(AuthorizationErrorCodes.PolicyInvalid, exception.Code);
            Assert.Equal(422, exception.HttpStatusCode);
        }

        Assert.Equal(1L, await _store.GetPolicyRevisionAsync(applicationId));
        var policies = await _store.ListPoliciesByApplicationAsync(applicationId);
        Assert.Equal(AuthorizationContractConstants.EffectPermit, Assert.Single(policies.Policies).Effect);
        Assert.Single(await ListAuditEventsForApplicationAsync(applicationId));
    }

    [PostgresFact]
    public async Task ConcurrentMutations_SerializeCleanly_WithMonotonicRevisions()
    {
        var applicationId = await _database.CreateApplicationAsync(UniqueCode("app_conc"));

        var task1 = AttemptCreateAsync(new CreateResourcePolicyCommand(
            ApplicationId: applicationId,
            ResourceType: AuthorizationContractConstants.ResourceTypePage,
            ResourceId: "page_1",
            Action: AuthorizationContractConstants.ActionRead,
            Effect: AuthorizationContractConstants.EffectPermit,
            SubjectType: AuthorizationContractConstants.SubjectTypeRole,
            SubjectId: "role_1",
            DepartmentScope: AuthorizationContractConstants.DepartmentScopeGlobal,
            DepartmentId: null,
            ExpectedRevision: 0,
            ActorId: null,
            CorrelationId: "corr-conc-1"));

        var task2 = AttemptCreateAsync(new CreateResourcePolicyCommand(
            ApplicationId: applicationId,
            ResourceType: AuthorizationContractConstants.ResourceTypePage,
            ResourceId: "page_2",
            Action: AuthorizationContractConstants.ActionRead,
            Effect: AuthorizationContractConstants.EffectPermit,
            SubjectType: AuthorizationContractConstants.SubjectTypeRole,
            SubjectId: "role_2",
            DepartmentScope: AuthorizationContractConstants.DepartmentScopeGlobal,
            DepartmentId: null,
            ExpectedRevision: 0,
            ActorId: null,
            CorrelationId: "corr-conc-2"));

        var results = await Task.WhenAll(task1, task2);

        var succeeded = Assert.Single(results, static r => r.Result is not null);
        var conflicted = Assert.Single(results, static r => r.Exception is not null);

        Assert.Equal(1L, succeeded.Result!.Revision);
        Assert.Equal(AuthorizationErrorCodes.PolicyConflict, conflicted.Exception!.Code);
        Assert.Equal(409, conflicted.Exception.HttpStatusCode);

        var list = await _store.ListPoliciesByApplicationAsync(applicationId);
        Assert.Equal(1L, list.Revision);
        Assert.Single(list.Policies);
        Assert.Single(await ListAuditEventsForApplicationAsync(applicationId));
    }

    [PostgresFact]
    public async Task CrossApplicationIsolation_EnforcedOnGetUpdateRevokeAndList()
    {
        var appA = await _database.CreateApplicationAsync(UniqueCode("app_a"));
        var appB = await _database.CreateApplicationAsync(UniqueCode("app_b"));

        var created = await _store.CreatePolicyAsync(new CreateResourcePolicyCommand(
            ApplicationId: appA,
            ResourceType: AuthorizationContractConstants.ResourceTypePage,
            ResourceId: "shared_name",
            Action: AuthorizationContractConstants.ActionRead,
            Effect: AuthorizationContractConstants.EffectPermit,
            SubjectType: AuthorizationContractConstants.SubjectTypeRole,
            SubjectId: "viewer",
            DepartmentScope: AuthorizationContractConstants.DepartmentScopeGlobal,
            DepartmentId: null,
            ExpectedRevision: 0,
            ActorId: null,
            CorrelationId: "corr-iso-create"));

        Assert.Null(await _store.GetByIdAsync(appB, created.Policy.Id));

        var appBList = await _store.ListPoliciesByApplicationAsync(appB);
        Assert.Equal(0L, appBList.Revision);
        Assert.Empty(appBList.Policies);

        var (appBRev, appBActive) = await _store.ListActivePoliciesAsync(
            appB,
            AuthorizationContractConstants.ResourceTypePage,
            "shared_name",
            AuthorizationContractConstants.ActionRead,
            ["viewer"]);
        Assert.Equal(0L, appBRev);
        Assert.Empty(appBActive);

        var updateEx = await Assert.ThrowsAsync<AuthorizationException>(() =>
            _store.UpdatePolicyAsync(new UpdateResourcePolicyCommand(
                ApplicationId: appB,
                PolicyId: created.Policy.Id,
                Effect: AuthorizationContractConstants.EffectDeny,
                DepartmentScope: AuthorizationContractConstants.DepartmentScopeGlobal,
                DepartmentId: null,
                Status: AuthorizationContractConstants.PolicyStatusActive,
                ExpectedRevision: 0,
                ActorId: null,
                CorrelationId: "corr-iso-update")));
        Assert.Equal(AuthorizationErrorCodes.PolicyNotFound, updateEx.Code);
        Assert.Equal(404, updateEx.HttpStatusCode);

        var revokeEx = await Assert.ThrowsAsync<AuthorizationException>(() =>
            _store.RevokePolicyAsync(new RevokeResourcePolicyCommand(
                ApplicationId: appB,
                PolicyId: created.Policy.Id,
                ExpectedRevision: 0,
                ActorId: null,
                CorrelationId: "corr-iso-revoke")));
        Assert.Equal(AuthorizationErrorCodes.PolicyNotFound, revokeEx.Code);
        Assert.Equal(404, revokeEx.HttpStatusCode);

        Assert.Equal(0L, await _store.GetPolicyRevisionAsync(appB));
        var appAPersisted = await _store.GetByIdAsync(appA, created.Policy.Id);
        Assert.NotNull(appAPersisted);
        Assert.Equal(AuthorizationContractConstants.EffectPermit, appAPersisted!.Effect);
        Assert.Equal(AuthorizationContractConstants.PolicyStatusActive, appAPersisted.Status);
    }

    [PostgresFact]
    public async Task MultiDepartmentExactScope_EvaluatedWithRealPostgresPrincipalDirectory()
    {
        var applicationId = await _database.CreateApplicationAsync(UniqueCode("app_dept"));
        var deptA = await _database.CreateDepartmentAsync(UniqueCode("dept_a"), "部门A");
        var deptB = await _database.CreateDepartmentAsync(UniqueCode("dept_b"), "部门B");
        var deptC = await _database.CreateDepartmentAsync(UniqueCode("dept_c"), "未授权部门C");

        var salesRole = UniqueCode("sales_emp");
        var financeRole = UniqueCode("finance_emp");
        await _database.CreateRoleAsync(salesRole, "销售员工");
        await _database.CreateRoleAsync(financeRole, "财务员工");

        var principalId = await _database.CreatePrincipalAsync(
            UniqueCode("multi_user"),
            apiKeyHash: null,
            isActive: true,
            departmentId: deptA);
        await _database.UpsertMembershipAsync(principalId, deptA, isPrimary: true, isActive: true);
        await _database.UpsertMembershipAsync(principalId, deptB, isPrimary: false, isActive: true);
        await _database.AssignRoleAsync(principalId, salesRole, deptA);
        await _database.AssignRoleAsync(principalId, financeRole, deptB);

        // exact_department permit for Dept A on page "dept_a_only".
        await _store.CreatePolicyAsync(new CreateResourcePolicyCommand(
            ApplicationId: applicationId,
            ResourceType: AuthorizationContractConstants.ResourceTypePage,
            ResourceId: "dept_a_only",
            Action: AuthorizationContractConstants.ActionRead,
            Effect: AuthorizationContractConstants.EffectPermit,
            SubjectType: AuthorizationContractConstants.SubjectTypeRole,
            SubjectId: salesRole,
            DepartmentScope: AuthorizationContractConstants.DepartmentScopeExactDepartment,
            DepartmentId: deptA,
            ExpectedRevision: 0,
            ActorId: null,
            CorrelationId: "corr-dept-1"));

        // global permit + exact_department deny for Dept A on page "dept_a_denied".
        await _store.CreatePolicyAsync(new CreateResourcePolicyCommand(
            ApplicationId: applicationId,
            ResourceType: AuthorizationContractConstants.ResourceTypePage,
            ResourceId: "dept_a_denied",
            Action: AuthorizationContractConstants.ActionRead,
            Effect: AuthorizationContractConstants.EffectPermit,
            SubjectType: AuthorizationContractConstants.SubjectTypeRole,
            SubjectId: salesRole,
            DepartmentScope: AuthorizationContractConstants.DepartmentScopeGlobal,
            DepartmentId: null,
            ExpectedRevision: 1,
            ActorId: null,
            CorrelationId: "corr-dept-2"));
        await _store.CreatePolicyAsync(new CreateResourcePolicyCommand(
            ApplicationId: applicationId,
            ResourceType: AuthorizationContractConstants.ResourceTypePage,
            ResourceId: "dept_a_denied",
            Action: AuthorizationContractConstants.ActionRead,
            Effect: AuthorizationContractConstants.EffectPermit,
            SubjectType: AuthorizationContractConstants.SubjectTypeRole,
            SubjectId: financeRole,
            DepartmentScope: AuthorizationContractConstants.DepartmentScopeGlobal,
            DepartmentId: null,
            ExpectedRevision: 2,
            ActorId: null,
            CorrelationId: "corr-dept-3"));
        await _store.CreatePolicyAsync(new CreateResourcePolicyCommand(
            ApplicationId: applicationId,
            ResourceType: AuthorizationContractConstants.ResourceTypePage,
            ResourceId: "dept_a_denied",
            Action: AuthorizationContractConstants.ActionRead,
            Effect: AuthorizationContractConstants.EffectDeny,
            SubjectType: AuthorizationContractConstants.SubjectTypeRole,
            SubjectId: salesRole,
            DepartmentScope: AuthorizationContractConstants.DepartmentScopeExactDepartment,
            DepartmentId: deptA,
            ExpectedRevision: 3,
            ActorId: null,
            CorrelationId: "corr-dept-4"));

        var pdp = new DefaultResourceAuthorizationPdp(_store);
        var contextDeptA = await _database.Principals.GetByIdAsync(principalId, deptA);
        var contextDeptB = await _database.Principals.GetByIdAsync(principalId, deptB);
        Assert.NotNull(contextDeptA);
        Assert.NotNull(contextDeptB);
        Assert.Equal(deptA, contextDeptA!.ActiveDepartmentId);
        Assert.Equal([salesRole], contextDeptA.RoleCodes);
        Assert.Equal(deptB, contextDeptB!.ActiveDepartmentId);
        Assert.Equal([financeRole], contextDeptB.RoleCodes);

        // exact_department permit for Dept A -> Permit when active=Dept A, NotApplicable when active=Dept B.
        var deptAOnlyResource = new AuthorizationResource(applicationId, AuthorizationContractConstants.ResourceTypePage, "dept_a_only");
        var d1 = await pdp.EvaluateAsync(new ResourceAuthorizationRequest(contextDeptA, deptAOnlyResource, AuthorizationContractConstants.ActionRead, "c1"));
        var d2 = await pdp.EvaluateAsync(new ResourceAuthorizationRequest(contextDeptB, deptAOnlyResource, AuthorizationContractConstants.ActionRead, "c2"));
        Assert.Equal(AuthorizationDecisionType.Permit, d1.Decision);
        Assert.Equal(AuthorizationDecisionType.NotApplicable, d2.Decision);

        // exact_department deny for Dept A + global permit -> Deny when active=Dept A, Permit when active=Dept B.
        var deptADeniedResource = new AuthorizationResource(applicationId, AuthorizationContractConstants.ResourceTypePage, "dept_a_denied");
        var d3 = await pdp.EvaluateAsync(new ResourceAuthorizationRequest(contextDeptA, deptADeniedResource, AuthorizationContractConstants.ActionRead, "c3"));
        var d4 = await pdp.EvaluateAsync(new ResourceAuthorizationRequest(contextDeptB, deptADeniedResource, AuthorizationContractConstants.ActionRead, "c4"));
        Assert.Equal(AuthorizationDecisionType.Deny, d3.Decision);
        Assert.Contains(AuthorizationContractConstants.ReasonDenyPolicyMatched, d3.ReasonCodes);
        Assert.Equal(AuthorizationDecisionType.Permit, d4.Decision);

        // Switching active dept to unowned Dept C -> AuthorizationException (AUTH_DEPARTMENT_FORBIDDEN).
        var forbidden = await Assert.ThrowsAsync<AuthorizationException>(
            () => _database.Principals.GetByIdAsync(principalId, deptC));
        Assert.Equal(AuthorizationErrorCodes.DepartmentForbidden, forbidden.Code);
        Assert.Equal(403, forbidden.HttpStatusCode);
    }

    [PostgresFact]
    public async Task CaseSensitiveMatching_InPostgres()
    {
        var applicationId = await _database.CreateApplicationAsync(UniqueCode("app_case"));
        var roleCode = UniqueCode("role_case");

        await _store.CreatePolicyAsync(new CreateResourcePolicyCommand(
            ApplicationId: applicationId,
            ResourceType: AuthorizationContractConstants.ResourceTypePage,
            ResourceId: "Sales",
            Action: AuthorizationContractConstants.ActionRead,
            Effect: AuthorizationContractConstants.EffectPermit,
            SubjectType: AuthorizationContractConstants.SubjectTypeRole,
            SubjectId: roleCode,
            DepartmentScope: AuthorizationContractConstants.DepartmentScopeGlobal,
            DepartmentId: null,
            ExpectedRevision: 0,
            ActorId: null,
            CorrelationId: "corr-case"));

        var (_, upperMatches) = await _store.ListActivePoliciesAsync(
            applicationId,
            AuthorizationContractConstants.ResourceTypePage,
            "Sales",
            AuthorizationContractConstants.ActionRead,
            [roleCode]);
        var (_, lowerMatches) = await _store.ListActivePoliciesAsync(
            applicationId,
            AuthorizationContractConstants.ResourceTypePage,
            "sales",
            AuthorizationContractConstants.ActionRead,
            [roleCode]);

        Assert.Single(upperMatches);
        Assert.Empty(lowerMatches);

        var pdp = new DefaultResourceAuthorizationPdp(_store);
        var principal = new PrincipalContext(
            PrincipalId: Guid.NewGuid(),
            Username: "case.user",
            DisplayName: "Case User",
            ActiveDepartmentId: null,
            RoleCodes: [roleCode],
            ManagedDepartmentIds: [],
            IsActive: true);

        var upperDecision = await pdp.EvaluateAsync(new ResourceAuthorizationRequest(
            principal,
            new AuthorizationResource(applicationId, AuthorizationContractConstants.ResourceTypePage, "Sales"),
            AuthorizationContractConstants.ActionRead,
            "corr-case-upper"));
        var lowerDecision = await pdp.EvaluateAsync(new ResourceAuthorizationRequest(
            principal,
            new AuthorizationResource(applicationId, AuthorizationContractConstants.ResourceTypePage, "sales"),
            AuthorizationContractConstants.ActionRead,
            "corr-case-lower"));

        Assert.Equal(AuthorizationDecisionType.Permit, upperDecision.Decision);
        Assert.Equal(AuthorizationDecisionType.NotApplicable, lowerDecision.Decision);
    }

    [PostgresFact]
    public async Task EntityAccessPolicy_UnchangedByResourcePolicy()
    {
        var appEntityOnly = await _database.CreateApplicationAsync(UniqueCode("app_ent"));
        var appResourceOnly = await _database.CreateApplicationAsync(UniqueCode("app_res"));
        var roleCode = UniqueCode("role_iso");

        await _database.Policies.SavePolicyAsync(new EntityAccessPolicy(
            Id: Guid.NewGuid(),
            ApplicationId: appEntityOnly,
            EntityCode: "sales_order",
            RoleCode: roleCode,
            Effect: AuthorizationContractConstants.EffectPermit,
            RecordScope: RecordScopeAst.All(),
            FieldPolicies: new Dictionary<string, FieldPolicyRule>(StringComparer.Ordinal),
            AllowAggregate: true,
            Priority: 10,
            IsActive: true));

        var pdp = new DefaultResourceAuthorizationPdp(_store);
        var principal = new PrincipalContext(
            PrincipalId: Guid.NewGuid(),
            Username: "iso.user",
            DisplayName: "Isolation User",
            ActiveDepartmentId: null,
            RoleCodes: [roleCode],
            ManagedDepartmentIds: [],
            IsActive: true);

        // Entity access policy must NOT grant application.access or page.read.
        var appAccessDecision = await pdp.EvaluateAsync(new ResourceAuthorizationRequest(
            principal,
            new AuthorizationResource(appEntityOnly, AuthorizationContractConstants.ResourceTypeApplication, appEntityOnly.ToString("D")),
            AuthorizationContractConstants.ActionAccess,
            "corr-ent-app"));
        var pageReadDecision = await pdp.EvaluateAsync(new ResourceAuthorizationRequest(
            principal,
            new AuthorizationResource(appEntityOnly, AuthorizationContractConstants.ResourceTypePage, "sales_order"),
            AuthorizationContractConstants.ActionRead,
            "corr-ent-page"));
        Assert.Equal(AuthorizationDecisionType.NotApplicable, appAccessDecision.Decision);
        Assert.Equal(AuthorizationDecisionType.NotApplicable, pageReadDecision.Decision);

        // Resource policies must NOT create or alter entity access policies.
        await _store.CreatePolicyAsync(new CreateResourcePolicyCommand(
            ApplicationId: appResourceOnly,
            ResourceType: AuthorizationContractConstants.ResourceTypeApplication,
            ResourceId: appResourceOnly.ToString("D"),
            Action: AuthorizationContractConstants.ActionAccess,
            Effect: AuthorizationContractConstants.EffectPermit,
            SubjectType: AuthorizationContractConstants.SubjectTypeRole,
            SubjectId: roleCode,
            DepartmentScope: AuthorizationContractConstants.DepartmentScopeGlobal,
            DepartmentId: null,
            ExpectedRevision: 0,
            ActorId: null,
            CorrelationId: "corr-res-app"));
        await _store.CreatePolicyAsync(new CreateResourcePolicyCommand(
            ApplicationId: appResourceOnly,
            ResourceType: AuthorizationContractConstants.ResourceTypePage,
            ResourceId: "sales_order",
            Action: AuthorizationContractConstants.ActionRead,
            Effect: AuthorizationContractConstants.EffectPermit,
            SubjectType: AuthorizationContractConstants.SubjectTypeRole,
            SubjectId: roleCode,
            DepartmentScope: AuthorizationContractConstants.DepartmentScopeGlobal,
            DepartmentId: null,
            ExpectedRevision: 1,
            ActorId: null,
            CorrelationId: "corr-res-page"));

        var resAppDecision = await pdp.EvaluateAsync(new ResourceAuthorizationRequest(
            principal,
            new AuthorizationResource(appResourceOnly, AuthorizationContractConstants.ResourceTypeApplication, appResourceOnly.ToString("D")),
            AuthorizationContractConstants.ActionAccess,
            "corr-res-eval-app"));
        var resPageDecision = await pdp.EvaluateAsync(new ResourceAuthorizationRequest(
            principal,
            new AuthorizationResource(appResourceOnly, AuthorizationContractConstants.ResourceTypePage, "sales_order"),
            AuthorizationContractConstants.ActionRead,
            "corr-res-eval-page"));
        Assert.Equal(AuthorizationDecisionType.Permit, resAppDecision.Decision);
        Assert.Equal(AuthorizationDecisionType.Permit, resPageDecision.Decision);

        Assert.Empty(await _database.Policies.ListPoliciesAsync(appResourceOnly, "sales_order", [roleCode]));
        Assert.Single(await _database.Policies.ListPoliciesAsync(appEntityOnly, "sales_order", [roleCode]));
    }

    private async Task<(ResourcePolicyMutationResult? Result, AuthorizationException? Exception)> AttemptCreateAsync(
        CreateResourcePolicyCommand command)
    {
        try
        {
            return (await _store.CreatePolicyAsync(command), null);
        }
        catch (AuthorizationException ex)
        {
            return (null, ex);
        }
    }

    private async Task<IReadOnlyList<(Guid? PrincipalId, string Action, string? Result, string? CorrelationId)>>
        ListAuditEventsForPolicyAsync(Guid policyId)
    {
        var events = new List<(Guid?, string, string?, string?)>();
        await using var connection = await _database.OpenConnectionAsync();
        await using var command = new NpgsqlCommand(
            """
            SELECT principal_id, action, result, correlation_id
            FROM auth.audit_event
            WHERE details->>'policy_id' = @policy_id
            ORDER BY occurred_at ASC, id ASC
            """,
            connection);
        command.Parameters.AddWithValue("policy_id", policyId.ToString("D"));
        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            events.Add((
                reader.IsDBNull(0) ? null : reader.GetGuid(0),
                reader.GetString(1),
                reader.IsDBNull(2) ? null : reader.GetString(2),
                reader.IsDBNull(3) ? null : reader.GetString(3)));
        }

        return events;
    }

    private async Task<IReadOnlyList<(Guid? PrincipalId, string Action, string? Result, string? CorrelationId)>>
        ListAuditEventsForApplicationAsync(Guid applicationId)
    {
        var events = new List<(Guid?, string, string?, string?)>();
        await using var connection = await _database.OpenConnectionAsync();
        await using var command = new NpgsqlCommand(
            """
            SELECT principal_id, action, result, correlation_id
            FROM auth.audit_event
            WHERE details->>'application_id' = @application_id
            ORDER BY occurred_at ASC, id ASC
            """,
            connection);
        command.Parameters.AddWithValue("application_id", applicationId.ToString("D"));
        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            events.Add((
                reader.IsDBNull(0) ? null : reader.GetGuid(0),
                reader.GetString(1),
                reader.IsDBNull(2) ? null : reader.GetString(2),
                reader.IsDBNull(3) ? null : reader.GetString(3)));
        }

        return events;
    }

    private static string UniqueCode(string prefix) => $"{prefix}_{Guid.NewGuid():N}"[..Math.Min(prefix.Length + 13, 32)];
}
