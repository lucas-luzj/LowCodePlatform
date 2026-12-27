using System.Text.Json;
using LowCodePlatform.Definition.Contracts;

namespace LowCodePlatform.BusinessData.Application.Services;

internal sealed record RelationshipDefinitionParts(
    string RelationshipType,
    string SourceEntityCode,
    string TargetEntityCode,
    string? TargetFieldId,
    string Ownership,
    string DeletePolicy);

/// <summary>
/// Extracts the runtime-relevant parts of a stored relationship definition.
/// Many-to-many relationships never expose a <c>target_field_id</c> because they are
/// persisted in <c>business.record_relation</c> instead of a business record field.
/// </summary>
internal static class RelationshipDefinitionParser
{
    private const string ManyToMany = "many_to_many";
    private const string DefaultOwnership = "independent";
    private const string DefaultDeletePolicy = "restrict";

    public static RelationshipDefinitionParts? TryParse(StoredDefinitionRecord relationship)
    {
        ArgumentNullException.ThrowIfNull(relationship);

        var content = relationship.Document.Content;
        if (content.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        var relationshipType = GetString(content, "relationship_type");
        var sourceEntityCode = GetNestedString(content, "source", "entity_id");
        var targetEntityCode = GetNestedString(content, "target", "entity_id");
        if (string.IsNullOrWhiteSpace(relationshipType)
            || string.IsNullOrWhiteSpace(sourceEntityCode)
            || string.IsNullOrWhiteSpace(targetEntityCode))
        {
            return null;
        }

        var isManyToMany = string.Equals(relationshipType, ManyToMany, StringComparison.Ordinal);
        var targetFieldId = isManyToMany ? null : GetNestedString(content, "mapping", "target_field_id");
        var ownership = GetString(content, "ownership") ?? DefaultOwnership;
        var deletePolicy = GetNestedString(content, "lifecycle", "delete_policy") ?? DefaultDeletePolicy;

        return new RelationshipDefinitionParts(
            RelationshipType: relationshipType,
            SourceEntityCode: sourceEntityCode,
            TargetEntityCode: targetEntityCode,
            TargetFieldId: targetFieldId,
            Ownership: ownership,
            DeletePolicy: deletePolicy);
    }

    private static string? GetString(JsonElement element, string propertyName) =>
        element.TryGetProperty(propertyName, out var property) && property.ValueKind == JsonValueKind.String
            ? property.GetString()
            : null;

    private static string? GetNestedString(JsonElement element, string parentName, string propertyName) =>
        element.TryGetProperty(parentName, out var parent) && parent.ValueKind == JsonValueKind.Object
            ? GetString(parent, propertyName)
            : null;
}
