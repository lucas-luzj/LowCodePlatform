using LowCodePlatform.Operation.Contracts;
using LowCodePlatform.Operation.Domain.Operations;
using Xunit;

namespace LowCodePlatform.Operation.UnitTests.Domain;

public sealed class OperationIdempotencyEvaluatorTests
{
    private const string OperationId = "approve_sales_order";
    private const int OperationVersion = 1;
    private const string IdempotencyKey = "key-1";
    private const string Fingerprint = "fingerprint-a";
    private const string OtherFingerprint = "fingerprint-b";

    [Fact]
    public void U02_NoExistingRecord_ShouldExecuteNew()
    {
        var decision = OperationIdempotencyEvaluator.Evaluate(
            null, OperationId, OperationVersion, IdempotencyKey, Fingerprint);

        Assert.Equal(IdempotencyDecisionKind.ExecuteNew, decision.Kind);
        Assert.True(decision.ShouldExecute);
        Assert.False(decision.IsReplay);
        Assert.False(decision.IsConflict);
        Assert.Null(decision.ErrorCode);
        Assert.Null(decision.Reason);
    }

    [Theory]
    [InlineData(OperationContractConstants.IdempotencyStatusCompleted)]
    [InlineData(OperationContractConstants.IdempotencyStatusFailed)]
    public void U02_SameFingerprintFinished_ShouldReplay(string status)
    {
        var existing = CreateSnapshot(status: status, fingerprint: Fingerprint);

        var decision = OperationIdempotencyEvaluator.Evaluate(
            existing, OperationId, OperationVersion, IdempotencyKey, Fingerprint);

        Assert.Equal(IdempotencyDecisionKind.ReplayExisting, decision.Kind);
        Assert.True(decision.IsReplay);
        Assert.False(decision.IsConflict);
        Assert.False(decision.ShouldExecute);
        Assert.Null(decision.ErrorCode);
    }

    [Theory]
    [InlineData(OperationContractConstants.IdempotencyStatusCompleted)]
    [InlineData(OperationContractConstants.IdempotencyStatusInProgress)]
    public void U02_FingerprintMismatch_ShouldConflictRegardlessOfStatus(string status)
    {
        var existing = CreateSnapshot(status: status, fingerprint: Fingerprint);

        var decision = OperationIdempotencyEvaluator.Evaluate(
            existing, OperationId, OperationVersion, IdempotencyKey, OtherFingerprint);

        Assert.Equal(IdempotencyDecisionKind.ConflictRequestFingerprintMismatch, decision.Kind);
        Assert.True(decision.IsConflict);
        Assert.False(decision.IsReplay);
        Assert.Equal(OperationErrorCodes.IdempotencyConflict, decision.ErrorCode);
        Assert.False(string.IsNullOrWhiteSpace(decision.Reason));
    }

    [Fact]
    public void U02_LegacyFingerprint_ShouldConflictAndNeverReplay()
    {
        var existing = CreateSnapshot(
            status: OperationContractConstants.IdempotencyStatusCompleted,
            fingerprint: "legacy:0123456789abcdef");

        var decision = OperationIdempotencyEvaluator.Evaluate(
            existing, OperationId, OperationVersion, IdempotencyKey, Fingerprint);

        Assert.Equal(IdempotencyDecisionKind.ConflictRequestFingerprintMismatch, decision.Kind);
        Assert.True(decision.IsConflict);
        Assert.Equal(OperationErrorCodes.IdempotencyConflict, decision.ErrorCode);
    }

    [Fact]
    public void U02_SameFingerprintInProgress_ShouldReturnInProgress()
    {
        var existing = CreateSnapshot(
            status: OperationContractConstants.IdempotencyStatusInProgress,
            fingerprint: Fingerprint);

        var decision = OperationIdempotencyEvaluator.Evaluate(
            existing, OperationId, OperationVersion, IdempotencyKey, Fingerprint);

        Assert.Equal(IdempotencyDecisionKind.InProgress, decision.Kind);
        Assert.False(decision.IsReplay);
        Assert.False(decision.IsConflict);
        Assert.Equal(OperationErrorCodes.IdempotencyInProgress, decision.ErrorCode);
    }

    [Fact]
    public void U02_OperationMismatch_ShouldConflictBeforeFingerprintCheck()
    {
        var existing = CreateSnapshot(
            status: OperationContractConstants.IdempotencyStatusCompleted,
            fingerprint: Fingerprint);

        var decision = OperationIdempotencyEvaluator.Evaluate(
            existing, "submit_sales_order", OperationVersion, IdempotencyKey, OtherFingerprint);

        Assert.Equal(IdempotencyDecisionKind.ConflictOperationMismatch, decision.Kind);
        Assert.True(decision.IsConflict);
        Assert.Equal(OperationErrorCodes.IdempotencyConflict, decision.ErrorCode);
    }

    [Fact]
    public void U02_VersionMismatch_ShouldConflict()
    {
        var existing = CreateSnapshot(
            status: OperationContractConstants.IdempotencyStatusCompleted,
            fingerprint: Fingerprint);

        var decision = OperationIdempotencyEvaluator.Evaluate(
            existing, OperationId, OperationVersion + 1, IdempotencyKey, Fingerprint);

        Assert.Equal(IdempotencyDecisionKind.ConflictOperationMismatch, decision.Kind);
        Assert.True(decision.IsConflict);
        Assert.Equal(OperationErrorCodes.IdempotencyConflict, decision.ErrorCode);
    }

    [Fact]
    public void U02_KeyMismatch_ShouldConflict()
    {
        var existing = CreateSnapshot(
            status: OperationContractConstants.IdempotencyStatusCompleted,
            fingerprint: Fingerprint);

        var decision = OperationIdempotencyEvaluator.Evaluate(
            existing, OperationId, OperationVersion, "other-key", Fingerprint);

        Assert.Equal(IdempotencyDecisionKind.ConflictOperationMismatch, decision.Kind);
        Assert.True(decision.IsConflict);
        Assert.Equal(OperationErrorCodes.IdempotencyConflict, decision.ErrorCode);
    }

    private static IdempotencyRecordSnapshot CreateSnapshot(string status, string fingerprint) =>
        new(
            OperationId,
            OperationVersion,
            IdempotencyKey,
            "input-hash",
            status,
            Guid.NewGuid(),
            Guid.Parse("11111111-1111-4111-8111-111111111111"),
            Guid.Parse("22222222-2222-4222-8222-222222222222"),
            Guid.Parse("33333333-3333-4333-8333-333333333333"),
            1,
            fingerprint);
}
