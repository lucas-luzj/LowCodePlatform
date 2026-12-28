using System.Text.Json;
using System.Text.Json.Nodes;
using LowCodePlatform.Operation.Application.Validation;
using LowCodePlatform.Operation.Contracts;
using LowCodePlatform.Operation.Domain.Rules;
using LowCodePlatform.Operation.UnitTests.TestSupport;
using Xunit;

namespace LowCodePlatform.Operation.UnitTests.Rules;

public sealed class RuleEngineB2Tests
{
    private static RuleExpression Expr(string json) => RuleExpressionParser.Parse(json);

    private static string Field(string name) => $$"""{"kind":"field_ref","field":"{{name}}"}""";

    private static string Literal(string rawJson) => $$"""{"kind":"literal","value":{{rawJson}}}""";

    private static string Binary(string op, string left, string right) =>
        $$"""{"kind":"binary","op":"{{op}}","left":{{left}},"right":{{right}}}""";

    private static string UnaryNot(string operand) =>
        $$"""{"kind":"unary","op":"not","operand":{{operand}}}""";

    private static JsonElement Json(string json)
    {
        using var document = JsonDocument.Parse(json);
        return document.RootElement.Clone();
    }

    private static RuleEvaluationContext Context(string fieldsJson = "{}", string inputJson = "{}") =>
        new(Json(fieldsJson), Json(inputJson));

    // ---------------------------------------------------------------------
    // B2-01: type checking / compile-time diagnostics
    // ---------------------------------------------------------------------

    [Fact]
    public void TypeChecker_ShouldDiagnoseInputTypeMismatchFromInputSchemaAtPublish()
    {
        var samplePath = SchemaTestHelper.RepoPath("definitions/schemas/operation/samples/valid-submit-sales-order.json");
        var node = JsonNode.Parse(File.ReadAllText(samplePath))!.AsObject();
        node["preconditions"] = new JsonArray
        {
            new JsonObject
            {
                ["precondition_id"] = "bad_input_type",
                ["expression"] = JsonNode.Parse(
                    """{"kind":"binary","op":"eq","left":{"kind":"input_ref","path":"credit_limit"},"right":{"kind":"literal","value":"not-a-number"}}""")
            }
        };

        var validator = OperationDefinitionValidator.CreateDefault();
        var exception = Assert.Throws<OperationException>(() => validator.ValidateDocument(Json(node.ToJsonString())));

        Assert.Equal(OperationErrorCodes.RuleInvalid, exception.Code);
        Assert.NotEmpty(exception.Diagnostics);
        Assert.Contains(exception.Diagnostics, diagnostic => diagnostic.Code == OperationErrorCodes.RuleInvalid);
    }

    [Fact]
    public void Validator_ShouldAcceptWellTypedSampleDefinition()
    {
        var samplePath = SchemaTestHelper.RepoPath("definitions/schemas/operation/samples/valid-submit-sales-order.json");
        using var document = JsonDocument.Parse(File.ReadAllText(samplePath));
        var validator = OperationDefinitionValidator.CreateDefault();

        var validated = validator.ValidateDocument(document.RootElement);

        Assert.Equal("submit_sales_order", validated.Definition.OperationId);
    }

