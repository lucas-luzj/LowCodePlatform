using LowCodePlatform.Operation.IntegrationTests.Support;
using Npgsql;
using Xunit;

namespace LowCodePlatform.Operation.IntegrationTests.Security;

public sealed class IdempotencyMigrationTests
{
    private static readonly string[] Pre008Migrations =
    [
        "001_definition_schema.sql",
        "002_business_record.sql",
        "003_record_relation_and_mapping.sql",
        "004_authorization_schema.sql",
        "005_principal_department.sql",
        "006_operation_workflow_runtime.sql"
    ];

    [PostgresFact]
    public async Task I09_Migration008_OnEmptyDatabase_IsIdempotent()
    {
        var admin = GetAdminConnectionString();
        var databaseName = "lowcode_test_b1_mig_" + Guid.NewGuid().ToString("N");
        await CreateDatabaseAsync(admin, databaseName);
        try
        {
            var connectionString = BuildDatabaseConnectionString(admin, databaseName);
            await ApplyMigrationsAsync(connectionString, Pre008Migrations);
            var sql008 = await ReadMigrationAsync("008_bc_fix_operation_idempotency.sql");

            await ExecuteAsync(connectionString, sql008);
            await ExecuteAsync(connectionString, sql008);

            Assert.True(await ColumnExistsAsync(connectionString, "operation", "idempotency_record", "principal_id"));
            Assert.True(await ColumnExistsAsync(connectionString, "operation", "idempotency_record", "active_department_id"));
            Assert.True(await ColumnExistsAsync(connectionString, "operation", "idempotency_record", "target_record_id"));
            Assert.True(await ColumnExistsAsync(connectionString, "operation", "idempotency_record", "expected_version"));
            Assert.True(await ColumnExistsAsync(connectionString, "operation", "idempotency_record", "request_fingerprint"));
            Assert.True(await IndexExistsAsync(connectionString, "operation", "uq_operation_idempotency_principal"));
            Assert.False(await ConstraintExistsAsync(connectionString, "operation", "idempotency_record", "uq_operation_idempotency"));
        }
        finally
        {
            await DropDatabaseAsync(admin, databaseName);
        }
    }

