using System.Text.Json;
using System.Text.Json.Serialization;

namespace LowCodePlatform.BusinessModule.Contracts;

public static class BusinessModuleContractConstants
{
    public const string SchemaVersion = "1.0.0";
    public const string CompilerVersion = "1.0.0";
    public const string StatusDraft = "Draft";

    public const string BindingUnresolvable = "MODULE_BINDING_UNRESOLVABLE";
    public const string ArtifactHashMismatch = "MODULE_ARTIFACT_HASH_MISMATCH";
    public const string ContentHashMismatch = "MODULE_CONTENT_HASH_MISMATCH";
    public const string InvalidDefinition = "MODULE_DEFINITION_INVALID";
}

public sealed record BusinessModuleVersionReference(
    [property: JsonPropertyName("target_type")] string TargetType,
    [property: JsonPropertyName("target_code")] string TargetCode,
    [property: JsonPropertyName("target_version")] int TargetVersion,
    [property: JsonPropertyName("target_artifact_hash")] string TargetArtifactHash,
    [property: JsonPropertyName("mapping_version")] int MappingVersion);

public sealed record BusinessModuleDefinition(
    [property: JsonPropertyName("schema_version")] string SchemaVersion,
    [property: JsonPropertyName("application_code")] string ApplicationCode,
    [property: JsonPropertyName("module_code")] string ModuleCode,
    [property: JsonPropertyName("name")] string Name,
    [property: JsonPropertyName("description")] string? Description,
    [property: JsonPropertyName("module_version")] int ModuleVersion,
    [property: JsonPropertyName("status")] string Status,
    [property: JsonPropertyName("draft_revision")] int DraftRevision,
    [property: JsonPropertyName("version_reference")] IReadOnlyList<BusinessModuleVersionReference> VersionReferences,
    [property: JsonPropertyName("content_hash")] string ContentHash,
    [property: JsonPropertyName("artifact_hash")] string? ArtifactHash,
    [property: JsonPropertyName("publication_id")] Guid? PublicationId,
    [property: JsonPropertyName("published_at")] DateTimeOffset? PublishedAt,
    [property: JsonPropertyName("updated_at")] DateTimeOffset UpdatedAt,
    [property: JsonPropertyName("diagnostics")] IReadOnlyList<BusinessModuleDiagnostic>? Diagnostics = null);

public sealed record BusinessModuleDiagnostic(
    string Code,
    string Message,
    string? TargetRef = null);

public sealed record BusinessModuleValidationResult(
    bool IsValid,
    IReadOnlyList<BusinessModuleDiagnostic> Diagnostics);

public sealed record BusinessModuleResolvedReference(
    string TargetType,
    string TargetCode,
    int TargetVersion,
    string ArtifactHash,
    int MappingVersion,
    bool IsPublished);

public sealed record BusinessModuleCompiledArtifactPreview(
    string SchemaVersion,
    string CompilerVersion,
    string ApplicationCode,
    string ModuleCode,
    int ModuleVersion,
    int DraftRevision,
    string ContentHash,
    IReadOnlyList<BusinessModuleVersionReference> Bindings);

public sealed record BusinessModuleCompilePreviewResult(
    bool IsValid,
    string? ArtifactHash,
    JsonElement? Artifact,
    IReadOnlyList<BusinessModuleDiagnostic> Diagnostics);

public sealed record BusinessModuleDraftWriteRequest(
    string ApplicationCode,
    string ModuleCode,
    int ModuleVersion,
    long ExpectedDraftRevision,
    JsonElement Content,
    string ContentHash);

public sealed record BusinessModuleDraftRecord(
    Guid Id,
    string ApplicationCode,
    string ModuleCode,
    int ModuleVersion,
    string Status,
    long DraftRevision,
    JsonElement Content,
    string ContentHash,
    DateTimeOffset CreatedAt,
    DateTimeOffset ModifiedAt);

public sealed record BusinessModuleDraftSaveResult(
    bool Saved,
    BusinessModuleDraftRecord? Draft,
    IReadOnlyList<BusinessModuleDiagnostic> Diagnostics);

public sealed class BusinessModuleDraftConcurrencyException : Exception
{
    public BusinessModuleDraftConcurrencyException(long expectedRevision, long? actualRevision)
        : base($"BusinessModule draft revision conflict. Expected {expectedRevision}; actual {actualRevision?.ToString() ?? "missing"}.")
    {
        ExpectedRevision = expectedRevision;
        ActualRevision = actualRevision;
    }

    public long ExpectedRevision { get; }

    public long? ActualRevision { get; }
}

public interface IBusinessModuleDraftRepository
{
    Task<BusinessModuleDraftRecord> SaveDraftAsync(
        BusinessModuleDraftWriteRequest request,
        CancellationToken cancellationToken = default);

    Task<BusinessModuleDraftRecord?> GetDraftAsync(
        string applicationCode,
        string moduleCode,
        int moduleVersion,
        CancellationToken cancellationToken = default);
}

public interface IBusinessModuleSchemaValidator
{
    IReadOnlyList<BusinessModuleDiagnostic> Validate(JsonElement document);
}

public interface IBusinessModuleVersionReferenceResolver
{
    Task<BusinessModuleResolvedReference?> ResolveExactAsync(
        string applicationCode,
        BusinessModuleVersionReference reference,
        CancellationToken cancellationToken = default);
}
