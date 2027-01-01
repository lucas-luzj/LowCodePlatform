using System.Text.Json;
using LowCodePlatform.BusinessData.Application.Abstractions;
using LowCodePlatform.BusinessData.Contracts;
using LowCodePlatform.BusinessData.Infrastructure.Migrations;
using LowCodePlatform.BusinessData.Infrastructure.Persistence;
using LowCodePlatform.BusinessData.Infrastructure.Repositories;
using LowCodePlatform.BusinessModule.Infrastructure.Migrations;
using LowCodePlatform.IntegrationTestSupport;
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
    private string _databaseName;
    private bool _shared;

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

    public string ConnectionString { get; private set; }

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

        await RunMigrationsAsync().ConfigureAwait(false);
    }

    /// <summary>Class-scoped shared database (created + migrated once per test class, truncated per test).</summary>
    public async Task InitializeAsync(Type owner)
    {
        _shared = true;
        var connectionString = await SharedDatabaseRegistry.AcquireAsync(
            owner,
            "lowcode_test_a2",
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
        foreach (var fileName in new[]
                 {
                     "001_definition_schema.sql",
                     "004_authorization_schema.sql",
                     "005_principal_department.sql",
                     "011_a3_resource_authorization.sql"
                 })
        {
            var sql = await File.ReadAllTextAsync(Path.Combine(migrationsDirectory, fileName)).ConfigureAwait(false);
            await using var connection = new NpgsqlConnection(ConnectionString);
            await connection.OpenAsync().ConfigureAwait(false);
            await using var command = new NpgsqlCommand(sql, connection) { CommandTimeout = 120 };
            await command.ExecuteNonQueryAsync().ConfigureAwait(false);
        }

        await MigrationRunner.MigrateAsync().ConfigureAwait(false);
        await new BusinessModuleMigrationRunner(ConnectionString).MigrateAsync().ConfigureAwait(false);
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

    public async Task<Guid> SeedBusinessRecordAsync(
        Guid applicationId, string entityCode, Guid ownerPrincipalId,
        int definitionVersion, int mappingVersion, string dataJson)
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
                SELECT id, department_id FROM auth.principal
                WHERE id = @owner_principal_id AND is_active = TRUE
            )
            INSERT INTO business.business_record
                (id, application_id, entity_id, definition_version, mapping_version,
                 owner_department_id, owner_user_id, created_by, created_at,
                 modified_by, modified_at, version, data)
            SELECT @record_id, @application_id, target.entity_id, @definition_version, @mapping_version,
                   owner.department_id, owner.id, owner.id, now(), owner.id, now(), 1, @data::jsonb
            FROM target CROSS JOIN owner
            RETURNING id
            """, connection);
        command.Parameters.AddWithValue("application_id", applicationId);
        command.Parameters.AddWithValue("entity_code", entityCode);
        command.Parameters.AddWithValue("owner_principal_id", ownerPrincipalId);
        command.Parameters.AddWithValue("definition_version", definitionVersion);
        command.Parameters.AddWithValue("mapping_version", mappingVersion);
        command.Parameters.AddWithValue("record_id", recordId);
        command.Parameters.AddWithValue("data", dataJson);
        var result = await command.ExecuteScalarAsync().ConfigureAwait(false);
        if (result is not Guid seededId)
            throw new InvalidOperationException($"Could not seed BusinessData fixture for entity '{entityCode}'.");
        return seededId;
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
        await using var transaction = await connection.BeginTransactionAsync().ConfigureAwait(false);

        await using (var definitionCommand = new NpgsqlCommand(
            """
            INSERT INTO definition.definition (id, application_id, definition_type, definition_code, current_version)
            VALUES (@id, @application_id, @definition_type, @definition_code, 1)
            """,
            connection,
            transaction))
        {
            definitionCommand.Parameters.AddWithValue("id", id);
            definitionCommand.Parameters.AddWithValue("application_id", applicationId);
            definitionCommand.Parameters.AddWithValue("definition_type", definitionType);
            definitionCommand.Parameters.AddWithValue("definition_code", definitionCode);
            await definitionCommand.ExecuteNonQueryAsync().ConfigureAwait(false);
        }

        // definition.current_version must reference an existing latest version at commit time.
        await using (var versionCommand = new NpgsqlCommand(
            """
            INSERT INTO definition.definition_version
                (id, definition_id, version, schema_version, status, base_version, content, content_hash, created_at)
            VALUES
                (@version_id, @definition_id, 1, '1.0.0', 'published', NULL, '{}'::jsonb, @content_hash, now())
            """,
            connection,
            transaction))
        {
            versionCommand.Parameters.AddWithValue("version_id", Guid.NewGuid());
            versionCommand.Parameters.AddWithValue("definition_id", id);
            versionCommand.Parameters.AddWithValue("content_hash", "sha256:" + new string('0', 64));
            await versionCommand.ExecuteNonQueryAsync().ConfigureAwait(false);
        }

        await transaction.CommitAsync().ConfigureAwait(false);
        return id;
    }

    public async Task ExecuteSqlAsync(string sql)
    {
        await using var connection = await OpenConnectionAsync().ConfigureAwait(false);
        await using var command = new NpgsqlCommand(sql, connection) { CommandTimeout = 120 };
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
