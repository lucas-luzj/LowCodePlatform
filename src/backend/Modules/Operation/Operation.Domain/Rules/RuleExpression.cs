using System.Text.Json;
using LowCodePlatform.Operation.Contracts;
using LowCodePlatform.Expressions.Contracts;
using LowCodePlatform.Expressions.Engine.Parsing;

namespace LowCodePlatform.Operation.Domain.Rules;

/// <summary>Operation 1.0.0 compatibility names backed by the shared Engine catalog.</summary>
public static class RuleOperators
{
    public const string And = LegacyOperationV1Catalog.And;
    public const string Or = LegacyOperationV1Catalog.Or;
    public const string Not = LegacyOperationV1Catalog.Not;
    public const string Eq = LegacyOperationV1Catalog.Eq;
    public const string Ne = LegacyOperationV1Catalog.Ne;
    public const string Gt = LegacyOperationV1Catalog.Gt;
    public const string Gte = LegacyOperationV1Catalog.Gte;
    public const string Lt = LegacyOperationV1Catalog.Lt;
    public const string Lte = LegacyOperationV1Catalog.Lte;
    public const string Add = LegacyOperationV1Catalog.Add;
    public const string Sub = LegacyOperationV1Catalog.Sub;
    public const string Mul = LegacyOperationV1Catalog.Mul;
    public const string Div = LegacyOperationV1Catalog.Div;
    public const string Mod = LegacyOperationV1Catalog.Mod;
    public const string In = LegacyOperationV1Catalog.In;
    public const string NotIn = LegacyOperationV1Catalog.NotIn;
    public const string Coalesce = LegacyOperationV1Catalog.CoalesceOperator;

    public static IReadOnlySet<string> BinaryOperators => LegacyOperationV1Catalog.BinaryOperators;
}

/// <summary>Operation 1.0.0 function names backed by the shared Engine catalog.</summary>
public static class RuleFunctions
{
    public const string Len = LegacyOperationV1Catalog.Len;
    public const string Lower = LegacyOperationV1Catalog.Lower;
    public const string Upper = LegacyOperationV1Catalog.Upper;
    public const string Trim = LegacyOperationV1Catalog.Trim;
    public const string Contains = LegacyOperationV1Catalog.Contains;
    public const string StartsWith = LegacyOperationV1Catalog.StartsWith;
    public const string EndsWith = LegacyOperationV1Catalog.EndsWith;
    public const string Abs = LegacyOperationV1Catalog.Abs;
    public const string Min = LegacyOperationV1Catalog.Min;
    public const string Max = LegacyOperationV1Catalog.Max;
    public const string Round = LegacyOperationV1Catalog.Round;
    public const string Coalesce = LegacyOperationV1Catalog.Coalesce;

    public static IReadOnlySet<string> Allowed => LegacyOperationV1Catalog.Functions;
}

/// <summary>Allowed server context references; this list has one source in the shared Engine.</summary>
public static class RuleContextFields
{
    public const string PrincipalId = LegacyOperationV1Catalog.PrincipalId;
    public const string ActiveDepartmentId = LegacyOperationV1Catalog.ActiveDepartmentId;
    public const string CorrelationId = LegacyOperationV1Catalog.CorrelationId;
    public const string Source = LegacyOperationV1Catalog.Source;
    public const string TargetRecordId = LegacyOperationV1Catalog.TargetRecordId;
    public const string TargetEntityId = LegacyOperationV1Catalog.TargetEntityId;
    public const string ExpectedVersion = LegacyOperationV1Catalog.ExpectedVersion;

    public static IReadOnlySet<string> Allowed => LegacyOperationV1Catalog.ContextFields;
}

/// <summary>Operation 1.0.0 public AST compatibility model.</summary>
public abstract record RuleExpression;

public sealed record LiteralExpression(object? Value) : RuleExpression;

public sealed record FieldRefExpression(string FieldId) : RuleExpression;

public sealed record InputRefExpression(string Path) : RuleExpression;

public sealed record ContextRefExpression(string Name) : RuleExpression;

public sealed record UnaryExpression(string Operator, RuleExpression Operand) : RuleExpression;

