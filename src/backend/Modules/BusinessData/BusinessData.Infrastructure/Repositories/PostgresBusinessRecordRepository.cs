using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using LowCodePlatform.BusinessData.Application.Abstractions;
using LowCodePlatform.BusinessData.Contracts;
using LowCodePlatform.BusinessData.Infrastructure.Persistence;
using LowCodePlatform.Infrastructure;
using Npgsql;
using NpgsqlTypes;

namespace LowCodePlatform.BusinessData.Infrastructure.Repositories;

/// <summary>
/// Shared-table repository for <c>business.business_record</c>. Every single-record operation uses
/// the full composite identity (id + application_id + entity_id); JSON field lookups always use a
/// whitelisted field identifier bound as a SQL parameter (never concatenated into a JSON path).
/// </summary>
public sealed class PostgresBusinessRecordRepository : IBusinessRecordRepository
{
    private const string SelectColumns = """
        id, application_id, entity_id, definition_version, mapping_version,
        owner_department_id, owner_user_id, created_by, created_at,
        modified_by, modified_at, deleted_at, deleted_by, version, data::text
        """;

    private static readonly Regex FieldIdRegex = new(@"\A[a-z][a-z0-9_]{0,149}\z", RegexOptions.CultureInvariant);

    private readonly PostgresBusinessConnectionProvider _connections;

    public PostgresBusinessRecordRepository(PostgresConnectionFactory connectionFactory)
    {
        _connections = new PostgresBusinessConnectionProvider(connectionFactory);
    }

    public PostgresBusinessRecordRepository(string connectionString)
    {
        _connections = new PostgresBusinessConnectionProvider(connectionString);
    }

    public async Task<BusinessRecordEntity?> GetAsync(
        RecordIdentity identity,
        bool includeDeleted = false,
        IBusinessDataTransactionScope? transaction = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(identity);

        var sql = includeDeleted
            ? $"""
               SELECT {SelectColumns}
               FROM business.business_record
               WHERE id = @id AND application_id = @application_id AND entity_id = @entity_id
               LIMIT 1
               """
            : $"""
               SELECT {SelectColumns}
               FROM business.business_record
               WHERE id = @id AND application_id = @application_id AND entity_id = @entity_id
                 AND deleted_at IS NULL
               LIMIT 1
               """;

        await using var session = await PostgresBusinessSession.OpenAsync(_connections, transaction, cancellationToken)
            .ConfigureAwait(false);
        await using var command = new NpgsqlCommand(sql, session.Connection, session.Transaction);
        command.Parameters.Add(new NpgsqlParameter("id", NpgsqlDbType.Uuid) { Value = identity.RecordId });
        command.Parameters.Add(new NpgsqlParameter("application_id", NpgsqlDbType.Uuid) { Value = identity.ApplicationId });
        command.Parameters.Add(new NpgsqlParameter("entity_id", NpgsqlDbType.Uuid) { Value = identity.EntityId });

        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        return await reader.ReadAsync(cancellationToken).ConfigureAwait(false) ? Map(reader) : null;
    }

