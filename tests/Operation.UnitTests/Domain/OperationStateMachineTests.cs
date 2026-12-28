using LowCodePlatform.Operation.Contracts;
using LowCodePlatform.Operation.Domain.Operations;
using Xunit;

namespace LowCodePlatform.Operation.UnitTests.Domain;

public sealed class OperationStateMachineTests
{
    [Theory]
    [InlineData(OperationContractConstants.LifecycleDraft, OperationContractConstants.LifecycleValidated)]
    [InlineData(OperationContractConstants.LifecycleDraft, OperationContractConstants.LifecyclePublished)]
    [InlineData(OperationContractConstants.LifecycleValidated, OperationContractConstants.LifecyclePublished)]
    [InlineData(OperationContractConstants.LifecyclePublished, OperationContractConstants.LifecycleDeprecated)]
    public void Lifecycle_ShouldAllowDeclaredTransitions(string from, string to)
    {
        Assert.True(OperationStateMachine.CanTransition(from, to));
        Assert.Equal(to, OperationStateMachine.EnsureTransition(from, to));
    }

    [Theory]
    [InlineData(OperationContractConstants.LifecycleDraft, OperationContractConstants.LifecycleDeprecated)]
    [InlineData(OperationContractConstants.LifecycleValidated, OperationContractConstants.LifecycleDraft)]
    [InlineData(OperationContractConstants.LifecyclePublished, OperationContractConstants.LifecycleValidated)]
    [InlineData(OperationContractConstants.LifecyclePublished, OperationContractConstants.LifecyclePublished)]
    [InlineData(OperationContractConstants.LifecyclePublished, OperationContractConstants.LifecycleDraft)]
    [InlineData(OperationContractConstants.LifecycleDeprecated, OperationContractConstants.LifecycleDraft)]
    [InlineData(OperationContractConstants.LifecycleDeprecated, OperationContractConstants.LifecyclePublished)]
    [InlineData("unknown", OperationContractConstants.LifecyclePublished)]
    public void Lifecycle_ShouldRejectIllegalTransitionsWithStableCode(string from, string to)
    {
        Assert.False(OperationStateMachine.CanTransition(from, to));

        var exception = Assert.Throws<OperationException>(() => OperationStateMachine.EnsureTransition(from, to));
        Assert.Equal(OperationErrorCodes.StateTransitionInvalid, exception.Code);
        Assert.Equal(409, exception.HttpStatusCode);
    }

    [Fact]
    public void Lifecycle_ShouldExposeAllowedTransitionsAndImmutability()
    {
        Assert.Equal(
            new[] { OperationContractConstants.LifecycleValidated, OperationContractConstants.LifecyclePublished },
            OperationStateMachine.GetAllowedTransitions(OperationContractConstants.LifecycleDraft));
        Assert.Empty(OperationStateMachine.GetAllowedTransitions(OperationContractConstants.LifecycleDeprecated));
        Assert.True(OperationStateMachine.IsImmutable(OperationContractConstants.LifecyclePublished));
        Assert.True(OperationStateMachine.IsImmutable(OperationContractConstants.LifecycleDeprecated));
        Assert.False(OperationStateMachine.IsImmutable(OperationContractConstants.LifecycleDraft));
        Assert.True(OperationStateMachine.IsPublished(OperationContractConstants.LifecyclePublished));
    }

    [Theory]
    [InlineData(OperationErrorCodes.PreconditionFailed, OperationFailureKind.BusinessRejection, OperationContractConstants.ExecutionStatusRejected)]
    [InlineData(OperationErrorCodes.InvariantViolated, OperationFailureKind.BusinessRejection, OperationContractConstants.ExecutionStatusRejected)]
    [InlineData(OperationErrorCodes.StateTransitionInvalid, OperationFailureKind.BusinessRejection, OperationContractConstants.ExecutionStatusRejected)]
    [InlineData(OperationErrorCodes.InputInvalid, OperationFailureKind.BusinessRejection, OperationContractConstants.ExecutionStatusRejected)]
    [InlineData(OperationErrorCodes.ConcurrencyConflict, OperationFailureKind.TechnicalFailure, OperationContractConstants.ExecutionStatusFailed)]
    [InlineData(OperationErrorCodes.IdempotencyConflict, OperationFailureKind.TechnicalFailure, OperationContractConstants.ExecutionStatusFailed)]
    [InlineData(OperationErrorCodes.RuleBudgetExceeded, OperationFailureKind.TechnicalFailure, OperationContractConstants.ExecutionStatusFailed)]
    [InlineData(OperationErrorCodes.OutcomeUnknown, OperationFailureKind.OutcomeUnknown, OperationContractConstants.ExecutionStatusOutcomeUnknown)]
    [InlineData(OperationErrorCodes.IdempotencyInProgress, OperationFailureKind.InProgress, OperationContractConstants.ExecutionStatusInProgress)]
    [InlineData("SOME_UNKNOWN_CODE", OperationFailureKind.TechnicalFailure, OperationContractConstants.ExecutionStatusFailed)]
    public void FailureClassifier_ShouldMapErrorCodesToExecutionStatus(
        string code,
        OperationFailureKind expectedKind,
        string expectedStatus)
    {
        Assert.Equal(expectedKind, OperationFailureClassifier.Classify(code));
        Assert.Equal(expectedStatus, OperationFailureClassifier.ClassifyStatus(code));

        var exception = new OperationException(code, "failure");
        Assert.Equal(expectedKind, OperationFailureClassifier.Classify(exception));
        Assert.Equal(expectedStatus, OperationFailureClassifier.ClassifyStatus(exception));
    }

