using LowCodePlatform.Query.IntegrationTests.Support;
using Npgsql;
using Xunit;

namespace LowCodePlatform.Query.IntegrationTests.Authorization;

public sealed class AuthorizationMigrationTests : IAsyncLifetime
{
    private readonly AuthorizationTestDatabase _database = new();

    public Task InitializeAsync() => _database.InitializeAsync(GetType());

    public Task DisposeAsync() => _database.DisposeAsync();

    [PostgresFact]
    public async Task Migrations_004_RunIdempotentlyAndCreateObjects()
    {
        // InitializeAsync already ran 001 -> 002 -> 003 -> 004 once.
        var departmentId = await _database.CreateDepartmentAsync("sales", "销售部");

        // Re-running 004 must be safe and must not destroy existing data.
        await _database.MigrationRunner.MigrateAsync();
        await _database.MigrationRunner.MigrateAsync();

        await using var connection = await _database.OpenConnectionAsync();
        foreach (var table in new[]
                 {
                     "auth.department",
                     "auth.principal",
                     "auth.role",
                     "auth.principal_role",
                     "auth.access_policy"
                 })
        {
            await using var command = new NpgsqlCommand("SELECT to_regclass(@name)::text", connection);
            command.Parameters.AddWithValue("name", table);
            var resolved = await command.ExecuteScalarAsync();
            Assert.Equal(table, resolved as string);
        }

        await using (var indexCommand = new NpgsqlCommand(
                         """
                         SELECT COUNT(*)
                         FROM pg_indexes
                         WHERE schemaname = 'auth'
                           AND indexname IN ('ix_auth_access_policy_lookup', 'ix_auth_principal_role_dept')
                         """,
                         connection))
        {
            var indexCount = Convert.ToInt32(await indexCommand.ExecuteScalarAsync());
            Assert.Equal(2, indexCount);
        }

        Assert.Equal(1, await _database.CountRowsAsync("department"));
        await using (var verifyCommand = new NpgsqlCommand(
                         "SELECT code FROM auth.department WHERE id = @id",
                         connection))
        {
            verifyCommand.Parameters.AddWithValue("id", departmentId);
            Assert.Equal("sales", await verifyCommand.ExecuteScalarAsync() as string);
        }
    }

    [Fact]
    public void ResolveMigrationsDirectory_FindsAuthorizationMigration()
    {
        var directory = LowCodePlatform.Authorization.Infrastructure.Migrations.AuthorizationMigrationRunner
            .ResolveMigrationsDirectory();

        Assert.True(File.Exists(Path.Combine(directory, "004_authorization_schema.sql")));
        Assert.True(File.Exists(Path.Combine(directory, "005_principal_department.sql")));
        Assert.True(File.Exists(Path.Combine(directory, "011_a3_resource_authorization.sql")));
        Assert.True(File.Exists(Path.Combine(directory, "012_auth_principal_department_trigger_no_reactivate.sql")));
        Assert.True(File.Exists(Path.Combine(directory, "013_auth_access_policy_revision_trigger.sql")));
        Assert.True(File.Exists(Path.Combine(directory, "016_a3_business_module_resource_authorization.sql")));
    }

