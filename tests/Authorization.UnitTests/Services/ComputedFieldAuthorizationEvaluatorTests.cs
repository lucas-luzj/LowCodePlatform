using LowCodePlatform.Authorization.Application.Abstractions;
using LowCodePlatform.Authorization.Application.Services;
using LowCodePlatform.Authorization.Contracts;
using Xunit;

namespace LowCodePlatform.Authorization.UnitTests.Services;

public sealed class ComputedFieldAuthorizationEvaluatorTests
{
    private static readonly Guid PrincipalId = Guid.Parse("11111111-1111-4111-8111-111111111111");
    private static readonly Guid ApplicationId = Guid.Parse("22222222-2222-4222-8222-222222222222");
    private static readonly Guid ActiveDepartmentId = Guid.Parse("33333333-3333-4333-8333-333333333333");

    [Fact]
    public async Task EvaluateAsync_AllowsOnlyWhenRootIsReadableAndEveryDependencyIsReadableAndComputable()
    {
        var fieldPolicies = new Dictionary<string, FieldPolicyRule>(StringComparer.Ordinal)
        {
            ["order_total"] = new(FieldPermissionLevel.Read, Usages: ["read"]),
            ["quantity"] = new(FieldPermissionLevel.Read, Usages: ["read", "compute"]),
            ["unit_price"] = new(FieldPermissionLevel.Edit, Usages: ["read", "compute"])
        };
        var fixture = CreateFixture(fieldPolicies);

        var result = await fixture.Evaluator.EvaluateAsync(CreateRequest());

        Assert.True(result.Allowed);
        Assert.Null(result.ErrorCode);
        Assert.Equal(7, result.PolicyRevision);
        Assert.Equal(RecordScopeAst.KindCurrentDepartment, result.RecordScope.Kind);
        Assert.Equal(1, fixture.Pdp.CallCount);
        Assert.Equal(AuthorizationContractConstants.ActionRead, fixture.Pdp.LastRequest?.Action);
        Assert.False(fixture.Pdp.LastRequest?.RequireAggregate);
    }

    [Theory]
    [InlineData(FieldPermissionLevel.Hidden)]
    [InlineData(FieldPermissionLevel.WriteOnly)]
    [InlineData(FieldPermissionLevel.Masked)]
    public async Task EvaluateAsync_RejectsNonComputableDependencyLevels(FieldPermissionLevel level)
    {
        var fixture = CreateFixture(new Dictionary<string, FieldPolicyRule>(StringComparer.Ordinal)
        {
            ["order_total"] = new(FieldPermissionLevel.Read, Usages: ["read"]),
            ["quantity"] = new(level, Usages: ["read", "compute"])
        });

        var result = await fixture.Evaluator.EvaluateAsync(CreateRequest());

        Assert.False(result.Allowed);
        Assert.Equal("COMPUTED_FIELD_USAGE_FORBIDDEN", result.ErrorCode);
        Assert.Empty(result.RecordScope.DepartmentIds ?? []);
    }

    [Fact]
    public async Task EvaluateAsync_RequiresReadAndComputeAsIndependentUsages()
    {
        var noRead = CreateFixture(new Dictionary<string, FieldPolicyRule>(StringComparer.Ordinal)
        {
            ["order_total"] = new(FieldPermissionLevel.Read, Usages: ["read"]),
            ["quantity"] = new(FieldPermissionLevel.Read, Usages: ["compute"])
        });
        var noCompute = CreateFixture(new Dictionary<string, FieldPolicyRule>(StringComparer.Ordinal)
        {
            ["order_total"] = new(FieldPermissionLevel.Read, Usages: ["read"]),
            ["quantity"] = new(FieldPermissionLevel.Read, Usages: ["read"])
        });

        var readDenied = await noRead.Evaluator.EvaluateAsync(CreateRequest());
        var computeDenied = await noCompute.Evaluator.EvaluateAsync(CreateRequest());

        Assert.False(readDenied.Allowed);
        Assert.False(computeDenied.Allowed);
        Assert.Equal("COMPUTED_FIELD_USAGE_FORBIDDEN", readDenied.ErrorCode);
        Assert.Equal("COMPUTED_FIELD_USAGE_FORBIDDEN", computeDenied.ErrorCode);
    }

