using LowCodePlatform.BusinessData.IntegrationTests.Support;
using Npgsql;
using Xunit;

namespace LowCodePlatform.BusinessData.IntegrationTests.Repositories;

public sealed class BusinessDataMigrationTests : IAsyncLifetime
{
    private readonly BusinessDataTestDatabase _database = new();

    public Task InitializeAsync() => _database.InitializeAsync(GetType());

    public Task DisposeAsync() => _database.DisposeAsync();

    [PostgresFact]
    public async Task Migrations_001_002_003_RunIdempotentlyAndCreateObjects()
    {
        // InitializeAsync already ran 001 -> 002 -> 003 once; run the BusinessData runner twice more.
        await _database.MigrationRunner.MigrateAsync();
        await _database.MigrationRunner.MigrateAsync();

        await using var connection = await _database.OpenConnectionAsync();
        foreach (var table in new[]
                 {
                     "business.business_record",
                     "business.record_relation",
                     "business.storage_mapping",
                     "business.storage_index"
                 })
        {
            await using var command = new NpgsqlCommand("SELECT to_regclass(@name)::text", connection);
            command.Parameters.AddWithValue("name", table);
            var resolved = await command.ExecuteScalarAsync();
            Assert.Equal(table, resolved as string);
        }

        await using (var triggerCommand = new NpgsqlCommand(
                         """
                         SELECT COUNT(*)
                         FROM pg_trigger
                         WHERE tgname = 'trg_storage_mapping_immutable'
                           AND NOT tgisinternal
                         """,
                         connection))
        {
            var triggerCount = Convert.ToInt32(await triggerCommand.ExecuteScalarAsync());
            Assert.Equal(1, triggerCount);
        }
    }
}