    [PostgresFact]
    public async Task Migrations_011_CreateResourcePolicyAndRevisionObjects_Idempotently()
    {
        var applicationId = await _database.CreateApplicationAsync($"a3_mig_{Guid.NewGuid():N}"[..24]);
        var policyId = Guid.NewGuid();

        await using var connection = await _database.OpenConnectionAsync();
        await using (var insertPolicy = new NpgsqlCommand(
                         """
                         INSERT INTO auth.resource_policy
                             (id, application_id, resource_type, resource_id, action, effect,
                              subject_type, subject_id, department_scope, department_id, status)
                         VALUES
                             (@id, @application_id, 'page', 'dashboard', 'read', 'permit',
                              'role', 'viewer', 'global', NULL, 'active')
                         """,
                         connection))
        {
            insertPolicy.Parameters.AddWithValue("id", policyId);
            insertPolicy.Parameters.AddWithValue("application_id", applicationId);
            await insertPolicy.ExecuteNonQueryAsync();
        }

        await using (var insertRevision = new NpgsqlCommand(
                         """
                         INSERT INTO auth.resource_policy_revision (application_id, revision)
                         VALUES (@application_id, 1)
                         """,
                         connection))
        {
            insertRevision.Parameters.AddWithValue("application_id", applicationId);
            await insertRevision.ExecuteNonQueryAsync();
        }

        // Re-running migrations twice must be safe and preserve existing rows.
        await _database.MigrationRunner.MigrateAsync();
        await _database.MigrationRunner.MigrateAsync();

        foreach (var table in new[] { "auth.resource_policy", "auth.resource_policy_revision" })
        {
            await using var command = new NpgsqlCommand("SELECT to_regclass(@name)::text", connection);
            command.Parameters.AddWithValue("name", table);
            Assert.Equal(table, await command.ExecuteScalarAsync() as string);
        }

        await using (var indexCommand = new NpgsqlCommand(
                         """
                         SELECT COUNT(*)
                         FROM pg_indexes
                         WHERE schemaname = 'auth'
                           AND indexname IN ('uq_auth_resource_policy_key', 'ix_auth_resource_policy_lookup')
                         """,
                         connection))
        {
            Assert.Equal(2, Convert.ToInt32(await indexCommand.ExecuteScalarAsync()));
        }

        await using (var verifyPolicy = new NpgsqlCommand(
                         "SELECT resource_id FROM auth.resource_policy WHERE id = @id",
                         connection))
        {
            verifyPolicy.Parameters.AddWithValue("id", policyId);
            Assert.Equal("dashboard", await verifyPolicy.ExecuteScalarAsync() as string);
        }

        await using (var verifyRevision = new NpgsqlCommand(
                         "SELECT revision FROM auth.resource_policy_revision WHERE application_id = @application_id",
                         connection))
        {
            verifyRevision.Parameters.AddWithValue("application_id", applicationId);
            Assert.Equal(1L, Convert.ToInt64(await verifyRevision.ExecuteScalarAsync()));
        }
    }

    [PostgresFact]
    public async Task ResourcePolicyConstraints_EnforceProtocolInvariants()
    {
        var applicationId = await _database.CreateApplicationAsync($"a3_chk_{Guid.NewGuid():N}"[..24]);
        var departmentId = await _database.CreateDepartmentAsync($"dept_{Guid.NewGuid():N}"[..16], "约束测试部门");

        await using var connection = await _database.OpenConnectionAsync();

        // Wildcard resource_id rejected (23514).
        await AssertResourcePolicySqlStateAsync(
            connection,
            applicationId,
            "page",
            "*",
            "read",
            "permit",
            "role",
            "viewer",
            "global",
            null,
            "23514");

        // Wildcard subject_id rejected (23514).
        await AssertResourcePolicySqlStateAsync(
            connection,
            applicationId,
            "page",
            "home",
            "read",
            "permit",
            "role",
            "*",
            "global",
            null,
            "23514");

        // Illegal combo resource_type='application', action='read' rejected (23514).
        await AssertResourcePolicySqlStateAsync(
            connection,
            applicationId,
            "application",
            applicationId.ToString("D"),
            "read",
            "permit",
            "role",
            "viewer",
            "global",
            null,
            "23514");

        // Illegal combo resource_type='page', action='delete' rejected (23514).
        await AssertResourcePolicySqlStateAsync(
            connection,
            applicationId,
            "page",
            "home",
            "delete",
            "permit",
            "role",
            "viewer",
            "global",
            null,
            "23514");

        // subject_type='principal' rejected (23514).
        await AssertResourcePolicySqlStateAsync(
            connection,
            applicationId,
            "page",
            "home",
            "read",
            "permit",
            "principal",
            Guid.NewGuid().ToString("D"),
            "global",
            null,
            "23514");

        // department_scope='global' with non-null department_id rejected (23514).
        await AssertResourcePolicySqlStateAsync(
            connection,
            applicationId,
            "page",
            "home",
            "read",
            "permit",
            "role",
            "viewer",
            "global",
            departmentId,
            "23514");

        // department_scope='exact_department' with null department_id rejected (23514).
        await AssertResourcePolicySqlStateAsync(
            connection,
            applicationId,
            "page",
            "home",
            "read",
            "permit",
            "role",
            "viewer",
            "exact_department",
            null,
            "23514");

        // NULLS NOT DISTINCT duplicate insert with department_id IS NULL rejected (23505).
        await InsertResourcePolicyAsync(
            connection,
            applicationId,
            "page",
            "unique_page",
            "read",
            "permit",
            "role",
            "viewer",
            "global",
            null);
        await AssertResourcePolicySqlStateAsync(
            connection,
            applicationId,
            "page",
            "unique_page",
            "read",
            "permit",
            "role",
            "viewer",
            "global",
            null,
            "23505");

        // auth.resource_policy_revision.revision = 0 rejected (23514).
        await using var revisionCommand = new NpgsqlCommand(
            """
            INSERT INTO auth.resource_policy_revision (application_id, revision)
            VALUES (@application_id, 0)
            """,
            connection);
        revisionCommand.Parameters.AddWithValue("application_id", applicationId);
        var revisionException = await Assert.ThrowsAsync<PostgresException>(() => revisionCommand.ExecuteNonQueryAsync());
        Assert.Equal("23514", revisionException.SqlState);
    }

