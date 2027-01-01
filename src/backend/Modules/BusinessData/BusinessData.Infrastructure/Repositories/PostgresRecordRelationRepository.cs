using LowCodePlatform.BusinessData.Application.Abstractions;
using LowCodePlatform.BusinessData.Contracts;
using LowCodePlatform.BusinessData.Infrastructure.Persistence;
using LowCodePlatform.Infrastructure;
using Npgsql;
using NpgsqlTypes;

namespace LowCodePlatform.BusinessData.Infrastructure.Repositories;

/// <summary>
/// Persists many-to-many record relations in <c>business.record_relation</c>.
/// one_to_one / one_to_many / many_to_one relationships never use this table.
/// </summary>
public sealed class PostgresRecordRelationRepository : IRecordRelationRepository
{
    private const string SelectColumns = """
        id, application_id, relationship_id, source_record_id, target_record_id, created_at, created_by
        """;

    private readonly PostgresBusinessConnectionProvider _connections;

    public PostgresRecordRelationRepository(PostgresConnectionFactory connectionFactory)
    {
        _connections = new PostgresBusinessConnectionProvider(connectionFactory);
    }

    public PostgresRecordRelationRepository(string connectionString)
    {
        _connections = new PostgresBusinessConnectionProvider(connectionString);
    }

