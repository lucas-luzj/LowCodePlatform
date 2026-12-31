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
    public async Task LegacyPrincipalDepartment_IsBackfilledIntoPrimaryMembership()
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

        // Re-running migration 005 backfills the deprecated legacy column as the primary membership.
        await _database.MigrationRunner.MigrateAsync();

        await using var verify = new NpgsqlCommand(
            """
            SELECT department_id, is_primary, is_active
            FROM auth.principal_department
            WHERE principal_id = @principal_id
            """,
            connection);
        verify.Parameters.AddWithValue("principal_id", principalId);
        await using var reader = await verify.ExecuteReaderAsync();
        Assert.True(await reader.ReadAsync());
        Assert.Equal(departmentId, reader.GetGuid(0));
        Assert.True(reader.GetBoolean(1));
        Assert.True(reader.GetBoolean(2));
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
