using System.Text;
using System.Text.Json;
using LowCodePlatform.Infrastructure;
using LowCodePlatform.Operation.Application.Abstractions;
using LowCodePlatform.Operation.Contracts;
using LowCodePlatform.Operation.Domain.Operations;
using Npgsql;
using NpgsqlTypes;

namespace LowCodePlatform.Operation.Infrastructure.Persistence;

/// <summary>
/// PostgreSQL repository over <c>operation.definition</c> / <c>operation.definition_version</c>.
/// All SQL is parameterized. Content is stored as JSONB with a sha256 content hash; published
/// versions are immutable (enforced by the 006 migration trigger).
/// </summary>
public sealed class PostgresOperationDefinitionRepository : IOperationDefinitionRepository
{
    private const string GetPublishedSql = """
        SELECT v.id,
               v.definition_id,
               d.application_id,
               d.operation_id,
               v.version,
               v.status,
               v.schema_version,
               v.content_hash,
               v.content::text,
               v.created_at,
               v.created_by,
               v.validated_at,
               v.published_at
        FROM operation.definition_version v
        JOIN operation.definition d ON d.id = v.definition_id
        JOIN definition.application a ON a.id = d.application_id
        WHERE a.application_code = @application_code
          AND d.operation_id = @operation_id
          AND v.status = 'published'
          AND (@version IS NULL OR v.version = @version)
        ORDER BY v.version DESC
        LIMIT 1
        """;

    private const string GetCurrentSql = """
        SELECT v.id,
               v.definition_id,
               d.application_id,
               d.operation_id,
               v.version,
               v.status,
               v.schema_version,
               v.content_hash,
               v.content::text,
               v.created_at,
               v.created_by,
               v.validated_at,
               v.published_at
        FROM operation.definition_version v
        JOIN operation.definition d ON d.id = v.definition_id
        JOIN definition.application a ON a.id = d.application_id
        WHERE a.application_code = @application_code
          AND d.operation_id = @operation_id
          AND v.version = d.current_version
        LIMIT 1
        """;

    private readonly Func<CancellationToken, Task<NpgsqlConnection>> _openConnection;

    public PostgresOperationDefinitionRepository(PostgresConnectionFactory connectionFactory)
    {
        ArgumentNullException.ThrowIfNull(connectionFactory);
        _openConnection = connectionFactory.OpenConnectionAsync;
    }

    public PostgresOperationDefinitionRepository(string connectionString)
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

    public async Task<OperationDefinitionRecord?> GetPublishedAsync(
        string applicationCode,
        string operationId,
        int? version,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(applicationCode) || string.IsNullOrWhiteSpace(operationId))
        {
            return null;
        }

