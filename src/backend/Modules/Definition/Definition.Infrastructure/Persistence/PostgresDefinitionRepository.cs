using System.Text.Json;
using LowCodePlatform.Definition.Application.Abstractions;
using LowCodePlatform.Definition.Contracts;
using LowCodePlatform.Definition.Infrastructure.Hashing;
using LowCodePlatform.Infrastructure;
using Npgsql;
using NpgsqlTypes;

namespace LowCodePlatform.Definition.Infrastructure.Persistence;

public sealed class PostgresDefinitionRepository : IDefinitionRepository
{
    private const string VersionSelectColumns = """
        dv.id, d.application_id, a.application_code, d.definition_code, d.definition_type,
        dv.version, dv.base_version, dv.schema_version, dv.status, dv.content_hash,
        dv.content::text, dv.created_at, dv.created_by, dv.validated_at, dv.published_at
        """;

    private const string VersionSelectFrom = """
        FROM definition.definition_version dv
        JOIN definition.definition d ON d.id = dv.definition_id
        JOIN definition.application a ON a.id = d.application_id
        """;

    private static readonly JsonSerializerOptions SerializerOptions = new(JsonSerializerDefaults.General);
    private static readonly CanonicalJsonHasher SnapshotHasher = new();

    private readonly PostgresConnectionProvider _connections;

    public PostgresDefinitionRepository(PostgresConnectionFactory connectionFactory)
    {
        _connections = new PostgresConnectionProvider(connectionFactory);
    }

    public PostgresDefinitionRepository(string connectionString)
    {
        _connections = new PostgresConnectionProvider(connectionString);
    }

    public async Task<StoredDefinitionRecord?> GetAsync(
        string applicationId,
        string definitionType,
        string definitionId,
        int? version = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(applicationId);
        ArgumentException.ThrowIfNullOrWhiteSpace(definitionType);
        ArgumentException.ThrowIfNullOrWhiteSpace(definitionId);

        const string sql = $"""
            SELECT {VersionSelectColumns}
            {VersionSelectFrom}
            WHERE a.application_code = @application_code
              AND d.definition_type = @definition_type
              AND d.definition_code = @definition_code
              AND dv.version = COALESCE(@version, d.current_version)
            LIMIT 1
            """;

        await using var connection = await _connections.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = new NpgsqlCommand(sql, connection);
        command.Parameters.Add(new NpgsqlParameter("application_code", NpgsqlDbType.Varchar)
        {
            Value = applicationId
        });
        command.Parameters.Add(new NpgsqlParameter("definition_type", NpgsqlDbType.Varchar)
        {
            Value = definitionType
        });
        command.Parameters.Add(new NpgsqlParameter("definition_code", NpgsqlDbType.Varchar)
        {
            Value = definitionId
        });
        command.AddNullableInt32("version", version);

        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        return await reader.ReadAsync(cancellationToken).ConfigureAwait(false)
            ? Map(reader)
            : null;
    }

    public async Task<StoredDefinitionRecord?> GetByDbIdAsync(
        Guid definitionDbId,
        int? version = null,
        CancellationToken cancellationToken = default)
    {
        const string sql = $"""
            SELECT {VersionSelectColumns}
            {VersionSelectFrom}
            WHERE d.id = @definition_db_id
              AND dv.version = COALESCE(@version, d.current_version)
            LIMIT 1
            """;

        await using var connection = await _connections.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = new NpgsqlCommand(sql, connection);
        command.Parameters.Add(new NpgsqlParameter("definition_db_id", NpgsqlDbType.Uuid)
        {
            Value = definitionDbId
        });
        command.AddNullableInt32("version", version);

        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        return await reader.ReadAsync(cancellationToken).ConfigureAwait(false)
            ? Map(reader)
            : null;
    }

    public async Task<StoredDefinitionRecord?> GetLatestPublishedAsync(
        string applicationId,
        string definitionType,
        string definitionId,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(applicationId);
        ArgumentException.ThrowIfNullOrWhiteSpace(definitionType);
        ArgumentException.ThrowIfNullOrWhiteSpace(definitionId);

        const string sql = $"""
            SELECT {VersionSelectColumns}
            {VersionSelectFrom}
            WHERE a.application_code = @application_code
              AND d.definition_type = @definition_type
              AND d.definition_code = @definition_code
              AND dv.status = 'published'
            ORDER BY dv.version DESC
            LIMIT 1
            """;

        await using var connection = await _connections.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = new NpgsqlCommand(sql, connection);
        AddDefinitionKeyParameters(command, applicationId, definitionType, definitionId);

        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        return await reader.ReadAsync(cancellationToken).ConfigureAwait(false)
            ? Map(reader)
            : null;
    }

