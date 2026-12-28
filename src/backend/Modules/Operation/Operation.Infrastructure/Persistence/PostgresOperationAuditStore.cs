using System.Text.Json;
using LowCodePlatform.Infrastructure;
using LowCodePlatform.Operation.Application.Abstractions;
using Npgsql;
using NpgsqlTypes;

namespace LowCodePlatform.Operation.Infrastructure.Persistence;

/// <summary>
/// PostgreSQL read model over the append-only <c>operation.audit_event</c> table. Supports
/// filtering by application, execution, target entity/record and principal with deterministic
/// newest-first pagination. All SQL is parameterized.
/// </summary>
public sealed class PostgresOperationAuditStore : IOperationAuditStore
{
    private const int DefaultLimit = 50;
    private const int MaxLimit = 500;

    private const string QuerySql = """
        SELECT e.id,
               e.occurred_at,
               e.execution_id,
               e.application_id,
               e.operation_id,
               e.operation_version,
               e.principal_id,
               e.active_department_id,
               e.target_entity_id,
               e.target_record_id,
               e.action,
               e.result,
               e.correlation_id,
               e.input_hash,
               e.rule_versions::text,
               e.payload::text
        FROM operation.audit_event e
        JOIN definition.application a ON a.id = e.application_id
        WHERE (@application_code IS NULL OR a.application_code = @application_code)
          AND (@application_id IS NULL OR e.application_id = @application_id)
          AND (@execution_id IS NULL OR e.execution_id = @execution_id)
          AND (@target_entity_id IS NULL OR e.target_entity_id = @target_entity_id)
          AND (@target_record_id IS NULL OR e.target_record_id = @target_record_id)
          AND (@principal_id IS NULL OR e.principal_id = @principal_id)
        ORDER BY e.occurred_at DESC, e.id DESC
        LIMIT @limit_plus_one OFFSET @offset
        """;

    private readonly Func<CancellationToken, Task<NpgsqlConnection>> _openConnection;

    public PostgresOperationAuditStore(PostgresConnectionFactory connectionFactory)
    {
        ArgumentNullException.ThrowIfNull(connectionFactory);
        _openConnection = connectionFactory.OpenConnectionAsync;
    }

    public PostgresOperationAuditStore(string connectionString)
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

    public async Task<OperationAuditPage> QueryAsync(
        OperationAuditQuery query,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);

        var limit = query.Limit <= 0 ? DefaultLimit : Math.Min(query.Limit, MaxLimit);
        var offset = Math.Max(query.Offset, 0);

        await using var connection = await _openConnection(cancellationToken).ConfigureAwait(false);
        await using var command = new NpgsqlCommand(QuerySql, connection);
        AddNullableVarchar(command, "application_code", query.ApplicationCode);
        AddNullableUuid(command, "application_id", query.ApplicationId);
        AddNullableUuid(command, "execution_id", query.ExecutionId);
        AddNullableVarchar(command, "target_entity_id", query.TargetEntityId);
        AddNullableUuid(command, "target_record_id", query.TargetRecordId);
        AddNullableUuid(command, "principal_id", query.PrincipalId);
        command.Parameters.Add(new NpgsqlParameter("limit_plus_one", NpgsqlDbType.Integer) { Value = limit + 1 });
        command.Parameters.Add(new NpgsqlParameter("offset", NpgsqlDbType.Integer) { Value = offset });

        var items = new List<OperationAuditRecord>(limit);
        var hasMore = false;
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            if (items.Count >= limit)
            {
                hasMore = true;
                break;
            }

            items.Add(new OperationAuditRecord(
                Id: reader.GetGuid(0),
                OccurredAt: reader.GetFieldValue<DateTimeOffset>(1),
                ExecutionId: reader.IsDBNull(2) ? Guid.Empty : reader.GetGuid(2),
                ApplicationId: reader.GetGuid(3),
                OperationId: reader.GetString(4),
                OperationVersion: reader.GetInt32(5),
                PrincipalId: reader.GetGuid(6),
                ActiveDepartmentId: reader.IsDBNull(7) ? null : reader.GetGuid(7),
                TargetEntityId: reader.IsDBNull(8) ? null : reader.GetString(8),
                TargetRecordId: reader.IsDBNull(9) ? null : reader.GetGuid(9),
                Action: reader.GetString(10),
                Result: reader.GetString(11),
                CorrelationId: reader.GetString(12),
                InputHash: reader.IsDBNull(13) ? string.Empty : reader.GetString(13),
                RuleVersions: ParseJson(reader.GetString(14)),
                Payload: ParseJson(reader.GetString(15))));
        }

        return new OperationAuditPage(items, limit, offset, hasMore);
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

    private static JsonElement ParseJson(string json)
    {
        using var document = JsonDocument.Parse(json);
        return document.RootElement.Clone();
    }
}