    [Theory]
    [InlineData(OperationErrorCodes.OutcomeUnknown, false)]
    [InlineData(OperationErrorCodes.IdempotencyInProgress, false)]
    [InlineData(OperationErrorCodes.IdempotencyConflict, false)]
    [InlineData(OperationErrorCodes.ConcurrencyConflict, true)]
    [InlineData(OperationErrorCodes.OutboxFailed, true)]
    [InlineData(OperationErrorCodes.PreconditionFailed, false)]
    public void FailureClassifier_ShouldOnlyRetryRetryableCodes_AndNeverOutcomeUnknown(string code, bool expectedRetryable)
    {
        Assert.Equal(expectedRetryable, OperationFailureClassifier.IsRetryable(code));
    }

    [Fact]
    public void Idempotency_ShouldExecuteWhenNoExistingRecord()
    {
        var decision = OperationIdempotencyEvaluator.Evaluate(null, "submit_sales_order", 1, "key-1", "fp-a");

        Assert.Equal(IdempotencyDecisionKind.ExecuteNew, decision.Kind);
        Assert.True(decision.ShouldExecute);
        Assert.Null(decision.ErrorCode);
    }

    [Theory]
    [InlineData(OperationContractConstants.IdempotencyStatusCompleted)]
    [InlineData(OperationContractConstants.IdempotencyStatusFailed)]
    public void Idempotency_ShouldReplayExistingFinishedExecution(string status)
    {
        var existing = CreateSnapshot(status: status, fingerprint: "fp-a");

        var decision = OperationIdempotencyEvaluator.Evaluate(existing, "submit_sales_order", 1, "key-1", "fp-a");

        Assert.Equal(IdempotencyDecisionKind.ReplayExisting, decision.Kind);
        Assert.True(decision.IsReplay);
        Assert.False(decision.IsConflict);
        Assert.Null(decision.ErrorCode);
    }

    [Fact]
    public void Idempotency_ShouldReturnInProgressForRunningExecution()
    {
        var existing = CreateSnapshot(
            status: OperationContractConstants.IdempotencyStatusInProgress,
            fingerprint: "fp-a");

        var decision = OperationIdempotencyEvaluator.Evaluate(existing, "submit_sales_order", 1, "key-1", "fp-a");

        Assert.Equal(IdempotencyDecisionKind.InProgress, decision.Kind);
        Assert.Equal(OperationErrorCodes.IdempotencyInProgress, decision.ErrorCode);
    }

    [Fact]
    public void Idempotency_ShouldRejectDifferentRequestFingerprint()
    {
        var existing = CreateSnapshot(
            status: OperationContractConstants.IdempotencyStatusInProgress,
            fingerprint: "fp-a");

        var decision = OperationIdempotencyEvaluator.Evaluate(existing, "submit_sales_order", 1, "key-1", "fp-b");

        Assert.Equal(IdempotencyDecisionKind.ConflictRequestFingerprintMismatch, decision.Kind);
        Assert.True(decision.IsConflict);
        Assert.Equal(OperationErrorCodes.IdempotencyConflict, decision.ErrorCode);
    }

    [Fact]
    public void Idempotency_ShouldRejectDifferentOperationOrVersion()
    {
        var existing = CreateSnapshot(
            status: OperationContractConstants.IdempotencyStatusCompleted,
            fingerprint: "fp-a");

        var differentOperation = OperationIdempotencyEvaluator.Evaluate(existing, "approve_sales_order", 1, "key-1", "fp-a");
        Assert.Equal(IdempotencyDecisionKind.ConflictOperationMismatch, differentOperation.Kind);
        Assert.Equal(OperationErrorCodes.IdempotencyConflict, differentOperation.ErrorCode);

        var differentVersion = OperationIdempotencyEvaluator.Evaluate(existing, "submit_sales_order", 2, "key-1", "fp-a");
        Assert.Equal(IdempotencyDecisionKind.ConflictOperationMismatch, differentVersion.Kind);
        Assert.Equal(OperationErrorCodes.IdempotencyConflict, differentVersion.ErrorCode);
    }

    private static IdempotencyRecordSnapshot CreateSnapshot(
        string status,
        string fingerprint,
        string operationId = "submit_sales_order",
        int operationVersion = 1,
        string idempotencyKey = "key-1") =>
        new(
            operationId,
            operationVersion,
            idempotencyKey,
            "hash-a",
            status,
            Guid.NewGuid(),
            Guid.Parse("11111111-1111-4111-8111-111111111111"),
            Guid.Parse("22222222-2222-4222-8222-222222222222"),
            Guid.Parse("33333333-3333-4333-8333-333333333333"),
            1,
            fingerprint);
}