    public async Task<StoredDefinitionRecord?> GetPublishedAsync(
        string applicationId,
        string definitionType,
        string definitionId,
        int version,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(applicationId);
        ArgumentException.ThrowIfNullOrWhiteSpace(definitionType);
        ArgumentException.ThrowIfNullOrWhiteSpace(definitionId);

        const string sql = $"""
            SELECT {VersionSelectColumns}
            {VersionSelectFrom}
            WHERE a.application_code = @application_code
              AND d.definition_type = @definition_type
              AND d.definition_code = @definition_code
              AND dv.version = @version
              AND dv.status = 'published'
            LIMIT 1
            """;

        await using var connection = await _connections.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = new NpgsqlCommand(sql, connection);
        AddDefinitionKeyParameters(command, applicationId, definitionType, definitionId);
        command.Parameters.Add(new NpgsqlParameter("version", NpgsqlDbType.Integer) { Value = version });

        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        return await reader.ReadAsync(cancellationToken).ConfigureAwait(false)
            ? Map(reader)
            : null;
    }

    public async Task<ComputedDefinitionSnapshotRecord?> GetComputedDefinitionSnapshotAsync(
        string applicationId,
        string entityId,
        int version,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(applicationId);
        ArgumentException.ThrowIfNullOrWhiteSpace(entityId);
        if (version < 1) throw new ArgumentOutOfRangeException(nameof(version));

        const string sql = """
            SELECT s.snapshot_id,
                   s.definition_version_id,
                   a.application_code,
                   d.definition_code,
                   dv.version,
                   s.schema_version,
                   s.snapshot_hash,
                   s.snapshot::text,
                   s.created_at
            FROM definition.computed_definition_snapshot s
            JOIN definition.definition_version dv ON dv.id = s.definition_version_id
            JOIN definition.definition d ON d.id = dv.definition_id
            JOIN definition.application a ON a.id = d.application_id
            WHERE a.application_code = @application_code
              AND d.definition_type = 'entity'
              AND d.definition_code = @entity_id
              AND dv.version = @version
              AND dv.status IN ('published', 'deprecated')
            LIMIT 1
            """;

        await using var connection = await _connections.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = new NpgsqlCommand(sql, connection);
        command.Parameters.Add(new NpgsqlParameter("application_code", NpgsqlDbType.Varchar)
        {
            Value = applicationId
        });
        command.Parameters.Add(new NpgsqlParameter("entity_id", NpgsqlDbType.Varchar)
        {
            Value = entityId
        });
        command.Parameters.Add(new NpgsqlParameter("version", NpgsqlDbType.Integer)
        {
            Value = version
        });

        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            return null;

        using var snapshotDocument = JsonDocument.Parse(reader.GetString(7));
        return new ComputedDefinitionSnapshotRecord(
            reader.GetGuid(0),
            reader.GetGuid(1),
            reader.GetString(2),
            reader.GetString(3),
            reader.GetInt32(4),
            reader.GetString(5),
            reader.GetString(6),
            snapshotDocument.RootElement.Clone(),
            reader.GetFieldValue<DateTimeOffset>(8));
    }

    public async Task<ComputedDefinitionSnapshotRecord?> GetComputedDefinitionSnapshotByIdAsync(
        Guid snapshotId,
        CancellationToken cancellationToken = default)
    {
        if (snapshotId == Guid.Empty) throw new ArgumentException("Snapshot ID is required.", nameof(snapshotId));

        const string sql = """
            SELECT s.snapshot_id,
                   s.definition_version_id,
                   a.application_code,
                   d.definition_code,
                   dv.version,
                   s.schema_version,
                   s.snapshot_hash,
                   s.snapshot::text,
                   s.created_at
            FROM definition.computed_definition_snapshot s
            JOIN definition.definition_version dv ON dv.id = s.definition_version_id
            JOIN definition.definition d ON d.id = dv.definition_id
            JOIN definition.application a ON a.id = d.application_id
            WHERE s.snapshot_id = @snapshot_id
              AND dv.status IN ('published', 'deprecated')
            LIMIT 1
            """;

        await using var connection = await _connections.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = new NpgsqlCommand(sql, connection);
        command.Parameters.Add(new NpgsqlParameter("snapshot_id", NpgsqlDbType.Uuid)
        {
            Value = snapshotId
        });

        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            return null;

        using var snapshotDocument = JsonDocument.Parse(reader.GetString(7));
        return new ComputedDefinitionSnapshotRecord(
            reader.GetGuid(0),
            reader.GetGuid(1),
            reader.GetString(2),
            reader.GetString(3),
            reader.GetInt32(4),
            reader.GetString(5),
            reader.GetString(6),
            snapshotDocument.RootElement.Clone(),
            reader.GetFieldValue<DateTimeOffset>(8));
    }

