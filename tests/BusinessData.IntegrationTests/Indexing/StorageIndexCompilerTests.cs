using System.Text.Json;
using System.Text.RegularExpressions;
using LowCodePlatform.BusinessData.Application.Abstractions;
using LowCodePlatform.BusinessData.Contracts;
using LowCodePlatform.BusinessData.Infrastructure.Indexing;
using LowCodePlatform.BusinessData.IntegrationTests.Support;
using Npgsql;
using Xunit;

namespace LowCodePlatform.BusinessData.IntegrationTests.Indexing;

public sealed class StorageIndexCompilerTests : IAsyncLifetime
{
    private static readonly Regex SafeIndexNameRegex = new(@"\A[a-z][a-z0-9_]{0,62}\z", RegexOptions.CultureInvariant);

    private readonly BusinessDataTestDatabase _database = new();
    private Guid _applicationId;
    private Guid _entityId;

    public async Task InitializeAsync()
    {
        await _database.InitializeAsync(GetType());
        _applicationId = await _database.CreateApplicationAsync();
        _entityId = await _database.CreateDefinitionAsync(_applicationId, "entity", "sales_order");
    }

    public Task DisposeAsync() => _database.DisposeAsync();

    [PostgresFact]
    public async Task ApplyIndexes_SingleFieldIndex_CreatesPhysicalIndexAndPersistsActivePlan()
    {
        var mapping = await CreateAndSaveMappingAsync(
        [
            new StorageIndexDefinition("ix_sales_order_order_no", ["order_no"], "btree", false, "entity")
        ]);

        var results = await CreateCompiler().ApplyIndexesAsync(mapping);

        var result = Assert.Single(results);
        Assert.Equal(StorageIndexStatus.Active, result.Status);
        Assert.Equal("ix_sales_order_order_no", result.IndexKey);
        Assert.Equal(["order_no"], result.FieldIds.ToArray());
        Assert.Equal("btree", result.IndexType);
        Assert.False(result.IsUnique);
        Assert.Null(result.DiagnosticCode);
        Assert.Null(result.DiagnosticMessage);
        Assert.NotNull(result.AppliedAt);
        Assert.Matches(SafeIndexNameRegex, result.IndexName);
        Assert.True(result.IndexName.Length <= 63);
        Assert.StartsWith("ix_br_", result.IndexName);

        var persisted = Assert.Single(await _database.Indexes.ListByEntityAsync(_applicationId, _entityId));
        Assert.Equal(result.Id, persisted.Id);
        Assert.Equal(StorageIndexStatus.Active, persisted.Status);
        Assert.NotNull(persisted.AppliedAt);
        Assert.True(Math.Abs((persisted.AppliedAt!.Value - result.AppliedAt!.Value).TotalMilliseconds) < 1);
        Assert.Null(persisted.DiagnosticCode);

        var indexDef = await GetIndexDefinitionAsync(result.IndexName);
        Assert.NotNull(indexDef);
        Assert.Contains("CREATE INDEX", indexDef!, StringComparison.Ordinal);
        Assert.DoesNotContain("UNIQUE", indexDef!, StringComparison.Ordinal);
        Assert.Contains("ON business.business_record", indexDef!, StringComparison.Ordinal);
        Assert.Contains("data ->> 'order_no'", indexDef!, StringComparison.Ordinal);
        Assert.Contains(_applicationId.ToString("D"), indexDef!, StringComparison.Ordinal);
        Assert.Contains(_entityId.ToString("D"), indexDef!, StringComparison.Ordinal);
        Assert.Contains("deleted_at IS NULL", indexDef!, StringComparison.Ordinal);
    }

