using LowCodePlatform.Operation.Contracts;

namespace LowCodePlatform.Operation.Domain.Operations;

/// <summary>
/// Lifecycle state machine for operation definition versions. Published versions are immutable;
/// the only allowed transition out of published is deprecated (mirrors migration 006 trigger).
/// </summary>
public static class OperationStateMachine
{
    private static readonly IReadOnlyDictionary<string, IReadOnlyList<string>> AllowedTransitions =
        new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal)
        {
            [OperationContractConstants.LifecycleDraft] =
            [
                OperationContractConstants.LifecycleValidated,
                OperationContractConstants.LifecyclePublished
            ],
            [OperationContractConstants.LifecycleValidated] =
            [
                OperationContractConstants.LifecyclePublished
            ],
            [OperationContractConstants.LifecyclePublished] =
            [
                OperationContractConstants.LifecycleDeprecated
            ],
            [OperationContractConstants.LifecycleDeprecated] = []
        };

    public static bool IsKnownStatus(string status) =>
        AllowedTransitions.ContainsKey(status);

    public static IReadOnlyList<string> GetAllowedTransitions(string from) =>
        AllowedTransitions.TryGetValue(from, out var targets) ? targets : [];

    public static bool CanTransition(string from, string to)
    {
        if (!AllowedTransitions.TryGetValue(from, out var targets))
        {
            return false;
        }

        return targets.Contains(to, StringComparer.Ordinal);
    }

    public static string EnsureTransition(string from, string to)
    {
        if (!CanTransition(from, to))
        {
            var message = $"Operation definition lifecycle transition '{from}' -> '{to}' is not allowed.";
            throw OperationException.WithDiagnostics(
                OperationErrorCodes.StateTransitionInvalid,
                message,
                [new OperationDiagnostic(OperationErrorCodes.StateTransitionInvalid, OperationDiagnosticSeverity.Error, "$.status", message)]);
        }

        return to;
    }

    public static bool IsPublished(string status) =>
        string.Equals(status, OperationContractConstants.LifecyclePublished, StringComparison.Ordinal);

    public static bool IsImmutable(string status) =>
        status is OperationContractConstants.LifecyclePublished or OperationContractConstants.LifecycleDeprecated;
}

public enum OperationFailureKind
{
    BusinessRejection,
    TechnicalFailure,
    OutcomeUnknown,
    InProgress
}

/// <summary>
/// Deterministic mapping from stable error codes to execution status semantics:
/// business rejection is a definite business outcome, technical failure means no committed effect,
/// outcome-unknown must never be blindly retried.
/// </summary>
public static class OperationFailureClassifier
{
    private static readonly IReadOnlySet<string> BusinessRejectionCodes = new HashSet<string>(StringComparer.Ordinal)
    {
        OperationErrorCodes.PreconditionFailed,
        OperationErrorCodes.InvariantViolated,
        OperationErrorCodes.StateTransitionInvalid,
        OperationErrorCodes.InputInvalid
    };

    private static readonly IReadOnlySet<string> RetryableCodes = new HashSet<string>(StringComparer.Ordinal)
    {
        OperationErrorCodes.ConcurrencyConflict,
        OperationErrorCodes.AuditFailed,
        OperationErrorCodes.OutboxFailed,
        OperationErrorCodes.Failed
    };

    public static OperationFailureKind Classify(string? errorCode)
    {
        if (string.IsNullOrEmpty(errorCode))
        {
            return OperationFailureKind.TechnicalFailure;
        }

        if (string.Equals(errorCode, OperationErrorCodes.OutcomeUnknown, StringComparison.Ordinal))
        {
            return OperationFailureKind.OutcomeUnknown;
        }

        if (string.Equals(errorCode, OperationErrorCodes.IdempotencyInProgress, StringComparison.Ordinal))
        {
            return OperationFailureKind.InProgress;
        }

        return BusinessRejectionCodes.Contains(errorCode)
            ? OperationFailureKind.BusinessRejection
            : OperationFailureKind.TechnicalFailure;
    }

    public static OperationFailureKind Classify(OperationException exception)
    {
        ArgumentNullException.ThrowIfNull(exception);
        return Classify(exception.Code);
    }

    public static string ClassifyStatus(string? errorCode) => Classify(errorCode) switch
    {
        OperationFailureKind.BusinessRejection => OperationContractConstants.ExecutionStatusRejected,
        OperationFailureKind.OutcomeUnknown => OperationContractConstants.ExecutionStatusOutcomeUnknown,
        OperationFailureKind.InProgress => OperationContractConstants.ExecutionStatusInProgress,
        _ => OperationContractConstants.ExecutionStatusFailed
    };

    public static string ClassifyStatus(OperationException exception)
    {
        ArgumentNullException.ThrowIfNull(exception);
        return ClassifyStatus(exception.Code);
    }

    public static bool IsRetryable(string? errorCode)
    {
        if (string.IsNullOrEmpty(errorCode))
        {
            return false;
        }

        if (string.Equals(errorCode, OperationErrorCodes.OutcomeUnknown, StringComparison.Ordinal))
        {
            return false;
        }

        return RetryableCodes.Contains(errorCode);
    }

    public static bool IsRetryable(OperationException exception)
    {
        ArgumentNullException.ThrowIfNull(exception);
        return IsRetryable(exception.Code);
    }
}
