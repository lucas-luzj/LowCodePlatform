using System.Data.Common;
using LowCodePlatform.BusinessData.Application.Abstractions;
using LowCodePlatform.BusinessData.Contracts;
using LowCodePlatform.Definition.Application.Abstractions;
using LowCodePlatform.Definition.Contracts;

namespace LowCodePlatform.BusinessData.UnitTests.Runtime.Fakes;

internal sealed class InMemoryApplicationRepository : IApplicationRepository
{
    private readonly Dictionary<string, ApplicationRecord> _applications = new(StringComparer.Ordinal);

    public void Add(ApplicationRecord record) => _applications[record.ApplicationCode] = record;

    public Task<ApplicationRecord?> GetByCodeAsync(string applicationCode, CancellationToken cancellationToken = default) =>
        Task.FromResult(_applications.TryGetValue(applicationCode, out var record) ? record : null);

    public Task<ApplicationRecord?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default) =>
        Task.FromResult(_applications.Values.FirstOrDefault(record => record.Id == id));

    public Task<IReadOnlyList<ApplicationRecord>> ListAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<ApplicationRecord>>(
            _applications.Values.OrderBy(record => record.ApplicationCode, StringComparer.Ordinal).ToList());

    public Task<ApplicationRecord> CreateAsync(
        string applicationCode,
        string displayName,
        string? description,
        Guid? createdBy,
        CancellationToken cancellationToken = default) =>
        throw new NotSupportedException("In-memory application repository does not support CreateAsync.");

    public Task<ApplicationRecord?> UpdateAsync(
        string applicationCode,
        string displayName,
        string? description,
        string? status,
        Guid? modifiedBy,
        CancellationToken cancellationToken = default) =>
        throw new NotSupportedException("In-memory application repository does not support UpdateAsync.");
}

internal sealed class InMemoryDefinitionRepository : IDefinitionRepository
{
    private readonly List<StoredDefinitionRecord> _records = [];

    public void Add(StoredDefinitionRecord record) => _records.Add(record);

    public IReadOnlyList<StoredDefinitionRecord> All => _records;

    public Task<StoredDefinitionRecord?> GetAsync(
        string applicationId,
        string definitionType,
        string definitionId,
        int? version = null,
        CancellationToken cancellationToken = default)
    {
        var candidates = _records
            .Where(record => string.Equals(record.ApplicationId, applicationId, StringComparison.Ordinal)
                && string.Equals(record.DefinitionType, definitionType, StringComparison.Ordinal)
                && string.Equals(record.DefinitionId, definitionId, StringComparison.Ordinal))
            .ToList();
        if (candidates.Count == 0)
        {
            return Task.FromResult<StoredDefinitionRecord?>(null);
        }

        if (version.HasValue)
        {
            return Task.FromResult(candidates.FirstOrDefault(record => record.Version == version.Value));
        }

        var currentVersion = candidates.Max(record => record.Version);
        return Task.FromResult(candidates.FirstOrDefault(record => record.Version == currentVersion));
    }

    public Task<StoredDefinitionRecord?> GetByDbIdAsync(
        Guid definitionDbId,
        int? version = null,
        CancellationToken cancellationToken = default)
    {
        var match = _records.FirstOrDefault(record => record.Id == definitionDbId);
        if (match is null)
        {
            return Task.FromResult<StoredDefinitionRecord?>(null);
        }

        return GetAsync(match.ApplicationId, match.DefinitionType, match.DefinitionId, version, cancellationToken);
    }

    public Task<StoredDefinitionRecord?> GetLatestPublishedAsync(
        string applicationId,
        string definitionType,
        string definitionId,
        CancellationToken cancellationToken = default)
    {
        var published = _records
            .Where(record => string.Equals(record.ApplicationId, applicationId, StringComparison.Ordinal)
                && string.Equals(record.DefinitionType, definitionType, StringComparison.Ordinal)
                && string.Equals(record.DefinitionId, definitionId, StringComparison.Ordinal)
                && string.Equals(record.Status, DefinitionLifecycleStatus.Published, StringComparison.Ordinal))
            .OrderByDescending(record => record.Version)
            .FirstOrDefault();
        return Task.FromResult<StoredDefinitionRecord?>(published);
    }

