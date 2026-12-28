using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using LowCodePlatform.Query.Application.Abstractions;
using LowCodePlatform.Query.Contracts;

namespace LowCodePlatform.Query.Application.Compilation;

/// <summary>
/// HMAC-SHA256 signed, context-bound pagination cursor codec.
/// <para>
/// Wire format: <c>base64url(payloadJson) + "." + base64url(HMACSHA256(key, payloadJson))</c>.
/// The payload binds the cursor to the normalized query context hash (<c>b</c>), the sort keys
/// (<c>s</c>), the sort values (<c>x</c>), the issue time (<c>i</c>) and the expiry (<c>e</c>).
/// Any byte modification, wrong key, wrong query/entity/definition version/principal/active
/// department, or expired token is rejected with <c>QUERY_PAGINATION_INVALID</c>.
/// </para>
/// </summary>
public sealed class HmacQueryCursorProtector : IQueryCursorProtector
{
    public const int MinimumKeyBytes = 32;
    public const int MaxCursorLength = 2048;
    public const int MaxCursorValueLength = 1024;
    public const int MaxSortKeys = QueryContractConstants.MaxSortFields + 1; // explicit sorts + id tie-breaker
    public const int MaxJsonDepth = 16;

    public static readonly TimeSpan DefaultLifetime = TimeSpan.FromMinutes(15);

    private const int ProtocolVersion = 1;
    private const long ClockSkewSeconds = 300;

    private readonly byte[] _key;
    private readonly TimeSpan _lifetime;
    private readonly TimeProvider _timeProvider;

    public HmacQueryCursorProtector(byte[] key, TimeSpan? lifetime = null, TimeProvider? timeProvider = null)
    {
        ArgumentNullException.ThrowIfNull(key);
        if (key.Length < MinimumKeyBytes)
        {
            throw new ArgumentException(
                $"Cursor signing key must be at least {MinimumKeyBytes} bytes.",
                nameof(key));
        }

        if (lifetime is { } configured && (configured <= TimeSpan.Zero || configured > TimeSpan.FromHours(24)))
        {
            throw new ArgumentOutOfRangeException(nameof(lifetime), "Cursor lifetime must be between 1 second and 24 hours.");
        }

        _key = key.ToArray();
        _lifetime = lifetime ?? DefaultLifetime;
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    public string Encode(QueryCursorPayload payload)
    {
        ArgumentNullException.ThrowIfNull(payload);
        ArgumentException.ThrowIfNullOrWhiteSpace(payload.Binding);
        ArgumentNullException.ThrowIfNull(payload.SortKeys);
        ArgumentNullException.ThrowIfNull(payload.Values);
        if (payload.SortKeys.Count != payload.Values.Count
            || payload.SortKeys.Count == 0
            || payload.SortKeys.Count > MaxSortKeys)
        {
            throw new ArgumentException("Cursor sort keys and values are invalid.", nameof(payload));
        }

        var issuedAt = _timeProvider.GetUtcNow().ToUnixTimeSeconds();
        var expiresAt = issuedAt + (long)_lifetime.TotalSeconds;

        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream))
        {
            writer.WriteStartObject();
            writer.WriteNumber("v", ProtocolVersion);
            writer.WriteString("b", payload.Binding);
            writer.WriteStartArray("s");
            foreach (var sortKey in payload.SortKeys)
            {
                writer.WriteStringValue(sortKey);
            }

            writer.WriteEndArray();
            writer.WriteStartArray("x");
            foreach (var value in payload.Values)
            {
                if (value is null)
                {
                    writer.WriteNullValue();
                }
                else
                {
                    if (value.Length > MaxCursorValueLength)
                    {
                        throw new ArgumentException("Cursor value exceeds the maximum allowed length.", nameof(payload));
                    }

                    writer.WriteStringValue(value);
                }
            }

            writer.WriteEndArray();
            writer.WriteNumber("i", issuedAt);
            writer.WriteNumber("e", expiresAt);
            writer.WriteEndObject();
        }

