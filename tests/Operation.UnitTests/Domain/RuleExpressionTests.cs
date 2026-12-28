using System.Text.Json;
using LowCodePlatform.Operation.Contracts;
using LowCodePlatform.Operation.Domain.Rules;
using Xunit;

namespace LowCodePlatform.Operation.UnitTests.Domain;

public sealed class RuleExpressionTests
{
    private static RuleExpression Expr(string json) => RuleExpressionParser.Parse(json);

    private static string Binary(string op, string left, string right) =>
        "{\"kind\":\"binary\",\"op\":\"" + op + "\",\"left\":" + left + ",\"right\":" + right + "}";

    private static string UnaryNot(string operand) =>
        "{\"kind\":\"unary\",\"op\":\"not\",\"operand\":" + operand + "}";

    private static JsonElement Json(string json)
    {
        using var document = JsonDocument.Parse(json);
        return document.RootElement.Clone();
    }

    private static RuleEvaluationContext Context(
        string fieldsJson = "{}",
        string inputJson = "{}",
        IReadOnlyDictionary<string, RuleValue>? context = null) =>
        new(Json(fieldsJson), Json(inputJson), context);

    [Fact]
    public void Parser_ShouldParseAllNodeKinds()
    {
        Assert.Equal(42m, ((LiteralExpression)Expr("""{"kind":"literal","value":42}""")).Value);
        Assert.Null(((LiteralExpression)Expr("""{"kind":"literal","value":null}""")).Value);
        Assert.Equal("total_amount", ((FieldRefExpression)Expr("""{"kind":"field_ref","field":"total_amount"}""")).FieldId);
        Assert.Equal("order.amount", ((InputRefExpression)Expr("""{"kind":"input_ref","path":"order.amount"}""")).Path);
        Assert.Equal("principal_id", ((ContextRefExpression)Expr("""{"kind":"context_ref","name":"principal_id"}""")).Name);

        var unary = Assert.IsType<UnaryExpression>(Expr("""{"kind":"unary","op":"not","operand":{"kind":"literal","value":true}}"""));
        Assert.Equal("not", unary.Operator);

        var binary = Assert.IsType<BinaryExpression>(
            Expr("""{"kind":"binary","op":"add","left":{"kind":"literal","value":1},"right":{"kind":"literal","value":2}}"""));
        Assert.Equal("add", binary.Operator);

        var conditional = Assert.IsType<ConditionalExpression>(
            Expr("""{"kind":"conditional","condition":{"kind":"literal","value":true},"then":{"kind":"literal","value":1},"else":{"kind":"literal","value":2}}"""));
        Assert.Equal(RuleOperators.Not, RuleOperators.Not);
        Assert.NotNull(conditional.Then);

        var call = Assert.IsType<FunctionCallExpression>(
            Expr("""{"kind":"call","function":"len","args":[{"kind":"literal","value":"abc"}]}"""));
        Assert.Equal("len", call.Function);
        Assert.Single(call.Arguments);
    }

    [Theory]
    [InlineData("""{"kind":"call","function":"eval","args":[{"kind":"literal","value":1}]}""")]
    [InlineData("""{"kind":"call","function":"http_get","args":[{"kind":"literal","value":"x"}]}""")]
    [InlineData("""{"kind":"context_ref","name":"environment"}""")]
    [InlineData("""{"kind":"field_ref","field":"Bad Field"}""")]
    [InlineData("""{"kind":"binary","op":"exec","left":{"kind":"literal","value":1},"right":{"kind":"literal","value":2}}""")]
    [InlineData("""{"kind":"unary","op":"negate","operand":{"kind":"literal","value":1}}""")]
    [InlineData("""{"kind":"literal","value":1,"unknown":true}""")]
    [InlineData("""{"kind":"field_ref"}""")]
    [InlineData("""{"kind":"binary","op":"and","left":{"kind":"literal","value":true}}""")]
    [InlineData("""not-an-object""")]
    public void Parser_ShouldRejectIllegalExpressionsWithRuleInvalid(string json)
    {
        var exception = Assert.Throws<OperationException>(() => RuleExpressionParser.Parse(json));
        Assert.Equal(OperationErrorCodes.RuleInvalid, exception.Code);
    }

