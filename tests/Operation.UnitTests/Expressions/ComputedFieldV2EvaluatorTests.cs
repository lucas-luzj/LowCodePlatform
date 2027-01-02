using System.Text.Json;
using LowCodePlatform.Expressions.Contracts;
using LowCodePlatform.Expressions.Engine.Evaluation;
using LowCodePlatform.Expressions.Engine.Functions;
using Xunit;

namespace LowCodePlatform.Operation.UnitTests.Expressions;

public sealed class ComputedFieldV2EvaluatorTests
{
    private static readonly ExpressionEvaluationBudget Budget =
        new(MaxSteps: 256, MaxDuration: TimeSpan.FromSeconds(1), MaxDepth: 16, MaxNodes: 128);

    [Fact]
    public void Evaluate_EnforcesStructuralNodeBudgetEvenWhenBooleanEvaluationShortCircuits()
    {
        var expression = new BinaryExpressionNode(
            "and",
            Literal("false"),
            new BinaryExpressionNode("eq", Literal("1"), Literal("1")));
        var budget = new ExpressionEvaluationBudget(
            MaxSteps: 256,
            MaxDuration: TimeSpan.FromSeconds(1),
            MaxDepth: 16,
            MaxNodes: 2);

        var exception = Assert.Throws<ExpressionEvaluationException>(() =>
            new ComputedFieldV2Evaluator().Evaluate(expression, Context(), Registry(), budget));

        Assert.Equal(ExpressionEvaluationErrorCodes.ComputedFieldBudgetExceeded, exception.Code);
    }

    [Fact]
    public void Evaluate_UsesAuthorizedTypedMoneyAndQuantityValues()
    {
        var context = Context(
            fields: new Dictionary<string, ExpressionValue>(StringComparer.Ordinal)
            {
                ["quantity"] = new ExpressionValue.QuantityValue(3m, "piece"),
                ["unit_price"] = new ExpressionValue.MoneyValue(12.50m, "CNY")
            });

        var expression = new BinaryExpressionNode(
            "mul",
            new FieldReferenceExpressionNode("quantity"),
            new FieldReferenceExpressionNode("unit_price"));

        var result = new ComputedFieldV2Evaluator().Evaluate(expression, context, Registry(), Budget);

        var money = Assert.IsType<ExpressionValue.MoneyValue>(result);
        Assert.Equal(37.50m, money.Amount);
        Assert.Equal("CNY", money.Currency);
    }

    [Fact]
    public void Evaluate_PreservesEqualityForDateUuidEnumAndReferenceValues()
    {
        var identity = Guid.Parse("11111111-1111-4111-8111-111111111111");
        var context = Context(fields: new Dictionary<string, ExpressionValue>(StringComparer.Ordinal)
        {
            ["date_a"] = new ExpressionValue.DateValue(new DateOnly(2027, 1, 1)),
            ["date_b"] = new ExpressionValue.DateValue(new DateOnly(2027, 1, 1)),
            ["datetime_a"] = new ExpressionValue.DateTimeValue(DateTimeOffset.Parse("2027-01-01T00:00:00Z")),
            ["datetime_b"] = new ExpressionValue.DateTimeValue(DateTimeOffset.Parse("2027-01-01T08:00:00+08:00")),
            ["uuid_a"] = new ExpressionValue.UuidValue(identity),
            ["uuid_b"] = new ExpressionValue.UuidValue(identity),
            ["enum_a"] = new ExpressionValue.EnumValue("Approved"),
            ["enum_b"] = new ExpressionValue.EnumValue("Approved"),
            ["reference_a"] = new ExpressionValue.ReferenceValue(identity),
            ["reference_b"] = new ExpressionValue.ReferenceValue(identity)
        });
        var evaluator = new ComputedFieldV2Evaluator();
        var pairs = new[]
        {
            ("date_a", "date_b"),
            ("datetime_a", "datetime_b"),
            ("uuid_a", "uuid_b"),
            ("enum_a", "enum_b"),
            ("reference_a", "reference_b")
        };

        foreach (var (left, right) in pairs)
        {
            var result = evaluator.Evaluate(
                new BinaryExpressionNode(
                    "eq",
                    new FieldReferenceExpressionNode(left),
                    new FieldReferenceExpressionNode(right)),
                context,
                Registry(),
                Budget);

            Assert.Equal(new ExpressionValue.BooleanValue(true), result);
        }
    }

