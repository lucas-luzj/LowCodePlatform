using System.Text.Json;
using LowCodePlatform.Operation.Contracts;
using LowCodePlatform.Operation.Domain.Operations;
using LowCodePlatform.Operation.Domain.Rules;
using LowCodePlatform.Operation.UnitTests.TestSupport;
using Xunit;

namespace LowCodePlatform.Operation.UnitTests.Domain;

public sealed class OperationDefinitionParserTests
{
    private static OperationDefinition ParseValidSample() =>
        OperationDefinitionParser.Parse(SchemaTestHelper.ReadRepoText("definitions/schemas/operation/samples/valid-submit-sales-order.json"));

    [Fact]
    public void Parse_ShouldBuildDomainModelFromValidSample()
    {
        var definition = ParseValidSample();

        Assert.Equal("submit_sales_order", definition.OperationId);
        Assert.Equal(1, definition.Version);
        Assert.Equal("SalesOrder", definition.Target.EntityId);
        Assert.Equal("sales_order.submit", definition.Authorization.Action);
        Assert.Equal(2, definition.Preconditions.Count);
        Assert.Single(definition.Invariants);
        Assert.Equal(2, definition.Rules.Count);
        Assert.Single(definition.StateTransitions);
        Assert.Single(definition.Effects);
        Assert.Single(definition.DomainEvents);
        Assert.True(definition.AuditPolicy.Strong);
        Assert.Equal(OperationContractConstants.CompensationModeCompensatingOperation, definition.CompensationPolicy.Mode);

        Assert.IsType<BinaryExpression>(definition.Preconditions[0].Expression);
        Assert.IsType<BinaryExpression>(definition.Invariants[0].Expression);
        Assert.IsType<LiteralExpression>(definition.Effects[0].Value);
        Assert.Equal("Submitted", ((LiteralExpression)definition.Effects[0].Value).Value);

        var decisionRules = definition.RulesInPhase(OperationContractConstants.RulePhaseDecision).ToArray();
        Assert.Single(decisionRules);
        Assert.Equal("order_credit_limit", decisionRules[0].RuleId);
        Assert.Single(definition.RulesInPhase(OperationContractConstants.RulePhaseValidation));
    }

    [Fact]
    public void Parse_ShouldRoundTripThroughDocumentObject()
    {
        var json = SchemaTestHelper.ReadRepoText("definitions/schemas/operation/samples/valid-archive-customer.json");
        var document = JsonSerializer.Deserialize<OperationDefinitionDocument>(json)!;
        var definition = OperationDefinitionParser.Parse(document);

        Assert.Equal("archive_customer", definition.OperationId);
        Assert.Equal(2, definition.Version);
        Assert.Empty(definition.Preconditions);
        Assert.Empty(definition.Rules);
        Assert.Single(definition.StateTransitions);
    }

    [Theory]
    [InlineData("operation_id", "\"Invalid-Id\"")]
    [InlineData("version", "0")]
    [InlineData("name", "\"\"")]
    [InlineData("target", "null")]
    [InlineData("authorization", "null")]
    [InlineData("transaction_policy", "null")]
    [InlineData("failure_policy", "null")]
    [InlineData("compensation_policy", "null")]
    public void Parse_ShouldRejectInvalidTopLevelFields(string property, string replacementJson)
    {
        var node = System.Text.Json.Nodes.JsonNode.Parse(
            SchemaTestHelper.ReadRepoText("definitions/schemas/operation/samples/valid-archive-customer.json"))!.AsObject();
        node[property] = System.Text.Json.Nodes.JsonNode.Parse(replacementJson);

        var exception = Assert.Throws<OperationException>(() => OperationDefinitionParser.Parse(node.ToJsonString()));
        Assert.Equal(OperationErrorCodes.DefinitionInvalid, exception.Code);
        Assert.NotEmpty(exception.Diagnostics);
    }

    [Fact]
    public void Parse_ShouldRejectInvalidEntityIdAndFieldIdFormats()
    {
        var node = System.Text.Json.Nodes.JsonNode.Parse(
            SchemaTestHelper.ReadRepoText("definitions/schemas/operation/samples/valid-archive-customer.json"))!.AsObject();
        node["target"]!["entity_id"] = "Invalid Entity";
        node["effects"]![0]!["field_id"] = "Bad-Field";

        var exception = Assert.Throws<OperationException>(() => OperationDefinitionParser.Parse(node.ToJsonString()));
        Assert.Equal(OperationErrorCodes.DefinitionInvalid, exception.Code);
        Assert.Contains(exception.Diagnostics, d => d.Path == "$.target.entity_id");
        Assert.Contains(exception.Diagnostics, d => d.Path == "$.effects[0].field_id");
    }

