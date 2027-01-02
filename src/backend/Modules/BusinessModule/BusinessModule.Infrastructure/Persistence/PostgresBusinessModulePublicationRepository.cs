using System.Text.Json;
using LowCodePlatform.BusinessModule.Contracts;
using Npgsql;
using NpgsqlTypes;

namespace LowCodePlatform.BusinessModule.Infrastructure.Persistence;

/// <summary>
/// Persists immutable BusinessModule publication snapshots and the independent mutable
/// activation pointer. Publication requires a Ready module version; activation never mutates
/// a publication snapshot and is guarded by an expected activation revision.
/// </summary>
public sealed class PostgresBusinessModulePublicationRepository : IBusinessModulePublicationRepository
{
    private readonly Func<CancellationToken, Task<NpgsqlConnection>> _openConnection;

    public PostgresBusinessModulePublicationRepository(LowCodePlatform.Infrastructure.PostgresConnectionFactory factory)
    {
        ArgumentNullException.ThrowIfNull(factory);
        _openConnection = factory.OpenConnectionAsync;
    }

    public PostgresBusinessModulePublicationRepository(string connectionString)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionString);
        _openConnection = async cancellationToken =>
        {
            var connection = new NpgsqlConnection(connectionString);
            await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
            return connection;
        };
    }

    public async Task<BusinessModulePublishedSnapshotRecord> PublishAsync(
        BusinessModulePublicationWriteRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentException.ThrowIfNullOrWhiteSpace(request.ApplicationCode);
        ArgumentException.ThrowIfNullOrWhiteSpace(request.ModuleCode);
        if (request.PublicationId == Guid.Empty) throw new ArgumentException("PublicationId is required.", nameof(request));
        if (request.ModuleVersion < 1) throw new ArgumentOutOfRangeException(nameof(request.ModuleVersion));
        if (request.ExpectedDraftRevision < 1 || request.ExpectedDraftRevision > int.MaxValue)
            throw new ArgumentOutOfRangeException(nameof(request.ExpectedDraftRevision));
        if (request.Snapshot.ValueKind != JsonValueKind.Object)
            throw new ArgumentException("Publication snapshot must be a JSON object.", nameof(request));
        if (!IsSha256(request.ContentHash) || !IsSha256(request.ArtifactHash))
            throw new ArgumentException("Publication hashes must use sha256:<64 lowercase hex> format.", nameof(request));
        ArgumentException.ThrowIfNullOrWhiteSpace(request.DefinitionSchemaVersion);
        ArgumentException.ThrowIfNullOrWhiteSpace(request.CompilerVersion);

        await using var connection = await _openConnection(cancellationToken).ConfigureAwait(false);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);

        Guid moduleId;
        string status;
        long revision;
        string contentHash;
        await using (var read = new NpgsqlCommand(
            """
            SELECT m.id, mv.status, mv.draft_revision, mv.content_hash
            FROM business_module.module m
            JOIN business_module.module_version mv ON mv.module_id = m.id
            WHERE m.application_code = @application_code
              AND m.module_code = @module_code
              AND mv.module_version = @module_version
            FOR UPDATE OF m, mv
            """,
            connection,
            transaction))
        {
            read.Parameters.AddWithValue("application_code", request.ApplicationCode);
            read.Parameters.AddWithValue("module_code", request.ModuleCode);
            read.Parameters.AddWithValue("module_version", request.ModuleVersion);
            await using var reader = await read.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                throw new BusinessModulePublicationConcurrencyException("The requested BusinessModule version does not exist.");
            moduleId = reader.GetGuid(0);
            status = reader.GetString(1);
            revision = reader.GetInt32(2);
            contentHash = reader.GetString(3);
        }

        if (!string.Equals(status, "Ready", StringComparison.Ordinal)
            || revision != request.ExpectedDraftRevision
            || !string.Equals(contentHash, request.ContentHash, StringComparison.Ordinal))
        {
            throw new BusinessModulePublicationConcurrencyException(
                "BusinessModule version is not Ready or its revision/content hash has changed.");
        }

        var publishedAt = DateTimeOffset.UtcNow;
        await using (var publish = new NpgsqlCommand(
            """
            UPDATE business_module.module_version
            SET status = 'Published',
                publication_id = @publication_id,
                artifact_hash = @artifact_hash,
                published_at = @published_at,
                modified_at = @published_at
            WHERE module_id = @module_id
              AND module_version = @module_version
              AND status = 'Ready'
              AND draft_revision = @expected_revision
              AND content_hash = @content_hash
            """,
            connection,
            transaction))
        {
            publish.Parameters.AddWithValue("publication_id", request.PublicationId);
            publish.Parameters.AddWithValue("artifact_hash", request.ArtifactHash);
            publish.Parameters.AddWithValue("published_at", publishedAt);
            publish.Parameters.AddWithValue("module_id", moduleId);
            publish.Parameters.AddWithValue("module_version", request.ModuleVersion);
            publish.Parameters.AddWithValue("expected_revision", request.ExpectedDraftRevision);
            publish.Parameters.AddWithValue("content_hash", request.ContentHash);
            if (await publish.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) != 1)
                throw new BusinessModulePublicationConcurrencyException("BusinessModule publication lost its optimistic concurrency check.");
        }

        await using (var insert = new NpgsqlCommand(
            """
            INSERT INTO business_module.publication_snapshot
                (publication_id, module_id, module_version, schema_version, compiler_version,
                 content_hash, artifact_hash, snapshot, published_at, published_by)
            VALUES
                (@publication_id, @module_id, @module_version, @schema_version, @compiler_version,
                 @content_hash, @artifact_hash, @snapshot, @published_at, @published_by)
            """,
            connection,
            transaction))
        {
            insert.Parameters.AddWithValue("publication_id", request.PublicationId);
            insert.Parameters.AddWithValue("module_id", moduleId);
            insert.Parameters.AddWithValue("module_version", request.ModuleVersion);
            insert.Parameters.AddWithValue("schema_version", request.DefinitionSchemaVersion);
            insert.Parameters.AddWithValue("compiler_version", request.CompilerVersion);
            insert.Parameters.AddWithValue("content_hash", request.ContentHash);
            insert.Parameters.AddWithValue("artifact_hash", request.ArtifactHash);
            insert.Parameters.AddWithValue("snapshot", NpgsqlDbType.Jsonb, request.Snapshot.GetRawText());
            insert.Parameters.AddWithValue("published_at", publishedAt);
            insert.Parameters.AddWithValue("published_by", (object?)request.PublishedBy ?? DBNull.Value);
            await insert.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        return new BusinessModulePublishedSnapshotRecord(
            request.PublicationId,
            request.ApplicationCode,
            request.ModuleCode,
            request.ModuleVersion,
            request.DefinitionSchemaVersion,
            request.CompilerVersion,
            request.ContentHash,
            request.ArtifactHash,
            request.Snapshot.Clone(),
            publishedAt,
            request.PublishedBy);
    }

    public async Task<BusinessModuleActivationPointerRecord> ActivateAsync(
        string applicationCode,
        string moduleCode,
        Guid publicationId,
        long expectedActivationRevision,
        Guid? activatedBy,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(applicationCode);
        ArgumentException.ThrowIfNullOrWhiteSpace(moduleCode);
        if (publicationId == Guid.Empty) throw new ArgumentException("PublicationId is required.", nameof(publicationId));
        if (expectedActivationRevision < 0 || expectedActivationRevision == long.MaxValue)
            throw new ArgumentOutOfRangeException(nameof(expectedActivationRevision));

        await using var connection = await _openConnection(cancellationToken).ConfigureAwait(false);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);

        Guid moduleId;
        await using (var moduleLock = new NpgsqlCommand(
            """
            SELECT id FROM business_module.module
            WHERE application_code = @application_code AND module_code = @module_code
            FOR UPDATE
            """,
            connection,
            transaction))
        {
            moduleLock.Parameters.AddWithValue("application_code", applicationCode);
            moduleLock.Parameters.AddWithValue("module_code", moduleCode);
            var value = await moduleLock.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
            if (value is not Guid id)
                throw new BusinessModuleActivationConcurrencyException(expectedActivationRevision, null);
            moduleId = id;
        }

        long? actualRevision;
        await using (var current = new NpgsqlCommand(
            """
            SELECT activation_revision
            FROM business_module.activation_pointer
            WHERE module_id = @module_id
            FOR UPDATE
            """,
            connection,
            transaction))
        {
            current.Parameters.AddWithValue("module_id", moduleId);
            var value = await current.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
            actualRevision = value is null || value is DBNull
                ? null
                : Convert.ToInt64(value, System.Globalization.CultureInfo.InvariantCulture);
        }

        if ((actualRevision ?? 0) != expectedActivationRevision)
            throw new BusinessModuleActivationConcurrencyException(expectedActivationRevision, actualRevision);

        var activatedAt = DateTimeOffset.UtcNow;
        var nextRevision = expectedActivationRevision + 1;
        if (actualRevision is null)
        {
            await using var insert = new NpgsqlCommand(
                """
                INSERT INTO business_module.activation_pointer
                    (module_id, publication_id, activation_revision, activated_at, activated_by)
                VALUES (@module_id, @publication_id, @revision, @activated_at, @activated_by)
                """,
                connection,
                transaction);
            insert.Parameters.AddWithValue("module_id", moduleId);
            insert.Parameters.AddWithValue("publication_id", publicationId);
            insert.Parameters.AddWithValue("revision", nextRevision);
            insert.Parameters.AddWithValue("activated_at", activatedAt);
            insert.Parameters.AddWithValue("activated_by", (object?)activatedBy ?? DBNull.Value);
            await insert.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }
        else
        {
            await using var update = new NpgsqlCommand(
                """
                UPDATE business_module.activation_pointer
                SET publication_id = @publication_id,
                    activation_revision = @revision,
                    activated_at = @activated_at,
                    activated_by = @activated_by
                WHERE module_id = @module_id
                  AND activation_revision = @expected_revision
                """,
                connection,
                transaction);
            update.Parameters.AddWithValue("module_id", moduleId);
            update.Parameters.AddWithValue("publication_id", publicationId);
            update.Parameters.AddWithValue("revision", nextRevision);
            update.Parameters.AddWithValue("activated_at", activatedAt);
            update.Parameters.AddWithValue("activated_by", (object?)activatedBy ?? DBNull.Value);
            update.Parameters.AddWithValue("expected_revision", expectedActivationRevision);
            if (await update.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) != 1)
                throw new BusinessModuleActivationConcurrencyException(expectedActivationRevision, actualRevision);
        }

        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        return new BusinessModuleActivationPointerRecord(
            applicationCode, moduleCode, publicationId, nextRevision, activatedAt, activatedBy);
    }

    public async Task<BusinessModulePublishedSnapshotRecord?> GetPublicationAsync(
        Guid publicationId,
        CancellationToken cancellationToken = default)
    {
        await using var connection = await _openConnection(cancellationToken).ConfigureAwait(false);
        await using var command = new NpgsqlCommand(
            """
            SELECT p.publication_id, m.application_code, m.module_code, p.module_version,
                   p.schema_version, p.compiler_version, p.content_hash, p.artifact_hash,
                   p.snapshot::text, p.published_at, p.published_by
            FROM business_module.publication_snapshot p
            JOIN business_module.module m ON m.id = p.module_id
            WHERE p.publication_id = @publication_id
            """,
            connection);
        command.Parameters.AddWithValue("publication_id", publicationId);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false)) return null;
        using var snapshot = JsonDocument.Parse(reader.GetString(8));
        return new BusinessModulePublishedSnapshotRecord(
            reader.GetGuid(0), reader.GetString(1), reader.GetString(2), reader.GetInt32(3),
            reader.GetString(4), reader.GetString(5), reader.GetString(6), reader.GetString(7),
            snapshot.RootElement.Clone(), reader.GetFieldValue<DateTimeOffset>(9),
            reader.IsDBNull(10) ? null : reader.GetGuid(10));
    }

    public async Task<IReadOnlyList<BusinessModulePublishedSnapshotRecord>> ListPublicationsAsync(
        string applicationCode,
        string moduleCode,
        int limit = BusinessModuleContractConstants.MaxPublicationHistoryItems,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(applicationCode);
        ArgumentException.ThrowIfNullOrWhiteSpace(moduleCode);
        if (limit is < 1 or > BusinessModuleContractConstants.MaxPublicationHistoryItems)
            throw new ArgumentOutOfRangeException(nameof(limit));

        await using var connection = await _openConnection(cancellationToken).ConfigureAwait(false);
        await using var command = new NpgsqlCommand(
            """
            SELECT p.publication_id, m.application_code, m.module_code, p.module_version,
                   p.schema_version, p.compiler_version, p.content_hash, p.artifact_hash,
                   p.snapshot::text, p.published_at, p.published_by
            FROM business_module.publication_snapshot p
            JOIN business_module.module m ON m.id = p.module_id
            WHERE m.application_code = @application_code
              AND m.module_code = @module_code
            ORDER BY p.module_version DESC, p.published_at DESC, p.publication_id
            LIMIT @limit
            """,
            connection);
        command.Parameters.AddWithValue("application_code", applicationCode);
        command.Parameters.AddWithValue("module_code", moduleCode);
        command.Parameters.AddWithValue("limit", limit);

        var publications = new List<BusinessModulePublishedSnapshotRecord>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            using var snapshot = JsonDocument.Parse(reader.GetString(8));
            publications.Add(new BusinessModulePublishedSnapshotRecord(
                reader.GetGuid(0),
                reader.GetString(1),
                reader.GetString(2),
                reader.GetInt32(3),
                reader.GetString(4),
                reader.GetString(5),
                reader.GetString(6),
                reader.GetString(7),
                snapshot.RootElement.Clone(),
                reader.GetFieldValue<DateTimeOffset>(9),
                reader.IsDBNull(10) ? null : reader.GetGuid(10)));
        }

        return publications.AsReadOnly();
    }

    public async Task<BusinessModuleActivationPointerRecord?> GetActivationAsync(
        string applicationCode,
        string moduleCode,
        CancellationToken cancellationToken = default)
    {
        await using var connection = await _openConnection(cancellationToken).ConfigureAwait(false);
        await using var command = new NpgsqlCommand(
            """
            SELECT m.application_code, m.module_code, a.publication_id,
                   a.activation_revision, a.activated_at, a.activated_by
            FROM business_module.activation_pointer a
            JOIN business_module.module m ON m.id = a.module_id
            WHERE m.application_code = @application_code AND m.module_code = @module_code
            """,
            connection);
        command.Parameters.AddWithValue("application_code", applicationCode);
        command.Parameters.AddWithValue("module_code", moduleCode);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false)) return null;
        return new BusinessModuleActivationPointerRecord(
            reader.GetString(0), reader.GetString(1), reader.GetGuid(2), reader.GetInt64(3),
            reader.GetFieldValue<DateTimeOffset>(4), reader.IsDBNull(5) ? null : reader.GetGuid(5));
    }

    public async Task<BusinessModuleActivePublicationRecord?> ResolveActivePublicationAsync(
        string applicationCode,
        string moduleCode,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(applicationCode);
        ArgumentException.ThrowIfNullOrWhiteSpace(moduleCode);

        await using var connection = await _openConnection(cancellationToken).ConfigureAwait(false);
        await using var command = new NpgsqlCommand(
            """
            SELECT p.publication_id, m.application_code, m.module_code, p.module_version,
                   p.schema_version, p.compiler_version, p.content_hash, p.artifact_hash,
                   p.snapshot::text, p.published_at, p.published_by,
                   a.activation_revision, a.activated_at, a.activated_by
            FROM business_module.module m
            JOIN business_module.activation_pointer a ON a.module_id = m.id
            JOIN business_module.publication_snapshot p
              ON p.module_id = a.module_id AND p.publication_id = a.publication_id
            WHERE m.application_code = @application_code
              AND m.module_code = @module_code
            """,
            connection);
        command.Parameters.AddWithValue("application_code", applicationCode);
        command.Parameters.AddWithValue("module_code", moduleCode);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false)) return null;

        using var snapshot = JsonDocument.Parse(reader.GetString(8));
        var publication = new BusinessModulePublishedSnapshotRecord(
            reader.GetGuid(0), reader.GetString(1), reader.GetString(2), reader.GetInt32(3),
            reader.GetString(4), reader.GetString(5), reader.GetString(6), reader.GetString(7),
            snapshot.RootElement.Clone(), reader.GetFieldValue<DateTimeOffset>(9),
            reader.IsDBNull(10) ? null : reader.GetGuid(10));
        var activation = new BusinessModuleActivationPointerRecord(
            reader.GetString(1), reader.GetString(2), reader.GetGuid(0), reader.GetInt64(11),
            reader.GetFieldValue<DateTimeOffset>(12), reader.IsDBNull(13) ? null : reader.GetGuid(13));
        return new BusinessModuleActivePublicationRecord(publication, activation);
    }

    private static bool IsSha256(string value) =>
        value is { Length: 71 }
        && value.StartsWith("sha256:", StringComparison.Ordinal)
        && value.AsSpan(7).ToString().All(static character =>
            character is >= '0' and <= '9' or >= 'a' and <= 'f');
}
