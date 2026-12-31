using System.Text.Json;
using LowCodePlatform.BusinessData.Application.Abstractions;
using LowCodePlatform.BusinessData.Application.Mapping;
using LowCodePlatform.BusinessData.Application.Services;
using LowCodePlatform.BusinessData.Application.Validation;
using LowCodePlatform.BusinessData.Contracts;
using LowCodePlatform.BusinessData.IntegrationTests.Support;
using LowCodePlatform.BusinessData.Infrastructure.Persistence;
using LowCodePlatform.BusinessData.Infrastructure.Repositories;
using LowCodePlatform.Definition.Application.Abstractions;
using LowCodePlatform.Definition.Contracts;
using LowCodePlatform.Definition.Domain.FieldTypes;
using LowCodePlatform.Definition.Infrastructure.Hashing;
using LowCodePlatform.Definition.Infrastructure.Persistence;
using Npgsql;
using Xunit;

namespace LowCodePlatform.BusinessData.IntegrationTests.Versioning;

/// <summary>
/// PCR-003 real-PostgreSQL coverage: published-only version resolution, pure-read historical
/// access, explicit idempotent provisioning, record binding and concurrency/recovery.
/// </summary>
public sealed class VersionBindingAndHistoryReadTests : IAsyncLifetime
{
    private const string AppCode = "pcr003_app";
    private const string EntityCode = "order";
    private const string V1Fields = """
        [
          { "field_id": "order_no", "name": "Order No", "type": "string", "required": true },
          { "field_id": "note", "name": "Note", "type": "string", "required": false }
        ]
        """;
    private const string V2CompatibleFields = """
        [
          { "field_id": "order_no", "name": "Order No", "type": "string", "required": true },
          { "field_id": "note", "name": "Note", "type": "string", "required": false },
          { "field_id": "extra_note", "name": "Extra Note", "type": "string", "required": false }
        ]
        """;
    private const string V2BreakingFields = """
        [
          { "field_id": "order_no", "name": "Order No", "type": "string", "required": true }
        ]
        """;

    private static readonly Guid PrincipalId = Guid.Parse("c0030000-0000-4000-8000-000000000001");

    private readonly BusinessDataTestDatabase _database = new();

    public async Task InitializeAsync()
    {
        await _database.InitializeAsync(GetType());
    }

    public Task DisposeAsync() => _database.DisposeAsync();

    [PostgresFact]
    public async Task PublishV1_CreatesRecordBoundToV1_AndProvisionsSingleMapping()
    {
        var stack = CreateStack();
        await CreatePublishedEntityAsync(stack, V1Fields);

        var created = await CreateRecordAsync(stack, """{ "order_no": "SO-1", "note": "v1" }""");

        Assert.Equal(1, created.System.DefinitionVersion);
        Assert.Equal(1, created.System.MappingVersion);
        Assert.Equal(1L, await _database.CountRowsAsync("storage_mapping"));
        var mapping = Assert.Single(await GetMappingRowsAsync());
        Assert.Equal(1, mapping.DefinitionVersion);
        Assert.Equal(1, mapping.MappingVersion);
        Assert.Equal(created.EntityId, mapping.EntityId);
        Assert.Equal(1L, await _database.CountRowsAsync("business_record"));
    }

    [PostgresFact]
    public async Task DraftV2_DoesNotBlockRuntime_AndLatestPublishedV1IsResolved()
    {
        var stack = CreateStack();
        await CreatePublishedEntityAsync(stack, V1Fields);
        var v1Record = await CreateRecordAsync(stack, """{ "order_no": "SO-1", "note": "v1" }""");

        // Create v2 as draft only: current_version moves to 2 but runtime must keep using v1.
        var draftDocument = BuildEntityDocument(EntityCode, 2, V2CompatibleFields);
        await stack.Definitions.CreateVersionAsync(draftDocument, 1, Hash(draftDocument), null);

        var managementCurrent = await stack.Definitions.GetAsync(AppCode, DefinitionContractConstants.TypeEntity, EntityCode);
        Assert.NotNull(managementCurrent);
        Assert.Equal(2, managementCurrent!.Version);
        Assert.Equal(DefinitionLifecycleStatus.Draft, managementCurrent.Status);

        var second = await CreateRecordAsync(stack, """{ "order_no": "SO-2", "note": "still-v1" }""");
        Assert.Equal(1, second.System.DefinitionVersion);
        Assert.Equal(1, second.System.MappingVersion);
        Assert.Equal(1L, await _database.CountRowsAsync("storage_mapping"));

        var reloadedV1 = await GetRecordAsync(stack, v1Record.Id);
        Assert.Equal(1, reloadedV1.System.DefinitionVersion);
        Assert.Equal("v1", reloadedV1.Data.GetProperty("note").GetString());
    }

