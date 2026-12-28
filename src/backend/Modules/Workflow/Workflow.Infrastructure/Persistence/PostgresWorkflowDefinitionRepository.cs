using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using LowCodePlatform.Infrastructure;
using LowCodePlatform.Workflow.Application.Abstractions;
using LowCodePlatform.Workflow.Contracts;
using LowCodePlatform.Workflow.Domain;
using Npgsql;
using NpgsqlTypes;

namespace LowCodePlatform.Workflow.Infrastructure.Persistence;

/// <summary>
/// PostgreSQL repository over <c>workflow.definition</c>. All SQL is parameterized and every
/// statement only touches workflow tables (plus read-only lookup of definition.application for
/// application code resolution). Content is stored as JSONB with a sha256 content hash.
/// </summary>
public sealed class PostgresWorkflowDefinitionRepository : IWorkflowDefinitionRepository
{
    private const string SelectColumns = """
        SELECT d.id,
               d.application_id,
               d.workflow_id,
               d.version,
               d.status,
               d.schema_version,
               d.content_hash,
               d.content::text,
               d.created_at,
               d.created_by,
               d.published_at
        FROM workflow.definition d
        """;

    private const string GetPublishedSql = SelectColumns + "\n" + """
        JOIN definition.application a ON a.id = d.application_id
        WHERE a.application_code = @application_code
          AND d.workflow_id = @workflow_id
          AND d.status = 'published'
          AND (@version IS NULL OR d.version = @version)
        ORDER BY d.version DESC
        LIMIT 1
        """;

    private const string GetPublishedByApplicationIdSql = SelectColumns + "\n" + """
        WHERE d.application_id = @application_id
          AND d.workflow_id = @workflow_id
          AND d.status = 'published'
          AND (@version IS NULL OR d.version = @version)
        ORDER BY d.version DESC
        LIMIT 1
        """;

    private const string GetLatestSql = SelectColumns + "\n" + """
        JOIN definition.application a ON a.id = d.application_id
        WHERE a.application_code = @application_code
          AND d.workflow_id = @workflow_id
        ORDER BY d.version DESC
        LIMIT 1
        """;

    private readonly Func<CancellationToken, Task<NpgsqlConnection>> _openConnection;

    public PostgresWorkflowDefinitionRepository(PostgresConnectionFactory connectionFactory)
    {
        ArgumentNullException.ThrowIfNull(connectionFactory);
        _openConnection = connectionFactory.OpenConnectionAsync;
    }

    public PostgresWorkflowDefinitionRepository(string connectionString)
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

