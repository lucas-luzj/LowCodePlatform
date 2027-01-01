using System.Text.Json;
using LowCodePlatform.Expressions.Contracts;

namespace LowCodePlatform.Operation.Domain.Rules;

/// <summary>
/// Pure evaluation inputs: current aggregate fields, operation input and server context.
/// No IO, clock, random or ambient state is accessible to expressions.
/// </summary>
public sealed class RuleEvaluationContext
{
    public RuleEvaluationContext(
        JsonElement? fields = null,
        JsonElement? input = null,
        IReadOnlyDictionary<string, RuleValue>? context = null)
    {
        Fields = fields;
        Input = input;
        Context = context ?? new Dictionary<string, RuleValue>(StringComparer.Ordinal);
    }

    public JsonElement? Fields { get; }

    public JsonElement? Input { get; }

    public IReadOnlyDictionary<string, RuleValue> Context { get; }

    public static RuleEvaluationContext Empty { get; } = new();

    public RuleValue ResolveField(string fieldId)
    {
        if (Fields is not { ValueKind: JsonValueKind.Object } fields
            || !fields.TryGetProperty(fieldId, out var value))
        {
            return RuleValue.Missing;
        }

        return RuleValue.FromJson(value);
    }

    public RuleValue ResolveInput(string path)
    {
        if (Input is not { } input)
        {
            return RuleValue.Missing;
        }

        var current = input;
        foreach (var segment in path.Split('.'))
        {
            if (current.ValueKind != JsonValueKind.Object || !current.TryGetProperty(segment, out var next))
            {
                return RuleValue.Missing;
            }

            current = next;
        }

        return RuleValue.FromJson(current);
    }

    internal ExpressionEvaluationContext ToExpressionEvaluationContext()
    {
        var fields = new Dictionary<string, ExpressionValue>(StringComparer.Ordinal);
        if (Fields is { ValueKind: JsonValueKind.Object } fieldObject)
        {
            foreach (var property in fieldObject.EnumerateObject())
            {
                fields[property.Name] = ConvertJsonValue(property.Value);
            }
        }

        var inputs = new Dictionary<string, ExpressionValue>(StringComparer.Ordinal);
        if (Input is { ValueKind: JsonValueKind.Object } inputObject)
        {
            foreach (var property in inputObject.EnumerateObject())
            {
                FlattenInput(property.Value, property.Name, inputs);
            }
        }

        var legacyContext = Context.ToDictionary(
            pair => pair.Key,
            pair => pair.Value.ToExpressionValue(),
            StringComparer.Ordinal);
        return new ExpressionEvaluationContext(fields, inputs, LegacyContext: legacyContext);
    }

    private static void FlattenInput(
        JsonElement element,
        string path,
        IDictionary<string, ExpressionValue> values)
    {
        values[path] = ConvertJsonValue(element);
        if (element.ValueKind != JsonValueKind.Object)
        {
            return;
        }

        foreach (var property in element.EnumerateObject())
        {
            var childPath = string.IsNullOrEmpty(path) ? property.Name : path + "." + property.Name;
            FlattenInput(property.Value, childPath, values);
        }
    }

    private static ExpressionValue ConvertJsonValue(JsonElement element) =>
        element.ValueKind switch
        {
            JsonValueKind.Undefined => new ExpressionValue.MissingValue(),
            JsonValueKind.Null => new ExpressionValue.NullValue(),
            JsonValueKind.True => new ExpressionValue.BooleanValue(true),
            JsonValueKind.False => new ExpressionValue.BooleanValue(false),
            JsonValueKind.Number when element.TryGetDecimal(out var number) => new ExpressionValue.DecimalValue(number),
            JsonValueKind.Number => new ExpressionValue.UnknownValue(),
            JsonValueKind.String => new ExpressionValue.StringValue(element.GetString() ?? string.Empty),
            JsonValueKind.Array => new ExpressionValue.ListValue(element.EnumerateArray().Select(ConvertJsonValue).ToArray()),
            JsonValueKind.Object => new ExpressionValue.UnknownValue(),
            _ => new ExpressionValue.UnknownValue()
        };

    public RuleValue ResolveContext(string name) =>
        Context.TryGetValue(name, out var value) ? value : RuleValue.Missing;
}
