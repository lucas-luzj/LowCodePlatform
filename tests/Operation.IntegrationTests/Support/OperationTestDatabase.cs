using System.Globalization;
using LowCodePlatform.Authorization.Infrastructure.Persistence;
using LowCodePlatform.IntegrationTestSupport;
using Npgsql;
using Xunit;

namespace LowCodePlatform.Operation.IntegrationTests.Support;

public sealed record BusinessRecordState(
    long Version,
    string DataJson,
    Guid? OwnerDepartmentId,
    Guid ModifiedBy,
    DateTimeOffset ModifiedAt);

public sealed record BusinessRecordDeleteState(
    long Version,
    DateTimeOffset? DeletedAt,
    Guid? DeletedBy,
    Guid ModifiedBy);

public sealed record ExecutionRow(
    Guid Id,
    string Status,
    string? ResultCode,
    string? ResultMessage,
    string? OutputJson,
    Guid PrincipalId,
    Guid? ActiveDepartmentId,
    string? TargetEntityId,
    Guid? TargetRecordId,
    string CorrelationId,
    string InputHash,
    string RuleVersionsJson);

public sealed record AuditRow(
    Guid Id,
    Guid ExecutionId,
    string Action,
    string Result,
    Guid PrincipalId,
    Guid? ActiveDepartmentId,
    string? TargetEntityId,
    Guid? TargetRecordId,
    string CorrelationId,
    string InputHash,
    string RuleVersionsJson,
    string PayloadJson);

public sealed record OutboxRow(
    Guid Id,
    Guid ExecutionId,
    string EventType,
    string? AggregateType,
    Guid? AggregateId,
    string PayloadJson,
    string Status,
    string CorrelationId);

/// <summary>
/// Isolated temporary PostgreSQL database for Operation integration tests. Creates
/// <c>lowcode_test_b1_&lt;guid&gt;</c>, applies all supported migrations in order and drops the
/// database WITH (FORCE) on dispose.
/// </summary>
public sealed class OperationTestDatabase : IAsyncLifetime
{
    private const string EnvironmentVariableName = PostgresFactAttribute.EnvironmentVariableName;

    private static readonly string[] MigrationFiles =
    [
        "001_definition_schema.sql",
        "002_business_record.sql",
        "003_record_relation_and_mapping.sql",
        "004_authorization_schema.sql",
        "005_principal_department.sql",
        "006_operation_workflow_runtime.sql",
        "008_bc_fix_operation_idempotency.sql",
        "009_bep_workflow_definition_immutability.sql",
        "010_bc_fix_workflow_event_inbox.sql",
        "011_a3_resource_authorization.sql",
        "013_workflow_operation_action_idempotency.sql",
        "015_bep_operation_execution_idempotency.sql",
        "016_a3_business_module_resource_authorization.sql",
        "018_operation_sequence_step_receipt.sql",
        "019_operation_execution_accepted_status.sql"
    ];

    private readonly string _adminConnectionString;
    private string _databaseName;
    private bool _shared;

    public OperationTestDatabase()
    {
        var admin = Environment.GetEnvironmentVariable(EnvironmentVariableName);
        if (string.IsNullOrWhiteSpace(admin))
        {
            throw new InvalidOperationException(
                $"{EnvironmentVariableName} is not set. PostgreSQL integration tests cannot run without a connection string.");
        }

        _adminConnectionString = admin;
        _databaseName = "lowcode_test_b1_" + Guid.NewGuid().ToString("N");

        var builder = new NpgsqlConnectionStringBuilder(admin)
        {
            Database = _databaseName,
            Pooling = false
        };
        ConnectionString = builder.ConnectionString;
    }

    public string DatabaseName => _databaseName;

    public string ConnectionString { get; private set; }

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
            "lowcode_test_b1",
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

    public async Task<Guid?> GetApplicationDbIdAsync(string applicationCode)
    {
        await using var connection = await OpenConnectionAsync().ConfigureAwait(false);
        await using var command = new NpgsqlCommand(
            "SELECT id FROM definition.application WHERE application_code = @code",
            connection);
        command.Parameters.AddWithValue("code", applicationCode);
        var value = await command.ExecuteScalarAsync().ConfigureAwait(false);
        return value is Guid id ? id : null;
    }

    public async Task<BusinessRecordState?> GetRecordStateAsync(Guid recordId)
    {
        await using var connection = await OpenConnectionAsync().ConfigureAwait(false);
        await using var command = new NpgsqlCommand(
            """
            SELECT version, data::text, owner_department_id, modified_by, modified_at
            FROM business.business_record
            WHERE id = @id
            """,
            connection);
        command.Parameters.AddWithValue("id", recordId);
        await using var reader = await command.ExecuteReaderAsync().ConfigureAwait(false);
        if (!await reader.ReadAsync().ConfigureAwait(false))
        {
            return null;
        }

        return new BusinessRecordState(
            reader.GetInt64(0),
            reader.GetString(1),
            reader.IsDBNull(2) ? null : reader.GetGuid(2),
            reader.GetGuid(3),
            reader.GetFieldValue<DateTimeOffset>(4));
    }