    [PostgresFact]
    public async Task HistoryRead_V1ThenV2_IsPureRead_AndPreservesCurrentDefinitionAndMappings()
    {
        var stack = CreateStack();
        await CreatePublishedEntityAsync(stack, V1Fields);
        var v1Record = await CreateRecordAsync(stack, """{ "order_no": "SO-1", "note": "v1" }""");
        await PublishNextEntityVersionAsync(stack, 1, V2CompatibleFields);
        var v2Record = await CreateRecordAsync(stack, """{ "order_no": "SO-2", "note": "v2", "extra_note": "extra" }""");
        Assert.Equal(2, v2Record.System.DefinitionVersion);
        Assert.Equal(2, v2Record.System.MappingVersion);

        var mappingSnapshot = await GetMappingRowsAsync();
        var versionSnapshot = await GetDefinitionVersionRowsAsync();
        Assert.Equal(2, mappingSnapshot.Count);
        Assert.Equal(2, versionSnapshot.Count);

        // Explicit v1 resolution must not alter current definition or mappings.
        var resolvedV1 = await stack.IdentityResolver.ResolvePublishedEntityAsync(AppCode, EntityCode, version: 1);
        Assert.Equal(1, resolvedV1.DefinitionVersion);
        var existingV1Mapping = await stack.MappingResolver.ResolveExistingAsync(resolvedV1);
        Assert.NotNull(existingV1Mapping);
        Assert.Equal(1, existingV1Mapping!.MappingVersion);

        var readV1 = await GetRecordAsync(stack, v1Record.Id);
        Assert.Equal(1, readV1.System.DefinitionVersion);
        Assert.Equal(1, readV1.System.MappingVersion);
        Assert.Equal("v1", readV1.Data.GetProperty("note").GetString());

        var readV2 = await GetRecordAsync(stack, v2Record.Id);
        Assert.Equal(2, readV2.System.DefinitionVersion);
        Assert.Equal(2, readV2.System.MappingVersion);
        Assert.Equal("extra", readV2.Data.GetProperty("extra_note").GetString());

        var rereadV1 = await GetRecordAsync(stack, v1Record.Id);
        Assert.Equal(1, rereadV1.System.DefinitionVersion);

        Assert.Equal(mappingSnapshot, await GetMappingRowsAsync());
        Assert.Equal(versionSnapshot, await GetDefinitionVersionRowsAsync());
        var current = await stack.Definitions.GetAsync(AppCode, DefinitionContractConstants.TypeEntity, EntityCode);
        Assert.NotNull(current);
        Assert.Equal(2, current!.Version);
        Assert.Equal(DefinitionLifecycleStatus.Published, current.Status);
    }

    [PostgresFact]
    public async Task ConcurrentV1AndV2Reads_DoNotInterfere()
    {
        var stack = CreateStack();
        await CreatePublishedEntityAsync(stack, V1Fields);
        var v1Record = await CreateRecordAsync(stack, """{ "order_no": "SO-1", "note": "v1" }""");
        await PublishNextEntityVersionAsync(stack, 1, V2CompatibleFields);
        var v2Record = await CreateRecordAsync(stack, """{ "order_no": "SO-2", "note": "v2", "extra_note": "extra" }""");

        var tasks = new List<Task>();
        for (var index = 0; index < 10; index++)
        {
            tasks.Add(Task.Run(async () =>
            {
                var record = await GetRecordAsync(stack, v1Record.Id);
                Assert.Equal(1, record.System.DefinitionVersion);
                Assert.Equal(1, record.System.MappingVersion);
            }));
            tasks.Add(Task.Run(async () =>
            {
                var record = await GetRecordAsync(stack, v2Record.Id);
                Assert.Equal(2, record.System.DefinitionVersion);
                Assert.Equal(2, record.System.MappingVersion);
            }));
        }

        await Task.WhenAll(tasks);

        Assert.Equal(2L, await _database.CountRowsAsync("storage_mapping"));
        Assert.Equal(2L, await _database.CountRowsAsync("business_record"));
    }

