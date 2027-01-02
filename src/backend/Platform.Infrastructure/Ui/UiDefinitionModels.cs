using System.Text.Json;
using System.Text.Json.Serialization;

namespace LowCodePlatform.Infrastructure.Ui;

public static class UiErrorCodes
{
    public const string DefinitionInvalid = "UI_DEFINITION_INVALID";
    public const string DefinitionNotFound = "UI_DEFINITION_NOT_FOUND";
    public const string DefinitionNotPublished = "UI_DEFINITION_NOT_PUBLISHED";
    public const string RevisionConflict = "UI_REVISION_CONFLICT";
    public const string ApplicationNotFound = "APPLICATION_NOT_FOUND";
}

public static class UiDiagnosticCodes
{
    public const string SchemaValidationFailed = "UI_SCHEMA_VALIDATION_FAILED";
    public const string ForbiddenField = "UI_FORBIDDEN_FIELD";
    public const string RawSqlBinding = "UI_RAW_SQL_BINDING_FORBIDDEN";
    public const string BindingReferenceIncomplete = "UI_BINDING_REFERENCE_INCOMPLETE";
    public const string DuplicateViewId = "UI_DUPLICATE_VIEW_ID";
    public const string DuplicateInteractionId = "UI_DUPLICATE_INTERACTION_ID";
    public const string DuplicateNodeId = "UI_DUPLICATE_NODE_ID";
    public const string LayoutTooDeep = "UI_LAYOUT_TOO_DEEP";
    public const string LayoutTooLarge = "UI_LAYOUT_TOO_LARGE";
    public const string LayoutCycle = "UI_LAYOUT_CYCLE";
    public const string ViewReferenceNotFound = "UI_VIEW_REFERENCE_NOT_FOUND";
    public const string InteractionReferenceNotFound = "UI_INTERACTION_REFERENCE_NOT_FOUND";
    public const string ComponentReferenceInvalid = "UI_COMPONENT_REFERENCE_INVALID";
    public const string CommandOperationReferenceMissing = "UI_COMMAND_OPERATION_REFERENCE_MISSING";
    public const string TriggerSourceNotFound = "UI_TRIGGER_SOURCE_NOT_FOUND";
    public const string UnreferencedView = "UI_VIEW_NOT_REFERENCED";
    public const string UnreferencedInteraction = "UI_INTERACTION_NOT_REFERENCED";
    public const string DefinitionValid = "UI_DEFINITION_VALID";
    public const string PreviewNotCompiled = "UI_PREVIEW_NOT_COMPILED";
}

public sealed record UiDiagnostic(
    [property: JsonPropertyName("severity")] string Severity,
    [property: JsonPropertyName("code")] string Code,
    [property: JsonPropertyName("path")] string Path,
    [property: JsonPropertyName("message")] string Message,
    [property: JsonPropertyName("node_id")]
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    string? NodeId = null)
{
    public bool IsError => string.Equals(Severity, "error", StringComparison.Ordinal);
}

public sealed record UiValidationResult(
    [property: JsonPropertyName("valid")] bool Valid,
    [property: JsonPropertyName("diagnostics")] IReadOnlyList<UiDiagnostic> Diagnostics);

public interface IUiDefinitionSnapshotReader
{
    Task<UiDefinitionRecord?> GetPublishedVersionAsync(
        string applicationCode,
        string pageId,
        long revision,
        CancellationToken cancellationToken = default);
}

public sealed record UiDefinitionRecord(
    [property: JsonPropertyName("page_id")] string PageId,
    [property: JsonPropertyName("revision")] long Revision,
    [property: JsonPropertyName("status")] string Status,
    [property: JsonPropertyName("schema_version")] string SchemaVersion,
    [property: JsonPropertyName("content")] JsonElement Content,
    [property: JsonPropertyName("content_hash")] string ContentHash,
    [property: JsonPropertyName("created_at")] DateTimeOffset CreatedAt,
    [property: JsonPropertyName("updated_at")] DateTimeOffset UpdatedAt);

public sealed record UiDefinitionListItem(
    [property: JsonPropertyName("page_id")] string PageId,
    [property: JsonPropertyName("revision")] long Revision,
    [property: JsonPropertyName("status")] string Status,
    [property: JsonPropertyName("updated_at")] DateTimeOffset UpdatedAt);

public sealed record UiComponentReference(
    [property: JsonPropertyName("page_id")] string PageId,
    [property: JsonPropertyName("revision")] long Revision);

public sealed record UiPreviewResult(
    [property: JsonPropertyName("valid")] bool Valid,
    [property: JsonPropertyName("diagnostics")] IReadOnlyList<UiDiagnostic> Diagnostics,
    [property: JsonPropertyName("preview")] bool Preview,
    [property: JsonPropertyName("mock")] bool Mock,
    [property: JsonPropertyName("page_id")] string PageId,
    [property: JsonPropertyName("revision")] long Revision,
    [property: JsonPropertyName("plan_version")] string PlanVersion,
    [property: JsonPropertyName("definition")] JsonElement Definition);

public class UiDefinitionException : Exception
{
    public string Code { get; }

    public int HttpStatusCode { get; }

    public UiDefinitionException(string code, string message, int httpStatusCode)
        : base(message)
    {
        Code = code;
        HttpStatusCode = httpStatusCode;
    }
}

public sealed class UiRevisionConflictException : UiDefinitionException
{
    public long CurrentRevision { get; }

    public UiRevisionConflictException(long currentRevision)
        : base(
            UiErrorCodes.RevisionConflict,
            $"UI definition revision conflict: current revision is {currentRevision}.",
            409)
    {
        CurrentRevision = currentRevision;
    }
}

public sealed class UiDefinitionValidationException : Exception
{
    public IReadOnlyList<UiDiagnostic> Diagnostics { get; }

    public UiDefinitionValidationException(IReadOnlyList<UiDiagnostic> diagnostics)
        : base("UI definition validation failed.")
    {
        Diagnostics = diagnostics;
    }
}
