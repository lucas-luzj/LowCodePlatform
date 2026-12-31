using System.Text.Json;
using LowCodePlatform.Definition.Contracts;
using LowCodePlatform.Definition.Infrastructure.Hashing;
using LowCodePlatform.Definition.Infrastructure.Persistence;
using LowCodePlatform.IntegrationTestSupport;
using Npgsql;
using Xunit;

namespace LowCodePlatform.Definition.IntegrationTests.Repositories;

[AttributeUsage(AttributeTargets.Method)]
internal sealed class PostgresFactAttribute : FactAttribute
{
    public const string EnvironmentVariableName = "PG_TEST_CONNECTION_STRING";

    public PostgresFactAttribute()
    {
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(EnvironmentVariableName)))
        {
            Skip = $"PG_TEST_CONNECTION_STRING is not set; skipping PostgreSQL integration test. " +
                   "Set it to a local PostgreSQL 18 connection string (e.g. Host=localhost;Port=5432;Username=...;Database=postgres) to run this test.";
        }
    }
}

[AttributeUsage(AttributeTargets.Method)]
internal sealed class PostgresTheoryAttribute : TheoryAttribute
{
    public PostgresTheoryAttribute()
    {
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(PostgresFactAttribute.EnvironmentVariableName)))
        {
            Skip = "PG_TEST_CONNECTION_STRING is not set; skipping PostgreSQL integration test. " +
                   "Set it to a local PostgreSQL 18 connection string (e.g. Host=localhost;Port=5432;Username=...;Database=postgres) to run this test.";
        }
    }
}

internal sealed class PostgresTestDatabase : IAsyncLifetime
{
    private const string EnvironmentVariableName = PostgresFactAttribute.EnvironmentVariableName;

    private readonly string _adminConnectionString;
    private string _databaseName;
    private bool _shared;

    public PostgresTestDatabase()
    {
        var admin = Environment.GetEnvironmentVariable(EnvironmentVariableName);
        if (string.IsNullOrWhiteSpace(admin))
        {
            throw new InvalidOperationException(
                $"{EnvironmentVariableName} is not set. PostgreSQL integration tests cannot run without a connection string.");
        }

        _adminConnectionString = admin;
        _databaseName = "lowcode_test_" + Guid.NewGuid().ToString("N");

        var builder = new NpgsqlConnectionStringBuilder(admin)
        {
            Database = _databaseName,
            Pooling = false
        };
        ConnectionString = builder.ConnectionString;
    }

    public string DatabaseName => _databaseName;

    public string ConnectionString { get; private set; }

    public DatabaseMigrationRunner MigrationRunner => new(ConnectionString);

    public PostgresApplicationRepository Applications => new(ConnectionString);

    public PostgresDefinitionRepository Definitions => new(ConnectionString);

    /// <summary>Class-scoped shared database (created once per test class, truncated per test).</summary>
    public async Task InitializeAsync(Type owner)
    {
        _shared = true;
        var connectionString = await SharedDatabaseRegistry.AcquireAsync(
            owner,
            "lowcode_test",
            _adminConnectionString,
            (databaseName, cs) =>
            {
                _databaseName = databaseName;
                ConnectionString = cs;
                return Task.CompletedTask;
            }).ConfigureAwait(false);
        ConnectionString = connectionString;
    }

    public async Task InitializeAsync()
    {
        var adminBuilder = new NpgsqlConnectionStringBuilder(_adminConnectionString)
        {
            Pooling = false
        };
        if (string.IsNullOrWhiteSpace(adminBuilder.Database))
        {
            adminBuilder.Database = "postgres";
        }

        await using var connection = new NpgsqlConnection(adminBuilder.ConnectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand($"CREATE DATABASE \"{_databaseName}\"", connection);
        await command.ExecuteNonQueryAsync();
    }

    public async Task DisposeAsync()
    {
        if (_shared)
        {
            return;
        }

        NpgsqlConnection.ClearAllPools();

        var adminBuilder = new NpgsqlConnectionStringBuilder(_adminConnectionString)
        {
            Pooling = false
        };
        if (string.IsNullOrWhiteSpace(adminBuilder.Database))
        {
            adminBuilder.Database = "postgres";
        }

        try
        {
            await using var connection = new NpgsqlConnection(adminBuilder.ConnectionString);
            await connection.OpenAsync();
            await using var command = new NpgsqlCommand(
                $"DROP DATABASE IF EXISTS \"{_databaseName}\" WITH (FORCE)",
                connection);
            await command.ExecuteNonQueryAsync();
        }
        catch (PostgresException)
        {
            // Best-effort cleanup; do not mask test failures.
        }
    }

    public async Task<NpgsqlConnection> OpenConnectionAsync()
    {
        var connection = new NpgsqlConnection(ConnectionString);
        await connection.OpenAsync();
        return connection;
    }
}

internal static class TestDefinitionFactory
{
    private static readonly CanonicalJsonHasher Hasher = new();

    public static DefinitionDocument CreateDocument(
        string applicationId,
        string definitionId,
        string definitionType = DefinitionContractConstants.TypeEntity,
        int version = 1,
        string schemaVersion = DefinitionContractConstants.CurrentSchemaVersion,
        string? contentJson = null,
        string? name = null,
        string? description = null)
    {
        using var contentDocument = JsonDocument.Parse(contentJson ?? """{"fields":[]}""");
        return new DefinitionDocument
        {
            DefinitionId = definitionId,
            DefinitionType = definitionType,
            SchemaVersion = schemaVersion,
            DefinitionVersion = version,
            ApplicationId = applicationId,
            Name = name ?? definitionId,
            Description = description,
            Content = contentDocument.RootElement.Clone()
        };
    }

    public static string Hash(DefinitionDocument document) => Hasher.ComputeSha256(document.Content);

    public static ApplicationRecord NewApplication(string code, string displayName = "测试应用", string? description = null) =>
        new(
            Id: Guid.NewGuid(),
            ApplicationCode: code,
            DisplayName: displayName,
            Description: description,
            Status: "active",
            CreatedAt: DateTimeOffset.UtcNow,
            CreatedBy: null,
            ModifiedAt: DateTimeOffset.UtcNow,
            ModifiedBy: null);
}
