using System.Text.Json;
using LowCodePlatform.Infrastructure;
using LowCodePlatform.Operation.Application.Abstractions;
using Npgsql;
using NpgsqlTypes;

namespace LowCodePlatform.Operation.Infrastructure.Persistence;

/// <summary>
/// Durable CAS-backed receipt storage for Operation sequence steps. Receipt writes are short,
/// independent transactions; no child Operation transaction is held open by this repository.
/// </summary>
public sealed class PostgresOperationSequenceStepReceiptRepository : IOperationSequenceStepReceiptRepository
{
    private readonly Func<CancellationToken, Task<NpgsqlConnection>> _openConnection;

    private const string SelectColumns = """
        id, application_id, parent_execution_id, step_id, step_order,
        operation_id, operation_version, status, child_idempotency_key,
        child_execution_id, input_hash, projected_output::text,
        error_code, error_message, compensation_operation_id,
        compensation_operation_version, compensation_idempotency_key,
        compensation_status, compensation_execution_id,
        compensation_error_code, compensation_error_message,
        started_at, completed_at, compensation_started_at, compensation_completed_at,
        revision, created_at, updated_at
        """;

    public PostgresOperationSequenceStepReceiptRepository(PostgresConnectionFactory connectionFactory)
    {
        ArgumentNullException.ThrowIfNull(connectionFactory);
        _openConnection = connectionFactory.OpenConnectionAsync;
    }