    private static async Task AssertResourcePolicySqlStateAsync(
        NpgsqlConnection connection,
        Guid applicationId,
        string resourceType,
        string resourceId,
        string action,
        string effect,
        string subjectType,
        string subjectId,
        string departmentScope,
        Guid? departmentId,
        string expectedSqlState)
    {
        var exception = await Assert.ThrowsAsync<PostgresException>(() =>
            InsertResourcePolicyAsync(
                connection,
                applicationId,
                resourceType,
                resourceId,
                action,
                effect,
                subjectType,
                subjectId,
                departmentScope,
                departmentId));
        Assert.Equal(expectedSqlState, exception.SqlState);
    }

    private static async Task InsertResourcePolicyAsync(
        NpgsqlConnection connection,
        Guid applicationId,
        string resourceType,
        string resourceId,
        string action,
        string effect,
        string subjectType,
        string subjectId,
        string departmentScope,
        Guid? departmentId)
    {
        await using var command = new NpgsqlCommand(
            """
            INSERT INTO auth.resource_policy
                (id, application_id, resource_type, resource_id, action, effect,
                 subject_type, subject_id, department_scope, department_id, status)
            VALUES
                (@id, @application_id, @resource_type, @resource_id, @action, @effect,
                 @subject_type, @subject_id, @department_scope, @department_id, 'active')
            """,
            connection);
        command.Parameters.AddWithValue("id", Guid.NewGuid());
        command.Parameters.AddWithValue("application_id", applicationId);
        command.Parameters.AddWithValue("resource_type", resourceType);
        command.Parameters.AddWithValue("resource_id", resourceId);
        command.Parameters.AddWithValue("action", action);
        command.Parameters.AddWithValue("effect", effect);
        command.Parameters.AddWithValue("subject_type", subjectType);
        command.Parameters.AddWithValue("subject_id", subjectId);
        command.Parameters.AddWithValue("department_scope", departmentScope);
        command.Parameters.AddWithValue("department_id", (object?)departmentId ?? DBNull.Value);
        await command.ExecuteNonQueryAsync();
    }

