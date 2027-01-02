using System.Text.Json;
using LowCodePlatform.BusinessModule.Contracts;
using LowCodePlatform.BusinessModule.Application.Services;
using LowCodePlatform.Infrastructure;
using Npgsql;
using NpgsqlTypes;

namespace LowCodePlatform.BusinessModule.Infrastructure.Persistence;

/// <summary>
/// PostgreSQL persistence for mutable BusinessModule drafts. Only the initial version is
/// creatable in this slice; published-version creation and lifecycle transitions remain gated.
/// </summary>
public sealed class PostgresBusinessModuleDraftRepository : IBusinessModuleDraftRepository
{
    private readonly Func<CancellationToken, Task<NpgsqlConnection>> _openConnection;

    public PostgresBusinessModuleDraftRepository(PostgresConnectionFactory factory)
    {
        ArgumentNullException.ThrowIfNull(factory);
        _openConnection = factory.OpenConnectionAsync;
    }

    public PostgresBusinessModuleDraftRepository(string connectionString)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionString);
        _openConnection = async cancellationToken =>
        {
            var connection = new NpgsqlConnection(connectionString);
            await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
            return connection;
        };
    }

    public async Task<BusinessModuleDraftRecord> SaveDraftAsync(
        BusinessModuleDraftWriteRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentException.ThrowIfNullOrWhiteSpace(request.ApplicationCode);
        ArgumentException.ThrowIfNullOrWhiteSpace(request.ModuleCode);
        if (request.ModuleVersion < 1) throw new ArgumentOutOfRangeException(nameof(request.ModuleVersion));
        if (request.ExpectedDraftRevision < 0 || request.ExpectedDraftRevision >= int.MaxValue)
            throw new ArgumentOutOfRangeException(nameof(request.ExpectedDraftRevision));
        if (request.Content.ValueKind != JsonValueKind.Object)
            throw new ArgumentException("BusinessModule draft content must be a JSON object.", nameof(request));
        if (!IsSha256(request.ContentHash))
            throw new ArgumentException("ContentHash must use the frozen sha256:<64 lowercase hex> format.", nameof(request));
        var canonicalHash = BusinessModuleContentHasher.Compute(request.Content);
        if (!string.Equals(canonicalHash, request.ContentHash, StringComparison.Ordinal))
            throw new ArgumentException("ContentHash does not match the canonical BusinessModule content.", nameof(request));

        await using var connection = await _openConnection(cancellationToken).ConfigureAwait(false);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);

        var candidateModuleId = Guid.NewGuid();
        await using (var ensureModule = new NpgsqlCommand(
            """
            INSERT INTO business_module.module (id, application_code, module_code, current_version)
            VALUES (@id, @application_code, @module_code, 1)
            ON CONFLICT (application_code, module_code) DO NOTHING
            """, connection, transaction))
        {
            ensureModule.Parameters.AddWithValue("id", candidateModuleId);
            ensureModule.Parameters.AddWithValue("application_code", request.ApplicationCode);
            ensureModule.Parameters.AddWithValue("module_code", request.ModuleCode);
            await ensureModule.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        Guid moduleId;
        int currentVersion;
        await using (var moduleLock = new NpgsqlCommand(
            """
            SELECT id, current_version
            FROM business_module.module
            WHERE application_code = @application_code AND module_code = @module_code
            FOR UPDATE
            """, connection, transaction))
        {
            moduleLock.Parameters.AddWithValue("application_code", request.ApplicationCode);
            moduleLock.Parameters.AddWithValue("module_code", request.ModuleCode);
            await using var reader = await moduleLock.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                throw new InvalidOperationException("BusinessModule identity row disappeared during draft save.");
            moduleId = reader.GetGuid(0);
            currentVersion = reader.GetInt32(1);
        }

        if (currentVersion != request.ModuleVersion)
            throw new BusinessModuleDraftConcurrencyException(request.ExpectedDraftRevision, null);

        var existing = await ReadDraftForUpdateAsync(connection, transaction, moduleId, request.ModuleVersion, cancellationToken)
            .ConfigureAwait(false);
        if (existing is null)
        {
            if (request.ModuleVersion != 1 || request.ExpectedDraftRevision != 0)
                throw new BusinessModuleDraftConcurrencyException(request.ExpectedDraftRevision, null);

            var created = await InsertInitialDraftAsync(connection, transaction, moduleId, request, cancellationToken)
                .ConfigureAwait(false);
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return created;
        }

        if (!string.Equals(existing.Value.Status, "Draft", StringComparison.Ordinal))
            throw new BusinessModuleDraftConcurrencyException(request.ExpectedDraftRevision, existing.Value.Revision);

        if (existing.Value.Revision != request.ExpectedDraftRevision)
            throw new BusinessModuleDraftConcurrencyException(request.ExpectedDraftRevision, existing.Value.Revision);

        const string updateSql = """
            UPDATE business_module.module_version
            SET draft_revision = draft_revision + 1,
                content = @content,
                content_hash = @content_hash,
                modified_at = now()
            WHERE module_id = @module_id
              AND module_version = @module_version
              AND status = 'Draft'
              AND draft_revision = @expected_revision
            RETURNING id, draft_revision, created_at, modified_at
            """;
        await using var update = new NpgsqlCommand(updateSql, connection, transaction);
        update.Parameters.AddWithValue("content", NpgsqlDbType.Jsonb, request.Content.GetRawText());
        update.Parameters.AddWithValue("content_hash", request.ContentHash);
        update.Parameters.AddWithValue("module_id", moduleId);
        update.Parameters.AddWithValue("module_version", request.ModuleVersion);
        update.Parameters.AddWithValue("expected_revision", request.ExpectedDraftRevision);
        await using var updateReader = await update.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        if (!await updateReader.ReadAsync(cancellationToken).ConfigureAwait(false))
            throw new BusinessModuleDraftConcurrencyException(request.ExpectedDraftRevision, existing.Value.Revision);
        var updatedId = updateReader.GetGuid(0);
        var updatedRevision = updateReader.GetInt32(1);
        var createdAt = updateReader.GetFieldValue<DateTimeOffset>(2);
        var modifiedAt = updateReader.GetFieldValue<DateTimeOffset>(3);
        await updateReader.DisposeAsync().ConfigureAwait(false);

        await using (var touch = new NpgsqlCommand(
            "UPDATE business_module.module SET modified_at = now() WHERE id = @id", connection, transaction))
        {
            touch.Parameters.AddWithValue("id", moduleId);
            await touch.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        return new BusinessModuleDraftRecord(
            updatedId, request.ApplicationCode, request.ModuleCode, request.ModuleVersion,
            "Draft", updatedRevision, request.Content.Clone(), request.ContentHash, createdAt, modifiedAt);
    }

    public async Task<BusinessModuleDraftRecord?> GetDraftAsync(
        string applicationCode,
        string moduleCode,
        int moduleVersion,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(applicationCode);
        ArgumentException.ThrowIfNullOrWhiteSpace(moduleCode);
        if (moduleVersion < 1) throw new ArgumentOutOfRangeException(nameof(moduleVersion));

        const string sql = """
            SELECT mv.id, m.application_code, m.module_code, mv.module_version, mv.status,
                   mv.draft_revision, mv.content, mv.content_hash, mv.created_at, mv.modified_at
            FROM business_module.module_version mv
            JOIN business_module.module m ON m.id = mv.module_id
            WHERE m.application_code = @application_code
              AND m.module_code = @module_code
              AND mv.module_version = @module_version
              AND mv.status = 'Draft'
            """;
        await using var connection = await _openConnection(cancellationToken).ConfigureAwait(false);
        await using var command = new NpgsqlCommand(sql, connection);
        command.Parameters.AddWithValue("application_code", applicationCode);
        command.Parameters.AddWithValue("module_code", moduleCode);
        command.Parameters.AddWithValue("module_version", moduleVersion);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        return await reader.ReadAsync(cancellationToken).ConfigureAwait(false) ? Map(reader) : null;
    }

    private static async Task<BusinessModuleDraftRecord> InsertInitialDraftAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        Guid moduleId,
        BusinessModuleDraftWriteRequest request,
        CancellationToken cancellationToken)
    {
        const string sql = """
            INSERT INTO business_module.module_version
                (id, module_id, module_version, status, draft_revision, content, content_hash)
            VALUES (@id, @module_id, 1, 'Draft', 1, @content, @content_hash)
            RETURNING id, draft_revision, created_at, modified_at
            """;
        var id = Guid.NewGuid();
        await using var command = new NpgsqlCommand(sql, connection, transaction);
        command.Parameters.AddWithValue("id", id);
        command.Parameters.AddWithValue("module_id", moduleId);
        command.Parameters.AddWithValue("content", NpgsqlDbType.Jsonb, request.Content.GetRawText());
        command.Parameters.AddWithValue("content_hash", request.ContentHash);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            throw new InvalidOperationException("BusinessModule draft insert returned no row.");
        return new BusinessModuleDraftRecord(
            reader.GetGuid(0), request.ApplicationCode, request.ModuleCode, 1, "Draft",
            reader.GetInt32(1), request.Content.Clone(), request.ContentHash,
            reader.GetFieldValue<DateTimeOffset>(2), reader.GetFieldValue<DateTimeOffset>(3));
    }

    private static async Task<(string Status, long Revision)?> ReadDraftForUpdateAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        Guid moduleId,
        int moduleVersion,
        CancellationToken cancellationToken)
    {
        const string sql = """
            SELECT id, status, draft_revision
            FROM business_module.module_version
            WHERE module_id = @module_id AND module_version = @module_version
            FOR UPDATE
            """;
        await using var command = new NpgsqlCommand(sql, connection, transaction);
        command.Parameters.AddWithValue("module_id", moduleId);
        command.Parameters.AddWithValue("module_version", moduleVersion);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false)) return null;
        return (reader.GetString(1), reader.GetInt32(2));
    }

    private static BusinessModuleDraftRecord Map(NpgsqlDataReader reader)
    {
        using var document = JsonDocument.Parse(reader.GetString(6));
        return new BusinessModuleDraftRecord(
            reader.GetGuid(0), reader.GetString(1), reader.GetString(2), reader.GetInt32(3),
            reader.GetString(4), reader.GetInt32(5), document.RootElement.Clone(),
            reader.GetString(7), reader.GetFieldValue<DateTimeOffset>(8), reader.GetFieldValue<DateTimeOffset>(9));
    }

    private static bool IsSha256(string value) =>
        value is { Length: 71 }
        && value.StartsWith("sha256:", StringComparison.Ordinal)
        && value.AsSpan(7).ToString().All(static character =>
            character is >= '0' and <= '9' or >= 'a' and <= 'f');
}
