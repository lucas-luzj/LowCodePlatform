using System.Text.Json;
using LowCodePlatform.Expressions.Contracts;
using LowCodePlatform.Expressions.Engine.Parsing;
using LowCodePlatform.Expressions.Engine.Typing;
using LowCodePlatform.Operation.Domain.Rules;
using LowCodePlatform.Operation.Contracts;
using LowCodePlatform.Expressions.Engine.Functions;
using LowCodePlatform.Expressions.Engine;
using Xunit;

namespace LowCodePlatform.Operation.UnitTests.Expressions;

public sealed class ExpressionProjectBoundaryTests
{
    [Fact]
    public void ContractsAssembly_DoesNotReferenceBusinessModules()
    {
        var references = typeof(ExpressionNode).Assembly
            .GetReferencedAssemblies()
            .Select(static assembly => assembly.Name)
            .Where(static name => name is not null)
            .ToArray();

        Assert.DoesNotContain(references, static name => name!.StartsWith("LowCodePlatform.Operation", StringComparison.Ordinal));
        Assert.DoesNotContain(references, static name => name!.StartsWith("LowCodePlatform.Workflow", StringComparison.Ordinal));
        Assert.DoesNotContain(references, static name => name!.StartsWith("LowCodePlatform.Definition", StringComparison.Ordinal));
        Assert.DoesNotContain(references, static name => name!.StartsWith("LowCodePlatform.Query", StringComparison.Ordinal));
        Assert.DoesNotContain(references, static name => name!.StartsWith("LowCodePlatform.Authorization", StringComparison.Ordinal));
    }

    [Fact]
    public void EngineAssembly_ReferencesContractsButNoBusinessModules()
    {
        var references = typeof(ExpressionEngineAssemblyMarker).Assembly
            .GetReferencedAssemblies()
            .Select(static assembly => assembly.Name)
            .Where(static name => name is not null)
            .ToArray();

        Assert.Contains(references, static name => name == "Platform.Expressions.Contracts");
        Assert.DoesNotContain(references, static name => name!.StartsWith("LowCodePlatform.Operation", StringComparison.Ordinal));
        Assert.DoesNotContain(references, static name => name!.StartsWith("LowCodePlatform.Workflow", StringComparison.Ordinal));
        Assert.DoesNotContain(references, static name => name!.StartsWith("LowCodePlatform.Definition", StringComparison.Ordinal));
        Assert.DoesNotContain(references, static name => name!.StartsWith("LowCodePlatform.Query", StringComparison.Ordinal));
        Assert.DoesNotContain(references, static name => name!.StartsWith("LowCodePlatform.Authorization", StringComparison.Ordinal));
    }

    [Fact]
    public void ComputedFieldParseOptions_UseFrozenR1ExpressionBudgets()
    {
        var options = ExpressionParseOptions.ForComputedField(ComputedFieldMode.Display);
        Assert.Equal(ExpressionDialect.ComputedFieldV2, options.Dialect);
        Assert.Equal(16, options.MaxDepth);
        Assert.Equal(128, options.MaxNodes);
        Assert.Equal(8, options.MaxRelationshipPathLength);
        Assert.Equal(256, options.MaxLiteralListItems);

        var budget = ExpressionDependencyBudget.ComputedFieldV2;
        Assert.Equal(8, budget.MaxDependencyDepth);
        Assert.Equal(64, budget.MaxDependencyNodes);
        Assert.Equal(32, budget.MaxFanout);
        Assert.Equal(16, budget.MaxExpressionDepth);
        Assert.Equal(128, budget.MaxExpressionNodes);
    }

    [Fact]
    public void ComputedFieldModes_AreExplicitAndQueryStoredAreNotLost()
    {
        Assert.Equal(
            new[] { ComputedFieldMode.Display, ComputedFieldMode.Query, ComputedFieldMode.Business, ComputedFieldMode.Stored },
            Enum.GetValues<ComputedFieldMode>());
    }
}


public sealed class ComputedFieldV2ExpressionParserTests
{
    private static ExpressionNode Parse(string json, ComputedFieldMode mode = ComputedFieldMode.Display)
    {
        using var document = JsonDocument.Parse(json);
        return new ComputedFieldV2ExpressionParser().Parse(
            document.RootElement,
            ExpressionParseOptions.ForComputedField(mode));
    }

