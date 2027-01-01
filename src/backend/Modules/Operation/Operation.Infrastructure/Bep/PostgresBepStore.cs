using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using LowCodePlatform.Infrastructure;
using LowCodePlatform.Operation.Application.Abstractions;
using LowCodePlatform.Operation.Contracts;
using LowCodePlatform.Operation.Domain.Bep;
using Npgsql;
using NpgsqlTypes;

namespace LowCodePlatform.Operation.Infrastructure.Bep;

/// <summary>
/// PostgreSQL-backed BEP definition repository and execution store. All SQL is parameterized and
/// only touches <c>operation.bep_*</c> tables plus the read-only definition.application lookup.
/// </summary>
public sealed class PostgresBepStore : IBepDefinitionRepository, IBepExecutionStore
{
    private const string GetPublishedSql = """
        SELECT b.id,
               b.application_id,
               a.application_code,
               b.bep_id,
               b.version,
               b.status,
               b.schema_version,
               b.content_hash,
               b.content::text,
               b.created_at,
               b.created_by,
               b.published_at
        FROM operation.bep_definition b
        JOIN definition.application a ON a.id = b.application_id
        WHERE a.application_code = @application_code
          AND b.bep_id = @bep_id
          AND b.status = 'published'
          AND (@version IS NULL OR b.version = @version)
        ORDER BY b.version DESC
        LIMIT 1
        """;

    private readonly Func<CancellationToken, Task<NpgsqlConnection>> _openConnection;

    public PostgresBepStore(PostgresConnectionFactory connectionFactory)
    {
        ArgumentNullException.ThrowIfNull(connectionFactory);
        _openConnection = connectionFactory.OpenConnectionAsync;
    }

    public PostgresBepStore(string connectionString)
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

    public async Task<BepDefinitionRecord?> GetPublishedAsync(
        string applicationCode,
        string bepId,
        int? version,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(applicationCode) || string.IsNullOrWhiteSpace(bepId))
        {
            return null;
        }