    public async Task InsertAsync(
        BusinessRecordEntity record,
        IBusinessDataTransactionScope transaction,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(record);
        ArgumentNullException.ThrowIfNull(transaction);

        const string sql = """
            INSERT INTO business.business_record
                (id, application_id, entity_id, definition_version, mapping_version,
                 owner_department_id, owner_user_id, created_by, created_at,
                 modified_by, modified_at, deleted_at, deleted_by, version, data)
            VALUES
                (@id, @application_id, @entity_id, @definition_version, @mapping_version,
                 @owner_department_id, @owner_user_id, @created_by, @created_at,
                 @modified_by, @modified_at, @deleted_at, @deleted_by, @version, @data)
            """;

        await using var session = await PostgresBusinessSession.OpenAsync(_connections, transaction, cancellationToken)
            .ConfigureAwait(false);
        try
        {
            await using var command = new NpgsqlCommand(sql, session.Connection, session.Transaction);
            command.Parameters.Add(new NpgsqlParameter("id", NpgsqlDbType.Uuid) { Value = record.Id });
            command.Parameters.Add(new NpgsqlParameter("application_id", NpgsqlDbType.Uuid) { Value = record.ApplicationId });
            command.Parameters.Add(new NpgsqlParameter("entity_id", NpgsqlDbType.Uuid) { Value = record.EntityId });
            command.Parameters.Add(new NpgsqlParameter("definition_version", NpgsqlDbType.Integer) { Value = record.DefinitionVersion });
            command.Parameters.Add(new NpgsqlParameter("mapping_version", NpgsqlDbType.Integer) { Value = record.MappingVersion });
            command.AddNullableUuid("owner_department_id", record.OwnerDepartmentId);
            command.AddNullableUuid("owner_user_id", record.OwnerUserId);
            command.Parameters.Add(new NpgsqlParameter("created_by", NpgsqlDbType.Uuid) { Value = record.CreatedBy });
            command.Parameters.Add(new NpgsqlParameter("created_at", NpgsqlDbType.TimestampTz) { Value = record.CreatedAt.ToUniversalTime() });
            command.Parameters.Add(new NpgsqlParameter("modified_by", NpgsqlDbType.Uuid) { Value = record.ModifiedBy });
            command.Parameters.Add(new NpgsqlParameter("modified_at", NpgsqlDbType.TimestampTz) { Value = record.ModifiedAt.ToUniversalTime() });
            command.AddNullableTimestamp("deleted_at", record.DeletedAt);
            command.AddNullableUuid("deleted_by", record.DeletedBy);
            command.Parameters.Add(new NpgsqlParameter("version", NpgsqlDbType.Bigint) { Value = record.Version });
            command.Parameters.Add(new NpgsqlParameter("data", NpgsqlDbType.Jsonb) { Value = JsonSerializer.Serialize(record.Data) });
            await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (PostgresException exception) when (exception.SqlState == PostgresErrorCodes.UniqueViolation)
        {
            throw BusinessDataException.Conflict(
                BusinessDataErrorCodes.RecordUniqueConstraintViolation,
                $"Record '{record.Id}' violates a unique constraint on entity '{record.EntityId}'.");
        }
    }

    public async Task<bool> UpdateAsync(
        BusinessRecordEntity record,
        long expectedVersion,
        IBusinessDataTransactionScope transaction,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(record);
        ArgumentNullException.ThrowIfNull(transaction);

        const string sql = """
            UPDATE business.business_record
            SET definition_version = @definition_version,
                mapping_version = @mapping_version,
                owner_department_id = @owner_department_id,
                owner_user_id = @owner_user_id,
                modified_by = @modified_by,
                modified_at = @modified_at,
                data = @data,
                version = version + 1
            WHERE id = @id
              AND application_id = @application_id
              AND entity_id = @entity_id
              AND version = @expected_version
              AND deleted_at IS NULL
            """;

        await using var session = await PostgresBusinessSession.OpenAsync(_connections, transaction, cancellationToken)
            .ConfigureAwait(false);
        try
        {
            await using var command = new NpgsqlCommand(sql, session.Connection, session.Transaction);
            command.Parameters.Add(new NpgsqlParameter("definition_version", NpgsqlDbType.Integer) { Value = record.DefinitionVersion });
            command.Parameters.Add(new NpgsqlParameter("mapping_version", NpgsqlDbType.Integer) { Value = record.MappingVersion });
            command.AddNullableUuid("owner_department_id", record.OwnerDepartmentId);
            command.AddNullableUuid("owner_user_id", record.OwnerUserId);
            command.Parameters.Add(new NpgsqlParameter("modified_by", NpgsqlDbType.Uuid) { Value = record.ModifiedBy });
            command.Parameters.Add(new NpgsqlParameter("modified_at", NpgsqlDbType.TimestampTz) { Value = record.ModifiedAt.ToUniversalTime() });
            command.Parameters.Add(new NpgsqlParameter("data", NpgsqlDbType.Jsonb) { Value = JsonSerializer.Serialize(record.Data) });
            command.Parameters.Add(new NpgsqlParameter("id", NpgsqlDbType.Uuid) { Value = record.Id });
            command.Parameters.Add(new NpgsqlParameter("application_id", NpgsqlDbType.Uuid) { Value = record.ApplicationId });
            command.Parameters.Add(new NpgsqlParameter("entity_id", NpgsqlDbType.Uuid) { Value = record.EntityId });
            command.Parameters.Add(new NpgsqlParameter("expected_version", NpgsqlDbType.Bigint) { Value = expectedVersion });
            var affected = await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            return affected == 1;
        }
        catch (PostgresException exception) when (exception.SqlState == PostgresErrorCodes.UniqueViolation)
        {
            throw BusinessDataException.Conflict(
                BusinessDataErrorCodes.RecordUniqueConstraintViolation,
                $"Record '{record.Id}' violates a unique constraint on entity '{record.EntityId}'.");
        }
    }

    public async Task<bool> SoftDeleteAsync(
        RecordIdentity identity,
        long expectedVersion,
        Guid deletedBy,
        DateTimeOffset deletedAt,
        IBusinessDataTransactionScope transaction,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(identity);
        ArgumentNullException.ThrowIfNull(transaction);

        const string sql = """
            UPDATE business.business_record
            SET deleted_at = @deleted_at,
                deleted_by = @deleted_by,
                modified_at = @deleted_at,
                modified_by = @deleted_by,
                version = version + 1
            WHERE id = @id
              AND application_id = @application_id
              AND entity_id = @entity_id
              AND version = @expected_version
              AND deleted_at IS NULL
            """;

        await using var session = await PostgresBusinessSession.OpenAsync(_connections, transaction, cancellationToken)
            .ConfigureAwait(false);
        await using var command = new NpgsqlCommand(sql, session.Connection, session.Transaction);
        command.Parameters.Add(new NpgsqlParameter("deleted_at", NpgsqlDbType.TimestampTz) { Value = deletedAt.ToUniversalTime() });
        command.Parameters.Add(new NpgsqlParameter("deleted_by", NpgsqlDbType.Uuid) { Value = deletedBy });
        command.Parameters.Add(new NpgsqlParameter("id", NpgsqlDbType.Uuid) { Value = identity.RecordId });
        command.Parameters.Add(new NpgsqlParameter("application_id", NpgsqlDbType.Uuid) { Value = identity.ApplicationId });
        command.Parameters.Add(new NpgsqlParameter("entity_id", NpgsqlDbType.Uuid) { Value = identity.EntityId });
        command.Parameters.Add(new NpgsqlParameter("expected_version", NpgsqlDbType.Bigint) { Value = expectedVersion });
        var affected = await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        return affected == 1;
    }

    public async Task<int> CountActiveReferencesAsync(
        Guid applicationId,
        Guid targetEntityId,
        string targetFieldId,
        Guid referencedRecordId,
        IBusinessDataTransactionScope? transaction = null,
        CancellationToken cancellationToken = default)
    {
        ValidateFieldId(targetFieldId);

        const string sql = """
            SELECT COUNT(*)
            FROM business.business_record
            WHERE application_id = @application_id
              AND entity_id = @target_entity_id
              AND deleted_at IS NULL
              AND data ->> @field_id = @referenced_record_id
            """;

        await using var session = await PostgresBusinessSession.OpenAsync(_connections, transaction, cancellationToken)
            .ConfigureAwait(false);
        await using var command = new NpgsqlCommand(sql, session.Connection, session.Transaction);
        AddReferenceParameters(command, applicationId, targetEntityId, targetFieldId, referencedRecordId);
        var result = await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
        return Convert.ToInt32(result, CultureInfo.InvariantCulture);
    }

    public async Task<IReadOnlyList<BusinessRecordEntity>> ListActiveByReferenceAsync(
        Guid applicationId,
        Guid targetEntityId,
        string targetFieldId,
        Guid referencedRecordId,
        IBusinessDataTransactionScope? transaction = null,
        CancellationToken cancellationToken = default)
    {
        ValidateFieldId(targetFieldId);

        const string sql = $"""
            SELECT {SelectColumns}
            FROM business.business_record
            WHERE application_id = @application_id
              AND entity_id = @target_entity_id
              AND deleted_at IS NULL
              AND data ->> @field_id = @referenced_record_id
            ORDER BY created_at ASC, id ASC
            """;

        await using var session = await PostgresBusinessSession.OpenAsync(_connections, transaction, cancellationToken)
            .ConfigureAwait(false);
        await using var command = new NpgsqlCommand(sql, session.Connection, session.Transaction);
        AddReferenceParameters(command, applicationId, targetEntityId, targetFieldId, referencedRecordId);

        var results = new List<BusinessRecordEntity>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            results.Add(Map(reader));
        }

        return results;
    }