    public async Task<RecordRelationResult> InsertAsync(
        Guid applicationId,
        Guid relationshipId,
        Guid sourceRecordId,
        Guid targetRecordId,
        Guid createdBy,
        DateTimeOffset createdAt,
        IBusinessDataTransactionScope transaction,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(transaction);

        const string sql = """
            INSERT INTO business.record_relation
                (id, application_id, relationship_id, source_record_id, target_record_id, created_at, created_by)
            VALUES
                (@id, @application_id, @relationship_id, @source_record_id, @target_record_id, @created_at, @created_by)
            """;

        var id = Guid.NewGuid();
        await using var session = await PostgresBusinessSession.OpenAsync(_connections, transaction, cancellationToken)
            .ConfigureAwait(false);
        try
        {
            await using var command = new NpgsqlCommand(sql, session.Connection, session.Transaction);
            command.Parameters.Add(new NpgsqlParameter("id", NpgsqlDbType.Uuid) { Value = id });
            command.Parameters.Add(new NpgsqlParameter("application_id", NpgsqlDbType.Uuid) { Value = applicationId });
            command.Parameters.Add(new NpgsqlParameter("relationship_id", NpgsqlDbType.Uuid) { Value = relationshipId });
            command.Parameters.Add(new NpgsqlParameter("source_record_id", NpgsqlDbType.Uuid) { Value = sourceRecordId });
            command.Parameters.Add(new NpgsqlParameter("target_record_id", NpgsqlDbType.Uuid) { Value = targetRecordId });
            command.Parameters.Add(new NpgsqlParameter("created_at", NpgsqlDbType.TimestampTz) { Value = createdAt.ToUniversalTime() });
            command.Parameters.Add(new NpgsqlParameter("created_by", NpgsqlDbType.Uuid) { Value = createdBy });
            await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (PostgresException exception) when (exception.SqlState == PostgresErrorCodes.UniqueViolation)
        {
            throw BusinessDataException.Conflict(
                BusinessDataErrorCodes.RelationshipDuplicate,
                $"Relation ({relationshipId}, {sourceRecordId} -> {targetRecordId}) already exists.");
        }

        return new RecordRelationResult(
            Id: id,
            ApplicationId: applicationId,
            RelationshipId: relationshipId,
            SourceRecordId: sourceRecordId,
            TargetRecordId: targetRecordId,
            CreatedAt: createdAt.ToUniversalTime(),
            CreatedBy: createdBy);
    }

    public async Task<bool> DeleteAsync(
        Guid applicationId,
        Guid relationshipId,
        Guid sourceRecordId,
        Guid targetRecordId,
        IBusinessDataTransactionScope transaction,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(transaction);

        const string sql = """
            DELETE FROM business.record_relation
            WHERE application_id = @application_id
              AND relationship_id = @relationship_id
              AND source_record_id = @source_record_id
              AND target_record_id = @target_record_id
            """;

        await using var session = await PostgresBusinessSession.OpenAsync(_connections, transaction, cancellationToken)
            .ConfigureAwait(false);
        await using var command = new NpgsqlCommand(sql, session.Connection, session.Transaction);
        command.Parameters.Add(new NpgsqlParameter("application_id", NpgsqlDbType.Uuid) { Value = applicationId });
        command.Parameters.Add(new NpgsqlParameter("relationship_id", NpgsqlDbType.Uuid) { Value = relationshipId });
        command.Parameters.Add(new NpgsqlParameter("source_record_id", NpgsqlDbType.Uuid) { Value = sourceRecordId });
        command.Parameters.Add(new NpgsqlParameter("target_record_id", NpgsqlDbType.Uuid) { Value = targetRecordId });
        var affected = await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        return affected > 0;
    }

    public Task<IReadOnlyList<RecordRelationResult>> ListBySourceAsync(
        Guid applicationId,
        Guid relationshipId,
        Guid sourceRecordId,
        IBusinessDataTransactionScope? transaction = null,
        CancellationToken cancellationToken = default) =>
        ListAsync(
            """
            WHERE application_id = @application_id
              AND relationship_id = @relationship_id
              AND source_record_id = @source_record_id
            """,
            applicationId,
            relationshipId,
            sourceRecordId,
            targetRecordId: null,
            transaction,
            cancellationToken);

    public Task<IReadOnlyList<RecordRelationResult>> ListByTargetAsync(
        Guid applicationId,
        Guid relationshipId,
        Guid targetRecordId,
        IBusinessDataTransactionScope? transaction = null,
        CancellationToken cancellationToken = default) =>
        ListAsync(
            """
            WHERE application_id = @application_id
              AND relationship_id = @relationship_id
              AND target_record_id = @target_record_id
            """,
            applicationId,
            relationshipId,
            sourceRecordId: null,
            targetRecordId,
            transaction,
            cancellationToken);

    private async Task<IReadOnlyList<RecordRelationResult>> ListAsync(
        string whereClause,
        Guid applicationId,
        Guid relationshipId,
        Guid? sourceRecordId,
        Guid? targetRecordId,
        IBusinessDataTransactionScope? transaction,
        CancellationToken cancellationToken)
    {
        var sql = $"""
            SELECT {SelectColumns}
            FROM business.record_relation
            {whereClause}
            ORDER BY created_at ASC, id ASC
            """;

        await using var session = await PostgresBusinessSession.OpenAsync(_connections, transaction, cancellationToken)
            .ConfigureAwait(false);
        await using var command = new NpgsqlCommand(sql, session.Connection, session.Transaction);
        command.Parameters.Add(new NpgsqlParameter("application_id", NpgsqlDbType.Uuid) { Value = applicationId });
        command.Parameters.Add(new NpgsqlParameter("relationship_id", NpgsqlDbType.Uuid) { Value = relationshipId });
        if (sourceRecordId.HasValue)
        {
            command.Parameters.Add(new NpgsqlParameter("source_record_id", NpgsqlDbType.Uuid) { Value = sourceRecordId.Value });
        }

        if (targetRecordId.HasValue)
        {
            command.Parameters.Add(new NpgsqlParameter("target_record_id", NpgsqlDbType.Uuid) { Value = targetRecordId.Value });
        }

        var results = new List<RecordRelationResult>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            results.Add(new RecordRelationResult(
                Id: reader.GetGuid(0),
                ApplicationId: reader.GetGuid(1),
                RelationshipId: reader.GetGuid(2),
                SourceRecordId: reader.GetGuid(3),
                TargetRecordId: reader.GetGuid(4),
                CreatedAt: reader.ReadUtcDateTimeOffset(5),
                CreatedBy: reader.GetGuid(6)));
        }

        return results;
    }
}