    [Theory]
    [InlineData("add", "money")]
    [InlineData("sub", "money")]
    [InlineData("gt", "money")]
    [InlineData("add", "quantity")]
    [InlineData("sub", "quantity")]
    [InlineData("lt", "quantity")]
    public void Evaluate_RejectsMoneyCurrencyAndQuantityUnitMismatches(string op, string valueKind)
    {
        var fields = valueKind == "money"
            ? new Dictionary<string, ExpressionValue>(StringComparer.Ordinal)
            {
                ["left"] = new ExpressionValue.MoneyValue(10m, "CNY"),
                ["right"] = new ExpressionValue.MoneyValue(2m, "USD")
            }
            : new Dictionary<string, ExpressionValue>(StringComparer.Ordinal)
            {
                ["left"] = new ExpressionValue.QuantityValue(10m, "piece"),
                ["right"] = new ExpressionValue.QuantityValue(2m, "kg")
            };
        var expression = new BinaryExpressionNode(
            op,
            new FieldReferenceExpressionNode("left"),
            new FieldReferenceExpressionNode("right"));

        var exception = Assert.Throws<ExpressionEvaluationException>(() =>
            new ComputedFieldV2Evaluator().Evaluate(expression, Context(fields), Registry(), Budget));

        Assert.Equal(ExpressionEvaluationErrorCodes.ComputedFieldTypeMismatch, exception.Code);
    }

    [Fact]
    public void Evaluate_MultipliesMoneyAndQuantityInEitherOperandOrder()
    {
        var context = Context(
            fields: new Dictionary<string, ExpressionValue>(StringComparer.Ordinal)
            {
                ["quantity"] = new ExpressionValue.QuantityValue(4m, "piece"),
                ["unit_price"] = new ExpressionValue.MoneyValue(8m, "CNY")
            });
        var evaluator = new ComputedFieldV2Evaluator();

        var quantityFirst = evaluator.Evaluate(
            new BinaryExpressionNode("mul", new FieldReferenceExpressionNode("quantity"), new FieldReferenceExpressionNode("unit_price")),
            context, Registry(), Budget);
        var moneyFirst = evaluator.Evaluate(
            new BinaryExpressionNode("mul", new FieldReferenceExpressionNode("unit_price"), new FieldReferenceExpressionNode("quantity")),
            context, Registry(), Budget);

        Assert.Equal(new ExpressionValue.MoneyValue(32m, "CNY"), quantityFirst);
        Assert.Equal(new ExpressionValue.MoneyValue(32m, "CNY"), moneyFirst);
    }

    [Fact]
    public void Evaluate_PreservesNullMissingUnknownAndThreeValuedComparisonSemantics()
    {
        var evaluator = new ComputedFieldV2Evaluator();
        var context = Context();

        var nullArithmetic = evaluator.Evaluate(
            new BinaryExpressionNode("add", Literal("null"), Literal("1")),
            context,
            Registry(),
            Budget);
        var nullComparison = evaluator.Evaluate(
            new BinaryExpressionNode("gt", Literal("1"), Literal("null")),
            context,
            Registry(),
            Budget);
        var missingCondition = evaluator.Evaluate(
            new ConditionalExpressionNode(
                new FieldReferenceExpressionNode("missing_condition"),
                Literal("1"),
                Literal("2")),
            context,
            Registry(),
            Budget);

        Assert.IsType<ExpressionValue.NullValue>(nullArithmetic);
        Assert.IsType<ExpressionValue.UnknownValue>(nullComparison);
        Assert.IsType<ExpressionValue.UnknownValue>(missingCondition);
    }