        var payloadBytes = stream.ToArray();
        var payloadToken = Base64UrlEncode(payloadBytes);
        var signature = HMACSHA256.HashData(_key, payloadBytes);
        return payloadToken + "." + Base64UrlEncode(signature);
    }

    public QueryCursorPayload Decode(string cursor)
    {
        if (string.IsNullOrEmpty(cursor) || cursor.Length > MaxCursorLength)
        {
            throw Invalid();
        }

        var separator = cursor.IndexOf('.');
        if (separator <= 0 || separator != cursor.LastIndexOf('.') || separator == cursor.Length - 1)
        {
            throw Invalid();
        }

        byte[] payloadBytes;
        byte[] signatureBytes;
        try
        {
            payloadBytes = Base64UrlDecode(cursor[..separator]);
            signatureBytes = Base64UrlDecode(cursor[(separator + 1)..]);
        }
        catch (FormatException)
        {
            throw Invalid();
        }

        if (signatureBytes.Length != HMACSHA256.HashSizeInBytes)
        {
            throw Invalid();
        }

        var expectedSignature = HMACSHA256.HashData(_key, payloadBytes);
        if (!CryptographicOperations.FixedTimeEquals(expectedSignature, signatureBytes))
        {
            throw Invalid();
        }

        try
        {
            using var document = JsonDocument.Parse(payloadBytes, new JsonDocumentOptions { MaxDepth = MaxJsonDepth });
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object
                || !root.TryGetProperty("v", out var versionElement)
                || versionElement.ValueKind != JsonValueKind.Number
                || !versionElement.TryGetInt32(out var version)
                || version != ProtocolVersion
                || !root.TryGetProperty("b", out var bindingElement)
                || bindingElement.ValueKind != JsonValueKind.String
                || !root.TryGetProperty("s", out var sortKeysElement)
                || sortKeysElement.ValueKind != JsonValueKind.Array
                || !root.TryGetProperty("x", out var valuesElement)
                || valuesElement.ValueKind != JsonValueKind.Array
                || !root.TryGetProperty("i", out var issuedElement)
                || !issuedElement.TryGetInt64(out var issuedAt)
                || !root.TryGetProperty("e", out var expiresElement)
                || !expiresElement.TryGetInt64(out var expiresAt))
            {
                throw Invalid();
            }

            var binding = bindingElement.GetString();
            if (string.IsNullOrWhiteSpace(binding) || binding.Length > 256)
            {
                throw Invalid();
            }

            var sortKeys = ReadStringArray(sortKeysElement, allowNulls: false, out _)!
                .Select(static key => key!)
                .ToList();
            var values = ReadStringArray(valuesElement, allowNulls: true, out _);
            if (sortKeys.Count == 0 || sortKeys.Count > MaxSortKeys || sortKeys.Count != values.Count)
            {
                throw Invalid();
            }

            var now = _timeProvider.GetUtcNow().ToUnixTimeSeconds();
            if (expiresAt <= now)
            {
                throw Invalid("Pagination cursor has expired.");
            }

            if (expiresAt <= issuedAt || issuedAt > now + ClockSkewSeconds)
            {
                throw Invalid();
            }

            return new QueryCursorPayload(sortKeys, values, binding, issuedAt, expiresAt);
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

    private static List<string?> ReadStringArray(JsonElement element, bool allowNulls, out List<bool> nullFlags)
    {
        nullFlags = [];
        var result = new List<string?>();
        foreach (var item in element.EnumerateArray())
        {
            if (item.ValueKind == JsonValueKind.Null && allowNulls)
            {
                result.Add(null);
                nullFlags.Add(true);
                continue;
            }

            if (item.ValueKind != JsonValueKind.String)
            {
                throw Invalid();
            }

            var text = item.GetString();
            if (text is not null && text.Length > MaxCursorValueLength)
            {
                throw Invalid();
            }

            result.Add(text);
            nullFlags.Add(false);
        }

        return result;
    }

    private static string Base64UrlEncode(byte[] bytes) =>
        Convert.ToBase64String(bytes)
            .TrimEnd('=')
            .Replace('+', '-')
            .Replace('/', '_');

    private static byte[] Base64UrlDecode(string value)
    {
        var normalized = value.Replace('-', '+').Replace('_', '/');
        var padding = (4 - (normalized.Length % 4)) % 4;
        if (padding > 0)
        {
            normalized += new string('=', padding);
        }

        return Convert.FromBase64String(normalized);
    }

    private static QueryException Invalid(string? message = null) =>
        QueryException.BadRequest(
            QueryErrorCodes.QueryPaginationInvalid,
            message ?? "Pagination cursor is invalid or malformed.");
}