    [PostgresFact]
    public async Task I10_Migration008_OnLegacyData_BackfillsAndIsIdempotent()
    {
        var admin = GetAdminConnectionString();
        var databaseName = "lowcode_test_b1_mig_" + Guid.NewGuid().ToString("N");
        await CreateDatabaseAsync(admin, databaseName);
        try
        {
            var connectionString = BuildDatabaseConnectionString(admin, databaseName);
            await ApplyMigrationsAsync(connectionString, Pre008Migrations);

            var applicationId = Guid.NewGuid();
            var principalId = Guid.NewGuid();
            var departmentId = Guid.NewGuid();
            var targetRecordId = Guid.NewGuid();
            var executionId = Guid.NewGuid();
            var idempotencyId = Guid.NewGuid();
            const string inputHash = "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef";

            await ExecuteAsync(
                connectionString,
                """
                INSERT INTO operation.execution
                    (id, application_id, operation_id, operation_version, principal_id, active_department_id,
                     target_entity_id, target_record_id, idempotency_key, input_hash, status, correlation_id,
                     started_at, completed_at, rule_versions)
                VALUES
                    (@id, @application_id, 'submit_sales_order', 1, @principal_id, @department_id,
                     'sales_order', @target_record_id, 'legacy-key', @input_hash, 'Succeeded', 'legacy-corr',
                     now(), now(), '[]'::jsonb)
                """,
                ("id", executionId),
                ("application_id", applicationId),
                ("principal_id", principalId),
                ("department_id", departmentId),
                ("target_record_id", targetRecordId),
                ("input_hash", inputHash));

            await ExecuteAsync(
                connectionString,
                """
                INSERT INTO operation.idempotency_record
                    (id, application_id, operation_id, operation_version, idempotency_key, input_hash,
                     status, execution_id, created_at, updated_at)
                VALUES
                    (@id, @application_id, 'submit_sales_order', 1, 'legacy-key', @input_hash,
                     'Completed', @execution_id, now(), now())
                """,
                ("id", idempotencyId),
                ("application_id", applicationId),
                ("input_hash", inputHash),
                ("execution_id", executionId));

            var sql008 = await ReadMigrationAsync("008_bc_fix_operation_idempotency.sql");
            await ExecuteAsync(connectionString, sql008);

            var legacyRow = await GetIdempotencyRowAsync(connectionString, idempotencyId);
            Assert.NotNull(legacyRow);
            Assert.Equal(principalId, legacyRow!.PrincipalId);
            Assert.Equal<Guid?>(departmentId, legacyRow.ActiveDepartmentId);
            Assert.Equal<Guid?>(targetRecordId, legacyRow.TargetRecordId);
            Assert.Null(legacyRow.ExpectedVersion);
            Assert.Equal("legacy:" + inputHash, legacyRow.RequestFingerprint);

            // A new-format row written after the migration must not be rewritten by a re-run.
            var newExecutionId = Guid.NewGuid();
            var newIdempotencyId = Guid.NewGuid();
            const string newFingerprint = "ffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffff";
            await ExecuteAsync(
                connectionString,
                """
                INSERT INTO operation.execution
                    (id, application_id, operation_id, operation_version, principal_id, active_department_id,
                     target_entity_id, target_record_id, idempotency_key, input_hash, status, correlation_id,
                     started_at, completed_at, rule_versions)
                VALUES
                    (@id, @application_id, 'submit_sales_order', 1, @principal_id, NULL,
                     'sales_order', @target_record_id, 'new-key', @input_hash, 'Succeeded', 'new-corr',
                     now(), now(), '[]'::jsonb)
                """,
                ("id", newExecutionId),
                ("application_id", applicationId),
                ("principal_id", principalId),
                ("target_record_id", targetRecordId),
                ("input_hash", inputHash));
            await ExecuteAsync(
                connectionString,
                """
                INSERT INTO operation.idempotency_record
                    (id, application_id, operation_id, operation_version, principal_id, idempotency_key,
                     input_hash, active_department_id, target_record_id, expected_version, request_fingerprint,
                     status, execution_id, created_at, updated_at)
                VALUES
                    (@id, @application_id, 'submit_sales_order', 1, @principal_id, 'new-key',
                     @input_hash, NULL, @target_record_id, 2, @request_fingerprint,
                     'Completed', @execution_id, now(), now())
                """,
                ("id", newIdempotencyId),
                ("application_id", applicationId),
                ("principal_id", principalId),
                ("input_hash", inputHash),
                ("target_record_id", targetRecordId),
                ("request_fingerprint", newFingerprint),
                ("execution_id", newExecutionId));

            await ExecuteAsync(connectionString, sql008);
            await ExecuteAsync(connectionString, sql008);

            var legacyAfterRerun = await GetIdempotencyRowAsync(connectionString, idempotencyId);
            Assert.Equal("legacy:" + inputHash, legacyAfterRerun!.RequestFingerprint);
            Assert.Equal(principalId, legacyAfterRerun.PrincipalId);

            var newAfterRerun = await GetIdempotencyRowAsync(connectionString, newIdempotencyId);
            Assert.Equal(newFingerprint, newAfterRerun!.RequestFingerprint);
            Assert.Equal<long?>(2L, newAfterRerun.ExpectedVersion);
            Assert.Null(newAfterRerun.ActiveDepartmentId);
            Assert.Equal(2L, await CountAsync(connectionString, "SELECT COUNT(*) FROM operation.idempotency_record"));
        }
        finally
        {
            await DropDatabaseAsync(admin, databaseName);
        }
    }

    private static string GetAdminConnectionString()
    {
        var value = Environment.GetEnvironmentVariable(PostgresFactAttribute.EnvironmentVariableName);
        if (string.IsNullOrWhiteSpace(value))
        {
            throw new InvalidOperationException(
                $"{PostgresFactAttribute.EnvironmentVariableName} is not set. PostgreSQL integration tests cannot run without a connection string.");
        }

        return value;
    }

    private static string BuildDatabaseConnectionString(string adminConnectionString, string databaseName)
    {
        var builder = new NpgsqlConnectionStringBuilder(adminConnectionString)
        {
            Database = databaseName,
            Pooling = false
        };
        return builder.ConnectionString;
    }

