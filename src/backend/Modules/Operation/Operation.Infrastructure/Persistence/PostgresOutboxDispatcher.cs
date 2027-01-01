using System.Text.Json;
using LowCodePlatform.Infrastructure;
using LowCodePlatform.Operation.Application.Abstractions;
using Npgsql;
using NpgsqlTypes;

namespace LowCodePlatform.Operation.Infrastructure.Persistence;

/// <summary>
/// Lease-based transactional outbox dispatcher over <c>operation.outbox_event</c>.
/// <para>
/// Claiming uses <c>FOR UPDATE SKIP LOCKED</c> inside a short transaction so concurrent workers
/// never claim the same row; the lease is committed before delivery begins. Successful delivery
/// marks the row published. Retryable failures increment the attempt counter and schedule the
/// next attempt with capped exponential backoff; once <c>max_attempts</c> is reached the row
/// moves to <c>dead_letter</c>. Non-retryable failures go straight to <c>dead_letter</c>.
/// Delivery is at-least-once: a worker crash after claim leaves an expiring lease and another
/// worker reclaims the event after lease expiry.
/// </para>
/// </summary>
public sealed class PostgresOutboxDispatcher : IOutboxDispatcher, IOperationOutboxStore
{
    private const int DefaultLimit = 50;
    private const int MaxLimit = 500;
    private const int MaxBackoffSeconds = 3600;

    private const string ClaimSql = """
        WITH claimed AS (
            SELECT id
            FROM operation.outbox_event
            WHERE status IN ('pending', 'failed')
              AND (
                    (lease_until IS NOT NULL AND lease_until <= @now)
                    OR (lease_until IS NULL AND next_attempt_at <= @now)
                  )
            ORDER BY next_attempt_at ASC, created_at ASC, id ASC
            LIMIT @batch_size
            FOR UPDATE SKIP LOCKED
        )
        UPDATE operation.outbox_event e
        SET lease_owner = @worker_id,
            lease_until = @lease_until
        FROM claimed
        WHERE e.id = claimed.id
        RETURNING e.id,
                  e.execution_id,
                  e.application_id,
                  e.event_type,
                  e.aggregate_type,
                  e.aggregate_id,
                  e.payload::text,
                  e.status,
                  e.attempt_count,
                  e.max_attempts,
                  e.next_attempt_at,
                  e.lease_owner,
                  e.lease_until,
                  e.last_error,
                  e.correlation_id,
                  e.created_at,
                  e.published_at
        """;

    private const string MarkPublishedSql = """
        UPDATE operation.outbox_event
        SET status = 'published',
            published_at = @now,
            attempt_count = attempt_count + 1,
            lease_owner = NULL,
            lease_until = NULL,
            last_error = NULL
        WHERE id = @id
          AND lease_owner = @worker_id
        """;

    private const string MarkFailedSql = """
        UPDATE operation.outbox_event
        SET status = 'failed',
            attempt_count = @attempt_count,
            next_attempt_at = @next_attempt_at,
            lease_owner = NULL,
            lease_until = NULL,
            last_error = @last_error
        WHERE id = @id
          AND lease_owner = @worker_id
        """;

    private const string MarkDeadLetterSql = """
        UPDATE operation.outbox_event
        SET status = 'dead_letter',
            attempt_count = @attempt_count,
            next_attempt_at = @now,
            lease_owner = NULL,
            lease_until = NULL,
            last_error = @last_error
        WHERE id = @id
          AND lease_owner = @worker_id
        """;

    private const string ListSql = """
        SELECT id,
               execution_id,
               application_id,
               event_type,
               aggregate_type,
               aggregate_id,
               payload::text,
               status,
               attempt_count,
               max_attempts,
               next_attempt_at,
               lease_owner,
               lease_until,
               last_error,
               correlation_id,
               created_at,
               published_at
        FROM operation.outbox_event
        WHERE (@status IS NULL OR status = @status)
        ORDER BY created_at ASC, id ASC
        LIMIT @limit
        """;

