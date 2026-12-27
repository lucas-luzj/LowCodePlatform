using System.Text.Json;
using System.Text.Json.Serialization;
using LowCodePlatform.Definition.Contracts;

namespace LowCodePlatform.Api.Endpoints;

public sealed record CreateApplicationRequest(
    [property: JsonPropertyName("application_code")] string? ApplicationCode,
    [property: JsonPropertyName("display_name")] string? DisplayName,
    [property: JsonPropertyName("description")] string? Description);

public sealed record ApplicationResponse(
    [property: JsonPropertyName("id")] Guid Id,
    [property: JsonPropertyName("application_code")] string ApplicationCode,
    [property: JsonPropertyName("display_name")] string DisplayName,
    [property: JsonPropertyName("description")] string? Description,
    [property: JsonPropertyName("status")] string Status,
    [property: JsonPropertyName("created_at")] DateTimeOffset CreatedAt,
    [property: JsonPropertyName("created_by")] Guid? CreatedBy,
    [property: JsonPropertyName("modified_at")] DateTimeOffset ModifiedAt,
    [property: JsonPropertyName("modified_by")] Guid? ModifiedBy)
{
    public static ApplicationResponse From(ApplicationRecord record) => new(
        record.Id,
        record.ApplicationCode,
        record.DisplayName,
        record.Description,
        record.Status,
        record.CreatedAt,
        record.CreatedBy,
        record.ModifiedAt,
        record.ModifiedBy);
}

public sealed record CreateDefinitionRequest(
    [property: JsonPropertyName("application_id")] string? ApplicationId,
    [property: JsonPropertyName("definition_type")] string? DefinitionType,
    [property: JsonPropertyName("definition")] JsonElement? Definition);

public sealed record CreateDefinitionVersionRequest(
    [property: JsonPropertyName("definition")] JsonElement? Definition);

public sealed record DefinitionResponse(
    [property: JsonPropertyName("definition_id")] string DefinitionId,
    [property: JsonPropertyName("definition_type")] string DefinitionType,
    [property: JsonPropertyName("definition_version")] int DefinitionVersion,
    [property: JsonPropertyName("application_id")] string ApplicationId,
    [property: JsonPropertyName("schema_version")] string SchemaVersion,
    [property: JsonPropertyName("status")] string Status,
    [property: JsonPropertyName("content_hash")] string ContentHash,
    [property: JsonPropertyName("base_version")] int? BaseVersion,
    [property: JsonPropertyName("name")] string Name,
    [property: JsonPropertyName("description")] string? Description,
    [property: JsonPropertyName("content")] JsonElement Content,
    [property: JsonPropertyName("extensions")]
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    JsonElement? Extensions,
    [property: JsonPropertyName("created_at")] DateTimeOffset CreatedAt,
    [property: JsonPropertyName("created_by")] Guid? CreatedBy,
    [property: JsonPropertyName("validated_at")] DateTimeOffset? ValidatedAt,
    [property: JsonPropertyName("published_at")] DateTimeOffset? PublishedAt)
{
    public static DefinitionResponse From(StoredDefinitionRecord record) => new(
        record.DefinitionId,
        record.DefinitionType,
        record.Version,
        record.ApplicationId,
        record.SchemaVersion,
        record.Status,
        record.ContentHash,
        record.BaseVersion,
        record.Document.Name,
        record.Document.Description,
        record.Document.Content,
        record.Document.Extensions,
        record.CreatedAt,
        record.CreatedBy,
        record.ValidatedAt,
        record.PublishedAt);
}