    [Fact]
    public async Task EvaluateAsync_RequiresRootFieldReadPermission()
    {
        var fixture = CreateFixture(new Dictionary<string, FieldPolicyRule>(StringComparer.Ordinal)
        {
            ["order_total"] = new(FieldPermissionLevel.Read, Usages: ["compute"]),
            ["quantity"] = new(FieldPermissionLevel.Read, Usages: ["read", "compute"])
        });

        var result = await fixture.Evaluator.EvaluateAsync(CreateRequest());

        Assert.False(result.Allowed);
        Assert.Equal("COMPUTED_FIELD_USAGE_FORBIDDEN", result.ErrorCode);
    }

    [Fact]
    public async Task EvaluateAsync_PreservesLegacyNullUsagesCompatibility()
    {
        var fixture = CreateFixture(new Dictionary<string, FieldPolicyRule>(StringComparer.Ordinal)
        {
            ["order_total"] = new(FieldPermissionLevel.Read),
            ["quantity"] = new(FieldPermissionLevel.Edit),
            ["unit_price"] = new(FieldPermissionLevel.Read)
        });

        var result = await fixture.Evaluator.EvaluateAsync(CreateRequest());

        Assert.True(result.Allowed);
    }

    [Fact]
    public async Task EvaluateAsync_AggregateRequiresPdpAggregatePermissionAndReturnsRecordScope()
    {
        var scope = RecordScopeAst.SpecificDepartments([ActiveDepartmentId]);
        var fixture = CreateFixture(
            new Dictionary<string, FieldPolicyRule>(StringComparer.Ordinal)
            {
                ["order_total"] = new(FieldPermissionLevel.Read, Usages: ["read"]),
                ["quantity"] = new(FieldPermissionLevel.Read, Usages: ["read", "compute"])
            },
            allowAggregate: true,
            recordScope: scope);

        var allowed = await fixture.Evaluator.EvaluateAsync(CreateRequest(requiresAggregate: true));

        Assert.True(allowed.Allowed);
        Assert.True(fixture.Pdp.LastRequest?.RequireAggregate);
        Assert.Equal(RecordScopeAst.KindSpecificDepartments, allowed.RecordScope.Kind);
        Assert.Equal(new[] { ActiveDepartmentId }, allowed.RecordScope.DepartmentIds);

        var deniedFixture = CreateFixture(
            new Dictionary<string, FieldPolicyRule>(StringComparer.Ordinal)
            {
                ["order_total"] = new(FieldPermissionLevel.Read, Usages: ["read"]),
                ["quantity"] = new(FieldPermissionLevel.Read, Usages: ["read", "compute"])
            },
            allowAggregate: false);
        var denied = await deniedFixture.Evaluator.EvaluateAsync(CreateRequest(requiresAggregate: true));

        Assert.False(denied.Allowed);
        Assert.Equal("COMPUTED_FIELD_DEPENDENCY_FORBIDDEN", denied.ErrorCode);
    }

    [Fact]
    public async Task EvaluateAsync_RequiresApplicationAccessBeforeEntityAndFieldPolicyChecks()
    {
        var store = new FakePolicyStore(7);
        var pdp = new FakePdp(CreatePermitDecision());
        var evaluator = CreateEvaluator(store, pdp, new ComputedFieldAuthorizationCache(), applicationAllowed: false);

        var result = await evaluator.EvaluateAsync(CreateRequest());

        Assert.False(result.Allowed);
        Assert.Equal("COMPUTED_FIELD_DEPENDENCY_FORBIDDEN", result.ErrorCode);
        Assert.Equal(0, pdp.CallCount);
    }

    [Fact]
    public async Task EvaluateAsync_FailsClosedWhenPolicyRevisionChangesDuringEvaluation()
    {
        var store = new FakePolicyStore(7);
        var pdp = new FakePdp(CreatePermitDecision());
        pdp.OnEvaluate = () => store.Revision = 8;
        var evaluator = CreateEvaluator(store, pdp, new ComputedFieldAuthorizationCache());

        var result = await evaluator.EvaluateAsync(CreateRequest());

        Assert.False(result.Allowed);
        Assert.Equal("COMPUTED_FIELD_DEPENDENCY_FORBIDDEN", result.ErrorCode);
        Assert.Equal(8, result.PolicyRevision);
        Assert.False((await evaluator.EvaluateAsync(CreateRequest())).Allowed);
        Assert.Equal(2, pdp.CallCount);
    }

