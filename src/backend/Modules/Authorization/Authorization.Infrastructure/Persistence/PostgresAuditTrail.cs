using System.Text.Json;
using LowCodePlatform.Authorization.Application.Abstractions;
using LowCodePlatform.Infrastructure;
using Npgsql;
using NpgsqlTypes;

namespace LowCodePlatform.Authorization.Infrastructure.Persistence;

/// <summary>
/// PostgreSQL append-only audit trail over <c>auth.audit_event</c>. Every row stores the
/// server-validated principal id and active department id; the table is guarded by a trigger
/// that rejects UPDATE and DELETE.
/// </summary>
public sealed class PostgresAuditTrail : IAuditTrail
{
    private const string InsertSql = """
        INSERT INTO auth.audit_event
            (principal_id, active_department_id, action, resource_type, resource_id, result, correlation_id, details)
        VALUES
            (@principal_id, @active_department_id, @action, @resource_type, @resource_id, @result, @correlation_id, @details)
        """;

    private readonly Func<CancellationToken, Task<NpgsqlConnection>> _openConnection;

    public PostgresAuditTrail(PostgresConnectionFactory connectionFactory)
    {
        ArgumentNullException.ThrowIfNull(connectionFactory);
        _openConnection = connectionFactory.OpenConnectionAsync;
    }

    public PostgresAuditTrail(string connectionString)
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

    public async Task RecordAsync(AuditEventRecord entry, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(entry);
        ArgumentException.ThrowIfNullOrWhiteSpace(entry.Action);

        var detailsJson = entry.Details is null || entry.Details.Count == 0
            ? "{}"
            : JsonSerializer.Serialize(entry.Details);

        await using var connection = await _openConnection(cancellationToken).ConfigureAwait(false);
        await using var command = new NpgsqlCommand(InsertSql, connection);
        command.Parameters.Add(new NpgsqlParameter("principal_id", NpgsqlDbType.Uuid)
        {
            Value = entry.PrincipalId is { } principalId ? principalId : DBNull.Value
        });
        command.Parameters.Add(new NpgsqlParameter("active_department_id", NpgsqlDbType.Uuid)
        {
            Value = entry.ActiveDepartmentId is { } departmentId ? departmentId : DBNull.Value
        });
        command.Parameters.Add(new NpgsqlParameter("action", NpgsqlDbType.Varchar) { Value = entry.Action });
        command.Parameters.Add(new NpgsqlParameter("resource_type", NpgsqlDbType.Varchar)
        {
            Value = (object?)entry.ResourceType ?? DBNull.Value
        });
        command.Parameters.Add(new NpgsqlParameter("resource_id", NpgsqlDbType.Text)
        {
            Value = (object?)entry.ResourceId ?? DBNull.Value
        });
        command.Parameters.Add(new NpgsqlParameter("result", NpgsqlDbType.Varchar)
        {
            Value = (object?)entry.Result ?? DBNull.Value
        });
        command.Parameters.Add(new NpgsqlParameter("correlation_id", NpgsqlDbType.Varchar)
        {
            Value = (object?)entry.CorrelationId ?? DBNull.Value
        });
        command.Parameters.Add(new NpgsqlParameter("details", NpgsqlDbType.Jsonb) { Value = detailsJson });

        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }
}