    private static void ValidateFieldId(string targetFieldId)
    {
        if (string.IsNullOrEmpty(targetFieldId) || !FieldIdRegex.IsMatch(targetFieldId))
        {
            throw BusinessDataException.BadRequest(
                BusinessDataErrorCodes.ReferenceInvalid,
                "targetFieldId must match ^[a-z][a-z0-9_]{0,149}$.");
        }
    }

    private static void AddReferenceParameters(
        NpgsqlCommand command,
        Guid applicationId,
        Guid targetEntityId,
        string targetFieldId,
        Guid referencedRecordId)
    {
        command.Parameters.Add(new NpgsqlParameter("application_id", NpgsqlDbType.Uuid) { Value = applicationId });
        command.Parameters.Add(new NpgsqlParameter("target_entity_id", NpgsqlDbType.Uuid) { Value = targetEntityId });
        command.Parameters.Add(new NpgsqlParameter("field_id", NpgsqlDbType.Text) { Value = targetFieldId });
        command.Parameters.Add(new NpgsqlParameter("referenced_record_id", NpgsqlDbType.Text)
        {
            Value = referencedRecordId.ToString("D")
        });
    }

    private static BusinessRecordEntity Map(NpgsqlDataReader reader)
    {
        var dataJson = reader.GetString(14);
        using var document = JsonDocument.Parse(dataJson);
        return new BusinessRecordEntity(
            Id: reader.GetGuid(0),
            ApplicationId: reader.GetGuid(1),
            EntityId: reader.GetGuid(2),
            DefinitionVersion: reader.GetInt32(3),
            MappingVersion: reader.GetInt32(4),
            OwnerDepartmentId: reader.GetNullableGuid(5),
            OwnerUserId: reader.GetNullableGuid(6),
            CreatedBy: reader.GetGuid(7),
            CreatedAt: reader.ReadUtcDateTimeOffset(8),
            ModifiedBy: reader.GetGuid(9),
            ModifiedAt: reader.ReadUtcDateTimeOffset(10),
            DeletedAt: reader.ReadNullableUtcDateTimeOffset(11),
            DeletedBy: reader.GetNullableGuid(12),
            Version: reader.GetInt64(13),
            Data: document.RootElement.Clone());
    }
}
