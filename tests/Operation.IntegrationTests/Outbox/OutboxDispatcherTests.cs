using System.Text.Json;
using LowCodePlatform.Operation.Application.Abstractions;
using LowCodePlatform.Operation.Infrastructure.Persistence;
using LowCodePlatform.Operation.IntegrationTests.Support;
using Npgsql;
using Xunit;

namespace LowCodePlatform.Operation.IntegrationTests.Outbox;

internal sealed class ManualTimeProvider : TimeProvider
{
    private DateTimeOffset _now;

    public ManualTimeProvider(DateTimeOffset now)
    {
        _now = now;
    }

    public override DateTimeOffset GetUtcNow() => _now;

    public void Advance(TimeSpan delta) => _now = _now.Add(delta);
}

internal sealed class DelegateOutboxHandler : IOutboxDeliveryHandler
{
    private readonly Func<OutboxEvent, int, Task<OutboxDeliveryResult>> _deliver;
    private readonly object _gate = new();
    private readonly List<OutboxEvent> _delivered = [];
    private int _calls;

    public DelegateOutboxHandler(Func<OutboxEvent, int, Task<OutboxDeliveryResult>> deliver)
    {
        _deliver = deliver;
    }

    public int Calls => Volatile.Read(ref _calls);

    public IReadOnlyList<OutboxEvent> Delivered
    {
        get
        {
            lock (_gate)
            {
                return _delivered.ToList();
            }
        }
    }

    public Task<OutboxDeliveryResult> DeliverAsync(OutboxEvent evt, CancellationToken cancellationToken = default)
    {
        var call = Interlocked.Increment(ref _calls);
        lock (_gate)
        {
            _delivered.Add(evt);
        }

        return _deliver(evt, call);
    }
}

internal sealed class IdempotentConsumerHandler : IOutboxDeliveryHandler
{
    private readonly object _gate = new();
    private readonly HashSet<Guid> _processedEventIds = [];
    private int _deliveryCount;
    private int _effectCount;

    public int DeliveryCount
    {
        get
        {
            lock (_gate)
            {
                return _deliveryCount;
            }
        }
    }

    public int EffectCount
    {
        get
        {
            lock (_gate)
            {
                return _effectCount;
            }
        }
    }

    public Task<OutboxDeliveryResult> DeliverAsync(OutboxEvent evt, CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            _deliveryCount++;
            if (_processedEventIds.Add(evt.Id))
            {
                _effectCount++;
            }
        }

        return Task.FromResult(OutboxDeliveryResult.Success());
    }
}

public sealed class OutboxDispatcherTests : OperationApiTestBase
{
    private sealed record OutboxDetail(
        Guid Id,
        string Status,
        int AttemptCount,
        int MaxAttempts,
        DateTimeOffset NextAttemptAt,
        string? LeaseOwner,
        DateTimeOffset? LeaseUntil,
        string? LastError,
        DateTimeOffset? PublishedAt,
        string EventType,
        string PayloadJson,
        Guid? ExecutionId);

    [PostgresFact]
    public async Task B2_09_OutboxEventCommittedAtomicallyWithBusinessChange()
    {
        using (var response = await ExecuteOperationAsync(
                   SubmitOperationId,
                   BuildExecuteBody(OrderId, "outbox-atomic-key")))
        {
            Assert.Equal(200, (int)response.StatusCode);
            var body = await ReadJsonAsync(response);
            Assert.Equal("Succeeded", body.GetProperty("status").GetString());
            Assert.Equal(1, body.GetProperty("events").GetArrayLength());
        }

        var record = await Database.GetRecordStateAsync(OrderId);
        Assert.Equal(2, record!.Version);
        using (var data = JsonDocument.Parse(record.DataJson))
        {
            Assert.Equal("submitted", data.RootElement.GetProperty("business_status").GetString());
        }

        var execution = Assert.Single(await Database.ListExecutionsAsync());
        Assert.Equal("Succeeded", execution.Status);
        var audit = Assert.Single(await Database.ListAuditsAsync());
        Assert.Equal(execution.Id, audit.ExecutionId);
        Assert.Equal("Succeeded", audit.Result);

        var outbox = Assert.Single(await Database.ListOutboxAsync());
        Assert.Equal("pending", outbox.Status);
        Assert.Equal(execution.Id, outbox.ExecutionId);
        Assert.Equal("sales_order.submitted", outbox.EventType);
        Assert.Equal("sales_order", outbox.AggregateType);
        Assert.Equal(OrderId, outbox.AggregateId);

        using var payload = JsonDocument.Parse(outbox.PayloadJson);
        Assert.Equal(OrderId, payload.RootElement.GetProperty("record_id").GetGuid());
        Assert.Equal(2, payload.RootElement.GetProperty("version").GetInt32());
        Assert.Equal(
            "submitted",
            payload.RootElement.GetProperty("data").GetProperty("business_status").GetString());
    }

