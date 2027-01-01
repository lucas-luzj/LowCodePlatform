using System.Text.Json;
using LowCodePlatform.Expressions.Contracts;
using LowCodePlatform.Expressions.Engine.Functions;
using LowCodePlatform.Expressions.Engine.Typing;
using Xunit;

namespace LowCodePlatform.Operation.UnitTests.Expressions;

public sealed class ComputedFieldV2TypeCheckerTests
{
    private static readonly ExpressionParseOptions DisplayOptions =
        ExpressionParseOptions.ForComputedField(ComputedFieldMode.Display);

    [Fact]
    public void Check_AcceptsTypedConditionalAndRegistryFunction()
    {
        var environment = new TestEnvironment();
        environment.Fields["amount"] = new ExpressionTypeDescriptor(
            ExpressionValueKind.Decimal,
            Precision: 18,
            Scale: 2);
        var expression = new ConditionalExpressionNode(
            new BinaryExpressionNode(
                "gt",
                new FieldReferenceExpressionNode("amount"),
                Literal("0")),
            new FunctionCallExpressionNode(
                "round",
                new ExpressionNode[]
                {
                    new FieldReferenceExpressionNode("amount"),
                    Literal("2")
                }),
            Literal("0"));

        var result = new ComputedFieldV2TypeChecker().Check(
            expression,
            environment,
            CreateRegistry(RoundFunction()),
            DisplayOptions);

        Assert.True(result.IsValid);
        Assert.Equal(ExpressionValueKind.Decimal, result.ResultType.Kind);
        Assert.Empty(result.Diagnostics);
    }

    [Fact]
    public void Check_RejectsUnknownFunctionsAndLegacyRequestContextReferences()
    {
        var checker = new ComputedFieldV2TypeChecker();
        var environment = new TestEnvironment();
        var registry = CreateRegistry(RoundFunction());

        var unknown = checker.Check(
            new FunctionCallExpressionNode("unknown_function", new ExpressionNode[] { Literal("1") }),
            environment,
            registry,
            DisplayOptions);
        var context = checker.Check(
            new LegacyContextReferenceExpressionNode("principal_id"),
            environment,
            registry,
            DisplayOptions);

        Assert.False(unknown.IsValid);
        Assert.Contains(unknown.Diagnostics, diagnostic =>
            diagnostic.Code == ExpressionTypeCheckDiagnosticCodes.TypeMismatch);
        Assert.False(context.IsValid);
        Assert.Contains(context.Diagnostics, diagnostic =>
            diagnostic.Code == ExpressionTypeCheckDiagnosticCodes.TypeMismatch);
    }

    [Fact]
    public void Check_InfersCoalesceResultTypeAndRejectsIncompatibleFallbacks()
    {
        var environment = new TestEnvironment();
        environment.Fields["amount"] = new ExpressionTypeDescriptor(
            ExpressionValueKind.Decimal, Precision: 18, Scale: 2);
        var registry = CreateRegistry(
            new ExpressionFunctionDefinition(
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
                ModeAllowlist: new HashSet<ComputedFieldMode>
                {
                    ComputedFieldMode.Display,
                    ComputedFieldMode.Business
                },
                IntroducedIn: "2.0.0"));

        var checker = new ComputedFieldV2TypeChecker();
        var valid = checker.Check(
            new FunctionCallExpressionNode(
                "coalesce",
                new ExpressionNode[]
                {
                    new FieldReferenceExpressionNode("amount"),
                    Literal("null")
                }),
            environment,
            registry,
            DisplayOptions);
        var invalid = checker.Check(
            new FunctionCallExpressionNode(
                "coalesce",
                new ExpressionNode[]
                {
                    new FieldReferenceExpressionNode("amount"),
                    Literal(""" "text" """)
                }),
            environment,
            registry,
            DisplayOptions);

        Assert.True(valid.IsValid);
        Assert.Equal(ExpressionValueKind.Decimal, valid.ResultType.Kind);
        Assert.False(invalid.IsValid);
        Assert.Contains(invalid.Diagnostics, diagnostic =>
            diagnostic.Code == ExpressionTypeCheckDiagnosticCodes.TypeMismatch);
    }

