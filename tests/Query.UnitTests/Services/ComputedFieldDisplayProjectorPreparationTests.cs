using System.Reflection;
using System.Text.Json;
using LowCodePlatform.Authorization.Application.Abstractions;
using LowCodePlatform.Authorization.Contracts;
using LowCodePlatform.Definition.Application.Abstractions;
using LowCodePlatform.Definition.Application.Computation;
using LowCodePlatform.Definition.Contracts;
using LowCodePlatform.Definition.Infrastructure.Hashing;
using LowCodePlatform.Expressions.Engine.Functions;
using LowCodePlatform.Query.Application.Abstractions;
using LowCodePlatform.Query.Application.Services;
using LowCodePlatform.Query.Contracts;
using Xunit;

namespace LowCodePlatform.Query.UnitTests.Services;

public sealed class ComputedFieldDisplayProjectorPreparationTests
{
    [Fact]
    public async Task PrepareAsync_UsesExactSnapshotAndAuthorizesCompleteClosureBeforeReturningPlan()
    {
        var snapshotRecord = CreateSnapshotRecord();
        var repository = CreateRepository(snapshotRecord);
        var authorization = new FakeComputedAuthorizationEvaluator();
        var policyStore = CreatePolicyStore(7);
        var projector = new ComputedFieldDisplayProjector(
            repository,
            authorization,
            policyStore,
            JsonExpressionFunctionRegistryLoader.LoadEmbeddedDefault(),
            new CanonicalJsonHasher());

        var prepared = await projector.PrepareAsync(CreateQueryPlan());

        Assert.NotNull(prepared);
        var request = Assert.Single(authorization.Requests);
        Assert.Equal("sales_order", request.EntityCode);
        Assert.Equal("is_priority", request.ComputedFieldId);
        Assert.Equal(1, request.DefinitionVersion);
        Assert.Equal(2, request.ExpressionVersion);
        Assert.Empty(Assert.Single(request.DependencyTargets).FieldIds);
        Assert.Equal(7, prepared!.PolicyRevision);
        Assert.Equal(1, prepared.DefinitionVersion);
    }

    [Fact]
    public async Task PrepareAsync_DeniedA3DecisionFailsBeforeQueryExecutionCanBegin()
    {
        var authorization = new FakeComputedAuthorizationEvaluator
        {
            Decision = ComputedFieldAuthorizationDecision.Deny("COMPUTED_FIELD_USAGE_FORBIDDEN", 7)
        };
        var projector = new ComputedFieldDisplayProjector(
            CreateRepository(CreateSnapshotRecord()),
            authorization,
            CreatePolicyStore(7),
            JsonExpressionFunctionRegistryLoader.LoadEmbeddedDefault(),
            new CanonicalJsonHasher());

        var exception = await Assert.ThrowsAsync<QueryException>(() =>
            projector.PrepareAsync(CreateQueryPlan()));

        Assert.Equal(403, exception.HttpStatusCode);
        Assert.Equal(QueryErrorCodes.QueryFieldUsageForbidden, exception.Code);
    }

    [Fact]
    public async Task PrepareAsync_PolicyRevisionMismatchFailsClosed()
    {
        var authorization = new FakeComputedAuthorizationEvaluator
        {
            Decision = ComputedFieldAuthorizationDecision.Permit(
                6,
                [new ComputedFieldEntityRecordScope("sales_order", RecordScopeAst.All(), false)])
        };
        var projector = new ComputedFieldDisplayProjector(
            CreateRepository(CreateSnapshotRecord()),
            authorization,
            CreatePolicyStore(7),
            JsonExpressionFunctionRegistryLoader.LoadEmbeddedDefault(),
            new CanonicalJsonHasher());

        var exception = await Assert.ThrowsAsync<QueryException>(() =>
            projector.PrepareAsync(CreateQueryPlan()));

        Assert.Equal(403, exception.HttpStatusCode);
        Assert.Equal(QueryErrorCodes.QueryFieldUsageForbidden, exception.Code);
    }

    private static ValidatedQueryPlan CreateQueryPlan()
    {
        var principal = new PrincipalContext(
            Guid.NewGuid(),
            "computed-test",
            "Computed Test",
            null,
            [],
            []);
        return new ValidatedQueryPlan(
            Guid.NewGuid(),
            "sales_demo",
            Guid.NewGuid(),
            "sales_order",
            false,
            [new QueryProjectionItem("is_priority")],
            [],
            null,
            [],
            [],
            [],
            "offset",
            1,
            20,
            null,
            principal,
            RecordScopeAst.All(),
            new Dictionary<string, FieldPolicyRule>(StringComparer.Ordinal),
            new Dictionary<string, QueryFieldMetadata>(StringComparer.Ordinal)
            {
                ["is_priority"] = new("is_priority", "boolean", false, IsDerived: true)
            },
            EntityDefinitionVersion: 1,
            AuthorizationPolicyRevision: 7,
            AuthorizationPolicyRevisionVerified: true);
    }