    [Fact]
    public void Evaluate_ResolvesRelationshipPathsAndFilterSpecificAuthorizedAggregates()
    {
        var filter = new BinaryExpressionNode(
            "gt",
            new FieldReferenceExpressionNode("quantity"),
            Literal("0"));
        var aggregate = new AggregateReferenceExpressionNode(
            ExpressionAggregateFunction.Sum,
            "order_lines",
            "line_amount",
            filter);
        var filterVariant = new AggregateReferenceExpressionNode(
            ExpressionAggregateFunction.Sum,
            "order_lines",
            "line_amount",
            new BinaryExpressionNode(
                "gt",
                new FieldReferenceExpressionNode("quantity"),
                Literal("1")));

        var context = Context(
            fields: new Dictionary<string, ExpressionValue>(StringComparer.Ordinal)
            {
                ["order_customer.customer_level"] = new ExpressionValue.StringValue("gold")
            },
            aggregates: new Dictionary<string, ExpressionValue>(StringComparer.Ordinal)
            {
                [ExpressionAggregateReferenceKey.Create(aggregate)] = new ExpressionValue.MoneyValue(250m, "CNY")
            });

        var evaluator = new ComputedFieldV2Evaluator();
        var relationshipValue = evaluator.Evaluate(
            new FieldPathReferenceExpressionNode("customer_level", ["order_customer"]),
            context,
            Registry(),
            Budget);
        var aggregateValue = evaluator.Evaluate(aggregate, context, Registry(), Budget);

        Assert.Equal("gold", Assert.IsType<ExpressionValue.StringValue>(relationshipValue).Value);
        var money = Assert.IsType<ExpressionValue.MoneyValue>(aggregateValue);
        Assert.Equal(250m, money.Amount);
        Assert.NotEqual(
            ExpressionAggregateReferenceKey.Create(aggregate),
            ExpressionAggregateReferenceKey.Create(filterVariant));
    }

    [Fact]
    public void Evaluate_UsesPinnedFunctionRegistryAndDeterministicRounding()
    {
        var expression = new FunctionCallExpressionNode(
            "round",
            new ExpressionNode[] { Literal("1.25"), Literal("1") });

        var result = new ComputedFieldV2Evaluator().Evaluate(
            expression,
            Context(),
            Registry(),
            Budget);

        Assert.Equal(1.3m, Assert.IsType<ExpressionValue.DecimalValue>(result).Value);
    }

    [Theory]
    [InlineData("min", 3m)]
    [InlineData("max", 3m)]
    public void Evaluate_SkipNullFunctionWithOneRemainingArgumentReturnsThatArgument(
        string functionName,
        decimal expected)
    {
        var registry = MinMaxRegistry(functionName);
        var expression = new FunctionCallExpressionNode(
            functionName,
            new ExpressionNode[] { Literal("3"), Literal("null") });

        var result = new ComputedFieldV2Evaluator().Evaluate(
            expression, Context(), registry, Budget);

        Assert.Equal(expected, Assert.IsType<ExpressionValue.DecimalValue>(result).Value);
    }

    [Theory]
    [InlineData("min")]
    [InlineData("max")]
    public void Evaluate_SkipNullFunctionWithNoRemainingArgumentsReturnsNull(string functionName)
    {
        var expression = new FunctionCallExpressionNode(
            functionName,
            new ExpressionNode[] { Literal("null"), Literal("null") });

        var result = new ComputedFieldV2Evaluator().Evaluate(
            expression, Context(), MinMaxRegistry(functionName), Budget);

        Assert.IsType<ExpressionValue.NullValue>(result);
    }

    private static InMemoryExpressionFunctionRegistry MinMaxRegistry(string functionName) =>
        new(
            1,
            [
                new ExpressionFunctionDefinition(
                    Name: functionName,
                    Version: 1,
                    Parameters:
                    [
                        new ExpressionFunctionParameter("value_1", ExpressionTypeDescriptor.Number),
                        new ExpressionFunctionParameter("value_2", ExpressionTypeDescriptor.Number),
                        new ExpressionFunctionParameter("value_3", ExpressionTypeDescriptor.Number, Optional: true)
                    ],
                    ReturnType: ExpressionTypeDescriptor.Number,
                    Deterministic: true,
                    NullSemantics: ExpressionNullSemantics.Skip,
                    ModeAllowlist: new HashSet<ComputedFieldMode> { ComputedFieldMode.Display },
                    IntroducedIn: "1.0.0")
            ]);