/// <summary>
/// Computes the deterministic query-context binding hash embedded in a cursor. The binding
/// covers application/entity/definition version, effective sort, canonical filter, projection,
/// relationship tree, principal id and active department id.
/// </summary>
public static class QueryCursorBinding
{
    public static string Compute(ValidatedQueryPlan plan)
    {
        ArgumentNullException.ThrowIfNull(plan);

        var builder = new StringBuilder(256);
        builder.Append("bqm-cursor/1\n");
        builder.Append("app=").Append(plan.ApplicationCode).Append('\n');
        builder.Append("entity=").Append(plan.EntityCode).Append('\n');
        builder.Append("defver=").Append(plan.EntityDefinitionVersion).Append('\n');
        builder.Append("principal=").Append(plan.Principal?.PrincipalId.ToString("D")).Append('\n');
        builder.Append("dept=").Append(plan.Principal?.ActiveDepartmentId?.ToString("D") ?? "-").Append('\n');

        builder.Append("sort=");
        foreach (var sort in BuildEffectiveSort(plan))
        {
            builder.Append(sort.FieldId).Append(':').Append(sort.Direction).Append(';');
        }

        builder.Append('\n');
        builder.Append("projection=");
        foreach (var item in plan.Projection)
        {
            if (item is null)
            {
                continue;
            }

            builder.Append(item.FieldId).Append(':').Append(item.Alias ?? string.Empty).Append(';');
        }

        builder.Append('\n');
        builder.Append("filter=");
        WriteFilter(builder, plan.Filter);
        builder.Append('\n');
        builder.Append("relationships=");
        WriteRelationships(builder, plan.Relationships);

        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(builder.ToString()));
        return Convert.ToHexStringLower(hash);
    }

    private static IReadOnlyList<SortSpec> BuildEffectiveSort(ValidatedQueryPlan plan)
    {
        var sort = plan.Sort.Where(static item => item is not null).ToList();
        if (sort.Count == 0)
        {
            sort.Add(new SortSpec("modified_at", "desc"));
        }

        if (!sort.Any(static item => string.Equals(item.FieldId, "id", StringComparison.Ordinal)))
        {
            sort.Add(new SortSpec("id", "asc"));
        }

        return sort;
    }

    private static void WriteFilter(StringBuilder builder, FilterNode? node)
    {
        switch (node)
        {
            case null:
                builder.Append("null");
                break;

            case FilterGroupNode group:
                builder.Append("{\"op\":").Append(JsonSerializer.Serialize(group.Operator)).Append(",\"conditions\":[");
                for (var index = 0; index < group.Conditions.Count; index++)
                {
                    if (index > 0)
                    {
                        builder.Append(',');
                    }

                    WriteFilter(builder, group.Conditions[index]);
                }

                builder.Append("]}");
                break;

            case FilterConditionNode condition:
                builder.Append("{\"field\":").Append(JsonSerializer.Serialize(condition.FieldId))
                    .Append(",\"operator\":").Append(JsonSerializer.Serialize(condition.Operator))
                    .Append(",\"value\":");
                WriteJson(builder, condition.Value);
                builder.Append(",\"values\":");
                if (condition.Values is null)
                {
                    builder.Append("null");
                }
                else
                {
                    builder.Append('[');
                    for (var index = 0; index < condition.Values.Count; index++)
                    {
                        if (index > 0)
                        {
                            builder.Append(',');
                        }

                        WriteJson(builder, condition.Values[index]);
                    }

                    builder.Append(']');
                }

                builder.Append('}');
                break;

            default:
                builder.Append("{}");
                break;
        }
    }

    private static void WriteRelationships(StringBuilder builder, IReadOnlyList<QueryRelationshipPlan> relationships)
    {
        builder.Append('[');
        for (var index = 0; index < relationships.Count; index++)
        {
            if (index > 0)
            {
                builder.Append(',');
            }

            var relationship = relationships[index];
            builder.Append('{');
            builder.Append("\"alias\":").Append(JsonSerializer.Serialize(relationship.Alias));
            builder.Append(",\"code\":").Append(JsonSerializer.Serialize(relationship.RelationshipCode));
            builder.Append(",\"mode\":").Append(JsonSerializer.Serialize(relationship.Mode));
            builder.Append(",\"projection\":[");
            for (var projectionIndex = 0; projectionIndex < relationship.Projection.Count; projectionIndex++)
            {
                if (projectionIndex > 0)
                {
                    builder.Append(',');
                }

                var item = relationship.Projection[projectionIndex];
                builder.Append(JsonSerializer.Serialize(item.FieldId)).Append(':').Append(JsonSerializer.Serialize(item.Alias ?? string.Empty));
            }

            builder.Append("],\"filter\":");
            WriteFilter(builder, relationship.Filter);
            builder.Append(",\"children\":");
            WriteRelationships(builder, relationship.Children);
            builder.Append('}');
        }

        builder.Append(']');
    }

    private static void WriteJson(StringBuilder builder, JsonElement? element)
    {
        if (element is null || element.Value.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null)
        {
            builder.Append("null");
            return;
        }

        var value = element.Value;
        switch (value.ValueKind)
        {
            case JsonValueKind.Object:
                builder.Append('{');
                var first = true;
                foreach (var property in value.EnumerateObject().OrderBy(static property => property.Name, StringComparer.Ordinal))
                {
                    if (!first)
                    {
                        builder.Append(',');
                    }

                    first = false;
                    builder.Append(JsonSerializer.Serialize(property.Name)).Append(':');
                    WriteJson(builder, property.Value);
                }

                builder.Append('}');
                break;

            case JsonValueKind.Array:
                builder.Append('[');
                var firstItem = true;
                foreach (var item in value.EnumerateArray())
                {
                    if (!firstItem)
                    {
                        builder.Append(',');
                    }

                    firstItem = false;
                    WriteJson(builder, item);
                }

                builder.Append(']');
                break;

            case JsonValueKind.String:
                builder.Append(JsonSerializer.Serialize(value.GetString()));
                break;

            default:
                builder.Append(value.GetRawText());
                break;
        }
    }
}
