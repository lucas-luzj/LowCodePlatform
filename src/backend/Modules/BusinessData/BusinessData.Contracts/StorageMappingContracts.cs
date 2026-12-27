using System.Text.Json.Serialization;
using LowCodePlatform.Definition.Contracts;

namespace LowCodePlatform.BusinessData.Contracts;

[JsonConverter(typeof(JsonStringEnumConverter<FieldStorageStrategy>))]
public enum FieldStorageStrategy
{
    [JsonStringEnumMemberName("jsonb")]
    Jsonb,

    [JsonStringEnumMemberName("indexed_projection")]
    IndexedProjection
}

[JsonConverter(typeof(JsonStringEnumConverter<RelationshipStorageStrategy>))]
public enum RelationshipStorageStrategy
{
    [JsonStringEnumMemberName("reference_field")]
    ReferenceField,

    [JsonStringEnumMemberName("relation_table")]
    RelationTable
}

[JsonConverter(typeof(JsonStringEnumConverter<StorageMappingStatus>))]
public enum StorageMappingStatus
{
    [JsonStringEnumMemberName("active")]
    Active,

    [JsonStringEnumMemberName("deprecated")]
    Deprecated
}

[JsonConverter(typeof(JsonStringEnumConverter<StorageIndexStatus>))]
public enum StorageIndexStatus
{
    [JsonStringEnumMemberName("pending")]
    Pending,

    [JsonStringEnumMemberName("active")]
    Active,

    [JsonStringEnumMemberName("failed")]
    Failed,

    [JsonStringEnumMemberName("dropped")]
    Dropped
}

public sealed record FieldStorageMapping(
    [property: JsonPropertyName("field_id")] string FieldId,
    [property: JsonPropertyName("logical_type")] string LogicalType,
    [property: JsonPropertyName("strategy")] FieldStorageStrategy Strategy,
    [property: JsonPropertyName("json_path")] IReadOnlyList<string> JsonPath,
    [property: JsonPropertyName("required")] bool Required,
    [property: JsonPropertyName("nullable")] bool Nullable,
    [property: JsonPropertyName("readonly")] bool Readonly,
    [property: JsonPropertyName("unique")] bool Unique,
    [property: JsonPropertyName("reference_entity_id")]
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    string? ReferenceEntityId = null);

public sealed record RelationshipStorageMapping(
    [property: JsonPropertyName("relationship_definition_id")] Guid RelationshipDefinitionId,
    [property: JsonPropertyName("relationship_code")] string RelationshipCode,
    [property: JsonPropertyName("relationship_type")] string RelationshipType,
    [property: JsonPropertyName("strategy")] RelationshipStorageStrategy Strategy,
    [property: JsonPropertyName("source_entity_code")] string SourceEntityCode,
    [property: JsonPropertyName("target_entity_code")] string TargetEntityCode,
    [property: JsonPropertyName("target_field_id")]
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    string? TargetFieldId,
    [property: JsonPropertyName("ownership")] string Ownership,
    [property: JsonPropertyName("delete_policy")] string DeletePolicy);

public sealed record StorageIndexDefinition(
    [property: JsonPropertyName("index_key")] string IndexKey,
    [property: JsonPropertyName("fields")] IReadOnlyList<string> Fields,
    [property: JsonPropertyName("index_type")] string IndexType,
    [property: JsonPropertyName("unique")] bool Unique,
    [property: JsonPropertyName("scope")] string Scope);

public sealed record StorageMappingCompatibility(
    [property: JsonPropertyName("readable")] bool Readable,
    [property: JsonPropertyName("writable")] bool Writable,
    [property: JsonPropertyName("breaking_changes")] IReadOnlyList<string> BreakingChanges);

public sealed record StorageMapping(
    [property: JsonPropertyName("mapping_id")] Guid MappingId,
    [property: JsonPropertyName("mapping_version")] int MappingVersion,
    [property: JsonPropertyName("application_id")] Guid ApplicationId,
    [property: JsonPropertyName("entity_id")] Guid EntityId,
    [property: JsonPropertyName("entity_code")] string EntityCode,
    [property: JsonPropertyName("definition_version")] int DefinitionVersion,
    [property: JsonPropertyName("mapping_schema_version")] string MappingSchemaVersion,
    [property: JsonPropertyName("compiler_version")] string CompilerVersion,
    [property: JsonPropertyName("storage_model")] string StorageModel,
    [property: JsonPropertyName("record_table_id")] string RecordTableId,
    [property: JsonPropertyName("status")] StorageMappingStatus Status,
    [property: JsonPropertyName("fields")] IReadOnlyDictionary<string, FieldStorageMapping> Fields,
    [property: JsonPropertyName("relationships")] IReadOnlyList<RelationshipStorageMapping> Relationships,
    [property: JsonPropertyName("indexes")] IReadOnlyList<StorageIndexDefinition> Indexes,
    [property: JsonPropertyName("compatibility")] StorageMappingCompatibility Compatibility,
    [property: JsonPropertyName("mapping_hash")] string MappingHash);

public sealed record StorageMappingCompilationResult(
    bool Succeeded,
    StorageMapping? Mapping,
    IReadOnlyList<Diagnostic> Diagnostics);

public sealed record StorageIndexRecord(
    Guid Id,
    Guid ApplicationId,
    Guid EntityId,
    Guid MappingId,
    string IndexKey,
    string IndexName,
    IReadOnlyList<string> FieldIds,
    string IndexType,
    bool IsUnique,
    StorageIndexStatus Status,
    string? DiagnosticCode,
    string? DiagnosticMessage,
    DateTimeOffset CreatedAt,
    DateTimeOffset? AppliedAt);