    public async Task<IReadOnlyList<StoredDefinitionRecord>> ListLatestPublishedAsync(
        string applicationId,
        string? definitionType = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(applicationId);

        const string sql = $"""
            SELECT DISTINCT ON (d.definition_type, d.definition_code) {VersionSelectColumns}
            {VersionSelectFrom}
            WHERE a.application_code = @application_code
              AND dv.status = 'published'
              AND (@definition_type IS NULL OR d.definition_type = @definition_type)
            ORDER BY d.definition_type ASC, d.definition_code ASC, dv.version DESC
            """;

        await using var connection = await _connections.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = new NpgsqlCommand(sql, connection);
        command.Parameters.Add(new NpgsqlParameter("application_code", NpgsqlDbType.Varchar)
        {
            Value = applicationId
        });
        command.AddNullableText("definition_type", definitionType);

        return await ReadListAsync(command, cancellationToken).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<StoredDefinitionRecord>> ListAsync(
        string applicationId,
        string? definitionType = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(applicationId);

        const string sql = $"""
            SELECT {VersionSelectColumns}
            {VersionSelectFrom}
            WHERE a.application_code = @application_code
              AND dv.version = d.current_version
              AND (@definition_type IS NULL OR d.definition_type = @definition_type)
            ORDER BY d.definition_type ASC, d.definition_code ASC
            """;

        await using var connection = await _connections.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = new NpgsqlCommand(sql, connection);
        command.Parameters.Add(new NpgsqlParameter("application_code", NpgsqlDbType.Varchar)
        {
            Value = applicationId
        });
        command.AddNullableText("definition_type", definitionType);

        return await ReadListAsync(command, cancellationToken).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<StoredDefinitionRecord>> ListVersionsAsync(
        string applicationId,
        string definitionType,
        string definitionId,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(applicationId);
        ArgumentException.ThrowIfNullOrWhiteSpace(definitionType);
        ArgumentException.ThrowIfNullOrWhiteSpace(definitionId);

        const string sql = $"""
            SELECT {VersionSelectColumns}
            {VersionSelectFrom}
            WHERE a.application_code = @application_code
              AND d.definition_type = @definition_type
              AND d.definition_code = @definition_code
            ORDER BY dv.version ASC
            """;

        await using var connection = await _connections.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = new NpgsqlCommand(sql, connection);
        command.Parameters.Add(new NpgsqlParameter("application_code", NpgsqlDbType.Varchar)
        {
            Value = applicationId
        });
        command.Parameters.Add(new NpgsqlParameter("definition_type", NpgsqlDbType.Varchar)
        {
            Value = definitionType
        });
        command.Parameters.Add(new NpgsqlParameter("definition_code", NpgsqlDbType.Varchar)
        {
            Value = definitionId
        });

        return await ReadListAsync(command, cancellationToken).ConfigureAwait(false);
    }

    public async Task<StoredDefinitionRecord> CreateAsync(
        DefinitionDocument definition,
        string contentHash,
        Guid? createdBy,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(definition);
        ArgumentException.ThrowIfNullOrWhiteSpace(contentHash);
        ValidateDocument(definition);

        if (definition.DefinitionVersion != 1)
        {
            throw DefinitionDomainException.Unprocessable(
                DiagnosticCode.DefinitionVersionInvalid,
                $"A new definition must start at version 1, but received version {definition.DefinitionVersion}.");
        }

        await using var connection = await _connections.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);

        var applicationDbId = await FindApplicationDbIdAsync(connection, transaction, definition.ApplicationId, cancellationToken)
            .ConfigureAwait(false);
        if (applicationDbId is null)
        {
            throw DefinitionDomainException.NotFound(
                DiagnosticCode.ApplicationNotFound,
                $"Application '{definition.ApplicationId}' was not found.");
        }

        var definitionDbId = Guid.NewGuid();
        var versionId = Guid.NewGuid();
        var normalized = WithVersion(definition, 1);

        await InsertDefinitionAsync(
            connection,
            transaction,
            definitionDbId,
            applicationDbId.Value,
            normalized,
            createdBy,
            cancellationToken).ConfigureAwait(false);

        await InsertVersionAsync(
            connection,
            transaction,
            versionId,
            definitionDbId,
            version: 1,
            baseVersion: null,
            normalized,
            contentHash,
            DefinitionLifecycleStatus.Draft,
            createdBy,
            cancellationToken).ConfigureAwait(false);

        var record = await GetVersionByIdAsync(connection, transaction, versionId, cancellationToken).ConfigureAwait(false)
            ?? throw new InvalidOperationException("Created definition version could not be read back.");

        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        return record;
    }

    public async Task<StoredDefinitionRecord> CreateVersionAsync(
        DefinitionDocument definition,
        int expectedBaseVersion,
        string contentHash,
        Guid? createdBy,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(definition);
        ArgumentException.ThrowIfNullOrWhiteSpace(contentHash);
        ValidateDocument(definition);

        if (expectedBaseVersion < 1)
        {
            throw DefinitionDomainException.Unprocessable(
                DiagnosticCode.DefinitionVersionInvalid,
                $"Expected base version must be >= 1, but received {expectedBaseVersion}.");
        }

        await using var connection = await _connections.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);

        // Lock the definition master row so concurrent version creation is serialized.
        Guid definitionDbId;
        const string lockSql = """
            SELECT d.id
            FROM definition.definition d
            JOIN definition.application a ON a.id = d.application_id
            WHERE a.application_code = @application_code
              AND d.definition_type = @definition_type
              AND d.definition_code = @definition_code
            FOR UPDATE OF d
            """;

        await using (var lockCommand = new NpgsqlCommand(lockSql, connection, transaction))
        {
            lockCommand.Parameters.Add(new NpgsqlParameter("application_code", NpgsqlDbType.Varchar)
            {
                Value = definition.ApplicationId
            });
            lockCommand.Parameters.Add(new NpgsqlParameter("definition_type", NpgsqlDbType.Varchar)
            {
                Value = definition.DefinitionType
            });
            lockCommand.Parameters.Add(new NpgsqlParameter("definition_code", NpgsqlDbType.Varchar)
            {
                Value = definition.DefinitionId
            });

            var locked = await lockCommand.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
            if (locked is null || locked is DBNull)
            {
                throw DefinitionDomainException.NotFound(
                    DiagnosticCode.DefinitionNotFound,
                    $"Definition '{definition.ApplicationId}/{definition.DefinitionType}/{definition.DefinitionId}' was not found.");
            }

            definitionDbId = (Guid)locked;
        }

        // definition_version is the authoritative source of the current maximum version.
        int maxVersion;
        const string maxVersionSql = """
            SELECT COALESCE(MAX(version), 0)
            FROM definition.definition_version
            WHERE definition_id = @definition_id
            """;
        await using (var maxCommand = new NpgsqlCommand(maxVersionSql, connection, transaction))
        {
            maxCommand.Parameters.Add(new NpgsqlParameter("definition_id", NpgsqlDbType.Uuid)
            {
                Value = definitionDbId
            });
            var maxResult = await maxCommand.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
            maxVersion = Convert.ToInt32(maxResult, System.Globalization.CultureInfo.InvariantCulture);
        }

        if (expectedBaseVersion != maxVersion)
        {
            throw DefinitionDomainException.Conflict(
                DiagnosticCode.DefinitionVersionConflict,
                $"Expected base version {expectedBaseVersion} does not match the latest version {maxVersion}.");
        }

        var newVersion = maxVersion + 1;
        var versionId = Guid.NewGuid();
        var normalized = WithVersion(definition, newVersion);

        try
        {
            await InsertVersionAsync(
                connection,
                transaction,
                versionId,
                definitionDbId,
                newVersion,
                maxVersion,
                normalized,
                contentHash,
                DefinitionLifecycleStatus.Draft,
                createdBy,
                cancellationToken).ConfigureAwait(false);
        }
        catch (PostgresException exception) when (exception.SqlState == PostgresErrorCodes.UniqueViolation)
        {
            throw DefinitionDomainException.Conflict(
                DiagnosticCode.DefinitionVersionConflict,
                $"Version {newVersion} already exists for definition '{definition.DefinitionId}'.");
        }

        const string updatePointerSql = """
            UPDATE definition.definition
            SET current_version = @current_version,
                modified_at = now(),
                modified_by = @modified_by
            WHERE id = @definition_id
            """;
        await using (var updateCommand = new NpgsqlCommand(updatePointerSql, connection, transaction))
        {
            updateCommand.Parameters.Add(new NpgsqlParameter("current_version", NpgsqlDbType.Integer)
            {
                Value = newVersion
            });
            updateCommand.AddNullableUuid("modified_by", createdBy);
            updateCommand.Parameters.Add(new NpgsqlParameter("definition_id", NpgsqlDbType.Uuid)
            {
                Value = definitionDbId
            });
            await updateCommand.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        var record = await GetVersionByIdAsync(connection, transaction, versionId, cancellationToken).ConfigureAwait(false)
            ?? throw new InvalidOperationException("Created definition version could not be read back.");

        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        return record;
    }

    public Task<StoredDefinitionRecord> UpdateStatusAsync(
        string applicationId,
        string definitionType,
        string definitionId,
        int version,
        string targetStatus,
        CancellationToken cancellationToken = default) =>
        UpdateStatusCoreAsync(
            applicationId, definitionType, definitionId, version, targetStatus, null, cancellationToken);

    public Task<StoredDefinitionRecord> PublishWithComputedSnapshotAsync(
        string applicationId,
        string definitionType,
        string definitionId,
        int version,
        ComputedDefinitionSnapshotWriteRequest? snapshot,
        CancellationToken cancellationToken = default) =>
        UpdateStatusCoreAsync(
            applicationId,
            definitionType,
            definitionId,
            version,
            DefinitionLifecycleStatus.Published,
            snapshot,
            cancellationToken);

    private async Task<StoredDefinitionRecord> UpdateStatusCoreAsync(
        string applicationId,
        string definitionType,
        string definitionId,
        int version,
        string targetStatus,
        ComputedDefinitionSnapshotWriteRequest? snapshot,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(applicationId);
        ArgumentException.ThrowIfNullOrWhiteSpace(definitionType);
        ArgumentException.ThrowIfNullOrWhiteSpace(definitionId);
        ArgumentException.ThrowIfNullOrWhiteSpace(targetStatus);

        if (!IsKnownStatus(targetStatus))
        {
            throw DefinitionDomainException.Unprocessable(
                DiagnosticCode.DefinitionVersionInvalid,
                $"Unknown lifecycle status '{targetStatus}'.");
        }

        await using var connection = await _connections.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);

        // Serialize lifecycle transitions with concurrent version creation by locking the
        // definition master row first (same lock order as CreateVersionAsync).
        const string lockDefinitionSql = """
            SELECT d.id
            FROM definition.definition d
            JOIN definition.application a ON a.id = d.application_id
            WHERE a.application_code = @application_code
              AND d.definition_type = @definition_type
              AND d.definition_code = @definition_code
            FOR UPDATE OF d
            """;
        await using (var lockDefinitionCommand = new NpgsqlCommand(lockDefinitionSql, connection, transaction))
        {
            lockDefinitionCommand.Parameters.Add(new NpgsqlParameter("application_code", NpgsqlDbType.Varchar)
            {
                Value = applicationId
            });
            lockDefinitionCommand.Parameters.Add(new NpgsqlParameter("definition_type", NpgsqlDbType.Varchar)
            {
                Value = definitionType
            });
            lockDefinitionCommand.Parameters.Add(new NpgsqlParameter("definition_code", NpgsqlDbType.Varchar)
            {
                Value = definitionId
            });

            var lockedDefinition = await lockDefinitionCommand.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
            if (lockedDefinition is null || lockedDefinition is DBNull)
            {
                throw DefinitionDomainException.NotFound(
                    DiagnosticCode.DefinitionNotFound,
                    $"Definition version '{applicationId}/{definitionType}/{definitionId}@{version}' was not found.");
            }
        }

        const string selectSql = """
            SELECT dv.id, dv.status, d.id
            FROM definition.definition_version dv
            JOIN definition.definition d ON d.id = dv.definition_id
            JOIN definition.application a ON a.id = d.application_id
            WHERE a.application_code = @application_code
              AND d.definition_type = @definition_type
              AND d.definition_code = @definition_code
              AND dv.version = @version
            FOR UPDATE OF dv
            """;

        Guid versionId;
        Guid definitionDbId;
        string currentStatus;
        await using (var selectCommand = new NpgsqlCommand(selectSql, connection, transaction))
        {
            selectCommand.Parameters.Add(new NpgsqlParameter("application_code", NpgsqlDbType.Varchar)
            {
                Value = applicationId
            });
            selectCommand.Parameters.Add(new NpgsqlParameter("definition_type", NpgsqlDbType.Varchar)
            {
                Value = definitionType
            });
            selectCommand.Parameters.Add(new NpgsqlParameter("definition_code", NpgsqlDbType.Varchar)
            {
                Value = definitionId
            });
            selectCommand.Parameters.Add(new NpgsqlParameter("version", NpgsqlDbType.Integer)
            {
                Value = version
            });

            await using var reader = await selectCommand.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                throw DefinitionDomainException.NotFound(
                    DiagnosticCode.DefinitionNotFound,
                    $"Definition version '{applicationId}/{definitionType}/{definitionId}@{version}' was not found.");
            }

            versionId = reader.GetGuid(0);
            currentStatus = reader.GetString(1);
            definitionDbId = reader.GetGuid(2);
        }