    [Fact]
    public void Check_RejectsMoneyCurrencyAndQuantityUnitMismatches()
    {
        var environment = new TestEnvironment();
        environment.Fields["usd_amount"] = new ExpressionTypeDescriptor(
            ExpressionValueKind.Money, Currency: "USD", Precision: 18, Scale: 2);
        environment.Fields["eur_amount"] = new ExpressionTypeDescriptor(
            ExpressionValueKind.Money, Currency: "EUR", Precision: 18, Scale: 2);
        environment.Fields["length_mm"] = new ExpressionTypeDescriptor(
            ExpressionValueKind.Quantity, Unit: "mm", Precision: 18, Scale: 3);
        environment.Fields["weight_kg"] = new ExpressionTypeDescriptor(
            ExpressionValueKind.Quantity, Unit: "kg", Precision: 18, Scale: 3);
        var checker = new ComputedFieldV2TypeChecker();
        var registry = CreateRegistry(RoundFunction());

        var money = checker.Check(
            new BinaryExpressionNode(
                "add",
                new FieldReferenceExpressionNode("usd_amount"),
                new FieldReferenceExpressionNode("eur_amount")),
            environment,
            registry,
            DisplayOptions);
        var quantity = checker.Check(
            new BinaryExpressionNode(
                "add",
                new FieldReferenceExpressionNode("length_mm"),
                new FieldReferenceExpressionNode("weight_kg")),
            environment,
            registry,
            DisplayOptions);

        Assert.False(money.IsValid);
        Assert.Contains(money.Diagnostics, diagnostic =>
            diagnostic.Code == ExpressionTypeCheckDiagnosticCodes.TypeMismatch);
        Assert.False(quantity.IsValid);
        Assert.Contains(quantity.Diagnostics, diagnostic =>
            diagnostic.Code == ExpressionTypeCheckDiagnosticCodes.TypeMismatch);
    }

    [Fact]
    public void Check_AcceptsFrozenQuantityTimesMoneyDisplayVector()
    {
        var environment = new TestEnvironment();
        environment.Fields["quantity"] = new ExpressionTypeDescriptor(
            ExpressionValueKind.Quantity, Unit: "piece", Precision: 18, Scale: 2);
        environment.Fields["unit_price"] = new ExpressionTypeDescriptor(
            ExpressionValueKind.Money, Currency: "CNY", Precision: 18, Scale: 2);

        var result = new ComputedFieldV2TypeChecker().Check(
            new BinaryExpressionNode(
                "mul",
                new FieldReferenceExpressionNode("quantity"),
                new FieldReferenceExpressionNode("unit_price")),
            environment,
            CreateRegistry(RoundFunction()),
            DisplayOptions);

        Assert.True(result.IsValid);
        Assert.Equal(ExpressionValueKind.Money, result.ResultType.Kind);
        Assert.Equal("CNY", result.ResultType.Currency);
    }

    [Fact]
    public void Check_UsesExactDateAndDateTimeTypesAndPreservesTypedArithmetic()
    {
        var environment = new TestEnvironment();
        environment.Fields["created_at"] = new ExpressionTypeDescriptor(ExpressionValueKind.DateTime);
        environment.Fields["due_date"] = new ExpressionTypeDescriptor(ExpressionValueKind.Date);
        environment.Fields["unit_price"] = new ExpressionTypeDescriptor(
            ExpressionValueKind.Money, Currency: "CNY", Precision: 18, Scale: 2);
        environment.Fields["quantity"] = new ExpressionTypeDescriptor(
            ExpressionValueKind.Quantity, Unit: "piece", Precision: 18, Scale: 3);
        var checker = new ComputedFieldV2TypeChecker();
        var registry = CreateRegistry(RoundFunction());

        var dateTimeComparison = checker.Check(
            new BinaryExpressionNode("gte",
                new FieldReferenceExpressionNode("created_at"),
                new FieldReferenceExpressionNode("created_at")),
            environment, registry, DisplayOptions);
        var crossTemporalComparison = checker.Check(
            new BinaryExpressionNode("gte",
                new FieldReferenceExpressionNode("created_at"),
                new FieldReferenceExpressionNode("due_date")),
            environment, registry, DisplayOptions);
        var typedProduct = checker.Check(
            new BinaryExpressionNode("mul",
                new FieldReferenceExpressionNode("unit_price"),
                new FieldReferenceExpressionNode("quantity")),
            environment, registry, DisplayOptions);
        var typedDivision = checker.Check(
            new BinaryExpressionNode("div",
                new FieldReferenceExpressionNode("unit_price"),
                Literal("2")),
            environment, registry, DisplayOptions);

        Assert.True(dateTimeComparison.IsValid);
        Assert.Equal(ExpressionValueKind.Boolean, dateTimeComparison.ResultType.Kind);
        Assert.False(crossTemporalComparison.IsValid);
        Assert.Contains(crossTemporalComparison.Diagnostics,
            diagnostic => diagnostic.Code == ExpressionTypeCheckDiagnosticCodes.TypeMismatch);
        Assert.True(typedProduct.IsValid);
        Assert.Equal(ExpressionValueKind.Money, typedProduct.ResultType.Kind);
        Assert.Equal("CNY", typedProduct.ResultType.Currency);
        Assert.True(typedDivision.IsValid);
        Assert.Equal(ExpressionValueKind.Money, typedDivision.ResultType.Kind);
        Assert.Equal("CNY", typedDivision.ResultType.Currency);
    }

