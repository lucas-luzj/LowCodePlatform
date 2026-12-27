using System.Text.Json;
using System.Text.Json.Serialization;

namespace LowCodePlatform.BusinessData.Contracts;

/// <summary>
/// Full composite identity required for every single-record operation (DOC-020 Section 8.3).
/// </summary>
public sealed record RecordIdentity(
    Guid ApplicationId,
    Guid EntityId,
    Guid RecordId);

/// <summary>
/// Tri-state field input distinguishing Missing, explicit Null, and concrete Value (DOC-020 Section 6.7).
/// </summary>
public readonly record struct PatchFieldValue(
    PatchFieldState State,
    JsonElement Value)
{
    public static PatchFieldValue Missing => new(PatchFieldState.Missing, default);
    public static PatchFieldValue Null => new(PatchFieldState.Null, JsonDocument.Parse("null").RootElement.Clone());
    public static PatchFieldValue FromValue(JsonElement value) =>
        value.ValueKind == JsonValueKind.Null
            ? Null
            : new(PatchFieldState.Value, value.Clone());
}

public enum PatchFieldState
{
    Missing,
    Null,
    Value
}

public sealed record RecordSystemMetadata(
    [property: JsonPropertyName("owner_department_id")]
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    Guid? OwnerDepartmentId,
    [property: JsonPropertyName("owner_user_id")]
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    Guid? OwnerUserId,
    [property: JsonPropertyName("created_by")] Guid CreatedBy,
    [property: JsonPropertyName("created_at")] DateTimeOffset CreatedAt,
    [property: JsonPropertyName("modified_by")] Guid ModifiedBy,
    [property: JsonPropertyName("modified_at")] DateTimeOffset ModifiedAt,
    [property: JsonPropertyName("definition_version")] int DefinitionVersion,
    [property: JsonPropertyName("mapping_version")] int MappingVersion);

public sealed record BusinessRecordResult(
    [property: JsonPropertyName("id")] Guid Id,
    [property: JsonPropertyName("application_id")] Guid ApplicationId,
    [property: JsonPropertyName("entity_id")] Guid EntityId,
    [property: JsonPropertyName("entity_code")] string EntityCode,
    [property: JsonPropertyName("version")] long Version,
    [property: JsonPropertyName("data")] JsonElement Data,
    [property: JsonPropertyName("system")] RecordSystemMetadata System,
    [property: JsonPropertyName("children")]
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    IReadOnlyDictionary<string, IReadOnlyList<BusinessRecordResult>>? Children = null);

public sealed record CreateRecordRequest(
    [property: JsonPropertyName("data")] JsonElement Data,
    [property: JsonPropertyName("children")]
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    IReadOnlyDictionary<string, IReadOnlyList<JsonElement>>? Children = null);

public sealed record UpdateRecordRequest(
    [property: JsonPropertyName("data")] JsonElement Data);

public sealed record CreateRelationRequest(
    [property: JsonPropertyName("source_record_id")] Guid SourceRecordId,
    [property: JsonPropertyName("target_record_id")] Guid TargetRecordId);

public sealed record RecordRelationResult(
    [property: JsonPropertyName("id")] Guid Id,
    [property: JsonPropertyName("application_id")] Guid ApplicationId,
    [property: JsonPropertyName("relationship_id")] Guid RelationshipId,
    [property: JsonPropertyName("source_record_id")] Guid SourceRecordId,
    [property: JsonPropertyName("target_record_id")] Guid TargetRecordId,
    [property: JsonPropertyName("created_at")] DateTimeOffset CreatedAt,
    [property: JsonPropertyName("created_by")] Guid CreatedBy);
