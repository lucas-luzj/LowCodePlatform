using System.Text.Json;
using LowCodePlatform.Expressions.Contracts;
using LowCodePlatform.Expressions.Engine.Dependency;
using Xunit;

namespace LowCodePlatform.Operation.UnitTests.Expressions;

public sealed class ExpressionDependencyGraphBuilderTests
{
    private readonly ExpressionDependencyGraphBuilder _builder = new();

    [Fact]
    public void Build_CreatesDeterministicTopologicalOrderForValidDag()
    {
        var definitions = new[]
        {
            Definition("order_total", Field("line_total")),
            Definition(
                "line_total",
                new BinaryExpressionNode(
                    "mul",
                    Field("quantity"),
                    Field("unit_price")))
        };
        var known = new HashSet<string>(
            ["order_total", "line_total", "quantity", "unit_price"],
            StringComparer.Ordinal);

        var graph = _builder.Build("order_total", definitions, known, Resolver());

        Assert.True(graph.Acyclic);
        Assert.Equal("1.0.0", graph.SchemaVersion);
        Assert.Equal("2.0.0", graph.EngineSemanticVersion);
        Assert.Equal(
            new[] { "quantity", "unit_price", "line_total", "order_total" },
            graph.TopologicalOrder);
        Assert.Equal(
            new[] { "line_total" },
            graph.Nodes.Single(node => node.FieldId == "order_total").Dependencies);
        Assert.Equal(
            new[] { "quantity", "unit_price" },
            graph.Nodes.Single(node => node.FieldId == "line_total").Dependencies);
        Assert.Equal(new[] { "line_total", "order_total" },
            graph.Nodes.Select(node => node.FieldId));
    }

    [Fact]
    public void Build_RejectsDirectAndTransitiveCycles()
    {
        var direct = Assert.Throws<ExpressionDependencyGraphException>(() =>
            _builder.Build(
                "a",
                [Definition("a", Field("a"))],
                new HashSet<string>(["a"], StringComparer.Ordinal),
                Resolver()));

        var transitive = Assert.Throws<ExpressionDependencyGraphException>(() =>
            _builder.Build(
                "a",
                [
                    Definition("a", Field("b")),
                    Definition("b", Field("c")),
                    Definition("c", Field("a"))
                ],
                new HashSet<string>(["a", "b", "c"], StringComparer.Ordinal),
                Resolver()));

        Assert.Equal(ExpressionDependencyGraphErrorCodes.Cycle, direct.Code);
        Assert.Equal(ExpressionDependencyGraphErrorCodes.Cycle, transitive.Code);
    }

    [Fact]
    public void Build_RejectsUnknownFieldsAndUnresolvableRelationshipReferences()
    {
        var unknownField = Assert.Throws<ExpressionDependencyGraphException>(() =>
            _builder.Build(
                "total",
                [Definition("total", Field("not_published"))],
                new HashSet<string>(["total"], StringComparer.Ordinal),
                Resolver()));

        var unknownPath = Assert.Throws<ExpressionDependencyGraphException>(() =>
            _builder.Build(
                "total",
                [Definition("total", new FieldPathReferenceExpressionNode("name", ["customer"]))],
                new HashSet<string>(["total"], StringComparer.Ordinal),
                Resolver(resolvePath: false)));

        Assert.Equal(ExpressionDependencyGraphErrorCodes.MissingReference, unknownField.Code);
        Assert.Equal(ExpressionDependencyGraphErrorCodes.MissingReference, unknownPath.Code);
    }

    [Fact]
    public void Build_ResolvesRelationshipAndAggregateDependenciesIncludingFilterFields()
    {
        var aggregate = new AggregateReferenceExpressionNode(
            ExpressionAggregateFunction.Count,
            "order_items",
            Filter: new BinaryExpressionNode(
                "gt",
                Field("quantity"),
                Literal("0")));
        var definitions = new[]
        {
            Definition(
                "order_total",
                new BinaryExpressionNode(
                    "add",
                    new FieldPathReferenceExpressionNode("name", ["order_customer"]),
                    aggregate))
        };
        var known = new HashSet<string>(
            ["order_total", "customer_name", "order_items_count", "quantity"],
            StringComparer.Ordinal);

        var graph = _builder.Build(
            "order_total",
            definitions,
            known,
            Resolver(
                fieldPathId: "customer_name",
                aggregateIds: ["order_items_count"]));

        Assert.Equal(
            new[] { "customer_name", "order_items_count", "quantity" },
            graph.Nodes.Single().Dependencies);
        Assert.Equal(
            new[] { "customer_name", "order_items_count", "quantity", "order_total" },
            graph.TopologicalOrder);
    }

    [Fact]
    public void Build_RejectsUnsupportedModesAndNonV2Definitions()
    {
        var mode = Assert.Throws<ExpressionDependencyGraphException>(() =>
            _builder.Build(
                "total",
                [Definition("total", Literal("1"), ComputedFieldMode.Query)],
                new HashSet<string>(["total"], StringComparer.Ordinal),
                Resolver()));

        var version = Assert.Throws<ExpressionDependencyGraphException>(() =>
            _builder.Build(
                "total",
                [Definition("total", Literal("1"), version: 1)],
                new HashSet<string>(["total"], StringComparer.Ordinal),
                Resolver()));

        Assert.Equal(ExpressionDependencyGraphErrorCodes.InvalidDefinition, mode.Code);
        Assert.Equal(ExpressionDependencyGraphErrorCodes.InvalidDefinition, version.Code);
    }

