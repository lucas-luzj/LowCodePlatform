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
        "010_bc_fix_workflow_event_inbox.sql",
        "011_a3_resource_authorization.sql",
        "012_auth_principal_department_trigger_no_reactivate.sql",
        "013_auth_access_policy_revision_trigger.sql",
        "014_business_module_draft.sql",
        "016_a3_business_module_resource_authorization.sql",
        "017_business_module_publication_activation.sql",
        "019_operation_execution_accepted_status.sql",
        "020_computed_definition_snapshot.sql",
        "021_ui_definition_publication_snapshot.sql"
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

    public async Task<Guid> CreateDepartmentAsync(string code, string name = "测试部门")
    {
        var id = Guid.NewGuid();
        await using var connection = await OpenConnectionAsync().ConfigureAwait(false);
        await using var command = new NpgsqlCommand(
            """
            INSERT INTO auth.department (id, code, name)
            VALUES (@id, @code, @name)
            """,
            connection);
        command.Parameters.AddWithValue("id", id);
        command.Parameters.AddWithValue("code", code);
        command.Parameters.AddWithValue("name", name);
        await command.ExecuteNonQueryAsync().ConfigureAwait(false);
        return id;
    }

    public async Task<Guid> CreateRoleAsync(string code, string name = "测试角色")
    {
        var candidateId = Guid.NewGuid();
        await using var connection = await OpenConnectionAsync().ConfigureAwait(false);
        await using (var insert = new NpgsqlCommand(
            """
            INSERT INTO auth.role (id, code, name)
            VALUES (@id, @code, @name)
            ON CONFLICT (code) DO NOTHING
            """,
            connection))
        {
            insert.Parameters.AddWithValue("id", candidateId);
            insert.Parameters.AddWithValue("code", code);
            insert.Parameters.AddWithValue("name", name);
            await insert.ExecuteNonQueryAsync().ConfigureAwait(false);
        }

        await using var select = new NpgsqlCommand(
            "SELECT id FROM auth.role WHERE code = @code",
            connection);
        select.Parameters.AddWithValue("code", code);
        return (Guid)(await select.ExecuteScalarAsync().ConfigureAwait(false)
            ?? throw new InvalidOperationException($"Role '{code}' could not be retrieved."));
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

    public async Task AddDepartmentMembershipAsync(
        Guid principalId,
        Guid departmentId,
        bool isPrimary = true,
        bool isManager = false,
        bool isActive = true)
    {
        await using var connection = await OpenConnectionAsync().ConfigureAwait(false);
        await using var command = new NpgsqlCommand(
            """
            INSERT INTO auth.principal_department
                (principal_id, department_id, is_primary, is_manager, is_active)
            VALUES
                (@principal_id, @department_id, @is_primary, @is_manager, @is_active)
            ON CONFLICT (principal_id, department_id) DO UPDATE
            SET is_primary = EXCLUDED.is_primary,
                is_manager = EXCLUDED.is_manager,
                is_active = EXCLUDED.is_active
            """,
            connection);
        command.Parameters.AddWithValue("principal_id", principalId);
        command.Parameters.AddWithValue("department_id", departmentId);
        command.Parameters.AddWithValue("is_primary", isPrimary);
        command.Parameters.AddWithValue("is_manager", isManager);
        command.Parameters.AddWithValue("is_active", isActive);
        await command.ExecuteNonQueryAsync().ConfigureAwait(false);
    }

    public async Task<Guid> CreateBusinessPrincipalWithRoleAsync(
        string username,
        string apiKey,
        string roleCode,
        Guid? departmentId = null,
        bool isActive = true)
    {
        var id = Guid.NewGuid();
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(apiKey))).ToLowerInvariant();
        await using (var connection = await OpenConnectionAsync().ConfigureAwait(false))
        {
            await using var command = new NpgsqlCommand(
                """
                INSERT INTO auth.principal (id, username, display_name, department_id, api_key_hash, is_active)
                VALUES (@id, @username, @name, @department_id, @hash, @is_active)
                """,
                connection);
            command.Parameters.AddWithValue("id", id);
            command.Parameters.AddWithValue("username", username);
            command.Parameters.AddWithValue("name", username);
            command.Parameters.AddWithValue("department_id", (object?)departmentId ?? DBNull.Value);
            command.Parameters.AddWithValue("hash", hash);
            command.Parameters.AddWithValue("is_active", isActive);
            await command.ExecuteNonQueryAsync().ConfigureAwait(false);
        }

        await CreateRoleAsync(roleCode).ConfigureAwait(false);
        await AssignRoleAsync(id, roleCode, departmentId).ConfigureAwait(false);
        if (departmentId is { } deptId)
        {
            await AddDepartmentMembershipAsync(id, deptId, isPrimary: true, isManager: false, isActive: true)
                .ConfigureAwait(false);
        }

        return id;
    }

    public async Task<Guid> CreateResourcePolicyAsync(
        Guid applicationId,
        string resourceType,
        string resourceId,
        string action,
        string effect,
        string subjectId,
        string departmentScope = "global",
        Guid? departmentId = null,
        string status = "active")
    {
        var id = Guid.NewGuid();
        await using var connection = await OpenConnectionAsync().ConfigureAwait(false);
        await using var transaction = await connection.BeginTransactionAsync().ConfigureAwait(false);

        await using (var insert = new NpgsqlCommand(
            """
            INSERT INTO auth.resource_policy
                (id, application_id, resource_type, resource_id, action, effect,
                 subject_type, subject_id, department_scope, department_id, status)
            VALUES
                (@id, @application_id, @resource_type, @resource_id, @action, @effect,
                 'role', @subject_id, @department_scope, @department_id, @status)
            """,
            connection,
            transaction))
        {
            insert.Parameters.AddWithValue("id", id);
            insert.Parameters.AddWithValue("application_id", applicationId);
            insert.Parameters.AddWithValue("resource_type", resourceType);
            insert.Parameters.AddWithValue("resource_id", resourceId);
            insert.Parameters.AddWithValue("action", action);
            insert.Parameters.AddWithValue("effect", effect);
            insert.Parameters.AddWithValue("subject_id", subjectId);
            insert.Parameters.AddWithValue("department_scope", departmentScope);
            insert.Parameters.AddWithValue("department_id", (object?)departmentId ?? DBNull.Value);
            insert.Parameters.AddWithValue("status", status);
            await insert.ExecuteNonQueryAsync().ConfigureAwait(false);
        }

        await using (var bump = new NpgsqlCommand(
            """
            INSERT INTO auth.resource_policy_revision (application_id, revision, updated_at)
            VALUES (@application_id, 1, now())
            ON CONFLICT (application_id) DO UPDATE
            SET revision = auth.resource_policy_revision.revision + 1,
                updated_at = now()
            """,
            connection,
            transaction))
        {
            bump.Parameters.AddWithValue("application_id", applicationId);
            await bump.ExecuteNonQueryAsync().ConfigureAwait(false);
        }

        await transaction.CommitAsync().ConfigureAwait(false);
        return id;
    }

    public Task<long> CountUiDefinitionsAsync() => CountAsync("SELECT COUNT(*) FROM ui.ui_definition");

    public Task<long> CountBusinessRecordsAsync() => CountAsync("SELECT COUNT(*) FROM business.business_record");

    public Task<long> CountOperationExecutionsAsync() => CountAsync("SELECT COUNT(*) FROM operation.execution");

    public Task<long> CountResourcePoliciesAsync() => CountAsync("SELECT COUNT(*) FROM auth.resource_policy");

    public async Task<long> GetResourcePolicyRevisionAsync(Guid applicationId)
    {
        await using var connection = await OpenConnectionAsync().ConfigureAwait(false);
        await using var command = new NpgsqlCommand(
            "SELECT revision FROM auth.resource_policy_revision WHERE application_id = @application_id",
            connection);
        command.Parameters.AddWithValue("application_id", applicationId);
        var value = await command.ExecuteScalarAsync().ConfigureAwait(false);
        return value is null or DBNull ? 0L : Convert.ToInt64(value, CultureInfo.InvariantCulture);
    }

    public async Task<long> CountAuditEventsAsync(string? action = null)
    {
        if (action is null)
        {
            return await CountAsync("SELECT COUNT(*) FROM auth.audit_event").ConfigureAwait(false);
        }

        await using var connection = await OpenConnectionAsync().ConfigureAwait(false);
        await using var command = new NpgsqlCommand(
            "SELECT COUNT(*) FROM auth.audit_event WHERE action = @action",
            connection);
        command.Parameters.AddWithValue("action", action);
        return Convert.ToInt64(
            await command.ExecuteScalarAsync().ConfigureAwait(false),
            CultureInfo.InvariantCulture);
    }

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
