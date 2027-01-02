using System.Text.Json;
using LowCodePlatform.Definition.Contracts;
using LowCodePlatform.Definition.Domain.FieldTypes;

namespace LowCodePlatform.Definition.Application.Abstractions;

public interface IDefinitionSchemaValidator
{
    ValidationResult Validate(string rawJson, string? expectedDefinitionType = null);
    ValidationResult Validate(JsonElement document, string? expectedDefinitionType = null);
}

public sealed class DefinitionValidationContext
{
    public required string ApplicationId { get; init; }
    public required IReadOnlyList<DefinitionDocument> Definitions { get; init; }
    public required IFieldTypeRegistry FieldTypes { get; init; }
}

public interface IDefinitionValidator
{
    string Name { get; }
    Task<IReadOnlyList<Diagnostic>> ValidateAsync(
        DefinitionValidationContext context,
        CancellationToken cancellationToken = default);
}

public interface ICanonicalJsonHasher
{
    string Canonicalize(JsonElement element);
    string ComputeSha256(JsonElement element);
}

public interface IApplicationRepository
{
    Task<ApplicationRecord?> GetByCodeAsync(string applicationCode, CancellationToken cancellationToken = default);
    Task<ApplicationRecord?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<ApplicationRecord>> ListAsync(CancellationToken cancellationToken = default);
    Task<ApplicationRecord> CreateAsync(
        string applicationCode,
        string displayName,
        string? description,
        Guid? createdBy,
        CancellationToken cancellationToken = default);
    Task<ApplicationRecord?> UpdateAsync(
        string applicationCode,
        string displayName,
        string? description,
        string? status,
        Guid? modifiedBy,
        CancellationToken cancellationToken = default);
}

public interface IDefinitionRepository
{
    Task<StoredDefinitionRecord?> GetAsync(
        string applicationId,
        string definitionType,
        string definitionId,
        int? version = null,
        CancellationToken cancellationToken = default);

    Task<StoredDefinitionRecord?> GetByDbIdAsync(
        Guid definitionDbId,
        int? version = null,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Returns the highest-version <c>published</c> version of a definition, ignoring newer drafts.
    /// Management reads keep using <see cref="GetAsync"/> (current_version semantics).
    /// </summary>
    Task<StoredDefinitionRecord?> GetLatestPublishedAsync(
        string applicationId,
        string definitionType,
        string definitionId,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Returns the specified version only when it exists and its lifecycle status is <c>published</c>.
    /// </summary>
    Task<StoredDefinitionRecord?> GetPublishedAsync(
        string applicationId,
        string definitionType,
        string definitionId,
        int version,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Lists the highest-version <c>published</c> version of every definition in an application,
    /// ignoring newer drafts. Optionally filtered by definition type.
    /// </summary>
    Task<IReadOnlyList<StoredDefinitionRecord>> ListLatestPublishedAsync(
        string applicationId,
        string? definitionType = null,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<StoredDefinitionRecord>> ListAsync(
        string applicationId,
        string? definitionType = null,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<StoredDefinitionRecord>> ListVersionsAsync(
        string applicationId,
        string definitionType,
        string definitionId,
        CancellationToken cancellationToken = default);

    Task<StoredDefinitionRecord> CreateAsync(
        DefinitionDocument definition,
        string contentHash,
        Guid? createdBy,
        CancellationToken cancellationToken = default);

    Task<StoredDefinitionRecord> CreateVersionAsync(
        DefinitionDocument definition,
        int expectedBaseVersion,
        string contentHash,
        Guid? createdBy,
        CancellationToken cancellationToken = default);

    Task<StoredDefinitionRecord> UpdateStatusAsync(
        string applicationId,
        string definitionType,
        string definitionId,
        int version,
        string targetStatus,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Publishes an entity version and persists its computed-definition snapshot atomically.
    /// Implementations that do not support snapshot persistence may only delegate when no
    /// snapshot is supplied; a computed snapshot must never be silently discarded.
    /// </summary>
    Task<StoredDefinitionRecord> PublishWithComputedSnapshotAsync(
        string applicationId,
        string definitionType,
        string definitionId,
        int version,
        ComputedDefinitionSnapshotWriteRequest? snapshot,
        CancellationToken cancellationToken = default)
    {
        if (snapshot is not null)
            throw new NotSupportedException("This definition repository does not support atomic computed snapshot publication.");
        return UpdateStatusAsync(
            applicationId,
            definitionType,
            definitionId,
            version,
            DefinitionLifecycleStatus.Published,
            cancellationToken);
    }

    Task<ComputedDefinitionSnapshotRecord?> GetComputedDefinitionSnapshotAsync(
        string applicationId,
        string entityId,
        int version,
        CancellationToken cancellationToken = default) =>
        Task.FromResult<ComputedDefinitionSnapshotRecord?>(null);

    Task<ComputedDefinitionSnapshotRecord?> GetComputedDefinitionSnapshotByIdAsync(
        Guid snapshotId,
        CancellationToken cancellationToken = default) =>
        Task.FromResult<ComputedDefinitionSnapshotRecord?>(null);

    Task<IReadOnlyList<StoredDefinitionRecord>> ImportPackageAtomicAsync(
        ApplicationRecord application,
        IReadOnlyList<(DefinitionDocument Document, string ContentHash)> definitions,
        Guid? createdBy,
        CancellationToken cancellationToken = default);
}
