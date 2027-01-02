using System.Globalization;
using LowCodePlatform.Authorization.Infrastructure.Persistence;
using LowCodePlatform.IntegrationTestSupport;
using Npgsql;
using Xunit;

namespace LowCodePlatform.Workflow.IntegrationTests.Support;

public sealed record OperationExecutionRow(
    Guid Id,
    string OperationId,
    int OperationVersion,
    string Status,
    string? IdempotencyKey,
    Guid PrincipalId,
    string? TargetEntityId,
    Guid? TargetRecordId,
    string CorrelationId,
    string? ResultCode);

public sealed record AuditEventRow(
    Guid Id,
    Guid ExecutionId,
    string OperationId,
    string Result,
    string CorrelationId);

public sealed record OutboxEventRow(
    Guid Id,
    Guid ExecutionId,
    string EventType,
    string Status);

public sealed record WorkflowInstanceRow(
    Guid Id,
    Guid ApplicationId,
    string WorkflowId,
    int WorkflowVersion,
    string? BusinessKey,
    string Status,
    string? CurrentStepId,
    string ContextJson,
    Guid PrincipalId,
    string CorrelationId,
    DateTimeOffset CreatedAt,
    DateTimeOffset? CompletedAt);

public sealed record WorkflowDefinitionRow(
    Guid Id,
    Guid ApplicationId,
    string WorkflowId,
    int Version,
    string Status,
    string ContentHash,
    string ContentJson,
    DateTimeOffset? PublishedAt);

public sealed record WorkflowTaskRow(
    Guid Id,
    Guid InstanceId,
    string StepId,
    string Status,
    Guid? AssigneePrincipalId,
    Guid? ClaimedBy,
    string CandidateRolesJson,
    string CandidateDepartmentsJson,
    string? ResultJson,
    Guid? CompletedBy);

