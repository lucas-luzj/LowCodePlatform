using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using LowCodePlatform.BusinessData.Application.Abstractions;
using LowCodePlatform.BusinessData.Contracts;
using LowCodePlatform.BusinessData.Domain.Storage;
using LowCodePlatform.Definition.Contracts;
using LowCodePlatform.Definition.Domain.FieldTypes;

namespace LowCodePlatform.BusinessData.Application.Mapping;

/// <summary>
/// Pure, deterministic Storage Mapping compiler. It never touches the database or network:
/// the same context (entity definition, relationships, field type registry and compiler version)
/// always produces the same mapping content and <c>mapping_hash</c>.
/// </summary>
public sealed class StorageMappingCompiler : IStorageMappingCompiler
{
    private const string JsonbStrategy = "jsonb";
    private const string IndexedProjectionStrategy = "indexed_projection";
    private const string DefaultDeletePolicy = "restrict";
    private const string DefaultOwnership = "independent";
    private const string BtreeIndexType = "btree";
    private const string EntityIndexScope = "entity";
    private const int MaxIndexKeyLength = 150;

    private static readonly Regex IdentifierRegex = new(@"\A[a-z][a-z0-9_]{0,149}\z", RegexOptions.CultureInvariant);

    private static readonly HashSet<string> AllowedRelationshipTypes = new(StringComparer.Ordinal)
    {
        "one_to_one",
        "one_to_many",
        "many_to_one",
        "many_to_many"
    };

    private static readonly HashSet<string> AllowedOwnerships = new(StringComparer.Ordinal)
    {
        "independent",
        "aggregate_child"
    };

    private static readonly HashSet<string> AllowedDeletePolicies = new(StringComparer.Ordinal)
    {
        "restrict",
        "cascade",
        "set_null",
        "soft_delete"
    };

    public StorageMappingCompilationResult Compile(StorageMappingCompilationContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        var diagnostics = new List<Diagnostic>();
        var entityDefinition = context.EntityDefinition;
        if (entityDefinition is null)
        {
            throw new ArgumentException("EntityDefinition is required.", nameof(context));
        }

        var entityCode = entityDefinition.DefinitionId;
        if (string.IsNullOrWhiteSpace(entityCode) || !IdentifierRegex.IsMatch(entityCode))
        {
            diagnostics.Add(Error(
                BusinessDataErrorCodes.StorageMappingInvalid,
                entityCode,
                "definition_id",
                $"Entity definition_id '{entityCode}' must match ^[a-z][a-z0-9_]{{0,149}}$."));
            return Failed(diagnostics);
        }

        if (string.IsNullOrWhiteSpace(context.CompilerVersion) || context.CompilerVersion.Length > 50)
        {
            diagnostics.Add(Error(
                BusinessDataErrorCodes.StorageMappingInvalid,
                entityCode,
                "compiler_version",
                "Compiler version must be a non-empty string of at most 50 characters."));
            return Failed(diagnostics);
        }

        var content = entityDefinition.Document.Content;
        if (content.ValueKind != JsonValueKind.Object)
        {
            diagnostics.Add(Error(
                BusinessDataErrorCodes.StorageMappingInvalid,
                entityCode,
                "content",
                "Entity content must be a JSON object."));
            return Failed(diagnostics);
        }

        ValidateEntityStorageSection(content, entityCode, diagnostics);

        if (!content.TryGetProperty("fields", out var fieldsElement) || fieldsElement.ValueKind != JsonValueKind.Array)
        {
            diagnostics.Add(Error(
                BusinessDataErrorCodes.StorageMappingInvalid,
                entityCode,
                "content.fields",
                "Entity content.fields must be a JSON array."));
            return Failed(diagnostics);
        }

        var fields = new SortedDictionary<string, FieldStorageMapping>(StringComparer.Ordinal);
        var indexes = new List<StorageIndexDefinition>();
        var indexKeys = new HashSet<string>(StringComparer.Ordinal);

        var fieldIndex = 0;
        foreach (var fieldElement in fieldsElement.EnumerateArray())
        {
            var path = $"content.fields[{fieldIndex}]";
            fieldIndex++;
            CompileField(
                fieldElement,
                path,
                entityCode,
                context.FieldTypes,
                fields,
                indexes,
                indexKeys,
                diagnostics);
        }

        ValidateIndexBudget(indexes, entityCode, diagnostics);

        var relationships = CompileRelationships(context.Relationships, entityCode, diagnostics);

        if (diagnostics.Any(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error))
        {
            return Failed(diagnostics);
        }

        var mapping = new StorageMapping(
            MappingId: context.MappingId,
            MappingVersion: context.MappingVersion,
            ApplicationId: context.ApplicationDbId,
            EntityId: context.EntityDbId,
            EntityCode: entityCode,
            DefinitionVersion: entityDefinition.Version,
            MappingSchemaVersion: BusinessDataContractConstants.MappingSchemaVersion,
            CompilerVersion: context.CompilerVersion,
            StorageModel: BusinessDataContractConstants.StorageModelSharedRecordTable,
            RecordTableId: BusinessDataContractConstants.RecordTableId,
            Status: StorageMappingStatus.Active,
            Fields: fields,
            Relationships: relationships,
            Indexes: indexes,
            Compatibility: new StorageMappingCompatibility(true, true, []),
            MappingHash: string.Empty);

        var mappingHash = ComputeMappingHash(mapping);
        var hashedMapping = mapping with { MappingHash = mappingHash };
        return new StorageMappingCompilationResult(true, hashedMapping, diagnostics);
    }