    public Task<StoredDefinitionRecord?> GetPublishedAsync(
        string applicationId,
        string definitionType,
        string definitionId,
        int version,
        CancellationToken cancellationToken = default)
    {
        var published = _records.FirstOrDefault(record =>
            string.Equals(record.ApplicationId, applicationId, StringComparison.Ordinal)
            && string.Equals(record.DefinitionType, definitionType, StringComparison.Ordinal)
            && string.Equals(record.DefinitionId, definitionId, StringComparison.Ordinal)
            && record.Version == version
            && string.Equals(record.Status, DefinitionLifecycleStatus.Published, StringComparison.Ordinal));
        return Task.FromResult<StoredDefinitionRecord?>(published);
    }

    public Task<IReadOnlyList<StoredDefinitionRecord>> ListLatestPublishedAsync(
        string applicationId,
        string? definitionType = null,
        CancellationToken cancellationToken = default)
    {
        var list = _records
            .Where(record => string.Equals(record.ApplicationId, applicationId, StringComparison.Ordinal)
                && (definitionType is null || string.Equals(record.DefinitionType, definitionType, StringComparison.Ordinal))
                && string.Equals(record.Status, DefinitionLifecycleStatus.Published, StringComparison.Ordinal))
            .GroupBy(record => (record.DefinitionType, record.DefinitionId))
            .Select(group => group.OrderByDescending(record => record.Version).First())
            .OrderBy(record => record.DefinitionType, StringComparer.Ordinal)
            .ThenBy(record => record.DefinitionId, StringComparer.Ordinal)
            .ToList();
        return Task.FromResult<IReadOnlyList<StoredDefinitionRecord>>(list);
    }

    public Task<IReadOnlyList<StoredDefinitionRecord>> ListAsync(
        string applicationId,
        string? definitionType = null,
        CancellationToken cancellationToken = default)
    {
        var list = _records
            .Where(record => string.Equals(record.ApplicationId, applicationId, StringComparison.Ordinal)
                && (definitionType is null || string.Equals(record.DefinitionType, definitionType, StringComparison.Ordinal)))
            .GroupBy(record => (record.DefinitionType, record.DefinitionId))
            .Select(group => group.OrderByDescending(record => record.Version).First())
            .OrderBy(record => record.DefinitionType, StringComparer.Ordinal)
            .ThenBy(record => record.DefinitionId, StringComparer.Ordinal)
            .ToList();
        return Task.FromResult<IReadOnlyList<StoredDefinitionRecord>>(list);
    }

    public Task<IReadOnlyList<StoredDefinitionRecord>> ListVersionsAsync(
        string applicationId,
        string definitionType,
        string definitionId,
        CancellationToken cancellationToken = default)
    {
        var list = _records
            .Where(record => string.Equals(record.ApplicationId, applicationId, StringComparison.Ordinal)
                && string.Equals(record.DefinitionType, definitionType, StringComparison.Ordinal)
                && string.Equals(record.DefinitionId, definitionId, StringComparison.Ordinal))
            .OrderBy(record => record.Version)
            .ToList();
        return Task.FromResult<IReadOnlyList<StoredDefinitionRecord>>(list);
    }

    public Task<StoredDefinitionRecord> CreateAsync(
        DefinitionDocument definition,
        string contentHash,
        Guid? createdBy,
        CancellationToken cancellationToken = default) =>
        throw new NotSupportedException("In-memory definition repository does not support CreateAsync.");

    public Task<StoredDefinitionRecord> CreateVersionAsync(
        DefinitionDocument definition,
        int expectedBaseVersion,
        string contentHash,
        Guid? createdBy,
        CancellationToken cancellationToken = default) =>
        throw new NotSupportedException("In-memory definition repository does not support CreateVersionAsync.");

