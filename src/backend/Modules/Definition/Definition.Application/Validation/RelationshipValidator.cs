using System.Text.Json;
using LowCodePlatform.Definition.Application.Abstractions;
using LowCodePlatform.Definition.Contracts;

namespace LowCodePlatform.Definition.Application.Validation;

/// <summary>
/// SV-008: relationship source/target entities must exist.
/// SV-009: relationship mapping fields must exist.
/// SV-010: relationship mapping reference fields must point to the expected entity.
/// SV-011: relationship cardinality and mapping direction must match.
/// SV-012: many-to-many relationships require an existing junction entity with mapping fields.
/// SV-014: relationship delete policies must be valid.
/// </summary>
public sealed class RelationshipValidator : IDefinitionValidator
{
    private const string ManyToMany = "many_to_many";

    private static readonly HashSet<string> KnownRelationshipTypes = new(StringComparer.Ordinal)
    {
        "one_to_one",
        "one_to_many",
        "many_to_one",
        ManyToMany
    };

    private static readonly HashSet<string> KnownDeletePolicies = new(StringComparer.Ordinal)
    {
        "restrict",
        "cascade",
        "set_null"
    };

    public string Name => "relationship";

    public Task<IReadOnlyList<Diagnostic>> ValidateAsync(
        DefinitionValidationContext context,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(context);
        cancellationToken.ThrowIfCancellationRequested();

        var diagnostics = new List<Diagnostic>();
        var entityLookup = DefinitionValidationHelpers.BuildEntityLookup(context);
        var relationships = DefinitionValidationHelpers.OfType(context, DefinitionContractConstants.TypeRelationship);

        foreach (var relationship in relationships)
        {
            if (!DefinitionValidationHelpers.TryGetContentObject(relationship, out var content))
            {
                continue;
            }

            var relationshipType = DefinitionValidationHelpers.GetStringOrNull(content, "relationship_type");
            var sourceEntityId = ReadNestedString(content, "source", "entity_id");
            var targetEntityId = ReadNestedString(content, "target", "entity_id");
            var isManyToMany = string.Equals(relationshipType, ManyToMany, StringComparison.Ordinal);
            var typeIsKnown = relationshipType is not null && KnownRelationshipTypes.Contains(relationshipType);

            ValidateEndpoints(relationship.DefinitionId, entityLookup, sourceEntityId, targetEntityId, diagnostics);

            var hasMapping = DefinitionValidationHelpers.TryGetObject(content, "mapping", out var mapping);

            if (typeIsKnown && !isManyToMany)
            {
                ValidateSingleReferenceMapping(
                    relationship.DefinitionId,
                    entityLookup,
                    mapping,
                    hasMapping,
                    sourceEntityId,
                    targetEntityId,
                    diagnostics);
            }

            if (typeIsKnown && isManyToMany)
            {
                ValidateManyToManyMapping(
                    relationship.DefinitionId,
                    entityLookup,
                    mapping,
                    hasMapping,
                    sourceEntityId,
                    targetEntityId,
                    diagnostics);
            }

            if (!typeIsKnown)
            {
                diagnostics.Add(DefinitionValidationHelpers.Error(
                    DiagnosticCode.RelationshipCardinalityInvalid,
                    relationship.DefinitionId,
                    "content.relationship_type",
                    $"Relationship type '{relationshipType}' is not a supported cardinality.",
                    relationship.DefinitionId));
            }

            ValidateDeletePolicy(relationship.DefinitionId, content, diagnostics);
        }

        return Task.FromResult<IReadOnlyList<Diagnostic>>(diagnostics);
    }

    private static void ValidateEndpoints(
        string relationshipDefinitionId,
        IReadOnlyDictionary<string, DefinitionDocument> entityLookup,
        string? sourceEntityId,
        string? targetEntityId,
        List<Diagnostic> diagnostics)
    {
        if (string.IsNullOrEmpty(sourceEntityId) || !entityLookup.ContainsKey(sourceEntityId))
        {
            diagnostics.Add(DefinitionValidationHelpers.Error(
                DiagnosticCode.RelationshipSourceEntityNotFound,
                relationshipDefinitionId,
                "content.source.entity_id",
                $"Relationship source entity '{sourceEntityId}' does not exist.",
                sourceEntityId));
        }

        if (string.IsNullOrEmpty(targetEntityId) || !entityLookup.ContainsKey(targetEntityId))
        {
            diagnostics.Add(DefinitionValidationHelpers.Error(
                DiagnosticCode.RelationshipTargetEntityNotFound,
                relationshipDefinitionId,
                "content.target.entity_id",
                $"Relationship target entity '{targetEntityId}' does not exist.",
                targetEntityId));
        }
    }

