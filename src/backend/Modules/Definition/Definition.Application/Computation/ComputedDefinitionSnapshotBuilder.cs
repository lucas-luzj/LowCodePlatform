using System.Text.Json;
using System.Text.Json.Nodes;
using LowCodePlatform.Definition.Contracts;
using LowCodePlatform.Definition.Application.Abstractions;
using LowCodePlatform.Expressions.Contracts;
using LowCodePlatform.Expressions.Engine.Dependency;
using LowCodePlatform.Expressions.Engine.Functions;
using LowCodePlatform.Expressions.Engine.Parsing;

namespace LowCodePlatform.Definition.Application.Computation;

/// <summary>
/// Builds the immutable, deterministic computation artifact attached to a published entity
/// version. It consumes only the candidate definition document and the repository-pinned
/// Function Registry; it performs no I/O, authorization, record reads, or evaluation.
/// Relationship-scoped dependencies remain fail-closed until a published relationship snapshot
/// resolver is supplied.
/// </summary>
public sealed class ComputedDefinitionSnapshotBuilder
{
    public const string SnapshotSchemaVersion = "1.0.0";
    public const string EngineSemanticVersion = "2.0.0";
    public const string RegistryId = "function-registry";
    public const string ExpressionProfile = "https://schemas.lowcode-platform.local/remaining/computation-expression-v2/1.0.0-draft";
    private readonly ICanonicalJsonHasher _hasher;

    public ComputedDefinitionSnapshotBuilder(ICanonicalJsonHasher hasher) =>
        _hasher = hasher ?? throw new ArgumentNullException(nameof(hasher));
    private static readonly ComputedFieldV2ExpressionParser Parser = new();
    private static readonly ExpressionDependencyGraphBuilder GraphBuilder = new();