    [PostgresFact]
    public async Task B2_10_DispatcherSuccess_MarksEventPublished()
    {
        var outboxId = await ExecuteSingleSubmitAndGetOutboxIdAsync("outbox-success-key");
        var clock = new ManualTimeProvider(DateTimeOffset.UtcNow.AddMinutes(5));
        var handler = new DelegateOutboxHandler((_, _) => Task.FromResult(OutboxDeliveryResult.Success()));
        var dispatcher = new PostgresOutboxDispatcher(Database.ConnectionString, handler, clock);

        var result = await dispatcher.DispatchAsync(10, "worker-success");

        Assert.Equal(1, result.Claimed);
        Assert.Equal(1, result.Succeeded);
        Assert.Equal(0, result.Failed);
        Assert.Equal(0, result.DeadLettered);

        var delivered = Assert.Single(handler.Delivered);
        Assert.Equal(outboxId, delivered.Id);
        Assert.Equal("sales_order.submitted", delivered.EventType);
        Assert.Equal("pending", delivered.Status);
        Assert.Equal(0, delivered.AttemptCount);
        Assert.Equal(5, delivered.MaxAttempts);
        Assert.Equal(OrderId, delivered.AggregateId);
        Assert.Equal(OrderId, delivered.Payload.GetProperty("record_id").GetGuid());

        var detail = await GetOutboxDetailAsync(outboxId);
        Assert.NotNull(detail);
        Assert.Equal("published", detail!.Status);
        Assert.Equal(1, detail.AttemptCount);
        Assert.Equal(clock.GetUtcNow(), detail.PublishedAt!.Value, TimeSpan.FromMilliseconds(5));
        Assert.Null(detail.LeaseOwner);
        Assert.Null(detail.LeaseUntil);
        Assert.Null(detail.LastError);

        var second = await dispatcher.DispatchAsync(10, "worker-success");
        Assert.Equal(0, second.Claimed);
        Assert.Equal(1, handler.Calls);
    }

    [PostgresFact]
    public async Task B2_10_DispatcherRetryableFailure_BacksOffThenSucceeds()
    {
        var outboxId = await ExecuteSingleSubmitAndGetOutboxIdAsync("outbox-retry-key");
        var clock = new ManualTimeProvider(DateTimeOffset.UtcNow.AddMinutes(5));
        var handler = new DelegateOutboxHandler((_, call) => Task.FromResult(
            call <= 2
                ? OutboxDeliveryResult.Retryable($"temporary-{call}")
                : OutboxDeliveryResult.Success()));
        var dispatcher = new PostgresOutboxDispatcher(Database.ConnectionString, handler, clock);

        var firstAt = clock.GetUtcNow();
        var first = await dispatcher.DispatchAsync(10, "worker-retry");
        Assert.Equal(new OutboxDispatchBatchResult(1, 0, 1, 0), first);

        var afterFirst = await GetOutboxDetailAsync(outboxId);
        Assert.Equal("failed", afterFirst!.Status);
        Assert.Equal(1, afterFirst.AttemptCount);
        Assert.Equal("temporary-1", afterFirst.LastError);
        Assert.Null(afterFirst.LeaseOwner);
        Assert.Equal(firstAt.AddSeconds(2), afterFirst.NextAttemptAt, TimeSpan.FromMilliseconds(5));

        // Not due yet: next_attempt_at is in the future.
        clock.Advance(TimeSpan.FromSeconds(1));
        var notDue = await dispatcher.DispatchAsync(10, "worker-retry");
        Assert.Equal(0, notDue.Claimed);
        Assert.Equal(1, handler.Calls);

        // Second attempt fails again with a longer backoff (2^2 seconds).
        clock.Advance(TimeSpan.FromSeconds(1) + TimeSpan.FromMilliseconds(10));
        var secondAt = clock.GetUtcNow();
        var second = await dispatcher.DispatchAsync(10, "worker-retry");
        Assert.Equal(new OutboxDispatchBatchResult(1, 0, 1, 0), second);

        var afterSecond = await GetOutboxDetailAsync(outboxId);
        Assert.Equal("failed", afterSecond!.Status);
        Assert.Equal(2, afterSecond.AttemptCount);
        Assert.Equal("temporary-2", afterSecond.LastError);
        Assert.Equal(secondAt.AddSeconds(4), afterSecond.NextAttemptAt, TimeSpan.FromMilliseconds(5));
        Assert.True(afterSecond.NextAttemptAt > afterFirst.NextAttemptAt);

        // Third attempt succeeds.
        clock.Advance(TimeSpan.FromSeconds(4) + TimeSpan.FromMilliseconds(10));
        var third = await dispatcher.DispatchAsync(10, "worker-retry");
        Assert.Equal(new OutboxDispatchBatchResult(1, 1, 0, 0), third);

        var finalDetail = await GetOutboxDetailAsync(outboxId);
        Assert.Equal("published", finalDetail!.Status);
        Assert.Equal(3, finalDetail.AttemptCount);
        Assert.Null(finalDetail.LastError);
        Assert.Equal(3, handler.Calls);
    }

