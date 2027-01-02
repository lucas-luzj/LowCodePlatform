using LowCodePlatform.Operation.Application.Services;
using Xunit;

namespace LowCodePlatform.Operation.UnitTests.Application;

public sealed class OperationSequenceIdempotencyKeyTests
{
    [Fact]
    public void ForStep_IsDeterministicForParentExecutionAndStepId()
    {
        var parentExecutionId = Guid.Parse("11111111-1111-4111-8111-111111111111");

        var first = OperationSequenceIdempotencyKey.ForStep(parentExecutionId, "create_order");
        var second = OperationSequenceIdempotencyKey.ForStep(parentExecutionId, "create_order");

        Assert.Equal(first, second);
        Assert.StartsWith("seq:", first, StringComparison.Ordinal);
        Assert.NotEqual(
            OperationSequenceIdempotencyKey.ForStep(parentExecutionId, "create_order"),
            OperationSequenceIdempotencyKey.ForStep(parentExecutionId, "create_line"));
    }

    [Fact]
    public void CompensationKey_IsDomainSeparatedFromForwardStepKey()
    {
        var parentExecutionId = Guid.Parse("11111111-1111-4111-8111-111111111111");

        var stepKey = OperationSequenceIdempotencyKey.ForStep(parentExecutionId, "create_order");
        var compensationKey = OperationSequenceIdempotencyKey.ForCompensation(parentExecutionId, "create_order");

        Assert.NotEqual(stepKey, compensationKey);
        Assert.NotEqual(
            compensationKey,
            OperationSequenceIdempotencyKey.ForCompensation(
                Guid.Parse("22222222-2222-4222-8222-222222222222"),
                "create_order"));
    }

    [Fact]
    public void ForStep_RejectsMissingStableIdentity()
    {
        Assert.Throws<ArgumentException>(() =>
            OperationSequenceIdempotencyKey.ForStep(Guid.Empty, "create_order"));
        Assert.Throws<ArgumentException>(() =>
            OperationSequenceIdempotencyKey.ForStep(Guid.NewGuid(), " "));
    }
}
