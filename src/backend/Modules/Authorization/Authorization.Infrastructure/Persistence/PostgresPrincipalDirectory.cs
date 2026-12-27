using LowCodePlatform.Authorization.Application.Abstractions;
using LowCodePlatform.Authorization.Contracts;
using LowCodePlatform.Infrastructure;
using Npgsql;
using NpgsqlTypes;

namespace LowCodePlatform.Authorization.Infrastructure.Persistence;

/// <summary>
/// PostgreSQL-backed <see cref="IPrincipalDirectory"/> over the <c>auth.*</c> schema.
/// All SQL statements are parameterized. API keys are matched only by their SHA-256 hex hash;
/// inactive principals are returned with <see cref="PrincipalContext.IsActive"/> set to false so
/// the PDP can fail closed instead of silently treating a disabled account as unknown.
/// </summary>
public sealed class PostgresPrincipalDirectory : IPrincipalDirectory
{
    private const string FindByApiKeyHashSql = """
        SELECT p.id, p.username, p.display_name, p.department_id, p.is_active
        FROM auth.principal p
        WHERE p.api_key_hash = @api_key_hash
        LIMIT 1
        """;

    private const string GetByIdSql = """
        SELECT p.id, p.username, p.display_name, p.department_id, p.is_active
        FROM auth.principal p
        WHERE p.id = @principal_id
        LIMIT 1
        """;

    private const string ListRoleCodesSql = """
        SELECT r.code
        FROM auth.principal_role pr
        JOIN auth.role r ON r.id = pr.role_id
        WHERE pr.principal_id = @principal_id
        ORDER BY r.code
        """;

    private const string ListManagedDepartmentIdsSql = """
        SELECT DISTINCT pr.scope_department_id
        FROM auth.principal_role pr
        WHERE pr.principal_id = @principal_id
          AND pr.scope_department_id IS NOT NULL
        ORDER BY pr.scope_department_id
        """;

    private readonly Func<CancellationToken, Task<NpgsqlConnection>> _openConnection;

    public PostgresPrincipalDirectory(PostgresConnectionFactory connectionFactory)
    {
        ArgumentNullException.ThrowIfNull(connectionFactory);
        _openConnection = connectionFactory.OpenConnectionAsync;
    }

    public PostgresPrincipalDirectory(string connectionString)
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

    public async Task<PrincipalContext?> FindByApiKeyHashAsync(
        string apiKeySha256Hex,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(apiKeySha256Hex))
        {
            return null;
        }

        await using var connection = await _openConnection(cancellationToken).ConfigureAwait(false);
        await using var command = new NpgsqlCommand(FindByApiKeyHashSql, connection);
        command.Parameters.Add(new NpgsqlParameter("api_key_hash", NpgsqlDbType.Varchar)
        {
            Value = apiKeySha256Hex
        });

        Guid principalId;
        string username;
        string displayName;
        Guid? departmentId;
        bool isActive;
        await using (var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false))
        {
            if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                return null;
            }

            principalId = reader.GetGuid(0);
            username = reader.GetString(1);
            displayName = reader.GetString(2);
            departmentId = reader.IsDBNull(3) ? (Guid?)null : reader.GetGuid(3);
            isActive = reader.GetBoolean(4);
        }

        var (roleCodes, managedDepartmentIds) = await LoadRolesAndManagedDepartmentsAsync(
            connection,
            principalId,
            cancellationToken).ConfigureAwait(false);

        return new PrincipalContext(
            principalId,
            username,
            displayName,
            departmentId,
            roleCodes,
            managedDepartmentIds,
            isActive);
    }

    public async Task<PrincipalContext?> GetByIdAsync(
        Guid principalId,
        CancellationToken cancellationToken = default)
    {
        await using var connection = await _openConnection(cancellationToken).ConfigureAwait(false);
        await using var command = new NpgsqlCommand(GetByIdSql, connection);
        command.Parameters.Add(new NpgsqlParameter("principal_id", NpgsqlDbType.Uuid)
        {
            Value = principalId
        });

        string username;
        string displayName;
        Guid? departmentId;
        bool isActive;
        await using (var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false))
        {
            if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                return null;
            }

            username = reader.GetString(1);
            displayName = reader.GetString(2);
            departmentId = reader.IsDBNull(3) ? (Guid?)null : reader.GetGuid(3);
            isActive = reader.GetBoolean(4);
        }

        var (roleCodes, managedDepartmentIds) = await LoadRolesAndManagedDepartmentsAsync(
            connection,
            principalId,
            cancellationToken).ConfigureAwait(false);

        return new PrincipalContext(
            principalId,
            username,
            displayName,
            departmentId,
            roleCodes,
            managedDepartmentIds,
            isActive);
    }

    private static async Task<(IReadOnlyList<string> RoleCodes, IReadOnlyList<Guid> ManagedDepartmentIds)>
        LoadRolesAndManagedDepartmentsAsync(
            NpgsqlConnection connection,
            Guid principalId,
            CancellationToken cancellationToken)
    {
        var roleCodes = new List<string>();
        await using (var roleCommand = new NpgsqlCommand(ListRoleCodesSql, connection))
        {
            roleCommand.Parameters.Add(new NpgsqlParameter("principal_id", NpgsqlDbType.Uuid)
            {
                Value = principalId
            });

            await using var reader = await roleCommand.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                roleCodes.Add(reader.GetString(0));
            }
        }

        var managedDepartmentIds = new List<Guid>();
        await using (var departmentCommand = new NpgsqlCommand(ListManagedDepartmentIdsSql, connection))
        {
            departmentCommand.Parameters.Add(new NpgsqlParameter("principal_id", NpgsqlDbType.Uuid)
            {
                Value = principalId
            });

            await using var reader = await departmentCommand.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                managedDepartmentIds.Add(reader.GetGuid(0));
            }
        }

        return (roleCodes, managedDepartmentIds);
    }
}