    [PostgresFact]
    public async Task Dispatcher_UnexpectedConsumerExceptionDoesNotPersistSensitiveExceptionMessage()
    {
        var outboxId = await ExecuteSingleSubmitAndGetOutboxIdAsync("outbox-sanitized-error-key");
        var clock = new ManualTimeProvider(DateTimeOffset.UtcNow.AddMinutes(5));
        var handler = new DelegateOutboxHandler((_, _) =>
            Task.FromException<OutboxDeliveryResult>(
                new InvalidOperationException("connection=postgres://user:secret@host/db")));
        var dispatcher = new PostgresOutboxDispatcher(Database.ConnectionString, handler, clock);

        var result = await dispatcher.DispatchAsync(10, "worker-sanitized-error");

        Assert.Equal(new OutboxDispatchBatchResult(1, 0, 1, 0), result);
        var detail = await GetOutboxDetailAsync(outboxId);
        Assert.Equal("failed", detail!.Status);
        Assert.Equal("Outbox delivery handler failed unexpectedly.", detail.LastError);
        Assert.DoesNotContain("secret", detail.LastError, StringComparison.Ordinal);
    }

    [PostgresFact]
    public async Task B2_12_DispatcherNonRetryableFailure_DeadLettersImmediatelyAndIsNeverRetried()
    {
        var outboxId = await ExecuteSingleSubmitAndGetOutboxIdAsync("outbox-dead-key");
        var clock = new ManualTimeProvider(DateTimeOffset.UtcNow.AddMinutes(5));
        var handler = new DelegateOutboxHandler((_, _) =>
            Task.FromResult(OutboxDeliveryResult.NonRetryable("poison payload")));
        var dispatcher = new PostgresOutboxDispatcher(Database.ConnectionString, handler, clock);

        var first = await dispatcher.DispatchAsync(10, "worker-dead");
        Assert.Equal(new OutboxDispatchBatchResult(1, 0, 0, 1), first);

        var detail = await GetOutboxDetailAsync(outboxId);
        Assert.Equal("dead_letter", detail!.Status);
        Assert.Equal(1, detail.AttemptCount);
        Assert.Equal("poison payload", detail.LastError);
        Assert.Null(detail.PublishedAt);
        Assert.Null(detail.LeaseOwner);
        Assert.Null(detail.LeaseUntil);

        clock.Advance(TimeSpan.FromHours(1));
        var second = await dispatcher.DispatchAsync(10, "worker-dead");
        Assert.Equal(0, second.Claimed);
        Assert.Equal(1, handler.Calls);
    }