    [PostgresFact]
    public async Task Migrations_016_EnableBusinessModuleResourceActions_AndRemainIdempotent()
    {
        var applicationId = await _database.CreateApplicationAsync($"a3_bm_{Guid.NewGuid():N}"[..24]);
        await _database.MigrationRunner.MigrateAsync();
        await _database.MigrationRunner.MigrateAsync();

        await using var connection = await _database.OpenConnectionAsync();
        await using (var valid = new NpgsqlCommand(
                         """
                         INSERT INTO auth.resource_policy
                             (id, application_id, resource_type, resource_id, action, effect,
                              subject_type, subject_id, department_scope, department_id, status)
                         VALUES
                             (@id, @application_id, 'business_module', 'sales_order', 'publish', 'permit',
                              'role', 'sales_manager', 'global', NULL, 'active')
                         """,
                         connection))
        {
            valid.Parameters.AddWithValue("id", Guid.NewGuid());
            valid.Parameters.AddWithValue("application_id", applicationId);
            Assert.Equal(1, await valid.ExecuteNonQueryAsync());
        }

        await using var invalid = new NpgsqlCommand(
            """
            INSERT INTO auth.resource_policy
                (id, application_id, resource_type, resource_id, action, effect,
                 subject_type, subject_id, department_scope, department_id, status)
            VALUES
                (@id, @application_id, 'business_module', 'sales_order', 'delete', 'permit',
                 'role', 'sales_manager', 'global', NULL, 'active')
            """,
            connection);
        invalid.Parameters.AddWithValue("id", Guid.NewGuid());
        invalid.Parameters.AddWithValue("application_id", applicationId);
        var exception = await Assert.ThrowsAsync<PostgresException>(() => invalid.ExecuteNonQueryAsync());
        Assert.Equal("23514", exception.SqlState);
    }

    [PostgresFact]
    public async Task Migrations_005_CreateMembershipAuditAndMultiDepartmentRoleObjects_Idempotently()
    {
        var departmentId = await _database.CreateDepartmentAsync("sales", "销售部");
        var otherDepartmentId = await _database.CreateDepartmentAsync("east", "华东大区");
        var principalId = await _database.CreatePrincipalAsync("multi.user", null, isActive: true, departmentId: departmentId);
        await _database.CreateRoleAsync("sales_rep");

        // The same role can be assigned in multiple department scopes.
        await _database.AssignRoleAsync(principalId, "sales_rep", departmentId);
        await _database.AssignRoleAsync(principalId, "sales_rep", otherDepartmentId);
        await _database.AssignRoleAsync(principalId, "sales_rep", scopeDepartmentId: null);

        // Re-running the migration suite must be safe and preserve data.
        await _database.MigrationRunner.MigrateAsync();
        await _database.MigrationRunner.MigrateAsync();

        await using var connection = await _database.OpenConnectionAsync();
        foreach (var table in new[] { "auth.principal_department", "auth.audit_event" })
        {
            await using var command = new NpgsqlCommand("SELECT to_regclass(@name)::text", connection);
            command.Parameters.AddWithValue("name", table);
            Assert.Equal(table, await command.ExecuteScalarAsync() as string);
        }

        Assert.Equal(3, await _database.CountRowsAsync("principal_role"));
        Assert.Equal(1, await _database.CountRowsAsync("principal_department"));

        await using (var indexCommand = new NpgsqlCommand(
                         """
                         SELECT COUNT(*)
                         FROM pg_indexes
                         WHERE schemaname = 'auth'
                           AND indexname IN ('uq_auth_principal_department_primary', 'uq_auth_principal_role_scope')
                         """,
                         connection))
        {
            Assert.Equal(2, Convert.ToInt32(await indexCommand.ExecuteScalarAsync()));
        }
    }

    [PostgresFact]
    public async Task LegacyPrincipalDepartment_BackfillIsNotReplayedAfterMembershipRemoval()
    {
        var departmentId = await _database.CreateDepartmentAsync("sales", "销售部");
        var principalId = await _database.CreatePrincipalAsync("legacy.user", null, isActive: true, departmentId: departmentId);

        await using var connection = await _database.OpenConnectionAsync();
        await using (var deleteMembership = new NpgsqlCommand(
                         "DELETE FROM auth.principal_department WHERE principal_id = @principal_id",
                         connection))
        {
            deleteMembership.Parameters.AddWithValue("principal_id", principalId);
            Assert.Equal(1, await deleteMembership.ExecuteNonQueryAsync());
        }

        // A later application startup must not replay the one-time legacy backfill and
        // recreate a membership that an administrator deliberately removed.
        await _database.MigrationRunner.MigrateAsync();

        await using var verify = new NpgsqlCommand(
            """
            SELECT COUNT(*)
            FROM auth.principal_department
            WHERE principal_id = @principal_id
              AND department_id = @department_id
            """,
            connection);
        verify.Parameters.AddWithValue("principal_id", principalId);
        verify.Parameters.AddWithValue("department_id", departmentId);
        Assert.Equal(0L, Convert.ToInt64(await verify.ExecuteScalarAsync()));
    }

