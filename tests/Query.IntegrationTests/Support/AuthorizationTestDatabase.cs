using LowCodePlatform.Authorization.Infrastructure.Migrations;
using LowCodePlatform.Authorization.Infrastructure.Persistence;
using LowCodePlatform.Definition.Infrastructure.Persistence;
using LowCodePlatform.IntegrationTestSupport;
using Npgsql;
using Xunit;

namespace LowCodePlatform.Query.IntegrationTests.Support;

/// <summary>
/// Creates an isolated temporary PostgreSQL database for an authorization integration test class,
/// applies migrations 001 -> 002 -> 003 -> 004 in order, and drops the database on dispose.
/// </summary>
internal sealed class AuthorizationTestDatabase : IAsyncLifetime
{
    private const string EnvironmentVariableName = PostgresFactAttribute.EnvironmentVariableName;

    private readonly string _adminConnectionString;
    private string _databaseName;
    private bool _shared;

    public AuthorizationTestDatabase()
    {
        var admin = Environment.GetEnvironmentVariable(EnvironmentVariableName);
        if (string.IsNullOrWhiteSpace(admin))
        {
            throw new InvalidOperationException(
                $"{EnvironmentVariableName} is not set. PostgreSQL integration tests cannot run without a connection string.");
        }

        _adminConnectionString = admin;
        _databaseName = "lowcode_test_a3_" + Guid.NewGuid().ToString("N");

        var builder = new NpgsqlConnectionStringBuilder(admin)
        {
            Database = _databaseName,
            Pooling = false
        };
        ConnectionString = builder.ConnectionString;
    }

    public string DatabaseName => _databaseName;

    public string ConnectionString { get; private set; }

    public string MigrationsDirectory { get; } = FindMigrationsDirectory();

    public AuthorizationMigrationRunner MigrationRunner => new(ConnectionString, MigrationsDirectory);

    public PostgresPrincipalDirectory Principals => new(ConnectionString);

    public PostgresAuthorizationPolicyStore Policies => new(ConnectionString);

    public async Task InitializeAsync()
    {
        await using (var adminConnection = await OpenAdminConnectionAsync().ConfigureAwait(false))
        {
            await using var command = new NpgsqlCommand($"CREATE DATABASE \"{_databaseName}\"", adminConnection);
            await command.ExecuteNonQueryAsync().ConfigureAwait(false);
        }

        await RunMigrationsAsync().ConfigureAwait(false);
    }

    /// <summary>Class-scoped shared database (created + migrated once per test class, truncated per test).</summary>
    public async Task InitializeAsync(Type owner)
    {
        _shared = true;
        var connectionString = await SharedDatabaseRegistry.AcquireAsync(
            owner,
            "lowcode_test_a3",
            _adminConnectionString,
            async (databaseName, cs) =>
            {
                _databaseName = databaseName;
                ConnectionString = cs;
                await RunMigrationsAsync().ConfigureAwait(false);
            }).ConfigureAwait(false);
        ConnectionString = connectionString;
    }

    private async Task RunMigrationsAsync()
    {
        foreach (var fileName in new[]
                 {
                     "001_definition_schema.sql",
                     "002_business_record.sql",
                     "003_record_relation_and_mapping.sql"
                 })
        {
            var sql = await File.ReadAllTextAsync(Path.Combine(MigrationsDirectory, fileName)).ConfigureAwait(false);
            await ExecuteSqlAsync(sql).ConfigureAwait(false);
        }

        // Definition migrations are shared with the API host; computed publication requires
        // the immutable snapshot table before management endpoints are constructed.
        await new DatabaseMigrationRunner(ConnectionString).MigrateAsync().ConfigureAwait(false);
        await MigrationRunner.MigrateAsync().ConfigureAwait(false);
    }

    public async Task DisposeAsync()
    {
        if (_shared)
        {
            return;
        }

        NpgsqlConnection.ClearAllPools();

        try
        {
            await using var adminConnection = await OpenAdminConnectionAsync().ConfigureAwait(false);
            await using var command = new NpgsqlCommand(
                $"DROP DATABASE IF EXISTS \"{_databaseName}\" WITH (FORCE)",
                adminConnection);
            await command.ExecuteNonQueryAsync().ConfigureAwait(false);
        }
        catch (PostgresException)
        {
            // Best-effort cleanup; do not mask test failures.
        }
    }