    [PostgresFact]
    public async Task ApplyIndexes_UniqueIndex_BlocksDuplicateActiveRecords()
    {
        var mapping = await CreateAndSaveMappingAsync(
        [
            new StorageIndexDefinition("ix_sales_order_order_no", ["order_no"], "btree", true, "entity")
        ]);

        var result = Assert.Single(await CreateCompiler().ApplyIndexesAsync(mapping));
        Assert.Equal(StorageIndexStatus.Active, result.Status);
        Assert.True(result.IsUnique);

        var indexDef = await GetIndexDefinitionAsync(result.IndexName);
        Assert.NotNull(indexDef);
        Assert.Contains("CREATE UNIQUE INDEX", indexDef!, StringComparison.Ordinal);
        Assert.Contains("data ->> 'order_no'", indexDef!, StringComparison.Ordinal);

        await InsertRecordAsync(CreateRecord("SO-0001"));

        var duplicate = await Assert.ThrowsAsync<BusinessDataException>(
            () => InsertRecordAsync(CreateRecord("SO-0001")));
        Assert.Equal(BusinessDataErrorCodes.RecordUniqueConstraintViolation, duplicate.Code);

        await InsertRecordAsync(CreateRecord("SO-0002"));
        Assert.Equal(2, await _database.CountRowsAsync("business_record"));
    }

    [PostgresFact]
    public async Task ApplyIndexes_UniqueIndex_IgnoresSoftDeletedRecordsAndAllowsRecreate()
    {
        var mapping = await CreateAndSaveMappingAsync(
        [
            new StorageIndexDefinition("ix_sales_order_order_no", ["order_no"], "btree", true, "entity")
        ]);

        var deletedRecord = CreateRecord("SO-0001");
        await InsertRecordAsync(deletedRecord);
        Assert.True(await SoftDeleteRecordAsync(deletedRecord));

        var activeRecord = CreateRecord("SO-0001");
        await InsertRecordAsync(activeRecord);

        var result = Assert.Single(await CreateCompiler().ApplyIndexesAsync(mapping));
        Assert.Equal(StorageIndexStatus.Active, result.Status);
        Assert.Null(result.DiagnosticCode);
        Assert.NotNull(result.AppliedAt);

        var duplicate = await Assert.ThrowsAsync<BusinessDataException>(
            () => InsertRecordAsync(CreateRecord("SO-0001")));
        Assert.Equal(BusinessDataErrorCodes.RecordUniqueConstraintViolation, duplicate.Code);

        Assert.True(await SoftDeleteRecordAsync(activeRecord));
        await InsertRecordAsync(CreateRecord("SO-0001"));
        Assert.Equal(3, await _database.CountRowsAsync("business_record"));
    }

    [PostgresFact]
    public async Task ApplyIndexes_UniqueIndex_WithExistingDuplicates_RecordsFailedWithoutDdl()
    {
        var mapping = await CreateAndSaveMappingAsync(
        [
            new StorageIndexDefinition("ix_sales_order_order_no", ["order_no"], "btree", true, "entity")
        ]);

        await InsertRecordAsync(CreateRecord("SO-0001"));
        var second = CreateRecord("SO-0001");
        await InsertRecordAsync(second);

        var baselineIndexes = await CountBusinessIndexesAsync();
        var compiler = CreateCompiler();
        var result = Assert.Single(await compiler.ApplyIndexesAsync(mapping));

        Assert.Equal(StorageIndexStatus.Failed, result.Status);
        Assert.Equal(BusinessDataErrorCodes.IndexCreationFailed, result.DiagnosticCode);
        Assert.NotNull(result.DiagnosticMessage);
        Assert.Contains("duplicate", result.DiagnosticMessage!, StringComparison.OrdinalIgnoreCase);
        Assert.Null(result.AppliedAt);
        Assert.Matches(SafeIndexNameRegex, result.IndexName);

        var persisted = Assert.Single(await _database.Indexes.ListByEntityAsync(_applicationId, _entityId));
        Assert.Equal(StorageIndexStatus.Failed, persisted.Status);
        Assert.Equal(BusinessDataErrorCodes.IndexCreationFailed, persisted.DiagnosticCode);
        Assert.Equal(result.DiagnosticMessage, persisted.DiagnosticMessage);
        Assert.Null(persisted.AppliedAt);
        Assert.Null(await GetIndexDefinitionAsync(result.IndexName));
        Assert.Equal(baselineIndexes, await CountBusinessIndexesAsync());

        Assert.True(await SoftDeleteRecordAsync(second));
        var retried = Assert.Single(await compiler.ApplyIndexesAsync(mapping));
        Assert.Equal(StorageIndexStatus.Active, retried.Status);
        Assert.Null(retried.DiagnosticCode);
        Assert.NotNull(retried.AppliedAt);
        Assert.Equal(result.IndexName, retried.IndexName);
        Assert.NotNull(await GetIndexDefinitionAsync(retried.IndexName));
    }