    public ComputedDefinitionSnapshotBuildResult Build(StoredDefinitionRecord definition)
    {
        ArgumentNullException.ThrowIfNull(definition);
        if (!string.Equals(definition.DefinitionType, DefinitionContractConstants.TypeEntity, StringComparison.Ordinal))
            return ComputedDefinitionSnapshotBuildResult.Empty;

        if (definition.Document.Content.ValueKind != JsonValueKind.Object
            || !definition.Document.Content.TryGetProperty("fields", out var fieldsElement)
            || fieldsElement.ValueKind != JsonValueKind.Array)
            throw Invalid("Published entity content does not contain a valid fields array.");

        var fields = fieldsElement.EnumerateArray().Select(static field => field.Clone()).ToArray();
        var knownFieldIds = new HashSet<string>(StringComparer.Ordinal);
        var fieldById = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        foreach (var field in fields)
        {
            var fieldId = ReadString(field, "field_id");
            if (string.IsNullOrWhiteSpace(fieldId) || !knownFieldIds.Add(fieldId))
                throw Invalid("Published entity field identities are missing or duplicated.");
            fieldById.Add(fieldId, field);
        }

        var computedDefinitions = new List<ExpressionDependencyDefinition>();
        var computedFields = new List<(string FieldId, string Mode, string ComputedSchemaVersion, int ExpressionVersion, JsonElement Expression)>();
        foreach (var field in fields)
        {
            if (!field.TryGetProperty("computed", out var computed))
                continue;

            var fieldId = ReadString(field, "field_id");
            var computedSchemaVersion = ReadString(computed, "schema_version");
            var modeName = ReadString(computed, "mode");
            var mode = modeName switch
            {
                "display" => ComputedFieldMode.Display,
                "business" => ComputedFieldMode.Business,
                _ => throw Invalid("Published computed field uses an unsupported mode.")
            };
            if (fieldId is null
                || !string.Equals(computedSchemaVersion, "1.0.0", StringComparison.Ordinal)
                || !string.Equals(ReadString(computed, "field_id"), fieldId, StringComparison.Ordinal)
                || !string.Equals(ReadString(computed, "result_type"), ReadString(field, "type"), StringComparison.Ordinal)
                || !computed.TryGetProperty("dependencies", out var declaredDependencies)
                || declaredDependencies.ValueKind != JsonValueKind.Array
                || !computed.TryGetProperty("expression", out var expression)
                || !computed.TryGetProperty("expression_version", out var versionElement)
                || !versionElement.TryGetInt32(out var expressionVersion)
                || expressionVersion != 2)
                throw Invalid("Published computed field metadata is incomplete.");

            ExpressionNode parsed;
            try
            {
                parsed = Parser.Parse(expression, ExpressionParseOptions.ForComputedField(mode));
            }
            catch (ExpressionParseException exception)
            {
                throw Invalid("Published computed field expression is invalid (" + exception.Code + ").");
            }

            computedDefinitions.Add(new ExpressionDependencyDefinition(
                fieldId,
                mode,
                parsed,
                expressionVersion));
            computedFields.Add((fieldId, modeName!, computedSchemaVersion!, expressionVersion, expression.Clone()));
        }

        if (computedFields.Count == 0)
            return ComputedDefinitionSnapshotBuildResult.Empty;
        if (!string.Equals(definition.SchemaVersion, DefinitionContractConstants.ComputedEntitySchemaVersion, StringComparison.Ordinal))
            throw Invalid("Computed fields require the pinned entity definition schema version.");

        var (registryVersion, registryHash) = ReadPinnedRegistry();
        var snapshotId = Guid.NewGuid();
        var snapshot = new JsonObject
        {
            ["schema_version"] = SnapshotSchemaVersion,
            ["snapshot_id"] = snapshotId.ToString("D"),
            ["application_id"] = definition.ApplicationId,
            ["entity_id"] = definition.DefinitionId,
            ["definition_version"] = definition.Version,
            ["definition_schema_version"] = definition.SchemaVersion,
            ["definition_content_hash"] = definition.ContentHash,
            ["validator_compatibility_version"] = DefinitionContractConstants.ComputedEntitySchemaVersion,
            ["registry"] = new JsonObject
            {
                ["registry_id"] = RegistryId,
                ["registry_version"] = registryVersion,
                ["content_hash"] = registryHash
            },
            ["engine_semantic_version"] = EngineSemanticVersion
        };

        var dependencyFieldIds = new HashSet<string>(StringComparer.Ordinal);
        var computedArtifacts = new JsonArray();
        foreach (var computed in computedFields.OrderBy(static item => item.FieldId, StringComparer.Ordinal))
        {
            ExpressionDependencyGraph graph;
            try
            {
                graph = GraphBuilder.Build(
                    computed.FieldId,
                    computedDefinitions,
                    knownFieldIds,
                    LocalOnlyDependencyReferenceResolver.Instance,
                    ExpressionDependencyBudget.ComputedFieldV2,
                    EngineSemanticVersion);
            }
            catch (ExpressionDependencyGraphException exception)
            {
                throw Invalid("Computed field dependency graph is invalid (" + exception.Code + ").");
            }

            var graphRoot = graph.Nodes.SingleOrDefault(node =>
                string.Equals(node.FieldId, computed.FieldId, StringComparison.Ordinal));
            var declaredDependencies = fieldById[computed.FieldId]
                .GetProperty("computed")
                .GetProperty("dependencies")
                .EnumerateArray()
                .Select(item => item.ValueKind == JsonValueKind.String
                    ? item.GetString()!
                    : throw Invalid("Computed field dependency declarations must be strings."))
                .ToArray();
            if (graphRoot is null
                || declaredDependencies.Distinct(StringComparer.Ordinal).Count() != declaredDependencies.Length
                || !graphRoot.Dependencies.ToHashSet(StringComparer.Ordinal)
                    .SetEquals(declaredDependencies))
            {
                throw Invalid("Computed field declared dependencies do not match the parsed expression graph.");
            }

            foreach (var dependency in graph.TopologicalOrder)
                dependencyFieldIds.Add(dependency);

            var field = fieldById[computed.FieldId];
            var typeConfig = field.TryGetProperty("type_config", out var config)
                ? JsonNode.Parse(config.GetRawText())
                : null;

            computedArtifacts.Add(new JsonObject
            {
                ["field_id"] = computed.FieldId,
                ["computed_schema_version"] = computed.ComputedSchemaVersion,
                ["expression_profile"] = ExpressionProfile,
                ["mode"] = computed.Mode,
                ["result_type"] = ReadString(field, "type"),
                ["type_config"] = typeConfig,
                ["expression_version"] = computed.ExpressionVersion,
                ["expression"] = JsonNode.Parse(computed.Expression.GetRawText()),
                ["dependency_closure"] = new JsonArray(graph.TopologicalOrder
                    .Select(static id => (JsonNode?)JsonValue.Create(id)).ToArray()),
                ["dependency_graph"] = ToJson(graph)
            });
        }

        snapshot["computed_fields"] = computedArtifacts;
        snapshot["dependency_fields"] = new JsonArray(dependencyFieldIds
            .OrderBy(static id => id, StringComparer.Ordinal)
            .Select(id => (JsonNode?)new JsonObject
            {
                ["field_id"] = id,
                ["field"] = JsonNode.Parse(fieldById[id].GetRawText())
            })
            .ToArray());

        using var snapshotDocument = JsonDocument.Parse(snapshot.ToJsonString());
        var snapshotJson = snapshotDocument.RootElement.Clone();
        var snapshotHash = _hasher.ComputeSha256(snapshotJson);
        return new ComputedDefinitionSnapshotBuildResult(snapshotId, snapshotJson, snapshotHash);
    }

