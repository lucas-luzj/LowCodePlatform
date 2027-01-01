using System.Text.Json;
using LowCodePlatform.Expressions.Contracts;
using LowCodePlatform.Expressions.Engine.Parsing;
using LowCodePlatform.Expressions.Engine.Traversal;
using LowCodePlatform.Operation.Domain.Rules;
using Xunit;

namespace LowCodePlatform.Operation.UnitTests.Expressions;

public sealed class ExpressionNodeReferenceVisitorTests
{
    [Fact]
    public void Visitor_CollectsV2FieldPathAggregateAndAggregateFilterReferences()
    {
        var expression = new FunctionCallExpressionNode(
            "coalesce",
            new ExpressionNode[]
            {
                new FieldReferenceExpressionNode("order_total"),
                new FieldPathReferenceExpressionNode("customer_name", ["order_customer"]),
                new AggregateReferenceExpressionNode(
                    ExpressionAggregateFunction.Sum,
                    "order_items",
                    "line_total",
                    new BinaryExpressionNode(
                        "gt",
                        new FieldReferenceExpressionNode("quantity"),
                        new InputReferenceExpressionNode("filter.minimum_quantity")))
            });

        var fields = new List<string>();
        var inputs = new List<string>();
        var paths = new List<(string FieldId, string RelationshipPath)>();
        var aggregates = new List<(ExpressionAggregateFunction Function, string RelationshipId, string? FieldId)>();

        ExpressionNodeReferenceVisitor.Visit(
            expression,
            ExpressionNodeTraversalBudget.ComputedFieldV2,
            onField: field => fields.Add(field.FieldId),
            onInput: input => inputs.Add(input.Path),
            onFieldPath: fieldPath => paths.Add((fieldPath.FieldId, string.Join(".", fieldPath.RelationshipPath))),
            onAggregate: aggregate => aggregates.Add((aggregate.Function, aggregate.RelationshipId, aggregate.FieldId)));

        Assert.Contains("order_total", fields);
        Assert.Contains("quantity", fields);
        Assert.Contains("filter.minimum_quantity", inputs);
        Assert.Contains(("customer_name", "order_customer"), paths);
        Assert.Contains((ExpressionAggregateFunction.Sum, "order_items", "line_total"), aggregates);
    }

    [Fact]
    public void OperationV1Facade_PreservesDeterministicReferenceOrderAndDeduplication()
    {
        var expression = RuleExpressionParser.Parse(
            """{"kind":"binary","op":"add","left":{"kind":"field_ref","field":"left_field"},"right":{"kind":"call","function":"coalesce","args":[{"kind":"field_ref","field":"shared_field"},{"kind":"field_ref","field":"left_field"},{"kind":"input_ref","path":"right.input"},{"kind":"input_ref","path":"right.input"}]}}""");

        Assert.Equal(
            new[] { "shared_field", "left_field" },
            RuleExpressionFields.CollectFieldReferences(expression));
        Assert.Equal(
            new[] { "right.input" },
            RuleExpressionFields.CollectInputPaths(expression));
    }

    [Fact]
    public void Visitor_FailsClosedWhenDepthOrNodeBudgetIsExceeded()
    {
        ExpressionNode nested = new LiteralExpressionNode(JsonDocument.Parse("1").RootElement.Clone());
        nested = new UnaryExpressionNode("not", nested);
        nested = new UnaryExpressionNode("not", nested);

        var depthError = Assert.Throws<ExpressionParseException>(() =>
            ExpressionNodeReferenceVisitor.Visit(
                nested,
                new ExpressionNodeTraversalBudget(MaxDepth: 2, MaxNodes: 10)));
        Assert.Equal(ExpressionParseDiagnosticCodes.BudgetExceeded, depthError.Code);

        var wide = new FunctionCallExpressionNode(
            "coalesce",
            new ExpressionNode[]
            {
                new LiteralExpressionNode(JsonDocument.Parse("1").RootElement.Clone()),
                new LiteralExpressionNode(JsonDocument.Parse("2").RootElement.Clone()),
                new LiteralExpressionNode(JsonDocument.Parse("3").RootElement.Clone())
            });
        var nodeError = Assert.Throws<ExpressionParseException>(() =>
            ExpressionNodeReferenceVisitor.Visit(
                wide,
                new ExpressionNodeTraversalBudget(MaxDepth: 8, MaxNodes: 2)));
        Assert.Equal(ExpressionParseDiagnosticCodes.BudgetExceeded, nodeError.Code);
    }
}
