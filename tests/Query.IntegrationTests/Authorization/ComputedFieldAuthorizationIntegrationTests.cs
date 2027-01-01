using LowCodePlatform.Authorization.Application.Abstractions;
using LowCodePlatform.Authorization.Application.DependencyInjection;
using LowCodePlatform.Authorization.Contracts;
using LowCodePlatform.Authorization.Infrastructure.DependencyInjection;
using LowCodePlatform.Infrastructure;
using LowCodePlatform.Query.IntegrationTests.Support;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace LowCodePlatform.Query.IntegrationTests.Authorization;

/// <summary>
/// Real PostgreSQL/Authorization-store integration for REM-CF-008/011. It exercises the same
/// application access evaluator, resource PDP, entity PDP, field evaluator and shared policy
/// revision used by Platform.Api. No authorization mock is involved.
/// </summary>
public sealed class ComputedFieldAuthorizationIntegrationTests : IAsyncLifetime
{
    private readonly AuthorizationTestDatabase _database = new();

    public Task InitializeAsync() => _database.InitializeAsync(GetType());

    public Task DisposeAsync() => _database.DisposeAsync();

    [PostgresFact]
    public async Task ComputedFieldAuthorization_EnforcesApplicationReadComputeAndPolicyRevision()
    {
        var applicationCode = "computed_auth_" + Guid.NewGuid().ToString("N")[..12];
        var applicationId = await _database.CreateApplicationAsync(applicationCode);
        var roleCode = "computed_field_reader";
        await _database.CreateRoleAsync(roleCode);
        var principalId = await _database.CreatePrincipalAsync(
            "computed.field.user",
            apiKeyHash: null,
            isActive: true);
        await _database.AssignRoleAsync(principalId, roleCode);

        var entityPolicy = new EntityAccessPolicy(
            Id: Guid.NewGuid(),
            ApplicationId: applicationId,
            EntityCode: "sales_order",
            RoleCode: roleCode,
            Effect: AuthorizationContractConstants.EffectPermit,
            RecordScope: RecordScopeAst.All(),
            FieldPolicies: new Dictionary<string, FieldPolicyRule>(StringComparer.Ordinal)
            {
                ["order_total"] = new(FieldPermissionLevel.Read, Usages: ["read"]),
                ["quantity"] = new(FieldPermissionLevel.Read, Usages: ["read", "compute"]),
                ["unit_price"] = new(FieldPermissionLevel.Read, Usages: ["read", "compute"])
            },
            AllowAggregate: true,
            Priority: 100,
            IsActive: true);
        await _database.Policies.SavePolicyAsync(entityPolicy);

        var customerPolicy = new EntityAccessPolicy(
            Id: Guid.NewGuid(),
            ApplicationId: applicationId,
            EntityCode: "customer",
            RoleCode: roleCode,
            Effect: AuthorizationContractConstants.EffectPermit,
            RecordScope: RecordScopeAst.All(),
            FieldPolicies: new Dictionary<string, FieldPolicyRule>(StringComparer.Ordinal)
            {
                ["customer_level"] = new(FieldPermissionLevel.Read, Usages: ["read", "compute"])
            },
            AllowAggregate: false,
            Priority: 100,
            IsActive: true);
        await _database.Policies.SavePolicyAsync(customerPolicy);

        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Database:ConnectionStringEnvVar"] = "LOWCODE_COMPUTED_AUTH_UNUSED_ENV",
                ["ConnectionStrings:PostgreSQL"] = _database.ConnectionString
            })
            .Build();

        var services = new ServiceCollection();
        services.AddSingleton<IConfiguration>(configuration);
        services.AddSingleton(new PostgresConnectionFactory(configuration));
        services.AddAuthorizationApplication();
        services.AddAuthorizationInfrastructure();

        await using var provider = services.BuildServiceProvider(validateScopes: true);
        await using var scope = provider.CreateAsyncScope();
        var serviceProvider = scope.ServiceProvider;

        var resourcePolicies = serviceProvider.GetRequiredService<IResourcePolicyStore>();
        var revision = await resourcePolicies.GetPolicyRevisionAsync(applicationId);
        var appPolicy = await resourcePolicies.CreatePolicyAsync(new CreateResourcePolicyCommand(
            ApplicationId: applicationId,
            ResourceType: AuthorizationContractConstants.ResourceTypeApplication,
            ResourceId: applicationCode,
            Action: AuthorizationContractConstants.ActionAccess,
            Effect: AuthorizationContractConstants.EffectPermit,
            SubjectType: AuthorizationContractConstants.SubjectTypeRole,
            SubjectId: roleCode,
            DepartmentScope: AuthorizationContractConstants.DepartmentScopeGlobal,
            DepartmentId: null,
            ExpectedRevision: revision,
            ActorId: principalId,
            CorrelationId: "computed-field-auth-integration-create"));

        var principal = await serviceProvider.GetRequiredService<IPrincipalDirectory>()
            .GetByIdAsync(principalId);
        Assert.NotNull(principal);

        var request = new ComputedFieldAuthorizationRequest(
            Principal: principal!,
            ApplicationId: applicationId,
            ApplicationCode: applicationCode,
            EntityCode: "sales_order",
            ComputedFieldId: "order_total",
            DefinitionVersion: 1,
            ExpressionVersion: 2,
            EngineSemanticVersion: "2.0.0",
            DependencyTargets:
            [
                new ComputedFieldDependencyAuthorizationTarget("sales_order", ["quantity", "unit_price"]),
                new ComputedFieldDependencyAuthorizationTarget("customer", ["customer_level"])
            ],
            CorrelationId: "computed-field-auth-integration");

        var evaluator = serviceProvider.GetRequiredService<IComputedFieldAuthorizationEvaluator>();
        var first = await evaluator.EvaluateAsync(request);

        Assert.True(first.Allowed);
        Assert.Null(first.ErrorCode);
        Assert.Equal(2, first.EntityRecordScopes.Count);
        Assert.Equal(
            new[] { "customer", "sales_order" },
            first.EntityRecordScopes.Select(scope => scope.EntityCode));
        Assert.All(first.EntityRecordScopes, scope =>
            Assert.Equal(RecordScopeAst.KindAll, scope.RecordScope.Kind));
        Assert.Equal(appPolicy.Revision, first.PolicyRevision);

        // A missing compute usage on one transitive dependency is denied even when read remains.
        await _database.Policies.SavePolicyAsync(entityPolicy with
        {
            FieldPolicies = new Dictionary<string, FieldPolicyRule>(StringComparer.Ordinal)
            {
                ["order_total"] = new(FieldPermissionLevel.Read, Usages: ["read"]),
                ["quantity"] = new(FieldPermissionLevel.Read, Usages: ["read", "compute"]),
                ["unit_price"] = new(FieldPermissionLevel.Read, Usages: ["read"])
            }
        });
        var afterComputeRevocation = await evaluator.EvaluateAsync(request);

        Assert.False(afterComputeRevocation.Allowed);
        Assert.Equal("COMPUTED_FIELD_USAGE_FORBIDDEN", afterComputeRevocation.ErrorCode);
        Assert.True(afterComputeRevocation.PolicyRevision > first.PolicyRevision);

        // A related-entity dependency must be checked against that entity's own policy, not
        // accidentally authorized by the root entity's field policy map.
        await _database.Policies.SavePolicyAsync(customerPolicy with
        {
            FieldPolicies = new Dictionary<string, FieldPolicyRule>(StringComparer.Ordinal)
            {
                ["customer_level"] = new(FieldPermissionLevel.Read, Usages: ["read"])
            }
        });
        var afterRelatedComputeRevocation = await evaluator.EvaluateAsync(request);
        Assert.False(afterRelatedComputeRevocation.Allowed);
        Assert.Equal("COMPUTED_FIELD_USAGE_FORBIDDEN", afterRelatedComputeRevocation.ErrorCode);
        Assert.True(afterRelatedComputeRevocation.PolicyRevision > afterComputeRevocation.PolicyRevision);

        // Aggregate authorization is an independent PDP decision for the owning entity.
        await _database.Policies.SavePolicyAsync(customerPolicy);
        var aggregateRequest = request with
        {
            DependencyTargets =
            [
                new ComputedFieldDependencyAuthorizationTarget("sales_order", ["quantity", "unit_price"]),
                new ComputedFieldDependencyAuthorizationTarget("customer", ["customer_level"], RequiresAggregate: true)
            ]
        };
        var aggregateDenied = await evaluator.EvaluateAsync(aggregateRequest);
        Assert.False(aggregateDenied.Allowed);
        Assert.Equal("COMPUTED_FIELD_DEPENDENCY_FORBIDDEN", aggregateDenied.ErrorCode);
        Assert.True(aggregateDenied.PolicyRevision > afterRelatedComputeRevocation.PolicyRevision);

        // Revoke application access. The same shared revision invalidates both the application
        // resource decision and computed-field cache entry.
        await _database.Policies.SavePolicyAsync(entityPolicy);
        var currentRevision = await resourcePolicies.GetPolicyRevisionAsync(applicationId);
        await resourcePolicies.RevokePolicyAsync(new RevokeResourcePolicyCommand(
            ApplicationId: applicationId,
            PolicyId: appPolicy.Policy.Id,
            ExpectedRevision: currentRevision,
            ActorId: principalId,
            CorrelationId: "computed-field-auth-integration-revoke"));

        var afterApplicationRevocation = await evaluator.EvaluateAsync(request);

        Assert.False(afterApplicationRevocation.Allowed);
        Assert.Equal("COMPUTED_FIELD_DEPENDENCY_FORBIDDEN", afterApplicationRevocation.ErrorCode);
        Assert.True(afterApplicationRevocation.PolicyRevision > afterComputeRevocation.PolicyRevision);
    }
}
