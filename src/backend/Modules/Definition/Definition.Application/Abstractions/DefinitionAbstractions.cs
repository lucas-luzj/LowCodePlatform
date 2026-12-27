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

    Task<IReadOnlyList<StoredDefinitionRecord>> ImportPackageAtomicAsync(
        ApplicationRecord application,
        IReadOnlyList<(DefinitionDocument Document, string ContentHash)> definitions,
        Guid? createdBy,
        CancellationToken cancellationToken = default);
}