    [Fact]
    public async Task EvaluateAsync_CachesOnlyByCompleteIdentityAndCurrentPolicyRevision()
    {
        var store = new FakePolicyStore(7);
        var pdp = new FakePdp(CreatePermitDecision());
        var evaluator = CreateEvaluator(store, pdp, new ComputedFieldAuthorizationCache());
        var request = CreateRequest();

        var first = await evaluator.EvaluateAsync(request);
        var cached = await evaluator.EvaluateAsync(request);
        var otherPrincipal = await evaluator.EvaluateAsync(request with
        {
            Principal = request.Principal with { PrincipalId = Guid.NewGuid() }
        });
        var otherDepartment = await evaluator.EvaluateAsync(request with
        {
            Principal = request.Principal with { ActiveDepartmentId = Guid.NewGuid() }
        });
        var otherDefinition = await evaluator.EvaluateAsync(request with { DefinitionVersion = 2 });
        var otherClosure = await evaluator.EvaluateAsync(request with
        {
            DependencyClosureFieldIds = ["quantity", "discount_rate"]
        });
        var otherApplicationCode = await evaluator.EvaluateAsync(request with
        {
            ApplicationCode = "sales_archive"
        });
        var roleCaseVariant = await evaluator.EvaluateAsync(request with
        {
            Principal = request.Principal with { RoleCodes = ["Sales"] }
        });

        store.Revision++;
        var afterPolicyChange = await evaluator.EvaluateAsync(request);

        Assert.True(first.Allowed);
        Assert.True(cached.Allowed);
        Assert.True(otherPrincipal.Allowed);
        Assert.True(otherDepartment.Allowed);
        Assert.True(otherDefinition.Allowed);
        Assert.True(otherClosure.Allowed);
        Assert.True(otherApplicationCode.Allowed);
        Assert.True(roleCaseVariant.Allowed);
        Assert.True(afterPolicyChange.Allowed);
        Assert.Equal(8, pdp.CallCount);
    }

    [Fact]
    public async Task EvaluateAsync_RevokesCacheHitWhenPolicyRevisionChangesBetweenReads()
    {
        var store = new FakePolicyStore(7);
        var pdp = new FakePdp(CreatePermitDecision());
        var evaluator = CreateEvaluator(store, pdp, new ComputedFieldAuthorizationCache());
        var request = CreateRequest();

        var warm = await evaluator.EvaluateAsync(request);
        Assert.True(warm.Allowed);
        Assert.Equal(1, pdp.CallCount);

        // The next request sees revision 7 before cache lookup and revision 8 immediately after it.
        store.RevisionProvider = readNumber => readNumber == 3 ? 7 : 8;
        var staleHit = await evaluator.EvaluateAsync(request);

        Assert.False(staleHit.Allowed);
        Assert.Equal("COMPUTED_FIELD_DEPENDENCY_FORBIDDEN", staleHit.ErrorCode);
        Assert.Equal(8, staleHit.PolicyRevision);
        Assert.Equal(1, pdp.CallCount);
    }

    [Fact]
    public async Task EvaluateAsync_RejectsMalformedOrUntrustedClosureInputWithoutCallingPdp()
    {
        var fixture = CreateFixture(new Dictionary<string, FieldPolicyRule>(StringComparer.Ordinal));

        var duplicate = await fixture.Evaluator.EvaluateAsync(
            CreateRequest() with { DependencyClosureFieldIds = ["quantity", "quantity"] });
        var rootInClosure = await fixture.Evaluator.EvaluateAsync(
            CreateRequest() with { DependencyClosureFieldIds = ["order_total"] });
        var unsupportedVersion = await fixture.Evaluator.EvaluateAsync(
            CreateRequest() with { ExpressionVersion = 1 });
        var bootstrap = await fixture.Evaluator.EvaluateAsync(
            CreateRequest() with { Principal = CreatePrincipal(isBootstrap: true) });

        Assert.All(
            new[] { duplicate, rootInClosure, unsupportedVersion },
            result => Assert.Equal("COMPUTED_FIELD_DEPENDENCY_INVALID", result.ErrorCode));
        Assert.False(bootstrap.Allowed);
        Assert.Equal(0, fixture.Pdp.CallCount);
    }