    public async Task<OperationSequenceStepReceiptRecord> EnsurePendingAsync(
        OperationSequenceStepReceiptCreateRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        await using var connection = await _openConnection(cancellationToken).ConfigureAwait(false);
        await using (var insert = new NpgsqlCommand(
            """
            INSERT INTO operation.sequence_step_receipt (
                id, application_id, parent_execution_id, step_id, step_order,
                operation_id, operation_version, status, child_idempotency_key,
                input_hash, compensation_operation_id, compensation_operation_version,
                compensation_idempotency_key)
            VALUES (
                @id, @application_id, @parent_execution_id, @step_id, @step_order,
                @operation_id, @operation_version, 'Pending', @child_idempotency_key,
                @input_hash, @compensation_operation_id, @compensation_operation_version,
                @compensation_idempotency_key)
            ON CONFLICT (parent_execution_id, step_id) DO NOTHING
            """,
            connection))
        {
            AddCreateParameters(insert, request);
            await insert.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        await using var select = new NpgsqlCommand(
            $"SELECT {SelectColumns} FROM operation.sequence_step_receipt WHERE parent_execution_id = @parent_execution_id AND step_id = @step_id",
            connection);
        select.Parameters.AddWithValue("parent_execution_id", request.ParentExecutionId);
        select.Parameters.AddWithValue("step_id", request.StepId);
        await using var reader = await select.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            throw new InvalidOperationException("Sequence step receipt could not be read after insert.");

        var receipt = ReadReceipt(reader);
        if (receipt.ApplicationId != request.ApplicationId
            || receipt.StepOrder != request.StepOrder
            || !string.Equals(receipt.OperationId, request.OperationId, StringComparison.Ordinal)
            || receipt.OperationVersion != request.OperationVersion
            || !string.Equals(receipt.ChildIdempotencyKey, request.ChildIdempotencyKey, StringComparison.Ordinal)
            || !string.Equals(receipt.InputHash, request.InputHash, StringComparison.Ordinal)
            || !string.Equals(receipt.CompensationOperationId, request.CompensationOperationId, StringComparison.Ordinal)
            || receipt.CompensationOperationVersion != request.CompensationOperationVersion
            || !string.Equals(receipt.CompensationIdempotencyKey, request.CompensationIdempotencyKey, StringComparison.Ordinal))
        {
            throw new InvalidOperationException("An existing sequence step receipt does not match the pinned sequence definition or mapped input.");
        }

        return receipt;
    }

    public async Task<OperationSequenceStepReceiptRecord?> GetAsync(
        Guid parentExecutionId,
        string stepId,
        CancellationToken cancellationToken = default)
    {
        await using var connection = await _openConnection(cancellationToken).ConfigureAwait(false);
        await using var command = new NpgsqlCommand(
            $"SELECT {SelectColumns} FROM operation.sequence_step_receipt WHERE parent_execution_id = @parent_execution_id AND step_id = @step_id",
            connection);
        command.Parameters.AddWithValue("parent_execution_id", parentExecutionId);
        command.Parameters.AddWithValue("step_id", stepId);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        return await reader.ReadAsync(cancellationToken).ConfigureAwait(false) ? ReadReceipt(reader) : null;
    }

    public async Task<IReadOnlyList<OperationSequenceStepReceiptRecord>> ListByParentAsync(
        Guid parentExecutionId,
        CancellationToken cancellationToken = default)
    {
        await using var connection = await _openConnection(cancellationToken).ConfigureAwait(false);
        await using var command = new NpgsqlCommand(
            $"SELECT {SelectColumns} FROM operation.sequence_step_receipt WHERE parent_execution_id = @parent_execution_id ORDER BY step_order",
            connection);
        command.Parameters.AddWithValue("parent_execution_id", parentExecutionId);
        var receipts = new List<OperationSequenceStepReceiptRecord>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            receipts.Add(ReadReceipt(reader));
        return receipts;
    }

    public async Task<bool> TryUpdateAsync(
        Guid receiptId,
        long expectedRevision,
        OperationSequenceStepReceiptUpdate update,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(update);
        await using var connection = await _openConnection(cancellationToken).ConfigureAwait(false);
        await using var command = new NpgsqlCommand(
            """
            UPDATE operation.sequence_step_receipt
            SET status = @status,
                child_execution_id = @child_execution_id,
                projected_output = @projected_output,
                error_code = @error_code,
                error_message = @error_message,
                compensation_status = @compensation_status,
                compensation_execution_id = @compensation_execution_id,
                compensation_error_code = @compensation_error_code,
                compensation_error_message = @compensation_error_message,
                started_at = @started_at,
                completed_at = @completed_at,
                compensation_started_at = @compensation_started_at,
                compensation_completed_at = @compensation_completed_at,
                revision = revision + 1,
                updated_at = now()
            WHERE id = @id
              AND revision = @expected_revision
              AND (
                    (status = 'Pending' AND @status = 'Running')
                 OR (status = 'Running' AND @status IN ('Running', 'Succeeded', 'Failed'))
                 OR (status = 'Succeeded' AND @status = 'Succeeded')
                 OR (status = 'Failed' AND @status = 'Failed')
              )
              AND (
                    compensation_status IS NOT DISTINCT FROM @compensation_status
                 OR (compensation_status IS NULL AND @compensation_status IN ('Pending', 'Running'))
                 OR (compensation_status = 'Pending' AND @compensation_status = 'Running')
                 OR (compensation_status = 'Running' AND @compensation_status IN ('Running', 'Compensated', 'CompensationFailed'))
              )
            """,
            connection);
        command.Parameters.AddWithValue("id", receiptId);
        command.Parameters.AddWithValue("expected_revision", expectedRevision);
        command.Parameters.AddWithValue("status", update.Status);
        AddNullableUuid(command, "child_execution_id", update.ChildExecutionId);
        AddNullableJsonb(command, "projected_output", update.ProjectedOutput);
        AddNullableText(command, "error_code", update.ErrorCode, 100);
        AddNullableText(command, "error_message", update.ErrorMessage, 500);
        AddNullableText(command, "compensation_status", update.CompensationStatus, 30);
        AddNullableUuid(command, "compensation_execution_id", update.CompensationExecutionId);
        AddNullableText(command, "compensation_error_code", update.CompensationErrorCode, 100);
        AddNullableText(command, "compensation_error_message", update.CompensationErrorMessage, 500);
        AddNullableTimestamp(command, "started_at", update.StartedAt);
        AddNullableTimestamp(command, "completed_at", update.CompletedAt);
        AddNullableTimestamp(command, "compensation_started_at", update.CompensationStartedAt);
        AddNullableTimestamp(command, "compensation_completed_at", update.CompensationCompletedAt);
        return await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) == 1;
    }