    public Task<StoredDefinitionRecord> UpdateStatusAsync(
        string applicationId,
        string definitionType,
        string definitionId,
        int version,
        string targetStatus,
        CancellationToken cancellationToken = default) =>
        throw new NotSupportedException("In-memory definition repository does not support UpdateStatusAsync.");

    public Task<IReadOnlyList<StoredDefinitionRecord>> ImportPackageAtomicAsync(
        ApplicationRecord application,
        IReadOnlyList<(DefinitionDocument Document, string ContentHash)> definitions,
        Guid? createdBy,
        CancellationToken cancellationToken = default) =>
        throw new NotSupportedException("In-memory definition repository does not support ImportPackageAtomicAsync.");
}

internal sealed class InMemoryStorageMappingRepository : IStorageMappingRepository
{
    private readonly List<StorageMapping> _mappings = [];

    public int SaveCallCount { get; private set; }

    public IBusinessDataTransactionScope? LastProvisioningScope { get; private set; }

    public bool ConflictOnNextSave { get; set; }

    public Guid? ConcurrentWinnerMappingId { get; set; }

    public IReadOnlyList<StorageMapping> All => _mappings;

    public Task AcquireProvisioningLockAsync(
        Guid applicationId,
        Guid entityId,
        IBusinessDataTransactionScope transaction,
        CancellationToken cancellationToken = default)
    {
        LastProvisioningScope = transaction;
        return Task.CompletedTask;
    }

    public Task<StorageMapping?> GetByEntityAndDefinitionVersionAsync(
        Guid applicationId,
        Guid entityId,
        int definitionVersion,
        CancellationToken cancellationToken = default, IBusinessDataTransactionScope? transaction = null) =>
        Task.FromResult(_mappings.FirstOrDefault(mapping => mapping.ApplicationId == applicationId
            && mapping.EntityId == entityId
            && mapping.DefinitionVersion == definitionVersion));

    public Task<StorageMapping?> GetActiveByEntityAsync(
        Guid applicationId,
        Guid entityId,
        CancellationToken cancellationToken = default,
        IBusinessDataTransactionScope? transaction = null) =>
        Task.FromResult(_mappings
            .Where(mapping => mapping.ApplicationId == applicationId
                && mapping.EntityId == entityId
                && mapping.Status == StorageMappingStatus.Active)
            .OrderByDescending(mapping => mapping.MappingVersion)
            .FirstOrDefault());

    public Task<int> GetNextMappingVersionAsync(
        Guid applicationId,
        Guid entityId,
        CancellationToken cancellationToken = default,
        IBusinessDataTransactionScope? transaction = null)
    {
        var max = _mappings
            .Where(mapping => mapping.ApplicationId == applicationId && mapping.EntityId == entityId)
            .Select(mapping => mapping.MappingVersion)
            .DefaultIfEmpty(0)
            .Max();
        return Task.FromResult(max + 1);
    }

    public Task<StorageMapping> SaveAsync(
        StorageMapping mapping,
        Guid createdBy,
        CancellationToken cancellationToken = default,
        IBusinessDataTransactionScope? transaction = null)
    {
        ArgumentNullException.ThrowIfNull(mapping);
        SaveCallCount++;

        if (ConflictOnNextSave)
        {
            ConflictOnNextSave = false;
            var winner = ConcurrentWinnerMappingId.HasValue
                ? mapping with { MappingId = ConcurrentWinnerMappingId.Value }
                : mapping;
            _mappings.Add(winner);
            throw BusinessDataException.Conflict(
                BusinessDataErrorCodes.StorageMappingVersionMismatch,
                $"A storage mapping for entity '{mapping.EntityId}' and definition version {mapping.DefinitionVersion} already exists.");
        }

        var duplicate = _mappings.Any(existing => existing.ApplicationId == mapping.ApplicationId
            && existing.EntityId == mapping.EntityId
            && (existing.DefinitionVersion == mapping.DefinitionVersion || existing.MappingVersion == mapping.MappingVersion));
        if (duplicate)
        {
            throw BusinessDataException.Conflict(
                BusinessDataErrorCodes.StorageMappingVersionMismatch,
                $"A storage mapping for entity '{mapping.EntityId}' and definition version {mapping.DefinitionVersion} already exists.");
        }

        _mappings.Add(mapping);
        return Task.FromResult(mapping);
    }