    [Fact]
    public void Parser_ShouldRejectExpressionDeeperThanMaximumDepth()
    {
        var expression = """{"kind":"literal","value":1}""";
        for (var index = 0; index < OperationContractConstants.MaxExpressionDepth + 1; index++)
        {
            expression = $$"""{"kind":"unary","op":"not","operand":{{expression}}}""";
        }

        var exception = Assert.Throws<OperationException>(() => RuleExpressionParser.Parse(expression));
        Assert.Equal(OperationErrorCodes.RuleInvalid, exception.Code);
    }

    [Fact]
    public void TypeChecker_ShouldAcceptWellTypedExpressions()
    {
        var environment = new RuleTypeEnvironment(
            fields: new Dictionary<string, RuleValueType> { ["total_amount"] = RuleValueType.Number, ["status"] = RuleValueType.String },
            inputs: new Dictionary<string, RuleValueType> { ["credit_limit"] = RuleValueType.Number });

        var expression = Expr(
            """{"kind":"binary","op":"and","left":{"kind":"binary","op":"lte","left":{"kind":"field_ref","field":"total_amount"},"right":{"kind":"input_ref","path":"credit_limit"}},"right":{"kind":"binary","op":"eq","left":{"kind":"field_ref","field":"status"},"right":{"kind":"literal","value":"Draft"}}}""");

        var result = RuleTypeChecker.Check(expression, environment);
        Assert.True(result.IsValid);
        Assert.Equal(RuleValueType.Bool, result.Type);
        Assert.Equal(RuleValueType.Bool, RuleTypeChecker.CheckBooleanOrThrow(expression, environment));
    }

    [Theory]
    [InlineData("""{"kind":"unary","op":"not","operand":{"kind":"field_ref","field":"total_amount"}}""")]
    [InlineData("""{"kind":"binary","op":"add","left":{"kind":"field_ref","field":"status"},"right":{"kind":"literal","value":1}}""")]
    [InlineData("""{"kind":"binary","op":"eq","left":{"kind":"field_ref","field":"total_amount"},"right":{"kind":"literal","value":"Draft"}}""")]
    [InlineData("""{"kind":"binary","op":"gt","left":{"kind":"field_ref","field":"status"},"right":{"kind":"field_ref","field":"total_amount"}}""")]
    [InlineData("""{"kind":"binary","op":"in","left":{"kind":"field_ref","field":"status"},"right":{"kind":"literal","value":1}}""")]
    [InlineData("""{"kind":"call","function":"lower","args":[{"kind":"field_ref","field":"total_amount"}]}""")]
    [InlineData("""{"kind":"call","function":"contains","args":[{"kind":"field_ref","field":"status"}]}""")]
    [InlineData("""{"kind":"conditional","condition":{"kind":"literal","value":1},"then":{"kind":"literal","value":true},"else":{"kind":"literal","value":false}}""")]
    public void TypeChecker_ShouldReportTypeMismatches(string expressionJson)
    {
        var environment = new RuleTypeEnvironment(
            fields: new Dictionary<string, RuleValueType>
            {
                ["total_amount"] = RuleValueType.Number,
                ["status"] = RuleValueType.String
            });

        var result = RuleTypeChecker.Check(Expr(expressionJson), environment);

        Assert.False(result.IsValid);
        Assert.Contains(result.Diagnostics, d => d.Code == OperationErrorCodes.RuleInvalid);
    }

