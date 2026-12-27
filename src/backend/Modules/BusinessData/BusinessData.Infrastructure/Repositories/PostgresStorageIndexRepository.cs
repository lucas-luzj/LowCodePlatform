using System.Text.Json;
using LowCodePlatform.BusinessData.Application.Abstractions;
using LowCodePlatform.BusinessData.Contracts;
using LowCodePlatform.BusinessData.Infrastructure.Persistence;
using LowCodePlatform.Infrastructure;
using Npgsql;
using NpgsqlTypes;

namespace LowCodePlatform.BusinessData.Infrastructure.Repositories;

/// <summary>
/// Reads and writes the controlled index plan in <c>business.storage_index</c>.
/// </summary>
public sealed class PostgresStorageIndexRepository : IStorageIndexRepository
{
    private const string SelectColumns = """
        id, application_id, entity_id, mapping_id, index_key, index_name,
        field_ids::text, index_type, is_unique, status, diagnostic_code,
        diagnostic_message, created_at, applied_at
        """;

    private readonly PostgresBusinessConnectionProvider _connections;

    public PostgresStorageIndexRepository(PostgresConnectionFactory connectionFactory)
    {
        _connections = new PostgresBusinessConnectionProvider(connectionFactory);
    }

    public PostgresStorageIndexRepository(string connectionString)
    {
        _connections = new PostgresBusinessConnectionProvider(connectionString);
    }

    public async Task<IReadOnlyList<StorageIndexRecord>> ListByEntityAsync(
        Guid applicationId,
        Guid entityId,
        CancellationToken cancellationToken = default)
    {
        const string sql = $"""
            SELECT {SelectColumns}
            FROM business.storage_index
            WHERE application_id = @application_id
              AND entity_id = @entity_id
            ORDER BY index_key ASC, id ASC
            """;

        await using var connection = await _connections.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = new NpgsqlCommand(sql, connection);
        command.Parameters.Add(new NpgsqlParameter("application_id", NpgsqlDbType.Uuid) { Value = applicationId });
        command.Parameters.Add(new NpgsqlParameter("entity_id", NpgsqlDbType.Uuid) { Value = entityId });

        var results = new List<StorageIndexRecord>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            results.Add(Map(reader));
        }