    private static void ValidateSingleReferenceMapping(
        string relationshipDefinitionId,
        IReadOnlyDictionary<string, DefinitionDocument> entityLookup,
        JsonElement mapping,
        bool hasMapping,
        string? sourceEntityId,
        string? targetEntityId,
        List<Diagnostic> diagnostics)
    {
        string? sourceKey = null;
        var hasSourceKey = false;
        if (hasMapping && DefinitionValidationHelpers.TryGetNonEmptyString(mapping, "source_key", out var key))
        {
            sourceKey = key;
            hasSourceKey = true;
        }

        string? targetFieldId = null;
        var hasTargetFieldId = false;
        if (hasMapping && DefinitionValidationHelpers.TryGetNonEmptyString(mapping, "target_field_id", out var fieldId))
        {
            targetFieldId = fieldId;
            hasTargetFieldId = true;
        }

        var usesJunctionShape = hasMapping
            && (mapping.TryGetProperty("junction_entity_id", out _)
                || mapping.TryGetProperty("source_field_id", out _));

        if (!hasMapping || !hasSourceKey || !hasTargetFieldId || usesJunctionShape)
        {
            diagnostics.Add(DefinitionValidationHelpers.Error(
                DiagnosticCode.RelationshipCardinalityInvalid,
                relationshipDefinitionId,
                "content.mapping",
                "Single-reference relationship mapping requires 'source_key' and 'target_field_id' in the target-references-source direction.",
                relationshipDefinitionId));
        }

        // SV-009: mapping fields exist.
        if (sourceKey is not null
            && sourceEntityId is not null
            && entityLookup.TryGetValue(sourceEntityId, out var sourceEntity)
            && !DefinitionValidationHelpers.EntityHasFieldOrSystemName(sourceEntity, sourceKey))
        {
            diagnostics.Add(DefinitionValidationHelpers.Error(
                DiagnosticCode.RelationshipMappingFieldNotFound,
                relationshipDefinitionId,
                "content.mapping.source_key",
                $"Mapping source key '{sourceKey}' does not exist on entity '{sourceEntityId}'.",
                sourceEntityId));
        }

        if (targetFieldId is not null
            && targetEntityId is not null
            && entityLookup.TryGetValue(targetEntityId, out var targetEntity))
        {
            if (DefinitionValidationHelpers.TryFindField(targetEntity, targetFieldId, out var targetField))
            {
                // SV-010: mapping reference field points to the source entity.
                if (!string.IsNullOrEmpty(sourceEntityId) && !IsReferenceTo(targetField, sourceEntityId))
                {
                    diagnostics.Add(DefinitionValidationHelpers.Error(
                        DiagnosticCode.RelationshipReferenceTargetMismatch,
                        relationshipDefinitionId,
                        "content.mapping.target_field_id",
                        $"Mapping field '{targetFieldId}' on entity '{targetEntityId}' must be a reference field targeting entity '{sourceEntityId}'.",
                        sourceEntityId));
                }
            }
            else
            {
                diagnostics.Add(DefinitionValidationHelpers.Error(
                    DiagnosticCode.RelationshipMappingFieldNotFound,
                    relationshipDefinitionId,
                    "content.mapping.target_field_id",
                    $"Mapping target field '{targetFieldId}' does not exist on entity '{targetEntityId}'.",
                    targetEntityId));
            }
        }
    }

    private static void ValidateManyToManyMapping(
        string relationshipDefinitionId,
        IReadOnlyDictionary<string, DefinitionDocument> entityLookup,
        JsonElement mapping,
        bool hasMapping,
        string? sourceEntityId,
        string? targetEntityId,
        List<Diagnostic> diagnostics)
    {
        string? junctionId = null;
        var hasJunctionId = false;
        if (hasMapping && DefinitionValidationHelpers.TryGetNonEmptyString(mapping, "junction_entity_id", out var id))
        {
            junctionId = id;
            hasJunctionId = true;
        }

        DefinitionDocument? junctionEntity = null;
        if (junctionId is not null)
        {
            entityLookup.TryGetValue(junctionId, out junctionEntity);
        }

        if (!hasJunctionId || junctionEntity is null)
        {
            diagnostics.Add(DefinitionValidationHelpers.Error(
                DiagnosticCode.RelationshipJunctionEntityRequired,
                relationshipDefinitionId,
                "content.mapping.junction_entity_id",
                $"Many-to-many relationship requires an existing junction entity '{junctionId}'.",
                junctionId));
        }

        ValidateJunctionReferenceField(
            relationshipDefinitionId,
            mapping,
            hasMapping,
            junctionEntity,
            "source_field_id",
            sourceEntityId,
            diagnostics);
        ValidateJunctionReferenceField(
            relationshipDefinitionId,
            mapping,
            hasMapping,
            junctionEntity,
            "target_field_id",
            targetEntityId,
            diagnostics);
    }