    public Task DeprecateAsync(Guid mappingId, CancellationToken cancellationToken = default, IBusinessDataTransactionScope? transaction = null)
    {
        var index = _mappings.FindIndex(mapping => mapping.MappingId == mappingId);
        if (index < 0)
        {
            throw BusinessDataException.NotFound(
                BusinessDataErrorCodes.StorageMappingNotFound,
                $"Storage mapping '{mappingId}' was not found.");
        }

        _mappings[index] = _mappings[index] with { Status = StorageMappingStatus.Deprecated };
        return Task.CompletedTask;
    }
}

internal sealed class InMemoryBusinessRecordRepository : IBusinessRecordRepository
{
    private readonly record struct RecordKey(Guid ApplicationId, Guid EntityId, Guid Id);

    private readonly Dictionary<RecordKey, BusinessRecordEntity> _records = [];

    /// <summary>
    /// Test hook that simulates a repository returning a record regardless of application/entity
    /// identity so the runtime's defensive identity checks can be exercised.
    /// </summary>
    public bool LeakAcrossIdentity { get; set; }

    public Action? BeforeUpdate { get; set; }

    public Action? BeforeSoftDelete { get; set; }

    public IReadOnlyList<BusinessRecordEntity> All => _records.Values.ToList();

    public IBusinessDataTransactionScope? LastWriteScope { get; private set; }

    public Action TakeSnapshot()
    {
        var copy = new Dictionary<RecordKey, BusinessRecordEntity>(_records);
        return () =>
        {
            _records.Clear();
            foreach (var pair in copy)
            {
                _records[pair.Key] = pair.Value;
            }
        };
    }

    public void Put(BusinessRecordEntity record) =>
        _records[new RecordKey(record.ApplicationId, record.EntityId, record.Id)] = record;

    public Task<BusinessRecordEntity?> GetAsync(
        RecordIdentity identity,
        bool includeDeleted = false,
        IBusinessDataTransactionScope? transaction = null,
        CancellationToken cancellationToken = default)
    {
        BusinessRecordEntity? record;
        if (LeakAcrossIdentity)
        {
            record = _records.Values.FirstOrDefault(candidate => candidate.Id == identity.RecordId);
        }
        else
        {
            _records.TryGetValue(new RecordKey(identity.ApplicationId, identity.EntityId, identity.RecordId), out record);
        }

        if (record is null || (!includeDeleted && record.DeletedAt is not null))
        {
            return Task.FromResult<BusinessRecordEntity?>(null);
        }

        return Task.FromResult<BusinessRecordEntity?>(record);
    }

    public Task InsertAsync(
        BusinessRecordEntity record,
        IBusinessDataTransactionScope transaction,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(record);
        ArgumentNullException.ThrowIfNull(transaction);
        LastWriteScope = transaction;

        var key = new RecordKey(record.ApplicationId, record.EntityId, record.Id);
        if (!_records.TryAdd(key, record))
        {
            throw BusinessDataException.Conflict(
                BusinessDataErrorCodes.RecordUniqueConstraintViolation,
                $"Record '{record.Id}' already exists.");
        }

        return Task.CompletedTask;
    }

    public Task<bool> UpdateAsync(
        BusinessRecordEntity record,
        long expectedVersion,
        IBusinessDataTransactionScope transaction,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(record);
        ArgumentNullException.ThrowIfNull(transaction);

        BeforeUpdate?.Invoke();
        var key = new RecordKey(record.ApplicationId, record.EntityId, record.Id);
        if (!_records.TryGetValue(key, out var existing)
            || existing.DeletedAt is not null
            || existing.Version != expectedVersion)
        {
            return Task.FromResult(false);
        }

        _records[key] = record with { Version = expectedVersion + 1 };
        return Task.FromResult(true);
    }

