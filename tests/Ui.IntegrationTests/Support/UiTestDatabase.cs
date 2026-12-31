using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using LowCodePlatform.IntegrationTestSupport;
using Npgsql;
using Xunit;

namespace LowCodePlatform.Ui.IntegrationTests.Support;

/// <summary>
/// Isolated temporary PostgreSQL database for UI Definition integration tests. Creates
/// <c>lowcode_test_c_&lt;guid&gt;</c>, applies all supported migrations in order and drops the
/// database WITH (FORCE) on dispose.
/// </summary>
public sealed class UiTestDatabase : IAsyncLifetime
{
    public const string EnvironmentVariableName = "PG_TEST_CONNECTION_STRING";

    private static readonly string[] MigrationFiles =
    [
        "001_definition_schema.sql",
        "002_business_record.sql",
        "003_record_relation_and_mapping.sql",
        "004_authorization_schema.sql",
        "005_principal_department.sql",
        "006_operation_workflow_runtime.sql",
        "007_ui_definition.sql",
        "008_bc_fix_operation_idempotency.sql",
        "009_bep_workflow_definition_immutability.sql",
        "010_bc_fix_workflow_event_inbox.sql"
    ];

    private readonly string _adminConnectionString;
    private string _databaseName;
    private bool _shared;

    public UiTestDatabase()
    {
        var admin = Environment.GetEnvironmentVariable(EnvironmentVariableName);
        if (string.IsNullOrWhiteSpace(admin))
        {
            throw new InvalidOperationException(
                $"{EnvironmentVariableName} is not set. PostgreSQL integration tests cannot run without a connection string.");
        }

        _adminConnectionString = admin;
        _databaseName = "lowcode_test_c_" + Guid.NewGuid().ToString("N");

        var builder = new NpgsqlConnectionStringBuilder(admin)
        {
            Database = _databaseName,
            Pooling = false
        };
        ConnectionString = builder.ConnectionString;
    }

    public string ConnectionString { get; private set; }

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
            "lowcode_test_c",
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
        var migrationsDirectory = FindMigrationsDirectory();
        foreach (var fileName in MigrationFiles)
        {
            var sql = await File.ReadAllTextAsync(Path.Combine(migrationsDirectory, fileName)).ConfigureAwait(false);
            await ExecuteSqlAsync(sql).ConfigureAwait(false);
        }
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

    public async Task<NpgsqlConnection> OpenConnectionAsync()
    {
        var connection = new NpgsqlConnection(ConnectionString);
        await connection.OpenAsync().ConfigureAwait(false);
        return connection;
    }

    public async Task ExecuteSqlAsync(string sql)
    {
        await using var connection = await OpenConnectionAsync().ConfigureAwait(false);
        await using var command = new NpgsqlCommand(sql, connection) { CommandTimeout = 120 };
        await command.ExecuteNonQueryAsync().ConfigureAwait(false);
    }

    public async Task<Guid> SeedApplicationAsync(string applicationCode, string displayName = "UI 测试应用")
    {
        var id = Guid.NewGuid();
        await using var connection = await OpenConnectionAsync().ConfigureAwait(false);
        await using var command = new NpgsqlCommand(
            """
            INSERT INTO definition.application (id, application_code, display_name)
            VALUES (@id, @code, @name)
            """,
            connection);
        command.Parameters.AddWithValue("id", id);
        command.Parameters.AddWithValue("code", applicationCode);
        command.Parameters.AddWithValue("name", displayName);
        await command.ExecuteNonQueryAsync().ConfigureAwait(false);
        return id;
    }

    public async Task<Guid> CreateBusinessPrincipalAsync(
        string username,
        string apiKey,
        string displayName = "UI 测试业务主体")
    {
        var id = Guid.NewGuid();
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(apiKey))).ToLowerInvariant();
        await using var connection = await OpenConnectionAsync().ConfigureAwait(false);
        await using var command = new NpgsqlCommand(
            """
            INSERT INTO auth.principal (id, username, display_name, api_key_hash, is_active)
            VALUES (@id, @username, @name, @hash, TRUE)
            """,
            connection);
        command.Parameters.AddWithValue("id", id);
        command.Parameters.AddWithValue("username", username);
        command.Parameters.AddWithValue("name", displayName);
        command.Parameters.AddWithValue("hash", hash);
        await command.ExecuteNonQueryAsync().ConfigureAwait(false);
        return id;
    }

    public Task<long> CountUiDefinitionsAsync() => CountAsync("SELECT COUNT(*) FROM ui.ui_definition");

    public Task<long> CountBusinessRecordsAsync() => CountAsync("SELECT COUNT(*) FROM business.business_record");

    public Task<long> CountOperationExecutionsAsync() => CountAsync("SELECT COUNT(*) FROM operation.execution");

    private async Task<long> CountAsync(string sql)
    {
        await using var connection = await OpenConnectionAsync().ConfigureAwait(false);
        await using var command = new NpgsqlCommand(sql, connection);
        return Convert.ToInt64(
            await command.ExecuteScalarAsync().ConfigureAwait(false),
            CultureInfo.InvariantCulture);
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
            if (File.Exists(Path.Combine(candidate, "007_ui_definition.sql")))
            {
                return candidate;
            }

            directory = directory.Parent;
        }

        throw new DirectoryNotFoundException("Could not locate database/migrations with 007_ui_definition.sql.");
    }
}