    public async Task<WorkflowDefinitionRecord> RegisterDraftAsync(
        string applicationCode,
        WorkflowDefinitionDocument document,
        Guid? createdBy,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(document);
        if (string.IsNullOrWhiteSpace(applicationCode))
        {
            throw new WorkflowException(
                WorkflowErrorCodes.InvalidRequest,
                "application_code is required.",
                400);
        }

        WorkflowDefinitionValidator.EnsureValid(document);

        var contentJson = JsonSerializer.Serialize(document);
        var contentHash = "sha256:" + ComputeSha256Hex(contentJson);

        await using var connection = await _openConnection(cancellationToken).ConfigureAwait(false);
        await using var transaction = (NpgsqlTransaction)await connection
            .BeginTransactionAsync(cancellationToken)
            .ConfigureAwait(false);
        try
        {
            var applicationId = await ResolveApplicationIdAsync(
                    connection,
                    transaction,
                    applicationCode.Trim(),
                    cancellationToken)
                .ConfigureAwait(false)
                ?? throw new WorkflowException(
                    WorkflowErrorCodes.DefinitionNotFound,
                    $"Application '{applicationCode}' was not found.",
                    404);

            int? latestVersion = null;
            string? latestStatus = null;
            await using (var selectLatest = new NpgsqlCommand(
                """
                SELECT version, status
                FROM workflow.definition
                WHERE application_id = @application_id
                  AND workflow_id = @workflow_id
                ORDER BY version DESC
                LIMIT 1
                FOR UPDATE
                """,
                connection,
                transaction))
            {
                selectLatest.Parameters.Add(new NpgsqlParameter("application_id", NpgsqlDbType.Uuid)
                {
                    Value = applicationId
                });
                selectLatest.Parameters.Add(new NpgsqlParameter("workflow_id", NpgsqlDbType.Varchar)
                {
                    Value = document.WorkflowId
                });
                await using var reader = await selectLatest.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
                if (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                {
                    latestVersion = reader.GetInt32(0);
                    latestStatus = reader.GetString(1);
                }
            }

            int targetVersion;
            if (latestVersion is null)
            {
                if (document.Version != 1)
                {
                    throw new WorkflowException(
                        WorkflowErrorCodes.DefinitionInvalid,
                        "The initial workflow definition version must be 1.",
                        422);
                }

                targetVersion = 1;
            }
            else
            {
                if (string.Equals(latestStatus, WorkflowContractConstants.LifecycleDraft, StringComparison.Ordinal))
                {
                    throw new WorkflowException(
                        WorkflowErrorCodes.InstanceTransitionInvalid,
                        $"Workflow '{document.WorkflowId}' already has an unpublished draft version {latestVersion}.",
                        409);
                }

                targetVersion = latestVersion.Value + 1;
                if (document.Version != targetVersion)
                {
                    throw new WorkflowException(
                        WorkflowErrorCodes.DefinitionInvalid,
                        $"Workflow definition version {document.Version} does not match the next version {targetVersion}.",
                        422);
                }
            }

            var now = DateTimeOffset.UtcNow;
            var id = Guid.NewGuid();
            await using (var insert = new NpgsqlCommand(
                """
                INSERT INTO workflow.definition
                    (id, application_id, workflow_id, version, status, schema_version, content, content_hash,
                     created_at, created_by)
                VALUES
                    (@id, @application_id, @workflow_id, @version, 'draft', @schema_version, @content, @content_hash,
                     @created_at, @created_by)
                """,
                connection,
                transaction))
            {
                insert.Parameters.Add(new NpgsqlParameter("id", NpgsqlDbType.Uuid) { Value = id });
                insert.Parameters.Add(new NpgsqlParameter("application_id", NpgsqlDbType.Uuid) { Value = applicationId });
                insert.Parameters.Add(new NpgsqlParameter("workflow_id", NpgsqlDbType.Varchar) { Value = document.WorkflowId });
                insert.Parameters.Add(new NpgsqlParameter("version", NpgsqlDbType.Integer) { Value = targetVersion });
                insert.Parameters.Add(new NpgsqlParameter("schema_version", NpgsqlDbType.Varchar)
                {
                    Value = WorkflowContractConstants.SchemaVersion
                });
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

            return new WorkflowDefinitionRecord
            {
                Id = id,
                ApplicationDbId = applicationId,
                WorkflowId = document.WorkflowId,
                Version = targetVersion,
                Status = WorkflowContractConstants.LifecycleDraft,
                SchemaVersion = WorkflowContractConstants.SchemaVersion,
                ContentHash = contentHash,
                Document = document,
                CreatedAt = now,
                CreatedBy = createdBy,
                PublishedAt = null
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

    public async Task<WorkflowDefinitionRecord> PublishAsync(
        string applicationCode,
        string workflowId,
        int version,
        Guid? operatorId,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(applicationCode) || string.IsNullOrWhiteSpace(workflowId) || version < 1)
        {
            throw new WorkflowException(
                WorkflowErrorCodes.InvalidRequest,
                "application_code, workflow_id and version >= 1 are required.",
                400);
        }

        await using var connection = await _openConnection(cancellationToken).ConfigureAwait(false);
        await using var transaction = (NpgsqlTransaction)await connection
            .BeginTransactionAsync(cancellationToken)
            .ConfigureAwait(false);
        try
        {
            Guid id;
            string status;
            await using (var select = new NpgsqlCommand(
                """
                SELECT d.id, d.status
                FROM workflow.definition d
                JOIN definition.application a ON a.id = d.application_id
                WHERE a.application_code = @application_code
                  AND d.workflow_id = @workflow_id
                  AND d.version = @version
                FOR UPDATE OF d
                """,
                connection,
                transaction))
            {
                select.Parameters.Add(new NpgsqlParameter("application_code", NpgsqlDbType.Varchar)
                {
                    Value = applicationCode.Trim()
                });
                select.Parameters.Add(new NpgsqlParameter("workflow_id", NpgsqlDbType.Varchar)
                {
                    Value = workflowId
                });
                select.Parameters.Add(new NpgsqlParameter("version", NpgsqlDbType.Integer) { Value = version });
                await using var reader = await select.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
                if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                {
                    throw new WorkflowException(
                        WorkflowErrorCodes.DefinitionNotFound,
                        $"Workflow '{workflowId}' version {version} was not found in application '{applicationCode}'.",
                        404);
                }

                id = reader.GetGuid(0);
                status = reader.GetString(1);
            }

            if (!string.Equals(status, WorkflowContractConstants.LifecycleDraft, StringComparison.Ordinal))
            {
                throw new WorkflowException(
                    WorkflowErrorCodes.InstanceTransitionInvalid,
                    $"Workflow '{workflowId}' version {version} cannot be published from status '{status}'.",
                    409);
            }

            var now = DateTimeOffset.UtcNow;
            await using (var update = new NpgsqlCommand(
                """
                UPDATE workflow.definition
                SET status = 'published',
                    published_at = @published_at
                WHERE id = @id
                """,
                connection,
                transaction))
            {
                update.Parameters.Add(new NpgsqlParameter("published_at", NpgsqlDbType.TimestampTz) { Value = now });
                update.Parameters.Add(new NpgsqlParameter("id", NpgsqlDbType.Uuid) { Value = id });
                await update.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }

            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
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

        return await GetPublishedAsync(applicationCode, workflowId, version, cancellationToken).ConfigureAwait(false)
            ?? throw new WorkflowException(
                WorkflowErrorCodes.DefinitionNotFound,
                $"Published workflow '{workflowId}' version {version} was not found after publishing.",
                404);
    }

    public async Task<WorkflowDefinitionRecord?> GetPublishedAsync(
        string applicationCode,
        string workflowId,
        int? version,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(applicationCode) || string.IsNullOrWhiteSpace(workflowId))
        {
            return null;
        }

        await using var connection = await _openConnection(cancellationToken).ConfigureAwait(false);
        await using var command = new NpgsqlCommand(GetPublishedSql, connection);
        command.Parameters.Add(new NpgsqlParameter("application_code", NpgsqlDbType.Varchar)
        {
            Value = applicationCode.Trim()
        });
        command.Parameters.Add(new NpgsqlParameter("workflow_id", NpgsqlDbType.Varchar) { Value = workflowId });
        command.Parameters.Add(new NpgsqlParameter("version", NpgsqlDbType.Integer)
        {
            Value = version.HasValue ? version.Value : DBNull.Value
        });
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        return await reader.ReadAsync(cancellationToken).ConfigureAwait(false)
            ? ReadRecord(reader)
            : null;
    }

    public async Task<WorkflowDefinitionRecord?> GetPublishedByApplicationIdAsync(
        Guid applicationId,
        string workflowId,
        int? version,
        CancellationToken cancellationToken = default)
    {
        if (applicationId == Guid.Empty || string.IsNullOrWhiteSpace(workflowId))
        {
            return null;
        }

        await using var connection = await _openConnection(cancellationToken).ConfigureAwait(false);
        await using var command = new NpgsqlCommand(GetPublishedByApplicationIdSql, connection);
        command.Parameters.Add(new NpgsqlParameter("application_id", NpgsqlDbType.Uuid) { Value = applicationId });
        command.Parameters.Add(new NpgsqlParameter("workflow_id", NpgsqlDbType.Varchar) { Value = workflowId });
        command.Parameters.Add(new NpgsqlParameter("version", NpgsqlDbType.Integer)
        {
            Value = version.HasValue ? version.Value : DBNull.Value
        });
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        return await reader.ReadAsync(cancellationToken).ConfigureAwait(false)
            ? ReadRecord(reader)
            : null;
    }

    public async Task<WorkflowDefinitionRecord?> GetLatestAsync(
        string applicationCode,
        string workflowId,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(applicationCode) || string.IsNullOrWhiteSpace(workflowId))
        {
            return null;
        }

        await using var connection = await _openConnection(cancellationToken).ConfigureAwait(false);
        await using var command = new NpgsqlCommand(GetLatestSql, connection);
        command.Parameters.Add(new NpgsqlParameter("application_code", NpgsqlDbType.Varchar)
        {
            Value = applicationCode.Trim()
        });
        command.Parameters.Add(new NpgsqlParameter("workflow_id", NpgsqlDbType.Varchar) { Value = workflowId });
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        return await reader.ReadAsync(cancellationToken).ConfigureAwait(false)
            ? ReadRecord(reader)
            : null;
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
        command.Parameters.Add(new NpgsqlParameter("application_code", NpgsqlDbType.Varchar)
        {
            Value = applicationCode
        });
        var value = await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
        return value is Guid id ? id : null;
    }

    private static WorkflowDefinitionRecord ReadRecord(NpgsqlDataReader reader)
    {
        var content = reader.GetString(7);
        WorkflowDefinitionDocument? document;
        try
        {
            document = JsonSerializer.Deserialize<WorkflowDefinitionDocument>(content);
        }
        catch (JsonException exception)
        {
            throw new WorkflowException(
                WorkflowErrorCodes.DefinitionInvalid,
                $"Stored workflow definition content is not valid JSON: {exception.Message}",
                422,
                innerException: exception);
        }

        return new WorkflowDefinitionRecord
        {
            Id = reader.GetGuid(0),
            ApplicationDbId = reader.GetGuid(1),
            WorkflowId = reader.GetString(2),
            Version = reader.GetInt32(3),
            Status = reader.GetString(4),
            SchemaVersion = reader.GetString(5),
            ContentHash = reader.GetString(6),
            Document = document,
            CreatedAt = reader.GetFieldValue<DateTimeOffset>(8),
            CreatedBy = reader.IsDBNull(9) ? null : reader.GetGuid(9),
            PublishedAt = reader.IsDBNull(10) ? null : reader.GetFieldValue<DateTimeOffset>(10)
        };
    }

    private static string ComputeSha256Hex(string text)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(text));
        return Convert.ToHexString(hash).ToLowerInvariant();
    }
}