    [Fact]
    public void Parse_ShouldRejectUnsupportedRulePhaseAndEffectType()
    {
        var node = System.Text.Json.Nodes.JsonNode.Parse(
            SchemaTestHelper.ReadRepoText("definitions/schemas/operation/samples/valid-submit-sales-order.json"))!.AsObject();
        node["rules"]![0]!["phase"] = "before_everything";
        node["effects"]![0]!["type"] = "delete_record";

        var exception = Assert.Throws<OperationException>(() => OperationDefinitionParser.Parse(node.ToJsonString()));
        Assert.Equal(OperationErrorCodes.DefinitionInvalid, exception.Code);
        Assert.Contains(exception.Diagnostics, d => d.Path == "$.rules[0].phase");
        Assert.Contains(exception.Diagnostics, d => d.Path == "$.effects[0].type");
    }

    [Fact]
    public void Parse_ShouldRejectRetryOnUnknownTrue()
    {
        var node = System.Text.Json.Nodes.JsonNode.Parse(
            SchemaTestHelper.ReadRepoText("definitions/schemas/operation/samples/valid-submit-sales-order.json"))!.AsObject();
        node["failure_policy"]!["retry_on_unknown"] = true;

        var exception = Assert.Throws<OperationException>(() => OperationDefinitionParser.Parse(node.ToJsonString()));
        Assert.Equal(OperationErrorCodes.DefinitionInvalid, exception.Code);
        Assert.Contains(exception.Diagnostics, d => d.Path == "$.failure_policy.retry_on_unknown");
    }

    [Fact]
    public void Parse_ShouldRejectUnknownJsonProperty()
    {
        var node = System.Text.Json.Nodes.JsonNode.Parse(
            SchemaTestHelper.ReadRepoText("definitions/schemas/operation/samples/valid-submit-sales-order.json"))!.AsObject();
        node["unknown_field"] = "value";

        var exception = Assert.Throws<OperationException>(() => OperationDefinitionParser.Parse(node.ToJsonString()));
        Assert.Equal(OperationErrorCodes.DefinitionInvalid, exception.Code);
    }

    [Fact]
    public void Parse_ShouldRejectIllegalExpressionFunction()
    {
        var node = System.Text.Json.Nodes.JsonNode.Parse(
            SchemaTestHelper.ReadRepoText("definitions/schemas/operation/samples/valid-submit-sales-order.json"))!.AsObject();
        node["effects"]![0]!["value"] = System.Text.Json.Nodes.JsonNode.Parse(
            """{"kind":"call","function":"read_file","args":[{"kind":"literal","value":"/etc/passwd"}]}""");

        var exception = Assert.Throws<OperationException>(() => OperationDefinitionParser.Parse(node.ToJsonString()));
        Assert.Equal(OperationErrorCodes.RuleInvalid, exception.Code);
    }

    [Fact]
    public void Parse_ShouldRejectDuplicatePreconditionIdsAndDuplicateRules()
    {
        var node = System.Text.Json.Nodes.JsonNode.Parse(
            SchemaTestHelper.ReadRepoText("definitions/schemas/operation/samples/valid-submit-sales-order.json"))!.AsObject();
        var preconditions = node["preconditions"]!.AsArray();
        preconditions.Add(preconditions[0]!.DeepClone());

        var exception = Assert.Throws<OperationException>(() => OperationDefinitionParser.Parse(node.ToJsonString()));
        Assert.Equal(OperationErrorCodes.DefinitionInvalid, exception.Code);
        Assert.Contains(exception.Diagnostics, d => d.Path == "$.preconditions[2].precondition_id");
    }

    [Fact]
    public void Parse_ShouldRejectNonObjectSchemaAndEmptyJson()
    {
        var node = System.Text.Json.Nodes.JsonNode.Parse(
            SchemaTestHelper.ReadRepoText("definitions/schemas/operation/samples/valid-archive-customer.json"))!.AsObject();
        node["input_schema"] = "not-a-schema";

        var exception = Assert.Throws<OperationException>(() => OperationDefinitionParser.Parse(node.ToJsonString()));
        Assert.Equal(OperationErrorCodes.DefinitionInvalid, exception.Code);
        Assert.Contains(exception.Diagnostics, d => d.Path == "$.input_schema");

        Assert.Throws<OperationException>(() => OperationDefinitionParser.Parse("  "));
        Assert.Throws<OperationException>(() => OperationDefinitionParser.Parse("{not-json"));
    }
}