    [Fact]
    public void Evaluate_ImplementsEveryFunctionInThePinnedProductionRegistry()
    {
        var registry = JsonExpressionFunctionRegistryLoader.LoadEmbeddedDefault();
        var evaluator = new ComputedFieldV2Evaluator();
        var cases = new (string Name, ExpressionNode[] Args, ExpressionValue Expected)[]
        {
            ("abs", [Literal("-3")], new ExpressionValue.IntegerValue(3)),
            ("ceil", [Literal("1.2")], new ExpressionValue.DecimalValue(2m)),
            ("coalesce", [Literal("null"), Literal("7")], new ExpressionValue.IntegerValue(7)),
            ("contains", [Literal("\"alpha\""), Literal("\"ph\"")], new ExpressionValue.BooleanValue(true)),
            ("ends_with", [Literal("\"alpha\""), Literal("\"ha\"")], new ExpressionValue.BooleanValue(true)),
            ("floor", [Literal("1.8")], new ExpressionValue.DecimalValue(1m)),
            ("len", [Literal("\"abcd\"")], new ExpressionValue.IntegerValue(4)),
            ("lower", [Literal("\"ABC\"")], new ExpressionValue.StringValue("abc")),
            ("max", [Literal("1"), Literal("2")], new ExpressionValue.DecimalValue(2m)),
            ("min", [Literal("1"), Literal("2")], new ExpressionValue.DecimalValue(1m)),
            ("round", [Literal("1.25"), Literal("1")], new ExpressionValue.DecimalValue(1.3m)),
            ("starts_with", [Literal("\"alpha\""), Literal("\"al\"")], new ExpressionValue.BooleanValue(true)),
            ("trim", [Literal("\"  x  \"")], new ExpressionValue.StringValue("x")),
            ("trunc", [Literal("-1.8")], new ExpressionValue.DecimalValue(-1m)),
            ("upper", [Literal("\"abc\"")], new ExpressionValue.StringValue("ABC"))
        };

        Assert.Equal(
            registry.GetAll().Select(function => function.Name).OrderBy(name => name, StringComparer.Ordinal),
            cases.Select(testCase => testCase.Name).OrderBy(name => name, StringComparer.Ordinal));

        foreach (var (name, arguments, expected) in cases)
        {
            var actual = evaluator.Evaluate(
                new FunctionCallExpressionNode(name, arguments),
                Context(),
                registry,
                Budget);
            Assert.Equal(expected, actual);
        }
    }

    [Theory]
    [InlineData("div")]
    [InlineData("mod")]
    public void Evaluate_RejectsDivisionAndModuloByZero(string operation)
    {
        var expression = new BinaryExpressionNode(operation, Literal("7"), Literal("0"));

        var exception = Assert.Throws<ExpressionEvaluationException>(() =>
            new ComputedFieldV2Evaluator().Evaluate(expression, Context(), Registry(), Budget));

        Assert.Equal(ExpressionEvaluationErrorCodes.ComputedFieldEvaluationFailed, exception.Code);
    }

    [Fact]
    public void Evaluate_RejectsIntegerArithmeticOverflow()
    {
        var expression = new BinaryExpressionNode(
            "add",
            Literal("9223372036854775807"),
            Literal("1"));

        var exception = Assert.Throws<ExpressionEvaluationException>(() =>
            new ComputedFieldV2Evaluator().Evaluate(expression, Context(), Registry(), Budget));

        Assert.Equal(ExpressionEvaluationErrorCodes.ComputedFieldEvaluationFailed, exception.Code);
    }

    [Fact]
    public void Evaluate_RejectsRequestContextAndUnsupportedModes()
    {
        var evaluator = new ComputedFieldV2Evaluator();
        var contextReference = Assert.Throws<ExpressionEvaluationException>(() =>
            evaluator.Evaluate(
                new LegacyContextReferenceExpressionNode("principal_id"),
                Context(),
                Registry(),
                Budget));

        var queryMode = Assert.Throws<ExpressionEvaluationException>(() =>
            evaluator.Evaluate(
                Literal("1"),
                Context(mode: ComputedFieldMode.Query),
                Registry(),
                Budget));

        Assert.Equal(ExpressionEvaluationErrorCodes.ComputedFieldTypeMismatch, contextReference.Code);
        Assert.Equal(ExpressionEvaluationErrorCodes.ComputedFieldEvaluationFailed, queryMode.Code);
    }

