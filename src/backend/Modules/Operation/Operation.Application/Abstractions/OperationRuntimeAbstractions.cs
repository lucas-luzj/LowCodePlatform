using System.Text.Json;
using LowCodePlatform.Authorization.Contracts;
using LowCodePlatform.BusinessData.Contracts;
using LowCodePlatform.Operation.Contracts;

namespace LowCodePlatform.Operation.Application.Abstractions;

/// <summary>Server-built command for executing an operation. Principal and correlation id always
/// come from the trusted server context, never from client-supplied claims.</summary>
public sealed record OperationExecuteCommand(
    string ApplicationCode,
    OperationRequest OperationRequest,
    PrincipalContext Principal,
    string CorrelationId);

public interface IOperationRuntime
{
    Task<OperationExecutionResult> ExecuteAsync(
        OperationExecuteCommand command,
        CancellationToken cancellationToken = default);
}

public interface IOperationDefinitionRepository
{
    Task<OperationDefinitionRecord?> GetPublishedAsync(
        string applicationCode,
        string operationId,
        int? version,
        CancellationToken cancellationToken = default);

    Task<OperationDefinitionRecord?> GetCurrentAsync(
        string applicationCode,
        string operationId,
        CancellationToken cancellationToken = default);

    Task<OperationDefinitionRecord> RegisterDraftAsync(
        string applicationCode,
        OperationDefinitionDocument document,
        Guid? createdBy,
        CancellationToken cancellationToken = default);

    Task<OperationDefinitionRecord> PublishAsync(
        string applicationCode,
        string operationId,
        Guid? operatorId,
        CancellationToken cancellationToken = default);
}

/// <summary>Snapshot of a <c>business.business_record</c> row (locked or non-locking).</summary>
public sealed record OperationRecordSnapshot(
    Guid Id,
    Guid ApplicationId,
    Guid EntityId,
    long Version,
    JsonElement Data,
    Guid? OwnerDepartmentId,
    Guid? OwnerUserId,
    Guid CreatedBy);

/// <summary>Insert payload for a new <c>business.business_record</c> row created by an Operation.</summary>
public sealed record OperationRecordInsert(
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
    JsonElement Data);

/// <summary>Persistence model for <c>operation.execution</c>.</summary>
public sealed record OperationExecutionRecord(
    Guid Id,
    Guid ApplicationId,
    string OperationId,
    int OperationVersion,
    Guid PrincipalId,
    Guid? ActiveDepartmentId,
    string? TargetEntityId,
    Guid? TargetRecordId,
    string? IdempotencyKey,
    string InputHash,
    string Status,
    string? ResultCode,
    string? ResultMessage,
    JsonElement? Output,
    string CorrelationId,
    DateTimeOffset StartedAt,
    DateTimeOffset? CompletedAt,
    JsonElement RuleVersions);

/// <summary>Persistence model for <c>operation.idempotency_record</c>.</summary>
public sealed record OperationIdempotencyRecord(
    Guid Id,
    Guid ApplicationId,
    string OperationId,
    int OperationVersion,
    Guid PrincipalId,
    string IdempotencyKey,
    string InputHash,
    Guid? ActiveDepartmentId,
    Guid? TargetRecordId,
    long? ExpectedVersion,
    string RequestFingerprint,
    string Status,
    Guid ExecutionId,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    DateTimeOffset? ExpiresAt);

/// <summary>Persistence model for <c>operation.audit_event</c>.</summary>
public sealed record OperationAuditRecord(
    Guid Id,
    DateTimeOffset OccurredAt,
    Guid ExecutionId,
    Guid ApplicationId,
    string OperationId,
    int OperationVersion,
    Guid PrincipalId,
    Guid? ActiveDepartmentId,
    string? TargetEntityId,
    Guid? TargetRecordId,
    string Action,
    string Result,
    string CorrelationId,
    string InputHash,
    JsonElement RuleVersions,
    JsonElement Payload);

/// <summary>Persistence model for <c>operation.outbox_event</c>.</summary>
public sealed record OperationOutboxRecord(
    Guid Id,
    Guid ExecutionId,
    Guid ApplicationId,
    string EventType,
    string? AggregateType,
    Guid? AggregateId,
    JsonElement Payload,
    string CorrelationId,
    DateTimeOffset CreatedAt);

/// <summary>
/// Atomic persistence operations available inside a single PostgreSQL transaction.
/// Implementations live in Operation.Infrastructure; the application layer never touches Npgsql.
/// </summary>
public interface IOperationTransaction : IBusinessDataTransactionScope
{
    /// <summary>
    /// Non-locking snapshot of a non-deleted business record, used for record-authorization
    /// pre-checks before any idempotency read or replay.
    /// </summary>
    Task<OperationRecordSnapshot?> GetRecordSnapshotAsync(
        Guid applicationId,
        Guid entityId,
        Guid recordId,
        CancellationToken cancellationToken = default);