    [Fact]
    public void TypeChecker_ShouldRejectNonWhitelistedFunctionAndWrongArity()
    {
        var illegal = new FunctionCallExpression("eval", [new LiteralExpression(1m)]);
        var illegalResult = RuleTypeChecker.Check(illegal);
        Assert.False(illegalResult.IsValid);
        Assert.Equal(OperationErrorCodes.RuleInvalid, illegalResult.Diagnostics[0].Code);

        var wrongArity = Expr("""{"kind":"call","function":"len","args":[{"kind":"literal","value":"a"},{"kind":"literal","value":"b"}]}""");
        var arityResult = RuleTypeChecker.Check(wrongArity);
        Assert.False(arityResult.IsValid);
        Assert.Contains(arityResult.Diagnostics, d => d.Message.Contains("expects between", StringComparison.Ordinal));

        var notBoolean = Expr("""{"kind":"literal","value":1}""");
        var exception = Assert.Throws<OperationException>(() => RuleTypeChecker.CheckBooleanOrThrow(notBoolean));
        Assert.Equal(OperationErrorCodes.RuleInvalid, exception.Code);
    }

    [Fact]
    public void TypeChecker_ShouldAllowUnknownFieldTypes()
    {
        var result = RuleTypeChecker.Check(
            Expr("""{"kind":"binary","op":"gt","left":{"kind":"field_ref","field":"anything"},"right":{"kind":"literal","value":1}}"""));

        Assert.True(result.IsValid);
        Assert.Equal(RuleValueType.Bool, result.Type);
    }

    [Fact]
    public void Evaluator_ShouldUseDecimalArithmetic()
    {
        var context = Context("""{"a":0.1,"b":0.2}""");

        var sum = RuleEvaluator.Evaluate(
            Expr("""{"kind":"binary","op":"add","left":{"kind":"field_ref","field":"a"},"right":{"kind":"field_ref","field":"b"}}"""),
            context);
        Assert.Equal(RuleValueKind.Number, sum.Kind);
        Assert.Equal(0.3m, sum.NumberValue);

        var exact = RuleEvaluator.Evaluate(
            Expr("""{"kind":"binary","op":"eq","left":{"kind":"binary","op":"add","left":{"kind":"field_ref","field":"a"},"right":{"kind":"field_ref","field":"b"}},"right":{"kind":"literal","value":0.3}}"""),
            context);
        Assert.Equal(RuleValueKind.Bool, exact.Kind);
        Assert.True(exact.BoolValue);

        var division = RuleEvaluator.Evaluate(
            Expr("""{"kind":"binary","op":"div","left":{"kind":"literal","value":10},"right":{"kind":"literal","value":4}}"""));
        Assert.Equal(2.5m, division.NumberValue);

        var modulo = RuleEvaluator.Evaluate(
            Expr("""{"kind":"binary","op":"mod","left":{"kind":"literal","value":10},"right":{"kind":"literal","value":4}}"""));
        Assert.Equal(2m, modulo.NumberValue);
    }

    [Fact]
    public void Evaluator_ShouldImplementThreeValuedLogicForMissingNullAndUnknown()
    {
        var context = Context("""{"t":true,"f":false,"n":null}""");
        const string missing = """{"kind":"field_ref","field":"missing_flag"}""";
        const string flagTrue = """{"kind":"field_ref","field":"t"}""";
        const string flagFalse = """{"kind":"field_ref","field":"f"}""";

        Assert.False(RuleEvaluator.Evaluate(Expr(Binary("and", missing, flagFalse)), context).BoolValue);
        Assert.Equal(RuleValueKind.Unknown, RuleEvaluator.Evaluate(Expr(Binary("and", missing, flagTrue)), context).Kind);
        Assert.True(RuleEvaluator.Evaluate(Expr(Binary("or", missing, flagTrue)), context).BoolValue);
        Assert.Equal(RuleValueKind.Unknown, RuleEvaluator.Evaluate(Expr(Binary("or", missing, flagFalse)), context).Kind);
        Assert.Equal(RuleValueKind.Unknown, RuleEvaluator.Evaluate(Expr(UnaryNot(missing)), context).Kind);
        Assert.Equal(RuleValueKind.Unknown, RuleEvaluator.Evaluate(Expr(Binary("eq", missing, """{"kind":"literal","value":1}""")), context).Kind);

        Assert.True(RuleEvaluator.Evaluate(Expr("""{"kind":"binary","op":"eq","left":{"kind":"field_ref","field":"n"},"right":{"kind":"field_ref","field":"n"}}"""), context).BoolValue);
        Assert.False(RuleEvaluator.Evaluate(Expr("""{"kind":"binary","op":"eq","left":{"kind":"field_ref","field":"n"},"right":{"kind":"literal","value":1}}"""), context).BoolValue);
        Assert.Equal(RuleValueKind.Unknown, RuleEvaluator.Evaluate(Expr("""{"kind":"binary","op":"gt","left":{"kind":"field_ref","field":"n"},"right":{"kind":"literal","value":1}}"""), context).Kind);
    }

