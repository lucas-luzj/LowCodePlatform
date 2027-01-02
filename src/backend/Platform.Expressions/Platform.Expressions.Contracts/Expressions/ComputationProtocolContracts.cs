using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace LowCodePlatform.Expressions.Contracts;

/// <summary>
/// Version 1.1 typed value carried by ComputationResult. The discriminator is mandatory and
/// payload properties are closed; Money/Quantity decimals are strings to preserve decimal scale.
/// </summary>
[JsonConverter(typeof(ComputationResultValueJsonConverter))]
public abstract record ComputationResultValue
{
    public sealed record NullValue : ComputationResultValue;
    public sealed record StringValue(string Value) : ComputationResultValue;
    public sealed record IntegerValue(long Value) : ComputationResultValue;
    public sealed record DecimalValue(string Value) : ComputationResultValue;
    public sealed record BooleanValue(bool Value) : ComputationResultValue;
    public sealed record DateValue(DateOnly Value) : ComputationResultValue;
    public sealed record DateTimeValue(DateTimeOffset Value) : ComputationResultValue;
    public sealed record UuidValue(Guid Value) : ComputationResultValue;
    public sealed record EnumValue(string Value) : ComputationResultValue;
    public sealed record ReferenceValue(Guid Value) : ComputationResultValue;
    public sealed record MoneyValue(string Amount, string Currency) : ComputationResultValue;
    public sealed record QuantityValue(string Value, string Unit) : ComputationResultValue;

    public static ComputationResultValue FromExpressionValue(ExpressionValue value) =>
        value switch
        {
            ExpressionValue.NullValue => new NullValue(),
            ExpressionValue.StringValue item => new StringValue(item.Value),
            ExpressionValue.IntegerValue item => new IntegerValue(item.Value),
            ExpressionValue.DecimalValue item => new DecimalValue(item.Value.ToString(CultureInfo.InvariantCulture)),
            ExpressionValue.BooleanValue item => new BooleanValue(item.Value),
            ExpressionValue.DateValue item => new DateValue(item.Value),
            ExpressionValue.DateTimeValue item => new DateTimeValue(item.Value),
            ExpressionValue.UuidValue item => new UuidValue(item.Value),
            ExpressionValue.EnumValue item => new EnumValue(item.Value),
            ExpressionValue.ReferenceValue item => new ReferenceValue(item.Value),
            ExpressionValue.MoneyValue item => new MoneyValue(
                item.Amount.ToString(CultureInfo.InvariantCulture),
                item.Currency),
            ExpressionValue.QuantityValue item => new QuantityValue(
                item.Value.ToString(CultureInfo.InvariantCulture),
                item.Unit),
            _ => throw new InvalidOperationException("Missing, unknown, list, or unsupported expression values cannot be serialized as a computation result.")
        };
}

/// <summary>Closed tagged-union JSON converter for ComputationResultValue.</summary>
public sealed class ComputationResultValueJsonConverter : JsonConverter<ComputationResultValue>
{
    private static readonly Regex DecimalPattern = new(
        "^-?(0|[1-9][0-9]*)(\\.[0-9]+)?$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex DateTimeOffsetPattern = new(
        "^[0-9]{4}-[0-9]{2}-[0-9]{2}T[0-9]{2}:[0-9]{2}:[0-9]{2}(\\.[0-9]+)?(Z|[+-][0-9]{2}:[0-9]{2})$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    public override bool HandleNull => true;
    public override ComputationResultValue Read(
        ref Utf8JsonReader reader,
        Type typeToConvert,
        JsonSerializerOptions options)
    {
        using var document = JsonDocument.ParseValue(ref reader);
        var root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object)
            throw new JsonException("A computation value must be an object.");

        var properties = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        foreach (var property in root.EnumerateObject())
        {
            if (!properties.TryAdd(property.Name, property.Value))
                throw new JsonException("A computation value contains a duplicate property.");
        }

        if (!properties.TryGetValue("value_type", out var discriminator)
            || discriminator.ValueKind != JsonValueKind.String)
            throw new JsonException("A computation value requires a string value_type discriminator.");

        var kind = discriminator.GetString();
        return kind switch
        {
            "null" => ReadNull(properties),
            "string" => ReadString(properties),
            "integer" => ReadInteger(properties),
            "decimal" => ReadDecimal(properties),
            "boolean" => ReadBoolean(properties),
            "date" => ReadDate(properties),
            "datetime" => ReadDateTime(properties),
            "uuid" => ReadUuid(properties),
            "enum" => ReadEnum(properties),
            "reference" => ReadReference(properties),
            "money" => ReadMoney(properties),
            "quantity" => ReadQuantity(properties),
            _ => throw new JsonException("The computation value_type is not supported.")
        };
    }

