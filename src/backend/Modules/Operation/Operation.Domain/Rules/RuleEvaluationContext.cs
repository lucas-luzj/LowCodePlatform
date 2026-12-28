using System.Text.Json;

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

    public RuleValue ResolveContext(string name) =>
        Context.TryGetValue(name, out var value) ? value : RuleValue.Missing;
}
