using System.Text.Json;
using LowCodePlatform.Operation.Contracts;
using LowCodePlatform.Expressions.Contracts;

namespace LowCodePlatform.Operation.Domain.Rules;

public enum RuleValueKind
{
    Missing,
    Null,
    Bool,
    Number,
    String,
    List,
    Unknown
}

/// <summary>
/// Runtime value of a rule expression. Explicitly distinguishes Missing (field/input absent) from
/// Null (present with null) and Unknown (cannot be determined, e.g. failed predicate).
/// </summary>
public sealed record RuleValue
{
    private RuleValue(
        RuleValueKind kind,
        bool boolValue = false,
        decimal numberValue = 0m,
        string? stringValue = null,
        IReadOnlyList<RuleValue>? listValue = null)
    {
        Kind = kind;
        BoolValue = boolValue;
        NumberValue = numberValue;
        StringValue = stringValue;
        ListValue = listValue ?? [];
    }

    public RuleValueKind Kind { get; }

    public bool BoolValue { get; }

    public decimal NumberValue { get; }

    public string? StringValue { get; }

    public IReadOnlyList<RuleValue> ListValue { get; }

    public bool IsMissing => Kind == RuleValueKind.Missing;

    public bool IsNull => Kind == RuleValueKind.Null;

    public bool IsUnknown => Kind == RuleValueKind.Unknown;

    public bool IsMissingOrNullOrUnknown => Kind is RuleValueKind.Missing or RuleValueKind.Null or RuleValueKind.Unknown;

    public static RuleValue Missing { get; } = new(RuleValueKind.Missing);

    public static RuleValue Null { get; } = new(RuleValueKind.Null);

    public static RuleValue Unknown { get; } = new(RuleValueKind.Unknown);

    public static RuleValue FromBool(bool value) => new(RuleValueKind.Bool, boolValue: value);

    public static RuleValue FromNumber(decimal value) => new(RuleValueKind.Number, numberValue: value);

    public static RuleValue FromString(string value) => new(RuleValueKind.String, stringValue: value);

    public static RuleValue FromList(IReadOnlyList<RuleValue> items) => new(RuleValueKind.List, listValue: items);

    public static RuleValue FromLiteral(object? literal) => literal switch
    {
        null => Null,
        bool b => FromBool(b),
        decimal d => FromNumber(d),
        int i => FromNumber(i),
        long l => FromNumber(l),
        string s => FromString(s),
        IReadOnlyList<RuleValue> list => FromList(list),
        IEnumerable<object?> sequence => FromList(sequence.Select(FromLiteral).ToArray()),
        double or float => throw OperationException.RuleInvalid(
            "Binary floating-point literals are not allowed; rule arithmetic uses decimal only."),
        _ => Unknown
    };

    internal ExpressionValue ToExpressionValue() => Kind switch
    {
        RuleValueKind.Missing => new ExpressionValue.MissingValue(),
        RuleValueKind.Null => new ExpressionValue.NullValue(),
        RuleValueKind.Bool => new ExpressionValue.BooleanValue(BoolValue),
        RuleValueKind.Number => new ExpressionValue.DecimalValue(NumberValue),
        RuleValueKind.String => new ExpressionValue.StringValue(StringValue ?? string.Empty),
        RuleValueKind.List => new ExpressionValue.ListValue(ListValue.Select(item => item.ToExpressionValue()).ToArray()),
        _ => new ExpressionValue.UnknownValue()
    };

    internal static RuleValue FromExpressionValue(ExpressionValue value) => value switch
    {
        ExpressionValue.MissingValue => Missing,
        ExpressionValue.NullValue => Null,
        ExpressionValue.BooleanValue boolean => FromBool(boolean.Value),
        ExpressionValue.IntegerValue integer => FromNumber(integer.Value),
        ExpressionValue.DecimalValue number => FromNumber(number.Value),
        ExpressionValue.StringValue text => FromString(text.Value),
        ExpressionValue.ListValue list => FromList(list.Items.Select(FromExpressionValue).ToArray()),
        ExpressionValue.UnknownValue => Unknown,
        _ => Unknown
    };

    public static RuleValue FromJson(JsonElement element)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Undefined:
                return Missing;
            case JsonValueKind.Null:
                return Null;
            case JsonValueKind.True:
                return FromBool(true);
            case JsonValueKind.False:
                return FromBool(false);
            case JsonValueKind.Number:
                return element.TryGetDecimal(out var decimalValue) ? FromNumber(decimalValue) : Unknown;
            case JsonValueKind.String:
                return FromString(element.GetString() ?? string.Empty);
            case JsonValueKind.Array:
                return FromList(element.EnumerateArray().Select(FromJson).ToArray());
            default:
                return Unknown;
        }
    }
}
