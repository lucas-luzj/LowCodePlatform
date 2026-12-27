using System.Buffers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace LowCodePlatform.BusinessData.Domain.Storage;

/// <summary>
/// Deterministic canonical JSON serializer used for Storage Mapping hashing.
/// Object properties are sorted recursively with <see cref="StringComparer.Ordinal"/>;
/// array order is preserved as provided by the caller (callers must supply deterministic order).
/// </summary>
public static class MappingCanonicalJson
{
    public const string Sha256Prefix = "sha256:";

    private static readonly JsonWriterOptions WriterOptions = new()
    {
        Indented = false,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        SkipValidation = false
    };

    public static string Canonicalize(JsonElement element)
    {
        var buffer = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(buffer, WriterOptions))
        {
            WriteCanonical(writer, element);
        }

        return Encoding.UTF8.GetString(buffer.WrittenSpan);
    }

    public static string ComputeSha256(JsonElement element)
    {
        var canonical = Canonicalize(element);
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(canonical));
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
                writer.WriteRawValue(element.GetRawText(), skipInputValidation: true);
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
}