    public Task<bool> SoftDeleteAsync(
        RecordIdentity identity,
        long expectedVersion,
        Guid deletedBy,
        DateTimeOffset deletedAt,
        IBusinessDataTransactionScope transaction,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(identity);
        ArgumentNullException.ThrowIfNull(transaction);

        BeforeSoftDelete?.Invoke();
        var key = new RecordKey(identity.ApplicationId, identity.EntityId, identity.RecordId);
        if (!_records.TryGetValue(key, out var existing)
            || existing.DeletedAt is not null
            || existing.Version != expectedVersion)
        {
            return Task.FromResult(false);
        }

        _records[key] = existing with
        {
            DeletedAt = deletedAt,
            DeletedBy = deletedBy,
            ModifiedAt = deletedAt,
            ModifiedBy = deletedBy,
            Version = expectedVersion + 1
        };
        return Task.FromResult(true);
    }

    public Task<int> CountActiveReferencesAsync(
        Guid applicationId,
        Guid targetEntityId,
        string targetFieldId,
        Guid referencedRecordId,
        IBusinessDataTransactionScope? transaction = null,
        CancellationToken cancellationToken = default) =>
        Task.FromResult(_records.Values.Count(record => IsActiveReference(record, applicationId, targetEntityId, targetFieldId, referencedRecordId)));

    public Task<IReadOnlyList<BusinessRecordEntity>> ListActiveByReferenceAsync(
        Guid applicationId,
        Guid targetEntityId,
        string targetFieldId,
        Guid referencedRecordId,
        IBusinessDataTransactionScope? transaction = null,
        CancellationToken cancellationToken = default)
    {
        var matches = _records.Values
            .Where(record => IsActiveReference(record, applicationId, targetEntityId, targetFieldId, referencedRecordId))
            .OrderBy(record => record.CreatedAt)
            .ThenBy(record => record.Id)
            .ToList();
        return Task.FromResult<IReadOnlyList<BusinessRecordEntity>>(matches);
    }

    private static bool IsActiveReference(
        BusinessRecordEntity record,
        Guid applicationId,
        Guid targetEntityId,
        string targetFieldId,
        Guid referencedRecordId) =>
        record.ApplicationId == applicationId
        && record.EntityId == targetEntityId
        && record.DeletedAt is null
        && record.Data.ValueKind == System.Text.Json.JsonValueKind.Object
        && record.Data.TryGetProperty(targetFieldId, out var value)
        && value.ValueKind == System.Text.Json.JsonValueKind.String
        && string.Equals(value.GetString(), referencedRecordId.ToString("D"), StringComparison.Ordinal);
}

internal sealed class InMemoryRecordRelationRepository : IRecordRelationRepository
{
    private readonly List<RecordRelationResult> _relations = [];

    public IReadOnlyList<RecordRelationResult> All => _relations.ToList();

    public Action TakeSnapshot()
    {
        var copy = new List<RecordRelationResult>(_relations);
        return () =>
        {
            _relations.Clear();
            _relations.AddRange(copy);
        };
    }

    public Task<RecordRelationResult> InsertAsync(
        Guid applicationId,
        Guid relationshipId,
        Guid sourceRecordId,
        Guid targetRecordId,
        Guid createdBy,
        DateTimeOffset createdAt,
        IBusinessDataTransactionScope transaction,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(transaction);
        if (_relations.Any(relation => relation.RelationshipId == relationshipId
            && relation.SourceRecordId == sourceRecordId
            && relation.TargetRecordId == targetRecordId))
        {
            throw BusinessDataException.Conflict(
                BusinessDataErrorCodes.RelationshipDuplicate,
                $"Relation ({relationshipId}, {sourceRecordId} -> {targetRecordId}) already exists.");
        }

        var result = new RecordRelationResult(
            Id: Guid.NewGuid(),
            ApplicationId: applicationId,
            RelationshipId: relationshipId,
            SourceRecordId: sourceRecordId,
            TargetRecordId: targetRecordId,
            CreatedAt: createdAt,
            CreatedBy: createdBy);
        _relations.Add(result);
        return Task.FromResult(result);
    }

