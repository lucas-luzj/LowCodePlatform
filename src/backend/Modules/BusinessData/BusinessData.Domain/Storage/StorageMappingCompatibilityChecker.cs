using LowCodePlatform.BusinessData.Contracts;

namespace LowCodePlatform.BusinessData.Domain.Storage;

/// <summary>
/// Compares two compiled Storage Mappings of the same entity and reports whether the newer
/// mapping stays compatible with data written under the older mapping.
/// </summary>
public static class StorageMappingCompatibilityChecker
{
    public static StorageMappingCompatibility Check(StorageMapping previous, StorageMapping next)
    {
        ArgumentNullException.ThrowIfNull(previous);
        ArgumentNullException.ThrowIfNull(next);

        var breakingChanges = new List<string>();

        CompareFields(previous.Fields, next.Fields, breakingChanges);
        CompareRelationships(previous.Relationships, next.Relationships, breakingChanges);

        return new StorageMappingCompatibility(
            Readable: breakingChanges.Count == 0,
            Writable: breakingChanges.Count == 0,
            BreakingChanges: breakingChanges);
    }

    private static void CompareFields(
        IReadOnlyDictionary<string, FieldStorageMapping> previous,
        IReadOnlyDictionary<string, FieldStorageMapping> next,
        List<string> breakingChanges)
    {
        foreach (var fieldId in previous.Keys.OrderBy(key => key, StringComparer.Ordinal))
        {
            var previousField = previous[fieldId];
            if (!next.TryGetValue(fieldId, out var nextField))
            {
                breakingChanges.Add($"field_removed:{fieldId}");
                continue;
            }

            if (!string.Equals(previousField.LogicalType, nextField.LogicalType, StringComparison.Ordinal))
            {
                breakingChanges.Add($"field_logical_type_changed:{fieldId}");
            }

            if (!string.Equals(previousField.ReferenceEntityId, nextField.ReferenceEntityId, StringComparison.Ordinal))
            {
                breakingChanges.Add($"field_reference_entity_changed:{fieldId}");
            }

            if (previousField.Strategy != nextField.Strategy)
            {
                breakingChanges.Add($"field_strategy_changed:{fieldId}");
            }

            if (previousField.Unique != nextField.Unique)
            {
                breakingChanges.Add($"field_unique_changed:{fieldId}");
            }

            if (previousField.Nullable && !nextField.Nullable)
            {
                breakingChanges.Add($"field_nullable_tightened:{fieldId}");
            }
        }

        foreach (var fieldId in next.Keys.OrderBy(key => key, StringComparer.Ordinal))
        {
            if (previous.ContainsKey(fieldId))
            {
                continue;
            }

            var added = next[fieldId];
            if (added.Required || !added.Nullable)
            {
                breakingChanges.Add($"field_added_required:{fieldId}");
            }
        }
    }

    private static void CompareRelationships(
        IReadOnlyList<RelationshipStorageMapping> previous,
        IReadOnlyList<RelationshipStorageMapping> next,
        List<string> breakingChanges)
    {
        var nextByCode = new Dictionary<string, RelationshipStorageMapping>(StringComparer.Ordinal);
        foreach (var relationship in next)
        {
            nextByCode[relationship.RelationshipCode] = relationship;
        }

        foreach (var previousRelationship in previous.OrderBy(item => item.RelationshipCode, StringComparer.Ordinal))
        {
            var code = previousRelationship.RelationshipCode;
            if (!nextByCode.TryGetValue(code, out var nextRelationship))
            {
                breakingChanges.Add($"relationship_removed:{code}");
                continue;
            }

            if (!string.Equals(previousRelationship.RelationshipType, nextRelationship.RelationshipType, StringComparison.Ordinal))
            {
                breakingChanges.Add($"relationship_type_changed:{code}");
            }

            if (previousRelationship.Strategy != nextRelationship.Strategy)
            {
                breakingChanges.Add($"relationship_strategy_changed:{code}");
            }

            if (!string.Equals(previousRelationship.TargetFieldId, nextRelationship.TargetFieldId, StringComparison.Ordinal))
            {
                breakingChanges.Add($"relationship_target_field_changed:{code}");
            }
        }
    }
}
