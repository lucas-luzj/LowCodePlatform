using System.Text.Json;
using LowCodePlatform.BusinessData.Application.Abstractions;
using LowCodePlatform.BusinessData.Contracts;
using LowCodePlatform.BusinessData.Infrastructure.Migrations;
using LowCodePlatform.BusinessData.Infrastructure.Persistence;
using LowCodePlatform.BusinessData.Infrastructure.Repositories;
using Npgsql;
using Xunit;

namespace LowCodePlatform.BusinessData.IntegrationTests.Support;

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

internal sealed class BusinessDataTestDatabase : IAsyncLifetime
{
    private const string EnvironmentVariableName = PostgresFactAttribute.EnvironmentVariableName;

    private readonly string _adminConnectionString;
    private readonly string _databaseName;

    public BusinessDataTestDatabase()
    {
        var admin = Environment.GetEnvironmentVariable(EnvironmentVariableName);
        if (string.IsNullOrWhiteSpace(admin))
        {
            throw new InvalidOperationException(
                $"{EnvironmentVariableName} is not set. PostgreSQL integration tests cannot run without a connection string.");
        }

        _adminConnectionString = admin;
        _databaseName = "lowcode_test_a2_" + Guid.NewGuid().ToString("N");

        var builder = new NpgsqlConnectionStringBuilder(admin)
        {
            Database = _databaseName,
            Pooling = false
        };
        ConnectionString = builder.ConnectionString;
    }

    public string DatabaseName => _databaseName;

    public string ConnectionString { get; }

    public BusinessDataMigrationRunner MigrationRunner => new(ConnectionString);

    public PostgresBusinessTransactionManager Transactions => new(ConnectionString);

    public PostgresStorageMappingRepository StorageMappings => new(ConnectionString);

    public PostgresBusinessRecordRepository Records => new(ConnectionString);

    public PostgresRecordRelationRepository Relations => new(ConnectionString);

    public PostgresStorageIndexRepository Indexes => new(ConnectionString);

    public async Task InitializeAsync()
    {
        await using (var adminConnection = await OpenAdminConnectionAsync().ConfigureAwait(false))
        {
            await using var command = new NpgsqlCommand($"CREATE DATABASE \"{_databaseName}\"", adminConnection);
            await command.ExecuteNonQueryAsync().ConfigureAwait(false);
        }

        var migration001 = Path.Combine(FindMigrationsDirectory(), "001_definition_schema.sql");
        var sql = await File.ReadAllTextAsync(migration001).ConfigureAwait(false);
        await using (var connection = new NpgsqlConnection(ConnectionString))
        {
            await connection.OpenAsync().ConfigureAwait(false);
            await using var command = new NpgsqlCommand(sql, connection) { CommandTimeout = 120 };
            await command.ExecuteNonQueryAsync().ConfigureAwait(false);
        }

        await MigrationRunner.MigrateAsync().ConfigureAwait(false);
    }