    [Fact]
    public void Check_AlignsNullPropagationWithRuntimeWithoutSkippingOtherOperandTypeChecks()
    {
        var environment = new TestEnvironment();
        environment.Fields["amount"] = new ExpressionTypeDescriptor(
            ExpressionValueKind.Decimal, Precision: 18, Scale: 2);
        environment.Fields["money"] = new ExpressionTypeDescriptor(
            ExpressionValueKind.Money, Currency: "CNY", Precision: 18, Scale: 2);
        environment.Fields["quantity"] = new ExpressionTypeDescriptor(
            ExpressionValueKind.Quantity, Unit: "piece", Precision: 18, Scale: 3);
        environment.Fields["text"] = ExpressionTypeDescriptor.String;
        var checker = new ComputedFieldV2TypeChecker();
        var registry = CreateRegistry(RoundFunction());

        var numeric = checker.Check(
            new BinaryExpressionNode("add", Literal("null"), new FieldReferenceExpressionNode("amount")),
            environment, registry, DisplayOptions);
        var money = checker.Check(
            new BinaryExpressionNode("add", new FieldReferenceExpressionNode("money"), Literal("null")),
            environment, registry, DisplayOptions);
        var quantity = checker.Check(
            new BinaryExpressionNode("mul", Literal("null"), new FieldReferenceExpressionNode("quantity")),
            environment, registry, DisplayOptions);
        var boolean = checker.Check(
            new BinaryExpressionNode("and", Literal("null"), Literal("true")),
            environment, registry, DisplayOptions);
        var conditional = checker.Check(
            new ConditionalExpressionNode(Literal("null"), Literal("1"), Literal("2")),
            environment, registry, DisplayOptions);
        var membership = checker.Check(
            new BinaryExpressionNode("in", Literal("null"), Literal("[1,2]")),
            environment, registry, DisplayOptions);
        var invalidLogical = checker.Check(
            new BinaryExpressionNode("and", Literal("null"), Literal("\"not_boolean\"")),
            environment, registry, DisplayOptions);
        var invalidMembership = checker.Check(
            new BinaryExpressionNode("in", Literal("null"), Literal("\"not_a_list\"")),
            environment, registry, DisplayOptions);
        var concatenation = checker.Check(
            new BinaryExpressionNode("concat", Literal("null"), Literal("\"text\"")),
            environment, registry, DisplayOptions);
        var invalidArithmetic = checker.Check(
            new BinaryExpressionNode("add", Literal("null"), Literal("\"text\"")),
            environment, registry, DisplayOptions);

        Assert.True(numeric.IsValid);
        Assert.Equal(ExpressionValueKind.Decimal, numeric.ResultType.Kind);
        Assert.True(money.IsValid);
        Assert.Equal(ExpressionValueKind.Money, money.ResultType.Kind);
        Assert.Equal("CNY", money.ResultType.Currency);
        Assert.True(quantity.IsValid);
        Assert.Equal(ExpressionValueKind.Quantity, quantity.ResultType.Kind);
        Assert.Equal("piece", quantity.ResultType.Unit);
        Assert.True(boolean.IsValid);
        Assert.Equal(ExpressionValueKind.Boolean, boolean.ResultType.Kind);
        Assert.True(conditional.IsValid);
        Assert.Equal(ExpressionValueKind.Integer, conditional.ResultType.Kind);
        Assert.True(membership.IsValid);
        Assert.Equal(ExpressionValueKind.Boolean, membership.ResultType.Kind);
        Assert.True(concatenation.IsValid);
        Assert.Equal(ExpressionValueKind.String, concatenation.ResultType.Kind);
        Assert.False(invalidLogical.IsValid);
        Assert.False(invalidMembership.IsValid);
        Assert.False(invalidArithmetic.IsValid);
    }