    [PostgresFact]
    public async Task ApplyIndexes_UniqueIndex_IgnoresAllNullCombinations()
    {
        var mapping = await CreateAndSaveMappingAsync(
        [
            new StorageIndexDefinition("ix_sales_order_order_no", ["order_no"], "btree", true, "entity")
        ]);

        await InsertRecordAsync(CreateRecord(null));
        await InsertRecordAsync(CreateRecord(null));

        var result = Assert.Single(await CreateCompiler().ApplyIndexesAsync(mapping));
        Assert.Equal(StorageIndexStatus.Active, result.Status);
        Assert.Null(result.DiagnosticCode);
        Assert.NotNull(result.AppliedAt);

        await InsertRecordAsync(CreateRecord(null));
        Assert.Equal(3, await _database.CountRowsAsync("business_record"));
    }

    [PostgresTheory]
    [InlineData("missing_field")]
    [InlineData("order_no; DROP TABLE business.business_record; --")]
    [InlineData("Order_No")]
    [InlineData("1_order")]
    public async Task ApplyIndexes_InvalidFieldName_DoesNotExecuteDdl(string invalidField)
    {
        var mapping = await CreateAndSaveMappingAsync(
        [
            new StorageIndexDefinition("ix_sales_order_invalid", [invalidField], "btree", false, "entity")
        ]);

        var baselineIndexes = await CountBusinessIndexesAsync();
        var result = Assert.Single(await CreateCompiler().ApplyIndexesAsync(mapping));

        Assert.Equal(StorageIndexStatus.Failed, result.Status);
        Assert.Equal(BusinessDataErrorCodes.IndexCreationFailed, result.DiagnosticCode);
        Assert.NotNull(result.DiagnosticMessage);
        Assert.Null(result.AppliedAt);
        Assert.Equal(baselineIndexes, await CountBusinessIndexesAsync());
        Assert.Null(await GetIndexDefinitionAsync(result.IndexName));
        Assert.True(await BusinessRecordTableExistsAsync());

        var persisted = Assert.Single(await _database.Indexes.ListByEntityAsync(_applicationId, _entityId));
        Assert.Equal(StorageIndexStatus.Failed, persisted.Status);
        Assert.Equal(BusinessDataErrorCodes.IndexCreationFailed, persisted.DiagnosticCode);
        Assert.Null(persisted.AppliedAt);
    }

    [PostgresFact]
    public async Task ApplyIndexes_InjectedJsonPathInMapping_DoesNotExecuteDdl()
    {
        var fields = new Dictionary<string, FieldStorageMapping>(StringComparer.Ordinal)
        {
            ["order_no"] = TextField("order_no", ["order_no'; DROP TABLE business.business_record; --"])
        };
        var mapping = await CreateAndSaveMappingAsync(
        [
            new StorageIndexDefinition("ix_sales_order_order_no", ["order_no"], "btree", true, "entity")
        ],
        fields);

        var baselineIndexes = await CountBusinessIndexesAsync();
        var result = Assert.Single(await CreateCompiler().ApplyIndexesAsync(mapping));

        Assert.Equal(StorageIndexStatus.Failed, result.Status);
        Assert.Equal(BusinessDataErrorCodes.IndexCreationFailed, result.DiagnosticCode);
        Assert.Null(result.AppliedAt);
        Assert.Equal(baselineIndexes, await CountBusinessIndexesAsync());
        Assert.True(await BusinessRecordTableExistsAsync());

        var persisted = Assert.Single(await _database.Indexes.ListByEntityAsync(_applicationId, _entityId));
        Assert.Equal(StorageIndexStatus.Failed, persisted.Status);
        Assert.Equal(BusinessDataErrorCodes.IndexCreationFailed, persisted.DiagnosticCode);
    }