    [PostgresFact]
    public async Task BreakingUpgradeProvisioningFailure_LeavesNoResidue_AndRetryOnNextVersionSucceeds()
    {
        var stack = CreateStack();
        await CreatePublishedEntityAsync(stack, V1Fields);
        await CreateRecordAsync(stack, """{ "order_no": "SO-1", "note": "v1" }""");

        await PublishNextEntityVersionAsync(stack, 1, V2BreakingFields);

        var exception = await Assert.ThrowsAsync<BusinessDataException>(() =>
            CreateRecordAsync(stack, """{ "order_no": "SO-2" }"""));

        Assert.Equal(BusinessDataErrorCodes.StorageMappingVersionMismatch, exception.Code);
        Assert.Equal(422, exception.HttpStatusCode);
        Assert.Equal(1L, await _database.CountRowsAsync("storage_mapping"));
        Assert.Equal(1L, await _database.CountRowsAsync("business_record"));
        Assert.DoesNotContain(await GetMappingRowsAsync(), row => row.DefinitionVersion == 2);

        // Retry with a subsequent compatible version succeeds and provisions the next mapping.
        await PublishNextEntityVersionAsync(stack, 2, V2CompatibleFields);
        var created = await CreateRecordAsync(stack, """{ "order_no": "SO-3", "note": "v3", "extra_note": "ok" }""");

        Assert.Equal(3, created.System.DefinitionVersion);
        Assert.Equal(2, created.System.MappingVersion);
        var mappings = await GetMappingRowsAsync();
        Assert.Equal(2, mappings.Count);
        Assert.Contains(mappings, row => row.DefinitionVersion == 1 && row.MappingVersion == 1);
        Assert.Contains(mappings, row => row.DefinitionVersion == 3 && row.MappingVersion == 2);
    }

    [PostgresFact]
    public async Task CompilerFailureDuringProvisioning_LeavesNoMapping_AndRetrySucceeds()
    {
        var compiler = new FailOnceCompiler(new StorageMappingCompiler());
        var stack = CreateStack(compiler);
        await CreatePublishedEntityAsync(stack, V1Fields);

        var exception = await Assert.ThrowsAsync<BusinessDataException>(() =>
            CreateRecordAsync(stack, """{ "order_no": "SO-1" }"""));

        Assert.Equal(BusinessDataErrorCodes.StorageMappingInvalid, exception.Code);
        Assert.Equal(422, exception.HttpStatusCode);
        Assert.Equal(1, compiler.Attempts);
        Assert.Equal(0L, await _database.CountRowsAsync("storage_mapping"));
        Assert.Equal(0L, await _database.CountRowsAsync("business_record"));

        var created = await CreateRecordAsync(stack, """{ "order_no": "SO-1" }""");

        Assert.Equal(2, compiler.Attempts);
        Assert.Equal(1, created.System.DefinitionVersion);
        Assert.Equal(1L, await _database.CountRowsAsync("storage_mapping"));
        Assert.Equal(1L, await _database.CountRowsAsync("business_record"));
    }

