using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using LowCodePlatform.Definition.Contracts;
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
    private const string RegistryResource =
        "LowCodePlatform.Expressions.Engine.function-registry.1.0.0.json";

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
        var computedFields = new List<(string FieldId, string Mode, int ExpressionVersion, JsonElement Expression)>();
        foreach (var field in fields)
        {
            if (!field.TryGetProperty("computed", out var computed))
                continue;

            var fieldId = ReadString(field, "field_id");
            var modeName = ReadString(computed, "mode");
            var mode = modeName switch
            {
                "display" => ComputedFieldMode.Display,
                "business" => ComputedFieldMode.Business,
                _ => throw Invalid("Published computed field uses an unsupported mode.")
            };
            if (fieldId is null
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
            computedFields.Add((fieldId, modeName!, expressionVersion, expression.Clone()));
        }

        if (computedFields.Count == 0)
            return ComputedDefinitionSnapshotBuildResult.Empty;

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

            foreach (var dependency in graph.TopologicalOrder)
                dependencyFieldIds.Add(dependency);

            var field = fieldById[computed.FieldId];
            var typeConfig = field.TryGetProperty("type_config", out var config)
                ? JsonNode.Parse(config.GetRawText())
                : null;

            computedArtifacts.Add(new JsonObject
            {
                ["field_id"] = computed.FieldId,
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
            .Select(id => (JsonNode?)JsonObject.Create(new Dictionary<string, JsonNode?>
            {
                ["field_id"] = JsonValue.Create(id),
                ["field"] = JsonNode.Parse(fieldById[id].GetRawText())
            }))
            .ToArray());

        var snapshotJson = JsonDocument.Parse(snapshot.ToJsonString()).RootElement.Clone();
        var canonical = Canonicalize(snapshotJson);
        var snapshotHash = "sha256:" + Convert.ToHexStringLower(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(canonical)));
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
        using var stream = typeof(JsonExpressionFunctionRegistryLoader).Assembly
            .GetManifestResourceStream(RegistryResource)
            ?? throw new InvalidOperationException("The pinned expression Function Registry resource is missing.");
        using var buffer = new MemoryStream();
        stream.CopyTo(buffer);
        var bytes = buffer.ToArray();
        var registry = JsonExpressionFunctionRegistryLoader.Load(
            System.Text.Encoding.UTF8.GetString(bytes));
        return (registry.RegistryVersion,
            "sha256:" + Convert.ToHexStringLower(SHA256.HashData(bytes)));
    }

    private static string Canonicalize(JsonElement element)
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream))
            WriteCanonical(writer, element);
        return System.Text.Encoding.UTF8.GetString(stream.ToArray());
    }

    private static void WriteCanonical(Utf8JsonWriter writer, JsonElement element)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                writer.WriteStartObject();
                foreach (var property in element.EnumerateObject().OrderBy(static p => p.Name, StringComparer.Ordinal))
                {
                    writer.WritePropertyName(property.Name);
                    WriteCanonical(writer, property.Value);
                }
                writer.WriteEndObject();
                break;
            case JsonValueKind.Array:
                writer.WriteStartArray();
                foreach (var item in element.EnumerateArray())
                    WriteCanonical(writer, item);
                writer.WriteEndArray();
                break;
            case JsonValueKind.String:
                writer.WriteStringValue(element.GetString());
                break;
            case JsonValueKind.Number:
                writer.WriteRawValue(element.GetRawText(), skipInputValidation: false);
                break;
            case JsonValueKind.True:
                writer.WriteBooleanValue(true);
                break;
            case JsonValueKind.False:
                writer.WriteBooleanValue(false);
                break;
            case JsonValueKind.Null:
                writer.WriteNullValue();
                break;
            default:
                throw Invalid("Computed definition snapshot contains an unsupported JSON value.");
        }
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