    [Theory]
    [InlineData("""{"kind":"unary","op":"not","operand":{"kind":"literal","value":1}}""")]
    [InlineData("""{"kind":"binary","op":"add","left":{"kind":"literal","value":"a"},"right":{"kind":"literal","value":1}}""")]
    [InlineData("""{"kind":"binary","op":"and","left":{"kind":"literal","value":"yes"},"right":{"kind":"literal","value":true}}""")]
    [InlineData("""{"kind":"binary","op":"eq","left":{"kind":"literal","value":1},"right":{"kind":"literal","value":"1"}}""")]
    [InlineData("""{"kind":"call","function":"len","args":[{"kind":"literal","value":1}]}""")]
    [InlineData("""{"kind":"call","function":"abs","args":[{"kind":"literal","value":"x"}]}""")]
    [InlineData("""{"kind":"call","function":"round","args":[{"kind":"literal","value":1},{"kind":"literal","value":"2"}]}""")]
    [InlineData("""{"kind":"conditional","condition":{"kind":"literal","value":1},"then":{"kind":"literal","value":1},"else":{"kind":"literal","value":2}}""")]
    [InlineData("""{"kind":"conditional","condition":{"kind":"literal","value":true},"then":{"kind":"literal","value":1},"else":{"kind":"literal","value":"x"}}""")]
    public void TypeChecker_ShouldDiagnoseTypeMismatchWithoutRuntimeCoercion(string expressionJson)
    {
        var result = RuleTypeChecker.Check(Expr(expressionJson));

        Assert.False(result.IsValid);
        Assert.Contains(result.Diagnostics, diagnostic => diagnostic.Code == OperationErrorCodes.RuleInvalid);
    }

    [Fact]
    public void TypeChecker_ShouldDiagnoseFloatingPointLiterals()
    {
        var literal = new LiteralExpression(0.1d);
        var result = RuleTypeChecker.Check(literal);

        Assert.False(result.IsValid);
        Assert.Contains(result.Diagnostics, diagnostic => diagnostic.Message.Contains("floating-point", StringComparison.Ordinal));

        var listLiteral = new LiteralExpression(new List<object?> { 1m, 0.5f });
        var listResult = RuleTypeChecker.Check(listLiteral);
        Assert.False(listResult.IsValid);
    }

    [Fact]
    public void TypeChecker_ShouldDiagnoseWrongFunctionArityAndUnknownFunction()
    {
        var wrongArity = Expr("""{"kind":"call","function":"contains","args":[{"kind":"literal","value":"a"}]}""");
        var arityResult = RuleTypeChecker.Check(wrongArity);
        Assert.False(arityResult.IsValid);

        var forbidden = new FunctionCallExpression("eval", [new LiteralExpression(1m)]);
        var forbiddenResult = RuleTypeChecker.Check(forbidden);
        Assert.False(forbiddenResult.IsValid);
        Assert.Equal(OperationErrorCodes.RuleInvalid, forbiddenResult.Diagnostics[0].Code);
    }

    // ---------------------------------------------------------------------
    // B2-01: Null / Missing / Unknown truth table
    // ---------------------------------------------------------------------

    private static readonly string[] TruthTableOperands =
    [
        Field("t"),
        Field("f"),
        Field("n"),
        Field("absent"),
        Field("u")
    ];

    [Theory]
    [InlineData(0, 0, RuleValueKind.Bool, true)]
    [InlineData(0, 1, RuleValueKind.Bool, false)]
    [InlineData(0, 2, RuleValueKind.Unknown, false)]
    [InlineData(0, 3, RuleValueKind.Unknown, false)]
    [InlineData(0, 4, RuleValueKind.Unknown, false)]
    [InlineData(1, 0, RuleValueKind.Bool, false)]
    [InlineData(1, 1, RuleValueKind.Bool, false)]
    [InlineData(1, 2, RuleValueKind.Bool, false)]
    [InlineData(1, 3, RuleValueKind.Bool, false)]
    [InlineData(1, 4, RuleValueKind.Bool, false)]
    [InlineData(2, 0, RuleValueKind.Unknown, false)]
    [InlineData(2, 1, RuleValueKind.Bool, false)]
    [InlineData(2, 2, RuleValueKind.Unknown, false)]
    [InlineData(2, 3, RuleValueKind.Unknown, false)]
    [InlineData(2, 4, RuleValueKind.Unknown, false)]
    [InlineData(3, 0, RuleValueKind.Unknown, false)]
    [InlineData(3, 1, RuleValueKind.Bool, false)]
    [InlineData(3, 2, RuleValueKind.Unknown, false)]
    [InlineData(3, 3, RuleValueKind.Unknown, false)]
    [InlineData(3, 4, RuleValueKind.Unknown, false)]
    [InlineData(4, 0, RuleValueKind.Unknown, false)]
    [InlineData(4, 1, RuleValueKind.Bool, false)]
    [InlineData(4, 2, RuleValueKind.Unknown, false)]
    [InlineData(4, 3, RuleValueKind.Unknown, false)]
    [InlineData(4, 4, RuleValueKind.Unknown, false)]
    public void TruthTable_And(int leftIndex, int rightIndex, RuleValueKind expectedKind, bool expectedBool)
    {
        var context = Context("""{"t":true,"f":false,"n":null,"u":{}}""");
        var result = RuleEvaluator.Evaluate(
            Expr(Binary("and", TruthTableOperands[leftIndex], TruthTableOperands[rightIndex])),
            context);

        Assert.Equal(expectedKind, result.Kind);
        if (expectedKind == RuleValueKind.Bool)
        {
            Assert.Equal(expectedBool, result.BoolValue);
        }
    }