    [PostgresFact]
    public async Task TwoInstances_ConcurrentFirstWrite_ProvisionSingleMappingRow()
    {
        var setup = CreateStack();
        await CreatePublishedEntityAsync(setup, V1Fields);
        var stackA = CreateStack();
        var stackB = CreateStack();

        var results = await Task.WhenAll(
            CreateRecordAsync(stackA, """{ "order_no": "SO-A" }"""),
            CreateRecordAsync(stackB, """{ "order_no": "SO-B" }"""));

        Assert.All(results, result =>
        {
            Assert.Equal(1, result.System.DefinitionVersion);
            Assert.Equal(1, result.System.MappingVersion);
        });
        Assert.Equal(1L, await _database.CountRowsAsync("storage_mapping"));
        Assert.Equal(2L, await _database.CountRowsAsync("business_record"));
        var mapping = Assert.Single(await GetMappingRowsAsync());
        Assert.Equal(1, mapping.DefinitionVersion);
        Assert.Equal(1, mapping.MappingVersion);
        Assert.All(results, result => Assert.Equal(mapping.EntityId, result.EntityId));
    }

    [PostgresFact]
    public async Task NewInstance_AfterRestart_ReadsConsistentBoundState()
    {
        var stack = CreateStack();
        await CreatePublishedEntityAsync(stack, V1Fields);
        var v1Record = await CreateRecordAsync(stack, """{ "order_no": "SO-1", "note": "v1" }""");
        await PublishNextEntityVersionAsync(stack, 1, V2CompatibleFields);
        var v2Record = await CreateRecordAsync(stack, """{ "order_no": "SO-2", "note": "v2", "extra_note": "extra" }""");

        // A completely new instance (new repositories, resolvers and runtime) must read the same
        // state from PostgreSQL without relying on any in-process cache.
        var restarted = CreateStack();
        var resolved = await restarted.IdentityResolver.ResolvePublishedEntityAsync(AppCode, EntityCode);
        Assert.Equal(2, resolved.DefinitionVersion);

        var readV1 = await GetRecordAsync(restarted, v1Record.Id);
        Assert.Equal(1, readV1.System.DefinitionVersion);
        Assert.Equal(1, readV1.System.MappingVersion);
        var readV2 = await GetRecordAsync(restarted, v2Record.Id);
        Assert.Equal(2, readV2.System.DefinitionVersion);
        Assert.Equal(2, readV2.System.MappingVersion);

        var created = await CreateRecordAsync(restarted, """{ "order_no": "SO-3", "note": "after-restart" }""");
        Assert.Equal(2, created.System.DefinitionVersion);
        Assert.Equal(2, created.System.MappingVersion);
        Assert.Equal(2L, await _database.CountRowsAsync("storage_mapping"));
    }

    [PostgresFact]
    public async Task PublishedDefinitionAndProvisionedMapping_AreImmutable()
    {
        var stack = CreateStack();
        await CreatePublishedEntityAsync(stack, V1Fields);
        await CreateRecordAsync(stack, """{ "order_no": "SO-1", "note": "v1" }""");

        await using (var connection = await _database.OpenConnectionAsync())
        {
            await using var tamperDefinition = new NpgsqlCommand(
                """
                UPDATE definition.definition_version
                SET content_hash = @hash
                WHERE version = 1
                """,
                connection);
            tamperDefinition.Parameters.AddWithValue("hash", "sha256:" + new string('e', 64));
            var definitionException = await Assert.ThrowsAsync<PostgresException>(() => tamperDefinition.ExecuteNonQueryAsync());
            Assert.StartsWith("23", definitionException.SqlState, StringComparison.Ordinal);

            await using var tamperMapping = new NpgsqlCommand(
                """
                UPDATE business.storage_mapping
                SET mapping_hash = @hash
                """,
                connection);
            tamperMapping.Parameters.AddWithValue("hash", "sha256:" + new string('e', 64));
            var mappingException = await Assert.ThrowsAsync<PostgresException>(() => tamperMapping.ExecuteNonQueryAsync());
            Assert.StartsWith("23", mappingException.SqlState, StringComparison.Ordinal);

            await using var deleteMapping = new NpgsqlCommand("DELETE FROM business.storage_mapping", connection);
            var deleteException = await Assert.ThrowsAsync<PostgresException>(() => deleteMapping.ExecuteNonQueryAsync());
            Assert.StartsWith("23", deleteException.SqlState, StringComparison.Ordinal);
        }

        var mapping = Assert.Single(await GetMappingRowsAsync());
        Assert.StartsWith("sha256:", mapping.MappingHash, StringComparison.Ordinal);
        Assert.NotEqual("sha256:" + new string('e', 64), mapping.MappingHash);
        var published = await stack.Definitions.GetPublishedAsync(AppCode, DefinitionContractConstants.TypeEntity, EntityCode, 1);
        Assert.NotNull(published);
        Assert.Equal(DefinitionLifecycleStatus.Published, published!.Status);
    }