    private static void ValidateJunctionReferenceField(
        string relationshipDefinitionId,
        JsonElement mapping,
        bool hasMapping,
        DefinitionDocument? junctionEntity,
        string mappingPropertyName,
        string? expectedEntityId,
        List<Diagnostic> diagnostics)
    {
        string? junctionFieldId = null;
        if (hasMapping && DefinitionValidationHelpers.TryGetNonEmptyString(mapping, mappingPropertyName, out var fieldId))
        {
            junctionFieldId = fieldId;
        }

        if (junctionEntity is null)
        {
            // SV-012 already reported the missing junction entity.
            return;
        }

        if (junctionFieldId is null)
        {
            diagnostics.Add(DefinitionValidationHelpers.Error(
                DiagnosticCode.RelationshipJunctionEntityRequired,
                relationshipDefinitionId,
                $"content.mapping.{mappingPropertyName}",
                $"Many-to-many relationship requires mapping field '{mappingPropertyName}' on junction entity '{junctionEntity.DefinitionId}'.",
                junctionEntity.DefinitionId));
            return;
        }

        if (!DefinitionValidationHelpers.TryFindField(junctionEntity, junctionFieldId, out var junctionField))
        {
            diagnostics.Add(DefinitionValidationHelpers.Error(
                DiagnosticCode.RelationshipJunctionEntityRequired,
                relationshipDefinitionId,
                $"content.mapping.{mappingPropertyName}",
                $"Junction entity '{junctionEntity.DefinitionId}' does not contain field '{junctionFieldId}'.",
                junctionEntity.DefinitionId));
            return;
        }

        // SV-010: junction reference fields point to the expected relationship endpoints.
        if (!string.IsNullOrEmpty(expectedEntityId) && !IsReferenceTo(junctionField, expectedEntityId))
        {
            diagnostics.Add(DefinitionValidationHelpers.Error(
                DiagnosticCode.RelationshipReferenceTargetMismatch,
                relationshipDefinitionId,
                $"content.mapping.{mappingPropertyName}",
                $"Junction field '{junctionFieldId}' on entity '{junctionEntity.DefinitionId}' must be a reference field targeting entity '{expectedEntityId}'.",
                expectedEntityId));
        }
    }

    private static void ValidateDeletePolicy(
        string relationshipDefinitionId,
        JsonElement content,
        List<Diagnostic> diagnostics)
    {
        if (!DefinitionValidationHelpers.TryGetObject(content, "lifecycle", out var lifecycle))
        {
            return;
        }

        var deletePolicy = DefinitionValidationHelpers.GetStringOrNull(lifecycle, "delete_policy");
        var ownership = DefinitionValidationHelpers.GetStringOrNull(content, "ownership");

        if (string.IsNullOrEmpty(deletePolicy) || !KnownDeletePolicies.Contains(deletePolicy))
        {
            diagnostics.Add(DefinitionValidationHelpers.Error(
                DiagnosticCode.RelationshipDeletePolicyInvalid,
                relationshipDefinitionId,
                "content.lifecycle.delete_policy",
                $"Delete policy '{deletePolicy}' is not valid.",
                relationshipDefinitionId));
            return;
        }

        if (string.Equals(ownership, "aggregate_child", StringComparison.Ordinal)
            && string.Equals(deletePolicy, "set_null", StringComparison.Ordinal))
        {
            diagnostics.Add(DefinitionValidationHelpers.Error(
                DiagnosticCode.RelationshipDeletePolicyInvalid,
                relationshipDefinitionId,
                "content.lifecycle.delete_policy",
                "Aggregate child relationships must use 'cascade' or 'restrict'; 'set_null' is not allowed.",
                relationshipDefinitionId));
        }
    }

    private static string? ReadNestedString(JsonElement parent, string objectName, string propertyName)
    {
        return DefinitionValidationHelpers.TryGetObject(parent, objectName, out var nested)
            ? DefinitionValidationHelpers.GetStringOrNull(nested, propertyName)
            : null;
    }

    private static bool IsReferenceTo(JsonElement field, string expectedEntityId)
    {
        var typeId = DefinitionValidationHelpers.GetStringOrNull(field, "type");
        if (!string.Equals(typeId, "reference", StringComparison.Ordinal))
        {
            return false;
        }

        if (!DefinitionValidationHelpers.TryGetObject(field, "type_config", out var typeConfig))
        {
            return false;
        }

        var targetEntityId = DefinitionValidationHelpers.GetStringOrNull(typeConfig, "target_entity_id");
        return string.Equals(targetEntityId, expectedEntityId, StringComparison.Ordinal);
    }
}
