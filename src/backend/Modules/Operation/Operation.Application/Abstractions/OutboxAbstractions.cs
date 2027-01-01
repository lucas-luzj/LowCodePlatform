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

/// <summary>
/// Event-type-specific consumer port. Modules register handlers for the exact event types they
/// own; the Operation outbox dispatcher remains the single lease/retry owner.
/// </summary>
public interface IOutboxEventTypeHandler
{
    IReadOnlySet<string> EventTypes { get; }

    Task<OutboxDeliveryResult> HandleAsync(
        OutboxEvent evt,
        CancellationToken cancellationToken = default);
}

/// <summary>
/// Routes an outbox event to exactly one owning module handler. Unclaimed event types preserve
/// the legacy no-op delivery behavior; duplicate registrations are non-retryable configuration
/// failures and are sent to dead letter rather than dispatched nondeterministically.
/// </summary>
public sealed class CompositeOutboxDeliveryHandler : IOutboxDeliveryHandler
{
    private readonly IReadOnlyList<IOutboxEventTypeHandler> _handlers;

    public CompositeOutboxDeliveryHandler(IEnumerable<IOutboxEventTypeHandler> handlers)
    {
        ArgumentNullException.ThrowIfNull(handlers);
        _handlers = Array.AsReadOnly(handlers.ToArray());
    }

    public async Task<OutboxDeliveryResult> DeliverAsync(
        OutboxEvent evt,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(evt);
        var matches = _handlers
            .Where(handler => handler.EventTypes.Contains(evt.EventType))
            .ToArray();
        if (matches.Length == 0)
        {
            if (evt.EventType.StartsWith("workflow.", StringComparison.Ordinal)
                || evt.EventType.StartsWith("business_action.", StringComparison.Ordinal))
            {
                return OutboxDeliveryResult.Retryable(
                    $"No module consumer is registered for required event type '{evt.EventType}'.");
            }

            return OutboxDeliveryResult.Success();
        }

        if (matches.Length != 1)
        {
            return OutboxDeliveryResult.NonRetryable(
                "More than one outbox handler is registered for the event type.");
        }

        return await matches[0].HandleAsync(evt, cancellationToken).ConfigureAwait(false)
            ?? OutboxDeliveryResult.Retryable("Outbox event handler returned no delivery result.");
    }
}

/// <summary>Explicit legacy no-op handler; production DI uses the event-type router.</summary>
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
