using System.Security.Cryptography;
using System.Text;

namespace LowCodePlatform.Operation.Application.Services;

/// <summary>
/// Deterministic child idempotency keys for a sequence step. Keys are domain-separated for
/// forward execution and compensation, and depend only on the durable parent execution identity
/// and stable step_id so outbox retries reproduce the same child request identity.
/// </summary>
public static class OperationSequenceIdempotencyKey
{
    public static string ForStep(Guid parentExecutionId, string stepId) =>
        Create("sequence-step", parentExecutionId, stepId);

    public static string ForCompensation(Guid parentExecutionId, string stepId) =>
        Create("sequence-compensation", parentExecutionId, stepId);

    private static string Create(string purpose, Guid parentExecutionId, string stepId)
    {
        if (parentExecutionId == Guid.Empty)
            throw new ArgumentException("A parent execution id is required.", nameof(parentExecutionId));
        if (string.IsNullOrWhiteSpace(stepId))
            throw new ArgumentException("A stable step id is required.", nameof(stepId));

        var canonical = purpose + "\n" + parentExecutionId.ToString("D") + "\n" + stepId;
        var digest = SHA256.HashData(Encoding.UTF8.GetBytes(canonical));
        return "seq:" + Convert.ToHexString(digest).ToLowerInvariant();
    }
}