    private static ComputedDefinitionSnapshotRecord CreateSnapshotRecord()
    {
        var snapshotId = Guid.NewGuid();
        var registry = JsonExpressionFunctionRegistryLoader.LoadEmbeddedDefault();
        var registryHash = JsonExpressionFunctionRegistryLoader.GetEmbeddedDefaultContentHash();
        var json = """
            {
              "schema_version": "1.0.0",
              "snapshot_id": "__SNAPSHOT_ID__",
              "application_id": "sales_demo",
              "entity_id": "sales_order",
              "definition_version": 1,
              "definition_schema_version": "1.1.0",
              "definition_content_hash": "sha256:aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa",
              "validator_compatibility_version": "1.1.0",
              "registry": {
                "registry_id": "function-registry",
                "registry_version": __REGISTRY_VERSION__,
                "content_hash": "__REGISTRY_HASH__"
              },
              "engine_semantic_version": "2.0.0",
              "computed_fields": [
                {
                  "field_id": "is_priority",
                  "computed_schema_version": "1.0.0",
                  "expression_profile": "https://schemas.lowcode-platform.local/remaining/computation-expression-v2/1.0.0-draft",
                  "mode": "display",
                  "result_type": "boolean",
                  "type_config": null,
                  "expression_version": 2,
                  "expression": { "kind": "literal", "value": true },
                  "dependency_closure": ["is_priority"],
                  "dependency_graph": {
                    "schema_version": "1.0.0",
                    "root_field_id": "is_priority",
                    "nodes": [
                      {
                        "field_id": "is_priority",
                        "mode": "display",
                        "dependencies": [],
                        "expression_version": 2
                      }
                    ],
                    "budget": {
                      "max_dependency_depth": 8,
                      "max_dependency_nodes": 64,
                      "max_fanout": 32,
                      "max_expression_depth": 16,
                      "max_expression_nodes": 128
                    },
                    "acyclic": true,
                    "topological_order": ["is_priority"],
                    "engine_semantic_version": "2.0.0"
                  }
                }
              ],
              "dependency_fields": [
                {
                  "field_id": "is_priority",
                  "field": {
                    "field_id": "is_priority",
                    "name": "Is Priority",
                    "type": "boolean",
                    "required": false,
                    "computed": {
                      "schema_version": "1.0.0",
                      "field_id": "is_priority",
                      "mode": "display",
                      "result_type": "boolean",
                      "expression": { "kind": "literal", "value": true },
                      "dependencies": [],
                      "expression_version": 2
                    }
                  }
                }
              ]
            }
            """;
        json = json
            .Replace("__SNAPSHOT_ID__", snapshotId.ToString("D"), StringComparison.Ordinal)
            .Replace("__REGISTRY_VERSION__", registry.RegistryVersion.ToString(System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal)
            .Replace("__REGISTRY_HASH__", registryHash, StringComparison.Ordinal);
        using var document = JsonDocument.Parse(json);
        var snapshot = document.RootElement.Clone();
        var hasher = new CanonicalJsonHasher();
        return new ComputedDefinitionSnapshotRecord(
            snapshotId,
            Guid.NewGuid(),
            "sales_demo",
            "sales_order",
            1,
            "1.0.0",
            hasher.ComputeSha256(snapshot),
            snapshot,
            DateTimeOffset.UtcNow);
    }

    private static IDefinitionRepository CreateRepository(ComputedDefinitionSnapshotRecord snapshot)
    {
        var repository = DispatchProxy.Create<IDefinitionRepository, DefinitionRepositoryProxy>();
        ((DefinitionRepositoryProxy)(object)repository).Snapshot = snapshot;
        return repository;
    }

    private static IAuthorizationPolicyStore CreatePolicyStore(long revision)
    {
        var store = DispatchProxy.Create<IAuthorizationPolicyStore, PolicyStoreProxy>();
        ((PolicyStoreProxy)(object)store).Revision = revision;
        return store;
    }

    public class DefinitionRepositoryProxy : DispatchProxy
    {
        public ComputedDefinitionSnapshotRecord? Snapshot { get; set; }

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            if (targetMethod?.Name == nameof(IDefinitionRepository.GetComputedDefinitionSnapshotAsync))
                return Task.FromResult(Snapshot);
            throw new NotSupportedException(targetMethod?.Name);
        }
    }

    public class PolicyStoreProxy : DispatchProxy
    {
        public long Revision { get; set; }

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            if (targetMethod?.Name == nameof(IAuthorizationPolicyStore.GetPolicyRevisionAsync))
                return Task.FromResult(Revision);
            throw new NotSupportedException(targetMethod?.Name);
        }
    }

    private sealed class FakeComputedAuthorizationEvaluator : IComputedFieldAuthorizationEvaluator
    {
        public List<ComputedFieldAuthorizationRequest> Requests { get; } = [];
        public ComputedFieldAuthorizationDecision Decision { get; set; } =
            ComputedFieldAuthorizationDecision.Permit(
                7,
                [new ComputedFieldEntityRecordScope("sales_order", RecordScopeAst.All(), false)]);

        public Task<ComputedFieldAuthorizationDecision> EvaluateAsync(
            ComputedFieldAuthorizationRequest request,
            CancellationToken cancellationToken = default)
        {
            Requests.Add(request);
            return Task.FromResult(Decision);
        }
    }
}
