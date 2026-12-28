using System.Text.Json.Nodes;
using Json.Schema;

namespace LowCodePlatform.Workflow.UnitTests.TestSupport;

internal static class SchemaTestHelper
{
    public const string ExpressionSchemaPath = "definitions/schemas/operation/expression.schema.json";
    public const string WorkflowSchemaPath = "definitions/schemas/workflow/workflow-definition.schema.json";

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

    public static bool Validate(JsonSchema schema, string instanceJson, params JsonSchema[] dependencies)
    {
        var instance = JsonNode.Parse(instanceJson) ?? throw new InvalidOperationException("Instance JSON is null.");
        var options = new EvaluationOptions { OutputFormat = OutputFormat.List };
        options.SchemaRegistry.Register(schema);
        foreach (var dependency in dependencies)
        {
            options.SchemaRegistry.Register(dependency);
        }

        return schema.Evaluate(instance, options).IsValid;
    }
}
