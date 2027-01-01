using System.Text.Json;
using LowCodePlatform.BusinessData.Application.Abstractions;
using LowCodePlatform.BusinessData.Contracts;
using LowCodePlatform.BusinessData.Infrastructure.Persistence;
using LowCodePlatform.Infrastructure;
using Npgsql;
using NpgsqlTypes;

namespace LowCodePlatform.BusinessData.Infrastructure.Repositories;

/// <summary>
/// Persists immutable compiled Storage Mappings in <c>business.storage_mapping</c>.
/// All SQL is parameterized; only the status column may transition to <c>deprecated</c>.
/// </summary>
public sealed class PostgresStorageMappingRepository : IStorageMappingRepository
{
    private const string SelectColumns = """
        id, application_id, entity_id, definition_version, mapping_version,
        mapping_schema_version, compiler_version, status, mapping_hash,
        content::text, created_at, created_by
        """;

    private readonly PostgresBusinessConnectionProvider _connections;

    public PostgresStorageMappingRepository(PostgresConnectionFactory connectionFactory)
    {
        _connections = new PostgresBusinessConnectionProvider(connectionFactory);
    }

    public PostgresStorageMappingRepository(string connectionString)
    {
        _connections = new PostgresBusinessConnectionProvider(connectionString);
    }