    private static void ValidateEntityStorageSection(JsonElement content, string entityCode, List<Diagnostic> diagnostics)
    {
        if (!content.TryGetProperty("storage", out var storageElement))
        {
            return;
        }

        if (storageElement.ValueKind != JsonValueKind.Object)
        {
            diagnostics.Add(Error(
                BusinessDataErrorCodes.StorageMappingInvalid,
                entityCode,
                "content.storage",
                "Entity content.storage must be a JSON object."));
        }
    }

    private static void CompileField(
        JsonElement fieldElement,
        string path,
        string entityCode,
        IFieldTypeRegistry fieldTypes,
        SortedDictionary<string, FieldStorageMapping> fields,
        List<StorageIndexDefinition> indexes,
        HashSet<string> indexKeys,
        List<Diagnostic> diagnostics)
    {
        if (fieldElement.ValueKind != JsonValueKind.Object)
        {
            diagnostics.Add(Error(
                BusinessDataErrorCodes.StorageMappingInvalid,
                entityCode,
                path,
                "Field definition must be a JSON object."));
            return;
        }

        var fieldId = GetString(fieldElement, "field_id");
        if (string.IsNullOrWhiteSpace(fieldId) || !IdentifierRegex.IsMatch(fieldId))
        {
            diagnostics.Add(Error(
                BusinessDataErrorCodes.StorageMappingInvalid,
                entityCode,
                $"{path}.field_id",
                "Field field_id must match ^[a-z][a-z0-9_]{0,149}$."));
            return;
        }

        if (DefinitionContractConstants.SystemFieldNames.Contains(fieldId))
        {
            diagnostics.Add(Error(
                DiagnosticCode.FieldSystemNameConflict,
                entityCode,
                $"{path}.field_id",
                $"System field '{fieldId}' must not be declared as a dynamic business field."));
            return;
        }

        if (fields.ContainsKey(fieldId))
        {
            diagnostics.Add(Error(
                BusinessDataErrorCodes.StorageMappingInvalid,
                entityCode,
                $"{path}.field_id",
                $"Duplicate field_id '{fieldId}' would produce a duplicate JSON path."));
            return;
        }

        var logicalType = GetString(fieldElement, "type");
        if (string.IsNullOrWhiteSpace(logicalType))
        {
            diagnostics.Add(Error(
                BusinessDataErrorCodes.StorageMappingInvalid,
                entityCode,
                $"{path}.type",
                "Field type is required."));
            return;
        }

        if (fieldTypes.Get(logicalType) is null)
        {
            diagnostics.Add(Error(
                DiagnosticCode.FieldTypeUnknown,
                entityCode,
                $"{path}.type",
                $"Field type '{logicalType}' is not registered in the field type registry."));
            return;
        }

        var strategy = JsonbStrategy;
        var indexHint = false;
        var uniqueHint = false;
        if (fieldElement.TryGetProperty("storage_hint", out var storageHint))
        {
            if (storageHint.ValueKind != JsonValueKind.Object)
            {
                diagnostics.Add(Error(
                    BusinessDataErrorCodes.StorageMappingInvalid,
                    entityCode,
                    $"{path}.storage_hint",
                    "Field storage_hint must be a JSON object."));
                return;
            }

            var hintStrategy = GetString(storageHint, "strategy");
            if (!string.IsNullOrWhiteSpace(hintStrategy))
            {
                if (!string.Equals(hintStrategy, JsonbStrategy, StringComparison.Ordinal)
                    && !string.Equals(hintStrategy, IndexedProjectionStrategy, StringComparison.Ordinal))
                {
                    diagnostics.Add(Error(
                        BusinessDataErrorCodes.StorageMappingInvalid,
                        entityCode,
                        $"{path}.storage_hint.strategy",
                        $"Storage strategy '{hintStrategy}' is not allowed for a dynamic field; only 'jsonb' and 'indexed_projection' are supported."));
                    return;
                }

                strategy = hintStrategy;
            }

            indexHint = GetBool(storageHint, "index") ?? false;
            uniqueHint = GetBool(storageHint, "unique") ?? false;
        }

        var required = GetBool(fieldElement, "required") ?? false;
        var readonlyField = GetBool(fieldElement, "readonly") ?? false;
        var fieldUnique = GetBool(fieldElement, "unique") ?? false;
        var unique = fieldUnique || uniqueHint;
        var nullable = ResolveNullable(fieldElement, required);

        string? referenceEntityId = null;
        if (string.Equals(logicalType, "reference", StringComparison.Ordinal)
            && fieldElement.TryGetProperty("type_config", out var typeConfig)
            && typeConfig.ValueKind == JsonValueKind.Object)
        {
            referenceEntityId = GetString(typeConfig, "target_entity_id");
        }

        fields.Add(fieldId, new FieldStorageMapping(
            FieldId: fieldId,
            LogicalType: logicalType,
            Strategy: string.Equals(strategy, IndexedProjectionStrategy, StringComparison.Ordinal)
                ? FieldStorageStrategy.IndexedProjection
                : FieldStorageStrategy.Jsonb,
            JsonPath: [fieldId],
            Required: required,
            Nullable: nullable,
            Readonly: readonlyField,
            Unique: unique,
            ReferenceEntityId: referenceEntityId));

        if (fieldUnique || indexHint || uniqueHint)
        {
            var indexKey = $"ix_{entityCode}_{fieldId}";
            if (indexKey.Length > MaxIndexKeyLength || !IdentifierRegex.IsMatch(indexKey))
            {
                diagnostics.Add(Error(
                    BusinessDataErrorCodes.StorageMappingInvalid,
                    entityCode,
                    $"{path}.storage_hint",
                    $"Generated index key '{indexKey}' exceeds {MaxIndexKeyLength} characters or is not a valid identifier."));
                return;
            }

            if (!indexKeys.Add(indexKey))
            {
                diagnostics.Add(Error(
                    BusinessDataErrorCodes.StorageMappingInvalid,
                    entityCode,
                    $"{path}.storage_hint",
                    $"Duplicate index key '{indexKey}'."));
                return;
            }

            indexes.Add(new StorageIndexDefinition(
                IndexKey: indexKey,
                Fields: [fieldId],
                IndexType: BtreeIndexType,
                Unique: fieldUnique || uniqueHint,
                Scope: EntityIndexScope));
        }
    }