    [Theory]
    [InlineData(0, 0, RuleValueKind.Bool, true)]
    [InlineData(0, 1, RuleValueKind.Bool, true)]
    [InlineData(0, 2, RuleValueKind.Bool, true)]
    [InlineData(0, 3, RuleValueKind.Bool, true)]
    [InlineData(0, 4, RuleValueKind.Bool, true)]
    [InlineData(1, 0, RuleValueKind.Bool, true)]
    [InlineData(1, 1, RuleValueKind.Bool, false)]
    [InlineData(1, 2, RuleValueKind.Unknown, false)]
    [InlineData(1, 3, RuleValueKind.Unknown, false)]
    [InlineData(1, 4, RuleValueKind.Unknown, false)]
    [InlineData(2, 0, RuleValueKind.Bool, true)]
    [InlineData(2, 1, RuleValueKind.Unknown, false)]
    [InlineData(2, 2, RuleValueKind.Unknown, false)]
    [InlineData(2, 3, RuleValueKind.Unknown, false)]
    [InlineData(2, 4, RuleValueKind.Unknown, false)]
    [InlineData(3, 0, RuleValueKind.Bool, true)]
    [InlineData(3, 1, RuleValueKind.Unknown, false)]
    [InlineData(3, 2, RuleValueKind.Unknown, false)]
    [InlineData(3, 3, RuleValueKind.Unknown, false)]
    [InlineData(3, 4, RuleValueKind.Unknown, false)]
    [InlineData(4, 0, RuleValueKind.Bool, true)]
    [InlineData(4, 1, RuleValueKind.Unknown, false)]
    [InlineData(4, 2, RuleValueKind.Unknown, false)]
    [InlineData(4, 3, RuleValueKind.Unknown, false)]
    [InlineData(4, 4, RuleValueKind.Unknown, false)]
    public void TruthTable_Or(int leftIndex, int rightIndex, RuleValueKind expectedKind, bool expectedBool)
    {
        var context = Context("""{"t":true,"f":false,"n":null,"u":{}}""");
        var result = RuleEvaluator.Evaluate(
            Expr(Binary("or", TruthTableOperands[leftIndex], TruthTableOperands[rightIndex])),
            context);

        Assert.Equal(expectedKind, result.Kind);
        if (expectedKind == RuleValueKind.Bool)
        {
            Assert.Equal(expectedBool, result.BoolValue);
        }
    }

    [Theory]
    [InlineData(0, RuleValueKind.Bool, false)]
    [InlineData(1, RuleValueKind.Bool, true)]
    [InlineData(2, RuleValueKind.Unknown, false)]
    [InlineData(3, RuleValueKind.Unknown, false)]
    [InlineData(4, RuleValueKind.Unknown, false)]
    public void TruthTable_Not(int operandIndex, RuleValueKind expectedKind, bool expectedBool)
    {
        var context = Context("""{"t":true,"f":false,"n":null,"u":{}}""");
        var result = RuleEvaluator.Evaluate(Expr(UnaryNot(TruthTableOperands[operandIndex])), context);

        Assert.Equal(expectedKind, result.Kind);
        if (expectedKind == RuleValueKind.Bool)
        {
            Assert.Equal(expectedBool, result.BoolValue);
        }
    }