        return results;
    }

    public async Task<StorageIndexRecord> UpsertPlanAsync(
        StorageIndexRecord index,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(index);

        const string sql = """
            INSERT INTO business.storage_index
                (id, application_id, entity_id, mapping_id, index_key, index_name,
                 field_ids, index_type, is_unique, status, diagnostic_code,
                 diagnostic_message, created_at, applied_at)
            VALUES
                (@id, @application_id, @entity_id, @mapping_id, @index_key, @index_name,
                 @field_ids, @index_type, @is_unique, @status, @diagnostic_code,
                 @diagnostic_message, @created_at, @applied_at)
            ON CONFLICT (application_id, entity_id, index_key) DO UPDATE
            SET mapping_id = EXCLUDED.mapping_id,
                index_name = EXCLUDED.index_name,
                field_ids = EXCLUDED.field_ids,
                index_type = EXCLUDED.index_type,
                is_unique = EXCLUDED.is_unique,
                status = EXCLUDED.status,
                diagnostic_code = EXCLUDED.diagnostic_code,
                diagnostic_message = EXCLUDED.diagnostic_message,
                applied_at = EXCLUDED.applied_at
            RETURNING
                id, application_id, entity_id, mapping_id, index_key, index_name,
                field_ids::text, index_type, is_unique, status, diagnostic_code,
                diagnostic_message, created_at, applied_at
            """;

        var id = index.Id == Guid.Empty ? Guid.NewGuid() : index.Id;
        await using var connection = await _connections.OpenAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await using var command = new NpgsqlCommand(sql, connection);
            command.Parameters.Add(new NpgsqlParameter("id", NpgsqlDbType.Uuid) { Value = id });
            command.Parameters.Add(new NpgsqlParameter("application_id", NpgsqlDbType.Uuid) { Value = index.ApplicationId });
            command.Parameters.Add(new NpgsqlParameter("entity_id", NpgsqlDbType.Uuid) { Value = index.EntityId });
            command.Parameters.Add(new NpgsqlParameter("mapping_id", NpgsqlDbType.Uuid) { Value = index.MappingId });
            command.Parameters.Add(new NpgsqlParameter("index_key", NpgsqlDbType.Varchar) { Value = index.IndexKey });
            command.Parameters.Add(new NpgsqlParameter("index_name", NpgsqlDbType.Varchar) { Value = index.IndexName });
            command.Parameters.Add(new NpgsqlParameter("field_ids", NpgsqlDbType.Jsonb)
            {
                Value = JsonSerializer.Serialize(index.FieldIds)
            });
            command.Parameters.Add(new NpgsqlParameter("index_type", NpgsqlDbType.Varchar) { Value = index.IndexType });
            command.Parameters.Add(new NpgsqlParameter("is_unique", NpgsqlDbType.Boolean) { Value = index.IsUnique });
            command.Parameters.Add(new NpgsqlParameter("status", NpgsqlDbType.Varchar) { Value = ToDbStatus(index.Status) });
            command.AddNullableText("diagnostic_code", index.DiagnosticCode);
            command.AddNullableText("diagnostic_message", index.DiagnosticMessage);
            command.Parameters.Add(new NpgsqlParameter("created_at", NpgsqlDbType.TimestampTz)
            {
                Value = index.CreatedAt == default ? DateTimeOffset.UtcNow : index.CreatedAt.ToUniversalTime()
            });
            command.AddNullableTimestamp("applied_at", index.AppliedAt);

            await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                throw new InvalidOperationException("Upsert of storage index plan did not return a row.");
            }

            return Map(reader);
        }
        catch (PostgresException exception) when (exception.SqlState == PostgresErrorCodes.UniqueViolation)
        {
            throw BusinessDataException.Conflict(
                BusinessDataErrorCodes.IndexCreationFailed,
                $"Storage index plan '{index.IndexKey}' conflicts with an existing index name '{index.IndexName}'.");
        }
    }

    public async Task UpdateStatusAsync(
        Guid indexId,
        StorageIndexStatus status,
        string? diagnosticCode,
        string? diagnosticMessage,
        DateTimeOffset? appliedAt,
        CancellationToken cancellationToken = default)
    {
        const string sql = """
            UPDATE business.storage_index
            SET status = @status,
                diagnostic_code = @diagnostic_code,
                diagnostic_message = @diagnostic_message,
                applied_at = @applied_at
            WHERE id = @id
            """;

        await using var connection = await _connections.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = new NpgsqlCommand(sql, connection);
        command.Parameters.Add(new NpgsqlParameter("status", NpgsqlDbType.Varchar) { Value = ToDbStatus(status) });
        command.AddNullableText("diagnostic_code", diagnosticCode);
        command.AddNullableText("diagnostic_message", diagnosticMessage);
        command.AddNullableTimestamp("applied_at", appliedAt);
        command.Parameters.Add(new NpgsqlParameter("id", NpgsqlDbType.Uuid) { Value = indexId });

        var affected = await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        if (affected == 0)
        {
            throw BusinessDataException.NotFound(
                BusinessDataErrorCodes.StorageOperationFailed,
                $"Storage index '{indexId}' was not found.");
        }
    }

    private static string ToDbStatus(StorageIndexStatus status) =>
        status switch
        {
            StorageIndexStatus.Pending => "pending",
            StorageIndexStatus.Active => "active",
            StorageIndexStatus.Failed => "failed",
            StorageIndexStatus.Dropped => "dropped",
            _ => throw new ArgumentOutOfRangeException(nameof(status), status, "Unsupported storage index status.")
        };

    private static StorageIndexStatus ParseStatus(string value) =>
        value switch
        {
            "pending" => StorageIndexStatus.Pending,
            "active" => StorageIndexStatus.Active,
            "failed" => StorageIndexStatus.Failed,
            "dropped" => StorageIndexStatus.Dropped,
            _ => throw new InvalidOperationException($"Unknown storage index status '{value}'.")
        };

    private static StorageIndexRecord Map(NpgsqlDataReader reader)
    {
        var fieldIdsJson = reader.GetString(6);
        var fieldIds = JsonSerializer.Deserialize<List<string>>(fieldIdsJson)
            ?? throw new InvalidOperationException("Stored field_ids could not be deserialized.");
        return new StorageIndexRecord(
            Id: reader.GetGuid(0),
            ApplicationId: reader.GetGuid(1),
            EntityId: reader.GetGuid(2),
            MappingId: reader.GetGuid(3),
            IndexKey: reader.GetString(4),
            IndexName: reader.GetString(5),
            FieldIds: fieldIds,
            IndexType: reader.GetString(7),
            IsUnique: reader.GetBoolean(8),
            Status: ParseStatus(reader.GetString(9)),
            DiagnosticCode: reader.GetNullableString(10),
            DiagnosticMessage: reader.GetNullableString(11),
            CreatedAt: reader.ReadUtcDateTimeOffset(12),
            AppliedAt: reader.ReadNullableUtcDateTimeOffset(13));
    }
}
