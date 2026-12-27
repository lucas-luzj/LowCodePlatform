using System.Text.Json;
using LowCodePlatform.Definition.Contracts;

namespace LowCodePlatform.BusinessData.Domain.Validation;

/// <summary>
/// Read-only view of a single business field declared in an entity definition's <c>content.fields</c>.
/// </summary>
public sealed record EntityFieldSchema(
    string FieldId,
    string LogicalType,
    bool Required,
    bool Readonly,
    bool Unique,
    bool HasDefault,
    JsonElement DefaultValue,
    JsonElement? TypeConfig,
    JsonElement? Constraints,
    bool Nullable);

public static class EntityFieldSchemaReader
{
    public static IReadOnlyList<EntityFieldSchema> Read(StoredDefinitionRecord entityDefinition)
    {
        ArgumentNullException.ThrowIfNull(entityDefinition);

        var content = entityDefinition.Document.Content;
        if (content.ValueKind != JsonValueKind.Object
            || !content.TryGetProperty("fields", out var fieldsElement)
            || fieldsElement.ValueKind != JsonValueKind.Array)
        {
            return [];
        }

        var fields = new List<EntityFieldSchema>();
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

            var required = GetBool(fieldElement, "required") ?? false;
            var readonlyField = GetBool(fieldElement, "readonly") ?? false;
            var unique = GetBool(fieldElement, "unique") ?? false;

            JsonElement? typeConfig = fieldElement.TryGetProperty("type_config", out var typeConfigElement)
                && typeConfigElement.ValueKind == JsonValueKind.Object
                ? typeConfigElement.Clone()
                : null;

            JsonElement? constraints = fieldElement.TryGetProperty("constraints", out var constraintsElement)
                && constraintsElement.ValueKind == JsonValueKind.Object
                ? constraintsElement.Clone()
                : null;

            var hasDefault = false;
            JsonElement defaultValue = default;
            if (fieldElement.TryGetProperty("default", out var defaultElement)
                && defaultElement.ValueKind != JsonValueKind.Null
                && defaultElement.ValueKind != JsonValueKind.Undefined)
            {
                hasDefault = true;
                defaultValue = defaultElement.Clone();
            }

            var nullable = !required;
            if (constraints is { } constraintObject
                && constraintObject.TryGetProperty("nullable", out var nullableElement)
                && nullableElement.ValueKind is JsonValueKind.True or JsonValueKind.False)
            {
                nullable = nullableElement.ValueKind == JsonValueKind.True;
            }

            fields.Add(new EntityFieldSchema(
                FieldId: fieldId,
                LogicalType: logicalType,
                Required: required,
                Readonly: readonlyField,
                Unique: unique,
                HasDefault: hasDefault,
                DefaultValue: defaultValue,
                TypeConfig: typeConfig,
                Constraints: constraints,
                Nullable: nullable));
        }

        return fields;
    }

    private static string? GetString(JsonElement element, string name) =>
        element.TryGetProperty(name, out var property) && property.ValueKind == JsonValueKind.String
            ? property.GetString()
            : null;

    private static bool? GetBool(JsonElement element, string name) =>
        element.TryGetProperty(name, out var property) && property.ValueKind is JsonValueKind.True or JsonValueKind.False
            ? property.ValueKind == JsonValueKind.True
            : null;
}