    [PostgresFact]
    public async Task RecordBinding_IsTraceableToMappingAndDefinitionVersionRows()
    {
        var stack = CreateStack();
        await CreatePublishedEntityAsync(stack, V1Fields);
        var created = await CreateRecordAsync(stack, """{ "order_no": "SO-1", "note": "v1" }""");

        await using var connection = await _database.OpenConnectionAsync();
        await using var command = new NpgsqlCommand(
            """
            SELECT br.definition_version,
                   br.mapping_version,
                   sm.definition_version,
                   sm.mapping_version,
                   dv.version,
                   dv.status,
                   sm.entity_id,
                   dv.definition_id
            FROM business.business_record br
            JOIN business.storage_mapping sm
              ON sm.application_id = br.application_id
             AND sm.entity_id = br.entity_id
             AND sm.definition_version = br.definition_version
            JOIN definition.definition_version dv
              ON dv.definition_id = br.entity_id
             AND dv.version = br.definition_version
            WHERE br.id = @record_id
            """,
            connection);
        command.Parameters.AddWithValue("record_id", created.Id);

        await using (var reader = await command.ExecuteReaderAsync())
        {
            Assert.True(await reader.ReadAsync());
            Assert.Equal(1, reader.GetInt32(0));
            Assert.Equal(1, reader.GetInt32(1));
            Assert.Equal(1, reader.GetInt32(2));
            Assert.Equal(1, reader.GetInt32(3));
            Assert.Equal(1, reader.GetInt32(4));
            Assert.Equal(DefinitionLifecycleStatus.Published, reader.GetString(5));
            Assert.Equal(reader.GetGuid(6), reader.GetGuid(7));
            Assert.False(await reader.ReadAsync());
        }

        await using var countCommand = new NpgsqlCommand(
            """
            SELECT COUNT(*)
            FROM business.storage_mapping
            WHERE entity_id = @entity_id AND definition_version = 1
            """,
            connection);
        countCommand.Parameters.AddWithValue("entity_id", created.EntityId);
        Assert.Equal(1L, Convert.ToInt64(await countCommand.ExecuteScalarAsync()));
    }

    [PostgresFact]
    public async Task UpdateAfterV2Publish_RebindsRecordToV2_WhileGetBeforeUpdateStaysV1()
    {
        var stack = CreateStack();
        await CreatePublishedEntityAsync(stack, V1Fields);
        var created = await CreateRecordAsync(stack, """{ "order_no": "SO-1", "note": "v1" }""");
        await PublishNextEntityVersionAsync(stack, 1, V2CompatibleFields);

        var beforeUpdate = await GetRecordAsync(stack, created.Id);
        Assert.Equal(1, beforeUpdate.System.DefinitionVersion);
        Assert.Equal(1, beforeUpdate.System.MappingVersion);
        Assert.Equal(1L, await _database.CountRowsAsync("storage_mapping"));

        var updated = await UpdateRecordAsync(
            stack,
            created.Id,
            expectedVersion: 1,
            """{ "note": "updated", "extra_note": "from-v2" }""");

        Assert.Equal(2, updated.Version);
        Assert.Equal(2, updated.System.DefinitionVersion);
        Assert.Equal(2, updated.System.MappingVersion);
        Assert.Equal("updated", updated.Data.GetProperty("note").GetString());
        Assert.Equal("from-v2", updated.Data.GetProperty("extra_note").GetString());
        Assert.Equal(2L, await _database.CountRowsAsync("storage_mapping"));

        var afterUpdate = await GetRecordAsync(stack, created.Id);
        Assert.Equal(2, afterUpdate.System.DefinitionVersion);
        Assert.Equal(2, afterUpdate.System.MappingVersion);
        Assert.Equal("from-v2", afterUpdate.Data.GetProperty("extra_note").GetString());
    }