    [Fact]
    public void Evaluator_ShouldPropagateMissingNullAndUnknownInArithmeticAndFunctions()
    {
        var context = Context("""{"n":null,"missing_holder":{}}""");

        var withNull = RuleEvaluator.Evaluate(
            Expr("""{"kind":"binary","op":"add","left":{"kind":"field_ref","field":"n"},"right":{"kind":"literal","value":1}}"""),
            context);
        Assert.Equal(RuleValueKind.Null, withNull.Kind);

        var withMissing = RuleEvaluator.Evaluate(
            Expr("""{"kind":"binary","op":"add","left":{"kind":"field_ref","field":"absent"},"right":{"kind":"literal","value":1}}"""),
            context);
        Assert.Equal(RuleValueKind.Missing, withMissing.Kind);

        var unknown = RuleEvaluator.Evaluate(
            Expr("""{"kind":"binary","op":"add","left":{"kind":"binary","op":"eq","left":{"kind":"field_ref","field":"absent"},"right":{"kind":"literal","value":1}},"right":{"kind":"literal","value":1}}"""),
            context);
        Assert.Equal(RuleValueKind.Unknown, unknown.Kind);

        Assert.Equal(RuleValueKind.Null, RuleEvaluator.Evaluate(Expr("""{"kind":"call","function":"lower","args":[{"kind":"field_ref","field":"n"}]}"""), context).Kind);
        Assert.Equal(RuleValueKind.Unknown, RuleEvaluator.Evaluate(Expr("""{"kind":"call","function":"contains","args":[{"kind":"field_ref","field":"absent"},{"kind":"literal","value":"a"}]}"""), context).Kind);
    }

    [Fact]
    public void Evaluator_ShouldImplementCoalesceConditionalAndMembership()
    {
        var context = Context("""{"n":null}""");

        var coalesceFunction = RuleEvaluator.Evaluate(
            Expr("""{"kind":"call","function":"coalesce","args":[{"kind":"field_ref","field":"absent"},{"kind":"field_ref","field":"n"},{"kind":"literal","value":"fallback"}]}"""),
            context);
        Assert.Equal(RuleValueKind.String, coalesceFunction.Kind);
        Assert.Equal("fallback", coalesceFunction.StringValue);

        var coalesceBinary = RuleEvaluator.Evaluate(
            Expr("""{"kind":"binary","op":"coalesce","left":{"kind":"field_ref","field":"absent"},"right":{"kind":"literal","value":7}}"""),
            context);
        Assert.Equal(7m, coalesceBinary.NumberValue);

        var coalesceAllNull = RuleEvaluator.Evaluate(
            Expr("""{"kind":"call","function":"coalesce","args":[{"kind":"field_ref","field":"absent"},{"kind":"field_ref","field":"n"}]}"""),
            context);
        Assert.Equal(RuleValueKind.Null, coalesceAllNull.Kind);

        var conditionalTrue = RuleEvaluator.Evaluate(
            Expr("""{"kind":"conditional","condition":{"kind":"literal","value":true},"then":{"kind":"literal","value":"yes"},"else":{"kind":"literal","value":"no"}}"""));
        Assert.Equal("yes", conditionalTrue.StringValue);

        var conditionalMissing = RuleEvaluator.Evaluate(
            Expr("""{"kind":"conditional","condition":{"kind":"field_ref","field":"absent"},"then":{"kind":"literal","value":"yes"},"else":{"kind":"literal","value":"no"}}"""),
            context);
        Assert.Equal(RuleValueKind.Unknown, conditionalMissing.Kind);

        var inList = RuleEvaluator.Evaluate(
            Expr("""{"kind":"binary","op":"in","left":{"kind":"literal","value":"Draft"},"right":{"kind":"literal","value":["Draft","Submitted"]}}"""));
        Assert.True(inList.BoolValue);

        var notInList = RuleEvaluator.Evaluate(
            Expr("""{"kind":"binary","op":"not_in","left":{"kind":"literal","value":"Closed"},"right":{"kind":"literal","value":["Draft","Submitted"]}}"""));
        Assert.True(notInList.BoolValue);

        var missingInList = RuleEvaluator.Evaluate(
            Expr("""{"kind":"binary","op":"in","left":{"kind":"field_ref","field":"absent"},"right":{"kind":"literal","value":["Draft"]}}"""),
            context);
        Assert.Equal(RuleValueKind.Unknown, missingInList.Kind);
    }

