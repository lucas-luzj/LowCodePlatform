using LowCodePlatform.Authorization.Infrastructure.Migrations;
using LowCodePlatform.Authorization.Infrastructure.Persistence;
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
    private readonly string _databaseName;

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

    public string ConnectionString { get; }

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

        await MigrationRunner.MigrateAsync().ConfigureAwait(false);
    }

    public async Task DisposeAsync()
    {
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
            "access_policy" => "SELECT COUNT(*) FROM auth.access_policy",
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