    /// <summary>
    /// Seeds business input records directly into this isolated PostgreSQL test database.
    /// Test setup must not enable legacy runtime CRUD writes to arrange fixture data.
    /// </summary>
    public async Task<Guid> SeedBusinessRecordAsync(
        Guid applicationId,
        string entityCode,
        Guid ownerPrincipalId,
        int definitionVersion,
        int mappingVersion,
        string dataJson)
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
                SELECT id, department_id
                FROM auth.principal
                WHERE id = @owner_principal_id
                  AND is_active = TRUE
            )
            INSERT INTO business.business_record
                (id, application_id, entity_id, definition_version, mapping_version,
                 owner_department_id, owner_user_id, created_by, created_at,
                 modified_by, modified_at, version, data)
            SELECT @record_id, @application_id, target.entity_id, @definition_version, @mapping_version,
                   owner.department_id, owner.id, owner.id, now(),
                   owner.id, now(), 1, @data::jsonb
            FROM target CROSS JOIN owner
            RETURNING id
            """,
            connection);
        command.Parameters.AddWithValue("application_id", applicationId);
        command.Parameters.AddWithValue("entity_code", entityCode);
        command.Parameters.AddWithValue("owner_principal_id", ownerPrincipalId);
        command.Parameters.AddWithValue("definition_version", definitionVersion);
        command.Parameters.AddWithValue("mapping_version", mappingVersion);
        command.Parameters.AddWithValue("record_id", recordId);
        command.Parameters.AddWithValue("data", dataJson);

        var result = await command.ExecuteScalarAsync().ConfigureAwait(false);
        if (result is not Guid seededId)
        {
            throw new InvalidOperationException(
                $"Could not seed Operation fixture for entity '{entityCode}': application/entity or active owner principal was not found.");
        }

        return seededId;
    }

    public async Task<BusinessRecordDeleteState?> GetRecordDeleteStateAsync(Guid recordId)
    {
        await using var connection = await OpenConnectionAsync().ConfigureAwait(false);
        await using var command = new NpgsqlCommand(
            """
            SELECT version, deleted_at, deleted_by, modified_by
            FROM business.business_record
            WHERE id = @id
            """,
            connection);
        command.Parameters.AddWithValue("id", recordId);
        await using var reader = await command.ExecuteReaderAsync().ConfigureAwait(false);
        if (!await reader.ReadAsync().ConfigureAwait(false))
        {
            return null;
        }

        return new BusinessRecordDeleteState(
            reader.GetInt64(0),
            reader.IsDBNull(1) ? null : reader.GetFieldValue<DateTimeOffset>(1),
            reader.IsDBNull(2) ? null : reader.GetGuid(2),
            reader.GetGuid(3));
    }

    public async Task<long> CountBusinessRecordsAsync(string applicationCode, string entityCode)
    {
        await using var connection = await OpenConnectionAsync().ConfigureAwait(false);
        await using var command = new NpgsqlCommand(
            """
            SELECT COUNT(*)
            FROM business.business_record br
            JOIN definition.application a ON a.id = br.application_id
            JOIN definition.definition d ON d.id = br.entity_id
            WHERE a.application_code = @application_code
              AND d.definition_type = 'entity'
              AND d.definition_code = @entity_code
            """,
            connection);
        command.Parameters.AddWithValue("application_code", applicationCode);
        command.Parameters.AddWithValue("entity_code", entityCode);
        return Convert.ToInt64(
            await command.ExecuteScalarAsync().ConfigureAwait(false),
            CultureInfo.InvariantCulture);
    }

    public async Task SetRecordOwnerDepartmentAsync(Guid recordId, Guid? departmentId)
    {
        await using var connection = await OpenConnectionAsync().ConfigureAwait(false);
        await using var command = new NpgsqlCommand(
            """
            UPDATE business.business_record
            SET owner_department_id = @department_id
            WHERE id = @id
            """,
            connection);
        command.Parameters.AddWithValue("department_id", (object?)departmentId ?? DBNull.Value);
        command.Parameters.AddWithValue("id", recordId);
        await command.ExecuteNonQueryAsync().ConfigureAwait(false);
    }

    public Task<long> CountExecutionAsync() => CountAsync("SELECT COUNT(*) FROM operation.execution");

    public Task<long> CountIdempotencyAsync() => CountAsync("SELECT COUNT(*) FROM operation.idempotency_record");

    public Task<long> CountAuditAsync() => CountAsync("SELECT COUNT(*) FROM operation.audit_event");

    public Task<long> CountOutboxAsync() => CountAsync("SELECT COUNT(*) FROM operation.outbox_event");

    public async Task<IReadOnlyList<ExecutionRow>> ListExecutionsAsync()
    {
        var rows = new List<ExecutionRow>();
        await using var connection = await OpenConnectionAsync().ConfigureAwait(false);
        await using var command = new NpgsqlCommand(
            """
            SELECT id, status, result_code, result_message, output::text, principal_id,
                   active_department_id, target_entity_id, target_record_id, correlation_id,
                   input_hash, rule_versions::text
            FROM operation.execution
            ORDER BY started_at ASC, id ASC
            """,
            connection);
        await using var reader = await command.ExecuteReaderAsync().ConfigureAwait(false);
        while (await reader.ReadAsync().ConfigureAwait(false))
        {
            rows.Add(new ExecutionRow(
                reader.GetGuid(0),
                reader.GetString(1),
                reader.IsDBNull(2) ? null : reader.GetString(2),
                reader.IsDBNull(3) ? null : reader.GetString(3),
                reader.IsDBNull(4) ? null : reader.GetString(4),
                reader.GetGuid(5),
                reader.IsDBNull(6) ? null : reader.GetGuid(6),
                reader.IsDBNull(7) ? null : reader.GetString(7),
                reader.IsDBNull(8) ? null : reader.GetGuid(8),
                reader.GetString(9),
                reader.GetString(10),
                reader.GetString(11)));
        }

        return rows;
    }

    public async Task<IReadOnlyList<string>> ListIdempotencyStatusesAsync()
    {
        var rows = new List<string>();
        await using var connection = await OpenConnectionAsync().ConfigureAwait(false);
        await using var command = new NpgsqlCommand(
            "SELECT status FROM operation.idempotency_record ORDER BY created_at ASC, id ASC",
            connection);
        await using var reader = await command.ExecuteReaderAsync().ConfigureAwait(false);
        while (await reader.ReadAsync().ConfigureAwait(false))
        {
            rows.Add(reader.GetString(0));
        }

        return rows;
    }

    public async Task<IReadOnlyList<AuditRow>> ListAuditsAsync()
    {
        var rows = new List<AuditRow>();
        await using var connection = await OpenConnectionAsync().ConfigureAwait(false);
        await using var command = new NpgsqlCommand(
            """
            SELECT id, execution_id, action, result, principal_id, active_department_id,
                   target_entity_id, target_record_id, correlation_id, input_hash,
                   rule_versions::text, payload::text
            FROM operation.audit_event
            ORDER BY occurred_at ASC, id ASC
            """,
            connection);
        await using var reader = await command.ExecuteReaderAsync().ConfigureAwait(false);
        while (await reader.ReadAsync().ConfigureAwait(false))
        {
            rows.Add(new AuditRow(
                reader.GetGuid(0),
                reader.GetGuid(1),
                reader.GetString(2),
                reader.GetString(3),
                reader.GetGuid(4),
                reader.IsDBNull(5) ? null : reader.GetGuid(5),
                reader.IsDBNull(6) ? null : reader.GetString(6),
                reader.IsDBNull(7) ? null : reader.GetGuid(7),
                reader.GetString(8),
                reader.GetString(9),
                reader.GetString(10),
                reader.GetString(11)));
        }

        return rows;
    }

    public async Task<IReadOnlyList<OutboxRow>> ListOutboxAsync()
    {
        var rows = new List<OutboxRow>();
        await using var connection = await OpenConnectionAsync().ConfigureAwait(false);
        await using var command = new NpgsqlCommand(
            """
            SELECT id, execution_id, event_type, aggregate_type, aggregate_id, payload::text,
                   status, correlation_id
            FROM operation.outbox_event
            ORDER BY created_at ASC, id ASC
            """,
            connection);
        await using var reader = await command.ExecuteReaderAsync().ConfigureAwait(false);
        while (await reader.ReadAsync().ConfigureAwait(false))
        {
            rows.Add(new OutboxRow(
                reader.GetGuid(0),
                reader.GetGuid(1),
                reader.GetString(2),
                reader.IsDBNull(3) ? null : reader.GetString(3),
                reader.IsDBNull(4) ? null : reader.GetGuid(4),
                reader.GetString(5),
                reader.GetString(6),
                reader.GetString(7)));
        }

        return rows;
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
            if (File.Exists(Path.Combine(candidate, "006_operation_workflow_runtime.sql")))
            {
                return candidate;
            }

            directory = directory.Parent;
        }

        throw new DirectoryNotFoundException("Could not locate database/migrations.");
    }
}