    [PostgresFact]
    public async Task Get_RecordBoundToDeprecatedVersion_ThrowsExplicitErrorWithoutFallback()
    {
        var stack = CreateStack();
        await CreatePublishedEntityAsync(stack, V1Fields);
        var created = await CreateRecordAsync(stack, """{ "order_no": "SO-1", "note": "v1" }""");
        await PublishNextEntityVersionAsync(stack, 1, V2CompatibleFields);
        await stack.Definitions.UpdateStatusAsync(
            AppCode,
            DefinitionContractConstants.TypeEntity,
            EntityCode,
            1,
            DefinitionLifecycleStatus.Deprecated);

        var exception = await Assert.ThrowsAsync<BusinessDataException>(() => GetRecordAsync(stack, created.Id));

        Assert.Equal(BusinessDataErrorCodes.EntityDefinitionNotPublished, exception.Code);
        Assert.Equal(422, exception.HttpStatusCode);
        Assert.Equal(1L, await _database.CountRowsAsync("storage_mapping"));
    }

    [PostgresFact]
    public async Task Get_RecordWithoutProvisionedMapping_ThrowsStorageMappingNotFound_AndReadDoesNotWrite()
    {
        var stack = CreateStack();
        await CreatePublishedEntityAsync(stack, V1Fields);
        var application = await stack.Applications.GetByCodeAsync(AppCode);
        Assert.NotNull(application);
        var entityDbId = await new ConnectionStringIdentityLookup(_database.ConnectionString)
            .GetDefinitionMasterIdAsync(AppCode, DefinitionContractConstants.TypeEntity, EntityCode);
        Assert.NotNull(entityDbId);

        var now = DateTimeOffset.UtcNow;
        var recordId = Guid.NewGuid();
        var record = new BusinessRecordEntity(
            Id: recordId,
            ApplicationId: application!.Id,
            EntityId: entityDbId!.Value,
            DefinitionVersion: 1,
            MappingVersion: 1,
            OwnerDepartmentId: null,
            OwnerUserId: PrincipalId,
            CreatedBy: PrincipalId,
            CreatedAt: now,
            ModifiedBy: PrincipalId,
            ModifiedAt: now,
            DeletedAt: null,
            DeletedBy: null,
            Version: 1,
            Data: Json("""{ "order_no": "SO-RAW", "note": "seeded" }"""));
        var recordRepository = new PostgresBusinessRecordRepository(_database.ConnectionString);
        await _database.Transactions.ExecuteAsync(async (transaction, token) =>
        {
            await recordRepository.InsertAsync(record, transaction, token);
            return true;
        });

        var exception = await Assert.ThrowsAsync<BusinessDataException>(() => GetRecordAsync(stack, recordId));

        Assert.Equal(BusinessDataErrorCodes.StorageMappingNotFound, exception.Code);
        Assert.Equal(404, exception.HttpStatusCode);
        Assert.Equal(0L, await _database.CountRowsAsync("storage_mapping"));

        var missingVersionRecordId = Guid.NewGuid();
        var missingVersionRecord = record with { Id = missingVersionRecordId, DefinitionVersion = 7 };
        await _database.Transactions.ExecuteAsync(async (transaction, token) =>
        {
            await recordRepository.InsertAsync(missingVersionRecord, transaction, token);
            return true;
        });

        var missingVersionException = await Assert.ThrowsAsync<BusinessDataException>(() =>
            GetRecordAsync(stack, missingVersionRecordId));
        Assert.Equal(BusinessDataErrorCodes.EntityDefinitionNotFound, missingVersionException.Code);
        Assert.Equal(404, missingVersionException.HttpStatusCode);
        Assert.Equal(0L, await _database.CountRowsAsync("storage_mapping"));
    }