    [Fact]
    public void Evaluate_FailsClosedWhenFunctionIsNotRegisteredOrImplemented()
    {
        var evaluator = new ComputedFieldV2Evaluator();
        var missing = Assert.Throws<ExpressionEvaluationException>(() =>
            evaluator.Evaluate(
                new FunctionCallExpressionNode("not_registered", new ExpressionNode[] { Literal("1") }),
                Context(),
                Registry(),
                Budget));

        var registeredButUnsupported = Assert.Throws<ExpressionEvaluationException>(() =>
            evaluator.Evaluate(
                new FunctionCallExpressionNode("custom_calc", new ExpressionNode[] { Literal("1") }),
                Context(),
                Registry(includeCustom: true),
                Budget));

        Assert.Equal(ExpressionEvaluationErrorCodes.ComputedFieldTypeMismatch, missing.Code);
        Assert.Equal(ExpressionEvaluationErrorCodes.ComputedFieldEvaluationFailed, registeredButUnsupported.Code);
    }

    [Fact]
    public void Evaluate_FailsClosedWhenNodeBudgetIsExceeded()
    {
        var expression = new BinaryExpressionNode("add", Literal("1"), Literal("2"));
        var exception = Assert.Throws<ExpressionEvaluationException>(() =>
            new ComputedFieldV2Evaluator().Evaluate(
                expression,
                Context(),
                Registry(),
                new ExpressionEvaluationBudget(
                    MaxSteps: 10,
                    MaxDuration: TimeSpan.FromSeconds(1),
                    MaxDepth: 16,
                    MaxNodes: 2)));

        Assert.Equal(ExpressionEvaluationErrorCodes.ComputedFieldBudgetExceeded, exception.Code);
    }

    private static ExpressionEvaluationContext Context(
        IReadOnlyDictionary<string, ExpressionValue>? fields = null,
        IReadOnlyDictionary<string, ExpressionValue>? aggregates = null,
        ComputedFieldMode mode = ComputedFieldMode.Display) =>
        new(
            fields ?? new Dictionary<string, ExpressionValue>(StringComparer.Ordinal),
            new Dictionary<string, ExpressionValue>(StringComparer.Ordinal),
            ComputationMode: mode,
            AggregateValues: aggregates);

    private static InMemoryExpressionFunctionRegistry Registry(bool includeCustom = false)
    {
        var functions = new List<ExpressionFunctionDefinition>
        {
            new(
                Name: "round",
                Version: 1,
                Parameters:
                [
                    new ExpressionFunctionParameter("value", ExpressionTypeDescriptor.Decimal),
                    new ExpressionFunctionParameter("digits", ExpressionTypeDescriptor.Integer, Optional: true)
                ],
                ReturnType: ExpressionTypeDescriptor.Decimal,
                Deterministic: true,
                NullSemantics: ExpressionNullSemantics.Propagate,
                ModeAllowlist: new HashSet<ComputedFieldMode>
                {
                    ComputedFieldMode.Display,
                    ComputedFieldMode.Business
                },
                IntroducedIn: "1.0.0")
        };

        if (includeCustom)
        {
            functions.Add(new ExpressionFunctionDefinition(
                Name: "custom_calc",
                Version: 1,
                Parameters: [new ExpressionFunctionParameter("value", ExpressionTypeDescriptor.Decimal)],
                ReturnType: ExpressionTypeDescriptor.Decimal,
                Deterministic: true,
                NullSemantics: ExpressionNullSemantics.Propagate,
                ModeAllowlist: new HashSet<ComputedFieldMode> { ComputedFieldMode.Display },
                IntroducedIn: "1.0.0"));
        }

        return new InMemoryExpressionFunctionRegistry(1, functions);
    }

    private static LiteralExpressionNode Literal(string json)
    {
        using var document = JsonDocument.Parse(json);
        return new LiteralExpressionNode(document.RootElement.Clone());
    }
}
