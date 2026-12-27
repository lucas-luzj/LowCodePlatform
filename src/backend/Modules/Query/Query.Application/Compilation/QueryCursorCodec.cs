using System.Text.Json;
using LowCodePlatform.Query.Contracts;

namespace LowCodePlatform.Query.Application.Compilation;

/// <summary>
/// Decoded cursor payload: the sort signature the cursor was produced for and the canonical
/// string values of the sort keys of the last returned row.
/// </summary>
public sealed record QueryCursorPayload(IReadOnlyList<string> SortKeys, IReadOnlyList<string?> Values);

/// <summary>
/// Opaque cursor codec used by keyset pagination. The payload is a base64url encoded JSON object
/// <c>{"s":["field_id:direction",...],"v":["value", null, ...]}</c>; the sort signature binds the
/// cursor to the ordering it was generated with so cursor reuse across different sorts is rejected.
/// </summary>
public static class QueryCursorCodec
{
    public static string Encode(IReadOnlyList<string> sortKeys, IReadOnlyList<string?> values)
    {
        ArgumentNullException.ThrowIfNull(sortKeys);
        ArgumentNullException.ThrowIfNull(values);
        if (sortKeys.Count != values.Count)
        {
            throw new ArgumentException("Sort keys and cursor values must have the same length.", nameof(values));
        }

        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream))
        {
            writer.WriteStartObject();
            writer.WriteStartArray("s");
            foreach (var sortKey in sortKeys)
            {
                writer.WriteStringValue(sortKey);
            }

            writer.WriteEndArray();
            writer.WriteStartArray("v");
            foreach (var value in values)
            {
                if (value is null)
                {
                    writer.WriteNullValue();
                }
                else
                {
                    writer.WriteStringValue(value);
                }
            }

            writer.WriteEndArray();
            writer.WriteEndObject();
        }

        return Convert.ToBase64String(stream.ToArray())
            .TrimEnd('=')
            .Replace('+', '-')
            .Replace('/', '_');
    }

    public static QueryCursorPayload Decode(string cursor)
    {
        if (string.IsNullOrEmpty(cursor))
        {
            throw Invalid();
        }

        try
        {
            var normalized = cursor.Replace('-', '+').Replace('_', '/');
            var padding = (4 - (normalized.Length % 4)) % 4;
            if (padding > 0)
            {
                normalized += new string('=', padding);
            }

            var bytes = Convert.FromBase64String(normalized);
            using var document = JsonDocument.Parse(bytes);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object
                || !root.TryGetProperty("s", out var sortKeysElement)
                || sortKeysElement.ValueKind != JsonValueKind.Array
                || !root.TryGetProperty("v", out var valuesElement)
                || valuesElement.ValueKind != JsonValueKind.Array)
            {
                throw Invalid();
            }

            var sortKeys = new List<string>();
            foreach (var item in sortKeysElement.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.String)
                {
                    throw Invalid();
                }

                sortKeys.Add(item.GetString()!);
            }

            var values = new List<string?>();
            foreach (var item in valuesElement.EnumerateArray())
            {
                if (item.ValueKind == JsonValueKind.Null)
                {
                    values.Add(null);
                }
                else if (item.ValueKind == JsonValueKind.String)
                {
                    values.Add(item.GetString());
                }
                else
                {
                    throw Invalid();
                }
            }

            if (sortKeys.Count != values.Count)
            {
                throw Invalid();
            }

            return new QueryCursorPayload(sortKeys, values);
        }
        catch (QueryException)
        {
            throw;
        }
        catch (Exception)
        {
            throw Invalid();
        }
    }

    private static QueryException Invalid() =>
        QueryException.BadRequest(
            QueryErrorCodes.QueryPaginationInvalid,
            "Pagination cursor is invalid or malformed.");
}