    private RuntimeStack CreateStack(IStorageMappingCompiler? compiler = null)
    {
        var connectionString = _database.ConnectionString;
        var fieldTypes = DefaultFieldTypeRegistry.Create();
        var applications = new PostgresApplicationRepository(connectionString);
        var definitions = new PostgresDefinitionRepository(connectionString);
        var mappings = new PostgresStorageMappingRepository(connectionString);
        var identityResolver = new RecordIdentityResolver(
            applications,
            definitions,
            new ConnectionStringIdentityLookup(connectionString));
        var mappingResolver = new StorageMappingResolver(
            mappings,
            compiler ?? new StorageMappingCompiler(),
            fieldTypes);
        var runtime = new BusinessDataRuntime(
            identityResolver,
            mappingResolver,
            new BusinessValueValidator(fieldTypes),
            new PostgresBusinessRecordRepository(connectionString),
            new PostgresRecordRelationRepository(connectionString),
            new PostgresBusinessTransactionManager(connectionString),
            TimeProvider.System);
        return new RuntimeStack(applications, definitions, mappings, identityResolver, mappingResolver, runtime);
    }

    private async Task CreatePublishedEntityAsync(RuntimeStack stack, string fieldsJson)
    {
        await stack.Applications.CreateAsync(AppCode, "PCR-003 测试应用", null, null);
        var document = BuildEntityDocument(EntityCode, 1, fieldsJson);
        await stack.Definitions.CreateAsync(document, Hash(document), null);
        await stack.Definitions.UpdateStatusAsync(
            AppCode,
            DefinitionContractConstants.TypeEntity,
            EntityCode,
            1,
            DefinitionLifecycleStatus.Published);
    }

    private static async Task PublishNextEntityVersionAsync(RuntimeStack stack, int baseVersion, string fieldsJson)
    {
        var nextVersion = baseVersion + 1;
        var document = BuildEntityDocument(EntityCode, nextVersion, fieldsJson);
        await stack.Definitions.CreateVersionAsync(document, baseVersion, Hash(document), null);
        await stack.Definitions.UpdateStatusAsync(
            AppCode,
            DefinitionContractConstants.TypeEntity,
            EntityCode,
            nextVersion,
            DefinitionLifecycleStatus.Published);
    }

    private static DefinitionDocument BuildEntityDocument(string entityCode, int version, string fieldsJson)
    {
        using var content = JsonDocument.Parse(
            $$"""{ "code": "{{entityCode}}", "identity": { "strategy": "uuid" }, "fields": {{fieldsJson}} }""");
        return new DefinitionDocument
        {
            DefinitionId = entityCode,
            DefinitionType = DefinitionContractConstants.TypeEntity,
            SchemaVersion = DefinitionContractConstants.CurrentSchemaVersion,
            DefinitionVersion = version,
            ApplicationId = AppCode,
            Name = entityCode,
            Content = content.RootElement.Clone()
        };
    }

    private static string Hash(DefinitionDocument document) =>
        new CanonicalJsonHasher().ComputeSha256(document.Content);

    private static Task<BusinessRecordResult> CreateRecordAsync(RuntimeStack stack, string dataJson) =>
        stack.Runtime.CreateAsync(new CreateRecordCommand(AppCode, EntityCode, Json(dataJson), null, Context()));

    private static Task<BusinessRecordResult> GetRecordAsync(RuntimeStack stack, Guid recordId) =>
        stack.Runtime.GetAsync(new GetRecordQuery(AppCode, EntityCode, recordId, Context()));

    private static Task<BusinessRecordResult> UpdateRecordAsync(
        RuntimeStack stack,
        Guid recordId,
        long expectedVersion,
        string dataJson) =>
        stack.Runtime.UpdateAsync(new UpdateRecordCommand(
            AppCode,
            EntityCode,
            recordId,
            expectedVersion,
            Json(dataJson),
            Context()));

    private static IBusinessExecutionContext Context() => new BusinessExecutionContext
    {
        ExecutionId = Guid.NewGuid(),
        PrincipalId = PrincipalId,
        InitiatorId = PrincipalId,
        CurrentDepartmentId = null,
        Source = "pcr003-integration-test",
        CorrelationId = "pcr003",
        ApplicationReleaseId = "test-release"
    };

