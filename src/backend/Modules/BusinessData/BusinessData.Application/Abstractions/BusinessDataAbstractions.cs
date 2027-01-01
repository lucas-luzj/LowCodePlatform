using System.Text.Json;
using LowCodePlatform.BusinessData.Contracts;
using LowCodePlatform.Definition.Contracts;
using LowCodePlatform.Definition.Domain.FieldTypes;

namespace LowCodePlatform.BusinessData.Application.Abstractions;

public enum BusinessValidationMode
{
    Create,
    Update
}

/// <summary>
/// Persistence model for a row in <c>business.business_record</c>.
/// </summary>
public sealed record BusinessRecordEntity(
    Guid Id,
    Guid ApplicationId,
    Guid EntityId,
    int DefinitionVersion,
    int MappingVersion,
    Guid? OwnerDepartmentId,
    Guid? OwnerUserId,
    Guid CreatedBy,
    DateTimeOffset CreatedAt,
    Guid ModifiedBy,
    DateTimeOffset ModifiedAt,
    DateTimeOffset? DeletedAt,
    Guid? DeletedBy,
    long Version,
    JsonElement Data);

/// <summary>
/// Resolved published entity definition paired with its DB UUIDs and outgoing/incoming relationships.
/// </summary>
public sealed record ResolvedEntityDefinition(
    Guid ApplicationDbId,
    string ApplicationCode,
    Guid EntityDbId,
    string EntityCode,
    int DefinitionVersion,
    string Status,
    StoredDefinitionRecord EntityRecord,
    IReadOnlyList<StoredDefinitionRecord> Relationships);

public sealed record ResolvedRelationshipDefinition(
    Guid ApplicationDbId,
    string ApplicationCode,
    Guid RelationshipDbId,
    string RelationshipCode,
    int DefinitionVersion,
    string Status,
    string RelationshipType,
    string SourceEntityCode,
    Guid SourceEntityDbId,
    string TargetEntityCode,
    Guid TargetEntityDbId,
    string? TargetFieldId,
    string Ownership,
    string DeletePolicy,
    StoredDefinitionRecord RelationshipRecord);

/// <summary>
/// Opaque transaction scope managed by <see cref="IBusinessTransactionManager"/>.
/// Upper layers never access NpgsqlConnection or NpgsqlTransaction directly.
/// </summary>
public interface IBusinessTransaction : IBusinessDataTransactionScope, IAsyncDisposable
{
}

public interface IBusinessTransactionManager
{
    Task<T> ExecuteAsync<T>(
        Func<IBusinessTransaction, CancellationToken, Task<T>> operation,
        CancellationToken cancellationToken = default);
}

public interface IRecordIdentityResolver
{
    Task<ResolvedEntityDefinition> ResolvePublishedEntityAsync(
        string applicationCode,
        string entityCode,
        int? version = null,
        CancellationToken cancellationToken = default);

    Task<ResolvedRelationshipDefinition> ResolvePublishedRelationshipAsync(
        string applicationCode,
        string relationshipCode,
        CancellationToken cancellationToken = default);
}

public sealed record StorageMappingCompilationContext(
    Guid MappingId,
    int MappingVersion,
    Guid ApplicationDbId,
    Guid EntityDbId,
    StoredDefinitionRecord EntityDefinition,
    IReadOnlyList<StoredDefinitionRecord> Relationships,
    IFieldTypeRegistry FieldTypes,
    string CompilerVersion = BusinessDataContractConstants.CompilerVersion);

public interface IStorageMappingCompiler
{
    StorageMappingCompilationResult Compile(StorageMappingCompilationContext context);
}

public interface IStorageMappingRepository
{
    Task AcquireProvisioningLockAsync(
        Guid applicationId,
        Guid entityId,
        IBusinessDataTransactionScope transaction,
        CancellationToken cancellationToken = default);

    Task<StorageMapping?> GetByEntityAndDefinitionVersionAsync(
        Guid applicationId,
        Guid entityId,
        int definitionVersion,
        CancellationToken cancellationToken = default,
        IBusinessDataTransactionScope? transaction = null);

    Task<StorageMapping?> GetActiveByEntityAsync(
        Guid applicationId,
        Guid entityId,
        CancellationToken cancellationToken = default,
        IBusinessDataTransactionScope? transaction = null);