    [PostgresFact]
    public async Task B2_12_DispatcherRetryableFailureReachingMaxAttempts_DeadLetters()
    {
        var outboxId = await ExecuteSingleSubmitAndGetOutboxIdAsync("outbox-max-key");
        await SetMaxAttemptsAsync(outboxId, 2);

        var clock = new ManualTimeProvider(DateTimeOffset.UtcNow.AddMinutes(5));
        var handler = new DelegateOutboxHandler((_, _) =>
            Task.FromResult(OutboxDeliveryResult.Retryable("still down")));
        var dispatcher = new PostgresOutboxDispatcher(Database.ConnectionString, handler, clock);

        var first = await dispatcher.DispatchAsync(10, "worker-max");
        Assert.Equal(new OutboxDispatchBatchResult(1, 0, 1, 0), first);
        var afterFirst = await GetOutboxDetailAsync(outboxId);
        Assert.Equal("failed", afterFirst!.Status);
        Assert.Equal(1, afterFirst.AttemptCount);

        clock.Advance(TimeSpan.FromSeconds(2) + TimeSpan.FromMilliseconds(10));
        var second = await dispatcher.DispatchAsync(10, "worker-max");
        Assert.Equal(new OutboxDispatchBatchResult(1, 0, 0, 1), second);
        var afterSecond = await GetOutboxDetailAsync(outboxId);
        Assert.Equal("dead_letter", afterSecond!.Status);
        Assert.Equal(2, afterSecond.AttemptCount);
        Assert.Equal("still down", afterSecond.LastError);
        Assert.Null(afterSecond.PublishedAt);
        Assert.Null(afterSecond.LeaseOwner);

        clock.Advance(TimeSpan.FromHours(1));
        var third = await dispatcher.DispatchAsync(10, "worker-max");
        Assert.Equal(0, third.Claimed);
        Assert.Equal(2, handler.Calls);
    }

    [PostgresFact]
    public async Task B2_10_DispatcherLeaseExpiry_AnotherWorkerTakesOver()
    {
        var outboxId = await ExecuteSingleSubmitAndGetOutboxIdAsync("outbox-lease-key");
        var clock = new ManualTimeProvider(DateTimeOffset.UtcNow.AddMinutes(5));
        var leaseUntil = clock.GetUtcNow().AddSeconds(30);
        await SetLeaseAsync(outboxId, "crashed-worker", leaseUntil);

        var handler = new DelegateOutboxHandler((_, _) => Task.FromResult(OutboxDeliveryResult.Success()));
        var dispatcher = new PostgresOutboxDispatcher(Database.ConnectionString, handler, clock);

        var whileLeased = await dispatcher.DispatchAsync(10, "worker-2");
        Assert.Equal(0, whileLeased.Claimed);

        clock.Advance(TimeSpan.FromSeconds(31));
        var afterExpiry = await dispatcher.DispatchAsync(10, "worker-2");
        Assert.Equal(new OutboxDispatchBatchResult(1, 1, 0, 0), afterExpiry);

        var detail = await GetOutboxDetailAsync(outboxId);
        Assert.Equal("published", detail!.Status);
        Assert.Equal(1, detail.AttemptCount);
        Assert.Null(detail.LeaseOwner);
        Assert.Null(detail.LeaseUntil);
        Assert.Equal(1, handler.Calls);
    }

    [PostgresFact]
    public async Task B2_10_DispatcherCrashSimulation_RestartContinuesDeliveryWithoutLoss()
    {
        var outboxId = await ExecuteSingleSubmitAndGetOutboxIdAsync("outbox-crash-key");
        var clock = new ManualTimeProvider(DateTimeOffset.UtcNow.AddMinutes(5));
        using var crashCts = new CancellationTokenSource();
        var crashingHandler = new DelegateOutboxHandler((_, _) =>
        {
            crashCts.Cancel();
            return Task.FromException<OutboxDeliveryResult>(new OperationCanceledException(crashCts.Token));
        });
        var crashingDispatcher = new PostgresOutboxDispatcher(Database.ConnectionString, crashingHandler, clock);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            crashingDispatcher.DispatchAsync(10, "worker-crash", crashCts.Token));

        var afterCrash = await GetOutboxDetailAsync(outboxId);
        Assert.NotNull(afterCrash);
        Assert.Equal("pending", afterCrash!.Status);
        Assert.Equal("worker-crash", afterCrash.LeaseOwner);
        Assert.Equal(clock.GetUtcNow().AddSeconds(30), afterCrash.LeaseUntil!.Value, TimeSpan.FromMilliseconds(5));
        Assert.Equal(0, afterCrash.AttemptCount);
        Assert.Null(afterCrash.PublishedAt);
        Assert.Equal(1, await Database.CountOutboxAsync());