    [PostgresFact]
    public async Task ApplyIndexes_InvalidIndexKeyInjection_RecordsSafeFailurePlanWithoutDdl()
    {
        var mapping = await CreateAndSaveMappingAsync(
        [
            new StorageIndexDefinition("ix_x'; DROP TABLE business.business_record; --", ["order_no"], "btree", false, "entity")
        ]);

        var baselineIndexes = await CountBusinessIndexesAsync();
        var result = Assert.Single(await CreateCompiler().ApplyIndexesAsync(mapping));

        Assert.Equal(StorageIndexStatus.Failed, result.Status);
        Assert.Equal(BusinessDataErrorCodes.IndexCreationFailed, result.DiagnosticCode);
        Assert.Null(result.AppliedAt);
        Assert.StartsWith("ix_invalid_", result.IndexKey);
        Assert.Matches(@"\Aix_invalid_[a-z0-9]{24}\z", result.IndexKey);
        Assert.Matches(SafeIndexNameRegex, result.IndexName);
        Assert.Equal(baselineIndexes, await CountBusinessIndexesAsync());
        Assert.True(await BusinessRecordTableExistsAsync());

        var persisted = Assert.Single(await _database.Indexes.ListByEntityAsync(_applicationId, _entityId));
        Assert.Equal(StorageIndexStatus.Failed, persisted.Status);
        Assert.Equal(result.IndexKey, persisted.IndexKey);
    }

    [PostgresTheory]
    [InlineData("index_type")]
    [InlineData("scope")]
    [InlineData("too_many_fields")]
    [InlineData("empty_fields")]
    [InlineData("multi_segment_path")]
    public async Task ApplyIndexes_InvalidIndexDefinition_RecordsFailedWithoutDdl(string scenario)
    {
        var fields = DefaultFields();
        StorageIndexDefinition definition;
        switch (scenario)
        {
            case "index_type":
                definition = new StorageIndexDefinition("ix_sales_order_order_no", ["order_no"], "hash", false, "entity");
                break;
            case "scope":
                definition = new StorageIndexDefinition("ix_sales_order_order_no", ["order_no"], "btree", false, "global");
                break;
            case "too_many_fields":
                for (var i = 1; i <= 5; i++)
                {
                    var fieldId = $"extra_{i}";
                    fields[fieldId] = TextField(fieldId);
                }

                definition = new StorageIndexDefinition(
                    "ix_sales_order_many",
                    ["order_no", "customer_name", "extra_1", "extra_2", "extra_3"],
                    "btree",
                    false,
                    "entity");
                break;
            case "empty_fields":
                definition = new StorageIndexDefinition("ix_sales_order_order_no", [], "btree", false, "entity");
                break;
            case "multi_segment_path":
                fields["order_no"] = TextField("order_no", ["order_no", "nested"]);
                definition = new StorageIndexDefinition("ix_sales_order_order_no", ["order_no"], "btree", false, "entity");
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(scenario));
        }

        var mapping = await CreateAndSaveMappingAsync([definition], fields);

        var baselineIndexes = await CountBusinessIndexesAsync();
        var result = Assert.Single(await CreateCompiler().ApplyIndexesAsync(mapping));

        Assert.Equal(StorageIndexStatus.Failed, result.Status);
        Assert.Equal(BusinessDataErrorCodes.IndexCreationFailed, result.DiagnosticCode);
        Assert.NotNull(result.DiagnosticMessage);
        Assert.Null(result.AppliedAt);
        Assert.Equal(baselineIndexes, await CountBusinessIndexesAsync());
        Assert.Null(await GetIndexDefinitionAsync(result.IndexName));

