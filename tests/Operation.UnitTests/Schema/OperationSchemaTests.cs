using System.Text.Json;
using Json.Schema;
using LowCodePlatform.Operation.UnitTests.TestSupport;
using Xunit;

namespace LowCodePlatform.Operation.UnitTests.Schema;

public sealed class OperationSchemaTests
{
    private static readonly Lazy<JsonSchema> ExpressionSchema = new(() => SchemaTestHelper.LoadSchema(SchemaTestHelper.ExpressionSchemaPath));
    private static readonly Lazy<JsonSchema> OperationSchema = new(() => SchemaTestHelper.LoadSchema(SchemaTestHelper.OperationSchemaPath));
    private static readonly Lazy<JsonSchema> BepSchema = new(() => SchemaTestHelper.LoadSchema(SchemaTestHelper.BepSchemaPath));

    [Theory]
    [InlineData("definitions/schemas/operation/expression.schema.json")]
    [InlineData("definitions/schemas/operation/operation-definition.schema.json")]
    [InlineData("definitions/schemas/bep/bep-definition.schema.json")]
    [InlineData("definitions/schemas/workflow/workflow-definition.schema.json")]
    public void SchemaFile_ShouldExistAndDeclareDraft202012WithId(string relativePath)
    {
        var fullPath = SchemaTestHelper.RepoPath(relativePath);
        Assert.True(File.Exists(fullPath), $"Schema file missing: {fullPath}");

        using var document = JsonDocument.Parse(File.ReadAllText(fullPath));
        Assert.Equal("https://json-schema.org/draft/2020-12/schema", document.RootElement.GetProperty("$schema").GetString());
        Assert.False(string.IsNullOrWhiteSpace(document.RootElement.GetProperty("$id").GetString()));
    }

    [Theory]
    [InlineData("definitions/schemas/operation/samples/valid-submit-sales-order.json", true)]
    [InlineData("definitions/schemas/operation/samples/valid-archive-customer.json", true)]
    [InlineData("definitions/schemas/operation/samples/invalid-missing-field.json", false)]
    [InlineData("definitions/schemas/operation/samples/invalid-unknown-field.json", false)]
    [InlineData("definitions/schemas/operation/samples/invalid-version.json", false)]
    [InlineData("definitions/schemas/operation/samples/invalid-type.json", false)]
    [InlineData("definitions/schemas/operation/samples/invalid-expression.json", false)]
    public void OperationSamples_ShouldMatchSchemaExpectation(string relativePath, bool expectedValid)
    {
        var json = SchemaTestHelper.ReadRepoText(relativePath);
        var valid = SchemaTestHelper.Validate(OperationSchema.Value, json, ExpressionSchema.Value);
        Assert.Equal(expectedValid, valid);
    }

    [Fact]
    public void OperationSchema_ShouldRejectAdditionalPropertiesAtEveryLevel()
    {
        var validJson = SchemaTestHelper.ReadRepoText("definitions/schemas/operation/samples/valid-submit-sales-order.json");
        var node = System.Text.Json.Nodes.JsonNode.Parse(validJson)!.AsObject();
        node["target"]!.AsObject()["extra_target_field"] = "x";

        var valid = SchemaTestHelper.Validate(OperationSchema.Value, node.ToJsonString(), ExpressionSchema.Value);
        Assert.False(valid);
    }

    [Fact]
    public void OperationSchema_ShouldRejectCompensatingOperationWithoutOperationId()
    {
        var validJson = SchemaTestHelper.ReadRepoText("definitions/schemas/operation/samples/valid-submit-sales-order.json");
        var node = System.Text.Json.Nodes.JsonNode.Parse(validJson)!.AsObject();
        node["compensation_policy"] = new System.Text.Json.Nodes.JsonObject { ["mode"] = "compensating_operation" };

        var valid = SchemaTestHelper.Validate(OperationSchema.Value, node.ToJsonString(), ExpressionSchema.Value);
        Assert.False(valid);
    }

    [Theory]
    [InlineData("""{"kind":"literal","value":42}""", true)]
    [InlineData("""{"kind":"literal","value":null}""", true)]
    [InlineData("""{"kind":"literal","value":[1,2,3]}""", true)]
    [InlineData("""{"kind":"field_ref","field":"total_amount"}""", true)]
    [InlineData("""{"kind":"input_ref","path":"order.amount"}""", true)]
    [InlineData("""{"kind":"context_ref","name":"principal_id"}""", true)]
    [InlineData("""{"kind":"unary","op":"not","operand":{"kind":"literal","value":true}}""", true)]
    [InlineData("""{"kind":"binary","op":"in","left":{"kind":"field_ref","field":"status"},"right":{"kind":"literal","value":["Draft","Submitted"]}}""", true)]
    [InlineData("""{"kind":"conditional","condition":{"kind":"literal","value":true},"then":{"kind":"literal","value":1},"else":{"kind":"literal","value":2}}""", true)]
    [InlineData("""{"kind":"call","function":"round","args":[{"kind":"literal","value":1.5},{"kind":"literal","value":0}]}""", true)]
    [InlineData("""{"kind":"call","function":"eval","args":[{"kind":"literal","value":1}]}""", false)]
    [InlineData("""{"kind":"binary","op":"exec","left":{"kind":"literal","value":1},"right":{"kind":"literal","value":2}}""", false)]
    [InlineData("""{"kind":"context_ref","name":"environment"}""", false)]
    [InlineData("""{"kind":"field_ref","field":"Total Amount"}""", false)]
    [InlineData("""{"kind":"literal","value":1,"extra":true}""", false)]
    [InlineData("""{"kind":"field_ref"}""", false)]
    public void ExpressionSchema_ShouldAcceptOnlyRestrictedAst(string expressionJson, bool expectedValid)
    {
        var valid = SchemaTestHelper.Validate(ExpressionSchema.Value, expressionJson);
        Assert.Equal(expectedValid, valid);
    }

    [Theory]
    [InlineData("definitions/schemas/bep/samples/valid-order-bep.json", true)]
    [InlineData("definitions/schemas/bep/samples/valid-parallel-join-bep.json", true)]
    [InlineData("definitions/schemas/bep/samples/valid-explicit-loop-bep.json", true)]
    [InlineData("definitions/schemas/bep/samples/invalid-unknown-node-type.json", false)]
    [InlineData("definitions/schemas/bep/samples/invalid-join-without-policy.json", false)]
    [InlineData("definitions/schemas/bep/samples/invalid-read-missing-entity.json", false)]
    [InlineData("definitions/schemas/bep/samples/invalid-unknown-field.json", false)]
    public void BepSamples_ShouldMatchSchemaExpectation(string relativePath, bool expectedValid)
    {
        var json = SchemaTestHelper.ReadRepoText(relativePath);
        var valid = SchemaTestHelper.Validate(BepSchema.Value, json, ExpressionSchema.Value);
        Assert.Equal(expectedValid, valid);
    }
}
