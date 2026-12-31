using System.Text.Json;
using LowCodePlatform.BusinessData.Application.Abstractions;
using LowCodePlatform.Query.Application.Abstractions;
using LowCodePlatform.Query.Contracts;

namespace LowCodePlatform.Query.Application.Validation;

/// <summary>
/// Builds the queryable field catalog for a resolved entity definition: declared business
/// fields, the allowed system field whitelist, and a synthetic currency dimension
/// (<c>&lt;money_field_id&gt;_currency</c>) for every money field.
/// </summary>
internal static class QueryFieldCatalog
{
    public const string CurrencyDimensionSuffix = "_currency";
    public const string CurrencyFieldId = "currency";
    public const string MoneyLogicalType = "money";

    private static readonly IReadOnlyDictionary<string, string> SystemFieldLogicalTypes =
        new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["id"] = "uuid",
            ["created_by"] = "uuid",
            ["created_at"] = "datetime",
            ["modified_by"] = "uuid",
            ["modified_at"] = "datetime",
            ["owner_user_id"] = "uuid",
            ["owner_department_id"] = "uuid",
            ["version"] = "integer"
        };

    public static IReadOnlyDictionary<string, QueryFieldMetadata> Build(ResolvedEntityDefinition entity)
    {
        ArgumentNullException.ThrowIfNull(entity);

        var fields = new Dictionary<string, QueryFieldMetadata>(StringComparer.Ordinal);

        foreach (var systemField in QueryContractConstants.AllowedSystemFields)
        {
            var logicalType = SystemFieldLogicalTypes.TryGetValue(systemField, out var type) ? type : "string";
            fields[systemField] = new QueryFieldMetadata(systemField, logicalType, IsSystemField: true);
        }

        var content = entity.EntityRecord.Document.Content;
        if (content.ValueKind == JsonValueKind.Object
            && content.TryGetProperty("fields", out var fieldsElement)
            && fieldsElement.ValueKind == JsonValueKind.Array)
        {
            foreach (var fieldElement in fieldsElement.EnumerateArray())
            {
                if (fieldElement.ValueKind != JsonValueKind.Object)
                {
                    continue;
                }

                var fieldId = GetString(fieldElement, "field_id");
                var logicalType = GetString(fieldElement, "type");
                if (string.IsNullOrWhiteSpace(fieldId) || string.IsNullOrWhiteSpace(logicalType))
                {
                    continue;
                }

                string? targetEntityCode = null;
                int? precision = null;
                int? scale = null;
                if (fieldElement.TryGetProperty("type_config", out var typeConfig)
                    && typeConfig.ValueKind == JsonValueKind.Object)
                {
                    targetEntityCode = GetString(typeConfig, "target_entity_id");
                    precision = GetInt(typeConfig, "precision");
                    scale = GetInt(typeConfig, "scale");
                }

                fields[fieldId] = new QueryFieldMetadata(
                    fieldId,
                    logicalType,
                    IsSystemField: false,
                    TargetEntityCode: targetEntityCode,
                    Precision: precision,
                    Scale: scale,
                    IsDerived: IsDerivedField(fieldElement, logicalType));
            }
        }

        // Every money field exposes a synthetic currency dimension (<field_id>_currency)
        // so aggregation can group by currency or lock a single currency in filters.
        var moneyFields = fields
            .Where(pair => !pair.Value.IsSystemField
                && !pair.Value.IsDerived
                && string.Equals(pair.Value.LogicalType, MoneyLogicalType, StringComparison.Ordinal))
            .Select(pair => pair.Key)
            .ToArray();

        foreach (var moneyField in moneyFields)
        {
            var currencyFieldId = moneyField + CurrencyDimensionSuffix;
            if (!fields.ContainsKey(currencyFieldId))
            {
                fields[currencyFieldId] = new QueryFieldMetadata(currencyFieldId, "string", IsSystemField: false);
            }
        }

        return fields;
    }

    private static bool IsDerivedField(JsonElement fieldElement, string logicalType)
    {
        if (logicalType is "computed" or "formula" or "derived")
        {
            return true;
        }

        if (HasDerivedMarker(fieldElement))
        {
            return true;
        }

        if (fieldElement.TryGetProperty("type_config", out var typeConfig)
            && typeConfig.ValueKind == JsonValueKind.Object
            && HasDerivedMarker(typeConfig))
        {
            return true;
        }

        if (fieldElement.TryGetProperty("extensions", out var extensions)
            && extensions.ValueKind == JsonValueKind.Object
            && HasDerivedMarker(extensions))
        {
            return true;
        }

        return false;
    }

    private static bool HasDerivedMarker(JsonElement container)
    {
        if (container.ValueKind != JsonValueKind.Object)
        {
            return false;
        }

        if (container.TryGetProperty("is_computed", out var isComputed)
            && isComputed.ValueKind == JsonValueKind.True)
        {
            return true;
        }

        if (container.TryGetProperty("computed", out var computed)
            && computed.ValueKind is JsonValueKind.Object or JsonValueKind.True)
        {
            return true;
        }

        foreach (var key in new[] { "formula", "expression", "derived_from" })
        {
            if (container.TryGetProperty(key, out var marker)
                && marker.ValueKind is JsonValueKind.Object or JsonValueKind.Array or JsonValueKind.String
                && !(marker.ValueKind == JsonValueKind.String && string.IsNullOrWhiteSpace(marker.GetString())))
            {
                return true;
            }
        }

        return false;
    }

    private static string? GetString(JsonElement element, string propertyName) =>
        element.TryGetProperty(propertyName, out var property) && property.ValueKind == JsonValueKind.String
            ? property.GetString()
            : null;

    private static int? GetInt(JsonElement element, string propertyName) =>
        element.TryGetProperty(propertyName, out var property)
        && property.ValueKind == JsonValueKind.Number
        && property.TryGetInt32(out var value)
            ? value
            : null;
}