    public override void Write(
        Utf8JsonWriter writer,
        ComputationResultValue value,
        JsonSerializerOptions options)
    {
        writer.WriteStartObject();
        switch (value)
        {
            case ComputationResultValue.NullValue:
                writer.WriteString("value_type", "null");
                break;
            case ComputationResultValue.StringValue item:
                if (item.Value is null)
                    throw new JsonException("String computation values cannot be null.");
                writer.WriteString("value_type", "string");
                writer.WriteString("value", item.Value);
                break;
            case ComputationResultValue.IntegerValue item:
                writer.WriteString("value_type", "integer");
                writer.WriteNumber("value", item.Value);
                break;
            case ComputationResultValue.DecimalValue item:
                ValidateDecimalString(item.Value);
                writer.WriteString("value_type", "decimal");
                writer.WriteString("value", item.Value);
                break;
            case ComputationResultValue.BooleanValue item:
                writer.WriteString("value_type", "boolean");
                writer.WriteBoolean("value", item.Value);
                break;
            case ComputationResultValue.DateValue item:
                writer.WriteString("value_type", "date");
                writer.WriteString("value", item.Value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
                break;
            case ComputationResultValue.DateTimeValue item:
                writer.WriteString("value_type", "datetime");
                writer.WriteString("value", item.Value.ToString("O", CultureInfo.InvariantCulture));
                break;
            case ComputationResultValue.UuidValue item:
                writer.WriteString("value_type", "uuid");
                writer.WriteString("value", item.Value.ToString("D"));
                break;
            case ComputationResultValue.EnumValue item:
                if (item.Value is null)
                    throw new JsonException("Enum computation values cannot be null.");
                writer.WriteString("value_type", "enum");
                writer.WriteString("value", item.Value);
                break;
            case ComputationResultValue.ReferenceValue item:
                writer.WriteString("value_type", "reference");
                writer.WriteString("value", item.Value.ToString("D"));
                break;
            case ComputationResultValue.MoneyValue item:
                ValidateDecimalString(item.Amount);
                ValidateCurrency(item.Currency);
                writer.WriteString("value_type", "money");
                writer.WriteString("amount", item.Amount);
                writer.WriteString("currency", item.Currency);
                break;
            case ComputationResultValue.QuantityValue item:
                ValidateDecimalString(item.Value);
                ValidateUnit(item.Unit);
                writer.WriteString("value_type", "quantity");
                writer.WriteString("value", item.Value);
                writer.WriteString("unit", item.Unit);
                break;
            default:
                throw new JsonException("The computation value implementation is not supported.");
        }
        writer.WriteEndObject();
    }

    private static ComputationResultValue ReadNull(Dictionary<string, JsonElement> properties)
    {
        EnsureProperties(properties, "value_type");
        return new ComputationResultValue.NullValue();
    }

    private static ComputationResultValue ReadString(Dictionary<string, JsonElement> properties)
    {
        EnsureProperties(properties, "value_type", "value");
        return new ComputationResultValue.StringValue(ReadRequiredString(properties, "value"));
    }

    private static ComputationResultValue ReadInteger(Dictionary<string, JsonElement> properties)
    {
        EnsureProperties(properties, "value_type", "value");
        if (!properties["value"].TryGetInt64(out var value))
            throw new JsonException("Integer computation values must fit in a signed 64-bit integer.");
        return new ComputationResultValue.IntegerValue(value);
    }

    private static ComputationResultValue ReadDecimal(Dictionary<string, JsonElement> properties)
    {
        EnsureProperties(properties, "value_type", "value");
        var value = ReadRequiredString(properties, "value");
        ValidateDecimalString(value);
        return new ComputationResultValue.DecimalValue(value);
    }

    private static ComputationResultValue ReadBoolean(Dictionary<string, JsonElement> properties)
    {
        EnsureProperties(properties, "value_type", "value");
        if (properties["value"].ValueKind is not (JsonValueKind.True or JsonValueKind.False))
            throw new JsonException("Boolean computation values require a boolean payload.");
        return new ComputationResultValue.BooleanValue(properties["value"].GetBoolean());
    }

    private static ComputationResultValue ReadDate(Dictionary<string, JsonElement> properties)
    {
        EnsureProperties(properties, "value_type", "value");
        if (!DateOnly.TryParseExact(
                ReadRequiredString(properties, "value"),
                "yyyy-MM-dd",
                CultureInfo.InvariantCulture,
                DateTimeStyles.None,
                out var value))
            throw new JsonException("Date computation values must use yyyy-MM-dd.");
        return new ComputationResultValue.DateValue(value);
    }

    private static ComputationResultValue ReadDateTime(Dictionary<string, JsonElement> properties)
    {
        EnsureProperties(properties, "value_type", "value");
        var raw = ReadRequiredString(properties, "value");
        if (!DateTimeOffsetPattern.IsMatch(raw)
            || !DateTimeOffset.TryParse(
                raw,
                CultureInfo.InvariantCulture,
                DateTimeStyles.None,
                out var value))
            throw new JsonException("DateTime computation values must be ISO-8601 timestamps with an explicit offset.");
        return new ComputationResultValue.DateTimeValue(value);
    }

    private static ComputationResultValue ReadUuid(Dictionary<string, JsonElement> properties)
    {
        EnsureProperties(properties, "value_type", "value");
        if (!Guid.TryParse(ReadRequiredString(properties, "value"), out var value))
            throw new JsonException("UUID computation values must be UUID strings.");
        return new ComputationResultValue.UuidValue(value);
    }

    private static ComputationResultValue ReadEnum(Dictionary<string, JsonElement> properties)
    {
        EnsureProperties(properties, "value_type", "value");
        return new ComputationResultValue.EnumValue(ReadRequiredString(properties, "value"));
    }

    private static ComputationResultValue ReadReference(Dictionary<string, JsonElement> properties)
    {
        EnsureProperties(properties, "value_type", "value");
        if (!Guid.TryParse(ReadRequiredString(properties, "value"), out var value))
            throw new JsonException("Reference computation values must be UUID strings.");
        return new ComputationResultValue.ReferenceValue(value);
    }

    private static ComputationResultValue ReadMoney(Dictionary<string, JsonElement> properties)
    {
        EnsureProperties(properties, "value_type", "amount", "currency");
        var amount = ReadRequiredString(properties, "amount");
        var currency = ReadRequiredString(properties, "currency");
        ValidateDecimalString(amount);
        ValidateCurrency(currency);
        return new ComputationResultValue.MoneyValue(amount, currency);
    }

    private static ComputationResultValue ReadQuantity(Dictionary<string, JsonElement> properties)
    {
        EnsureProperties(properties, "value_type", "value", "unit");
        var value = ReadRequiredString(properties, "value");
        var unit = ReadRequiredString(properties, "unit");
        ValidateDecimalString(value);
        ValidateUnit(unit);
        return new ComputationResultValue.QuantityValue(value, unit);
    }

    private static string ReadRequiredString(Dictionary<string, JsonElement> properties, string name)
    {
        if (!properties.TryGetValue(name, out var value) || value.ValueKind != JsonValueKind.String)
            throw new JsonException($"Computation value property '{name}' must be a string.");
        return value.GetString()!;
    }

    private static void EnsureProperties(
        IReadOnlyDictionary<string, JsonElement> properties,
        params string[] expected)
    {
        if (properties.Count != expected.Length || expected.Any(name => !properties.ContainsKey(name)))
            throw new JsonException("The computation value contains missing or unsupported properties.");
    }

    private static void ValidateDecimalString(string value)
    {
        if (string.IsNullOrWhiteSpace(value)
            || !DecimalPattern.IsMatch(value)
            || !decimal.TryParse(value, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var parsed)
            || (parsed == 0m && value.StartsWith("-", StringComparison.Ordinal)))
            throw new JsonException("Decimal computation values must use a canonical finite invariant decimal string.");
    }

    private static void ValidateCurrency(string currency)
    {
        if (string.IsNullOrWhiteSpace(currency)
            || currency.Length != 3
            || currency.Any(character => character is < 'A' or > 'Z'))
            throw new JsonException("Money currency must be a three-letter uppercase ISO-4217 code.");
    }

    private static void ValidateUnit(string unit)
    {
        if (string.IsNullOrWhiteSpace(unit)
            || unit.Length > 50
            || unit[0] is < 'a' or > 'z'
            || unit.Any(character => !(character is >= 'a' and <= 'z'
                or >= '0' and <= '9'
                or '_' or '.' or '-')))
            throw new JsonException("Quantity unit must be a stable lowercase unit code.");
    }
}

/// <summary>ComputationResult 1.1 response. Its value is always a tagged union.</summary>
public sealed record ComputationResult(
    [property: JsonPropertyName("field_id")] string FieldId,
    [property: JsonPropertyName("computed")] bool Computed,
    [property: JsonPropertyName("masked")] bool Masked,
    [property: JsonPropertyName("value")] ComputationResultValue Value,
    [property: JsonPropertyName("definition_version")] int? DefinitionVersion = null,
    [property: JsonPropertyName("engine_semantic_version")] string? EngineSemanticVersion = null)
{
    [JsonPropertyName("kind")]
    public string Kind => "result";

    [JsonPropertyName("protocol_version")]
    public string ProtocolVersion => "1.1.0";
}
