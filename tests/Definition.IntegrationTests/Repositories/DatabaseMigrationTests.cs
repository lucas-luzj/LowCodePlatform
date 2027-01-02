using Npgsql;
using Xunit;

namespace LowCodePlatform.Definition.IntegrationTests.Repositories;

public sealed class DatabaseMigrationTests : IAsyncLifetime
{
    private readonly PostgresTestDatabase _database = new();

    public Task InitializeAsync() => _database.InitializeAsync(GetType());

    public Task DisposeAsync() => _database.DisposeAsync();

    [PostgresFact]
    public async Task MigrateAsync_CanRunTwice_AndCreatesSchemaObjects()
    {
        await _database.MigrationRunner.MigrateAsync();
        await _database.MigrationRunner.MigrateAsync();

        await using var connection = await _database.OpenConnectionAsync();

        await using (var tablesCommand = new NpgsqlCommand(
            """
            SELECT count(*)
            FROM information_schema.tables
            WHERE table_schema = 'definition'
              AND table_name IN ('application', 'definition', 'definition_version', 'computed_definition_snapshot')
            """,
            connection))
        {
            var tableCount = Convert.ToInt32(await tablesCommand.ExecuteScalarAsync());
            Assert.Equal(4, tableCount);
        }

        await using (var snapshotTriggerCommand = new NpgsqlCommand(
            """
            SELECT count(*)
            FROM pg_trigger t
            JOIN pg_class c ON c.oid = t.tgrelid
            JOIN pg_namespace n ON n.oid = c.relnamespace
            WHERE n.nspname = 'definition'
              AND c.relname = 'computed_definition_snapshot'
              AND t.tgname = 'trg_computed_definition_snapshot_immutable'
              AND NOT t.tgisinternal
            """,
            connection))
        {
            var triggerCount = Convert.ToInt32(await snapshotTriggerCommand.ExecuteScalarAsync());
            Assert.Equal(1, triggerCount);
        }

        await using (var requiredSnapshotTriggerCommand = new NpgsqlCommand(
            """
            SELECT count(*)
            FROM pg_trigger t
            JOIN pg_class c ON c.oid = t.tgrelid
            JOIN pg_namespace n ON n.oid = c.relnamespace
            WHERE n.nspname = 'definition'
              AND c.relname = 'definition_version'
              AND t.tgname = 'trg_definition_version_requires_computed_snapshot'
              AND NOT t.tgisinternal
            """,
            connection))
        {
            var triggerCount = Convert.ToInt32(await requiredSnapshotTriggerCommand.ExecuteScalarAsync());
            Assert.Equal(1, triggerCount);
        }

        await using (var triggerCommand = new NpgsqlCommand(
            """
            SELECT count(*)
            FROM pg_trigger t
            JOIN pg_class c ON c.oid = t.tgrelid
            JOIN pg_namespace n ON n.oid = c.relnamespace
            WHERE n.nspname = 'definition'
              AND c.relname = 'definition_version'
              AND t.tgname = 'trg_definition_version_immutable'
              AND NOT t.tgisinternal
            """,
            connection))
        {
            var triggerCount = Convert.ToInt32(await triggerCommand.ExecuteScalarAsync());
            Assert.Equal(1, triggerCount);
        }
    }

    [PostgresFact]
    public async Task ResolveMigrationFilePath_FindsRepositoryMigration()
    {
        var path = LowCodePlatform.Definition.Infrastructure.Persistence.DatabaseMigrationRunner.ResolveMigrationFilePath();

        Assert.True(File.Exists(path), $"Migration file was not found at '{path}'.");
        Assert.EndsWith("001_definition_schema.sql", path, StringComparison.OrdinalIgnoreCase);
    }
}
