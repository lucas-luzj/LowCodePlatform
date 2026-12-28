using System.Text.Json.Nodes;
using Json.Schema;

namespace LowCodePlatform.Operation.UnitTests.TestSupport;

internal static class SchemaTestHelper
{
    public const string ExpressionSchemaPath = "definitions/schemas/operation/expression.schema.json";
    public const string OperationSchemaPath = "definitions/schemas/operation/operation-definition.schema.json";
    public const string BepSchemaPath = "definitions/schemas/bep/bep-definition.schema.json";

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

    public static string ReadRepoText(string relativePath) => File.ReadAllText(RepoPath(relativePath));

    public static JsonSchema LoadSchema(string relativePath) =>
        JsonSchema.FromText(ReadRepoText(relativePath));

    public static EvaluationOptions CreateOptions(params JsonSchema[] schemas)
    {
        var options = new EvaluationOptions { OutputFormat = OutputFormat.List };
        foreach (var schema in schemas)
        {
            options.SchemaRegistry.Register(schema);
        }

        return options;
    }

    public static bool Validate(JsonSchema schema, string instanceJson, params JsonSchema[] dependencies)
    {
        var instance = JsonNode.Parse(instanceJson) ?? throw new InvalidOperationException("Instance JSON is null.");
        return schema.Evaluate(instance, CreateOptions(dependencies)).IsValid;
    }

    public static bool ValidateText(JsonSchema schema, string instanceJson, params JsonSchema[] dependencies) =>
        Validate(schema, instanceJson, dependencies);
}