        if (!IsAllowedTransition(currentStatus, targetStatus))
        {
            throw DefinitionDomainException.Conflict(
                DiagnosticCode.DefinitionVersionImmutable,
                $"Status transition '{currentStatus}' -> '{targetStatus}' is not allowed for definition '{definitionId}' version {version}.");
        }

        const string updateSql = """
            UPDATE definition.definition_version
            SET status = @target_status,
                validated_at = CASE WHEN @target_status = 'validated' THEN now() ELSE validated_at END,
                published_at = CASE WHEN @target_status = 'published' THEN now() ELSE published_at END
            WHERE id = @version_id
            """;

        try
        {
            await using var updateCommand = new NpgsqlCommand(updateSql, connection, transaction);
            updateCommand.Parameters.Add(new NpgsqlParameter("target_status", NpgsqlDbType.Varchar)
            {
                Value = targetStatus
            });
            updateCommand.Parameters.Add(new NpgsqlParameter("version_id", NpgsqlDbType.Uuid)
            {
                Value = versionId
            });
            await updateCommand.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (PostgresException exception) when (exception.SqlState.StartsWith("23", StringComparison.Ordinal))
        {
            // Database immutability trigger rejected the mutation.
            throw DefinitionDomainException.Conflict(
                DiagnosticCode.DefinitionVersionImmutable,
                $"Definition '{definitionId}' version {version} is immutable and cannot transition to '{targetStatus}'.");
        }

        if (snapshot is not null)
        {
            if (!string.Equals(targetStatus, DefinitionLifecycleStatus.Published, StringComparison.Ordinal)
                || snapshot.SnapshotId == Guid.Empty
                || string.IsNullOrWhiteSpace(snapshot.SchemaVersion)
                || !System.Text.RegularExpressions.Regex.IsMatch(
                    snapshot.SnapshotHash,
                    "^sha256:[a-f0-9]{64}$",
                    System.Text.RegularExpressions.RegexOptions.CultureInvariant)
                || snapshot.Snapshot.ValueKind != JsonValueKind.Object
                || !string.Equals(
                    SnapshotHasher.ComputeSha256(snapshot.Snapshot),
                    snapshot.SnapshotHash,
                    StringComparison.Ordinal))
            {
                throw new ArgumentException("Computed definition snapshot publication payload is invalid.", nameof(snapshot));
            }

            const string insertSnapshotSql = """
                INSERT INTO definition.computed_definition_snapshot
                    (snapshot_id, definition_version_id, schema_version, snapshot_hash, snapshot)
                VALUES
                    (@snapshot_id, @definition_version_id, @schema_version, @snapshot_hash, @snapshot)
                """;
            await using var insertSnapshot = new NpgsqlCommand(insertSnapshotSql, connection, transaction);
            insertSnapshot.Parameters.Add(new NpgsqlParameter("snapshot_id", NpgsqlDbType.Uuid)
            {
                Value = snapshot.SnapshotId
            });
            insertSnapshot.Parameters.Add(new NpgsqlParameter("definition_version_id", NpgsqlDbType.Uuid)
            {
                Value = versionId
            });
            insertSnapshot.Parameters.Add(new NpgsqlParameter("schema_version", NpgsqlDbType.Varchar)
            {
                Value = snapshot.SchemaVersion
            });
            insertSnapshot.Parameters.Add(new NpgsqlParameter("snapshot_hash", NpgsqlDbType.Varchar)
            {
                Value = snapshot.SnapshotHash
            });
            insertSnapshot.Parameters.Add(new NpgsqlParameter("snapshot", NpgsqlDbType.Jsonb)
            {
                Value = snapshot.Snapshot.GetRawText()
            });
            await insertSnapshot.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        const string touchDefinitionSql = """
            UPDATE definition.definition
            SET modified_at = now()
            WHERE id = @definition_id
            """;
        await using (var touchCommand = new NpgsqlCommand(touchDefinitionSql, connection, transaction))
        {
            touchCommand.Parameters.Add(new NpgsqlParameter("definition_id", NpgsqlDbType.Uuid)
            {
                Value = definitionDbId
            });
            await touchCommand.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        var record = await GetVersionByIdAsync(connection, transaction, versionId, cancellationToken).ConfigureAwait(false)
            ?? throw new InvalidOperationException("Updated definition version could not be read back.");

        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        return record;
    }

    public async Task<IReadOnlyList<StoredDefinitionRecord>> ImportPackageAtomicAsync(
        ApplicationRecord application,
        IReadOnlyList<(DefinitionDocument Document, string ContentHash)> definitions,
        Guid? createdBy,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(application);
        ArgumentNullException.ThrowIfNull(definitions);
        ArgumentException.ThrowIfNullOrWhiteSpace(application.ApplicationCode);
        ArgumentException.ThrowIfNullOrWhiteSpace(application.DisplayName);

        await using var connection = await _connections.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);

        var applicationDbId = await EnsureApplicationAsync(connection, transaction, application, createdBy, cancellationToken)
            .ConfigureAwait(false);

        var versionIds = new List<Guid>(definitions.Count);
        foreach (var (document, contentHash) in definitions)
        {
            ArgumentNullException.ThrowIfNull(document);
            ArgumentException.ThrowIfNullOrWhiteSpace(contentHash);
            ValidateDocument(document);

            if (!string.Equals(document.ApplicationId, application.ApplicationCode, StringComparison.Ordinal))
            {
                throw DefinitionDomainException.Unprocessable(
                    DiagnosticCode.ApplicationContextMismatch,
                    $"Definition '{document.DefinitionId}' belongs to application '{document.ApplicationId}' but package targets '{application.ApplicationCode}'.");
            }

            if (document.DefinitionVersion != 1)
            {
                throw DefinitionDomainException.Unprocessable(
                    DiagnosticCode.DefinitionVersionInvalid,
                    $"Definition '{document.DefinitionId}' must start at version 1 in a package import, but received version {document.DefinitionVersion}.");
            }

            var definitionDbId = Guid.NewGuid();
            var versionId = Guid.NewGuid();
            var normalized = WithVersion(document, 1);

            await InsertDefinitionAsync(
                connection,
                transaction,
                definitionDbId,
                applicationDbId,
                normalized,
                createdBy,
                cancellationToken).ConfigureAwait(false);

            await InsertVersionAsync(
                connection,
                transaction,
                versionId,
                definitionDbId,
                version: 1,
                baseVersion: null,
                normalized,
                contentHash,
                DefinitionLifecycleStatus.Draft,
                createdBy,
                cancellationToken).ConfigureAwait(false);

            versionIds.Add(versionId);
        }

        var records = new List<StoredDefinitionRecord>(versionIds.Count);
        foreach (var versionId in versionIds)
        {
            var record = await GetVersionByIdAsync(connection, transaction, versionId, cancellationToken).ConfigureAwait(false)
                ?? throw new InvalidOperationException("Imported definition version could not be read back.");
            records.Add(record);
        }

        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        return records;
    }

    private static void ValidateDocument(DefinitionDocument definition)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(definition.DefinitionId);
        ArgumentException.ThrowIfNullOrWhiteSpace(definition.DefinitionType);
        ArgumentException.ThrowIfNullOrWhiteSpace(definition.SchemaVersion);
        ArgumentException.ThrowIfNullOrWhiteSpace(definition.ApplicationId);

        if (!DefinitionContractConstants.SupportedDefinitionTypes.Contains(definition.DefinitionType))
        {
            throw DefinitionDomainException.Unprocessable(
                DiagnosticCode.DefinitionTypeUnsupported,
                $"Definition type '{definition.DefinitionType}' is not supported.");
        }
    }