        await using var connection = await _openConnection(cancellationToken).ConfigureAwait(false);
        await using var command = new NpgsqlCommand(GetPublishedSql, connection);
        command.Parameters.Add(new NpgsqlParameter("application_code", NpgsqlDbType.Varchar)
        {
            Value = applicationCode
        });
        command.Parameters.Add(new NpgsqlParameter("operation_id", NpgsqlDbType.Varchar)
        {
            Value = operationId
        });
        command.Parameters.Add(new NpgsqlParameter("version", NpgsqlDbType.Integer)
        {
            Value = version.HasValue ? version.Value : DBNull.Value
        });

        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        return await reader.ReadAsync(cancellationToken).ConfigureAwait(false)
            ? ReadRecord(reader)
            : null;
    }

    public async Task<OperationDefinitionRecord?> GetCurrentAsync(
        string applicationCode,
        string operationId,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(applicationCode) || string.IsNullOrWhiteSpace(operationId))
        {
            return null;
        }

        await using var connection = await _openConnection(cancellationToken).ConfigureAwait(false);
        await using var command = new NpgsqlCommand(GetCurrentSql, connection);
        command.Parameters.Add(new NpgsqlParameter("application_code", NpgsqlDbType.Varchar)
        {
            Value = applicationCode
        });
        command.Parameters.Add(new NpgsqlParameter("operation_id", NpgsqlDbType.Varchar)
        {
            Value = operationId
        });

        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        return await reader.ReadAsync(cancellationToken).ConfigureAwait(false)
            ? ReadRecord(reader)
            : null;
    }

    public async Task<OperationDefinitionRecord> RegisterDraftAsync(
        string applicationCode,
        OperationDefinitionDocument document,
        Guid? createdBy,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(document);

        var contentJson = JsonSerializer.Serialize(document);
        var contentHash = "sha256:" + OperationHash.ComputeSha256Hex(contentJson);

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

            Guid? definitionId = null;
            var currentVersion = 0;
            await using (var selectCommand = new NpgsqlCommand(
                """
                SELECT id, current_version
                FROM operation.definition
                WHERE application_id = @application_id
                  AND operation_id = @operation_id
                FOR UPDATE
                """,
                connection,
                transaction))
            {
                selectCommand.Parameters.Add(new NpgsqlParameter("application_id", NpgsqlDbType.Uuid) { Value = applicationId });
                selectCommand.Parameters.Add(new NpgsqlParameter("operation_id", NpgsqlDbType.Varchar) { Value = document.OperationId });
                await using var reader = await selectCommand.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
                if (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                {
                    definitionId = reader.GetGuid(0);
                    currentVersion = reader.GetInt32(1);
                }
            }

            var now = DateTimeOffset.UtcNow;
            Guid versionId;
            int targetVersion;
            if (definitionId is null)
            {
                if (document.Version != 1)
                {
                    throw new OperationException(
                        OperationErrorCodes.DefinitionInvalid,
                        "The initial operation definition version must be 1.",
                        422);
                }

                definitionId = Guid.NewGuid();
                targetVersion = 1;
                versionId = Guid.NewGuid();

                await using (var insertDefinition = new NpgsqlCommand(
                    """
                    INSERT INTO operation.definition
                        (id, application_id, operation_id, current_version, created_at, created_by, modified_at, modified_by)
                    VALUES
                        (@id, @application_id, @operation_id, 1, @created_at, @created_by, @modified_at, @modified_by)
                    """,
                    connection,
                    transaction))
                {
                    insertDefinition.Parameters.Add(new NpgsqlParameter("id", NpgsqlDbType.Uuid) { Value = definitionId.Value });
                    insertDefinition.Parameters.Add(new NpgsqlParameter("application_id", NpgsqlDbType.Uuid) { Value = applicationId });
                    insertDefinition.Parameters.Add(new NpgsqlParameter("operation_id", NpgsqlDbType.Varchar) { Value = document.OperationId });
                    insertDefinition.Parameters.Add(new NpgsqlParameter("created_at", NpgsqlDbType.TimestampTz) { Value = now });
                    insertDefinition.Parameters.Add(new NpgsqlParameter("created_by", NpgsqlDbType.Uuid) { Value = createdBy.HasValue ? createdBy.Value : DBNull.Value });
                    insertDefinition.Parameters.Add(new NpgsqlParameter("modified_at", NpgsqlDbType.TimestampTz) { Value = now });
                    insertDefinition.Parameters.Add(new NpgsqlParameter("modified_by", NpgsqlDbType.Uuid) { Value = createdBy.HasValue ? createdBy.Value : DBNull.Value });
                    await insertDefinition.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
                }
            }
            else
            {
                string currentStatus;
                await using (var statusCommand = new NpgsqlCommand(
                    """
                    SELECT status
                    FROM operation.definition_version
                    WHERE definition_id = @definition_id
                      AND version = @version
                    """,
                    connection,
                    transaction))
                {
                    statusCommand.Parameters.Add(new NpgsqlParameter("definition_id", NpgsqlDbType.Uuid) { Value = definitionId.Value });
                    statusCommand.Parameters.Add(new NpgsqlParameter("version", NpgsqlDbType.Integer) { Value = currentVersion });
                    var statusValue = await statusCommand.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
                    currentStatus = statusValue as string
                        ?? throw new OperationException(
                            OperationErrorCodes.NotFound,
                            "The current operation definition version could not be found.",
                            404);
                }

                if (currentStatus is OperationContractConstants.LifecycleDraft or OperationContractConstants.LifecycleValidated)
                {
                    throw new OperationException(
                        OperationErrorCodes.StateTransitionInvalid,
                        $"Operation '{document.OperationId}' already has an unpublished version {currentVersion}.",
                        409);
                }

                targetVersion = currentVersion + 1;
                if (document.Version != targetVersion)
                {
                    throw new OperationException(
                        OperationErrorCodes.DefinitionInvalid,
                        $"Operation definition version {document.Version} does not match the next version {targetVersion}.",
                        422);
                }

                versionId = Guid.NewGuid();
                await using (var updateDefinition = new NpgsqlCommand(
                    """
                    UPDATE operation.definition
                    SET current_version = @current_version,
                        modified_at = @modified_at,
                        modified_by = @modified_by
                    WHERE id = @id
                    """,
                    connection,
                    transaction))
                {
                    updateDefinition.Parameters.Add(new NpgsqlParameter("current_version", NpgsqlDbType.Integer) { Value = targetVersion });
                    updateDefinition.Parameters.Add(new NpgsqlParameter("modified_at", NpgsqlDbType.TimestampTz) { Value = now });
                    updateDefinition.Parameters.Add(new NpgsqlParameter("modified_by", NpgsqlDbType.Uuid) { Value = createdBy.HasValue ? createdBy.Value : DBNull.Value });
                    updateDefinition.Parameters.Add(new NpgsqlParameter("id", NpgsqlDbType.Uuid) { Value = definitionId.Value });
                    await updateDefinition.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
                }
            }

            await using (var insertVersion = new NpgsqlCommand(
                """
                INSERT INTO operation.definition_version
                    (id, definition_id, version, schema_version, status, content, content_hash, created_at, created_by)
                VALUES
                    (@id, @definition_id, @version, @schema_version, 'draft', @content, @content_hash, @created_at, @created_by)
                """,
                connection,
                transaction))
            {
                insertVersion.Parameters.Add(new NpgsqlParameter("id", NpgsqlDbType.Uuid) { Value = versionId });
                insertVersion.Parameters.Add(new NpgsqlParameter("definition_id", NpgsqlDbType.Uuid) { Value = definitionId.Value });
                insertVersion.Parameters.Add(new NpgsqlParameter("version", NpgsqlDbType.Integer) { Value = targetVersion });
                insertVersion.Parameters.Add(new NpgsqlParameter("schema_version", NpgsqlDbType.Varchar) { Value = OperationContractConstants.SchemaVersion });
                insertVersion.Parameters.Add(new NpgsqlParameter("content", NpgsqlDbType.Jsonb) { Value = contentJson });
                insertVersion.Parameters.Add(new NpgsqlParameter("content_hash", NpgsqlDbType.Varchar) { Value = contentHash });
                insertVersion.Parameters.Add(new NpgsqlParameter("created_at", NpgsqlDbType.TimestampTz) { Value = now });
                insertVersion.Parameters.Add(new NpgsqlParameter("created_by", NpgsqlDbType.Uuid) { Value = createdBy.HasValue ? createdBy.Value : DBNull.Value });
                await insertVersion.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }

            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);

            return new OperationDefinitionRecord
            {
                Id = versionId,
                DefinitionId = definitionId.Value,
                ApplicationDbId = applicationId,
                OperationId = document.OperationId,
                Version = targetVersion,
                Status = OperationContractConstants.LifecycleDraft,
                SchemaVersion = OperationContractConstants.SchemaVersion,
                ContentHash = contentHash,
                Document = document,
                CreatedAt = now,
                CreatedBy = createdBy,
                ValidatedAt = null,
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

    public Task<OperationDefinitionRecord> PublishAsync(
        string applicationCode,
        string operationId,
        Guid? operatorId,
        CancellationToken cancellationToken = default) =>
        PublishAsyncCore(applicationCode, operationId, null, operatorId, cancellationToken);

    public Task<OperationDefinitionRecord> PublishIfContentHashMatchesAsync(
        string applicationCode,
        string operationId,
        string expectedContentHash,
        Guid? operatorId,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(expectedContentHash))
            throw new ArgumentException("Expected content hash cannot be blank.", nameof(expectedContentHash));
        return PublishAsyncCore(applicationCode, operationId, expectedContentHash, operatorId, cancellationToken);
    }

    private async Task<OperationDefinitionRecord> PublishAsyncCore(
        string applicationCode,
        string operationId,
        string? expectedContentHash,
        Guid? operatorId,
        CancellationToken cancellationToken)
    {
        await using var connection = await _openConnection(cancellationToken).ConfigureAwait(false);
        await using var transaction = (NpgsqlTransaction)await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            Guid definitionId;
            int currentVersion;
            await using (var selectDefinition = new NpgsqlCommand(
                """
                SELECT d.id, d.current_version
                FROM operation.definition d
                JOIN definition.application a ON a.id = d.application_id
                WHERE a.application_code = @application_code
                  AND d.operation_id = @operation_id
                FOR UPDATE OF d
                """,
                connection,
                transaction))
            {
                selectDefinition.Parameters.Add(new NpgsqlParameter("application_code", NpgsqlDbType.Varchar) { Value = applicationCode });
                selectDefinition.Parameters.Add(new NpgsqlParameter("operation_id", NpgsqlDbType.Varchar) { Value = operationId });
                await using var reader = await selectDefinition.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
                if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                {
                    throw new OperationException(
                        OperationErrorCodes.NotFound,
                        $"Operation '{operationId}' was not found in application '{applicationCode}'.",
                        404);
                }

                definitionId = reader.GetGuid(0);
                currentVersion = reader.GetInt32(1);
            }

            Guid versionId;
            string status;
            await using (var selectVersion = new NpgsqlCommand(
                """
                SELECT id, status, content_hash
                FROM operation.definition_version
                WHERE definition_id = @definition_id
                  AND version = @version
                FOR UPDATE
                """,
                connection,
                transaction))
            {
                selectVersion.Parameters.Add(new NpgsqlParameter("definition_id", NpgsqlDbType.Uuid) { Value = definitionId });
                selectVersion.Parameters.Add(new NpgsqlParameter("version", NpgsqlDbType.Integer) { Value = currentVersion });
                await using var reader = await selectVersion.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
                if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                {
                    throw new OperationException(
                        OperationErrorCodes.NotFound,
                        $"Operation '{operationId}' version {currentVersion} was not found.",
                        404);
                }

                versionId = reader.GetGuid(0);
                status = reader.GetString(1);
                var currentContentHash = reader.GetString(2);
                if (expectedContentHash is not null
                    && !string.Equals(currentContentHash, expectedContentHash, StringComparison.Ordinal))
                {
                    throw new OperationException(
                        OperationErrorCodes.ConcurrencyConflict,
                        "The Operation draft changed after publish-time dependency validation; validate and publish the latest draft.",
                        409);
                }
            }

            // Throws OPERATION_STATE_TRANSITION_INVALID (409) for published/deprecated versions.
            OperationStateMachine.EnsureTransition(status, OperationContractConstants.LifecyclePublished);

            var now = DateTimeOffset.UtcNow;
            await using (var publishVersion = new NpgsqlCommand(
                """
                UPDATE operation.definition_version
                SET status = 'published',
                    validated_at = COALESCE(validated_at, @published_at),
                    published_at = @published_at
                WHERE id = @id
                """,
                connection,
                transaction))
            {
                publishVersion.Parameters.Add(new NpgsqlParameter("published_at", NpgsqlDbType.TimestampTz) { Value = now });
                publishVersion.Parameters.Add(new NpgsqlParameter("id", NpgsqlDbType.Uuid) { Value = versionId });
                await publishVersion.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }

            await using (var touchDefinition = new NpgsqlCommand(
                """
                UPDATE operation.definition
                SET modified_at = @modified_at,
                    modified_by = @modified_by
                WHERE id = @id
                """,
                connection,
                transaction))
            {
                touchDefinition.Parameters.Add(new NpgsqlParameter("modified_at", NpgsqlDbType.TimestampTz) { Value = now });
                touchDefinition.Parameters.Add(new NpgsqlParameter("modified_by", NpgsqlDbType.Uuid) { Value = operatorId.HasValue ? operatorId.Value : DBNull.Value });
                touchDefinition.Parameters.Add(new NpgsqlParameter("id", NpgsqlDbType.Uuid) { Value = definitionId });
                await touchDefinition.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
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

        return await GetPublishedAsync(applicationCode, operationId, null, cancellationToken).ConfigureAwait(false)
            ?? throw new OperationException(
                OperationErrorCodes.NotFound,
                $"Published operation '{operationId}' was not found after publishing.",
                404);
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

    private static OperationDefinitionRecord ReadRecord(NpgsqlDataReader reader)
    {
        var content = reader.GetString(8);
        OperationDefinitionDocument? document;
        try
        {
            document = JsonSerializer.Deserialize<OperationDefinitionDocument>(content);
        }
        catch (JsonException exception)
        {
            throw new OperationException(
                OperationErrorCodes.DefinitionInvalid,
                $"Stored operation definition content is not valid JSON: {exception.Message}",
                422,
                innerException: exception);
        }

        return new OperationDefinitionRecord
        {
            Id = reader.GetGuid(0),
            DefinitionId = reader.GetGuid(1),
            ApplicationDbId = reader.GetGuid(2),
            OperationId = reader.GetString(3),
            Version = reader.GetInt32(4),
            Status = reader.GetString(5),
            SchemaVersion = reader.GetString(6),
            ContentHash = reader.GetString(7),
            Document = document,
            CreatedAt = reader.GetFieldValue<DateTimeOffset>(9),
            CreatedBy = reader.IsDBNull(10) ? null : reader.GetGuid(10),
            ValidatedAt = reader.IsDBNull(11) ? null : reader.GetFieldValue<DateTimeOffset>(11),
            PublishedAt = reader.IsDBNull(12) ? null : reader.GetFieldValue<DateTimeOffset>(12)
        };
    }
}

internal static class OperationHash
{
    public static string ComputeSha256Hex(string text)
    {
        var hash = System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(text));
        return Convert.ToHexString(hash).ToLowerInvariant();
    }
}