    private static JsonElement Json(string json)
    {
        using var document = JsonDocument.Parse(json);
        return document.RootElement.Clone();
    }

    private async Task<List<MappingRow>> GetMappingRowsAsync()
    {
        var rows = new List<MappingRow>();
        await using var connection = await _database.OpenConnectionAsync();
        await using var command = new NpgsqlCommand(
            """
            SELECT id, entity_id, definition_version, mapping_version, mapping_hash
            FROM business.storage_mapping
            ORDER BY definition_version ASC, mapping_version ASC
            """,
            connection);
        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            rows.Add(new MappingRow(
                reader.GetGuid(0),
                reader.GetGuid(1),
                reader.GetInt32(2),
                reader.GetInt32(3),
                reader.GetString(4)));
        }

        return rows;
    }

    private async Task<List<DefinitionVersionRow>> GetDefinitionVersionRowsAsync()
    {
        var rows = new List<DefinitionVersionRow>();
        await using var connection = await _database.OpenConnectionAsync();
        await using var command = new NpgsqlCommand(
            """
            SELECT id, version, status, content_hash
            FROM definition.definition_version
            ORDER BY version ASC
            """,
            connection);
        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            rows.Add(new DefinitionVersionRow(
                reader.GetGuid(0),
                reader.GetInt32(1),
                reader.GetString(2),
                reader.GetString(3)));
        }

        return rows;
    }

    private sealed record RuntimeStack(
        PostgresApplicationRepository Applications,
        PostgresDefinitionRepository Definitions,
        PostgresStorageMappingRepository Mappings,
        RecordIdentityResolver IdentityResolver,
        StorageMappingResolver MappingResolver,
        BusinessDataRuntime Runtime);

    private sealed record MappingRow(
        Guid Id,
        Guid EntityId,
        int DefinitionVersion,
        int MappingVersion,
        string MappingHash);

    private sealed record DefinitionVersionRow(
        Guid Id,
        int Version,
        string Status,
        string ContentHash);

    private sealed class ConnectionStringIdentityLookup : IDefinitionIdentityLookup
    {
        private readonly string _connectionString;

        public ConnectionStringIdentityLookup(string connectionString) => _connectionString = connectionString;

        public async Task<Guid?> GetDefinitionMasterIdAsync(
            string applicationCode,
            string definitionType,
            string definitionCode,
            CancellationToken cancellationToken = default)
        {
            await using var connection = new NpgsqlConnection(_connectionString);
            await connection.OpenAsync(cancellationToken);
            await using var command = new NpgsqlCommand(
                """
                SELECT d.id
                FROM definition.definition d
                JOIN definition.application a ON a.id = d.application_id
                WHERE a.application_code = @application_code
                  AND d.definition_type = @definition_type
                  AND d.definition_code = @definition_code
                LIMIT 1
                """,
                connection);
            command.Parameters.AddWithValue("application_code", applicationCode);
            command.Parameters.AddWithValue("definition_type", definitionType);
            command.Parameters.AddWithValue("definition_code", definitionCode);
            var result = await command.ExecuteScalarAsync(cancellationToken);
            return result is Guid id ? id : null;
        }
    }

    private sealed class FailOnceCompiler : IStorageMappingCompiler
    {
        private readonly IStorageMappingCompiler _inner;

        public FailOnceCompiler(IStorageMappingCompiler inner) => _inner = inner;

        public int Attempts { get; private set; }

        public StorageMappingCompilationResult Compile(StorageMappingCompilationContext context)
        {
            Attempts++;
            if (Attempts == 1)
            {
                return new StorageMappingCompilationResult(
                    Succeeded: false,
                    Mapping: null,
                    Diagnostics:
                    [
                        new Diagnostic(
                            BusinessDataErrorCodes.StorageMappingInvalid,
                            DiagnosticSeverity.Error,
                            context.EntityDefinition.DefinitionId,
                            "mapping",
                            "Injected transient compiler failure.")
                    ]);
            }

            return _inner.Compile(context);
        }
    }
}