    [Theory]
    [InlineData(0, 0, RuleValueKind.Bool, true)]   // true == true
    [InlineData(0, 1, RuleValueKind.Bool, false)]  // true == false
    [InlineData(0, 2, RuleValueKind.Bool, false)]  // true == null
    [InlineData(0, 3, RuleValueKind.Unknown, false)] // true == missing
    [InlineData(0, 4, RuleValueKind.Unknown, false)] // true == unknown
    [InlineData(1, 1, RuleValueKind.Bool, true)]
    [InlineData(2, 2, RuleValueKind.Bool, true)]   // null == null
    [InlineData(2, 3, RuleValueKind.Unknown, false)] // null == missing
    [InlineData(2, 4, RuleValueKind.Unknown, false)] // null == unknown
    [InlineData(3, 3, RuleValueKind.Unknown, false)]
    [InlineData(4, 4, RuleValueKind.Unknown, false)]
    public void TruthTable_Equality(int leftIndex, int rightIndex, RuleValueKind expectedKind, bool expectedBool)
    {
        var context = Context("""{"t":true,"f":false,"n":null,"u":{}}""");
        var result = RuleEvaluator.Evaluate(
            Expr(Binary("eq", TruthTableOperands[leftIndex], TruthTableOperands[rightIndex])),
            context);

        Assert.Equal(expectedKind, result.Kind);
        if (expectedKind == RuleValueKind.Bool)
        {
            Assert.Equal(expectedBool, result.BoolValue);
        }
    }

    [Theory]
    [InlineData(0, 2, RuleValueKind.Unknown)] // true > null
    [InlineData(0, 3, RuleValueKind.Unknown)] // true > missing
    [InlineData(2, 0, RuleValueKind.Unknown)] // null > true
    [InlineData(3, 0, RuleValueKind.Unknown)] // missing > true
    [InlineData(4, 0, RuleValueKind.Unknown)] // unknown > true
    public void TruthTable_OrderingPropagatesUnknownForNonDefiniteValues(int leftIndex, int rightIndex, RuleValueKind expectedKind)
    {
        var context = Context("""{"t":true,"f":false,"n":null,"u":{}}""");
        var result = RuleEvaluator.Evaluate(
            Expr(Binary("gt", TruthTableOperands[leftIndex], TruthTableOperands[rightIndex])),
            context);

        Assert.Equal(expectedKind, result.Kind);
    }