public sealed record BinaryExpression(string Operator, RuleExpression Left, RuleExpression Right) : RuleExpression;

public sealed record ConditionalExpression(RuleExpression Condition, RuleExpression Then, RuleExpression Else) : RuleExpression;

public sealed record FunctionCallExpression(string Function, IReadOnlyList<RuleExpression> Arguments) : RuleExpression;

/// <summary>
/// Operation 1.0.0 compatibility parser. Parsing is implemented in Platform.Expressions.Engine;
/// this facade only maps the shared AST to the original public Domain record types.
/// </summary>
public static class RuleExpressionParser
{
    private static readonly LegacyOperationV1ExpressionParser Parser = new();

    public static RuleExpression Parse(JsonElement element)
    {
        try
        {
            var expression = Parser.Parse(element, OperationContractConstants.MaxExpressionDepth);
            return ToOperationExpression(expression);
        }
        catch (ExpressionParseException exception)
        {
            throw OperationException.RuleInvalid(exception.Message, exception.Path);
        }
    }

    public static RuleExpression Parse(string json)
    {
        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(json);
        }
        catch (JsonException exception)
        {
            throw new OperationException(
                OperationErrorCodes.RuleInvalid,
                $"Expression is not valid JSON: {exception.Message}",
                innerException: exception);
        }

