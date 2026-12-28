using LowCodePlatform.Operation.Contracts;

namespace LowCodePlatform.Operation.Domain.Operations;

/// <summary>Existing idempotency record loaded from operation.idempotency_record.</summary>
public sealed record IdempotencyRecordSnapshot(
    string OperationId,
    int OperationVersion,
    string IdempotencyKey,
    string InputHash,
    string Status,
    Guid ExecutionId,
    Guid PrincipalId,
    Guid? ActiveDepartmentId,
    Guid? TargetRecordId,
    long? ExpectedVersion,
    string RequestFingerprint);

public enum IdempotencyDecisionKind
{
    ExecuteNew,
    ReplayExisting,
    ConflictOperationMismatch,
    ConflictRequestFingerprintMismatch,
    InProgress
}

public sealed record IdempotencyDecision(IdempotencyDecisionKind Kind, string? ErrorCode, string? Reason)
{
    public bool ShouldExecute => Kind == IdempotencyDecisionKind.ExecuteNew;

    public bool IsReplay => Kind == IdempotencyDecisionKind.ReplayExisting;

    public bool IsConflict => Kind is IdempotencyDecisionKind.ConflictOperationMismatch
        or IdempotencyDecisionKind.ConflictRequestFingerprintMismatch;
}

/// <summary>
/// Evaluates idempotency semantics using the principal-scoped record as source of truth:
/// same key + same operation/version + same request fingerprint replays the existing execution;
/// same key with different operation/version or different request fingerprint is a conflict;
/// an execution still in progress returns InProgress.
/// </summary>
public static class OperationIdempotencyEvaluator
{
    public static IdempotencyDecision Evaluate(
        IdempotencyRecordSnapshot? existing,
        string operationId,
        int operationVersion,
        string idempotencyKey,
        string requestFingerprint)
    {
        if (existing is null)
        {
            return new IdempotencyDecision(IdempotencyDecisionKind.ExecuteNew, null, null);
        }

        if (!string.Equals(existing.OperationId, operationId, StringComparison.Ordinal)
            || existing.OperationVersion != operationVersion
            || !string.Equals(existing.IdempotencyKey, idempotencyKey, StringComparison.Ordinal))
        {
            return new IdempotencyDecision(
                IdempotencyDecisionKind.ConflictOperationMismatch,
                OperationErrorCodes.IdempotencyConflict,
                "Idempotency key was already used for a different operation or operation version.");
        }

        if (!string.Equals(existing.RequestFingerprint, requestFingerprint, StringComparison.Ordinal))
        {
            return new IdempotencyDecision(
                IdempotencyDecisionKind.ConflictRequestFingerprintMismatch,
                OperationErrorCodes.IdempotencyConflict,
                "Idempotency key was already used with a different request fingerprint.");
        }

        if (string.Equals(existing.Status, OperationContractConstants.IdempotencyStatusInProgress, StringComparison.Ordinal))
        {
            return new IdempotencyDecision(
                IdempotencyDecisionKind.InProgress,
                OperationErrorCodes.IdempotencyInProgress,
                "An execution with this idempotency key is still in progress.");
        }

        return new IdempotencyDecision(IdempotencyDecisionKind.ReplayExisting, null, null);
    }
}