    [Fact]
    public void TruthTable_NullMissingUnknownAcrossArithmeticMembershipAndFunctions()
    {
        var context = Context("""{"n":null,"u":{},"ul":[{"x":1}]}""");

        // Arithmetic propagation priority: Unknown > Missing > Null.
        Assert.Equal(RuleValueKind.Null, RuleEvaluator.Evaluate(
            Expr(Binary("add", Field("n"), Literal("1"))), context).Kind);
        Assert.Equal(RuleValueKind.Missing, RuleEvaluator.Evaluate(
            Expr(Binary("add", Field("absent"), Literal("1"))), context).Kind);
        Assert.Equal(RuleValueKind.Unknown, RuleEvaluator.Evaluate(
            Expr(Binary("add", Field("u"), Field("absent"))), context).Kind);
        Assert.Equal(RuleValueKind.Missing, RuleEvaluator.Evaluate(
            Expr(Binary("add", Field("absent"), Field("n"))), context).Kind);

        // Membership.
        Assert.Equal(RuleValueKind.Unknown, RuleEvaluator.Evaluate(
            Expr(Binary("in", Field("absent"), Literal("""["a","b"]"""))), context).Kind);
        Assert.Equal(RuleValueKind.Unknown, RuleEvaluator.Evaluate(
            Expr(Binary("in", Field("u"), Literal("""["a","b"]"""))), context).Kind);
        Assert.Equal(RuleValueKind.Unknown, RuleEvaluator.Evaluate(
            Expr(Binary("in", Literal("\"a\""), Field("n"))), context).Kind);
        Assert.False(RuleEvaluator.Evaluate(
            Expr(Binary("in", Literal("\"a\""), Literal("""["b", null]"""))), context).BoolValue);
        Assert.Equal(RuleValueKind.Unknown, RuleEvaluator.Evaluate(
            Expr(Binary("in", Literal("\"a\""), Field("ul"))), context).Kind);
        Assert.True(RuleEvaluator.Evaluate(
            Expr(Binary("in", Literal("\"a\""), Literal("""["a","b"]"""))), context).BoolValue);
        Assert.False(RuleEvaluator.Evaluate(
            Expr(Binary("in", Literal("\"c\""), Literal("""["a","b"]"""))), context).BoolValue);

        // Coalesce skips Missing/Null/Unknown.
        Assert.Equal(RuleValueKind.String, RuleEvaluator.Evaluate(
            Expr(Binary("coalesce", Field("u"), Literal("\"fallback\""))), context).Kind);
        Assert.Equal(RuleValueKind.String, RuleEvaluator.Evaluate(
            Expr(Binary("coalesce", Field("absent"), Literal("\"fallback\""))), context).Kind);
        Assert.Equal(RuleValueKind.Null, RuleEvaluator.Evaluate(
            Expr("""{"kind":"call","function":"coalesce","args":[{"kind":"field_ref","field":"absent"},{"kind":"field_ref","field":"n"}]}"""),
            context).Kind);

        // Conditional with non-definite condition is Unknown.
        foreach (var conditionField in new[] { "n", "absent", "u" })
        {
            var conditional = RuleEvaluator.Evaluate(
                Expr($$$"""{"kind":"conditional","condition":{{{Field(conditionField)}}},"then":{"kind":"literal","value":"yes"},"else":{"kind":"literal","value":"no"}}"""),
                context);
            Assert.Equal(RuleValueKind.Unknown, conditional.Kind);
        }

        // Functions propagate Missing/Null/Unknown.
        Assert.Equal(RuleValueKind.Null, RuleEvaluator.Evaluate(
            Expr("""{"kind":"call","function":"len","args":[{"kind":"field_ref","field":"n"}]}"""), context).Kind);
        Assert.Equal(RuleValueKind.Missing, RuleEvaluator.Evaluate(
            Expr("""{"kind":"call","function":"upper","args":[{"kind":"field_ref","field":"absent"}]}"""), context).Kind);
        Assert.Equal(RuleValueKind.Unknown, RuleEvaluator.Evaluate(
            Expr("""{"kind":"call","function":"abs","args":[{"kind":"field_ref","field":"u"}]}"""), context).Kind);
        Assert.Equal(RuleValueKind.Unknown, RuleEvaluator.Evaluate(
            Expr("""{"kind":"call","function":"contains","args":[{"kind":"field_ref","field":"n"},{"kind":"literal","value":"a"}]}"""), context).Kind);
        Assert.Equal(RuleValueKind.Unknown, RuleEvaluator.Evaluate(
            Expr("""{"kind":"call","function":"min","args":[{"kind":"field_ref","field":"n"},{"kind":"field_ref","field":"u"}]}"""), context).Kind);
        Assert.Equal(RuleValueKind.Null, RuleEvaluator.Evaluate(
            Expr("""{"kind":"call","function":"max","args":[{"kind":"field_ref","field":"n"},{"kind":"literal","value":1}]}"""), context).Kind);
        Assert.Equal(RuleValueKind.Missing, RuleEvaluator.Evaluate(
            Expr("""{"kind":"call","function":"min","args":[{"kind":"field_ref","field":"absent"},{"kind":"literal","value":1}]}"""), context).Kind);

        // Only definite true passes a condition.
        Assert.False(RuleEvaluator.EvaluateCondition(Expr(Field("absent")), context));
        Assert.False(RuleEvaluator.EvaluateCondition(Expr(Field("n")), context));
        Assert.False(RuleEvaluator.EvaluateCondition(Expr(Field("u")), context));
    }

    // ---------------------------------------------------------------------
    // B2-02: function whitelist / no IO, network, reflection or dynamic code
    // ---------------------------------------------------------------------