    Task<int> GetNextMappingVersionAsync(
        Guid applicationId,
        Guid entityId,
        CancellationToken cancellationToken = default,
        IBusinessDataTransactionScope? transaction = null);

    Task<StorageMapping> SaveAsync(
        StorageMapping mapping,
        Guid createdBy,
        CancellationToken cancellationToken = default,
        IBusinessDataTransactionScope? transaction = null);

    Task DeprecateAsync(
        Guid mappingId,
        CancellationToken cancellationToken = default,
        IBusinessDataTransactionScope? transaction = null);
}

public interface IStorageMappingResolver
{
    /// <summary>
    /// Explicit provisioning point (write path only): returns the mapping bound to the entity
    /// definition version, compiling and persisting it on first use.
    /// </summary>
    Task<StorageMapping> ResolveOrCompileAsync(
        ResolvedEntityDefinition entity,
        IBusinessExecutionContext context,
        CancellationToken cancellationToken = default,
        IBusinessDataTransactionScope? transaction = null);

    /// <summary>
    /// Pure read: returns the already persisted mapping bound to
    /// <c>(applicationId, entityId, definitionVersion)</c>, or null when not provisioned.
    /// Never compiles and never writes; safe for historical/read paths.
    /// </summary>
    Task<StorageMapping?> ResolveExistingAsync(
        ResolvedEntityDefinition entity,
        CancellationToken cancellationToken = default,
        IBusinessDataTransactionScope? transaction = null);
}

public interface IBusinessValueValidator
{
    ValidationResult Validate(
        StoredDefinitionRecord entityDefinition,
        JsonElement data,
        BusinessValidationMode mode,
        out JsonElement normalizedData);
}

public interface IBusinessRecordRepository
{
    Task<BusinessRecordEntity?> GetAsync(
        RecordIdentity identity,
        bool includeDeleted = false,
        IBusinessDataTransactionScope? transaction = null,
        CancellationToken cancellationToken = default);

    Task InsertAsync(
        BusinessRecordEntity record,
        IBusinessDataTransactionScope transaction,
        CancellationToken cancellationToken = default);

    Task<bool> UpdateAsync(
        BusinessRecordEntity record,
        long expectedVersion,
        IBusinessDataTransactionScope transaction,
        CancellationToken cancellationToken = default);

    Task<bool> SoftDeleteAsync(
        RecordIdentity identity,
        long expectedVersion,
        Guid deletedBy,
        DateTimeOffset deletedAt,
        IBusinessDataTransactionScope transaction,
        CancellationToken cancellationToken = default);

    Task<int> CountActiveReferencesAsync(
        Guid applicationId,
        Guid targetEntityId,
        string targetFieldId,
        Guid referencedRecordId,
        IBusinessDataTransactionScope? transaction = null,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<BusinessRecordEntity>> ListActiveByReferenceAsync(
        Guid applicationId,
        Guid targetEntityId,
        string targetFieldId,
        Guid referencedRecordId,
        IBusinessDataTransactionScope? transaction = null,
        CancellationToken cancellationToken = default);
}

public interface IRecordRelationRepository
{
    Task<RecordRelationResult> InsertAsync(
        Guid applicationId,
        Guid relationshipId,
        Guid sourceRecordId,
        Guid targetRecordId,
        Guid createdBy,
        DateTimeOffset createdAt,
        IBusinessDataTransactionScope transaction,
        CancellationToken cancellationToken = default);