    [Fact]
    public void Parser_AcceptsAllFrozenV2NodeKinds()
    {
        Assert.IsType<LiteralExpressionNode>(Parse("""{"kind":"literal","value":12.5}"""));
        Assert.IsType<FieldReferenceExpressionNode>(Parse("""{"kind":"field_ref","field":"total_amount"}"""));
        Assert.IsType<FieldPathReferenceExpressionNode>(Parse("""{"kind":"field_path_ref","field":"name","relationship_path":["order_customer"]}"""));
        Assert.IsType<AggregateReferenceExpressionNode>(Parse("""{"kind":"aggregate_ref","function":"count","relationship_id":"order_items"}"""));
        Assert.IsType<InputReferenceExpressionNode>(Parse("""{"kind":"input_ref","path":"request.quantity"}"""));
        Assert.IsType<UnaryExpressionNode>(Parse("""{"kind":"unary","op":"not","operand":{"kind":"literal","value":true}}"""));
        Assert.IsType<BinaryExpressionNode>(Parse("""{"kind":"binary","op":"mul","left":{"kind":"field_ref","field":"quantity"},"right":{"kind":"field_ref","field":"unit_price"}}"""));
        Assert.IsType<FunctionCallExpressionNode>(Parse("""{"kind":"call","function":"coalesce","args":[{"kind":"field_ref","field":"score"},{"kind":"literal","value":0}]}"""));
        Assert.IsType<ConditionalExpressionNode>(Parse("""{"kind":"conditional","condition":{"kind":"literal","value":true},"then":{"kind":"literal","value":1},"else":{"kind":"literal","value":0}}"""));
    }