    [Fact]
    public void Evaluator_ShouldExecuteWhitelistedFunctions()
    {
        var context = Context(
            fieldsJson: """{"text":"  Hello World  ","amount":-12.345}""",
            inputJson: """{"order":{"quantity":3}}""");

        Assert.Equal(15m, RuleEvaluator.Evaluate(Expr("""{"kind":"call","function":"len","args":[{"kind":"field_ref","field":"text"}]}"""), context).NumberValue);
        Assert.Equal("hello world", RuleEvaluator.Evaluate(Expr("""{"kind":"call","function":"lower","args":[{"kind":"call","function":"trim","args":[{"kind":"field_ref","field":"text"}]}]}"""), context).StringValue);
        Assert.Equal("  HELLO WORLD  ", RuleEvaluator.Evaluate(Expr("""{"kind":"call","function":"upper","args":[{"kind":"field_ref","field":"text"}]}"""), context).StringValue);
        Assert.True(RuleEvaluator.Evaluate(Expr("""{"kind":"call","function":"contains","args":[{"kind":"field_ref","field":"text"},{"kind":"literal","value":"Hello"}]}"""), context).BoolValue);
        Assert.True(RuleEvaluator.Evaluate(Expr("""{"kind":"call","function":"starts_with","args":[{"kind":"call","function":"trim","args":[{"kind":"field_ref","field":"text"}]},{"kind":"literal","value":"Hello"}]}"""), context).BoolValue);
        Assert.True(RuleEvaluator.Evaluate(Expr("""{"kind":"call","function":"ends_with","args":[{"kind":"call","function":"trim","args":[{"kind":"field_ref","field":"text"}]},{"kind":"literal","value":"World"}]}"""), context).BoolValue);
        Assert.Equal(12.345m, RuleEvaluator.Evaluate(Expr("""{"kind":"call","function":"abs","args":[{"kind":"field_ref","field":"amount"}]}"""), context).NumberValue);
        Assert.Equal(1m, RuleEvaluator.Evaluate(Expr("""{"kind":"call","function":"min","args":[{"kind":"literal","value":2},{"kind":"literal","value":5},{"kind":"literal","value":1}]}""")).NumberValue);
        Assert.Equal(5m, RuleEvaluator.Evaluate(Expr("""{"kind":"call","function":"max","args":[{"kind":"literal","value":2},{"kind":"literal","value":5},{"kind":"literal","value":1}]}""")).NumberValue);
        Assert.Equal(-12.35m, RuleEvaluator.Evaluate(Expr("""{"kind":"call","function":"round","args":[{"kind":"field_ref","field":"amount"},{"kind":"literal","value":2}]}"""), context).NumberValue);
        Assert.Equal(3m, RuleEvaluator.Evaluate(Expr("""{"kind":"input_ref","path":"order.quantity"}"""), context).NumberValue);
    }