        await using var connection = await _openConnection(cancellationToken).ConfigureAwait(false);
        await using var command = new NpgsqlCommand(GetPublishedSql, connection);
        command.Parameters.Add(new NpgsqlParameter("application_code", NpgsqlDbType.Varchar) { Value = applicationCode });
        command.Parameters.Add(new NpgsqlParameter("bep_id", NpgsqlDbType.Varchar) { Value = bepId });
        command.Parameters.Add(new NpgsqlParameter("version", NpgsqlDbType.Integer)
        {
            Value = version.HasValue ? version.Value : DBNull.Value
        });

        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        return await reader.ReadAsync(cancellationToken).ConfigureAwait(false)
            ? ReadDefinitionRecord(reader)
            : null;
    }

    public async Task<BepDefinitionRecord> RegisterDraftAsync(
        string applicationCode,
        BepDefinitionDocument document,
        Guid? createdBy,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(document);
        if (string.IsNullOrWhiteSpace(applicationCode))
        {
            throw new OperationException(BepRuntimeErrorCodes.InputInvalid, "application_code is required.", 400);
        }

        if (string.IsNullOrWhiteSpace(document.BepId))
        {
            throw new OperationException(BepErrorCodes.InvalidDefinition, "bep_id is required.", 422);
        }

        var contentJson = JsonSerializer.Serialize(document);
        var contentHash = "sha256:" + ComputeSha256Hex(contentJson);

        await using var connection = await _openConnection(cancellationToken).ConfigureAwait(false);
        await using var transaction = (NpgsqlTransaction)await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var applicationId = await ResolveApplicationIdAsync(connection, transaction, applicationCode, cancellationToken)
                .ConfigureAwait(false)
                ?? throw new OperationException(
                    OperationErrorCodes.NotFound,
                    $"Application '{applicationCode}' was not found.",
                    404);

            var existingVersions = new List<(int Version, string Status)>();
            await using (var selectExisting = new NpgsqlCommand(
                """
                SELECT version, status
                FROM operation.bep_definition
                WHERE application_id = @application_id
                  AND bep_id = @bep_id
                ORDER BY version DESC
                FOR UPDATE
                """,
                connection,
                transaction))
            {
                selectExisting.Parameters.Add(new NpgsqlParameter("application_id", NpgsqlDbType.Uuid) { Value = applicationId });
                selectExisting.Parameters.Add(new NpgsqlParameter("bep_id", NpgsqlDbType.Varchar) { Value = document.BepId });
                await using var reader = await selectExisting.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
                while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                {
                    existingVersions.Add((reader.GetInt32(0), reader.GetString(1)));
                }
            }

            var targetVersion = existingVersions.Count == 0 ? 1 : existingVersions[0].Version + 1;
            if (existingVersions.Count == 0)
            {
                if (document.Version != 1)
                {
                    throw new OperationException(
                        BepErrorCodes.InvalidDefinition,
                        "The initial BEP definition version must be 1.",
                        422);
                }
            }
            else if (document.Version != targetVersion)
            {
                if (document.Version <= existingVersions[0].Version)
                {
                    throw new OperationException(
                        BepRuntimeErrorCodes.DefinitionVersionExists,
                        $"BEP '{document.BepId}' version {document.Version} already exists.",
                        409);
                }

                throw new OperationException(
                    BepErrorCodes.InvalidDefinition,
                    $"BEP definition version {document.Version} does not match the next version {targetVersion}.",
                    422);
            }

            var now = DateTimeOffset.UtcNow;
            var id = Guid.NewGuid();
            await using (var insert = new NpgsqlCommand(
                """
                INSERT INTO operation.bep_definition
                    (id, application_id, bep_id, version, status, schema_version, content, content_hash, created_at, created_by)
                VALUES
                    (@id, @application_id, @bep_id, @version, 'draft', @schema_version, @content, @content_hash, @created_at, @created_by)
                """,
                connection,
                transaction))
            {
                insert.Parameters.Add(new NpgsqlParameter("id", NpgsqlDbType.Uuid) { Value = id });
                insert.Parameters.Add(new NpgsqlParameter("application_id", NpgsqlDbType.Uuid) { Value = applicationId });
                insert.Parameters.Add(new NpgsqlParameter("bep_id", NpgsqlDbType.Varchar) { Value = document.BepId });
                insert.Parameters.Add(new NpgsqlParameter("version", NpgsqlDbType.Integer) { Value = targetVersion });
                insert.Parameters.Add(new NpgsqlParameter("schema_version", NpgsqlDbType.Varchar) { Value = OperationContractConstants.SchemaVersion });
                insert.Parameters.Add(new NpgsqlParameter("content", NpgsqlDbType.Jsonb) { Value = contentJson });
                insert.Parameters.Add(new NpgsqlParameter("content_hash", NpgsqlDbType.Varchar) { Value = contentHash });
                insert.Parameters.Add(new NpgsqlParameter("created_at", NpgsqlDbType.TimestampTz) { Value = now });
                insert.Parameters.Add(new NpgsqlParameter("created_by", NpgsqlDbType.Uuid)
                {
                    Value = createdBy.HasValue ? createdBy.Value : DBNull.Value
                });
                await insert.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }

            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);

            return new BepDefinitionRecord(
                Id: id,
                ApplicationDbId: applicationId,
                ApplicationCode: applicationCode,
                BepId: document.BepId,
                Version: targetVersion,
                Status: OperationContractConstants.LifecycleDraft,
                SchemaVersion: OperationContractConstants.SchemaVersion,
                ContentHash: contentHash,
                Document: document,
                CreatedAt: now,
                CreatedBy: createdBy,
                PublishedAt: null);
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

    public async Task<BepDefinitionRecord> PublishAsync(
        string applicationCode,
        string bepId,
        int version,
        Guid? operatorId,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(applicationCode) || string.IsNullOrWhiteSpace(bepId))
        {
            throw new OperationException(BepRuntimeErrorCodes.InputInvalid, "application_code and bep_id are required.", 400);
        }

        await using var connection = await _openConnection(cancellationToken).ConfigureAwait(false);
        await using var transaction = (NpgsqlTransaction)await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var targetVersion = version;
            if (targetVersion <= 0)
            {
                await using var maxCommand = new NpgsqlCommand(
                    """
                    SELECT MAX(b.version)
                    FROM operation.bep_definition b
                    JOIN definition.application a ON a.id = b.application_id
                    WHERE a.application_code = @application_code
                      AND b.bep_id = @bep_id
                    """,
                    connection,
                    transaction);
                maxCommand.Parameters.Add(new NpgsqlParameter("application_code", NpgsqlDbType.Varchar) { Value = applicationCode });
                maxCommand.Parameters.Add(new NpgsqlParameter("bep_id", NpgsqlDbType.Varchar) { Value = bepId });
                var maxValue = await maxCommand.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
                if (maxValue is not int maxVersion)
                {
                    throw new OperationException(
                        BepRuntimeErrorCodes.DefinitionNotFound,
                        $"BEP '{bepId}' was not found in application '{applicationCode}'.",
                        404);
                }

                targetVersion = maxVersion;
            }

            BepDefinitionRecord? record = null;
            await using (var select = new NpgsqlCommand(
                """
                SELECT b.id,
                       b.application_id,
                       a.application_code,
                       b.bep_id,
                       b.version,
                       b.status,
                       b.schema_version,
                       b.content_hash,
                       b.content::text,
                       b.created_at,
                       b.created_by,
                       b.published_at
                FROM operation.bep_definition b
                JOIN definition.application a ON a.id = b.application_id
                WHERE a.application_code = @application_code
                  AND b.bep_id = @bep_id
                  AND b.version = @version
                FOR UPDATE OF b
                """,
                connection,
                transaction))
            {
                select.Parameters.Add(new NpgsqlParameter("application_code", NpgsqlDbType.Varchar) { Value = applicationCode });
                select.Parameters.Add(new NpgsqlParameter("bep_id", NpgsqlDbType.Varchar) { Value = bepId });
                select.Parameters.Add(new NpgsqlParameter("version", NpgsqlDbType.Integer) { Value = targetVersion });
                await using var reader = await select.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
                if (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                {
                    record = ReadDefinitionRecord(reader);
                }
            }

            if (record is null)
            {
                throw new OperationException(
                    BepRuntimeErrorCodes.DefinitionNotFound,
                    $"BEP '{bepId}' version {targetVersion} was not found in application '{applicationCode}'.",
                    404);
            }

            if (!string.Equals(record.Status, OperationContractConstants.LifecycleDraft, StringComparison.Ordinal))
            {
                throw new OperationException(
                    BepRuntimeErrorCodes.PublishConflict,
                    $"BEP '{bepId}' version {targetVersion} is already '{record.Status}' and cannot be published again.",
                    409);
            }

            var document = record.Document
                ?? throw new OperationException(
                    BepErrorCodes.InvalidDefinition,
                    "Stored BEP definition content is missing.",
                    422);
            var validation = BepGraphValidator.Validate(document);
            if (!validation.IsValid)
            {
                throw OperationException.WithDiagnostics(
                    BepErrorCodes.InvalidDefinition,
                    $"BEP definition '{bepId}' is invalid: {validation.Diagnostics[0].Message}",
                    validation.Diagnostics,
                    httpStatusCode: 422);
            }

            var now = DateTimeOffset.UtcNow;
            await using (var update = new NpgsqlCommand(
                """
                UPDATE operation.bep_definition
                SET status = 'published',
                    published_at = @published_at
                WHERE id = @id
                """,
                connection,
                transaction))
            {
                update.Parameters.Add(new NpgsqlParameter("published_at", NpgsqlDbType.TimestampTz) { Value = now });
                update.Parameters.Add(new NpgsqlParameter("id", NpgsqlDbType.Uuid) { Value = record.Id });
                await update.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }

            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            _ = operatorId;
            return record with
            {
                Status = OperationContractConstants.LifecyclePublished,
                PublishedAt = now
            };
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

    public async Task<BepInstanceRecord> CreateInstanceAsync(
        BepInstanceRecord record,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(record);
        const string sql = """
            INSERT INTO operation.bep_instance
                (id, application_id, bep_id, bep_version, principal_id, active_department_id,
                 status, context, output, error_code, error_message, correlation_id,
                 created_at, updated_at, completed_at, operation_execution_id)
            VALUES
                (@id, @application_id, @bep_id, @bep_version, @principal_id, @active_department_id,
                 @status, @context, @output, @error_code, @error_message, @correlation_id,
                 @created_at, @updated_at, @completed_at, @operation_execution_id)
            ON CONFLICT (operation_execution_id) WHERE operation_execution_id IS NOT NULL
            DO NOTHING
            RETURNING id
            """;

        await using var connection = await _openConnection(cancellationToken).ConfigureAwait(false);
        await using var command = new NpgsqlCommand(sql, connection);
        command.Parameters.Add(new NpgsqlParameter("id", NpgsqlDbType.Uuid) { Value = record.Id });
        command.Parameters.Add(new NpgsqlParameter("application_id", NpgsqlDbType.Uuid) { Value = record.ApplicationId });
        command.Parameters.Add(new NpgsqlParameter("bep_id", NpgsqlDbType.Varchar) { Value = record.BepId });
        command.Parameters.Add(new NpgsqlParameter("bep_version", NpgsqlDbType.Integer) { Value = record.BepVersion });
        command.Parameters.Add(new NpgsqlParameter("principal_id", NpgsqlDbType.Uuid) { Value = record.PrincipalId });
        AddNullableUuid(command, "active_department_id", record.ActiveDepartmentId);
        command.Parameters.Add(new NpgsqlParameter("status", NpgsqlDbType.Varchar) { Value = record.Status });
        command.Parameters.Add(new NpgsqlParameter("context", NpgsqlDbType.Jsonb) { Value = JsonSerializer.Serialize(record.Context) });
        AddNullableJson(command, "output", record.Output);
        AddNullableVarchar(command, "error_code", record.ErrorCode);
        AddNullableText(command, "error_message", record.ErrorMessage);
        command.Parameters.Add(new NpgsqlParameter("correlation_id", NpgsqlDbType.Varchar) { Value = record.CorrelationId });
        command.Parameters.Add(new NpgsqlParameter("created_at", NpgsqlDbType.TimestampTz) { Value = record.CreatedAt });
        command.Parameters.Add(new NpgsqlParameter("updated_at", NpgsqlDbType.TimestampTz) { Value = record.UpdatedAt });
        command.Parameters.Add(new NpgsqlParameter("completed_at", NpgsqlDbType.TimestampTz)
        {
            Value = record.CompletedAt.HasValue ? record.CompletedAt.Value : DBNull.Value
        });
        AddNullableUuid(command, "operation_execution_id", record.OperationExecutionId);
        var insertedId = await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
        if (insertedId is Guid)
            return record;

        if (record.OperationExecutionId is not { } operationExecutionId)
            throw new InvalidOperationException("BEP instance insert did not return an identity.");

        await connection.CloseAsync().ConfigureAwait(false);
        return await GetInstanceByOperationExecutionIdAsync(operationExecutionId, cancellationToken).ConfigureAwait(false)
            ?? throw new InvalidOperationException("BEP operation execution identity conflicted but no existing instance was found.");
    }

    public async Task UpdateInstanceAsync(
        Guid instanceId,
        string status,
        JsonElement context,
        JsonElement? output,
        string? errorCode,
        string? errorMessage,
        DateTimeOffset updatedAt,
        DateTimeOffset? completedAt,
        CancellationToken cancellationToken = default)
    {
        const string sql = """
            UPDATE operation.bep_instance
            SET status = @status,
                context = @context,
                output = @output,
                error_code = @error_code,
                error_message = @error_message,
                updated_at = @updated_at,
                completed_at = @completed_at
            WHERE id = @id
            """;

        await using var connection = await _openConnection(cancellationToken).ConfigureAwait(false);
        await using var command = new NpgsqlCommand(sql, connection);
        command.Parameters.Add(new NpgsqlParameter("status", NpgsqlDbType.Varchar) { Value = status });
        command.Parameters.Add(new NpgsqlParameter("context", NpgsqlDbType.Jsonb) { Value = JsonSerializer.Serialize(context) });
        AddNullableJson(command, "output", output);
        AddNullableVarchar(command, "error_code", errorCode);
        AddNullableText(command, "error_message", errorMessage);
        command.Parameters.Add(new NpgsqlParameter("updated_at", NpgsqlDbType.TimestampTz) { Value = updatedAt });
        command.Parameters.Add(new NpgsqlParameter("completed_at", NpgsqlDbType.TimestampTz)
        {
            Value = completedAt.HasValue ? completedAt.Value : DBNull.Value
        });
        command.Parameters.Add(new NpgsqlParameter("id", NpgsqlDbType.Uuid) { Value = instanceId });
        var affected = await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        if (affected != 1)
        {
            throw new InvalidOperationException($"BEP instance '{instanceId:D}' was not found for update.");
        }
    }

    public async Task UpsertNodeExecutionAsync(
        BepNodeExecutionRecord record,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(record);
        const string sql = """
            INSERT INTO operation.bep_node_execution
                (id, instance_id, node_id, node_type, status, attempt, input, output,
                 error_code, error_message, started_at, completed_at)
            VALUES
                (@id, @instance_id, @node_id, @node_type, @status, @attempt, @input, @output,
                 @error_code, @error_message, @started_at, @completed_at)
            ON CONFLICT (instance_id, node_id) DO UPDATE
            SET node_type = EXCLUDED.node_type,
                status = EXCLUDED.status,
                attempt = EXCLUDED.attempt,
                input = EXCLUDED.input,
                output = EXCLUDED.output,
                error_code = EXCLUDED.error_code,
                error_message = EXCLUDED.error_message,
                started_at = EXCLUDED.started_at,
                completed_at = EXCLUDED.completed_at
            """;

        await using var connection = await _openConnection(cancellationToken).ConfigureAwait(false);
        await using var command = new NpgsqlCommand(sql, connection);
        command.Parameters.Add(new NpgsqlParameter("id", NpgsqlDbType.Uuid) { Value = record.Id });
        command.Parameters.Add(new NpgsqlParameter("instance_id", NpgsqlDbType.Uuid) { Value = record.InstanceId });
        command.Parameters.Add(new NpgsqlParameter("node_id", NpgsqlDbType.Varchar) { Value = record.NodeId });
        command.Parameters.Add(new NpgsqlParameter("node_type", NpgsqlDbType.Varchar) { Value = record.NodeType });
        command.Parameters.Add(new NpgsqlParameter("status", NpgsqlDbType.Varchar) { Value = record.Status });
        command.Parameters.Add(new NpgsqlParameter("attempt", NpgsqlDbType.Integer) { Value = record.Attempt });
        AddNullableJson(command, "input", record.Input);
        AddNullableJson(command, "output", record.Output);
        AddNullableVarchar(command, "error_code", record.ErrorCode);
        AddNullableText(command, "error_message", record.ErrorMessage);
        command.Parameters.Add(new NpgsqlParameter("started_at", NpgsqlDbType.TimestampTz)
        {
            Value = record.StartedAt.HasValue ? record.StartedAt.Value : DBNull.Value
        });
        command.Parameters.Add(new NpgsqlParameter("completed_at", NpgsqlDbType.TimestampTz)
        {
            Value = record.CompletedAt.HasValue ? record.CompletedAt.Value : DBNull.Value
        });
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task<BepInstanceRecord?> GetInstanceAsync(
        Guid instanceId,
        CancellationToken cancellationToken = default)
    {
        const string sql = """
            SELECT b.id,
                   b.application_id,
                   a.application_code,
                   b.bep_id,
                   b.bep_version,
                   b.principal_id,
                   b.active_department_id,
                   b.status,
                   b.context::text,
                   b.output::text,
                   b.error_code,
                   b.error_message,
                   b.correlation_id,
                   b.created_at,
                   b.updated_at,
                   b.completed_at,
                   b.operation_execution_id
            FROM operation.bep_instance b
            JOIN definition.application a ON a.id = b.application_id
            WHERE b.id = @id
            LIMIT 1
            """;

        await using var connection = await _openConnection(cancellationToken).ConfigureAwait(false);
        await using var command = new NpgsqlCommand(sql, connection);
        command.Parameters.Add(new NpgsqlParameter("id", NpgsqlDbType.Uuid) { Value = instanceId });
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            return null;
        }

        return new BepInstanceRecord(
            Id: reader.GetGuid(0),
            ApplicationId: reader.GetGuid(1),
            ApplicationCode: reader.GetString(2),
            BepId: reader.GetString(3),
            BepVersion: reader.GetInt32(4),
            PrincipalId: reader.GetGuid(5),
            ActiveDepartmentId: reader.IsDBNull(6) ? null : reader.GetGuid(6),
            Status: reader.GetString(7),
            Context: ParseJson(reader.GetString(8)),
            Output: reader.IsDBNull(9) ? null : ParseJson(reader.GetString(9)),
            ErrorCode: reader.IsDBNull(10) ? null : reader.GetString(10),
            ErrorMessage: reader.IsDBNull(11) ? null : reader.GetString(11),
            CorrelationId: reader.GetString(12),
            CreatedAt: reader.GetFieldValue<DateTimeOffset>(13),
            UpdatedAt: reader.GetFieldValue<DateTimeOffset>(14),
            CompletedAt: reader.IsDBNull(15) ? null : reader.GetFieldValue<DateTimeOffset>(15),
            OperationExecutionId: reader.IsDBNull(16) ? null : reader.GetGuid(16));
    }

    public async Task<BepInstanceRecord?> GetInstanceByOperationExecutionIdAsync(
        Guid operationExecutionId,
        CancellationToken cancellationToken = default)
    {
        const string sql = """
            SELECT b.id,
                   b.application_id,
                   a.application_code,
                   b.bep_id,
                   b.bep_version,
                   b.principal_id,
                   b.active_department_id,
                   b.status,
                   b.context::text,
                   b.output::text,
                   b.error_code,
                   b.error_message,
                   b.correlation_id,
                   b.created_at,
                   b.updated_at,
                   b.completed_at,
                   b.operation_execution_id
            FROM operation.bep_instance b
            JOIN definition.application a ON a.id = b.application_id
            WHERE b.operation_execution_id = @operation_execution_id
            LIMIT 1
            """;

        await using var connection = await _openConnection(cancellationToken).ConfigureAwait(false);
        await using var command = new NpgsqlCommand(sql, connection);
        command.Parameters.Add(new NpgsqlParameter("operation_execution_id", NpgsqlDbType.Uuid)
        {
            Value = operationExecutionId
        });
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            return null;

        return new BepInstanceRecord(
            Id: reader.GetGuid(0),
            ApplicationId: reader.GetGuid(1),
            ApplicationCode: reader.GetString(2),
            BepId: reader.GetString(3),
            BepVersion: reader.GetInt32(4),
            PrincipalId: reader.GetGuid(5),
            ActiveDepartmentId: reader.IsDBNull(6) ? null : reader.GetGuid(6),
            Status: reader.GetString(7),
            Context: ParseJson(reader.GetString(8)),
            Output: reader.IsDBNull(9) ? null : ParseJson(reader.GetString(9)),
            ErrorCode: reader.IsDBNull(10) ? null : reader.GetString(10),
            ErrorMessage: reader.IsDBNull(11) ? null : reader.GetString(11),
            CorrelationId: reader.GetString(12),
            CreatedAt: reader.GetFieldValue<DateTimeOffset>(13),
            UpdatedAt: reader.GetFieldValue<DateTimeOffset>(14),
            CompletedAt: reader.IsDBNull(15) ? null : reader.GetFieldValue<DateTimeOffset>(15),
            OperationExecutionId: reader.IsDBNull(16) ? null : reader.GetGuid(16));
    }

    public async Task<IReadOnlyList<BepNodeExecutionRecord>> ListNodeExecutionsAsync(
        Guid instanceId,
        CancellationToken cancellationToken = default)
    {
        const string sql = """
            SELECT id, instance_id, node_id, node_type, status, attempt, input::text, output::text,
                   error_code, error_message, started_at, completed_at
            FROM operation.bep_node_execution
            WHERE instance_id = @instance_id
            ORDER BY started_at ASC NULLS LAST, completed_at ASC NULLS LAST, node_id ASC
            """;

        await using var connection = await _openConnection(cancellationToken).ConfigureAwait(false);
        await using var command = new NpgsqlCommand(sql, connection);
        command.Parameters.Add(new NpgsqlParameter("instance_id", NpgsqlDbType.Uuid) { Value = instanceId });
        var records = new List<BepNodeExecutionRecord>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            records.Add(new BepNodeExecutionRecord(
                Id: reader.GetGuid(0),
                InstanceId: reader.GetGuid(1),
                NodeId: reader.GetString(2),
                NodeType: reader.GetString(3),
                Status: reader.GetString(4),
                Attempt: reader.GetInt32(5),
                Input: reader.IsDBNull(6) ? null : ParseJson(reader.GetString(6)),
                Output: reader.IsDBNull(7) ? null : ParseJson(reader.GetString(7)),
                ErrorCode: reader.IsDBNull(8) ? null : reader.GetString(8),
                ErrorMessage: reader.IsDBNull(9) ? null : reader.GetString(9),
                StartedAt: reader.IsDBNull(10) ? null : reader.GetFieldValue<DateTimeOffset>(10),
                CompletedAt: reader.IsDBNull(11) ? null : reader.GetFieldValue<DateTimeOffset>(11)));
        }

        return records;
    }

    private static async Task<Guid?> ResolveApplicationIdAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        string applicationCode,
        CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand(
            "SELECT id FROM definition.application WHERE application_code = @application_code",
            connection,
            transaction);
        command.Parameters.Add(new NpgsqlParameter("application_code", NpgsqlDbType.Varchar) { Value = applicationCode });
        var value = await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
        return value is Guid id ? id : null;
    }

    private static BepDefinitionRecord ReadDefinitionRecord(NpgsqlDataReader reader)
    {
        var content = reader.GetString(8);
        BepDefinitionDocument? document;
        try
        {
            document = JsonSerializer.Deserialize<BepDefinitionDocument>(content);
        }
        catch (JsonException exception)
        {
            throw new OperationException(
                BepErrorCodes.InvalidDefinition,
                $"Stored BEP definition content is not valid JSON: {exception.Message}",
                422,
                innerException: exception);
        }

        return new BepDefinitionRecord(
            Id: reader.GetGuid(0),
            ApplicationDbId: reader.GetGuid(1),
            ApplicationCode: reader.GetString(2),
            BepId: reader.GetString(3),
            Version: reader.GetInt32(4),
            Status: reader.GetString(5),
            SchemaVersion: reader.GetString(6),
            ContentHash: reader.GetString(7),
            Document: document,
            CreatedAt: reader.GetFieldValue<DateTimeOffset>(9),
            CreatedBy: reader.IsDBNull(10) ? null : reader.GetGuid(10),
            PublishedAt: reader.IsDBNull(11) ? null : reader.GetFieldValue<DateTimeOffset>(11));
    }

    private static string ComputeSha256Hex(string text)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(text));
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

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