    public Task<bool> DeleteAsync(
        Guid applicationId,
        Guid relationshipId,
        Guid sourceRecordId,
        Guid targetRecordId,
        IBusinessDataTransactionScope transaction,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(transaction);
        var removed = _relations.RemoveAll(relation => relation.ApplicationId == applicationId
            && relation.RelationshipId == relationshipId
            && relation.SourceRecordId == sourceRecordId
            && relation.TargetRecordId == targetRecordId);
        return Task.FromResult(removed > 0);
    }

    public Task<IReadOnlyList<RecordRelationResult>> ListBySourceAsync(
        Guid applicationId,
        Guid relationshipId,
        Guid sourceRecordId,
        IBusinessDataTransactionScope? transaction = null,
        CancellationToken cancellationToken = default)
    {
        var results = _relations
            .Where(relation => relation.ApplicationId == applicationId
                && relation.RelationshipId == relationshipId
                && relation.SourceRecordId == sourceRecordId)
            .OrderBy(relation => relation.CreatedAt)
            .ThenBy(relation => relation.Id)
            .ToList();
        return Task.FromResult<IReadOnlyList<RecordRelationResult>>(results);
    }

    public Task<IReadOnlyList<RecordRelationResult>> ListByTargetAsync(
        Guid applicationId,
        Guid relationshipId,
        Guid targetRecordId,
        IBusinessDataTransactionScope? transaction = null,
        CancellationToken cancellationToken = default)
    {
        var results = _relations
            .Where(relation => relation.ApplicationId == applicationId
                && relation.RelationshipId == relationshipId
                && relation.TargetRecordId == targetRecordId)
            .OrderBy(relation => relation.CreatedAt)
            .ThenBy(relation => relation.Id)
            .ToList();
        return Task.FromResult<IReadOnlyList<RecordRelationResult>>(results);
    }
}

internal sealed class InMemoryTransactionManager : IBusinessTransactionManager
{
    private readonly List<Func<Action>> _snapshotFactories = [];

    public int ExecuteCount { get; private set; }

    public int CommitCount { get; private set; }

    public int RollbackCount { get; private set; }

    public IBusinessTransaction? LastTransaction { get; private set; }

    public void Register(Func<Action> snapshotFactory) => _snapshotFactories.Add(snapshotFactory);

    public async Task<T> ExecuteAsync<T>(
        Func<IBusinessTransaction, CancellationToken, Task<T>> operation,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(operation);
        ExecuteCount++;
        var restores = _snapshotFactories.Select(factory => factory()).ToList();
        var transaction = new InMemoryBusinessTransaction();
        LastTransaction = transaction;
        try
        {
            var result = await operation(transaction, cancellationToken).ConfigureAwait(false);
            CommitCount++;
            return result;
        }
        catch
        {
            foreach (var restore in restores)
            {
                restore();
            }

            RollbackCount++;
            throw;
        }
    }

    private sealed class InMemoryBusinessTransaction : IBusinessTransaction
    {
        DbConnection IBusinessDataTransactionScope.Connection =>
            throw new NotSupportedException("In-memory BusinessData transactions do not expose ADO.NET connections.");

        DbTransaction IBusinessDataTransactionScope.Transaction =>
            throw new NotSupportedException("In-memory BusinessData transactions do not expose ADO.NET transactions.");

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}

internal sealed class FakeTimeProvider : TimeProvider
{
    private DateTimeOffset _utcNow;

    public FakeTimeProvider(DateTimeOffset? start = null) =>
        _utcNow = start ?? new DateTimeOffset(2026, 12, 27, 8, 0, 0, TimeSpan.Zero);

    public override DateTimeOffset GetUtcNow() => _utcNow;

    public void Set(DateTimeOffset value) => _utcNow = value;

    public void Advance(TimeSpan delta) => _utcNow = _utcNow.Add(delta);
}