    [Theory]
    [InlineData("""{"kind":"context_ref","name":"principal_id"}""")]
    [InlineData("""{"kind":"unknown_node","value":1}""")]
    [InlineData("""{"kind":"literal","value":1,"injected":true}""")]
    [InlineData("""{"kind":"binary","op":"regex_match","left":{"kind":"literal","value":"a"},"right":{"kind":"literal","value":"a"}}""")]
    [InlineData("""{"kind":"unary","op":"delete","operand":{"kind":"literal","value":true}}""")]
    public void Parser_RejectsNodesOutsideFrozenV2Contract(string json)
    {
        var error = Assert.Throws<ExpressionParseException>(() => Parse(json));
        Assert.Equal(ExpressionParseDiagnosticCodes.InvalidExpression, error.Code);
        Assert.DoesNotContain("principal_id", error.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(ComputedFieldMode.Query)]
    [InlineData(ComputedFieldMode.Stored)]
    public void Parser_RejectsUnapprovedComputationModes(ComputedFieldMode mode)
    {
        using var document = JsonDocument.Parse("""{"kind":"literal","value":1}""");
        var error = Assert.Throws<ExpressionParseException>(() =>
            new ComputedFieldV2ExpressionParser().Parse(document.RootElement, ExpressionParseOptions.ForComputedField(mode)));
        Assert.Equal(ExpressionParseDiagnosticCodes.UnsupportedMode, error.Code);
    }

    [Fact]
    public void Parser_RejectsAggregateReferencesInBusinessMode()
    {
        using var document = JsonDocument.Parse("""{"kind":"aggregate_ref","function":"count","relationship_id":"order_items"}""");
        var error = Assert.Throws<ExpressionParseException>(() =>
            new ComputedFieldV2ExpressionParser().Parse(document.RootElement, ExpressionParseOptions.ForComputedField(ComputedFieldMode.Business)));
        Assert.Equal(ExpressionParseDiagnosticCodes.UnsupportedMode, error.Code);
    }

    [Fact]
    public void Parser_RejectsDepthAndNodeBudgetOverflow()
    {
        var nested = """{"kind":"literal","value":true}""";
        for (var i = 0; i < 16; i++)
        {
            nested = $$"""{"kind":"unary","op":"not","operand":{{nested}}}""";
        }

        using var depthDocument = JsonDocument.Parse(nested);
        var depthError = Assert.Throws<ExpressionParseException>(() =>
            new ComputedFieldV2ExpressionParser().Parse(depthDocument.RootElement, ExpressionParseOptions.ForComputedField(ComputedFieldMode.Display)));
        Assert.Equal(ExpressionParseDiagnosticCodes.BudgetExceeded, depthError.Code);

        static string Balanced(int depth) =>
            depth == 0
                ? """{"kind":"literal","value":true}"""
                : $$"""{"kind":"binary","op":"and","left":{{Balanced(depth - 1)}},"right":{{Balanced(depth - 1)}}}""";

        using var nodeDocument = JsonDocument.Parse(Balanced(7));
        var nodeError = Assert.Throws<ExpressionParseException>(() =>
            new ComputedFieldV2ExpressionParser().Parse(nodeDocument.RootElement, ExpressionParseOptions.ForComputedField(ComputedFieldMode.Display)));
        Assert.Equal(ExpressionParseDiagnosticCodes.BudgetExceeded, nodeError.Code);
    }

    [Fact]
    public void Parser_RejectsDuplicateJsonProperties()
    {
        var error = Assert.Throws<ExpressionParseException>(
            () => Parse("""{"kind":"literal","value":1,"value":2}"""));

        Assert.Equal(ExpressionParseDiagnosticCodes.InvalidExpression, error.Code);
        Assert.Contains("duplicate", error.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Parser_ClonesLiteralJsonSoReturnedAstOutlivesSourceDocument()
    {
        LiteralExpressionNode parsed;
        using (var document = JsonDocument.Parse("""{"kind":"literal","value":"immutable"}"""))
        {
            parsed = Assert.IsType<LiteralExpressionNode>(
                new ComputedFieldV2ExpressionParser().Parse(
                    document.RootElement,
                    ExpressionParseOptions.ForComputedField(ComputedFieldMode.Display)));
        }

        Assert.Equal("immutable", parsed.Value.GetString());
    }
}


public sealed class ExpressionFunctionRegistryTests
{
    private static ExpressionFunctionDefinition CoalesceDefinition(
        IReadOnlySet<ComputedFieldMode>? modes = null) =>
        new(
            Name: "coalesce",
            Version: 1,
            Parameters:
            [
                new ExpressionFunctionParameter("value", ExpressionTypeDescriptor.Any),
                new ExpressionFunctionParameter("fallback", ExpressionTypeDescriptor.Any, Optional: true)
            ],
            ReturnType: ExpressionTypeDescriptor.Any,
            Deterministic: true,
            NullSemantics: ExpressionNullSemantics.Coalesce,
            ModeAllowlist: modes ?? new HashSet<ComputedFieldMode> { ComputedFieldMode.Display, ComputedFieldMode.Business },
            IntroducedIn: "2.0.0",
            Description: "Returns the first non-null argument.");

    [Fact]
    public void Registry_LoadsValidVersionedFunctions()
    {
        var registry = new InMemoryExpressionFunctionRegistry(3, [CoalesceDefinition()]);
        Assert.Equal(3, registry.RegistryVersion);
        Assert.True(registry.TryGet("coalesce", out var definition));
        Assert.NotNull(definition);
        Assert.Equal(ExpressionNullSemantics.Coalesce, definition!.NullSemantics);
        Assert.Equal(2, definition.Parameters.Count);
        Assert.Contains(ComputedFieldMode.Display, definition.ModeAllowlist);
        Assert.Contains(ComputedFieldMode.Business, definition.ModeAllowlist);
        Assert.False(registry.TryGet("random", out _));
    }

    [Fact]
    public void Registry_AcceptsNumberValueTypeFromFrozenSchema()
    {
        var function = CoalesceDefinition() with
        {
            Parameters = [new ExpressionFunctionParameter("value", ExpressionTypeDescriptor.Number)],
            ReturnType = ExpressionTypeDescriptor.Number
        };
        var registry = new InMemoryExpressionFunctionRegistry(1, [function]);
        Assert.True(registry.TryGet("coalesce", out var definition));
        Assert.Equal(ExpressionValueKind.Number, definition!.ReturnType.Kind);
    }

    [Fact]
    public void Registry_RejectsDuplicateFunctionNames()
    {
        var first = CoalesceDefinition();
        var second = first with { Version = 2 };
        Assert.Throws<ArgumentException>(() => new InMemoryExpressionFunctionRegistry(1, [first, second]));
    }

    [Fact]
    public void Registry_RejectsNonDeterministicFunctions()
    {
        var function = CoalesceDefinition() with { Deterministic = false };
        Assert.Throws<ArgumentException>(() => new InMemoryExpressionFunctionRegistry(1, [function]));
    }

    [Fact]
    public void Registry_RejectsUnknownEnumValuesAndUnsupportedSchemaTypes()
    {
        var invalidNullSemantics = CoalesceDefinition() with
        {
            NullSemantics = (ExpressionNullSemantics)999
        };
        Assert.Throws<ArgumentException>(() => new InMemoryExpressionFunctionRegistry(1, [invalidNullSemantics]));

        var invalidMode = CoalesceDefinition(new HashSet<ComputedFieldMode> { (ComputedFieldMode)999 });
        Assert.Throws<ArgumentException>(() => new InMemoryExpressionFunctionRegistry(1, [invalidMode]));

        var invalidType = CoalesceDefinition() with { ReturnType = ExpressionTypeDescriptor.Null };
        Assert.Throws<ArgumentException>(() => new InMemoryExpressionFunctionRegistry(1, [invalidType]));
    }

    [Fact]
    public void Registry_RejectsInvalidNumericMetadataAndOptionalParameterOrdering()
    {
        var invalidNumeric = CoalesceDefinition() with
        {
            ReturnType = new ExpressionTypeDescriptor(ExpressionValueKind.Decimal, Precision: 4, Scale: 6)
        };
        Assert.Throws<ArgumentException>(() => new InMemoryExpressionFunctionRegistry(1, [invalidNumeric]));

        var optionalBeforeRequired = CoalesceDefinition() with
        {
            Parameters =
            [
                new ExpressionFunctionParameter("optional", ExpressionTypeDescriptor.Any, Optional: true),
                new ExpressionFunctionParameter("required", ExpressionTypeDescriptor.Number)
            ]
        };
        Assert.Throws<ArgumentException>(() => new InMemoryExpressionFunctionRegistry(1, [optionalBeforeRequired]));
    }
}


public sealed class LegacyOperationV1ExpressionParserTests
{
    [Fact]
    public void LegacyParser_PreservesOperationV1NodesAndContextReferences()
    {
        using var document = JsonDocument.Parse(
            """{"kind":"binary","op":"coalesce","left":{"kind":"context_ref","name":"principal_id"},"right":{"kind":"literal","value":1}}""");

        var expression = new LegacyOperationV1ExpressionParser().Parse(document.RootElement, maxDepth: 32);

        var binary = Assert.IsType<BinaryExpressionNode>(expression);
        Assert.Equal("coalesce", binary.Operator);
        Assert.IsType<LegacyContextReferenceExpressionNode>(binary.Left);
        Assert.IsType<LiteralExpressionNode>(binary.Right);
    }

    [Theory]
    [InlineData("""{"kind":"context_ref","name":"not_allowed"}""")]
    [InlineData("""{"kind":"call","function":"http_get","args":[{"kind":"literal","value":"x"}]}""")]
    [InlineData("""{"kind":"binary","op":"exec","left":{"kind":"literal","value":1},"right":{"kind":"literal","value":2}}""")]
    public void LegacyParser_RejectsNamesOutsideOperationV1Whitelist(string json)
    {
        using var document = JsonDocument.Parse(json);
        var error = Assert.Throws<ExpressionParseException>(
            () => new LegacyOperationV1ExpressionParser().Parse(document.RootElement, maxDepth: 32));
        Assert.Equal(ExpressionParseDiagnosticCodes.InvalidExpression, error.Code);
    }
}


public sealed class OperationRuleEvaluatorFacadeTests
{
    [Fact]
    public void ExistingRuleEvaluatorApi_PreservesDecimalAndNestedInputBehavior()
    {
        var expression = RuleExpressionParser.Parse(
            """{"kind":"binary","op":"add","left":{"kind":"input_ref","path":"order.quantity"},"right":{"kind":"literal","value":1.25}}""");
        using var input = System.Text.Json.JsonDocument.Parse("""{"order":{"quantity":2.75}}""");
        var result = RuleEvaluator.Evaluate(
            expression,
            new RuleEvaluationContext(input: input.RootElement));

        Assert.Equal(RuleValueKind.Number, result.Kind);
        Assert.Equal(4m, result.NumberValue);
    }

    [Fact]
    public void ExistingRuleEvaluatorApi_PreservesThreeValuedLogicAndBudgetErrorCode()
    {
        var expression = RuleExpressionParser.Parse(
            """{"kind":"binary","op":"and","left":{"kind":"literal","value":false},"right":{"kind":"context_ref","name":"principal_id"}}""");
        var result = RuleEvaluator.Evaluate(expression);
        Assert.Equal(RuleValueKind.Bool, result.Kind);
        Assert.False(result.BoolValue);

        var budgetException = Assert.Throws<OperationException>(() =>
            RuleEvaluator.Evaluate(
                RuleExpressionParser.Parse("""{"kind":"literal","value":1}"""),
                budget: new RuleEvaluationBudget { MaxSteps = 0 }));
        Assert.Equal(OperationErrorCodes.RuleBudgetExceeded, budgetException.Code);
    }
}


public sealed class OperationRuleTypeCheckerFacadeTests
{
    [Fact]
    public void ExistingRuleTypeCheckerApi_PreservesNumberAndBooleanInference()
    {
        var expression = RuleExpressionParser.Parse(
            """{"kind":"binary","op":"gt","left":{"kind":"literal","value":2.5},"right":{"kind":"literal","value":1.5}}""");
        var result = RuleTypeChecker.Check(expression);
        Assert.True(result.IsValid);
        Assert.Equal(RuleValueType.Bool, result.Type);
    }

    [Fact]
    public void ExistingRuleTypeCheckerApi_PreservesFloatingPointDiagnostic()
    {
        var expression = new LiteralExpression(0.1d);
        var result = RuleTypeChecker.Check(expression);
        Assert.False(result.IsValid);
        Assert.Equal(OperationErrorCodes.RuleInvalid, result.Diagnostics[0].Code);
        Assert.Contains("Binary floating-point literals", result.Diagnostics[0].Message, StringComparison.Ordinal);
    }

    [Fact]
    public void TypeEnvironmentSupportsFieldPathAggregateAndServerContextContracts()
    {
        var engine = new TestExpressionTypeEnvironment();
        Assert.True(engine.TryGetFieldPathType(["order_customer"], "name", out var fieldPathType));
        Assert.Equal(ExpressionValueKind.String, fieldPathType!.Kind);
        Assert.True(engine.TryGetAggregateType(ExpressionAggregateFunction.Count, "order_items", null, out var countType));
        Assert.Equal(ExpressionValueKind.Number, countType!.Kind);
        Assert.True(engine.TryGetContextType("principal_id", out var principalType));
        Assert.Equal(ExpressionValueKind.String, principalType!.Kind);
    }

    private sealed class TestExpressionTypeEnvironment : IExpressionTypeEnvironment
    {
        public bool TryGetFieldType(string fieldId, out ExpressionTypeDescriptor? type)
        {
            type = null;
            return false;
        }

        public bool TryGetFieldPathType(IReadOnlyList<string> relationshipPath, string fieldId, out ExpressionTypeDescriptor? type)
        {
            type = relationshipPath.SequenceEqual(["order_customer"]) && fieldId == "name"
                ? ExpressionTypeDescriptor.String
                : null;
            return type is not null;
        }

        public bool TryGetAggregateType(ExpressionAggregateFunction function, string relationshipId, string? fieldId, out ExpressionTypeDescriptor? type)
        {
            type = function == ExpressionAggregateFunction.Count && relationshipId == "order_items"
                ? ExpressionTypeDescriptor.Number
                : null;
            return type is not null;
        }

        public bool TryGetInputType(string path, out ExpressionTypeDescriptor? type)
        {
            type = null;
            return false;
        }

        public bool TryGetContextType(string name, out ExpressionTypeDescriptor? type)
        {
            type = name == "principal_id" ? ExpressionTypeDescriptor.String : null;
            return type is not null;
        }
    }
}