    Task<OperationRecordSnapshot?> LockRecordAsync(
        Guid applicationId,
        Guid entityId,
        Guid recordId,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Locks a business record including soft-deleted rows (used by delete idempotency replay to
    /// re-check record scope after the record was soft-deleted).
    /// </summary>
    Task<OperationRecordSnapshot?> LockRecordIncludingDeletedAsync(
        Guid applicationId,
        Guid entityId,
        Guid recordId,
        CancellationToken cancellationToken = default);

    /// <summary>Returns whether a record row exists (including soft-deleted rows).</summary>
    Task<bool> RecordExistsIncludingDeletedAsync(
        Guid applicationId,
        Guid entityId,
        Guid recordId,
        CancellationToken cancellationToken = default);

    Task<bool> UpdateRecordAsync(
        Guid recordId,
        Guid applicationId,
        Guid entityId,
        long expectedVersion,
        JsonElement data,
        Guid modifiedBy,
        DateTimeOffset modifiedAt,
        CancellationToken cancellationToken = default);

    /// <summary>Inserts a new business record (version=1, deleted_at=null).</summary>
    Task InsertRecordAsync(
        OperationRecordInsert record,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Soft-deletes a business record with optimistic version check
    /// (<c>WHERE version=@expected AND deleted_at IS NULL</c>), incrementing version by one.
    /// </summary>
    Task<bool> SoftDeleteRecordAsync(
        Guid recordId,
        Guid applicationId,
        Guid entityId,
        long expectedVersion,
        Guid deletedBy,
        DateTimeOffset deletedAt,
        CancellationToken cancellationToken = default);

    Task InsertExecutionAsync(
        OperationExecutionRecord record,
        CancellationToken cancellationToken = default);

    Task UpdateExecutionAsync(
        Guid executionId,
        string status,
        string? resultCode,
        string? resultMessage,
        JsonElement? output,
        DateTimeOffset completedAt,
        CancellationToken cancellationToken = default);

    Task<OperationExecutionRecord?> GetExecutionAsync(
        Guid executionId,
        CancellationToken cancellationToken = default);

    Task<OperationIdempotencyRecord?> FindIdempotencyByKeyAsync(
        Guid applicationId,
        string operationId,
        int operationVersion,
        Guid principalId,
        string idempotencyKey,
        CancellationToken cancellationToken = default);

    Task InsertIdempotencyAsync(
        OperationIdempotencyRecord record,
        CancellationToken cancellationToken = default);

    Task UpdateIdempotencyAsync(
        Guid id,
        string status,
        DateTimeOffset updatedAt,
        CancellationToken cancellationToken = default);

    Task InsertAuditAsync(
        OperationAuditRecord record,
        CancellationToken cancellationToken = default);

    Task<Guid?> GetAuditIdForExecutionAsync(
        Guid executionId,
        CancellationToken cancellationToken = default);

    Task InsertOutboxAsync(
        OperationOutboxRecord record,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<OperationEmittedEvent>> ListOutboxEventsAsync(
        Guid executionId,
        CancellationToken cancellationToken = default);
}

public interface IOperationTransactionRunner
{
    Task<T> ExecuteAsync<T>(
        Func<IOperationTransaction, CancellationToken, Task<T>> work,
        CancellationToken cancellationToken = default);
}

/// <summary>Context supplied to test-only fault injection hooks.</summary>
public sealed record OperationFaultContext(
    Guid ExecutionId,
    string ApplicationCode,
    string OperationId,
    int OperationVersion,
    Guid? TargetRecordId,
    Guid PrincipalId,
    string Status);

/// <summary>
/// Test fault injection seam. Production uses <see cref="NoOpOperationFaultInjector"/>.
/// </summary>
public interface IOperationFaultInjector
{
    Task BeforeAuditAsync(OperationFaultContext context, CancellationToken cancellationToken = default);

    Task BeforeOutboxAsync(OperationFaultContext context, CancellationToken cancellationToken = default);

    Task BeforeCommitAsync(OperationFaultContext context, CancellationToken cancellationToken = default);
}

public sealed class NoOpOperationFaultInjector : IOperationFaultInjector
{
    public Task BeforeAuditAsync(OperationFaultContext context, CancellationToken cancellationToken = default) =>
        Task.CompletedTask;

    public Task BeforeOutboxAsync(OperationFaultContext context, CancellationToken cancellationToken = default) =>
        Task.CompletedTask;

    public Task BeforeCommitAsync(OperationFaultContext context, CancellationToken cancellationToken = default) =>
        Task.CompletedTask;
}

/// <summary>
/// Raised by the transaction implementation when the database unique index
/// <c>uq_operation_idempotency_principal</c> rejects a concurrent idempotency claim.
/// </summary>
public sealed class IdempotencyClaimConflictException : Exception
{
    public IdempotencyClaimConflictException()
        : base("The idempotency key is already claimed by another execution.")
    {
    }

    public IdempotencyClaimConflictException(Exception innerException)
        : base("The idempotency key is already claimed by another execution.", innerException)
    {
    }
}