    private static JsonObject ToJson(ExpressionDependencyGraph graph) => new()
    {
        ["schema_version"] = graph.SchemaVersion,
        ["root_field_id"] = graph.RootFieldId,
        ["nodes"] = new JsonArray(graph.Nodes.Select(node => (JsonNode?)new JsonObject
        {
            ["field_id"] = node.FieldId,
            ["mode"] = node.Mode == ComputedFieldMode.Display ? "display" : "business",
            ["dependencies"] = new JsonArray(node.Dependencies
                .Select(static dependency => (JsonNode?)JsonValue.Create(dependency)).ToArray()),
            ["expression_version"] = node.ExpressionVersion
        }).ToArray()),
        ["budget"] = new JsonObject
        {
            ["max_dependency_depth"] = graph.Budget.MaxDependencyDepth,
            ["max_dependency_nodes"] = graph.Budget.MaxDependencyNodes,
            ["max_fanout"] = graph.Budget.MaxFanout,
            ["max_expression_depth"] = graph.Budget.MaxExpressionDepth,
            ["max_expression_nodes"] = graph.Budget.MaxExpressionNodes
        },
        ["acyclic"] = graph.Acyclic,
        ["topological_order"] = new JsonArray(graph.TopologicalOrder
            .Select(static id => (JsonNode?)JsonValue.Create(id)).ToArray()),
        ["engine_semantic_version"] = graph.EngineSemanticVersion
    };

    private static (int Version, string Hash) ReadPinnedRegistry()
    {
        var registry = JsonExpressionFunctionRegistryLoader.LoadEmbeddedDefault();
        return (registry.RegistryVersion, JsonExpressionFunctionRegistryLoader.GetEmbeddedDefaultContentHash());
    }

    private static string? ReadString(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object
        && element.TryGetProperty(name, out var property)
        && property.ValueKind == JsonValueKind.String
            ? property.GetString()
            : null;

    private static ComputedDefinitionSnapshotException Invalid(string message) =>
        new("COMPUTED_FIELD_SNAPSHOT_INVALID", message);

    private sealed class LocalOnlyDependencyReferenceResolver : IExpressionDependencyReferenceResolver
    {
        public static LocalOnlyDependencyReferenceResolver Instance { get; } = new();

        public bool TryResolveFieldPath(IReadOnlyList<string> relationshipPath, string fieldId, out string dependencyFieldId)
        {
            dependencyFieldId = string.Empty;
            return false;
        }

        public bool TryResolveAggregate(ExpressionAggregateFunction function, string relationshipId, string? fieldId,
            out IReadOnlyList<string> dependencyFieldIds)
        {
            dependencyFieldIds = [];
            return false;
        }
    }
}

public sealed record ComputedDefinitionSnapshotBuildResult(
    Guid? SnapshotId,
    JsonElement? Snapshot,
    string? SnapshotHash)
{
    public static ComputedDefinitionSnapshotBuildResult Empty { get; } = new(null, null, null);
}

public sealed class ComputedDefinitionSnapshotException : Exception
{
    public ComputedDefinitionSnapshotException(string code, string message) : base(message) => Code = code;
    public string Code { get; }
}