    public async Task DisposeAsync()
    {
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

    public async Task<Guid> CreateApplicationAsync(string applicationCode = "test_app", string displayName = "测试应用")
    {
        var id = Guid.NewGuid();
        await using var connection = await OpenConnectionAsync().ConfigureAwait(false);
        await using var command = new NpgsqlCommand(
            """
            INSERT INTO definition.application (id, application_code, display_name, status)
            VALUES (@id, @application_code, @display_name, 'active')
            """,
            connection);
        command.Parameters.AddWithValue("id", id);
        command.Parameters.AddWithValue("application_code", applicationCode);
        command.Parameters.AddWithValue("display_name", displayName);
        await command.ExecuteNonQueryAsync().ConfigureAwait(false);
        return id;
    }

    public async Task<Guid> CreateDefinitionAsync(
        Guid applicationId,
        string definitionType = "entity",
        string definitionCode = "sales_order")
    {
        var id = Guid.NewGuid();
        await using var connection = await OpenConnectionAsync().ConfigureAwait(false);
        await using var command = new NpgsqlCommand(
            """
            INSERT INTO definition.definition (id, application_id, definition_type, definition_code, current_version)
            VALUES (@id, @application_id, @definition_type, @definition_code, 1)
            """,
            connection);
        command.Parameters.AddWithValue("id", id);
        command.Parameters.AddWithValue("application_id", applicationId);
        command.Parameters.AddWithValue("definition_type", definitionType);
        command.Parameters.AddWithValue("definition_code", definitionCode);
        await command.ExecuteNonQueryAsync().ConfigureAwait(false);
        return id;
    }

    public async Task ExecuteSqlAsync(string sql)
    {
        await using var connection = await OpenConnectionAsync().ConfigureAwait(false);
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync().ConfigureAwait(false);
    }

    public async Task<long> CountRowsAsync(string tableName)
    {
        var sql = tableName switch
        {
            "business_record" => "SELECT COUNT(*) FROM business.business_record",
            "record_relation" => "SELECT COUNT(*) FROM business.record_relation",
            "storage_mapping" => "SELECT COUNT(*) FROM business.storage_mapping",
            "storage_index" => "SELECT COUNT(*) FROM business.storage_index",
            _ => throw new ArgumentOutOfRangeException(nameof(tableName))
        };

        await using var connection = await OpenConnectionAsync().ConfigureAwait(false);
        await using var command = new NpgsqlCommand(sql, connection);
        return Convert.ToInt64(await command.ExecuteScalarAsync().ConfigureAwait(false), System.Globalization.CultureInfo.InvariantCulture);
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
            if (File.Exists(Path.Combine(candidate, "001_definition_schema.sql")))
            {
                return candidate;
            }

            directory = directory.Parent;
        }

        throw new DirectoryNotFoundException("Could not locate database/migrations.");
    }
}

internal static class BusinessDataTestFactory
{
    public static readonly Guid OperatorId = Guid.Parse("aaaaaaaa-1111-1111-1111-111111111111");
    public static readonly DateTimeOffset BaseTime = new(2026, 12, 27, 8, 0, 0, TimeSpan.Zero);

    public static StorageMapping CreateMapping(
        Guid applicationId,
        Guid entityId,
        string entityCode = "sales_order",
        int mappingVersion = 1,
        int definitionVersion = 1,
        StorageMappingStatus status = StorageMappingStatus.Active) =>
        new(
            MappingId: Guid.NewGuid(),
            MappingVersion: mappingVersion,
            ApplicationId: applicationId,
            EntityId: entityId,
            EntityCode: entityCode,
            DefinitionVersion: definitionVersion,
            MappingSchemaVersion: BusinessDataContractConstants.MappingSchemaVersion,
            CompilerVersion: BusinessDataContractConstants.CompilerVersion,
            StorageModel: BusinessDataContractConstants.StorageModelSharedRecordTable,
            RecordTableId: BusinessDataContractConstants.RecordTableId,
            Status: status,
            Fields: new Dictionary<string, FieldStorageMapping>(StringComparer.Ordinal)
            {
                ["order_no"] = new FieldStorageMapping(
                    "order_no",
                    "string",
                    FieldStorageStrategy.IndexedProjection,
                    ["order_no"],
                    Required: true,
                    Nullable: false,
                    Readonly: false,
                    Unique: true)
            },
            Relationships: [],
            Indexes:
            [
                new StorageIndexDefinition("ix_sales_order_order_no", ["order_no"], "btree", true, "entity")
            ],
            Compatibility: new StorageMappingCompatibility(true, true, []),
            MappingHash: "sha256:" + new string('a', 64));

    public static BusinessRecordEntity CreateRecord(
        Guid applicationId,
        Guid entityId,
        string dataJson,
        Guid? recordId = null,
        long version = 1,
        Guid? createdBy = null,
        DateTimeOffset? createdAt = null,
        Guid? ownerUserId = null,
        Guid? ownerDepartmentId = null)
    {
        using var document = JsonDocument.Parse(dataJson);
        var timestamp = createdAt ?? BaseTime;
        var actor = createdBy ?? OperatorId;
        return new BusinessRecordEntity(
            Id: recordId ?? Guid.NewGuid(),
            ApplicationId: applicationId,
            EntityId: entityId,
            DefinitionVersion: 1,
            MappingVersion: 1,
            OwnerDepartmentId: ownerDepartmentId,
            OwnerUserId: ownerUserId,
            CreatedBy: actor,
            CreatedAt: timestamp,
            ModifiedBy: actor,
            ModifiedAt: timestamp,
            DeletedAt: null,
            DeletedBy: null,
            Version: version,
            Data: document.RootElement.Clone());
    }
}
