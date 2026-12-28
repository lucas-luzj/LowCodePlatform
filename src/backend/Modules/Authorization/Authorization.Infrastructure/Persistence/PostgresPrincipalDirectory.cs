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
/// <para>
/// Department context is resolved from <c>auth.principal_department</c> (active and within its
/// validity window). A requested active department must be one of those active memberships;
/// otherwise <see cref="AuthorizationException"/> with
/// <see cref="AuthorizationErrorCodes.DepartmentForbidden"/> is thrown. Role assignments are
/// effective for the resolved active department: global assignments (<c>scope_department_id IS
/// NULL</c>) always apply, department-scoped assignments apply only when their scope equals the
/// active department. <see cref="PrincipalContext.ManagedDepartmentIds"/> is derived from
/// memberships flagged <c>is_manager</c>.
/// </para>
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

    private const string ListMembershipsSql = """
        SELECT pd.department_id, pd.is_primary, pd.is_manager, pd.valid_from, pd.valid_to
        FROM auth.principal_department pd
        WHERE pd.principal_id = @principal_id
          AND pd.is_active
          AND (pd.valid_from IS NULL OR pd.valid_from <= now())
          AND (pd.valid_to IS NULL OR pd.valid_to > now())
        ORDER BY pd.is_primary DESC, pd.department_id ASC
        """;

    private const string ListRoleAssignmentsSql = """
        SELECT r.code, pr.scope_department_id
        FROM auth.principal_role pr
        JOIN auth.role r ON r.id = pr.role_id
        WHERE pr.principal_id = @principal_id
        ORDER BY r.code ASC, pr.scope_department_id NULLS FIRST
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
        Guid? requestedDepartmentId = null,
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

        return await ReadPrincipalAsync(connection, command, requestedDepartmentId, cancellationToken)
            .ConfigureAwait(false);
    }

    public async Task<PrincipalContext?> GetByIdAsync(
        Guid principalId,
        Guid? requestedDepartmentId = null,
        CancellationToken cancellationToken = default)
    {
        await using var connection = await _openConnection(cancellationToken).ConfigureAwait(false);
        await using var command = new NpgsqlCommand(GetByIdSql, connection);
        command.Parameters.Add(new NpgsqlParameter("principal_id", NpgsqlDbType.Uuid)
        {
            Value = principalId
        });

        return await ReadPrincipalAsync(connection, command, requestedDepartmentId, cancellationToken)
            .ConfigureAwait(false);
    }

    private static async Task<PrincipalContext?> ReadPrincipalAsync(
        NpgsqlConnection connection,
        NpgsqlCommand command,
        Guid? requestedDepartmentId,
        CancellationToken cancellationToken)
    {
        Guid principalId;
        string username;
        string displayName;
        Guid? legacyDepartmentId;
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
            legacyDepartmentId = reader.IsDBNull(3) ? (Guid?)null : reader.GetGuid(3);
            isActive = reader.GetBoolean(4);
        }

        var memberships = await LoadActiveMembershipsAsync(connection, principalId, cancellationToken)
            .ConfigureAwait(false);
        if (memberships.Count == 0 && legacyDepartmentId is { } legacyDepartment)
        {
            // Compatibility fallback for databases where the membership backfill has not run yet.
            memberships.Add(new DepartmentMembership(legacyDepartment, IsPrimary: true));
        }

        var activeDepartmentId = ResolveActiveDepartment(principalId, memberships, requestedDepartmentId);
        var roleCodes = await LoadEffectiveRoleCodesAsync(
            connection,
            principalId,
            activeDepartmentId,
            cancellationToken).ConfigureAwait(false);

        var managedDepartmentIds = memberships
            .Where(static membership => membership.IsManager)
            .Select(static membership => membership.DepartmentId)
            .Distinct()
            .OrderBy(static id => id)
            .ToArray();

        return new PrincipalContext(
            principalId,
            username,
            displayName,
            activeDepartmentId,
            roleCodes,
            managedDepartmentIds,
            isActive,
            memberships);
    }

    private static Guid? ResolveActiveDepartment(
        Guid principalId,
        IReadOnlyList<DepartmentMembership> memberships,
        Guid? requestedDepartmentId)
    {
        if (requestedDepartmentId is { } requested)
        {
            if (!memberships.Any(membership => membership.DepartmentId == requested))
            {
                throw AuthorizationException.Forbidden(
                    AuthorizationErrorCodes.DepartmentForbidden,
                    $"Department '{requested:D}' is not an active membership of principal '{principalId:D}'.");
            }

            return requested;
        }

        var primary = memberships.FirstOrDefault(static membership => membership.IsPrimary);
        return primary?.DepartmentId ?? memberships.FirstOrDefault()?.DepartmentId;
    }

    private static async Task<List<DepartmentMembership>> LoadActiveMembershipsAsync(
        NpgsqlConnection connection,
        Guid principalId,
        CancellationToken cancellationToken)
    {
        var memberships = new List<DepartmentMembership>();
        await using var command = new NpgsqlCommand(ListMembershipsSql, connection);
        command.Parameters.Add(new NpgsqlParameter("principal_id", NpgsqlDbType.Uuid)
        {
            Value = principalId
        });

        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            memberships.Add(new DepartmentMembership(
                DepartmentId: reader.GetGuid(0),
                IsPrimary: reader.GetBoolean(1),
                IsManager: reader.GetBoolean(2),
                ValidFrom: ReadNullableTimestamp(reader, 3),
                ValidTo: ReadNullableTimestamp(reader, 4)));
        }

        return memberships;
    }

    private static DateTimeOffset? ReadNullableTimestamp(NpgsqlDataReader reader, int ordinal)
    {
        if (reader.IsDBNull(ordinal))
        {
            return null;
        }

        return reader.GetValue(ordinal) switch
        {
            DateTimeOffset offset => offset,
            DateTime dateTime => new DateTimeOffset(DateTime.SpecifyKind(dateTime, DateTimeKind.Utc)),
            var other => throw new InvalidOperationException(
                $"Unexpected membership timestamp type '{other.GetType().Name}'.")
        };
    }

    private static async Task<IReadOnlyList<string>> LoadEffectiveRoleCodesAsync(
        NpgsqlConnection connection,
        Guid principalId,
        Guid? activeDepartmentId,
        CancellationToken cancellationToken)
    {
        var roleCodes = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        await using var command = new NpgsqlCommand(ListRoleAssignmentsSql, connection);
        command.Parameters.Add(new NpgsqlParameter("principal_id", NpgsqlDbType.Uuid)
        {
            Value = principalId
        });

        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            var roleCode = reader.GetString(0);
            Guid? scopeDepartmentId = reader.IsDBNull(1) ? null : reader.GetGuid(1);
            if (scopeDepartmentId is not null && scopeDepartmentId != activeDepartmentId)
            {
                continue;
            }

            if (seen.Add(roleCode))
            {
                roleCodes.Add(roleCode);
            }
        }

        return roleCodes;
    }
}