    [Fact]
    public void FunctionWhitelist_ShouldContainExactlyTheControlledPureFunctions()
    {
        Assert.Equal(
            new[]
            {
                "len", "lower", "upper", "trim", "contains", "starts_with", "ends_with",
                "abs", "min", "max", "round", "coalesce"
            }.OrderBy(name => name, StringComparer.Ordinal),
            RuleFunctions.Allowed.OrderBy(name => name, StringComparer.Ordinal));

        foreach (var name in RuleFunctions.Allowed)
        {
            Assert.DoesNotContain("file", name, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("http", name, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("net", name, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("io", name, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("reflect", name, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("exec", name, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("eval", name, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("system", name, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("process", name, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("sql", name, StringComparison.OrdinalIgnoreCase);
        }
    }

    [Theory]
    [InlineData("eval")]
    [InlineData("exec")]
    [InlineData("invoke")]
    [InlineData("typeof")]
    [InlineData("get_type")]
    [InlineData("load_assembly")]
    [InlineData("reflection")]
    [InlineData("file_read")]
    [InlineData("read_file")]
    [InlineData("write_file")]
    [InlineData("http_get")]
    [InlineData("http_post")]
    [InlineData("net_request")]
    [InlineData("sql_query")]
    [InlineData("process_start")]
    [InlineData("environment")]
    [InlineData("System.IO.File.ReadAllText")]
    public void ParserAndTypeChecker_ShouldRejectNonWhitelistedFunctions(string functionName)
    {
        var json = $$"""{"kind":"call","function":"{{functionName}}","args":[{"kind":"literal","value":1}]}""";
        var exception = Assert.Throws<OperationException>(() => RuleExpressionParser.Parse(json));
        Assert.Equal(OperationErrorCodes.RuleInvalid, exception.Code);

        var constructed = new FunctionCallExpression(functionName, [new LiteralExpression(1m)]);
        var result = RuleTypeChecker.Check(constructed);
        Assert.False(result.IsValid);
        Assert.Equal(OperationErrorCodes.RuleInvalid, result.Diagnostics[0].Code);

        var evaluation = Assert.Throws<OperationException>(() => RuleEvaluator.Evaluate(constructed));
        Assert.Equal(OperationErrorCodes.RuleInvalid, evaluation.Code);
    }

    [Theory]
    [InlineData("""{"kind":"context_ref","name":"environment"}""")]
    [InlineData("""{"kind":"context_ref","name":"process"}""")]
    [InlineData("""{"kind":"context_ref","name":"args"}""")]
    [InlineData("""{"kind":"field_ref","field":"../secret"}""")]
    [InlineData("""{"kind":"input_ref","path":"a..b"}""")]
    [InlineData("""{"kind":"input_ref","path":"a.b-c"}""")]
    [InlineData("""{"kind":"expression","code":"1+1"}""")]
    public void Parser_ShouldRejectNonWhitelistedReferencesAndExpressionNodes(string json)
    {
        var exception = Assert.Throws<OperationException>(() => RuleExpressionParser.Parse(json));
        Assert.Equal(OperationErrorCodes.RuleInvalid, exception.Code);
    }

    [Fact]
    public void Parser_ShouldNeverExecuteArbitraryExpressionStrings()
    {
        foreach (var text in new[] { "1 + 1", "File.ReadAllText(\"x\")", "new Function(\"return 1\")", "System.Diagnostics.Process.Start(\"cmd\")" })
        {
            var exception = Assert.Throws<OperationException>(() => RuleExpressionParser.Parse(text));
            Assert.Equal(OperationErrorCodes.RuleInvalid, exception.Code);
        }
    }

    // ---------------------------------------------------------------------
    // B2-02: resource budgets
    // ---------------------------------------------------------------------

    [Fact]
    public void Budget_ShouldRejectExpressionExceedingDefaultNodeBudgetWithStableCode()
    {
        var expression = BuildAddTree(9); // 1023 nodes > MaxExpressionNodes (500)
        var parsed = Expr(expression);

        var exception = Assert.Throws<OperationException>(() => RuleEvaluator.Evaluate(parsed));
        Assert.Equal(OperationErrorCodes.RuleBudgetExceeded, exception.Code);
        Assert.Equal(422, exception.HttpStatusCode);
    }

    [Fact]
    public void Budget_ShouldRejectDepthStepsAndTimeoutWithStableCode()
    {
        var expression = Expr(Binary("add", Literal("1"), Literal("2")));

        var node = Assert.Throws<OperationException>(() =>
            RuleEvaluator.Evaluate(expression, budget: new RuleEvaluationBudget { MaxNodes = 2 }));
        Assert.Equal(OperationErrorCodes.RuleBudgetExceeded, node.Code);

        var nested = Expr("""{"kind":"unary","op":"not","operand":{"kind":"unary","op":"not","operand":{"kind":"literal","value":true}}}""");
        var depth = Assert.Throws<OperationException>(() =>
            RuleEvaluator.Evaluate(nested, budget: new RuleEvaluationBudget { MaxDepth = 2 }));
        Assert.Equal(OperationErrorCodes.RuleBudgetExceeded, depth.Code);

        var steps = Assert.Throws<OperationException>(() =>
            RuleEvaluator.Evaluate(expression, budget: new RuleEvaluationBudget { MaxSteps = 1 }));
        Assert.Equal(OperationErrorCodes.RuleBudgetExceeded, steps.Code);

        var timeout = Assert.Throws<OperationException>(() =>
            RuleEvaluator.Evaluate(expression, budget: new RuleEvaluationBudget { Timeout = TimeSpan.FromTicks(-1) }));
        Assert.Equal(OperationErrorCodes.RuleBudgetExceeded, timeout.Code);
    }

    [Fact]
    public void Budget_ShouldRejectAtParserDepthLimitAndEvaluatorDepthLimit()
    {
        var expression = Literal("1");
        for (var index = 0; index < OperationContractConstants.MaxExpressionDepth + 1; index++)
        {
            expression = UnaryNot(expression);
        }

        var parseException = Assert.Throws<OperationException>(() => Expr(expression));
        Assert.Equal(OperationErrorCodes.RuleInvalid, parseException.Code);

        // Depth exactly at MaxExpressionDepth parses but a smaller runtime budget still rejects it.
        var atLimit = Literal("1");
        for (var index = 0; index < OperationContractConstants.MaxExpressionDepth - 1; index++)
        {
            atLimit = UnaryNot(atLimit);
        }

        var parsed = Expr(atLimit);
        var budgetException = Assert.Throws<OperationException>(() =>
            RuleEvaluator.Evaluate(parsed, budget: new RuleEvaluationBudget { MaxDepth = 4 }));
        Assert.Equal(OperationErrorCodes.RuleBudgetExceeded, budgetException.Code);
    }

    // ---------------------------------------------------------------------
    // B2-02: decimal arithmetic, rounding, overflow, no double/float
    // ---------------------------------------------------------------------

    [Fact]
    public void Decimal_ShouldBeExactAndNeverUseBinaryFloatingPoint()
    {
        var context = Context("""{"a":0.1,"b":0.2}""");

        var sum = RuleEvaluator.Evaluate(Expr(Binary("add", Field("a"), Field("b"))), context);
        Assert.Equal(RuleValueKind.Number, sum.Kind);
        Assert.Equal(0.3m, sum.NumberValue);

        var equality = RuleEvaluator.Evaluate(
            Expr(Binary("eq", Binary("add", Field("a"), Field("b")), Literal("0.3"))),
            context);
        Assert.True(equality.BoolValue);

        var division = RuleEvaluator.Evaluate(Expr(Binary("div", Literal("1"), Literal("3"))));
        Assert.Equal(0.3333333333333333333333333333m, division.NumberValue);

        var modulo = RuleEvaluator.Evaluate(Expr(Binary("mod", Literal("10"), Literal("4"))));
        Assert.Equal(2m, modulo.NumberValue);

        var literal = Assert.IsType<LiteralExpression>(Expr("""{"kind":"literal","value":0.1}"""));
        Assert.IsType<decimal>(literal.Value);
    }

    [Fact]
    public void Decimal_RoundShouldUseFixedAwayFromZeroMidpointRounding()
    {
        Assert.Equal(3m, RuleEvaluator.Evaluate(
            Expr("""{"kind":"call","function":"round","args":[{"kind":"literal","value":2.5},{"kind":"literal","value":0}]}""")).NumberValue);
        Assert.Equal(-3m, RuleEvaluator.Evaluate(
            Expr("""{"kind":"call","function":"round","args":[{"kind":"literal","value":-2.5},{"kind":"literal","value":0}]}""")).NumberValue);
        Assert.Equal(1.01m, RuleEvaluator.Evaluate(
            Expr("""{"kind":"call","function":"round","args":[{"kind":"literal","value":1.005},{"kind":"literal","value":2}]}""")).NumberValue);
    }

    [Fact]
    public void Decimal_ShouldRejectOverflowDivisionByZeroAndNonDecimalLiterals()
    {
        var overflowAdd = Assert.Throws<OperationException>(() =>
            RuleEvaluator.Evaluate(Expr(Binary("add", Literal("79228162514264337593543950335"), Literal("1")))));
        Assert.Equal(OperationErrorCodes.RuleEvaluationFailed, overflowAdd.Code);

        var overflowMul = Assert.Throws<OperationException>(() =>
            RuleEvaluator.Evaluate(Expr(Binary("mul", Literal("79228162514264337593543950335"), Literal("2")))));
        Assert.Equal(OperationErrorCodes.RuleEvaluationFailed, overflowMul.Code);

        // decimal.MinValue negates to decimal.MaxValue (decimal is symmetric, no overflow).
        Assert.Equal(
            decimal.MaxValue,
            RuleEvaluator.Evaluate(
                Expr("""{"kind":"call","function":"abs","args":[{"kind":"literal","value":-79228162514264337593543950335}]}""")).NumberValue);

        var divide = Assert.Throws<OperationException>(() =>
            RuleEvaluator.Evaluate(Expr(Binary("div", Literal("1"), Literal("0")))));
        Assert.Equal(OperationErrorCodes.RuleEvaluationFailed, divide.Code);

        var modulo = Assert.Throws<OperationException>(() =>
            RuleEvaluator.Evaluate(Expr(Binary("mod", Literal("1"), Literal("0")))));
        Assert.Equal(OperationErrorCodes.RuleEvaluationFailed, modulo.Code);

        foreach (var badLiteral in new[]
                 {
                     """{"kind":"literal","value":1e400}""",
                     """{"kind":"literal","value":123456789012345678901234567890123456789}"""
                 })
        {
            var parse = Assert.Throws<OperationException>(() => Expr(badLiteral));
            Assert.Equal(OperationErrorCodes.RuleInvalid, parse.Code);
        }

        var doubleValue = Assert.Throws<OperationException>(() => RuleValue.FromLiteral(0.1d));
        Assert.Equal(OperationErrorCodes.RuleInvalid, doubleValue.Code);
        var floatValue = Assert.Throws<OperationException>(() => RuleValue.FromLiteral(0.1f));
        Assert.Equal(OperationErrorCodes.RuleInvalid, floatValue.Code);

        var doubleLiteralEval = Assert.Throws<OperationException>(() => RuleEvaluator.Evaluate(new LiteralExpression(0.1d)));
        Assert.Equal(OperationErrorCodes.RuleInvalid, doubleLiteralEval.Code);

        using var hugeNumber = JsonDocument.Parse("1e400");
        Assert.Equal(RuleValueKind.Unknown, RuleValue.FromJson(hugeNumber.RootElement).Kind);
    }

    private static string BuildAddTree(int depth)
    {
        if (depth == 0)
        {
            return Literal("1");
        }

        return Binary("add", BuildAddTree(depth - 1), BuildAddTree(depth - 1));
    }
}