    private static bool ResolveNullable(JsonElement fieldElement, bool required)
    {
        if (fieldElement.TryGetProperty("constraints", out var constraints)
            && constraints.ValueKind == JsonValueKind.Object
            && constraints.TryGetProperty("nullable", out var nullableElement)
            && nullableElement.ValueKind is JsonValueKind.True or JsonValueKind.False)
        {
            return nullableElement.ValueKind == JsonValueKind.True;
        }

        return !required;
    }

    private static void ValidateIndexBudget(
        IReadOnlyList<StorageIndexDefinition> indexes,
        string entityCode,
        List<Diagnostic> diagnostics)
    {
        if (indexes.Count > BusinessDataContractConstants.MaxIndexesPerEntity)
        {
            diagnostics.Add(Error(
                BusinessDataErrorCodes.StorageMappingInvalid,
                entityCode,
                "content.fields",
                $"Entity declares {indexes.Count} indexes, exceeding the maximum of {BusinessDataContractConstants.MaxIndexesPerEntity}."));
        }

        var uniqueCount = indexes.Count(index => index.Unique);
        if (uniqueCount > BusinessDataContractConstants.MaxUniqueIndexesPerEntity)
        {
            diagnostics.Add(Error(
                BusinessDataErrorCodes.StorageMappingInvalid,
                entityCode,
                "content.fields",
                $"Entity declares {uniqueCount} unique indexes, exceeding the maximum of {BusinessDataContractConstants.MaxUniqueIndexesPerEntity}."));
        }

        foreach (var index in indexes)
        {
            if (index.Fields.Count > BusinessDataContractConstants.MaxFieldsPerIndex)
            {
                diagnostics.Add(Error(
                    BusinessDataErrorCodes.StorageMappingInvalid,
                    entityCode,
                    "content.fields",
                    $"Index '{index.IndexKey}' declares {index.Fields.Count} fields, exceeding the maximum of {BusinessDataContractConstants.MaxFieldsPerIndex}."));
            }
        }
    }