    private static Fixture CreateFixture(
        IReadOnlyDictionary<string, FieldPolicyRule> fieldPolicies,
        bool allowAggregate = false,
        RecordScopeAst? recordScope = null)
    {
        var pdp = new FakePdp(CreatePermitDecision(fieldPolicies, allowAggregate, recordScope));
        var store = new FakePolicyStore(7);
        return new Fixture(CreateEvaluator(store, pdp, new ComputedFieldAuthorizationCache()), pdp, store);
    }

    private static ComputedFieldAuthorizationEvaluator CreateEvaluator(
        FakePolicyStore store,
        FakePdp pdp,
        IComputedFieldAuthorizationCache cache,
        bool applicationAllowed = true) =>
        new(
            new FakeApplicationAccessEvaluator(applicationAllowed),
            pdp,
            store,
            new DefaultFieldAccessEvaluator(new DefaultFieldMasker()),
            cache);

    private static AuthorizationDecision CreatePermitDecision(
        IReadOnlyDictionary<string, FieldPolicyRule>? fields = null,
        bool allowAggregate = false,
        RecordScopeAst? recordScope = null) =>
        new(
            AuthorizationDecisionType.Permit,
            recordScope ?? RecordScopeAst.CurrentDepartment(),
            fields ?? new Dictionary<string, FieldPolicyRule>(StringComparer.Ordinal),
            allowAggregate,
            [AuthorizationContractConstants.EffectPermit],
            [Guid.NewGuid()]);

    private static ComputedFieldAuthorizationRequest CreateRequest(bool requiresAggregate = false) =>
        new(
            CreatePrincipal(),
            ApplicationId,
            "sales_demo",
            "sales_order",
            "order_total",
            DefinitionVersion: 1,
            ExpressionVersion: 2,
            EngineSemanticVersion: "2.0.0",
            DependencyClosureFieldIds: ["quantity", "unit_price"],
            RequiresAggregate: requiresAggregate,
            CorrelationId: "corr-computed-auth-001");

    private static PrincipalContext CreatePrincipal(bool isBootstrap = false) =>
        new(
            PrincipalId,
            "alice",
            "Alice",
            ActiveDepartmentId,
            ["sales"],
            [],
            IsActive: true,
            IsBootstrapCredential: isBootstrap);

    private sealed record Fixture(
        ComputedFieldAuthorizationEvaluator Evaluator,
        FakePdp Pdp,
        FakePolicyStore Store);

    private sealed class FakeApplicationAccessEvaluator(bool allowed) : IApplicationAccessEvaluator
    {
        public Task<ApplicationAccessDecision> EvaluateAsync(
            PrincipalContext principal,
            Guid applicationId,
            string applicationCode,
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(allowed
                ? ApplicationAccessDecision.Permit()
                : ApplicationAccessDecision.Deny("APPLICATION_ACCESS_DENIED"));
        }
    }

    private sealed class FakePdp(AuthorizationDecision decision) : IAuthorizationPdp
    {
        public int CallCount { get; private set; }
        public AuthorizationRequest? LastRequest { get; private set; }
        public Action? OnEvaluate { get; set; }

        public Task<AuthorizationDecision> EvaluateAsync(
            AuthorizationRequest request,
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            CallCount++;
            LastRequest = request;
            OnEvaluate?.Invoke();
            return Task.FromResult(decision);
        }
    }

    private sealed class FakePolicyStore(long revision) : IAuthorizationPolicyStore
    {
        public long Revision { get; set; } = revision;
        public int RevisionReadCount { get; private set; }
        public Func<int, long>? RevisionProvider { get; set; }

        public Task<long> GetPolicyRevisionAsync(
            Guid applicationId,
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            RevisionReadCount++;
            return Task.FromResult(RevisionProvider?.Invoke(RevisionReadCount) ?? Revision);
        }

        public Task<IReadOnlyList<EntityAccessPolicy>> ListPoliciesAsync(
            Guid applicationId,
            string entityCode,
            IReadOnlyCollection<string> roleCodes,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task SavePolicyAsync(
            EntityAccessPolicy policy,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
    }
}