    private static bool IsKnownStatus(string status) =>
        status is DefinitionLifecycleStatus.Draft
            or DefinitionLifecycleStatus.Validated
            or DefinitionLifecycleStatus.Published
            or DefinitionLifecycleStatus.Deprecated;

    private static bool IsAllowedTransition(string currentStatus, string targetStatus) =>
        (currentStatus == DefinitionLifecycleStatus.Draft &&
            targetStatus is DefinitionLifecycleStatus.Validated or DefinitionLifecycleStatus.Published)
        || (currentStatus == DefinitionLifecycleStatus.Validated &&
            targetStatus == DefinitionLifecycleStatus.Published)
        || (currentStatus == DefinitionLifecycleStatus.Published &&
            targetStatus == DefinitionLifecycleStatus.Deprecated);

    private static DefinitionDocument WithVersion(DefinitionDocument definition, int version) => new()
    {
        DefinitionId = definition.DefinitionId,
        DefinitionType = definition.DefinitionType,
        SchemaVersion = definition.SchemaVersion,
        DefinitionVersion = version,
        ApplicationId = definition.ApplicationId,
        Name = definition.Name,
        Description = definition.Description,
        Content = definition.Content,
        Extensions = definition.Extensions
    };

    private static void AddDefinitionKeyParameters(
        NpgsqlCommand command,
        string applicationCode,
        string definitionType,
        string definitionCode)
    {
        command.Parameters.Add(new NpgsqlParameter("application_code", NpgsqlDbType.Varchar)
        {
            Value = applicationCode
        });
        command.Parameters.Add(new NpgsqlParameter("definition_type", NpgsqlDbType.Varchar)
        {
            Value = definitionType
        });
        command.Parameters.Add(new NpgsqlParameter("definition_code", NpgsqlDbType.Varchar)
        {
            Value = definitionCode
        });
    }

