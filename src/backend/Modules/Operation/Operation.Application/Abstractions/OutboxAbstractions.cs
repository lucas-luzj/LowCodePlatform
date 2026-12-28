using System.Text.Json;

namespace LowCodePlatform.Operation.Application.Abstractions;

/// <summary>Stable outbox row statuses (operation.outbox_event.status).</summary>
public static class OutboxStatuses
{
    public const string Pending = "pending";
    public const string Published = "published";
    public const string Failed = "failed";
    public const string DeadLetter = "dead_letter";

    public static readonly IReadOnlySet<string> All = new HashSet<string>(StringComparer.Ordinal)
    {
        Pending,
        Published,
        Failed,
        DeadLetter
    };
}

/// <summary>Persistence/read model for a single <c>operation.outbox_event</c> row.</summary>
public sealed record OutboxEvent(
    Guid Id,
    Guid? ExecutionId,
    Guid ApplicationId,
    string EventType,
    string? AggregateType,
    Guid? AggregateId,
    JsonElement Payload,
    string Status,
    int AttemptCount,
    int MaxAttempts,
    DateTimeOffset NextAttemptAt,
    string? LeaseOwner,
    DateTimeOffset? LeaseUntil,
    string? LastError,
    string? CorrelationId,
    DateTimeOffset CreatedAt,
    DateTimeOffset? PublishedAt);

public enum OutboxDeliveryOutcome
{
    Succeeded,
    RetryableFailure,
    NonRetryableFailure
}

/// <summary>
/// Result of a single delivery attempt. Retryable failures are retried with bounded exponential
/// backoff; non-retryable failures go straight to the dead-letter state.
/// </summary>
public sealed record OutboxDeliveryResult(OutboxDeliveryOutcome Outcome, string? Error)
{
    public bool IsSuccess => Outcome == OutboxDeliveryOutcome.Succeeded;

    public static OutboxDeliveryResult Success() => new(OutboxDeliveryOutcome.Succeeded, null);

    public static OutboxDeliveryResult Retryable(string? error) => new(
        OutboxDeliveryOutcome.RetryableFailure,
        string.IsNullOrWhiteSpace(error) ? "Retryable delivery failure." : error);

    public static OutboxDeliveryResult NonRetryable(string? error) => new(
        OutboxDeliveryOutcome.NonRetryableFailure,
        string.IsNullOrWhiteSpace(error) ? "Non-retryable delivery failure." : error);
}

public sealed record OutboxDispatchBatchResult(
    int Claimed,
    int Succeeded,
    int Failed,
    int DeadLettered);

/// <summary>
/// Claims due outbox events with leases and delivers them at-least-once. A worker crash after
/// claim leaves the lease behind; once expired another worker reclaims the event.
/// </summary>
public interface IOutboxDispatcher
{
    Task<OutboxDispatchBatchResult> DispatchAsync(
        int batchSize,
        string workerId,
        CancellationToken cancellationToken = default);
}

/// <summary>
/// Consumer-side delivery handler. Delivery is at-least-once, so handlers must be idempotent on
/// <see cref="OutboxEvent.Id"/>.
/// </summary>
public interface IOutboxDeliveryHandler
{
    Task<OutboxDeliveryResult> DeliverAsync(
        OutboxEvent evt,
        CancellationToken cancellationToken = default);
}

/// <summary>Default production handler: treats every delivery as successful.</summary>
public sealed class NoOpOutboxDeliveryHandler : IOutboxDeliveryHandler
{
    public Task<OutboxDeliveryResult> DeliverAsync(
        OutboxEvent evt,
        CancellationToken cancellationToken = default) =>
        Task.FromResult(OutboxDeliveryResult.Success());
}

/// <summary>Read-only listing over <c>operation.outbox_event</c> for operational inspection.</summary>
public interface IOperationOutboxStore
{
    Task<IReadOnlyList<OutboxEvent>> ListAsync(
        string? status,
        int limit,
        CancellationToken cancellationToken = default);
}
