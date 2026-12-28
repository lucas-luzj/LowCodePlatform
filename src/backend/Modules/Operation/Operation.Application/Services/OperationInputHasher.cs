using System.Security.Cryptography;
using System.Text.Json;

namespace LowCodePlatform.Operation.Application.Services;

/// <summary>
/// Computes a deterministic SHA-256 hex hash over the canonical JSON representation of an
/// operation input (object keys sorted ordinally, arrays kept in order, numbers preserved as
/// written). The hash is the stable identity used by idempotency records and audits.
/// </summary>
public static class OperationInputHasher
{
    public static string ComputeSha256Hex(JsonElement input)
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream))
        {
            WriteCanonical(writer, input);
        }

        var hash = SHA256.HashData(stream.ToArray());
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    public static string ComputeSha256Hex(string text)
    {
        var hash = SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(text));
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    /// <summary>
    /// Computes the operation request fingerprint (operation-contract/1.0.0 amendment A):
    /// SHA-256 over the canonical JSON object containing the frozen fingerprint fields
    /// (ordinal-sorted keys, explicit nulls, empty input as <c>{}</c>), lowercase hex.
    /// </summary>
    public static string ComputeRequestFingerprint(
        Guid applicationId,
        string operationId,
        int operationVersion,
        Guid principalId,
        Guid? activeDepartmentId,
        Guid? targetRecordId,
        long? expectedVersion,
        JsonElement input)
    {
        ArgumentNullException.ThrowIfNull(operationId);

        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream))
        {
            writer.WriteStartObject();

            // Keys are written in ordinal order per the frozen contract:
            // active_department_id, application_id, expected_version, input,
            // operation_id, operation_version, principal_id, target_record_id.
            WriteNullableString(writer, "active_department_id", activeDepartmentId?.ToString("D"));
            writer.WriteString("application_id", applicationId.ToString("D"));
            if (expectedVersion is { } version)
            {
                writer.WriteNumber("expected_version", version);
            }
            else
            {
                writer.WriteNull("expected_version");
            }

            writer.WritePropertyName("input");
            if (input.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null)
            {
                writer.WriteStartObject();
                writer.WriteEndObject();
            }
            else
            {
                WriteCanonical(writer, input);
            }

            writer.WriteString("operation_id", operationId);
            writer.WriteNumber("operation_version", operationVersion);
            writer.WriteString("principal_id", principalId.ToString("D"));
            WriteNullableString(writer, "target_record_id", targetRecordId?.ToString("D"));

            writer.WriteEndObject();
        }

        var hash = SHA256.HashData(stream.ToArray());
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    private static void WriteNullableString(Utf8JsonWriter writer, string propertyName, string? value)
    {
        if (value is null)
        {
            writer.WriteNull(propertyName);
        }
        else
        {
            writer.WriteString(propertyName, value);
        }
    }

    private static void WriteCanonical(Utf8JsonWriter writer, JsonElement element)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                writer.WriteStartObject();
                foreach (var property in element.EnumerateObject().OrderBy(static p => p.Name, StringComparer.Ordinal))
                {
                    writer.WritePropertyName(property.Name);
                    WriteCanonical(writer, property.Value);
                }

                writer.WriteEndObject();
                break;

            case JsonValueKind.Array:
                writer.WriteStartArray();
                foreach (var item in element.EnumerateArray())
                {
                    WriteCanonical(writer, item);
                }

                writer.WriteEndArray();
                break;

            case JsonValueKind.Undefined:
                writer.WriteNullValue();
                break;

            default:
                element.WriteTo(writer);
                break;
        }
    }
}