    private readonly Func<CancellationToken, Task<NpgsqlConnection>> _openConnection;
    private readonly IOutboxDeliveryHandler _handler;
    private readonly TimeProvider _timeProvider;
    private readonly TimeSpan _leaseDuration;

    public PostgresOutboxDispatcher(
        PostgresConnectionFactory connectionFactory,
        IOutboxDeliveryHandler handler,
        TimeProvider timeProvider,
        TimeSpan? leaseDuration = null)
    {
        ArgumentNullException.ThrowIfNull(connectionFactory);
        _openConnection = connectionFactory.OpenConnectionAsync;
        _handler = handler ?? throw new ArgumentNullException(nameof(handler));
        _timeProvider = timeProvider ?? throw new ArgumentNullException(nameof(timeProvider));
        _leaseDuration = NormalizeLeaseDuration(leaseDuration);
    }

    public PostgresOutboxDispatcher(
        string connectionString,
        IOutboxDeliveryHandler handler,
        TimeProvider? timeProvider = null,
        TimeSpan? leaseDuration = null)
    {
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            throw new ArgumentException("Connection string must not be empty.", nameof(connectionString));
        }

        _openConnection = async cancellationToken =>
        {
            var connection = new NpgsqlConnection(connectionString);
            await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
            return connection;
        };
        _handler = handler ?? throw new ArgumentNullException(nameof(handler));
        _timeProvider = timeProvider ?? TimeProvider.System;
        _leaseDuration = NormalizeLeaseDuration(leaseDuration);
    }

    public async Task<OutboxDispatchBatchResult> DispatchAsync(
        int batchSize,
        string workerId,
        CancellationToken cancellationToken = default)
    {
        if (batchSize < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(batchSize), "batchSize must be >= 1.");
        }

        if (string.IsNullOrWhiteSpace(workerId))
        {
            throw new ArgumentException("workerId must not be empty.", nameof(workerId));
        }

        var normalizedWorkerId = workerId.Trim();
        if (normalizedWorkerId.Length > 100)
        {
            throw new ArgumentException("workerId must be at most 100 characters.", nameof(workerId));
        }

        var now = _timeProvider.GetUtcNow();
        var claimed = await ClaimAsync(batchSize, normalizedWorkerId, now, now.Add(_leaseDuration), cancellationToken)
            .ConfigureAwait(false);
        if (claimed.Count == 0)
        {
            return new OutboxDispatchBatchResult(0, 0, 0, 0);
        }

        var succeeded = 0;
        var failed = 0;
        var deadLettered = 0;
        foreach (var evt in claimed)
        {
            cancellationToken.ThrowIfCancellationRequested();

            OutboxDeliveryResult result;
            try
            {
                result = await _handler.DeliverAsync(evt, cancellationToken).ConfigureAwait(false)
                    ?? OutboxDeliveryResult.Retryable("Delivery handler returned no result.");
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                // Simulated crash/abort: leave the lease in place so it expires and is reclaimed.
                throw;
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception)
            {
                result = OutboxDeliveryResult.Retryable("Outbox delivery handler failed unexpectedly.");
            }

            var completedAt = _timeProvider.GetUtcNow();
            switch (result.Outcome)
            {
                case OutboxDeliveryOutcome.Succeeded:
                    await MarkPublishedAsync(evt.Id, normalizedWorkerId, completedAt, cancellationToken)
                        .ConfigureAwait(false);
                    succeeded++;
                    break;

                case OutboxDeliveryOutcome.RetryableFailure:
                {
                    var nextAttempt = evt.AttemptCount + 1;
                    var error = result.Error ?? "Retryable delivery failure.";
                    if (nextAttempt >= evt.MaxAttempts)
                    {
                        await MarkDeadLetterAsync(evt.Id, normalizedWorkerId, nextAttempt, error, completedAt, cancellationToken)
                            .ConfigureAwait(false);
                        deadLettered++;
                    }
                    else
                    {
                        var backoffSeconds = ComputeBackoffSeconds(nextAttempt);
                        await MarkFailedAsync(
                            evt.Id,
                            normalizedWorkerId,
                            nextAttempt,
                            completedAt.AddSeconds(backoffSeconds),
                            error,
                            cancellationToken).ConfigureAwait(false);
                        failed++;
                    }

                    break;
                }

                case OutboxDeliveryOutcome.NonRetryableFailure:
                    await MarkDeadLetterAsync(
                        evt.Id,
                        normalizedWorkerId,
                        evt.AttemptCount + 1,
                        result.Error ?? "Non-retryable delivery failure.",
                        completedAt,
                        cancellationToken).ConfigureAwait(false);
                    deadLettered++;
                    break;

                default:
                    throw new InvalidOperationException($"Unsupported delivery outcome '{result.Outcome}'.");
            }
        }

        return new OutboxDispatchBatchResult(claimed.Count, succeeded, failed, deadLettered);
    }

    public async Task<IReadOnlyList<OutboxEvent>> ListAsync(
        string? status,
        int limit,
        CancellationToken cancellationToken = default)
    {
        if (status is not null && !OutboxStatuses.All.Contains(status))
        {
            throw new ArgumentException($"Unsupported outbox status '{status}'.", nameof(status));
        }

        var effectiveLimit = limit <= 0 ? DefaultLimit : Math.Min(limit, MaxLimit);
        await using var connection = await _openConnection(cancellationToken).ConfigureAwait(false);
        await using var command = new NpgsqlCommand(ListSql, connection);
        command.Parameters.Add(new NpgsqlParameter("status", NpgsqlDbType.Varchar)
        {
            Value = status is null ? DBNull.Value : status
        });
        command.Parameters.Add(new NpgsqlParameter("limit", NpgsqlDbType.Integer) { Value = effectiveLimit });

        var events = new List<OutboxEvent>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            events.Add(ReadEvent(reader));
        }

        return events;
    }

    private async Task<IReadOnlyList<OutboxEvent>> ClaimAsync(
        int batchSize,
        string workerId,
        DateTimeOffset now,
        DateTimeOffset leaseUntil,
        CancellationToken cancellationToken)
    {
        await using var connection = await _openConnection(cancellationToken).ConfigureAwait(false);
        await using var transaction = (NpgsqlTransaction)await connection
            .BeginTransactionAsync(cancellationToken)
            .ConfigureAwait(false);
        try
        {
            var events = new List<OutboxEvent>();
            await using (var command = new NpgsqlCommand(ClaimSql, connection, transaction))
            {
                command.Parameters.Add(new NpgsqlParameter("now", NpgsqlDbType.TimestampTz) { Value = now });
                command.Parameters.Add(new NpgsqlParameter("lease_until", NpgsqlDbType.TimestampTz) { Value = leaseUntil });
                command.Parameters.Add(new NpgsqlParameter("worker_id", NpgsqlDbType.Varchar) { Value = workerId });
                command.Parameters.Add(new NpgsqlParameter("batch_size", NpgsqlDbType.Integer) { Value = batchSize });
                await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
                while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                {
                    events.Add(ReadEvent(reader));
                }
            }

            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return events;
        }
        catch
        {
            try
            {
                await transaction.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
            }
            catch
            {
                // Best-effort rollback; rethrow the original failure.
            }

            throw;
        }
    }

    private async Task MarkPublishedAsync(
        Guid eventId,
        string workerId,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        await ExecuteUpdateAsync(
            MarkPublishedSql,
            command =>
            {
                command.Parameters.Add(new NpgsqlParameter("now", NpgsqlDbType.TimestampTz) { Value = now });
                command.Parameters.Add(new NpgsqlParameter("id", NpgsqlDbType.Uuid) { Value = eventId });
                command.Parameters.Add(new NpgsqlParameter("worker_id", NpgsqlDbType.Varchar) { Value = workerId });
            },
            cancellationToken).ConfigureAwait(false);
    }

    private async Task MarkFailedAsync(
        Guid eventId,
        string workerId,
        int attemptCount,
        DateTimeOffset nextAttemptAt,
        string lastError,
        CancellationToken cancellationToken)
    {
        await ExecuteUpdateAsync(
            MarkFailedSql,
            command =>
            {
                command.Parameters.Add(new NpgsqlParameter("attempt_count", NpgsqlDbType.Integer) { Value = attemptCount });
                command.Parameters.Add(new NpgsqlParameter("next_attempt_at", NpgsqlDbType.TimestampTz) { Value = nextAttemptAt });
                command.Parameters.Add(new NpgsqlParameter("last_error", NpgsqlDbType.Text) { Value = TruncateError(lastError) });
                command.Parameters.Add(new NpgsqlParameter("id", NpgsqlDbType.Uuid) { Value = eventId });
                command.Parameters.Add(new NpgsqlParameter("worker_id", NpgsqlDbType.Varchar) { Value = workerId });
            },
            cancellationToken).ConfigureAwait(false);
    }

    private async Task MarkDeadLetterAsync(
        Guid eventId,
        string workerId,
        int attemptCount,
        string lastError,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        await ExecuteUpdateAsync(
            MarkDeadLetterSql,
            command =>
            {
                command.Parameters.Add(new NpgsqlParameter("attempt_count", NpgsqlDbType.Integer) { Value = attemptCount });
                command.Parameters.Add(new NpgsqlParameter("now", NpgsqlDbType.TimestampTz) { Value = now });
                command.Parameters.Add(new NpgsqlParameter("last_error", NpgsqlDbType.Text) { Value = TruncateError(lastError) });
                command.Parameters.Add(new NpgsqlParameter("id", NpgsqlDbType.Uuid) { Value = eventId });
                command.Parameters.Add(new NpgsqlParameter("worker_id", NpgsqlDbType.Varchar) { Value = workerId });
            },
            cancellationToken).ConfigureAwait(false);
    }

    private async Task ExecuteUpdateAsync(
        string sql,
        Action<NpgsqlCommand> configure,
        CancellationToken cancellationToken)
    {
        await using var connection = await _openConnection(cancellationToken).ConfigureAwait(false);
        await using var command = new NpgsqlCommand(sql, connection);
        configure(command);
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    private static OutboxEvent ReadEvent(NpgsqlDataReader reader) =>
        new(
            Id: reader.GetGuid(0),
            ExecutionId: reader.IsDBNull(1) ? null : reader.GetGuid(1),
            ApplicationId: reader.GetGuid(2),
            EventType: reader.GetString(3),
            AggregateType: reader.IsDBNull(4) ? null : reader.GetString(4),
            AggregateId: reader.IsDBNull(5) ? null : reader.GetGuid(5),
            Payload: ParseJson(reader.GetString(6)),
            Status: reader.GetString(7),
            AttemptCount: reader.GetInt32(8),
            MaxAttempts: reader.GetInt32(9),
            NextAttemptAt: reader.GetFieldValue<DateTimeOffset>(10),
            LeaseOwner: reader.IsDBNull(11) ? null : reader.GetString(11),
            LeaseUntil: reader.IsDBNull(12) ? null : reader.GetFieldValue<DateTimeOffset>(12),
            LastError: reader.IsDBNull(13) ? null : reader.GetString(13),
            CorrelationId: reader.IsDBNull(14) ? null : reader.GetString(14),
            CreatedAt: reader.GetFieldValue<DateTimeOffset>(15),
            PublishedAt: reader.IsDBNull(16) ? null : reader.GetFieldValue<DateTimeOffset>(16));

    private static TimeSpan NormalizeLeaseDuration(TimeSpan? leaseDuration)
    {
        var value = leaseDuration ?? TimeSpan.FromSeconds(30);
        if (value <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(leaseDuration), "Lease duration must be positive.");
        }

        return value;
    }

    private static int ComputeBackoffSeconds(int attemptCount)
    {
        var exponent = Math.Clamp(attemptCount, 0, 20);
        var seconds = 1L << exponent;
        return (int)Math.Min(seconds, MaxBackoffSeconds);
    }

    private static string TruncateError(string error) =>
        error.Length <= 4000 ? error : error[..4000];

    private static JsonElement ParseJson(string json)
    {
        using var document = JsonDocument.Parse(json);
        return document.RootElement.Clone();
    }
}