        using (document)
        {
            return Parse(document.RootElement);
        }
    }

    private static RuleExpression ToOperationExpression(ExpressionNode expression) =>
        expression switch
        {
            LiteralExpressionNode literal => new LiteralExpression(ConvertLiteral(literal.Value)),
            FieldReferenceExpressionNode field => new FieldRefExpression(field.FieldId),
            InputReferenceExpressionNode input => new InputRefExpression(input.Path),
            LegacyContextReferenceExpressionNode context => new ContextRefExpression(context.Name),
            UnaryExpressionNode unary => new UnaryExpression(unary.Operator, ToOperationExpression(unary.Operand)),
            BinaryExpressionNode binary => new BinaryExpression(
                binary.Operator,
                ToOperationExpression(binary.Left),
                ToOperationExpression(binary.Right)),
            ConditionalExpressionNode conditional => new ConditionalExpression(
                ToOperationExpression(conditional.Condition),
                ToOperationExpression(conditional.Then),
                ToOperationExpression(conditional.Else)),
            FunctionCallExpressionNode call => new FunctionCallExpression(
                call.Function,
                call.Arguments.Select(ToOperationExpression).ToArray()),
            _ => throw new InvalidOperationException(
                $"Shared Engine returned an unsupported node for OperationV1: {expression.GetType().Name}.")
        };

    internal static ExpressionNode ToExpressionNode(RuleExpression expression) =>
        ToExpressionNodeCore(expression, forTypeCheck: false);

    internal static ExpressionNode ToExpressionNodeForTypeCheck(RuleExpression expression) =>
        ToExpressionNodeCore(expression, forTypeCheck: true);

    private static ExpressionNode ToExpressionNodeCore(RuleExpression expression, bool forTypeCheck) =>
        expression switch
        {
            LiteralExpression literal => new LiteralExpressionNode(
                forTypeCheck ? ToTypeCheckLiteralJson(literal.Value) : ToLiteralJson(literal.Value)),
            FieldRefExpression field => new FieldReferenceExpressionNode(field.FieldId),
            InputRefExpression input => new InputReferenceExpressionNode(input.Path),
            ContextRefExpression context => new LegacyContextReferenceExpressionNode(context.Name),
            UnaryExpression unary => new UnaryExpressionNode(unary.Operator, ToExpressionNodeCore(unary.Operand, forTypeCheck)),
            BinaryExpression binary => new BinaryExpressionNode(
                binary.Operator,
                ToExpressionNodeCore(binary.Left, forTypeCheck),
                ToExpressionNodeCore(binary.Right, forTypeCheck)),
            ConditionalExpression conditional => new ConditionalExpressionNode(
                ToExpressionNodeCore(conditional.Condition, forTypeCheck),
                ToExpressionNodeCore(conditional.Then, forTypeCheck),
                ToExpressionNodeCore(conditional.Else, forTypeCheck)),
            FunctionCallExpression call => new FunctionCallExpressionNode(
                call.Function,
                call.Arguments.Select(argument => ToExpressionNodeCore(argument, forTypeCheck)).ToArray()),
            _ => throw OperationException.RuleInvalid("Unsupported OperationV1 expression node.")
        };

    private static JsonElement ToTypeCheckLiteralJson(object? value) =>
        JsonSerializer.SerializeToElement(NormalizeTypeCheckLiteral(value));

    private static object? NormalizeTypeCheckLiteral(object? value) => value switch
    {
        double or float => new Dictionary<string, object?> { ["$binaryFloatingPoint"] = true },
        RuleValue ruleValue => NormalizeRuleValueForTypeCheck(ruleValue),
        IEnumerable<RuleValue> rules => rules.Select(NormalizeRuleValueForTypeCheck).ToArray(),
        IEnumerable<object?> sequence => sequence.Select(NormalizeTypeCheckLiteral).ToArray(),
        int or long or short or byte or uint or ulong => new Dictionary<string, object?> { ["$unknownNumericLiteral"] = true },
        _ => value
    };

    private static object? NormalizeRuleValueForTypeCheck(RuleValue value) => value.Kind switch
    {
        RuleValueKind.Missing => new Dictionary<string, object?> { ["$unknownLiteral"] = true },
        RuleValueKind.Null => null,
        RuleValueKind.Bool => value.BoolValue,
        RuleValueKind.Number => value.NumberValue,
        RuleValueKind.String => value.StringValue,
        RuleValueKind.List => value.ListValue.Select(NormalizeRuleValueForTypeCheck).ToArray(),
        RuleValueKind.Unknown => new Dictionary<string, object?> { ["$unknownLiteral"] = true },
        _ => new Dictionary<string, object?> { ["$unknownLiteral"] = true }
    };

    // Operation 1.0.0 runtime compatibility conversion. Keep the original decimal-only
    // literal guard and the Missing/Unknown sentinels consumed by the shared Engine evaluator.
    private static JsonElement ToLiteralJson(object? value)
    {
        if (ContainsFloatingPoint(value))
        {
            throw OperationException.RuleInvalid(
                "Binary floating-point literals are not allowed; rule arithmetic uses decimal only.");
        }

        return JsonSerializer.SerializeToElement(NormalizeLiteral(value));
    }

    private static object? NormalizeLiteral(object? value) => value switch
    {
        RuleValue ruleValue => NormalizeRuleValue(ruleValue),
        IEnumerable<RuleValue> values => values.Select(NormalizeRuleValue).ToArray(),
        IEnumerable<object?> values => values.Select(NormalizeLiteral).ToArray(),
        _ => value
    };

    private static object? NormalizeRuleValue(RuleValue value) => value.Kind switch
    {
        RuleValueKind.Missing => new Dictionary<string, object?> { ["$missing"] = true },
        RuleValueKind.Null => null,
        RuleValueKind.Bool => value.BoolValue,
        RuleValueKind.Number => value.NumberValue,
        RuleValueKind.String => value.StringValue,
        RuleValueKind.List => value.ListValue.Select(NormalizeRuleValue).ToArray(),
        RuleValueKind.Unknown => new Dictionary<string, object?> { ["$unknown"] = true },
        _ => null
    };

    private static bool ContainsFloatingPoint(object? value) => value switch
    {
        double or float => true,
        RuleValue { Kind: RuleValueKind.List } ruleValue => ruleValue.ListValue.Any(item => ContainsFloatingPoint(item)),
        IEnumerable<RuleValue> rules => rules.Any(item => ContainsFloatingPoint(item)),
        IEnumerable<object?> sequence => sequence.Any(ContainsFloatingPoint),
        _ => false
    };

    private static object? ConvertLiteral(JsonElement value) =>
        value.ValueKind switch
        {
            JsonValueKind.Null => null,
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            JsonValueKind.String => value.GetString(),
            JsonValueKind.Number when value.TryGetDecimal(out var number) => number,
            JsonValueKind.Array => value.EnumerateArray().Select(ConvertLiteral).ToList(),
            _ => throw OperationException.RuleInvalid("Unsupported OperationV1 literal value.")
        };
}