    public async Task AcquireProvisioningLockAsync(
        Guid applicationId,
        Guid entityId,
        IBusinessDataTransactionScope transaction,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(transaction);
        await using var session = await PostgresBusinessSession.OpenAsync(_connections, transaction, cancellationToken)
            .ConfigureAwait(false);
        await using var command = new NpgsqlCommand(
            "SELECT pg_advisory_xact_lock(hashtextextended(@lock_key, 0))",
            session.Connection,
            session.Transaction);
        command.Parameters.AddWithValue(
            "lock_key",
            $"{applicationId:N}:{entityId:N}");
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task<StorageMapping?> GetByEntityAndDefinitionVersionAsync(
        Guid applicationId,
        Guid entityId,
        int definitionVersion,
        CancellationToken cancellationToken = default,
        IBusinessDataTransactionScope? transaction = null)
    {
        const string sql = $"""
            SELECT {SelectColumns}
            FROM business.storage_mapping
            WHERE application_id = @application_id
              AND entity_id = @entity_id
              AND definition_version = @definition_version
            LIMIT 1
            """;

        await using var session = await PostgresBusinessSession.OpenAsync(_connections, transaction, cancellationToken).ConfigureAwait(false);
        await using var command = new NpgsqlCommand(sql, session.Connection, session.Transaction);
        command.Parameters.Add(new NpgsqlParameter("application_id", NpgsqlDbType.Uuid) { Value = applicationId });
        command.Parameters.Add(new NpgsqlParameter("entity_id", NpgsqlDbType.Uuid) { Value = entityId });
        command.Parameters.Add(new NpgsqlParameter("definition_version", NpgsqlDbType.Integer) { Value = definitionVersion });

        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        return await reader.ReadAsync(cancellationToken).ConfigureAwait(false) ? Map(reader) : null;
    }

    public async Task<StorageMapping?> GetActiveByEntityAsync(
        Guid applicationId,
        Guid entityId,
        CancellationToken cancellationToken = default,
        IBusinessDataTransactionScope? transaction = null)
    {
        const string sql = $"""
            SELECT {SelectColumns}
            FROM business.storage_mapping
            WHERE application_id = @application_id
              AND entity_id = @entity_id
              AND status = 'active'
            ORDER BY mapping_version DESC
            LIMIT 1
            """;

        await using var session = await PostgresBusinessSession.OpenAsync(_connections, transaction, cancellationToken).ConfigureAwait(false);
        await using var command = new NpgsqlCommand(sql, session.Connection, session.Transaction);
        command.Parameters.Add(new NpgsqlParameter("application_id", NpgsqlDbType.Uuid) { Value = applicationId });
        command.Parameters.Add(new NpgsqlParameter("entity_id", NpgsqlDbType.Uuid) { Value = entityId });

        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        return await reader.ReadAsync(cancellationToken).ConfigureAwait(false) ? Map(reader) : null;
    }

    public async Task<int> GetNextMappingVersionAsync(
        Guid applicationId,
        Guid entityId,
        CancellationToken cancellationToken = default,
        IBusinessDataTransactionScope? transaction = null)
    {
        const string sql = """
            SELECT COALESCE(MAX(mapping_version), 0) + 1
            FROM business.storage_mapping
            WHERE application_id = @application_id
              AND entity_id = @entity_id
            """;

        await using var session = await PostgresBusinessSession.OpenAsync(_connections, transaction, cancellationToken).ConfigureAwait(false);
        await using var command = new NpgsqlCommand(sql, session.Connection, session.Transaction);
        command.Parameters.Add(new NpgsqlParameter("application_id", NpgsqlDbType.Uuid) { Value = applicationId });
        command.Parameters.Add(new NpgsqlParameter("entity_id", NpgsqlDbType.Uuid) { Value = entityId });

        var result = await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
        return Convert.ToInt32(result, System.Globalization.CultureInfo.InvariantCulture);
    }

    public async Task<StorageMapping> SaveAsync(
        StorageMapping mapping,
        Guid createdBy,
        CancellationToken cancellationToken = default,
        IBusinessDataTransactionScope? transaction = null)
    {
        ArgumentNullException.ThrowIfNull(mapping);

        const string sql = """
            INSERT INTO business.storage_mapping
                (id, application_id, entity_id, definition_version, mapping_version,
                 mapping_schema_version, compiler_version, status, mapping_hash, content, created_by)
            VALUES
                (@id, @application_id, @entity_id, @definition_version, @mapping_version,
                 @mapping_schema_version, @compiler_version, @status, @mapping_hash, @content, @created_by)
            """;

        await using var session = await PostgresBusinessSession.OpenAsync(_connections, transaction, cancellationToken).ConfigureAwait(false);
        try
        {
            await using var command = new NpgsqlCommand(sql, session.Connection, session.Transaction);
            command.Parameters.Add(new NpgsqlParameter("id", NpgsqlDbType.Uuid) { Value = mapping.MappingId });
            command.Parameters.Add(new NpgsqlParameter("application_id", NpgsqlDbType.Uuid) { Value = mapping.ApplicationId });
            command.Parameters.Add(new NpgsqlParameter("entity_id", NpgsqlDbType.Uuid) { Value = mapping.EntityId });
            command.Parameters.Add(new NpgsqlParameter("definition_version", NpgsqlDbType.Integer) { Value = mapping.DefinitionVersion });
            command.Parameters.Add(new NpgsqlParameter("mapping_version", NpgsqlDbType.Integer) { Value = mapping.MappingVersion });
            command.Parameters.Add(new NpgsqlParameter("mapping_schema_version", NpgsqlDbType.Varchar) { Value = mapping.MappingSchemaVersion });
            command.Parameters.Add(new NpgsqlParameter("compiler_version", NpgsqlDbType.Varchar) { Value = mapping.CompilerVersion });
            command.Parameters.Add(new NpgsqlParameter("status", NpgsqlDbType.Varchar) { Value = ToDbStatus(mapping.Status) });
            command.Parameters.Add(new NpgsqlParameter("mapping_hash", NpgsqlDbType.Varchar) { Value = mapping.MappingHash });
            command.Parameters.Add(new NpgsqlParameter("content", NpgsqlDbType.Jsonb) { Value = JsonSerializer.Serialize(mapping) });
            command.Parameters.Add(new NpgsqlParameter("created_by", NpgsqlDbType.Uuid) { Value = createdBy });
            await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            return mapping;
        }
        catch (PostgresException exception) when (exception.SqlState == PostgresErrorCodes.UniqueViolation)
        {
            throw BusinessDataException.Conflict(
                BusinessDataErrorCodes.StorageMappingVersionMismatch,
                $"A storage mapping for entity '{mapping.EntityId}' and definition version {mapping.DefinitionVersion} already exists.");
        }
    }

    public async Task DeprecateAsync(Guid mappingId, CancellationToken cancellationToken = default, IBusinessDataTransactionScope? transaction = null)
    {
        const string sql = """
            UPDATE business.storage_mapping
            SET status = 'deprecated'
            WHERE id = @id
            """;

        await using var session = await PostgresBusinessSession.OpenAsync(_connections, transaction, cancellationToken).ConfigureAwait(false);
        try
        {
            await using var command = new NpgsqlCommand(sql, session.Connection, session.Transaction);
            command.Parameters.Add(new NpgsqlParameter("id", NpgsqlDbType.Uuid) { Value = mappingId });
            var affected = await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            if (affected == 0)
            {
                throw BusinessDataException.NotFound(
                    BusinessDataErrorCodes.StorageMappingNotFound,
                    $"Storage mapping '{mappingId}' was not found.");
            }
        }
        catch (PostgresException exception) when (exception.SqlState.StartsWith("23", StringComparison.Ordinal))
        {
            throw BusinessDataException.Conflict(
                BusinessDataErrorCodes.StorageMappingInvalid,
                $"Storage mapping '{mappingId}' is immutable and cannot change status.");
        }
    }

    private static string ToDbStatus(StorageMappingStatus status) =>
        status == StorageMappingStatus.Deprecated ? "deprecated" : "active";

    private static StorageMapping Map(NpgsqlDataReader reader)
    {
        var status = reader.GetString(7) == "deprecated" ? StorageMappingStatus.Deprecated : StorageMappingStatus.Active;
        var content = reader.GetString(9);
        var mapping = JsonSerializer.Deserialize<StorageMapping>(content)
            ?? throw new InvalidOperationException("Stored storage mapping content could not be deserialized.");
        return mapping with { Status = status };
    }
}