    [PostgresFact]
    public async Task LegacyPrincipalDepartmentTrigger_DoesNotReactivateDisabledMembership()
    {
        var departmentId = await _database.CreateDepartmentAsync("trigger_dept", "触发器测试部门");
        var principalId = await _database.CreatePrincipalAsync(
            $"trigger_{Guid.NewGuid():N}"[..24],
            null,
            isActive: true,
            departmentId: departmentId);

        await using var connection = await _database.OpenConnectionAsync();
        await using (var disable = new NpgsqlCommand(
                         """
                         UPDATE auth.principal_department
                         SET is_active = FALSE, is_primary = FALSE
                         WHERE principal_id = @principal_id AND department_id = @department_id
                         """,
                         connection))
        {
            disable.Parameters.AddWithValue("principal_id", principalId);
            disable.Parameters.AddWithValue("department_id", departmentId);
            Assert.Equal(1, await disable.ExecuteNonQueryAsync());
        }

        await using (var legacyUpdate = new NpgsqlCommand(
                         "UPDATE auth.principal SET department_id = @department_id WHERE id = @principal_id",
                         connection))
        {
            legacyUpdate.Parameters.AddWithValue("principal_id", principalId);
            legacyUpdate.Parameters.AddWithValue("department_id", departmentId);
            Assert.Equal(1, await legacyUpdate.ExecuteNonQueryAsync());
        }

        await using var verify = new NpgsqlCommand(
            """
            SELECT is_active, is_primary
            FROM auth.principal_department
            WHERE principal_id = @principal_id AND department_id = @department_id
            """,
            connection);
        verify.Parameters.AddWithValue("principal_id", principalId);
        verify.Parameters.AddWithValue("department_id", departmentId);
        await using var reader = await verify.ExecuteReaderAsync();
        Assert.True(await reader.ReadAsync());
        Assert.False(reader.GetBoolean(0));
        Assert.False(reader.GetBoolean(1));
    }

    [PostgresFact]
    public async Task AuditEvent_IsAppendOnly_AndStoresPrincipalAndActiveDepartment()
    {
        var departmentId = await _database.CreateDepartmentAsync("sales", "销售部");
        var principalId = await _database.CreatePrincipalAsync("audit.user", null, isActive: true, departmentId: departmentId);
        var auditTrail = new LowCodePlatform.Authorization.Infrastructure.Persistence.PostgresAuditTrail(_database.ConnectionString);

        await auditTrail.RecordAsync(new LowCodePlatform.Authorization.Application.Abstractions.AuditEventRecord(
            principalId,
            departmentId,
            "test.action",
            "resource",
            "res-1",
            "ok",
            "corr-1",
            new Dictionary<string, string> { ["detail"] = "value" }));

        var events = await _database.ListAuditEventsAsync("test.action");
        var entry = Assert.Single(events);
        Assert.Equal(principalId, entry.PrincipalId);
        Assert.Equal(departmentId, entry.ActiveDepartmentId);
        Assert.Equal("ok", entry.Result);

        await using var connection = await _database.OpenConnectionAsync();
        await using (var updateCommand = new NpgsqlCommand(
                         "UPDATE auth.audit_event SET result = 'tampered' WHERE action = 'test.action'",
                         connection))
        {
            var exception = await Assert.ThrowsAsync<PostgresException>(() => updateCommand.ExecuteNonQueryAsync());
            Assert.Equal("23000", exception.SqlState);
        }

        await using (var deleteCommand = new NpgsqlCommand(
                         "DELETE FROM auth.audit_event WHERE action = 'test.action'",
                         connection))
        {
            var exception = await Assert.ThrowsAsync<PostgresException>(() => deleteCommand.ExecuteNonQueryAsync());
            Assert.Equal("23000", exception.SqlState);
        }
    }
}
