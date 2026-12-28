using System.Text.Json;
using LowCodePlatform.Workflow.UnitTests.TestSupport;
using Xunit;

namespace LowCodePlatform.Workflow.UnitTests.Contract;

public sealed class WorkflowSchemaTests
{
    private static readonly Lazy<Json.Schema.JsonSchema> ExpressionSchema = new(() => SchemaTestHelper.LoadSchema(SchemaTestHelper.ExpressionSchemaPath));
    private static readonly Lazy<Json.Schema.JsonSchema> WorkflowSchema = new(() => SchemaTestHelper.LoadSchema(SchemaTestHelper.WorkflowSchemaPath));

    [Fact]
    public void SchemaFile_ShouldExistAndDeclareDraft202012WithId()
    {
        var fullPath = SchemaTestHelper.RepoPath(SchemaTestHelper.WorkflowSchemaPath);
        Assert.True(File.Exists(fullPath), $"Schema file missing: {fullPath}");

        using var document = JsonDocument.Parse(File.ReadAllText(fullPath));
        Assert.Equal("https://json-schema.org/draft/2020-12/schema", document.RootElement.GetProperty("$schema").GetString());
        Assert.Equal("https://schemas.lowcode-platform.local/workflow/definition/1.0.0", document.RootElement.GetProperty("$id").GetString());
    }

    [Theory]
    [InlineData("definitions/schemas/workflow/samples/valid-order-approval.json", true)]
    [InlineData("definitions/schemas/workflow/samples/invalid-unknown-step-type.json", false)]
    [InlineData("definitions/schemas/workflow/samples/invalid-missing-task-config.json", false)]
    [InlineData("definitions/schemas/workflow/samples/invalid-missing-operation-id.json", false)]
    [InlineData("definitions/schemas/workflow/samples/invalid-end-with-transition.json", false)]
    [InlineData("definitions/schemas/workflow/samples/invalid-unknown-field.json", false)]
    public void WorkflowSamples_ShouldMatchSchemaExpectation(string relativePath, bool expectedValid)
    {
        var json = SchemaTestHelper.ReadRepoText(relativePath);
        var valid = SchemaTestHelper.Validate(WorkflowSchema.Value, json, ExpressionSchema.Value);
        Assert.Equal(expectedValid, valid);
    }
}