    [Fact]
    public void Check_AllowsNullOrderingComparisonForThreeValuedRuntimeSemantics()
    {
        var environment = new TestEnvironment();
        environment.Fields["amount"] = new ExpressionTypeDescriptor(ExpressionValueKind.Decimal);

        var result = new ComputedFieldV2TypeChecker().Check(
            new BinaryExpressionNode(
                "gt",
                new FieldReferenceExpressionNode("amount"),
                Literal("null")),
            environment,
            CreateRegistry(RoundFunction()),
            DisplayOptions);

        Assert.True(result.IsValid);
        Assert.Equal(ExpressionValueKind.Boolean, result.ResultType.Kind);
    }

    [Fact]
    public void Check_ResolvesFieldPathAggregateAndChecksAggregateFilter()
    {
        var environment = new TestEnvironment();
        environment.FieldPaths["order_customer:customer_level"] =
            new ExpressionTypeDescriptor(ExpressionValueKind.String);
        environment.Aggregates["Sum:order_lines:line_amount"] =
            new ExpressionTypeDescriptor(ExpressionValueKind.Decimal, Precision: 18, Scale: 2);
        var expression = new BinaryExpressionNode(
            "add",
            new AggregateReferenceExpressionNode(
                ExpressionAggregateFunction.Sum,
                "order_lines",
                "line_amount",
                new BinaryExpressionNode(
                    "gt",
                    new FieldReferenceExpressionNode("quantity"),
                    Literal("0"))),
            Literal("1"));
        environment.Fields["quantity"] = new ExpressionTypeDescriptor(ExpressionValueKind.Integer);

        var result = new ComputedFieldV2TypeChecker().Check(
            expression,
            environment,
            CreateRegistry(RoundFunction()),
            DisplayOptions);

        Assert.True(result.IsValid);
        Assert.Equal(ExpressionValueKind.Decimal, result.ResultType.Kind);
    }

    [Fact]
    public void Check_RejectsNonBooleanAggregateFilterAndUnknownDependencies()
    {
        var environment = new TestEnvironment();
        environment.Aggregates["Count:items:"] = ExpressionTypeDescriptor.Integer;
        environment.Fields["text_filter"] = ExpressionTypeDescriptor.String;
        var checker = new ComputedFieldV2TypeChecker();
        var registry = CreateRegistry(RoundFunction());

        var invalidFilter = checker.Check(
            new AggregateReferenceExpressionNode(
                ExpressionAggregateFunction.Count,
                "items",
                Filter: new FieldReferenceExpressionNode("text_filter")),
            environment,
            registry,
            DisplayOptions);
        var unknownField = checker.Check(
            new FieldReferenceExpressionNode("unpublished_field"),
            environment,
            registry,
            DisplayOptions);

        Assert.False(invalidFilter.IsValid);
        Assert.Contains(invalidFilter.Diagnostics, diagnostic =>
            diagnostic.Code == ExpressionTypeCheckDiagnosticCodes.TypeMismatch);
        Assert.False(unknownField.IsValid);
    }

    [Fact]
    public void Check_EnforcesFunctionModeAllowlistAndExpressionBudgets()
    {
        var checker = new ComputedFieldV2TypeChecker();
        var environment = new TestEnvironment();
        var displayOnly = CreateRegistry(RoundFunction(ComputedFieldMode.Display));

        var disallowed = checker.Check(
            new FunctionCallExpressionNode("round", new ExpressionNode[] { Literal("1") }),
            environment,
            displayOnly,
            ExpressionParseOptions.ForComputedField(ComputedFieldMode.Business));

        ExpressionNode tooDeep = Literal("1");
        for (var index = 0; index < 17; index++)
        {
            tooDeep = new UnaryExpressionNode("not", tooDeep);
        }

        var budget = checker.Check(
            tooDeep,
            environment,
            displayOnly,
            DisplayOptions);

        Assert.False(disallowed.IsValid);
        Assert.Contains(disallowed.Diagnostics, diagnostic =>
            diagnostic.Code == ExpressionTypeCheckDiagnosticCodes.UnsupportedMode);
        Assert.False(budget.IsValid);
        Assert.Contains(budget.Diagnostics, diagnostic =>
            diagnostic.Code == ExpressionTypeCheckDiagnosticCodes.BudgetExceeded);
    }

