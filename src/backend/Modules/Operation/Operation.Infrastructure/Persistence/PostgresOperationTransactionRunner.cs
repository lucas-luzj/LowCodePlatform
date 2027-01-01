using System.Data.Common;
using System.Text.Json;
using LowCodePlatform.BusinessData.Contracts;
using LowCodePlatform.Infrastructure;
using LowCodePlatform.Operation.Application.Abstractions;
using LowCodePlatform.Operation.Contracts;
using Npgsql;
using NpgsqlTypes;

namespace LowCodePlatform.Operation.Infrastructure.Persistence;

/// <summary>
/// Runs an <see cref="IOperationTransaction"/> over a single NpgsqlConnection and a single
/// NpgsqlTransaction. Commits only when the work delegate succeeds; rolls back on any exception
/// and rethrows the original failure.
/// </summary>
public sealed class PostgresOperationTransactionRunner : IOperationTransactionRunner
{
    private readonly Func<CancellationToken, Task<NpgsqlConnection>> _openConnection;

    public PostgresOperationTransactionRunner(PostgresConnectionFactory connectionFactory)
    {
        ArgumentNullException.ThrowIfNull(connectionFactory);
        _openConnection = connectionFactory.OpenConnectionAsync;
    }

    public PostgresOperationTransactionRunner(string connectionString)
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
    }

    public async Task<T> ExecuteAsync<T>(
        Func<IOperationTransaction, CancellationToken, Task<T>> work,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(work);

        await using var connection = await _openConnection(cancellationToken).ConfigureAwait(false);
        await using var transaction = (NpgsqlTransaction)await connection
            .BeginTransactionAsync(cancellationToken)
            .ConfigureAwait(false);
        var operationTransaction = new PostgresOperationTransaction(connection, transaction);
        try
        {
            var result = await work(operationTransaction, cancellationToken).ConfigureAwait(false);
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return result;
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
}

internal sealed class PostgresOperationTransaction : IOperationTransaction
{
    private readonly NpgsqlConnection _connection;
    private readonly NpgsqlTransaction _transaction;

    public PostgresOperationTransaction(NpgsqlConnection connection, NpgsqlTransaction transaction)
    {
        _connection = connection ?? throw new ArgumentNullException(nameof(connection));
        _transaction = transaction ?? throw new ArgumentNullException(nameof(transaction));
    }

    DbConnection IBusinessDataTransactionScope.Connection => _connection;

    DbTransaction IBusinessDataTransactionScope.Transaction => _transaction;

    public async Task<OperationRecordSnapshot?> GetRecordSnapshotAsync(
        Guid applicationId,
        Guid entityId,
        Guid recordId,
        CancellationToken cancellationToken = default)
    {
        const string sql = """
            SELECT id, application_id, entity_id, version, data::text,
                   owner_department_id, owner_user_id, created_by
            FROM business.business_record
            WHERE id = @id
              AND application_id = @application_id
              AND entity_id = @entity_id
              AND deleted_at IS NULL
            """;

        await using var command = CreateCommand(sql);
        command.Parameters.Add(new NpgsqlParameter("id", NpgsqlDbType.Uuid) { Value = recordId });
        command.Parameters.Add(new NpgsqlParameter("application_id", NpgsqlDbType.Uuid) { Value = applicationId });
        command.Parameters.Add(new NpgsqlParameter("entity_id", NpgsqlDbType.Uuid) { Value = entityId });
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            return null;
        }

        return ReadSnapshot(reader);
    }

    public async Task<OperationRecordSnapshot?> LockRecordAsync(
        Guid applicationId,
        Guid entityId,
        Guid recordId,
        CancellationToken cancellationToken = default)
    {
        const string sql = """
            SELECT id, application_id, entity_id, version, data::text,
                   owner_department_id, owner_user_id, created_by
            FROM business.business_record
            WHERE id = @id
              AND application_id = @application_id
              AND entity_id = @entity_id
              AND deleted_at IS NULL
            FOR UPDATE
            """;

        await using var command = CreateCommand(sql);
        command.Parameters.Add(new NpgsqlParameter("id", NpgsqlDbType.Uuid) { Value = recordId });
        command.Parameters.Add(new NpgsqlParameter("application_id", NpgsqlDbType.Uuid) { Value = applicationId });
        command.Parameters.Add(new NpgsqlParameter("entity_id", NpgsqlDbType.Uuid) { Value = entityId });
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            return null;
        }

        return ReadSnapshot(reader);
    }

    private static OperationRecordSnapshot ReadSnapshot(NpgsqlDataReader reader) =>
        new(
            Id: reader.GetGuid(0),
            ApplicationId: reader.GetGuid(1),
            EntityId: reader.GetGuid(2),
            Version: reader.GetInt64(3),
            Data: ParseJson(reader.GetString(4)),
            OwnerDepartmentId: reader.IsDBNull(5) ? null : reader.GetGuid(5),
            OwnerUserId: reader.IsDBNull(6) ? null : reader.GetGuid(6),
            CreatedBy: reader.GetGuid(7));

    public async Task<OperationRecordSnapshot?> LockRecordIncludingDeletedAsync(
        Guid applicationId,
        Guid entityId,
        Guid recordId,
        CancellationToken cancellationToken = default)
    {
        const string sql = """
            SELECT id, application_id, entity_id, version, data::text,
                   owner_department_id, owner_user_id, created_by
            FROM business.business_record
            WHERE id = @id
              AND application_id = @application_id
              AND entity_id = @entity_id
            FOR UPDATE
            """;

        await using var command = CreateCommand(sql);
        command.Parameters.Add(new NpgsqlParameter("id", NpgsqlDbType.Uuid) { Value = recordId });
        command.Parameters.Add(new NpgsqlParameter("application_id", NpgsqlDbType.Uuid) { Value = applicationId });
        command.Parameters.Add(new NpgsqlParameter("entity_id", NpgsqlDbType.Uuid) { Value = entityId });
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            return null;
        }

        return ReadSnapshot(reader);
    }

    public async Task<bool> RecordExistsIncludingDeletedAsync(
        Guid applicationId,
        Guid entityId,
        Guid recordId,
        CancellationToken cancellationToken = default)
    {
        const string sql = """
            SELECT EXISTS (
                SELECT 1
                FROM business.business_record
                WHERE id = @id
                  AND application_id = @application_id
                  AND entity_id = @entity_id
            )
            """;

        await using var command = CreateCommand(sql);
        command.Parameters.Add(new NpgsqlParameter("id", NpgsqlDbType.Uuid) { Value = recordId });
        command.Parameters.Add(new NpgsqlParameter("application_id", NpgsqlDbType.Uuid) { Value = applicationId });
        command.Parameters.Add(new NpgsqlParameter("entity_id", NpgsqlDbType.Uuid) { Value = entityId });
        return (bool)(await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false))!;
    }

    public async Task InsertRecordAsync(
        OperationRecordInsert record,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(record);
        const string sql = """
            INSERT INTO business.business_record
                (id, application_id, entity_id, definition_version, mapping_version,
                 owner_department_id, owner_user_id, created_by, created_at,
                 modified_by, modified_at, deleted_at, deleted_by, version, data)
            VALUES
                (@id, @application_id, @entity_id, @definition_version, @mapping_version,
                 @owner_department_id, @owner_user_id, @created_by, @created_at,
                 @modified_by, @modified_at, NULL, NULL, 1, @data)
            """;

        await using var command = CreateCommand(sql);
        command.Parameters.Add(new NpgsqlParameter("id", NpgsqlDbType.Uuid) { Value = record.Id });
        command.Parameters.Add(new NpgsqlParameter("application_id", NpgsqlDbType.Uuid) { Value = record.ApplicationId });
        command.Parameters.Add(new NpgsqlParameter("entity_id", NpgsqlDbType.Uuid) { Value = record.EntityId });
        command.Parameters.Add(new NpgsqlParameter("definition_version", NpgsqlDbType.Integer) { Value = record.DefinitionVersion });
        command.Parameters.Add(new NpgsqlParameter("mapping_version", NpgsqlDbType.Integer) { Value = record.MappingVersion });
        AddNullableUuid(command, "owner_department_id", record.OwnerDepartmentId);
        AddNullableUuid(command, "owner_user_id", record.OwnerUserId);
        command.Parameters.Add(new NpgsqlParameter("created_by", NpgsqlDbType.Uuid) { Value = record.CreatedBy });
        command.Parameters.Add(new NpgsqlParameter("created_at", NpgsqlDbType.TimestampTz) { Value = record.CreatedAt });
        command.Parameters.Add(new NpgsqlParameter("modified_by", NpgsqlDbType.Uuid) { Value = record.ModifiedBy });
        command.Parameters.Add(new NpgsqlParameter("modified_at", NpgsqlDbType.TimestampTz) { Value = record.ModifiedAt });
        command.Parameters.Add(new NpgsqlParameter("data", NpgsqlDbType.Jsonb) { Value = JsonSerializer.Serialize(record.Data) });
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task<bool> SoftDeleteRecordAsync(
        Guid recordId,
        Guid applicationId,
        Guid entityId,
        long expectedVersion,
        Guid deletedBy,
        DateTimeOffset deletedAt,
        CancellationToken cancellationToken = default)
    {
        const string sql = """
            UPDATE business.business_record
            SET deleted_at = @deleted_at,
                deleted_by = @deleted_by,
                modified_by = @deleted_by,
                modified_at = @deleted_at,
                version = version + 1
            WHERE id = @id
              AND application_id = @application_id
              AND entity_id = @entity_id
              AND version = @expected_version
              AND deleted_at IS NULL
            """;

        await using var command = CreateCommand(sql);
        command.Parameters.Add(new NpgsqlParameter("deleted_at", NpgsqlDbType.TimestampTz) { Value = deletedAt });
        command.Parameters.Add(new NpgsqlParameter("deleted_by", NpgsqlDbType.Uuid) { Value = deletedBy });
        command.Parameters.Add(new NpgsqlParameter("id", NpgsqlDbType.Uuid) { Value = recordId });
        command.Parameters.Add(new NpgsqlParameter("application_id", NpgsqlDbType.Uuid) { Value = applicationId });
        command.Parameters.Add(new NpgsqlParameter("entity_id", NpgsqlDbType.Uuid) { Value = entityId });
        command.Parameters.Add(new NpgsqlParameter("expected_version", NpgsqlDbType.Bigint) { Value = expectedVersion });
        var affected = await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        return affected == 1;
    }

    public async Task<bool> UpdateRecordAsync(
        Guid recordId,
        Guid applicationId,
        Guid entityId,
        long expectedVersion,
        JsonElement data,
        Guid modifiedBy,
        DateTimeOffset modifiedAt,
        CancellationToken cancellationToken = default)
    {
        const string sql = """
            UPDATE business.business_record
            SET data = @data,
                version = version + 1,
                modified_by = @modified_by,
                modified_at = @modified_at
            WHERE id = @id
              AND application_id = @application_id
              AND entity_id = @entity_id
              AND version = @expected_version
              AND deleted_at IS NULL
            """;

        await using var command = CreateCommand(sql);
        command.Parameters.Add(new NpgsqlParameter("data", NpgsqlDbType.Jsonb) { Value = JsonSerializer.Serialize(data) });
        command.Parameters.Add(new NpgsqlParameter("modified_by", NpgsqlDbType.Uuid) { Value = modifiedBy });
        command.Parameters.Add(new NpgsqlParameter("modified_at", NpgsqlDbType.TimestampTz) { Value = modifiedAt });
        command.Parameters.Add(new NpgsqlParameter("id", NpgsqlDbType.Uuid) { Value = recordId });
        command.Parameters.Add(new NpgsqlParameter("application_id", NpgsqlDbType.Uuid) { Value = applicationId });
        command.Parameters.Add(new NpgsqlParameter("entity_id", NpgsqlDbType.Uuid) { Value = entityId });
        command.Parameters.Add(new NpgsqlParameter("expected_version", NpgsqlDbType.Bigint) { Value = expectedVersion });
        var affected = await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        return affected == 1;
    }

    public async Task InsertExecutionAsync(
        OperationExecutionRecord record,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(record);
        const string sql = """
            INSERT INTO operation.execution
                (id, application_id, operation_id, operation_version, principal_id, active_department_id,
                 target_entity_id, target_record_id, idempotency_key, input_hash, status, result_code,
                 result_message, output, correlation_id, started_at, completed_at, rule_versions)
            VALUES
                (@id, @application_id, @operation_id, @operation_version, @principal_id, @active_department_id,
                 @target_entity_id, @target_record_id, @idempotency_key, @input_hash, @status, @result_code,
                 @result_message, @output, @correlation_id, @started_at, @completed_at, @rule_versions)
            """;

        await using var command = CreateCommand(sql);
        command.Parameters.Add(new NpgsqlParameter("id", NpgsqlDbType.Uuid) { Value = record.Id });
        command.Parameters.Add(new NpgsqlParameter("application_id", NpgsqlDbType.Uuid) { Value = record.ApplicationId });
        command.Parameters.Add(new NpgsqlParameter("operation_id", NpgsqlDbType.Varchar) { Value = record.OperationId });
        command.Parameters.Add(new NpgsqlParameter("operation_version", NpgsqlDbType.Integer) { Value = record.OperationVersion });
        command.Parameters.Add(new NpgsqlParameter("principal_id", NpgsqlDbType.Uuid) { Value = record.PrincipalId });
        AddNullableUuid(command, "active_department_id", record.ActiveDepartmentId);
        AddNullableVarchar(command, "target_entity_id", record.TargetEntityId);
        AddNullableUuid(command, "target_record_id", record.TargetRecordId);
        AddNullableVarchar(command, "idempotency_key", record.IdempotencyKey);
        command.Parameters.Add(new NpgsqlParameter("input_hash", NpgsqlDbType.Varchar) { Value = record.InputHash });
        command.Parameters.Add(new NpgsqlParameter("status", NpgsqlDbType.Varchar) { Value = record.Status });
        AddNullableVarchar(command, "result_code", record.ResultCode);
        AddNullableText(command, "result_message", record.ResultMessage);
        AddNullableJson(command, "output", record.Output);
        command.Parameters.Add(new NpgsqlParameter("correlation_id", NpgsqlDbType.Varchar) { Value = record.CorrelationId });
        command.Parameters.Add(new NpgsqlParameter("started_at", NpgsqlDbType.TimestampTz) { Value = record.StartedAt });
        command.Parameters.Add(new NpgsqlParameter("completed_at", NpgsqlDbType.TimestampTz)
        {
            Value = record.CompletedAt.HasValue ? record.CompletedAt.Value : DBNull.Value
        });
        command.Parameters.Add(new NpgsqlParameter("rule_versions", NpgsqlDbType.Jsonb) { Value = JsonSerializer.Serialize(record.RuleVersions) });
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task UpdateExecutionAsync(
        Guid executionId,
        string status,
        string? resultCode,
        string? resultMessage,
        JsonElement? output,
        DateTimeOffset completedAt,
        CancellationToken cancellationToken = default)
    {
        const string sql = """
            UPDATE operation.execution
            SET status = @status,
                result_code = @result_code,
                result_message = @result_message,
                output = @output,
                completed_at = @completed_at
            WHERE id = @id
            """;

        await using var command = CreateCommand(sql);
        command.Parameters.Add(new NpgsqlParameter("status", NpgsqlDbType.Varchar) { Value = status });
        AddNullableVarchar(command, "result_code", resultCode);
        AddNullableText(command, "result_message", resultMessage);
        AddNullableJson(command, "output", output);
        command.Parameters.Add(new NpgsqlParameter("completed_at", NpgsqlDbType.TimestampTz) { Value = completedAt });
        command.Parameters.Add(new NpgsqlParameter("id", NpgsqlDbType.Uuid) { Value = executionId });
        var affected = await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        if (affected != 1)
        {
            throw new InvalidOperationException($"Execution record '{executionId:D}' was not found for update.");
        }
    }

    public async Task<OperationExecutionRecord?> GetExecutionAsync(
        Guid executionId,
        CancellationToken cancellationToken = default)
    {
        const string sql = """
            SELECT id, application_id, operation_id, operation_version, principal_id, active_department_id,
                   target_entity_id, target_record_id, idempotency_key, input_hash, status, result_code,
                   result_message, output::text, correlation_id, started_at, completed_at, rule_versions::text
            FROM operation.execution
            WHERE id = @id
            LIMIT 1
            """;

        await using var command = CreateCommand(sql);
        command.Parameters.Add(new NpgsqlParameter("id", NpgsqlDbType.Uuid) { Value = executionId });
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            return null;
        }

        return new OperationExecutionRecord(
            Id: reader.GetGuid(0),
            ApplicationId: reader.GetGuid(1),
            OperationId: reader.GetString(2),
            OperationVersion: reader.GetInt32(3),
            PrincipalId: reader.GetGuid(4),
            ActiveDepartmentId: reader.IsDBNull(5) ? null : reader.GetGuid(5),
            TargetEntityId: reader.IsDBNull(6) ? null : reader.GetString(6),
            TargetRecordId: reader.IsDBNull(7) ? null : reader.GetGuid(7),
            IdempotencyKey: reader.IsDBNull(8) ? null : reader.GetString(8),
            InputHash: reader.GetString(9),
            Status: reader.GetString(10),
            ResultCode: reader.IsDBNull(11) ? null : reader.GetString(11),
            ResultMessage: reader.IsDBNull(12) ? null : reader.GetString(12),
            Output: reader.IsDBNull(13) ? null : ParseJson(reader.GetString(13)),
            CorrelationId: reader.GetString(14),
            StartedAt: reader.GetFieldValue<DateTimeOffset>(15),
            CompletedAt: reader.IsDBNull(16) ? null : reader.GetFieldValue<DateTimeOffset>(16),
            RuleVersions: ParseJson(reader.GetString(17)));
    }

    public async Task<OperationIdempotencyRecord?> FindIdempotencyByKeyAsync(
        Guid applicationId,
        string operationId,
        int operationVersion,
        Guid principalId,
        string idempotencyKey,
        CancellationToken cancellationToken = default)
    {
        const string sql = """
            SELECT id, application_id, operation_id, operation_version, principal_id,
                   idempotency_key, input_hash, active_department_id, target_record_id,
                   expected_version, request_fingerprint, status, execution_id,
                   created_at, updated_at, expires_at
            FROM operation.idempotency_record
            WHERE application_id = @application_id
              AND operation_id = @operation_id
              AND operation_version = @operation_version
              AND principal_id = @principal_id
              AND idempotency_key = @idempotency_key
            ORDER BY created_at ASC, id ASC
            LIMIT 1
            """;

        await using var command = CreateCommand(sql);
        command.Parameters.Add(new NpgsqlParameter("application_id", NpgsqlDbType.Uuid) { Value = applicationId });
        command.Parameters.Add(new NpgsqlParameter("operation_id", NpgsqlDbType.Varchar) { Value = operationId });
        command.Parameters.Add(new NpgsqlParameter("operation_version", NpgsqlDbType.Integer) { Value = operationVersion });
        command.Parameters.Add(new NpgsqlParameter("principal_id", NpgsqlDbType.Uuid) { Value = principalId });
        command.Parameters.Add(new NpgsqlParameter("idempotency_key", NpgsqlDbType.Varchar) { Value = idempotencyKey });
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            return null;
        }

        return new OperationIdempotencyRecord(
            Id: reader.GetGuid(0),
            ApplicationId: reader.GetGuid(1),
            OperationId: reader.GetString(2),
            OperationVersion: reader.GetInt32(3),
            PrincipalId: reader.GetGuid(4),
            IdempotencyKey: reader.GetString(5),
            InputHash: reader.GetString(6),
            ActiveDepartmentId: reader.IsDBNull(7) ? null : reader.GetGuid(7),
            TargetRecordId: reader.IsDBNull(8) ? null : reader.GetGuid(8),
            ExpectedVersion: reader.IsDBNull(9) ? null : reader.GetInt64(9),
            RequestFingerprint: reader.GetString(10),
            Status: reader.GetString(11),
            ExecutionId: reader.GetGuid(12),
            CreatedAt: reader.GetFieldValue<DateTimeOffset>(13),
            UpdatedAt: reader.GetFieldValue<DateTimeOffset>(14),
            ExpiresAt: reader.IsDBNull(15) ? null : reader.GetFieldValue<DateTimeOffset>(15));
    }

    public async Task InsertIdempotencyAsync(
        OperationIdempotencyRecord record,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(record);
        const string sql = """
            INSERT INTO operation.idempotency_record
                (id, application_id, operation_id, operation_version, principal_id,
                 idempotency_key, input_hash, active_department_id, target_record_id,
                 expected_version, request_fingerprint, status, execution_id,
                 created_at, updated_at, expires_at)
            VALUES
                (@id, @application_id, @operation_id, @operation_version, @principal_id,
                 @idempotency_key, @input_hash, @active_department_id, @target_record_id,
                 @expected_version, @request_fingerprint, @status, @execution_id,
                 @created_at, @updated_at, @expires_at)
            """;

        await using var command = CreateCommand(sql);
        command.Parameters.Add(new NpgsqlParameter("id", NpgsqlDbType.Uuid) { Value = record.Id });
        command.Parameters.Add(new NpgsqlParameter("application_id", NpgsqlDbType.Uuid) { Value = record.ApplicationId });
        command.Parameters.Add(new NpgsqlParameter("operation_id", NpgsqlDbType.Varchar) { Value = record.OperationId });
        command.Parameters.Add(new NpgsqlParameter("operation_version", NpgsqlDbType.Integer) { Value = record.OperationVersion });
        command.Parameters.Add(new NpgsqlParameter("principal_id", NpgsqlDbType.Uuid) { Value = record.PrincipalId });
        command.Parameters.Add(new NpgsqlParameter("idempotency_key", NpgsqlDbType.Varchar) { Value = record.IdempotencyKey });
        command.Parameters.Add(new NpgsqlParameter("input_hash", NpgsqlDbType.Varchar) { Value = record.InputHash });
        AddNullableUuid(command, "active_department_id", record.ActiveDepartmentId);
        AddNullableUuid(command, "target_record_id", record.TargetRecordId);
        AddNullableBigint(command, "expected_version", record.ExpectedVersion);
        command.Parameters.Add(new NpgsqlParameter("request_fingerprint", NpgsqlDbType.Varchar) { Value = record.RequestFingerprint });
        command.Parameters.Add(new NpgsqlParameter("status", NpgsqlDbType.Varchar) { Value = record.Status });
        command.Parameters.Add(new NpgsqlParameter("execution_id", NpgsqlDbType.Uuid) { Value = record.ExecutionId });
        command.Parameters.Add(new NpgsqlParameter("created_at", NpgsqlDbType.TimestampTz) { Value = record.CreatedAt });
        command.Parameters.Add(new NpgsqlParameter("updated_at", NpgsqlDbType.TimestampTz) { Value = record.UpdatedAt });
        command.Parameters.Add(new NpgsqlParameter("expires_at", NpgsqlDbType.TimestampTz)
        {
            Value = record.ExpiresAt.HasValue ? record.ExpiresAt.Value : DBNull.Value
        });

        try
        {
            await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (PostgresException exception) when (exception.SqlState == "23505"
            && (string.Equals(exception.ConstraintName, "uq_operation_idempotency_principal", StringComparison.Ordinal)
                || string.Equals(exception.ConstraintName, "uq_operation_idempotency", StringComparison.Ordinal)))
        {
            throw new IdempotencyClaimConflictException(exception);
        }
    }

    public async Task UpdateIdempotencyAsync(
        Guid id,
        string status,
        DateTimeOffset updatedAt,
        CancellationToken cancellationToken = default)
    {
        const string sql = """
            UPDATE operation.idempotency_record
            SET status = @status,
                updated_at = @updated_at
            WHERE id = @id
            """;

        await using var command = CreateCommand(sql);
        command.Parameters.Add(new NpgsqlParameter("status", NpgsqlDbType.Varchar) { Value = status });
        command.Parameters.Add(new NpgsqlParameter("updated_at", NpgsqlDbType.TimestampTz) { Value = updatedAt });
        command.Parameters.Add(new NpgsqlParameter("id", NpgsqlDbType.Uuid) { Value = id });
        var affected = await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        if (affected != 1)
        {
            throw new InvalidOperationException($"Idempotency record '{id:D}' was not found for update.");
        }
    }

    public async Task InsertAuditAsync(
        OperationAuditRecord record,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(record);
        const string sql = """
            INSERT INTO operation.audit_event
                (id, occurred_at, execution_id, application_id, operation_id, operation_version,
                 principal_id, active_department_id, target_entity_id, target_record_id, action,
                 result, correlation_id, input_hash, rule_versions, payload)
            VALUES
                (@id, @occurred_at, @execution_id, @application_id, @operation_id, @operation_version,
                 @principal_id, @active_department_id, @target_entity_id, @target_record_id, @action,
                 @result, @correlation_id, @input_hash, @rule_versions, @payload)
            """;

        await using var command = CreateCommand(sql);
        command.Parameters.Add(new NpgsqlParameter("id", NpgsqlDbType.Uuid) { Value = record.Id });
        command.Parameters.Add(new NpgsqlParameter("occurred_at", NpgsqlDbType.TimestampTz) { Value = record.OccurredAt });
        command.Parameters.Add(new NpgsqlParameter("execution_id", NpgsqlDbType.Uuid) { Value = record.ExecutionId });
        command.Parameters.Add(new NpgsqlParameter("application_id", NpgsqlDbType.Uuid) { Value = record.ApplicationId });
        command.Parameters.Add(new NpgsqlParameter("operation_id", NpgsqlDbType.Varchar) { Value = record.OperationId });
        command.Parameters.Add(new NpgsqlParameter("operation_version", NpgsqlDbType.Integer) { Value = record.OperationVersion });
        command.Parameters.Add(new NpgsqlParameter("principal_id", NpgsqlDbType.Uuid) { Value = record.PrincipalId });
        AddNullableUuid(command, "active_department_id", record.ActiveDepartmentId);
        AddNullableVarchar(command, "target_entity_id", record.TargetEntityId);
        AddNullableUuid(command, "target_record_id", record.TargetRecordId);
        command.Parameters.Add(new NpgsqlParameter("action", NpgsqlDbType.Varchar) { Value = record.Action });
        command.Parameters.Add(new NpgsqlParameter("result", NpgsqlDbType.Varchar) { Value = record.Result });
        command.Parameters.Add(new NpgsqlParameter("correlation_id", NpgsqlDbType.Varchar) { Value = record.CorrelationId });
        command.Parameters.Add(new NpgsqlParameter("input_hash", NpgsqlDbType.Varchar) { Value = record.InputHash });
        command.Parameters.Add(new NpgsqlParameter("rule_versions", NpgsqlDbType.Jsonb) { Value = JsonSerializer.Serialize(record.RuleVersions) });
        command.Parameters.Add(new NpgsqlParameter("payload", NpgsqlDbType.Jsonb) { Value = JsonSerializer.Serialize(record.Payload) });
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task<Guid?> GetAuditIdForExecutionAsync(
        Guid executionId,
        CancellationToken cancellationToken = default)
    {
        const string sql = """
            SELECT id
            FROM operation.audit_event
            WHERE execution_id = @execution_id
            ORDER BY occurred_at ASC, id ASC
            LIMIT 1
            """;

        await using var command = CreateCommand(sql);
        command.Parameters.Add(new NpgsqlParameter("execution_id", NpgsqlDbType.Uuid) { Value = executionId });
        var value = await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
        return value is Guid id ? id : null;
    }

    public async Task InsertOutboxAsync(
        OperationOutboxRecord record,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(record);
        const string sql = """
            INSERT INTO operation.outbox_event
                (id, execution_id, application_id, event_type, aggregate_type, aggregate_id,
                 payload, status, correlation_id, created_at, next_attempt_at)
            VALUES
                (@id, @execution_id, @application_id, @event_type, @aggregate_type, @aggregate_id,
                 @payload, 'pending', @correlation_id, @created_at, @next_attempt_at)
            """;

        await using var command = CreateCommand(sql);
        command.Parameters.Add(new NpgsqlParameter("id", NpgsqlDbType.Uuid) { Value = record.Id });
        command.Parameters.Add(new NpgsqlParameter("execution_id", NpgsqlDbType.Uuid) { Value = record.ExecutionId });
        command.Parameters.Add(new NpgsqlParameter("application_id", NpgsqlDbType.Uuid) { Value = record.ApplicationId });
        command.Parameters.Add(new NpgsqlParameter("event_type", NpgsqlDbType.Varchar) { Value = record.EventType });
        AddNullableVarchar(command, "aggregate_type", record.AggregateType);
        AddNullableUuid(command, "aggregate_id", record.AggregateId);
        command.Parameters.Add(new NpgsqlParameter("payload", NpgsqlDbType.Jsonb) { Value = JsonSerializer.Serialize(record.Payload) });
        command.Parameters.Add(new NpgsqlParameter("correlation_id", NpgsqlDbType.Varchar) { Value = record.CorrelationId });
        command.Parameters.Add(new NpgsqlParameter("created_at", NpgsqlDbType.TimestampTz) { Value = record.CreatedAt });
        command.Parameters.Add(new NpgsqlParameter("next_attempt_at", NpgsqlDbType.TimestampTz) { Value = record.CreatedAt });
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<OperationEmittedEvent>> ListOutboxEventsAsync(
        Guid executionId,
        CancellationToken cancellationToken = default)
    {
        const string sql = """
            SELECT event_type, payload::text
            FROM operation.outbox_event
            WHERE execution_id = @execution_id
            ORDER BY created_at ASC, id ASC
            """;

        await using var command = CreateCommand(sql);
        command.Parameters.Add(new NpgsqlParameter("execution_id", NpgsqlDbType.Uuid) { Value = executionId });
        var events = new List<OperationEmittedEvent>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            events.Add(new OperationEmittedEvent
            {
                EventType = reader.GetString(0),
                Payload = ParseJson(reader.GetString(1))
            });
        }

        return events;
    }

    private NpgsqlCommand CreateCommand(string sql) => new(sql, _connection, _transaction);

    private static void AddNullableUuid(NpgsqlCommand command, string name, Guid? value) =>
        command.Parameters.Add(new NpgsqlParameter(name, NpgsqlDbType.Uuid)
        {
            Value = value.HasValue ? value.Value : DBNull.Value
        });

    private static void AddNullableVarchar(NpgsqlCommand command, string name, string? value) =>
        command.Parameters.Add(new NpgsqlParameter(name, NpgsqlDbType.Varchar)
        {
            Value = value is null ? DBNull.Value : value
        });

    private static void AddNullableBigint(NpgsqlCommand command, string name, long? value) =>
        command.Parameters.Add(new NpgsqlParameter(name, NpgsqlDbType.Bigint)
        {
            Value = value.HasValue ? value.Value : DBNull.Value
        });

    private static void AddNullableText(NpgsqlCommand command, string name, string? value) =>
        command.Parameters.Add(new NpgsqlParameter(name, NpgsqlDbType.Text)
        {
            Value = value is null ? DBNull.Value : value
        });

    private static void AddNullableJson(NpgsqlCommand command, string name, JsonElement? value) =>
        command.Parameters.Add(new NpgsqlParameter(name, NpgsqlDbType.Jsonb)
        {
            Value = value.HasValue ? JsonSerializer.Serialize(value.Value) : DBNull.Value
        });

    private static JsonElement ParseJson(string json)
    {
        using var document = JsonDocument.Parse(json);
        return document.RootElement.Clone();
    }
}