        // Restart: a new dispatcher process picks up the event after the lease expires.
        clock.Advance(TimeSpan.FromSeconds(31));
        var restartedHandler = new DelegateOutboxHandler((_, _) => Task.FromResult(OutboxDeliveryResult.Success()));
        var restartedDispatcher = new PostgresOutboxDispatcher(Database.ConnectionString, restartedHandler, clock);

        var result = await restartedDispatcher.DispatchAsync(10, "worker-restarted");
        Assert.Equal(new OutboxDispatchBatchResult(1, 1, 0, 0), result);

        var finalDetail = await GetOutboxDetailAsync(outboxId);
        Assert.Equal("published", finalDetail!.Status);
        Assert.Equal(1, finalDetail.AttemptCount);
        Assert.Null(finalDetail.LeaseOwner);
        Assert.Equal(1, await Database.CountOutboxAsync());
        Assert.Equal(1, restartedHandler.Calls);
    }

    [PostgresFact]
    public async Task B2_11_DuplicateDelivery_ConsumerIdempotentByStableEventId()
    {
        var outboxId = await ExecuteSingleSubmitAndGetOutboxIdAsync("outbox-duplicate-key");
        var clock = new ManualTimeProvider(DateTimeOffset.UtcNow.AddMinutes(5));
        var consumer = new IdempotentConsumerHandler();
        var dispatcher = new PostgresOutboxDispatcher(Database.ConnectionString, consumer, clock);

        var first = await dispatcher.DispatchAsync(10, "worker-dup");
        Assert.Equal(new OutboxDispatchBatchResult(1, 1, 0, 0), first);
        Assert.Equal(1, consumer.DeliveryCount);
        Assert.Equal(1, consumer.EffectCount);

        // Simulate an at-least-once redelivery (for example after a crash before ack).
        await ResetOutboxToPendingAsync(outboxId, clock.GetUtcNow().AddSeconds(-1));

        var second = await dispatcher.DispatchAsync(10, "worker-dup");
        Assert.Equal(new OutboxDispatchBatchResult(1, 1, 0, 0), second);
        Assert.Equal(2, consumer.DeliveryCount);
        Assert.Equal(1, consumer.EffectCount);

        var detail = await GetOutboxDetailAsync(outboxId);
        Assert.Equal("published", detail!.Status);
        Assert.Equal(2, detail.AttemptCount);
        Assert.Equal(outboxId, detail.Id);
    }

    [PostgresFact]
    public async Task B2_10_ConcurrentDispatch_NeverClaimsSameEventTwice()
    {
        var orderIds = new List<Guid>();
        for (var index = 0; index < 10; index++)
        {
            var orderId = await CreateOrderAsync($"SO-CONCURRENT-{index:D3}", "draft");
            orderIds.Add(orderId);
            using var response = await ExecuteOperationAsync(
                SubmitOperationId,
                BuildExecuteBody(orderId, $"outbox-concurrent-key-{index}"));
            Assert.Equal(200, (int)response.StatusCode);
            Assert.Equal("Succeeded", (await ReadJsonAsync(response)).GetProperty("status").GetString());
        }

        Assert.Equal(10, await Database.CountOutboxAsync());

        var clock = new ManualTimeProvider(DateTimeOffset.UtcNow.AddMinutes(5));
        var handler = new DelegateOutboxHandler(async (_, _) =>
        {
            await Task.Delay(20);
            return OutboxDeliveryResult.Success();
        });
        var dispatcherA = new PostgresOutboxDispatcher(Database.ConnectionString, handler, clock);
        var dispatcherB = new PostgresOutboxDispatcher(Database.ConnectionString, handler, clock);

        var concurrent = await Task.WhenAll(
            dispatcherA.DispatchAsync(3, "worker-a"),
            dispatcherB.DispatchAsync(3, "worker-b"));

        var claimed = concurrent.Sum(result => result.Claimed);
        Assert.True(claimed > 0);
        Assert.Equal(claimed, handler.Calls);
        var deliveredIds = handler.Delivered.Select(evt => evt.Id).ToList();
        Assert.Equal(deliveredIds.Count, deliveredIds.Distinct().Count());

        while (true)
        {
            var batch = await dispatcherA.DispatchAsync(3, "worker-drain");
            if (batch.Claimed == 0)
            {
                break;
            }
        }

        var allDelivered = handler.Delivered.Select(evt => evt.Id).ToList();
        Assert.Equal(10, allDelivered.Count);
        Assert.Equal(10, allDelivered.Distinct().Count());
        Assert.Equal(10, handler.Calls);

        var outboxRows = await Database.ListOutboxAsync();
        Assert.Equal(10, outboxRows.Count);
        Assert.All(outboxRows, row => Assert.Equal("published", row.Status));
        foreach (var row in outboxRows)
        {
            var detail = await GetOutboxDetailAsync(row.Id);
            Assert.Equal(1, detail!.AttemptCount);
        }
    }

    private async Task<Guid> ExecuteSingleSubmitAndGetOutboxIdAsync(string idempotencyKey)
    {
        using var response = await ExecuteOperationAsync(
            SubmitOperationId,
            BuildExecuteBody(OrderId, idempotencyKey));
        Assert.Equal(200, (int)response.StatusCode);
        var body = await ReadJsonAsync(response);
        Assert.Equal("Succeeded", body.GetProperty("status").GetString());
        var outbox = Assert.Single(await Database.ListOutboxAsync());
        return outbox.Id;
    }

    private async Task<OutboxDetail?> GetOutboxDetailAsync(Guid id)
    {
        await using var connection = await Database.OpenConnectionAsync();
        await using var command = new NpgsqlCommand(
            """
            SELECT id, status, attempt_count, max_attempts, next_attempt_at, lease_owner,
                   lease_until, last_error, published_at, event_type, payload::text, execution_id
            FROM operation.outbox_event
            WHERE id = @id
            """,
            connection);
        command.Parameters.AddWithValue("id", id);
        await using var reader = await command.ExecuteReaderAsync();
        if (!await reader.ReadAsync())
        {
            return null;
        }

        return new OutboxDetail(
            reader.GetGuid(0),
            reader.GetString(1),
            reader.GetInt32(2),
            reader.GetInt32(3),
            reader.GetFieldValue<DateTimeOffset>(4),
            reader.IsDBNull(5) ? null : reader.GetString(5),
            reader.IsDBNull(6) ? null : reader.GetFieldValue<DateTimeOffset>(6),
            reader.IsDBNull(7) ? null : reader.GetString(7),
            reader.IsDBNull(8) ? null : reader.GetFieldValue<DateTimeOffset>(8),
            reader.GetString(9),
            reader.GetString(10),
            reader.IsDBNull(11) ? null : reader.GetGuid(11));
    }

    private async Task SetMaxAttemptsAsync(Guid id, int maxAttempts)
    {
        await using var connection = await Database.OpenConnectionAsync();
        await using var command = new NpgsqlCommand(
            "UPDATE operation.outbox_event SET max_attempts = @max_attempts WHERE id = @id",
            connection);
        command.Parameters.AddWithValue("max_attempts", maxAttempts);
        command.Parameters.AddWithValue("id", id);
        Assert.Equal(1, await command.ExecuteNonQueryAsync());
    }

    private async Task SetLeaseAsync(Guid id, string leaseOwner, DateTimeOffset leaseUntil)
    {
        await using var connection = await Database.OpenConnectionAsync();
        await using var command = new NpgsqlCommand(
            """
            UPDATE operation.outbox_event
            SET lease_owner = @lease_owner,
                lease_until = @lease_until
            WHERE id = @id
            """,
            connection);
        command.Parameters.AddWithValue("lease_owner", leaseOwner);
        command.Parameters.AddWithValue("lease_until", leaseUntil);
        command.Parameters.AddWithValue("id", id);
        Assert.Equal(1, await command.ExecuteNonQueryAsync());
    }

    private async Task ResetOutboxToPendingAsync(Guid id, DateTimeOffset nextAttemptAt)
    {
        await using var connection = await Database.OpenConnectionAsync();
        await using var command = new NpgsqlCommand(
            """
            UPDATE operation.outbox_event
            SET status = 'pending',
                lease_owner = NULL,
                lease_until = NULL,
                published_at = NULL,
                next_attempt_at = @next_attempt_at
            WHERE id = @id
            """,
            connection);
        command.Parameters.AddWithValue("next_attempt_at", nextAttemptAt);
        command.Parameters.AddWithValue("id", id);
        Assert.Equal(1, await command.ExecuteNonQueryAsync());
    }
}
