using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace LowCodePlatform.BusinessModule.Contracts;

/// <summary>
/// Produces the approved BusinessModule canonical content digest. Object keys are ordered
/// ordinally, array order is preserved, duplicate properties and non-finite numbers are rejected,
/// and service-managed envelope fields are excluded only at the root definition level.
/// </summary>
public static class BusinessModuleContentHasher
{
    private static readonly HashSet<string> ExcludedRootProperties = new(StringComparer.Ordinal)
    {
        "content_hash",
        "draft_revision",
        "created_at",
        "updated_at",
        "created_by",
        "updated_by",
        "artifact_hash",
        "publication_id",
        "published_at",
        "diagnostics"
    };

    public static string Compute(JsonElement definition)
    {
        if (definition.ValueKind != JsonValueKind.Object)
            throw new ArgumentException("BusinessModule definition must be a JSON object.", nameof(definition));

        var canonical = CanonicalizeContent(definition);
        var digest = SHA256.HashData(Encoding.UTF8.GetBytes(canonical));
        return "sha256:" + Convert.ToHexString(digest).ToLowerInvariant();
    }

    public static string Canonicalize(JsonElement value)
    {
        var builder = new StringBuilder();
        WriteValue(builder, value);
        return builder.ToString();
    }

    public static string CanonicalizeContent(JsonElement definition)
    {
        if (definition.ValueKind != JsonValueKind.Object)
            throw new ArgumentException("BusinessModule definition must be a JSON object.", nameof(definition));

        var builder = new StringBuilder();
        WriteObject(builder, definition, excludeServiceMetadata: true);
        return builder.ToString();
    }

    private static void WriteValue(StringBuilder builder, JsonElement value)
    {
        switch (value.ValueKind)
        {
            case JsonValueKind.Object:
                WriteObject(builder, value, excludeServiceMetadata: false);
                break;
            case JsonValueKind.Array:
                builder.Append('[');
                var first = true;
                foreach (var item in value.EnumerateArray())
                {
                    if (!first) builder.Append(',');
                    WriteValue(builder, item);
                    first = false;
                }
                builder.Append(']');
                break;
            case JsonValueKind.String:
                string text;
                try
                {
                    text = value.GetString() ?? string.Empty;
                }
                catch (InvalidOperationException exception)
                {
                    throw new JsonException("Unpaired UTF-16 surrogate is not permitted in canonical JSON.", exception);
                }
                AppendString(builder, text);
                break;
            case JsonValueKind.Number:
                builder.Append(CanonicalizeNumber(value));
                break;
            case JsonValueKind.True:
                builder.Append("true");
                break;
            case JsonValueKind.False:
                builder.Append("false");
                break;
            case JsonValueKind.Null:
                builder.Append("null");
                break;
            default:
                throw new JsonException("Unsupported JSON token in canonical BusinessModule content.");
        }
    }

    private static void WriteObject(StringBuilder builder, JsonElement value, bool excludeServiceMetadata)
    {
        var properties = new SortedDictionary<string, JsonElement>(StringComparer.Ordinal);
        foreach (var property in value.EnumerateObject())
        {
            if (excludeServiceMetadata && ExcludedRootProperties.Contains(property.Name))
                continue;
            if (!properties.TryAdd(property.Name, property.Value))
                throw new JsonException($"Duplicate JSON property '{property.Name}' is not permitted.");
        }

        builder.Append('{');
        var first = true;
        foreach (var property in properties)
        {
            if (!first) builder.Append(',');
            AppendString(builder, property.Key);
            builder.Append(':');
            WriteValue(builder, property.Value);
            first = false;
        }
        builder.Append('}');
    }

    private static void AppendString(StringBuilder builder, string value)
    {
        for (var index = 0; index < value.Length; index++)
        {
            var current = value[index];
            if (char.IsHighSurrogate(current))
            {
                if (index + 1 >= value.Length || !char.IsLowSurrogate(value[index + 1]))
                    throw new JsonException("Unpaired UTF-16 surrogate is not permitted in canonical JSON.");
                index++;
            }
            else if (char.IsLowSurrogate(current))
            {
                throw new JsonException("Unpaired UTF-16 surrogate is not permitted in canonical JSON.");
            }
        }

        builder.Append('"');
        foreach (var character in value)
        {
            switch (character)
            {
                case '"':
                    builder.Append("\\\"");
                    break;
                case '\\':
                    builder.Append("\\\\");
                    break;
                case '\b':
                    builder.Append("\\b");
                    break;
                case '\t':
                    builder.Append("\\t");
                    break;
                case '\n':
                    builder.Append("\\n");
                    break;
                case '\f':
                    builder.Append("\\f");
                    break;
                case '\r':
                    builder.Append("\\r");
                    break;
                default:
                    if (character < 0x20)
                    {
                        builder.Append("\\u");
                        builder.Append(((int)character).ToString("x4", CultureInfo.InvariantCulture));
                    }
                    else
                    {
                        builder.Append(character);
                    }
                    break;
            }
        }
        builder.Append('"');
    }

    private static string CanonicalizeNumber(JsonElement value)
    {
        double number;
        try
        {
            number = value.GetDouble();
        }
        catch (FormatException exception)
        {
            throw new JsonException("JSON number is outside the supported IEEE-754 range.", exception);
        }
        if (!double.IsFinite(number))
            throw new JsonException("Non-finite JSON numbers are not permitted in canonical content.");
        if (number == 0d)
            return "0";

        var raw = number.ToString("R", CultureInfo.InvariantCulture).ToLowerInvariant();
        var negative = raw.Length > 0 && raw[0] == '-';
        if (negative) raw = raw[1..];

        var exponentIndex = raw.IndexOf('e');
        var exponent = 0;
        if (exponentIndex >= 0)
        {
            exponent = int.Parse(raw[(exponentIndex + 1)..], NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture);
            raw = raw[..exponentIndex];
        }

        var decimalIndex = raw.IndexOf('.');
        var decimalPosition = decimalIndex >= 0 ? decimalIndex : raw.Length;
        var digits = decimalIndex >= 0 ? raw.Remove(decimalIndex, 1) : raw;
        decimalPosition += exponent;

        var leadingZeros = 0;
        while (leadingZeros < digits.Length - 1 && digits[leadingZeros] == '0')
            leadingZeros++;
        if (leadingZeros > 0)
        {
            digits = digits[leadingZeros..];
            decimalPosition -= leadingZeros;
        }

        while (digits.Length > 1 && digits[^1] == '0')
            digits = digits[..^1];

        string result;
        if (decimalPosition > 0 && decimalPosition <= 21)
        {
            result = decimalPosition >= digits.Length
                ? digits + new string('0', decimalPosition - digits.Length)
                : digits.Insert(decimalPosition, ".");
        }
        else if (decimalPosition <= 0 && decimalPosition > -6)
        {
            result = "0." + new string('0', -decimalPosition) + digits;
        }
        else
        {
            var scientificExponent = decimalPosition - 1;
            result = digits.Length == 1
                ? digits
                : digits[0] + "." + digits[1..];
            result += "e" + (scientificExponent >= 0 ? "+" : string.Empty)
                + scientificExponent.ToString(CultureInfo.InvariantCulture);
        }

        return negative ? "-" + result : result;
    }
}
