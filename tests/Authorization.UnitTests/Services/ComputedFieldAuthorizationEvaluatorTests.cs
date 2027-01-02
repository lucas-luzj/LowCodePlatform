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
    public async Task EvaluateAsync_AllowsRootReadAndDependencyReadComputeForEachEntity()
    {
        var fixture = CreateFixture(
            RootPolicies(),
            new Dictionary<string, FieldPolicyRule>(StringComparer.Ordinal)
            {
                ["customer_level"] = new(FieldPermissionLevel.Read, Usages: ["read", "compute"])
            });

        var request = CreateRequest() with
        {
            DependencyTargets =
            [
                new("sales_order", ["quantity", "unit_price"]),
                new("customer", ["customer_level"])
            ]
        };

        var result = await fixture.Evaluator.EvaluateAsync(request);

        Assert.True(result.Allowed);
        Assert.Null(result.ErrorCode);
        Assert.Equal(7, result.PolicyRevision);
        Assert.Equal(2, result.EntityRecordScopes.Count);
        Assert.Equal(new[] { "customer", "sales_order" },
            result.EntityRecordScopes.Select(scope => scope.EntityCode));
        Assert.All(result.EntityRecordScopes, scope =>
            Assert.Equal(RecordScopeAst.KindCurrentDepartment, scope.RecordScope.Kind));
        Assert.Equal(2, fixture.Pdp.CallCount);
        Assert.Contains(fixture.Pdp.Requests, item => item.EntityCode == "sales_order");
        Assert.Contains(fixture.Pdp.Requests, item => item.EntityCode == "customer");
        Assert.All(fixture.Pdp.Requests, item =>
            Assert.Equal(AuthorizationContractConstants.ActionRead, item.Action));
    }

    [Theory]
    [InlineData(FieldPermissionLevel.Hidden)]
    [InlineData(FieldPermissionLevel.WriteOnly)]
    [InlineData(FieldPermissionLevel.Masked)]
    public async Task EvaluateAsync_RejectsNonComputableDependencyLevels(FieldPermissionLevel level)
    {
        var policies = RootPolicies();
        policies["quantity"] = new(level, Usages: ["read", "compute"]);
        var fixture = CreateFixture(policies);

        var result = await fixture.Evaluator.EvaluateAsync(CreateRequest());

        Assert.False(result.Allowed);
        Assert.Equal("COMPUTED_FIELD_USAGE_FORBIDDEN", result.ErrorCode);
        Assert.Empty(result.EntityRecordScopes);
    }

    [Fact]
    public async Task EvaluateAsync_RequiresReadAndComputeAsIndependentUsages()
    {
        var noRead = RootPolicies();
        noRead["quantity"] = new(FieldPermissionLevel.Read, Usages: ["compute"]);
        var noCompute = RootPolicies();
        noCompute["quantity"] = new(FieldPermissionLevel.Read, Usages: ["read"]);

        var readDenied = await CreateFixture(noRead).Evaluator.EvaluateAsync(CreateRequest());
        var computeDenied = await CreateFixture(noCompute).Evaluator.EvaluateAsync(CreateRequest());

        Assert.False(readDenied.Allowed);
        Assert.False(computeDenied.Allowed);
        Assert.Equal("COMPUTED_FIELD_USAGE_FORBIDDEN", readDenied.ErrorCode);
        Assert.Equal("COMPUTED_FIELD_USAGE_FORBIDDEN", computeDenied.ErrorCode);
    }

    [Fact]
    public async Task EvaluateAsync_RequiresRootFieldReadPermission()
    {
        var policies = RootPolicies();
        policies["order_total"] = new(FieldPermissionLevel.Read, Usages: ["compute"]);
        var result = await CreateFixture(policies).Evaluator.EvaluateAsync(CreateRequest());

        Assert.False(result.Allowed);
        Assert.Equal("COMPUTED_FIELD_USAGE_FORBIDDEN", result.ErrorCode);
    }

    [Fact]
    public async Task EvaluateAsync_PropagatesRootMaskWithoutRevealingComputedValue()
    {
        var policies = RootPolicies();
        policies["order_total"] = new(FieldPermissionLevel.Masked, Usages: ["read"]);
        var result = await CreateFixture(policies).Evaluator.EvaluateAsync(CreateRequest());

        Assert.True(result.Allowed);
        Assert.True(result.Masked);
        Assert.Null(result.ErrorCode);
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
    public async Task EvaluateAsync_AggregateTargetRequiresPdpAggregatePermissionAndReturnsItsOwnScope()
    {
        var aggregateScope = RecordScopeAst.SpecificDepartments([ActiveDepartmentId]);
        var targets = new[]
        {
            new ComputedFieldDependencyAuthorizationTarget("sales_order", ["quantity"]),
            new ComputedFieldDependencyAuthorizationTarget("order_lines", ["line_amount"], RequiresAggregate: true)
        };
        var fixture = CreateFixture(
            RootPolicies(),
            new Dictionary<string, FieldPolicyRule>(StringComparer.Ordinal)
            {
                ["line_amount"] = new(FieldPermissionLevel.Read, Usages: ["read", "compute"])
            },
            aggregateScope: aggregateScope);

        var request = CreateRequest() with { DependencyTargets = targets };
        var allowed = await fixture.Evaluator.EvaluateAsync(request);

        Assert.True(allowed.Allowed);
        Assert.Contains(fixture.Pdp.Requests, item =>
            item.EntityCode == "order_lines" && item.RequireAggregate);
        var aggregateTarget = Assert.Single(allowed.EntityRecordScopes, scope => scope.EntityCode == "order_lines");
        Assert.True(aggregateTarget.RequiresAggregate);
        Assert.Equal(RecordScopeAst.KindSpecificDepartments, aggregateTarget.RecordScope.Kind);
        Assert.Equal(new[] { ActiveDepartmentId }, aggregateTarget.RecordScope.DepartmentIds);

        var deniedFixture = CreateFixture(
            RootPolicies(),
            new Dictionary<string, FieldPolicyRule>(StringComparer.Ordinal)
            {
                ["line_amount"] = new(FieldPermissionLevel.Read, Usages: ["read", "compute"])
            },
            denyAggregate: true);
        var denied = await deniedFixture.Evaluator.EvaluateAsync(request);

        Assert.False(denied.Allowed);
        Assert.Equal("COMPUTED_FIELD_DEPENDENCY_FORBIDDEN", denied.ErrorCode);
    }

    [Fact]
    public async Task EvaluateAsync_RequiresApplicationAccessBeforeEntityAndFieldPolicyChecks()
    {
        var store = new FakePolicyStore(7);
        var pdp = new FakePdp(new Dictionary<string, IReadOnlyDictionary<string, FieldPolicyRule>>(StringComparer.Ordinal)
        {
            ["sales_order"] = RootPolicies()
        });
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
        var pdp = new FakePdp(new Dictionary<string, IReadOnlyDictionary<string, FieldPolicyRule>>(StringComparer.Ordinal)
        {
            ["sales_order"] = RootPolicies()
        });
        pdp.OnEvaluate = () => store.Revision++;
        var evaluator = CreateEvaluator(store, pdp, new ComputedFieldAuthorizationCache());

        var result = await evaluator.EvaluateAsync(CreateRequest());

        Assert.False(result.Allowed);
        Assert.Equal("COMPUTED_FIELD_DEPENDENCY_FORBIDDEN", result.ErrorCode);
        Assert.Equal(8, result.PolicyRevision);
        var secondResult = await evaluator.EvaluateAsync(CreateRequest());
        Assert.False(secondResult.Allowed);
        Assert.Equal(9, secondResult.PolicyRevision);
        Assert.Equal(2, pdp.CallCount);
    }

    [Fact]
    public async Task EvaluateAsync_CachesOnlyByCompleteMultiEntityIdentityAndCurrentPolicyRevision()
    {
        var store = new FakePolicyStore(7);
        var pdp = new FakePdp(new Dictionary<string, IReadOnlyDictionary<string, FieldPolicyRule>>(StringComparer.Ordinal)
        {
            ["sales_order"] = RootPolicies(),
            ["customer"] = new Dictionary<string, FieldPolicyRule>(StringComparer.Ordinal)
            {
                ["customer_level"] = new(FieldPermissionLevel.Read, Usages: ["read", "compute"])
            }
        });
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
            DependencyTargets = [new("sales_order", ["quantity", "discount_rate"])]
        });
        var otherDependencyEntity = await evaluator.EvaluateAsync(request with
        {
            DependencyTargets =
            [
                new("sales_order", ["quantity"]),
                new("customer", ["customer_level"])
            ]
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
        Assert.True(otherDependencyEntity.Allowed);
        Assert.True(otherApplicationCode.Allowed);
        Assert.True(roleCaseVariant.Allowed);
        Assert.True(afterPolicyChange.Allowed);
        Assert.Equal(10, pdp.CallCount);
    }

    [Fact]
    public async Task EvaluateAsync_RevokesCacheHitWhenPolicyRevisionChangesBetweenReads()
    {
        var store = new FakePolicyStore(7);
        var pdp = new FakePdp(new Dictionary<string, IReadOnlyDictionary<string, FieldPolicyRule>>(StringComparer.Ordinal)
        {
            ["sales_order"] = RootPolicies()
        });
        var evaluator = CreateEvaluator(store, pdp, new ComputedFieldAuthorizationCache());
        var request = CreateRequest();

        var warm = await evaluator.EvaluateAsync(request);
        Assert.True(warm.Allowed);
        Assert.Equal(1, pdp.CallCount);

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
        var fixture = CreateFixture(RootPolicies());

        var duplicate = await fixture.Evaluator.EvaluateAsync(
            CreateRequest() with
            {
                DependencyTargets = [new("sales_order", ["quantity", "quantity"])]
            });
        var rootInClosure = await fixture.Evaluator.EvaluateAsync(
            CreateRequest() with
            {
                DependencyTargets = [new("sales_order", ["order_total"])]
            });
        var duplicateEntity = await fixture.Evaluator.EvaluateAsync(
            CreateRequest() with
            {
                DependencyTargets = [new("customer", ["customer_level"]), new("customer", ["contact_name"])]
            });
        var nullEntity = await fixture.Evaluator.EvaluateAsync(
            CreateRequest() with
            {
                DependencyTargets =
                [
                    new ComputedFieldDependencyAuthorizationTarget(null!, ["quantity"])
                ]
            });
        var nullField = await fixture.Evaluator.EvaluateAsync(
            CreateRequest() with
            {
                DependencyTargets =
                [
                    new ComputedFieldDependencyAuthorizationTarget(
                        "sales_order",
                        new string[] { null! })
                ]
            });
        var unsupportedVersion = await fixture.Evaluator.EvaluateAsync(
            CreateRequest() with { ExpressionVersion = 1 });
        var bootstrap = await fixture.Evaluator.EvaluateAsync(
            CreateRequest() with { Principal = CreatePrincipal(isBootstrap: true) });

        Assert.All(
            new[] { duplicate, rootInClosure, duplicateEntity, nullEntity, nullField, unsupportedVersion },
            result => Assert.Equal("COMPUTED_FIELD_DEPENDENCY_INVALID", result.ErrorCode));
        Assert.False(bootstrap.Allowed);
        Assert.Equal(0, fixture.Pdp.CallCount);
    }

    private static Dictionary<string, FieldPolicyRule> RootPolicies() =>
        new(StringComparer.Ordinal)
        {
            ["order_total"] = new(FieldPermissionLevel.Read, Usages: ["read"]),
            ["quantity"] = new(FieldPermissionLevel.Read, Usages: ["read", "compute"]),
            ["unit_price"] = new(FieldPermissionLevel.Edit, Usages: ["read", "compute"])
        };

    private static Fixture CreateFixture(
        IReadOnlyDictionary<string, FieldPolicyRule> rootFields,
        IReadOnlyDictionary<string, FieldPolicyRule>? relatedFields = null,
        bool denyAggregate = false,
        RecordScopeAst? aggregateScope = null)
    {
        var related = relatedFields is null
            ? new Dictionary<string, FieldPolicyRule>(StringComparer.Ordinal)
            : new Dictionary<string, FieldPolicyRule>(relatedFields, StringComparer.Ordinal);
        var pdp = new FakePdp(
            new Dictionary<string, IReadOnlyDictionary<string, FieldPolicyRule>>(StringComparer.Ordinal)
            {
                ["sales_order"] = rootFields,
                ["customer"] = related,
                ["order_lines"] = related
            },
            denyAggregate,
            aggregateScope);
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

    private static ComputedFieldAuthorizationRequest CreateRequest() =>
        new(
            CreatePrincipal(),
            ApplicationId,
            "sales_demo",
            "sales_order",
            "order_total",
            DefinitionVersion: 1,
            ExpressionVersion: 2,
            EngineSemanticVersion: "2.0.0",
            DependencyTargets: [new("sales_order", ["quantity", "unit_price"])],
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

    private sealed class FakePdp(
        IReadOnlyDictionary<string, IReadOnlyDictionary<string, FieldPolicyRule>> policiesByEntity,
        bool denyAggregate = false,
        RecordScopeAst? aggregateScope = null) : IAuthorizationPdp
    {
        public int CallCount { get; private set; }
        public List<AuthorizationRequest> Requests { get; } = [];
        public Action? OnEvaluate { get; set; }

        public Task<AuthorizationDecision> EvaluateAsync(
            AuthorizationRequest request,
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            CallCount++;
            Requests.Add(request);
            OnEvaluate?.Invoke();

            if (denyAggregate && request.RequireAggregate)
            {
                return Task.FromResult(AuthorizationDecision.Deny(AuthorizationErrorCodes.AggregateForbidden));
            }

            var fields = policiesByEntity.TryGetValue(request.EntityCode, out var value)
                ? value
                : new Dictionary<string, FieldPolicyRule>(StringComparer.Ordinal);
            var scope = request.RequireAggregate
                ? aggregateScope ?? RecordScopeAst.SpecificDepartments([ActiveDepartmentId])
                : RecordScopeAst.CurrentDepartment();
            return Task.FromResult(new AuthorizationDecision(
                AuthorizationDecisionType.Permit,
                scope,
                fields,
                AllowAggregate: true,
                ReasonCodes: [AuthorizationContractConstants.EffectPermit],
                MatchedPolicyIds: [Guid.NewGuid()]));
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
