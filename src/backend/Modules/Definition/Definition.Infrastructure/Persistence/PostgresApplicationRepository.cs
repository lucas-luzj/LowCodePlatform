using LowCodePlatform.Definition.Application.Abstractions;
using LowCodePlatform.Definition.Contracts;
using LowCodePlatform.Infrastructure;
using Npgsql;
using NpgsqlTypes;

namespace LowCodePlatform.Definition.Infrastructure.Persistence;

public sealed class PostgresApplicationRepository : IApplicationRepository
{
    private const string SelectColumns = """
        id, application_code, display_name, description, status,
        created_at, created_by, modified_at, modified_by
        """;

    private readonly PostgresConnectionProvider _connections;

    public PostgresApplicationRepository(PostgresConnectionFactory connectionFactory)
    {
        _connections = new PostgresConnectionProvider(connectionFactory);
    }

    public PostgresApplicationRepository(string connectionString)
    {
        _connections = new PostgresConnectionProvider(connectionString);
    }

    public async Task<ApplicationRecord?> GetByCodeAsync(
        string applicationCode,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(applicationCode);

        const string sql = $"""
            SELECT {SelectColumns}
            FROM definition.application
            WHERE application_code = @application_code
            LIMIT 1
            """;

        await using var connection = await _connections.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = new NpgsqlCommand(sql, connection);
        command.Parameters.Add(new NpgsqlParameter("application_code", NpgsqlDbType.Varchar)
        {
            Value = applicationCode
        });

        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        return await reader.ReadAsync(cancellationToken).ConfigureAwait(false)
            ? Map(reader)
            : null;
    }

    public async Task<ApplicationRecord?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default)
    {
        const string sql = $"""
            SELECT {SelectColumns}
            FROM definition.application
            WHERE id = @id
            LIMIT 1
            """;

        await using var connection = await _connections.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = new NpgsqlCommand(sql, connection);
        command.Parameters.Add(new NpgsqlParameter("id", NpgsqlDbType.Uuid) { Value = id });

        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        return await reader.ReadAsync(cancellationToken).ConfigureAwait(false)
            ? Map(reader)
            : null;
    }

    public async Task<IReadOnlyList<ApplicationRecord>> ListAsync(CancellationToken cancellationToken = default)
    {
        const string sql = $"""
            SELECT {SelectColumns}
            FROM definition.application
            ORDER BY application_code ASC
            """;

        await using var connection = await _connections.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = new NpgsqlCommand(sql, connection);

        var results = new List<ApplicationRecord>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            results.Add(Map(reader));
        }

        return results;
    }

    public async Task<ApplicationRecord> CreateAsync(
        string applicationCode,
        string displayName,
        string? description,
        Guid? createdBy,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(applicationCode);
        ArgumentException.ThrowIfNullOrWhiteSpace(displayName);

        const string sql = """
            INSERT INTO definition.application
                (id, application_code, display_name, description, status, created_by)
            VALUES
                (@id, @application_code, @display_name, @description, 'active', @created_by)
            RETURNING id, application_code, display_name, description, status,
                      created_at, created_by, modified_at, modified_by
            """;

        await using var connection = await _connections.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = new NpgsqlCommand(sql, connection);
        command.Parameters.Add(new NpgsqlParameter("id", NpgsqlDbType.Uuid) { Value = Guid.NewGuid() });
        command.Parameters.Add(new NpgsqlParameter("application_code", NpgsqlDbType.Varchar)
        {
            Value = applicationCode
        });
        command.Parameters.Add(new NpgsqlParameter("display_name", NpgsqlDbType.Varchar)
        {
            Value = displayName
        });
        command.AddNullableText("description", description);
        command.AddNullableUuid("created_by", createdBy);

        try
        {
            await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                throw new InvalidOperationException("Inserting application did not return a row.");
            }

            return Map(reader);
        }
        catch (PostgresException exception) when (exception.SqlState == PostgresErrorCodes.UniqueViolation)
        {
            throw DefinitionDomainException.Conflict(
                DiagnosticCode.ApplicationIdDuplicate,
                $"Application '{applicationCode}' already exists.");
        }
    }

    public async Task<ApplicationRecord?> UpdateAsync(
        string applicationCode,
        string displayName,
        string? description,
        string? status,
        Guid? modifiedBy,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(applicationCode);
        ArgumentException.ThrowIfNullOrWhiteSpace(displayName);

        const string sql = """
            UPDATE definition.application
            SET display_name = @display_name,
                description = @description,
                status = CASE WHEN @status IS NULL THEN status ELSE @status END,
                modified_at = now(),
                modified_by = @modified_by
            WHERE application_code = @application_code
            RETURNING id, application_code, display_name, description, status,
                      created_at, created_by, modified_at, modified_by
            """;

        await using var connection = await _connections.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = new NpgsqlCommand(sql, connection);
        command.Parameters.Add(new NpgsqlParameter("application_code", NpgsqlDbType.Varchar)
        {
            Value = applicationCode
        });
        command.Parameters.Add(new NpgsqlParameter("display_name", NpgsqlDbType.Varchar)
        {
            Value = displayName
        });
        command.AddNullableText("description", description);
        command.Parameters.Add(new NpgsqlParameter("status", NpgsqlDbType.Varchar)
        {
            Value = (object?)status ?? DBNull.Value
        });
        command.AddNullableUuid("modified_by", modifiedBy);

        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        return await reader.ReadAsync(cancellationToken).ConfigureAwait(false)
            ? Map(reader)
            : null;
    }

    private static ApplicationRecord Map(NpgsqlDataReader reader) => new(
        Id: reader.GetGuid(0),
        ApplicationCode: reader.GetString(1),
        DisplayName: reader.GetString(2),
        Description: reader.IsDBNull(3) ? null : reader.GetString(3),
        Status: reader.GetString(4),
        CreatedAt: reader.ReadUtcDateTimeOffset(5),
        CreatedBy: reader.GetNullableGuid(6),
        ModifiedAt: reader.ReadUtcDateTimeOffset(7),
        ModifiedBy: reader.GetNullableGuid(8));
}
