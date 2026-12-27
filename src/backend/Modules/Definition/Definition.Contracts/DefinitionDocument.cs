using System.Text.Json;
using System.Text.Json.Serialization;

namespace LowCodePlatform.Definition.Contracts;

public sealed class DefinitionDocument
{
    [JsonPropertyName("definition_id")]
    public required string DefinitionId { get; init; }

    [JsonPropertyName("definition_type")]
    public required string DefinitionType { get; init; }

    [JsonPropertyName("schema_version")]
    public required string SchemaVersion { get; init; }

    [JsonPropertyName("definition_version")]
    public required int DefinitionVersion { get; init; }

    [JsonPropertyName("application_id")]
    public required string ApplicationId { get; init; }

    [JsonPropertyName("name")]
    public required string Name { get; init; }

    [JsonPropertyName("description")]
    public string? Description { get; init; }

    [JsonPropertyName("content")]
    public required JsonElement Content { get; init; }

    [JsonPropertyName("extensions")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public JsonElement? Extensions { get; init; }
}

public sealed record StoredDefinitionRecord(
    Guid Id,
    Guid ApplicationDbId,
    string ApplicationId,
    string DefinitionId,
    string DefinitionType,
    int Version,
    int? BaseVersion,
    string SchemaVersion,
    string Status,
    string ContentHash,
    DefinitionDocument Document,
    DateTimeOffset CreatedAt,
    Guid? CreatedBy,
    DateTimeOffset? ValidatedAt,
    DateTimeOffset? PublishedAt);

public sealed record ApplicationRecord(
    Guid Id,
    string ApplicationCode,
    string DisplayName,
    string? Description,
    string Status,
    DateTimeOffset CreatedAt,
    Guid? CreatedBy,
    DateTimeOffset ModifiedAt,
    Guid? ModifiedBy);