    private static async Task<Guid?> FindApplicationDbIdAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        string applicationCode,
        CancellationToken cancellationToken)
    {
        const string sql = """
            SELECT id
            FROM definition.application
            WHERE application_code = @application_code
            LIMIT 1
            """;

        await using var command = new NpgsqlCommand(sql, connection, transaction);
        command.Parameters.Add(new NpgsqlParameter("application_code", NpgsqlDbType.Varchar)
        {
            Value = applicationCode
        });

        var result = await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
        return result is Guid id ? id : null;
    }

    private static async Task<Guid> EnsureApplicationAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        ApplicationRecord application,
        Guid? createdBy,
        CancellationToken cancellationToken)
    {
        var existingId = await FindApplicationDbIdAsync(connection, transaction, application.ApplicationCode, cancellationToken)
            .ConfigureAwait(false);
        if (existingId is not null)
        {
            return existingId.Value;
        }

        const string insertSql = """
            INSERT INTO definition.application
                (id, application_code, display_name, description, status, created_by)
            VALUES
                (@id, @application_code, @display_name, @description, 'active', @created_by)
            """;

        var id = application.Id == Guid.Empty ? Guid.NewGuid() : application.Id;
        try
        {
            await using var command = new NpgsqlCommand(insertSql, connection, transaction);
            command.Parameters.Add(new NpgsqlParameter("id", NpgsqlDbType.Uuid) { Value = id });
            command.Parameters.Add(new NpgsqlParameter("application_code", NpgsqlDbType.Varchar)
            {
                Value = application.ApplicationCode
            });
            command.Parameters.Add(new NpgsqlParameter("display_name", NpgsqlDbType.Varchar)
            {
                Value = application.DisplayName
            });
            command.AddNullableText("description", application.Description);
            command.AddNullableUuid("created_by", createdBy);

            await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            return id;
        }
        catch (PostgresException exception) when (exception.SqlState == PostgresErrorCodes.UniqueViolation)
        {
            throw DefinitionDomainException.Conflict(
                DiagnosticCode.ApplicationIdDuplicate,
                $"Application '{application.ApplicationCode}' already exists.");
        }
    }

    private static async Task InsertDefinitionAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        Guid definitionDbId,
        Guid applicationDbId,
        DefinitionDocument definition,
        Guid? createdBy,
        CancellationToken cancellationToken)
    {
        const string sql = """
            INSERT INTO definition.definition
                (id, application_id, definition_type, definition_code, current_version, created_by)
            VALUES
                (@id, @application_id, @definition_type, @definition_code, 1, @created_by)
            """;

        try
        {
            await using var command = new NpgsqlCommand(sql, connection, transaction);
            command.Parameters.Add(new NpgsqlParameter("id", NpgsqlDbType.Uuid) { Value = definitionDbId });
            command.Parameters.Add(new NpgsqlParameter("application_id", NpgsqlDbType.Uuid)
            {
                Value = applicationDbId
            });
            command.Parameters.Add(new NpgsqlParameter("definition_type", NpgsqlDbType.Varchar)
            {
                Value = definition.DefinitionType
            });
            command.Parameters.Add(new NpgsqlParameter("definition_code", NpgsqlDbType.Varchar)
            {
                Value = definition.DefinitionId
            });
            command.AddNullableUuid("created_by", createdBy);

            await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (PostgresException exception) when (exception.SqlState == PostgresErrorCodes.UniqueViolation)
        {
            throw DefinitionDomainException.Conflict(
                DiagnosticCode.DefinitionAlreadyExists,
                $"Definition '{definition.ApplicationId}/{definition.DefinitionType}/{definition.DefinitionId}' already exists.");
        }
    }

    private static async Task InsertVersionAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        Guid versionId,
        Guid definitionDbId,
        int version,
        int? baseVersion,
        DefinitionDocument definition,
        string contentHash,
        string status,
        Guid? createdBy,
        CancellationToken cancellationToken)
    {
        const string sql = """
            INSERT INTO definition.definition_version
                (id, definition_id, version, schema_version, status, base_version, content, content_hash, created_by)
            VALUES
                (@id, @definition_id, @version, @schema_version, @status, @base_version, @content, @content_hash, @created_by)
            """;

        var contentJson = JsonSerializer.Serialize(definition, SerializerOptions);

        await using var command = new NpgsqlCommand(sql, connection, transaction);
        command.Parameters.Add(new NpgsqlParameter("id", NpgsqlDbType.Uuid) { Value = versionId });
        command.Parameters.Add(new NpgsqlParameter("definition_id", NpgsqlDbType.Uuid)
        {
            Value = definitionDbId
        });
        command.Parameters.Add(new NpgsqlParameter("version", NpgsqlDbType.Integer) { Value = version });
        command.Parameters.Add(new NpgsqlParameter("schema_version", NpgsqlDbType.Varchar)
        {
            Value = definition.SchemaVersion
        });
        command.Parameters.Add(new NpgsqlParameter("status", NpgsqlDbType.Varchar) { Value = status });
        command.AddNullableInt32("base_version", baseVersion);
        command.Parameters.Add(new NpgsqlParameter("content", NpgsqlDbType.Jsonb) { Value = contentJson });
        command.Parameters.Add(new NpgsqlParameter("content_hash", NpgsqlDbType.Varchar)
        {
            Value = contentHash
        });
        command.AddNullableUuid("created_by", createdBy);

        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    private static async Task<StoredDefinitionRecord?> GetVersionByIdAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        Guid versionId,
        CancellationToken cancellationToken)
    {
        const string sql = $"""
            SELECT {VersionSelectColumns}
            {VersionSelectFrom}
            WHERE dv.id = @version_id
            LIMIT 1
            """;

        await using var command = new NpgsqlCommand(sql, connection, transaction);
        command.Parameters.Add(new NpgsqlParameter("version_id", NpgsqlDbType.Uuid) { Value = versionId });

        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        return await reader.ReadAsync(cancellationToken).ConfigureAwait(false)
            ? Map(reader)
            : null;
    }

    private static async Task<IReadOnlyList<StoredDefinitionRecord>> ReadListAsync(
        NpgsqlCommand command,
        CancellationToken cancellationToken)
    {
        var results = new List<StoredDefinitionRecord>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            results.Add(Map(reader));
        }

        return results;
    }

    private static StoredDefinitionRecord Map(NpgsqlDataReader reader)
    {
        var contentJson = reader.GetString(10);
        var document = JsonSerializer.Deserialize<DefinitionDocument>(contentJson, SerializerOptions)
            ?? throw new InvalidOperationException("Stored definition content could not be deserialized.");

        return new StoredDefinitionRecord(
            Id: reader.GetGuid(0),
            ApplicationDbId: reader.GetGuid(1),
            ApplicationId: reader.GetString(2),
            DefinitionId: reader.GetString(3),
            DefinitionType: reader.GetString(4),
            Version: reader.GetInt32(5),
            BaseVersion: reader.GetNullableInt32(6),
            SchemaVersion: reader.GetString(7),
            Status: reader.GetString(8),
            ContentHash: reader.GetString(9),
            Document: document,
            CreatedAt: reader.ReadUtcDateTimeOffset(11),
            CreatedBy: reader.GetNullableGuid(12),
            ValidatedAt: reader.ReadNullableUtcDateTimeOffset(13),
            PublishedAt: reader.ReadNullableUtcDateTimeOffset(14));
    }
}
