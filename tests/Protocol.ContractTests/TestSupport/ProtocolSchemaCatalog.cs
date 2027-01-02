using System.Text.Json.Nodes;
using Json.Schema;

namespace LowCodePlatform.Protocol.ContractTests.TestSupport;

internal static class ProtocolSchemaCatalog
{
    public const string RemainingSchemasRelativeDir = "definitions/schemas/remaining";
    public const string VectorsRelativeDir = "definitions/schemas/remaining/vectors";

    public static string FindRepoRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "global.json")))
        {
            directory = directory.Parent;
        }

        return directory?.FullName ?? throw new DirectoryNotFoundException("Repository root (global.json) not found.");
    }

    public static string RepoPath(string relativePath) =>
        Path.Combine(FindRepoRoot(), relativePath.Replace('/', Path.DirectorySeparatorChar));

    public static IReadOnlyList<string> EnumerateRemainingSchemaFiles() =>
        Directory.GetFiles(RepoPath(RemainingSchemasRelativeDir), "*.schema.json", SearchOption.TopDirectoryOnly)
            .OrderBy(p => p, StringComparer.Ordinal)
            .ToArray();

    public static IReadOnlyList<string> EnumerateVectorFiles() =>
        Directory.GetFiles(RepoPath(VectorsRelativeDir), "*.vectors.json", SearchOption.TopDirectoryOnly)
            .Where(IsSchemaVectorFile)
            .OrderBy(p => p, StringComparer.Ordinal)
            .ToArray();

    /// <summary>
    /// Schema vector files describe JSON Schema validation cases and declare a <c>schema_id</c>.
    /// Other fixed vector files (for example canonical content-hash fixtures) live in the same
    /// directory but are consumed by dedicated unit tests and are not schema validation vectors.
    /// </summary>
    private static bool IsSchemaVectorFile(string path)
    {
        var root = JsonNode.Parse(File.ReadAllText(path)) as JsonObject;
        return root?["schema_id"] is JsonValue schemaId
            && schemaId.TryGetValue<string>(out var value)
            && !string.IsNullOrWhiteSpace(value);
    }

    public static IReadOnlyDictionary<string, JsonSchema> LoadRemainingSchemasById()
    {
        var map = new Dictionary<string, JsonSchema>(StringComparer.Ordinal);
        var schemasRoot = RepoPath("definitions/schemas");
        var schemaFiles = Directory.GetFiles(schemasRoot, "*.schema.json", SearchOption.AllDirectories)
            .OrderBy(path => path, StringComparer.Ordinal);
        foreach (var file in schemaFiles)
        {
            var text = File.ReadAllText(file);
            var id = JsonNode.Parse(text)!["$id"]?.GetValue<string>()
                ?? throw new InvalidOperationException($"Schema missing $id: {file}");
            map[id] = JsonSchema.FromText(text);
        }

        return map;
    }

    public static EvaluationOptions CreateOptions(IEnumerable<JsonSchema> schemas)
    {
        var options = new EvaluationOptions { OutputFormat = OutputFormat.List };
        foreach (var schema in schemas)
        {
            options.SchemaRegistry.Register(schema);
        }

        return options;
    }

    public static bool Validate(JsonSchema schema, JsonNode instance, IEnumerable<JsonSchema> allSchemas) =>
        schema.Evaluate(instance, CreateOptions(allSchemas)).IsValid;
}