/// <summary>
/// Isolated temporary PostgreSQL database for Workflow integration tests. Creates
/// <c>lowcode_test_b4_&lt;guid&gt;</c>, applies the supported migrations through 010 and drops the
/// database WITH (FORCE) on dispose.
/// </summary>
public sealed class WorkflowTestDatabase : IAsyncLifetime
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
        "016_a3_business_module_resource_authorization.sql",
        "019_operation_execution_accepted_status.sql"
    ];

    private readonly string _adminConnectionString;
    private string _databaseName;
    private bool _shared;

    public WorkflowTestDatabase()
    {
        var admin = Environment.GetEnvironmentVariable(EnvironmentVariableName);
        if (string.IsNullOrWhiteSpace(admin))
        {
            throw new InvalidOperationException(
                $"{EnvironmentVariableName} is not set. PostgreSQL integration tests cannot run without a connection string.");
        }

        _adminConnectionString = admin;
        _databaseName = "lowcode_test_b4_" + Guid.NewGuid().ToString("N");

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
            "lowcode_test_b4",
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

    /// <summary>
    /// Seeds a business record directly into this isolated PostgreSQL test database.
    /// Workflow tests arrange input records here; they must not reopen the disabled legacy
    /// runtime CRUD endpoint merely to create fixtures.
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
                $"Could not seed workflow fixture for entity '{entityCode}': application/entity or active owner principal was not found.");
        }

        return seededId;
    }

    public async Task<WorkflowInstanceRow?> GetWorkflowInstanceRowAsync(Guid id)
    {
        await using var connection = await OpenConnectionAsync().ConfigureAwait(false);
        await using var command = new NpgsqlCommand(
            """
            SELECT id, application_id, workflow_id, workflow_version, business_key, status,
                   current_step_id, context::text, principal_id, correlation_id, created_at, completed_at
            FROM workflow.instance
            WHERE id = @id
            """,
            connection);
        command.Parameters.AddWithValue("id", id);
        await using var reader = await command.ExecuteReaderAsync().ConfigureAwait(false);
        if (!await reader.ReadAsync().ConfigureAwait(false))
        {
            return null;
        }

        return new WorkflowInstanceRow(
            reader.GetGuid(0),
            reader.GetGuid(1),
            reader.GetString(2),
            reader.GetInt32(3),
            reader.IsDBNull(4) ? null : reader.GetString(4),
            reader.GetString(5),
            reader.IsDBNull(6) ? null : reader.GetString(6),
            reader.GetString(7),
            reader.GetGuid(8),
            reader.GetString(9),
            reader.GetFieldValue<DateTimeOffset>(10),
            reader.IsDBNull(11) ? null : reader.GetFieldValue<DateTimeOffset>(11));
    }

    public async Task<WorkflowDefinitionRow?> GetWorkflowDefinitionRowAsync(
        string applicationCode,
        string workflowId,
        int version)
    {
        await using var connection = await OpenConnectionAsync().ConfigureAwait(false);
        await using var command = new NpgsqlCommand(
            """
            SELECT d.id, d.application_id, d.workflow_id, d.version, d.status, d.content_hash,
                   d.content::text, d.published_at
            FROM workflow.definition d
            JOIN definition.application a ON a.id = d.application_id
            WHERE a.application_code = @application_code
              AND d.workflow_id = @workflow_id
              AND d.version = @version
            """,
            connection);
        command.Parameters.AddWithValue("application_code", applicationCode);
        command.Parameters.AddWithValue("workflow_id", workflowId);
        command.Parameters.AddWithValue("version", version);
        await using var reader = await command.ExecuteReaderAsync().ConfigureAwait(false);
        if (!await reader.ReadAsync().ConfigureAwait(false))
        {
            return null;
        }

        return new WorkflowDefinitionRow(
            reader.GetGuid(0),
            reader.GetGuid(1),
            reader.GetString(2),
            reader.GetInt32(3),
            reader.GetString(4),
            reader.GetString(5),
            reader.GetString(6),
            reader.IsDBNull(7) ? null : reader.GetFieldValue<DateTimeOffset>(7));
    }

    public async Task<WorkflowTaskRow?> GetWorkflowTaskRowAsync(Guid taskId)
    {
        await using var connection = await OpenConnectionAsync().ConfigureAwait(false);
        await using var command = new NpgsqlCommand(
            """
            SELECT id, instance_id, step_id, status, assignee_principal_id, claimed_by,
                   candidate_roles::text, candidate_departments::text, result::text, completed_by
            FROM workflow.human_task
            WHERE id = @id
            """,
            connection);
        command.Parameters.AddWithValue("id", taskId);
        await using var reader = await command.ExecuteReaderAsync().ConfigureAwait(false);
        if (!await reader.ReadAsync().ConfigureAwait(false))
        {
            return null;
        }

        return new WorkflowTaskRow(
            reader.GetGuid(0),
            reader.GetGuid(1),
            reader.GetString(2),
            reader.GetString(3),
            reader.IsDBNull(4) ? null : reader.GetGuid(4),
            reader.IsDBNull(5) ? null : reader.GetGuid(5),
            reader.GetString(6),
            reader.GetString(7),
            reader.IsDBNull(8) ? null : reader.GetString(8),
            reader.IsDBNull(9) ? null : reader.GetGuid(9));
    }

    public async Task<int> CountProcessedEventsAsync(Guid instanceId)
    {
        await using var connection = await OpenConnectionAsync().ConfigureAwait(false);
        await using var command = new NpgsqlCommand(
            "SELECT COUNT(*) FROM workflow.event_inbox WHERE instance_id = @instance_id",
            connection);
        command.Parameters.AddWithValue("instance_id", instanceId);
        return Convert.ToInt32(await command.ExecuteScalarAsync().ConfigureAwait(false), CultureInfo.InvariantCulture);
    }

    public async Task<IReadOnlyList<OperationExecutionRow>> ListOperationExecutionsAsync()
    {
        var rows = new List<OperationExecutionRow>();
        await using var connection = await OpenConnectionAsync().ConfigureAwait(false);
        await using var command = new NpgsqlCommand(
            """
            SELECT id, operation_id, operation_version, status, idempotency_key, principal_id,
                   target_entity_id, target_record_id, correlation_id, result_code
            FROM operation.execution
            ORDER BY started_at ASC, id ASC
            """,
            connection);
        await using var reader = await command.ExecuteReaderAsync().ConfigureAwait(false);
        while (await reader.ReadAsync().ConfigureAwait(false))
        {
            rows.Add(new OperationExecutionRow(
                reader.GetGuid(0),
                reader.GetString(1),
                reader.GetInt32(2),
                reader.GetString(3),
                reader.IsDBNull(4) ? null : reader.GetString(4),
                reader.GetGuid(5),
                reader.IsDBNull(6) ? null : reader.GetString(6),
                reader.IsDBNull(7) ? null : reader.GetGuid(7),
                reader.GetString(8),
                reader.IsDBNull(9) ? null : reader.GetString(9)));
        }

        return rows;
    }

    public async Task<OperationExecutionRow?> GetOperationExecutionAsync(Guid executionId)
    {
        var executions = await ListOperationExecutionsAsync().ConfigureAwait(false);
        return executions.FirstOrDefault(execution => execution.Id == executionId);
    }

    public async Task<IReadOnlyList<AuditEventRow>> ListAuditsForExecutionAsync(Guid executionId)
    {
        var rows = new List<AuditEventRow>();
        await using var connection = await OpenConnectionAsync().ConfigureAwait(false);
        await using var command = new NpgsqlCommand(
            """
            SELECT id, execution_id, operation_id, result, correlation_id
            FROM operation.audit_event
            WHERE execution_id = @execution_id
            ORDER BY occurred_at ASC, id ASC
            """,
            connection);
        command.Parameters.AddWithValue("execution_id", executionId);
        await using var reader = await command.ExecuteReaderAsync().ConfigureAwait(false);
        while (await reader.ReadAsync().ConfigureAwait(false))
        {
            rows.Add(new AuditEventRow(
                reader.GetGuid(0),
                reader.GetGuid(1),
                reader.GetString(2),
                reader.GetString(3),
                reader.GetString(4)));
        }

        return rows;
    }

    public async Task<IReadOnlyList<OutboxEventRow>> ListOutboxForExecutionAsync(Guid executionId)
    {
        var rows = new List<OutboxEventRow>();
        await using var connection = await OpenConnectionAsync().ConfigureAwait(false);
        await using var command = new NpgsqlCommand(
            """
            SELECT id, execution_id, event_type, status
            FROM operation.outbox_event
            WHERE execution_id = @execution_id
            ORDER BY created_at ASC, id ASC
            """,
            connection);
        command.Parameters.AddWithValue("execution_id", executionId);
        await using var reader = await command.ExecuteReaderAsync().ConfigureAwait(false);
        while (await reader.ReadAsync().ConfigureAwait(false))
        {
            rows.Add(new OutboxEventRow(
                reader.GetGuid(0),
                reader.GetGuid(1),
                reader.GetString(2),
                reader.GetString(3)));
        }

        return rows;
    }

    public async Task<IReadOnlyList<(string Result, string DetailsJson)>> ListHttpRequestAuditsAsync(string resourceId)
    {
        var rows = new List<(string Result, string DetailsJson)>();
        await using var connection = await OpenConnectionAsync().ConfigureAwait(false);
        await using var command = new NpgsqlCommand(
            """
            SELECT result, details::text
            FROM auth.audit_event
            WHERE action = 'http.request' AND resource_id = @resource_id
            ORDER BY occurred_at ASC, id ASC
            """,
            connection);
        command.Parameters.AddWithValue("resource_id", resourceId);
        await using var reader = await command.ExecuteReaderAsync().ConfigureAwait(false);
        while (await reader.ReadAsync().ConfigureAwait(false))
        {
            rows.Add((
                reader.IsDBNull(0) ? string.Empty : reader.GetString(0),
                reader.GetString(1)));
        }

        return rows;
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