    private static void AddCreateParameters(NpgsqlCommand command, OperationSequenceStepReceiptCreateRequest request)
    {
        command.Parameters.AddWithValue("id", request.Id);
        command.Parameters.AddWithValue("application_id", request.ApplicationId);
        command.Parameters.AddWithValue("parent_execution_id", request.ParentExecutionId);
        command.Parameters.AddWithValue("step_id", request.StepId);
        command.Parameters.AddWithValue("step_order", request.StepOrder);
        command.Parameters.AddWithValue("operation_id", request.OperationId);
        command.Parameters.AddWithValue("operation_version", request.OperationVersion);
        command.Parameters.AddWithValue("child_idempotency_key", request.ChildIdempotencyKey);
        command.Parameters.AddWithValue("input_hash", request.InputHash);
        AddNullableText(command, "compensation_operation_id", request.CompensationOperationId, 150);
        if (request.CompensationOperationVersion is { } compensationVersion)
            command.Parameters.AddWithValue("compensation_operation_version", compensationVersion);
        else
            command.Parameters.Add(new NpgsqlParameter("compensation_operation_version", NpgsqlDbType.Integer) { Value = DBNull.Value });
        AddNullableText(command, "compensation_idempotency_key", request.CompensationIdempotencyKey, 200);
    }

    private static OperationSequenceStepReceiptRecord ReadReceipt(NpgsqlDataReader reader)
    {
        JsonElement? projectedOutput = null;
        if (!reader.IsDBNull(11))
        {
            using var document = JsonDocument.Parse(reader.GetString(11));
            projectedOutput = document.RootElement.Clone();
        }

        return new OperationSequenceStepReceiptRecord(
            reader.GetGuid(0),
            reader.GetGuid(1),
            reader.GetGuid(2),
            reader.GetString(3),
            reader.GetInt16(4),
            reader.GetString(5),
            reader.GetInt32(6),
            reader.GetString(7),
            reader.GetString(8),
            reader.IsDBNull(9) ? null : reader.GetGuid(9),
            reader.GetString(10),
            projectedOutput,
            reader.IsDBNull(12) ? null : reader.GetString(12),
            reader.IsDBNull(13) ? null : reader.GetString(13),
            reader.IsDBNull(14) ? null : reader.GetString(14),
            reader.IsDBNull(15) ? null : reader.GetInt32(15),
            reader.IsDBNull(16) ? null : reader.GetString(16),
            reader.IsDBNull(17) ? null : reader.GetString(17),
            reader.IsDBNull(18) ? null : reader.GetGuid(18),
            reader.IsDBNull(19) ? null : reader.GetString(19),
            reader.IsDBNull(20) ? null : reader.GetString(20),
            ReadNullableTimestamp(reader, 21),
            ReadNullableTimestamp(reader, 22),
            ReadNullableTimestamp(reader, 23),
            ReadNullableTimestamp(reader, 24),
            reader.GetInt64(25),
            reader.GetFieldValue<DateTimeOffset>(26),
            reader.GetFieldValue<DateTimeOffset>(27));
    }

    private static DateTimeOffset? ReadNullableTimestamp(NpgsqlDataReader reader, int ordinal) =>
        reader.IsDBNull(ordinal) ? null : reader.GetFieldValue<DateTimeOffset>(ordinal);

    private static void AddNullableUuid(NpgsqlCommand command, string name, Guid? value) =>
        command.Parameters.Add(new NpgsqlParameter(name, NpgsqlDbType.Uuid) { Value = (object?)value ?? DBNull.Value });

    private static void AddNullableJsonb(NpgsqlCommand command, string name, JsonElement? value) =>
        command.Parameters.Add(new NpgsqlParameter(name, NpgsqlDbType.Jsonb)
        {
            Value = value is { } json ? (object)json.GetRawText() : DBNull.Value
        });

    private static void AddNullableText(NpgsqlCommand command, string name, string? value, int size)
    {
        var parameter = new NpgsqlParameter(name, NpgsqlDbType.Varchar)
        {
            Value = (object?)value ?? DBNull.Value,
            Size = size
        };
        command.Parameters.Add(parameter);
    }

    private static void AddNullableTimestamp(NpgsqlCommand command, string name, DateTimeOffset? value) =>
        command.Parameters.Add(new NpgsqlParameter(name, NpgsqlDbType.TimestampTz) { Value = (object?)value ?? DBNull.Value });
}