        var persisted = Assert.Single(await _database.Indexes.ListByEntityAsync(_applicationId, _entityId));
        Assert.Equal(StorageIndexStatus.Failed, persisted.Status);
        Assert.Equal(BusinessDataErrorCodes.IndexCreationFailed, persisted.DiagnosticCode);
        Assert.NotEmpty(persisted.FieldIds);
    }

    [PostgresFact]
    public async Task ApplyIndexes_ExceedingBudgets_RecordsAllIndexesFailedWithoutDdl()
    {
        var secondEntityId = await _database.CreateDefinitionAsync(_applicationId, "entity", "sales_order_item");

        var manyFields = new Dictionary<string, FieldStorageMapping>(StringComparer.Ordinal);
        var manyIndexes = new List<StorageIndexDefinition>();
        for (var i = 0; i < BusinessDataContractConstants.MaxIndexesPerEntity + 1; i++)
        {
            var fieldId = $"field_{i}";
            manyFields[fieldId] = TextField(fieldId);
            manyIndexes.Add(new StorageIndexDefinition($"ix_sales_order_{fieldId}", [fieldId], "btree", false, "entity"));
        }

        var manyMapping = BuildMapping(_applicationId, _entityId, "sales_order", manyIndexes, manyFields);
        await _database.StorageMappings.SaveAsync(manyMapping, BusinessDataTestFactory.OperatorId);

        var uniqueFields = new Dictionary<string, FieldStorageMapping>(StringComparer.Ordinal);
        var uniqueIndexes = new List<StorageIndexDefinition>();
        for (var i = 0; i < BusinessDataContractConstants.MaxUniqueIndexesPerEntity + 1; i++)
        {
            var fieldId = $"code_{i}";
            uniqueFields[fieldId] = TextField(fieldId, unique: true);
            uniqueIndexes.Add(new StorageIndexDefinition(
                $"ix_sales_order_item_{fieldId}",
                [fieldId],
                "btree",
                true,
                "entity"));
        }

        var uniqueMapping = BuildMapping(_applicationId, secondEntityId, "sales_order_item", uniqueIndexes, uniqueFields);
        await _database.StorageMappings.SaveAsync(uniqueMapping, BusinessDataTestFactory.OperatorId);

        var baselineIndexes = await CountBusinessIndexesAsync();
        var compiler = CreateCompiler();

        var manyResults = await compiler.ApplyIndexesAsync(manyMapping);
        Assert.Equal(BusinessDataContractConstants.MaxIndexesPerEntity + 1, manyResults.Count);
        Assert.All(manyResults, record =>
        {
            Assert.Equal(StorageIndexStatus.Failed, record.Status);
            Assert.Equal(BusinessDataErrorCodes.IndexCreationFailed, record.DiagnosticCode);
            Assert.Null(record.AppliedAt);
        });

        var uniqueResults = await compiler.ApplyIndexesAsync(uniqueMapping);
        Assert.Equal(BusinessDataContractConstants.MaxUniqueIndexesPerEntity + 1, uniqueResults.Count);
        Assert.All(uniqueResults, record =>
        {
            Assert.Equal(StorageIndexStatus.Failed, record.Status);
            Assert.Equal(BusinessDataErrorCodes.IndexCreationFailed, record.DiagnosticCode);
            Assert.Null(record.AppliedAt);
        });

        Assert.Equal(baselineIndexes, await CountBusinessIndexesAsync());
        Assert.Equal(
            BusinessDataContractConstants.MaxIndexesPerEntity + 1 + BusinessDataContractConstants.MaxUniqueIndexesPerEntity + 1,
            await _database.CountRowsAsync("storage_index"));
    }

    [PostgresFact]
    public async Task ApplyIndexes_SameIndexKeyAcrossEntities_ProducesDistinctDeterministicNames()
    {
        var otherEntityId = await _database.CreateDefinitionAsync(_applicationId, "entity", "sales_order_item");
        var firstMapping = BuildMapping(
            _applicationId,
            _entityId,
            "sales_order",
            [new StorageIndexDefinition("ix_sales_order_order_no", ["order_no"], "btree", false, "entity")]);
        var secondMapping = BuildMapping(
            _applicationId,
            otherEntityId,
            "sales_order_item",
            [new StorageIndexDefinition("ix_sales_order_order_no", ["order_no"], "btree", false, "entity")]);
        await _database.StorageMappings.SaveAsync(firstMapping, BusinessDataTestFactory.OperatorId);
        await _database.StorageMappings.SaveAsync(secondMapping, BusinessDataTestFactory.OperatorId);

        var compiler = CreateCompiler();
        var first = Assert.Single(await compiler.ApplyIndexesAsync(firstMapping));
        var second = Assert.Single(await compiler.ApplyIndexesAsync(secondMapping));

        Assert.Equal(StorageIndexStatus.Active, first.Status);
        Assert.Equal(StorageIndexStatus.Active, second.Status);
        Assert.NotEqual(first.IndexName, second.IndexName);
        Assert.Matches(SafeIndexNameRegex, first.IndexName);
        Assert.Matches(SafeIndexNameRegex, second.IndexName);
        Assert.NotNull(await GetIndexDefinitionAsync(first.IndexName));
        Assert.NotNull(await GetIndexDefinitionAsync(second.IndexName));

        var reapplied = Assert.Single(await compiler.ApplyIndexesAsync(firstMapping));
        Assert.Equal(first.IndexName, reapplied.IndexName);
        Assert.Equal(first.Id, reapplied.Id);
        Assert.Equal(StorageIndexStatus.Active, reapplied.Status);
        Assert.Single(await _database.Indexes.ListByEntityAsync(_applicationId, _entityId));
    }

    [PostgresFact]
    public async Task ApplyIndexes_CompositeIndex_CreatesMultiColumnExpressionIndex()
    {
        var mapping = await CreateAndSaveMappingAsync(
        [
            new StorageIndexDefinition("ix_sales_order_no_customer", ["order_no", "customer_name"], "btree", false, "entity")
        ]);

        var result = Assert.Single(await CreateCompiler().ApplyIndexesAsync(mapping));

        Assert.Equal(StorageIndexStatus.Active, result.Status);
        Assert.Equal(["order_no", "customer_name"], result.FieldIds.ToArray());
        var indexDef = await GetIndexDefinitionAsync(result.IndexName);
        Assert.NotNull(indexDef);
        var orderNoIndex = indexDef!.IndexOf("data ->> 'order_no'", StringComparison.Ordinal);
        var customerIndex = indexDef.IndexOf("data ->> 'customer_name'", StringComparison.Ordinal);
        Assert.True(orderNoIndex >= 0);
        Assert.True(customerIndex > orderNoIndex);
    }

    [PostgresFact]
    public async Task ApplyIndexes_CompositeUniqueIndex_PartialNullTuples_MatchPostgresNullsDistinctSemantics()
    {
        var mapping = await CreateAndSaveMappingAsync(
        [
            new StorageIndexDefinition("ix_sales_order_order_no_customer", ["order_no", "customer_name"], "btree", true, "entity")
        ]);

        // Two rows with the same order_no but NULL customer_name are distinct under PostgreSQL's
        // default NULLS DISTINCT unique index semantics; duplicate detection must not reject them.
        await InsertRecordAsync(CreateRecord("SO-0001"));
        await InsertRecordAsync(CreateRecord("SO-0001"));

        var result = Assert.Single(await CreateCompiler().ApplyIndexesAsync(mapping));
        Assert.Equal(StorageIndexStatus.Active, result.Status);
        Assert.Null(result.DiagnosticCode);
        Assert.NotNull(result.AppliedAt);

        // A fully non-null tuple still enforces uniqueness at write time.
        await InsertRecordAsync(CreateRecord("SO-0002", customerName: "C1"));
        var duplicate = await Assert.ThrowsAsync<BusinessDataException>(
            () => InsertRecordAsync(CreateRecord("SO-0002", customerName: "C1")));
        Assert.Equal(BusinessDataErrorCodes.RecordUniqueConstraintViolation, duplicate.Code);

        // Duplicate detection must reject creation when a fully non-null tuple already repeats.
        var otherEntityId = await _database.CreateDefinitionAsync(_applicationId, "entity", "sales_order_item");
        var secondMapping = await CreateAndSaveMappingAsync(
        [
            new StorageIndexDefinition("ix_sales_order_order_no_customer", ["order_no", "customer_name"], "btree", true, "entity")
        ], entityId: otherEntityId, entityCode: "sales_order_item");
        await InsertRecordAsync(CreateRecord("SO-0003", entityId: otherEntityId, customerName: "C9"));
        await InsertRecordAsync(CreateRecord("SO-0003", entityId: otherEntityId, customerName: "C9"));

        var rejected = Assert.Single(await CreateCompiler().ApplyIndexesAsync(secondMapping));
        Assert.Equal(StorageIndexStatus.Failed, rejected.Status);
        Assert.Equal(BusinessDataErrorCodes.IndexCreationFailed, rejected.DiagnosticCode);
        Assert.Contains("duplicate", rejected.DiagnosticMessage!, StringComparison.OrdinalIgnoreCase);
    }

    private PostgresStorageIndexCompiler CreateCompiler() =>
        new(_database.ConnectionString, _database.Indexes);

    private async Task<StorageMapping> CreateAndSaveMappingAsync(
        IReadOnlyList<StorageIndexDefinition> indexes,
        IReadOnlyDictionary<string, FieldStorageMapping>? fields = null,
        Guid? entityId = null,
        string entityCode = "sales_order")
    {
        var mapping = BuildMapping(_applicationId, entityId ?? _entityId, entityCode, indexes, fields);
        await _database.StorageMappings.SaveAsync(mapping, BusinessDataTestFactory.OperatorId);
        return mapping;
    }

    private static StorageMapping BuildMapping(
        Guid applicationId,
        Guid entityId,
        string entityCode,
        IReadOnlyList<StorageIndexDefinition> indexes,
        IReadOnlyDictionary<string, FieldStorageMapping>? fields = null) =>
        new(
            MappingId: Guid.NewGuid(),
            MappingVersion: 1,
            ApplicationId: applicationId,
            EntityId: entityId,
            EntityCode: entityCode,
            DefinitionVersion: 1,
            MappingSchemaVersion: BusinessDataContractConstants.MappingSchemaVersion,
            CompilerVersion: BusinessDataContractConstants.CompilerVersion,
            StorageModel: BusinessDataContractConstants.StorageModelSharedRecordTable,
            RecordTableId: BusinessDataContractConstants.RecordTableId,
            Status: StorageMappingStatus.Active,
            Fields: fields ?? DefaultFields(),
            Relationships: [],
            Indexes: indexes,
            Compatibility: new StorageMappingCompatibility(true, true, []),
            MappingHash: "sha256:" + new string('a', 64));

    private static Dictionary<string, FieldStorageMapping> DefaultFields() =>
        new(StringComparer.Ordinal)
        {
            ["order_no"] = TextField("order_no"),
            ["customer_name"] = TextField("customer_name")
        };

    private static FieldStorageMapping TextField(
        string fieldId,
        IReadOnlyList<string>? jsonPath = null,
        bool unique = false) =>
        new(
            FieldId: fieldId,
            LogicalType: "string",
            Strategy: FieldStorageStrategy.IndexedProjection,
            JsonPath: jsonPath ?? [fieldId],
            Required: false,
            Nullable: true,
            Readonly: false,
            Unique: unique);

    private BusinessRecordEntity CreateRecord(string? orderNo, Guid? entityId = null, string? customerName = null)
    {
        var payload = new Dictionary<string, string?>();
        if (orderNo is not null)
        {
            payload["order_no"] = orderNo;
        }

        if (customerName is not null)
        {
            payload["customer_name"] = customerName;
        }

        return BusinessDataTestFactory.CreateRecord(
            _applicationId,
            entityId ?? _entityId,
            JsonSerializer.Serialize(payload));
    }

    private Task InsertRecordAsync(BusinessRecordEntity record) =>
        _database.Transactions.ExecuteAsync(async (transaction, cancellationToken) =>
        {
            await _database.Records.InsertAsync(record, transaction, cancellationToken);
            return true;
        });

    private Task<bool> SoftDeleteRecordAsync(BusinessRecordEntity record) =>
        _database.Transactions.ExecuteAsync((transaction, cancellationToken) =>
            _database.Records.SoftDeleteAsync(
                new RecordIdentity(record.ApplicationId, record.EntityId, record.Id),
                record.Version,
                BusinessDataTestFactory.OperatorId,
                BusinessDataTestFactory.BaseTime.AddMinutes(1),
                transaction,
                cancellationToken));

    private async Task<string?> GetIndexDefinitionAsync(string indexName)
    {
        await using var connection = await _database.OpenConnectionAsync();
        await using var command = new NpgsqlCommand(
            "SELECT indexdef FROM pg_indexes WHERE schemaname = 'business' AND indexname = @index_name",
            connection);
        command.Parameters.AddWithValue("index_name", indexName);
        return await command.ExecuteScalarAsync() as string;
    }

    private async Task<long> CountBusinessIndexesAsync()
    {
        await using var connection = await _database.OpenConnectionAsync();
        await using var command = new NpgsqlCommand(
            "SELECT COUNT(*) FROM pg_indexes WHERE schemaname = 'business'",
            connection);
        return Convert.ToInt64(
            await command.ExecuteScalarAsync(),
            System.Globalization.CultureInfo.InvariantCulture);
    }

    private async Task<bool> BusinessRecordTableExistsAsync()
    {
        await using var connection = await _database.OpenConnectionAsync();
        await using var command = new NpgsqlCommand(
            "SELECT to_regclass('business.business_record') IS NOT NULL",
            connection);
        return await command.ExecuteScalarAsync() is true;
    }
}