    private static List<RelationshipStorageMapping> CompileRelationships(
        IReadOnlyList<StoredDefinitionRecord> relationships,
        string entityCode,
        List<Diagnostic> diagnostics)
    {
        var compiled = new List<RelationshipStorageMapping>();
        var ordered = relationships
            .OrderBy(relationship => relationship.Document.DefinitionId, StringComparer.Ordinal)
            .ThenBy(relationship => relationship.Id)
            .ToList();

        var index = 0;
        foreach (var relationship in ordered)
        {
            var path = $"relationships[{index}]";
            index++;

            var content = relationship.Document.Content;
            if (content.ValueKind != JsonValueKind.Object)
            {
                diagnostics.Add(Error(
                    BusinessDataErrorCodes.StorageMappingInvalid,
                    entityCode,
                    $"{path}.content",
                    $"Relationship '{relationship.Document.DefinitionId}' content must be a JSON object."));
                continue;
            }

            var relationshipType = GetString(content, "relationship_type");
            var sourceEntityId = GetNestedString(content, "source", "entity_id");
            var targetEntityId = GetNestedString(content, "target", "entity_id");
            if (string.IsNullOrWhiteSpace(relationshipType)
                || string.IsNullOrWhiteSpace(sourceEntityId)
                || string.IsNullOrWhiteSpace(targetEntityId))
            {
                diagnostics.Add(Error(
                    BusinessDataErrorCodes.StorageMappingInvalid,
                    entityCode,
                    path,
                    $"Relationship '{relationship.Document.DefinitionId}' must declare relationship_type, source.entity_id and target.entity_id."));
                continue;
            }

            var involvesEntity = string.Equals(sourceEntityId, entityCode, StringComparison.Ordinal)
                || string.Equals(targetEntityId, entityCode, StringComparison.Ordinal);
            if (!involvesEntity)
            {
                continue;
            }

            if (!AllowedRelationshipTypes.Contains(relationshipType))
            {
                diagnostics.Add(Error(
                    BusinessDataErrorCodes.StorageMappingInvalid,
                    entityCode,
                    $"{path}.relationship_type",
                    $"Relationship type '{relationshipType}' is not supported."));
                continue;
            }

            var ownership = GetString(content, "ownership") ?? DefaultOwnership;
            if (!AllowedOwnerships.Contains(ownership))
            {
                diagnostics.Add(Error(
                    BusinessDataErrorCodes.StorageMappingInvalid,
                    entityCode,
                    $"{path}.ownership",
                    $"Relationship ownership '{ownership}' is not supported."));
                continue;
            }

            var deletePolicy = GetNestedString(content, "lifecycle", "delete_policy") ?? DefaultDeletePolicy;
            if (!AllowedDeletePolicies.Contains(deletePolicy))
            {
                diagnostics.Add(Error(
                    BusinessDataErrorCodes.StorageMappingInvalid,
                    entityCode,
                    $"{path}.lifecycle.delete_policy",
                    $"Relationship delete_policy '{deletePolicy}' is not supported."));
                continue;
            }

            var isManyToMany = string.Equals(relationshipType, "many_to_many", StringComparison.Ordinal);
            var strategy = isManyToMany ? RelationshipStorageStrategy.RelationTable : RelationshipStorageStrategy.ReferenceField;
            var targetFieldId = isManyToMany ? null : GetNestedString(content, "mapping", "target_field_id");

            compiled.Add(new RelationshipStorageMapping(
                RelationshipDefinitionId: relationship.Id,
                RelationshipCode: relationship.Document.DefinitionId,
                RelationshipType: relationshipType,
                Strategy: strategy,
                SourceEntityCode: sourceEntityId,
                TargetEntityCode: targetEntityId,
                TargetFieldId: targetFieldId,
                Ownership: ownership,
                DeletePolicy: deletePolicy));
        }

        return compiled;
    }

    private static string ComputeMappingHash(StorageMapping mapping)
    {
        var node = JsonSerializer.SerializeToNode(mapping);
        if (node is JsonObject mappingObject)
        {
            mappingObject.Remove("mapping_hash");
        }

        var element = JsonSerializer.SerializeToElement(node);
        return MappingCanonicalJson.ComputeSha256(element);
    }

    private static StorageMappingCompilationResult Failed(IReadOnlyList<Diagnostic> diagnostics) =>
        new(false, null, diagnostics);

    private static string? GetString(JsonElement element, string name) =>
        element.TryGetProperty(name, out var property) && property.ValueKind == JsonValueKind.String
            ? property.GetString()
            : null;

    private static bool? GetBool(JsonElement element, string name) =>
        element.TryGetProperty(name, out var property) && property.ValueKind is JsonValueKind.True or JsonValueKind.False
            ? property.ValueKind == JsonValueKind.True
            : null;

    private static string? GetNestedString(JsonElement element, string parentName, string propertyName) =>
        element.TryGetProperty(parentName, out var parent) && parent.ValueKind == JsonValueKind.Object
            ? GetString(parent, propertyName)
            : null;

    private static Diagnostic Error(string code, string? definitionId, string? path, string message) =>
        new(code, DiagnosticSeverity.Error, definitionId, path, message);
}
