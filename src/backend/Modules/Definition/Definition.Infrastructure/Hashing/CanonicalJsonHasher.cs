using System.Buffers;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using LowCodePlatform.Definition.Application.Abstractions;

namespace LowCodePlatform.Definition.Infrastructure.Hashing;

/// <summary>
/// Deterministic canonical JSON serializer and SHA-256 content hasher.
/// Object properties are sorted recursively with <see cref="StringComparer.Ordinal"/>,
/// array order is preserved, numbers are normalized, and NaN/Infinity are rejected.
/// </summary>
public sealed class CanonicalJsonHasher : ICanonicalJsonHasher
{
    private const string Sha256Prefix = "sha256:";

    private static readonly JsonWriterOptions WriterOptions = new()
    {
        Indented = false,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        SkipValidation = false
    };

    public string Canonicalize(JsonElement element)
    {
        var buffer = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(buffer, WriterOptions))
        {
            WriteCanonical(writer, element);
        }

        return Encoding.UTF8.GetString(buffer.WrittenSpan);
    }

    public string ComputeSha256(JsonElement element)
    {
        var canonical = Canonicalize(element);
        var bytes = Encoding.UTF8.GetBytes(canonical);
        var hash = SHA256.HashData(bytes);
        return Sha256Prefix + Convert.ToHexStringLower(hash);
    }

    private static void WriteCanonical(Utf8JsonWriter writer, JsonElement element)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                WriteObject(writer, element);
                break;

            case JsonValueKind.Array:
                WriteArray(writer, element);
                break;

            case JsonValueKind.String:
                writer.WriteStringValue(element.GetString());
                break;

            case JsonValueKind.Number:
                writer.WriteRawValue(NormalizeNumber(element), skipInputValidation: true);
                break;

            case JsonValueKind.True:
                writer.WriteBooleanValue(true);
                break;

            case JsonValueKind.False:
                writer.WriteBooleanValue(false);
                break;

            case JsonValueKind.Null:
                writer.WriteNullValue();
                break;

            default:
                throw new ArgumentException(
                    $"Unsupported JSON value kind '{element.ValueKind}' cannot be canonicalized.",
                    nameof(element));
        }
    }

    private static void WriteObject(Utf8JsonWriter writer, JsonElement element)
    {
        var properties = new List<JsonProperty>();
        foreach (var property in element.EnumerateObject())
        {
            properties.Add(property);
        }

        // OrderBy is a stable sort; duplicate names (invalid JSON but possible in JsonElement)
        // keep their original relative order.
        properties.Sort(static (left, right) => StringComparer.Ordinal.Compare(left.Name, right.Name));

        writer.WriteStartObject();
        foreach (var property in properties)
        {
            writer.WritePropertyName(property.Name);
            WriteCanonical(writer, property.Value);
        }

        writer.WriteEndObject();
    }

    private static void WriteArray(Utf8JsonWriter writer, JsonElement element)
    {
        writer.WriteStartArray();
        foreach (var item in element.EnumerateArray())
        {
            WriteCanonical(writer, item);
        }

        writer.WriteEndArray();
    }

    private static string NormalizeNumber(JsonElement element)
    {
        if (element.TryGetInt64(out var int64))
        {
            return int64.ToString(CultureInfo.InvariantCulture);
        }

        if (element.TryGetUInt64(out var uint64))
        {
            return uint64.ToString(CultureInfo.InvariantCulture);
        }

        if (element.TryGetDecimal(out var decimalValue))
        {
            return NormalizeDecimal(decimalValue);
        }

        if (element.TryGetDouble(out var doubleValue))
        {
            if (!double.IsFinite(doubleValue))
            {
                throw new ArgumentException(
                    "JSON numbers must be finite; NaN and Infinity are not allowed in canonical JSON.",
                    nameof(element));
            }

            return doubleValue.ToString("R", CultureInfo.InvariantCulture);
        }

        throw new ArgumentException(
            $"JSON number '{element.GetRawText()}' could not be normalized to a finite value.",
            nameof(element));
    }

    private static string NormalizeDecimal(decimal value)
    {
        var text = value.ToString(CultureInfo.InvariantCulture);
        if (text.IndexOf('.') < 0)
        {
            return text;
        }

        text = text.TrimEnd('0');
        if (text.EndsWith('.'))
        {
            text = text[..^1];
        }

        return text == "-0" ? "0" : text;
    }
}