    [Fact]
    public void Evaluator_ShouldResolveContextReferences()
    {
        var context = new RuleEvaluationContext(
            context: new Dictionary<string, RuleValue>
            {
                [RuleContextFields.PrincipalId] = RuleValue.FromString("11111111-1111-1111-1111-111111111111"),
                [RuleContextFields.Source] = RuleValue.FromString("http_api")
            });

        Assert.Equal(
            "http_api",
            RuleEvaluator.Evaluate(Expr("""{"kind":"context_ref","name":"source"}"""), context).StringValue);
        Assert.Equal(
            RuleValueKind.Missing,
            RuleEvaluator.Evaluate(Expr("""{"kind":"context_ref","name":"correlation_id"}"""), context).Kind);
    }

    [Fact]
    public void Evaluator_ShouldRejectDivisionByZeroAndInvalidRoundDigits()
    {
        var divide = Assert.Throws<OperationException>(() => RuleEvaluator.Evaluate(
            Expr("""{"kind":"binary","op":"div","left":{"kind":"literal","value":1},"right":{"kind":"literal","value":0}}""")));
        Assert.Equal(OperationErrorCodes.RuleEvaluationFailed, divide.Code);

        var round = Assert.Throws<OperationException>(() => RuleEvaluator.Evaluate(
            Expr("""{"kind":"call","function":"round","args":[{"kind":"literal","value":1.5},{"kind":"literal","value":99}]}""")));
        Assert.Equal(OperationErrorCodes.RuleEvaluationFailed, round.Code);

        var illegal = Assert.Throws<OperationException>(() => RuleEvaluator.Evaluate(
            new FunctionCallExpression("eval", [new LiteralExpression(1m)])));
        Assert.Equal(OperationErrorCodes.RuleInvalid, illegal.Code);
    }

    [Fact]
    public void Evaluator_ShouldEnforceNodeDepthStepAndTimeoutBudgets()
    {
        var expression = Expr("""{"kind":"binary","op":"add","left":{"kind":"literal","value":1},"right":{"kind":"literal","value":2}}""");

        var nodeBudget = Assert.Throws<OperationException>(() =>
            RuleEvaluator.Evaluate(expression, budget: new RuleEvaluationBudget { MaxNodes = 2 }));
        Assert.Equal(OperationErrorCodes.RuleBudgetExceeded, nodeBudget.Code);

        var deep = Expr("""{"kind":"unary","op":"not","operand":{"kind":"unary","op":"not","operand":{"kind":"literal","value":true}}}""");
        var depthBudget = Assert.Throws<OperationException>(() =>
            RuleEvaluator.Evaluate(deep, budget: new RuleEvaluationBudget { MaxDepth = 2 }));
        Assert.Equal(OperationErrorCodes.RuleBudgetExceeded, depthBudget.Code);

        var stepBudget = Assert.Throws<OperationException>(() =>
            RuleEvaluator.Evaluate(expression, budget: new RuleEvaluationBudget { MaxSteps = 1 }));
        Assert.Equal(OperationErrorCodes.RuleBudgetExceeded, stepBudget.Code);

        var timeoutBudget = Assert.Throws<OperationException>(() =>
            RuleEvaluator.Evaluate(expression, budget: new RuleEvaluationBudget { Timeout = TimeSpan.FromTicks(-1) }));
        Assert.Equal(OperationErrorCodes.RuleBudgetExceeded, timeoutBudget.Code);
    }

    [Fact]
    public void EvaluateCondition_ShouldOnlyAcceptDefiniteTrue()
    {
        var context = Context("""{"flag":true,"off":false,"nothing":null}""");

        Assert.True(RuleEvaluator.EvaluateCondition(Expr("""{"kind":"field_ref","field":"flag"}"""), context));
        Assert.False(RuleEvaluator.EvaluateCondition(Expr("""{"kind":"field_ref","field":"off"}"""), context));
        Assert.False(RuleEvaluator.EvaluateCondition(Expr("""{"kind":"field_ref","field":"nothing"}"""), context));
        Assert.False(RuleEvaluator.EvaluateCondition(Expr("""{"kind":"field_ref","field":"absent"}"""), context));
    }
}