    [Fact]
    public void Build_EnforcesDependencyDepthFanoutNodeAndExpressionBudgets()
    {
        var depthDefinitions = Enumerable.Range(0, 9)
            .Select(index => Definition(
                $"field_{index}",
                index == 8 ? Field("quantity") : Field($"field_{index + 1}")))
            .ToArray();
        var depthKnown = new HashSet<string>(
            depthDefinitions.Select(definition => definition.FieldId).Append("quantity"),
            StringComparer.Ordinal);
        var depth = Assert.Throws<ExpressionDependencyGraphException>(() =>
            _builder.Build("field_0", depthDefinitions, depthKnown, Resolver()));

        var fanoutNames = Enumerable.Range(0, 33).Select(index => $"field_{index}").ToArray();
        var fanoutExpression = new FunctionCallExpressionNode(
            "coalesce",
            fanoutNames.Select(Field).Cast<ExpressionNode>().ToArray());
        var fanoutKnown = new HashSet<string>(fanoutNames.Append("root"), StringComparer.Ordinal);
        var fanout = Assert.Throws<ExpressionDependencyGraphException>(() =>
            _builder.Build(
                "root",
                [Definition("root", fanoutExpression)],
                fanoutKnown,
                Resolver()));

        var branchNames = Enumerable.Range(0, 32).Select(index => $"branch_{index}").ToArray();
        var leafNames = Enumerable.Range(0, 64).Select(index => $"leaf_{index}").ToArray();
        var branchDefinitions = branchNames
            .Select((branch, index) => Definition(
                branch,
                new FunctionCallExpressionNode(
                    "coalesce",
                    new ExpressionNode[]
                    {
                        Field(leafNames[index * 2]),
                        Field(leafNames[index * 2 + 1])
                    })))
            .ToArray();
        var rootExpression = new FunctionCallExpressionNode(
            "coalesce",
            branchNames.Select(Field).Cast<ExpressionNode>().ToArray());
        var nodeKnown = new HashSet<string>(
            branchNames.Concat(leafNames).Append("root"),
            StringComparer.Ordinal);
        var nodes = Assert.Throws<ExpressionDependencyGraphException>(() =>
            _builder.Build(
                "root",
                branchDefinitions.Append(Definition("root", rootExpression)).ToArray(),
                nodeKnown,
                Resolver()));

        var expression = new FunctionCallExpressionNode(
            "coalesce",
            Enumerable.Range(0, 129).Select(_ => Literal("1")).Cast<ExpressionNode>().ToArray());
        var expressionBudget = Assert.Throws<ExpressionDependencyGraphException>(() =>
            _builder.Build(
                "root",
                [Definition("root", expression)],
                new HashSet<string>(["root"], StringComparer.Ordinal),
                Resolver()));

        Assert.All(
            new[] { depth, fanout, nodes, expressionBudget },
            exception => Assert.Equal(ExpressionDependencyGraphErrorCodes.BudgetExceeded, exception.Code));
    }

    [Fact]
    public void Build_RejectsCallerSuppliedBudgetsAboveFrozenMaximums()
    {
        var exception = Assert.Throws<ExpressionDependencyGraphException>(() =>
            _builder.Build(
                "root",
                [Definition("root", Literal("1"))],
                new HashSet<string>(["root"], StringComparer.Ordinal),
                Resolver(),
                ExpressionDependencyBudget.ComputedFieldV2 with { MaxDependencyDepth = 9 }));

        Assert.Equal(ExpressionDependencyGraphErrorCodes.BudgetExceeded, exception.Code);
    }

    private static ExpressionDependencyDefinition Definition(
        string fieldId,
        ExpressionNode expression,
        ComputedFieldMode mode = ComputedFieldMode.Display,
        int version = 2) =>
        new(fieldId, mode, expression, version);

    private static FieldReferenceExpressionNode Field(string fieldId) =>
        new(fieldId);

    private static LiteralExpressionNode Literal(string json)
    {
        using var document = JsonDocument.Parse(json);
        return new LiteralExpressionNode(document.RootElement.Clone());
    }

    private static IExpressionDependencyReferenceResolver Resolver(
        bool resolvePath = true,
        string fieldPathId = "related_field",
        IReadOnlyList<string>? aggregateIds = null) =>
        new TestResolver(resolvePath, fieldPathId, aggregateIds ?? []);

    private sealed class TestResolver(
        bool resolvePath,
        string fieldPathId,
        IReadOnlyList<string> aggregateIds) : IExpressionDependencyReferenceResolver
    {
        public bool TryResolveFieldPath(
            IReadOnlyList<string> relationshipPath,
            string fieldId,
            out string dependencyFieldId)
        {
            dependencyFieldId = fieldPathId;
            return resolvePath && relationshipPath.Count > 0 && fieldId == "name";
        }

        public bool TryResolveAggregate(
            ExpressionAggregateFunction function,
            string relationshipId,
            string? fieldId,
            out IReadOnlyList<string> dependencyFieldIds)
        {
            dependencyFieldIds = aggregateIds;
            return aggregateIds.Count > 0 && relationshipId == "order_items";
        }
    }
}