    private static async Task CreateDatabaseAsync(string adminConnectionString, string databaseName)
    {
        var builder = new NpgsqlConnectionStringBuilder(adminConnectionString) { Pooling = false };
        if (string.IsNullOrWhiteSpace(builder.Database))
        {
            builder.Database = "postgres";
        }

        await using var connection = new NpgsqlConnection(builder.ConnectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand($"CREATE DATABASE \"{databaseName}\"", connection);
        await command.ExecuteNonQueryAsync();
    }

    private static async Task DropDatabaseAsync(string adminConnectionString, string databaseName)
    {
        NpgsqlConnection.ClearAllPools();
        try
        {
            var builder = new NpgsqlConnectionStringBuilder(adminConnectionString) { Pooling = false };
            if (string.IsNullOrWhiteSpace(builder.Database))
            {
                builder.Database = "postgres";
            }

            await using var connection = new NpgsqlConnection(builder.ConnectionString);
            await connection.OpenAsync();
            await using var command = new NpgsqlCommand(
                $"DROP DATABASE IF EXISTS \"{databaseName}\" WITH (FORCE)",
                connection);
            await command.ExecuteNonQueryAsync();
        }
        catch (PostgresException)
        {
            // Best-effort cleanup; do not mask test failures.
        }
    }

    private static async Task ApplyMigrationsAsync(string connectionString, IEnumerable<string> migrationFiles)
    {
        var directory = FindMigrationsDirectory();
        foreach (var fileName in migrationFiles)
        {
            var sql = await File.ReadAllTextAsync(Path.Combine(directory, fileName));
            await ExecuteAsync(connectionString, sql);
        }
    }

    private static async Task<string> ReadMigrationAsync(string fileName)
    {
        var directory = FindMigrationsDirectory();
        return await File.ReadAllTextAsync(Path.Combine(directory, fileName));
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

    private static async Task ExecuteAsync(
        string connectionString,
        string sql,
        params (string Name, object? Value)[] parameters)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection) { CommandTimeout = 120 };
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value ?? DBNull.Value);
        }

        await command.ExecuteNonQueryAsync();
    }

    private static async Task<LegacyIdempotencyRow?> GetIdempotencyRowAsync(string connectionString, Guid id)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(
            """
            SELECT principal_id, active_department_id, target_record_id, expected_version, request_fingerprint
            FROM operation.idempotency_record
            WHERE id = @id
            """,
            connection);
        command.Parameters.AddWithValue("id", id);
        await using var reader = await command.ExecuteReaderAsync();
        if (!await reader.ReadAsync())
        {
            return null;
        }

        return new LegacyIdempotencyRow(
            reader.GetGuid(0),
            reader.IsDBNull(1) ? null : reader.GetGuid(1),
            reader.IsDBNull(2) ? null : reader.GetGuid(2),
            reader.IsDBNull(3) ? null : reader.GetInt64(3),
            reader.GetString(4));
    }

    private static async Task<long> CountAsync(string connectionString, string sql)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        return Convert.ToInt64(await command.ExecuteScalarAsync(), System.Globalization.CultureInfo.InvariantCulture);
    }

    private static async Task<bool> ColumnExistsAsync(
        string connectionString,
        string schema,
        string table,
        string column)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(
            """
            SELECT EXISTS (
                SELECT 1 FROM information_schema.columns
                WHERE table_schema = @schema AND table_name = @table AND column_name = @column
            )
            """,
            connection);
        command.Parameters.AddWithValue("schema", schema);
        command.Parameters.AddWithValue("table", table);
        command.Parameters.AddWithValue("column", column);
        return (bool)(await command.ExecuteScalarAsync())!;
    }

    private static async Task<bool> IndexExistsAsync(string connectionString, string schema, string indexName)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(
            """
            SELECT EXISTS (
                SELECT 1 FROM pg_indexes
                WHERE schemaname = @schema AND indexname = @index
            )
            """,
            connection);
        command.Parameters.AddWithValue("schema", schema);
        command.Parameters.AddWithValue("index", indexName);
        return (bool)(await command.ExecuteScalarAsync())!;
    }

    private static async Task<bool> ConstraintExistsAsync(
        string connectionString,
        string schema,
        string table,
        string constraintName)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(
            """
            SELECT EXISTS (
                SELECT 1
                FROM pg_constraint c
                JOIN pg_class t ON t.oid = c.conrelid
                JOIN pg_namespace n ON n.oid = t.relnamespace
                WHERE n.nspname = @schema AND t.relname = @table AND c.conname = @constraint
            )
            """,
            connection);
        command.Parameters.AddWithValue("schema", schema);
        command.Parameters.AddWithValue("table", table);
        command.Parameters.AddWithValue("constraint", constraintName);
        return (bool)(await command.ExecuteScalarAsync())!;
    }

    private sealed record LegacyIdempotencyRow(
        Guid PrincipalId,
        Guid? ActiveDepartmentId,
        Guid? TargetRecordId,
        long? ExpectedVersion,
        string RequestFingerprint);
}