    Task<bool> DeleteAsync(
        Guid applicationId,
        Guid relationshipId,
        Guid sourceRecordId,
        Guid targetRecordId,
        IBusinessDataTransactionScope transaction,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<RecordRelationResult>> ListBySourceAsync(
        Guid applicationId,
        Guid relationshipId,
        Guid sourceRecordId,
        IBusinessDataTransactionScope? transaction = null,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<RecordRelationResult>> ListByTargetAsync(
        Guid applicationId,
        Guid relationshipId,
        Guid targetRecordId,
        IBusinessDataTransactionScope? transaction = null,
        CancellationToken cancellationToken = default);
}

public interface IStorageIndexRepository
{
    Task<IReadOnlyList<StorageIndexRecord>> ListByEntityAsync(
        Guid applicationId,
        Guid entityId,
        CancellationToken cancellationToken = default);

    Task<StorageIndexRecord> UpsertPlanAsync(
        StorageIndexRecord index,
        CancellationToken cancellationToken = default);

    Task UpdateStatusAsync(
        Guid indexId,
        StorageIndexStatus status,
        string? diagnosticCode,
        string? diagnosticMessage,
        DateTimeOffset? appliedAt,
        CancellationToken cancellationToken = default);
}

public interface IStorageIndexCompiler
{
    Task<IReadOnlyList<StorageIndexRecord>> ApplyIndexesAsync(
        StorageMapping mapping,
        CancellationToken cancellationToken = default);
}

// Commands & Queries for IBusinessDataRuntime
public sealed record CreateRecordCommand(
    string ApplicationCode,
    string EntityCode,
    JsonElement Data,
    IReadOnlyDictionary<string, IReadOnlyList<JsonElement>>? Children,
    IBusinessExecutionContext Context);

public sealed record GetRecordQuery(
    string ApplicationCode,
    string EntityCode,
    Guid RecordId,
    IBusinessExecutionContext Context);

public sealed record UpdateRecordCommand(
    string ApplicationCode,
    string EntityCode,
    Guid RecordId,
    long ExpectedVersion,
    JsonElement Data,
    IBusinessExecutionContext Context);

public sealed record DeleteRecordCommand(
    string ApplicationCode,
    string EntityCode,
    Guid RecordId,
    long ExpectedVersion,
    IBusinessExecutionContext Context);

public sealed record CreateRelationCommand(
    string ApplicationCode,
    string RelationshipCode,
    Guid SourceRecordId,
    Guid TargetRecordId,
    IBusinessExecutionContext Context);

public sealed record DeleteRelationCommand(
    string ApplicationCode,
    string RelationshipCode,
    Guid SourceRecordId,
    Guid TargetRecordId,
    IBusinessExecutionContext Context);

public sealed record ListRelationsQuery(
    string ApplicationCode,
    string RelationshipCode,
    Guid SourceRecordId,
    IBusinessExecutionContext Context);

/// <summary>
/// Transaction-enlistment port for trusted application runtimes such as Operation.
/// BusinessData remains the sole owner of validation, reference normalization, storage mapping,
/// relationship/delete policy and physical record persistence. The caller owns the supplied
/// transaction and is the only layer allowed to commit or roll it back.
/// </summary>
public interface IBusinessDataWritePort
{
    Task<BusinessRecordResult> CreateInTransactionAsync(
        ResolvedEntityDefinition entity,
        CreateRecordCommand command,
        Guid recordId,
        IBusinessDataTransactionScope transaction,
        CancellationToken cancellationToken = default);

    Task<BusinessRecordResult> UpdateInTransactionAsync(
        ResolvedEntityDefinition entity,
        UpdateRecordCommand command,
        IBusinessDataTransactionScope transaction,
        CancellationToken cancellationToken = default);

    Task DeleteInTransactionAsync(
        ResolvedEntityDefinition entity,
        DeleteRecordCommand command,
        IBusinessDataTransactionScope transaction,
        CancellationToken cancellationToken = default);

    Task<RecordRelationResult> CreateRelationInTransactionAsync(
        ResolvedRelationshipDefinition relationship,
        CreateRelationCommand command,
        IBusinessDataTransactionScope transaction,
        CancellationToken cancellationToken = default);

    Task DeleteRelationInTransactionAsync(
        ResolvedRelationshipDefinition relationship,
        DeleteRelationCommand command,
        IBusinessDataTransactionScope transaction,
        CancellationToken cancellationToken = default);
}

public interface IBusinessDataRuntime
{
    Task<BusinessRecordResult> CreateAsync(
        CreateRecordCommand command,
        CancellationToken cancellationToken = default);

    Task<BusinessRecordResult> GetAsync(
        GetRecordQuery query,
        CancellationToken cancellationToken = default);

    Task<BusinessRecordResult> UpdateAsync(
        UpdateRecordCommand command,
        CancellationToken cancellationToken = default);

    Task DeleteAsync(
        DeleteRecordCommand command,
        CancellationToken cancellationToken = default);

    Task<RecordRelationResult> CreateRelationAsync(
        CreateRelationCommand command,
        CancellationToken cancellationToken = default);

    Task DeleteRelationAsync(
        DeleteRelationCommand command,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<RecordRelationResult>> ListRelationsAsync(
        ListRelationsQuery query,
        CancellationToken cancellationToken = default);
}