    [Fact]
    public void FunctionRegistry_RejectsEmptyDefinitionsAndReturnsStableOrderedSnapshot()
    {
        Assert.Throws<ArgumentException>(() =>
            new InMemoryExpressionFunctionRegistry(1, Array.Empty<ExpressionFunctionDefinition>()));

        var registry = CreateRegistry(
            Function("upper", ExpressionTypeDescriptor.String, ExpressionTypeDescriptor.String),
            Function("abs", ExpressionTypeDescriptor.Decimal, ExpressionTypeDescriptor.Decimal));

        Assert.Equal(new[] { "abs", "upper" }, registry.GetAll().Select(function => function.Name));
    }

    private static LiteralExpressionNode Literal(string json)
    {
        using var document = JsonDocument.Parse(json);
        return new LiteralExpressionNode(document.RootElement.Clone());
    }

    private static InMemoryExpressionFunctionRegistry CreateRegistry(
        params ExpressionFunctionDefinition[] functions) =>
        new(1, functions);

    private static ExpressionFunctionDefinition RoundFunction(
        params ComputedFieldMode[] modes) =>
        Function(
            "round",
            ExpressionTypeDescriptor.Decimal,
            ExpressionTypeDescriptor.Decimal,
            new ExpressionFunctionParameter("scale", ExpressionTypeDescriptor.Integer, Optional: true),
            modes.Length == 0 ? [ComputedFieldMode.Display, ComputedFieldMode.Business] : modes);

    private static ExpressionFunctionDefinition Function(
        string name,
        ExpressionTypeDescriptor returnType,
        ExpressionTypeDescriptor firstParameterType,
        ExpressionFunctionParameter? secondParameter = null,
        params ComputedFieldMode[] modes)
    {
        var parameters = new List<ExpressionFunctionParameter>
        {
            new("value", firstParameterType)
        };
        if (secondParameter is not null)
            parameters.Add(secondParameter);

        var allowlist = modes.Length == 0
            ? new HashSet<ComputedFieldMode> { ComputedFieldMode.Display, ComputedFieldMode.Business }
            : new HashSet<ComputedFieldMode>(modes);

        return new ExpressionFunctionDefinition(
            name,
            Version: 1,
            Parameters: parameters,
            ReturnType: returnType,
            Deterministic: true,
            NullSemantics: ExpressionNullSemantics.Propagate,
            ModeAllowlist: allowlist,
            IntroducedIn: "2.0.0");
    }

    private sealed class TestEnvironment : IExpressionTypeEnvironment
    {
        public Dictionary<string, ExpressionTypeDescriptor> Fields { get; } = new(StringComparer.Ordinal);
        public Dictionary<string, ExpressionTypeDescriptor> FieldPaths { get; } = new(StringComparer.Ordinal);
        public Dictionary<string, ExpressionTypeDescriptor> Aggregates { get; } = new(StringComparer.Ordinal);
        public Dictionary<string, ExpressionTypeDescriptor> Inputs { get; } = new(StringComparer.Ordinal);

        public bool TryGetFieldType(string fieldId, out ExpressionTypeDescriptor? type) =>
            TryGet(Fields, fieldId, out type);

        public bool TryGetFieldPathType(
            IReadOnlyList<string> relationshipPath,
            string fieldId,
            out ExpressionTypeDescriptor? type) =>
            TryGet(FieldPaths, string.Join(".", relationshipPath) + ":" + fieldId, out type);

        public bool TryGetAggregateType(
            ExpressionAggregateFunction function,
            string relationshipId,
            string? fieldId,
            out ExpressionTypeDescriptor? type) =>
            TryGet(Aggregates, function + ":" + relationshipId + ":" + fieldId, out type);

        public bool TryGetInputType(string path, out ExpressionTypeDescriptor? type) =>
            TryGet(Inputs, path, out type);

        public bool TryGetContextType(string name, out ExpressionTypeDescriptor? type)
        {
            type = null;
            return false;
        }

        private static bool TryGet(
            IReadOnlyDictionary<string, ExpressionTypeDescriptor> values,
            string key,
            out ExpressionTypeDescriptor? type)
        {
            if (values.TryGetValue(key, out var value))
            {
                type = value;
                return true;
            }

            type = null;
            return false;
        }
    }
}
