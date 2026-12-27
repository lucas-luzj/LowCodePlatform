using LowCodePlatform.Query.IntegrationTests.Support;
using Npgsql;
using Xunit;

namespace LowCodePlatform.Query.IntegrationTests.Authorization;

public sealed class AuthorizationMigrationTests : IAsyncLifetime
{
    private readonly AuthorizationTestDatabase _database = new();

    public Task InitializeAsync() => _database.InitializeAsync();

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
    }
}
