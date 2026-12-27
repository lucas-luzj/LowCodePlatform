using System.Text.Json;
using LowCodePlatform.Definition.Application.Abstractions;
using LowCodePlatform.Definition.Contracts;

namespace LowCodePlatform.Definition.Application.Validation;

internal static class DefinitionValidationHelpers
{
    public static Diagnostic Error(
        string code,
        string? definitionId,
        string? path,
        string message,
        string? relatedDefinitionId = null) =>
        new(code, DiagnosticSeverity.Error, definitionId, path, message, relatedDefinitionId);

    public static IReadOnlyList<DefinitionDocument> OfType(
        DefinitionValidationContext context,
        string definitionType) =>
        context.Definitions
            .Where(definition => string.Equals(definition.DefinitionType, definitionType, StringComparison.Ordinal))
            .ToList();

    public static Dictionary<string, DefinitionDocument> BuildEntityLookup(DefinitionValidationContext context)
    {
        var lookup = new Dictionary<string, DefinitionDocument>(StringComparer.Ordinal);
        foreach (var definition in OfType(context, DefinitionContractConstants.TypeEntity))
        {
            if (!string.IsNullOrEmpty(definition.DefinitionId))
            {
                lookup.TryAdd(definition.DefinitionId, definition);
            }
        }

        return lookup;
    }

    public static bool TryGetContentObject(DefinitionDocument definition, out JsonElement content)
    {
        if (definition.Content.ValueKind == JsonValueKind.Object)
        {
            content = definition.Content;
            return true;
        }

        content = default;
        return false;
    }

    public static bool TryGetObject(JsonElement parent, string propertyName, out JsonElement value)
    {
        if (parent.ValueKind == JsonValueKind.Object
            && parent.TryGetProperty(propertyName, out value)
            && value.ValueKind == JsonValueKind.Object)
        {
            return true;
        }

        value = default;
        return false;
    }

    public static bool TryGetNonEmptyString(JsonElement parent, string propertyName, out string value)
    {
        if (parent.ValueKind == JsonValueKind.Object
            && parent.TryGetProperty(propertyName, out var element)
            && element.ValueKind == JsonValueKind.String)
        {
            var text = element.GetString();
            if (!string.IsNullOrEmpty(text))
            {
                value = text;
                return true;
            }
        }

        value = string.Empty;
        return false;
    }

    public static string? GetStringOrNull(JsonElement parent, string propertyName) =>
        parent.ValueKind == JsonValueKind.Object
        && parent.TryGetProperty(propertyName, out var element)
        && element.ValueKind == JsonValueKind.String
            ? element.GetString()
            : null;

    public static IReadOnlyList<(int Index, JsonElement Field)> GetFields(DefinitionDocument entity)
    {
        var result = new List<(int Index, JsonElement Field)>();
        if (!TryGetContentObject(entity, out var content)
            || !content.TryGetProperty("fields", out var fields)
            || fields.ValueKind != JsonValueKind.Array)
        {
            return result;
        }

        var index = 0;
        foreach (var field in fields.EnumerateArray())
        {
            if (field.ValueKind == JsonValueKind.Object)
            {
                result.Add((index, field));
            }

            index++;
        }

        return result;
    }

    public static bool TryFindField(DefinitionDocument entity, string fieldId, out JsonElement field)
    {
        foreach (var (_, candidate) in GetFields(entity))
        {
            if (TryGetNonEmptyString(candidate, "field_id", out var candidateId)
                && string.Equals(candidateId, fieldId, StringComparison.Ordinal))
            {
                field = candidate;
                return true;
            }
        }

        field = default;
        return false;
    }

    public static bool EntityHasFieldOrSystemName(DefinitionDocument entity, string name) =>
        DefinitionContractConstants.SystemFieldNames.Contains(name) || TryFindField(entity, name, out _);
}