    public async Task<Guid> SeedBusinessRecordAsync(
        Guid applicationId, string entityCode, Guid ownerPrincipalId,
        int definitionVersion, int mappingVersion, string dataJson)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(entityCode);
        ArgumentException.ThrowIfNullOrWhiteSpace(dataJson);
        var recordId = Guid.NewGuid();
        await using var connection = await OpenConnectionAsync().ConfigureAwait(false);
        await using var command = new NpgsqlCommand(
            """
            WITH target AS (
                SELECT definition.id AS entity_id
                FROM definition.definition
                JOIN definition.definition_version definition_version
                  ON definition_version.definition_id = definition.id
                WHERE definition.application_id = @application_id
                  AND definition.definition_type = 'entity'
                  AND definition.definition_code = @entity_code
                  AND definition_version.version = @definition_version
                  AND definition_version.status = 'published'
            ),
            owner AS (
                SELECT id, department_id FROM auth.principal
                WHERE id = @owner_principal_id AND is_active = TRUE
            )
            INSERT INTO business.business_record
                (id, application_id, entity_id, definition_version, mapping_version,
                 owner_department_id, owner_user_id, created_by, created_at,
                 modified_by, modified_at, version, data)
            SELECT @record_id, @application_id, target.entity_id, @definition_version, @mapping_version,
                   owner.department_id, owner.id, owner.id, now(), owner.id, now(), 1, @data::jsonb
            FROM target CROSS JOIN owner
            RETURNING id
            """, connection);
        command.Parameters.AddWithValue("application_id", applicationId);
        command.Parameters.AddWithValue("entity_code", entityCode);
        command.Parameters.AddWithValue("owner_principal_id", ownerPrincipalId);
        command.Parameters.AddWithValue("definition_version", definitionVersion);
        command.Parameters.AddWithValue("mapping_version", mappingVersion);
        command.Parameters.AddWithValue("record_id", recordId);
        command.Parameters.AddWithValue("data", dataJson);
        var result = await command.ExecuteScalarAsync().ConfigureAwait(false);
        if (result is not Guid seededId)
            throw new InvalidOperationException($"Could not seed BusinessData fixture for entity '{entityCode}'.");
        return seededId;
    }

    public async Task<NpgsqlConnection> OpenConnectionAsync()
    {
        var connection = new NpgsqlConnection(ConnectionString);
        await connection.OpenAsync().ConfigureAwait(false);
        return connection;
    }

    public async Task<Guid> CreateDepartmentAsync(string code, string name, Guid? parentDepartmentId = null)
    {
        var id = Guid.NewGuid();
        await using var connection = await OpenConnectionAsync().ConfigureAwait(false);
        await using var command = new NpgsqlCommand(
            """
            INSERT INTO auth.department (id, code, name, parent_department_id)
            VALUES (@id, @code, @name, @parent_department_id)
            """,
            connection);
        command.Parameters.AddWithValue("id", id);
        command.Parameters.AddWithValue("code", code);
        command.Parameters.AddWithValue("name", name);
        command.Parameters.AddWithValue("parent_department_id", (object?)parentDepartmentId ?? DBNull.Value);
        await command.ExecuteNonQueryAsync().ConfigureAwait(false);
        return id;
    }

    public async Task<Guid> CreatePrincipalAsync(
        string username,
        string? apiKeyHash,
        bool isActive = true,
        Guid? departmentId = null,
        string? displayName = null)
    {
        var id = Guid.NewGuid();
        await using var connection = await OpenConnectionAsync().ConfigureAwait(false);
        await using var command = new NpgsqlCommand(
            """
            INSERT INTO auth.principal (id, username, display_name, department_id, api_key_hash, is_active)
            VALUES (@id, @username, @display_name, @department_id, @api_key_hash, @is_active)
            """,
            connection);
        command.Parameters.AddWithValue("id", id);
        command.Parameters.AddWithValue("username", username);
        command.Parameters.AddWithValue("display_name", displayName ?? username);
        command.Parameters.AddWithValue("department_id", (object?)departmentId ?? DBNull.Value);
        command.Parameters.AddWithValue("api_key_hash", (object?)apiKeyHash ?? DBNull.Value);
        command.Parameters.AddWithValue("is_active", isActive);
        await command.ExecuteNonQueryAsync().ConfigureAwait(false);
        return id;
    }

    public async Task<Guid> CreateRoleAsync(string code, string name = "测试角色")
    {
        var id = Guid.NewGuid();
        await using var connection = await OpenConnectionAsync().ConfigureAwait(false);
        await using var command = new NpgsqlCommand(
            """
            INSERT INTO auth.role (id, code, name)
            VALUES (@id, @code, @name)
            """,
            connection);
        command.Parameters.AddWithValue("id", id);
        command.Parameters.AddWithValue("code", code);
        command.Parameters.AddWithValue("name", name);
        await command.ExecuteNonQueryAsync().ConfigureAwait(false);
        return id;
    }

    public async Task AssignRoleAsync(Guid principalId, string roleCode, Guid? scopeDepartmentId = null)
    {
        await using var connection = await OpenConnectionAsync().ConfigureAwait(false);
        await using var command = new NpgsqlCommand(
            """
            INSERT INTO auth.principal_role (principal_id, role_id, scope_department_id)
            SELECT @principal_id, r.id, @scope_department_id
            FROM auth.role r
            WHERE r.code = @role_code
            """,
            connection);
        command.Parameters.AddWithValue("principal_id", principalId);
        command.Parameters.AddWithValue("role_code", roleCode);
        command.Parameters.AddWithValue("scope_department_id", (object?)scopeDepartmentId ?? DBNull.Value);
        var affected = await command.ExecuteNonQueryAsync().ConfigureAwait(false);
        if (affected != 1)
        {
            throw new InvalidOperationException($"Role '{roleCode}' does not exist.");
        }
    }

    public async Task UpsertMembershipAsync(
        Guid principalId,
        Guid departmentId,
        bool isPrimary = false,
        bool isManager = false,
        bool isActive = true,
        DateTimeOffset? validFrom = null,
        DateTimeOffset? validTo = null)
    {
        await using var connection = await OpenConnectionAsync().ConfigureAwait(false);
        await using var command = new NpgsqlCommand(
            """
            INSERT INTO auth.principal_department
                (principal_id, department_id, is_primary, is_manager, is_active, valid_from, valid_to)
            VALUES
                (@principal_id, @department_id, @is_primary, @is_manager, @is_active, @valid_from, @valid_to)
            ON CONFLICT (principal_id, department_id) DO UPDATE
            SET is_primary = EXCLUDED.is_primary,
                is_manager = EXCLUDED.is_manager,
                is_active = EXCLUDED.is_active,
                valid_from = EXCLUDED.valid_from,
                valid_to = EXCLUDED.valid_to
            """,
            connection);
        command.Parameters.AddWithValue("principal_id", principalId);
        command.Parameters.AddWithValue("department_id", departmentId);
        command.Parameters.AddWithValue("is_primary", isPrimary);
        command.Parameters.AddWithValue("is_manager", isManager);
        command.Parameters.AddWithValue("is_active", isActive);
        command.Parameters.AddWithValue("valid_from", (object?)validFrom ?? DBNull.Value);
        command.Parameters.AddWithValue("valid_to", (object?)validTo ?? DBNull.Value);
        await command.ExecuteNonQueryAsync().ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<(Guid? PrincipalId, Guid? ActiveDepartmentId, string Action, string? Result)>>
        ListAuditEventsAsync(string? action = null)
    {
        var events = new List<(Guid?, Guid?, string, string?)>();
        await using var connection = await OpenConnectionAsync().ConfigureAwait(false);
        await using var command = new NpgsqlCommand(
            """
            SELECT principal_id, active_department_id, action, result
            FROM auth.audit_event
            WHERE (@action IS NULL OR action = @action)
            ORDER BY occurred_at ASC, id ASC
            """,
            connection);
        command.Parameters.AddWithValue("action", (object?)action ?? DBNull.Value);
        await using var reader = await command.ExecuteReaderAsync().ConfigureAwait(false);
        while (await reader.ReadAsync().ConfigureAwait(false))
        {
            events.Add((
                reader.IsDBNull(0) ? null : reader.GetGuid(0),
                reader.IsDBNull(1) ? null : reader.GetGuid(1),
                reader.GetString(2),
                reader.IsDBNull(3) ? null : reader.GetString(3)));
        }

        return events;
    }

    public async Task<Guid> CreateApplicationAsync(string applicationCode = "test_app", string displayName = "测试应用")
    {
        var id = Guid.NewGuid();
        await using var connection = await OpenConnectionAsync().ConfigureAwait(false);
        await using var command = new NpgsqlCommand(
            """
            INSERT INTO definition.application (id, application_code, display_name, status)
            VALUES (@id, @application_code, @display_name, 'active')
            """,
            connection);
        command.Parameters.AddWithValue("id", id);
        command.Parameters.AddWithValue("application_code", applicationCode);
        command.Parameters.AddWithValue("display_name", displayName);
        await command.ExecuteNonQueryAsync().ConfigureAwait(false);
        return id;
    }

    public async Task ExecuteSqlAsync(string sql)
    {
        await using var connection = await OpenConnectionAsync().ConfigureAwait(false);
        await using var command = new NpgsqlCommand(sql, connection) { CommandTimeout = 120 };
        await command.ExecuteNonQueryAsync().ConfigureAwait(false);
    }

    public async Task<long> CountRowsAsync(string tableName)
    {
        var sql = tableName switch
        {
            "department" => "SELECT COUNT(*) FROM auth.department",
            "principal" => "SELECT COUNT(*) FROM auth.principal",
            "role" => "SELECT COUNT(*) FROM auth.role",
            "principal_role" => "SELECT COUNT(*) FROM auth.principal_role",
            "principal_department" => "SELECT COUNT(*) FROM auth.principal_department",
            "access_policy" => "SELECT COUNT(*) FROM auth.access_policy",
            "audit_event" => "SELECT COUNT(*) FROM auth.audit_event",
            _ => throw new ArgumentOutOfRangeException(nameof(tableName))
        };

        await using var connection = await OpenConnectionAsync().ConfigureAwait(false);
        await using var command = new NpgsqlCommand(sql, connection);
        return Convert.ToInt64(
            await command.ExecuteScalarAsync().ConfigureAwait(false),
            System.Globalization.CultureInfo.InvariantCulture);
    }

    public async Task<string?> GetPolicyRawJsonAsync(Guid policyId, string columnName)
    {
        var sql = columnName switch
        {
            "record_scope_json" => "SELECT record_scope_json::text FROM auth.access_policy WHERE id = @id",
            "field_policies_json" => "SELECT field_policies_json::text FROM auth.access_policy WHERE id = @id",
            _ => throw new ArgumentOutOfRangeException(nameof(columnName))
        };

        await using var connection = await OpenConnectionAsync().ConfigureAwait(false);
        await using var command = new NpgsqlCommand(sql, connection);
        command.Parameters.AddWithValue("id", policyId);
        return await command.ExecuteScalarAsync().ConfigureAwait(false) as string;
    }

    private async Task<NpgsqlConnection> OpenAdminConnectionAsync()
    {
        var builder = new NpgsqlConnectionStringBuilder(_adminConnectionString)
        {
            Pooling = false
        };
        if (string.IsNullOrWhiteSpace(builder.Database))
        {
            builder.Database = "postgres";
        }

        var connection = new NpgsqlConnection(builder.ConnectionString);
        await connection.OpenAsync().ConfigureAwait(false);
        return connection;
    }

    private static string FindMigrationsDirectory()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null)
        {
            var candidate = Path.Combine(directory.FullName, "database", "migrations");
            if (File.Exists(Path.Combine(candidate, "004_authorization_schema.sql")))
            {
                return candidate;
            }

            directory = directory.Parent;
        }

        throw new DirectoryNotFoundException("Could not locate database/migrations.");
    }
}
