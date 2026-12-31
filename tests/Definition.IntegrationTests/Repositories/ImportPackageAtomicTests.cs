using LowCodePlatform.Definition.Contracts;
using Npgsql;
using Xunit;

namespace LowCodePlatform.Definition.IntegrationTests.Repositories;

public sealed class ImportPackageAtomicTests : IAsyncLifetime
{
    private readonly PostgresTestDatabase _database = new();

    public async Task InitializeAsync()
    {
        await _database.InitializeAsync(GetType());
        await _database.MigrationRunner.MigrateAsync();
    }

    public Task DisposeAsync() => _database.DisposeAsync();

    [PostgresFact]
    public async Task ImportPackageAtomicAsync_CreatesApplicationAndAllDefinitions()
    {
        var application = TestDefinitionFactory.NewApplication("package_app", "定义包应用", "整包导入测试");
        var documents = new[]
        {
            TestDefinitionFactory.CreateDocument(
                "package_app",
                "package_app",
                DefinitionContractConstants.TypeApplication,
                contentJson: """{"entities":["sales_order","sales_order_line"]}"""),
            TestDefinitionFactory.CreateDocument(
                "package_app",
                "sales_order",
                DefinitionContractConstants.TypeEntity,
                contentJson: """{"fields":[{"id":"order_no","type":"string"}]}"""),
            TestDefinitionFactory.CreateDocument(
                "package_app",
                "sales_order_line",
                DefinitionContractConstants.TypeEntity,
                contentJson: """{"fields":[{"id":"line_no","type":"string"}]}"""),
            TestDefinitionFactory.CreateDocument(
                "package_app",
                "order_to_line",
                DefinitionContractConstants.TypeRelationship,
                contentJson: """{"source_entity_id":"sales_order","target_entity_id":"sales_order_line"}""")
        };
        var items = documents
            .Select(document => (document, TestDefinitionFactory.Hash(document)))
            .ToList();
        var createdBy = Guid.NewGuid();

        var records = await _database.Definitions.ImportPackageAtomicAsync(application, items, createdBy);

        Assert.Equal(4, records.Count);
        Assert.All(records, record =>
        {
            Assert.Equal("package_app", record.ApplicationId);
            Assert.Equal(1, record.Version);
            Assert.Null(record.BaseVersion);
            Assert.Equal(DefinitionLifecycleStatus.Draft, record.Status);
            Assert.Equal(createdBy, record.CreatedBy);
        });
        Assert.Equal(
            new[] { "order_to_line", "package_app", "sales_order", "sales_order_line" },
            records.Select(record => record.DefinitionId).OrderBy(id => id, StringComparer.Ordinal).ToArray());

        var storedApplication = await _database.Applications.GetByCodeAsync("package_app");
        Assert.NotNull(storedApplication);
        Assert.Equal("定义包应用", storedApplication!.DisplayName);
        Assert.Equal("整包导入测试", storedApplication.Description);

        var listed = await _database.Definitions.ListAsync("package_app");
        Assert.Equal(4, listed.Count);
    }

    [PostgresFact]
    public async Task ImportPackageAtomicAsync_ExistingApplication_IsConfirmedAndReused()
    {
        var existing = await _database.Applications.CreateAsync("existing_app", "已有应用", null, null);
        var application = TestDefinitionFactory.NewApplication("existing_app", "包内名称");
        var document = TestDefinitionFactory.CreateDocument("existing_app", "entity_a");
        var items = new List<(DefinitionDocument, string)> { (document, TestDefinitionFactory.Hash(document)) };

        var records = await _database.Definitions.ImportPackageAtomicAsync(application, items, null);

        Assert.Single(records);
        Assert.Equal(existing.Id, records[0].ApplicationDbId);

        var applications = await _database.Applications.ListAsync();
        Assert.Single(applications);
        Assert.Equal(existing.Id, applications[0].Id);
        Assert.Equal("已有应用", applications[0].DisplayName);
    }

    [PostgresFact]
    public async Task ImportPackageAtomicAsync_FailureRollsBackApplicationAndEarlierDefinitions()
    {
        var application = TestDefinitionFactory.NewApplication("rollback_app", "回滚测试应用");
        var first = TestDefinitionFactory.CreateDocument("rollback_app", "entity_first");
        var duplicate = TestDefinitionFactory.CreateDocument("rollback_app", "entity_first");
        var items = new List<(DefinitionDocument, string)>
        {
            (first, TestDefinitionFactory.Hash(first)),
            (duplicate, TestDefinitionFactory.Hash(duplicate))
        };

        var exception = await Assert.ThrowsAsync<DefinitionDomainException>(
            () => _database.Definitions.ImportPackageAtomicAsync(application, items, null));

        Assert.Equal(DiagnosticCode.DefinitionAlreadyExists, exception.Code);
        Assert.Equal(409, exception.HttpStatusCode);

        Assert.Null(await _database.Applications.GetByCodeAsync("rollback_app"));
        Assert.Empty(await _database.Definitions.ListAsync("rollback_app"));

        await using var connection = await _database.OpenConnectionAsync();
        await using var countCommand = new NpgsqlCommand(
            "SELECT count(*) FROM definition.application WHERE application_code = @code",
            connection);
        countCommand.Parameters.AddWithValue("code", "rollback_app");
        Assert.Equal(0L, Convert.ToInt64(await countCommand.ExecuteScalarAsync()));
    }

    [PostgresFact]
    public async Task ImportPackageAtomicAsync_FailureDoesNotPersistNewDefinitionsNextToExistingOnes()
    {
        var application = await _database.Applications.CreateAsync("partial_app", "部分导入应用", null, null);
        var existingDocument = TestDefinitionFactory.CreateDocument("partial_app", "existing_entity");
        await _database.Definitions.CreateAsync(
            existingDocument,
            TestDefinitionFactory.Hash(existingDocument),
            null);

        var packageApplication = TestDefinitionFactory.NewApplication("partial_app", "部分导入应用");
        var newDocument = TestDefinitionFactory.CreateDocument("partial_app", "new_entity");
        var conflictingDocument = TestDefinitionFactory.CreateDocument("partial_app", "existing_entity");
        var items = new List<(DefinitionDocument, string)>
        {
            (newDocument, TestDefinitionFactory.Hash(newDocument)),
            (conflictingDocument, TestDefinitionFactory.Hash(conflictingDocument))
        };

        var exception = await Assert.ThrowsAsync<DefinitionDomainException>(
            () => _database.Definitions.ImportPackageAtomicAsync(packageApplication, items, null));

        Assert.Equal(DiagnosticCode.DefinitionAlreadyExists, exception.Code);

        var listed = await _database.Definitions.ListAsync("partial_app");
        Assert.Single(listed);
        Assert.Equal("existing_entity", listed[0].DefinitionId);
        Assert.Equal(application.Id, listed[0].ApplicationDbId);
    }

    [PostgresFact]
    public async Task ImportPackageAtomicAsync_ApplicationContextMismatchRollsBack()
    {
        var application = TestDefinitionFactory.NewApplication("context_app", "上下文校验应用");
        var valid = TestDefinitionFactory.CreateDocument("context_app", "valid_entity");
        var mismatched = TestDefinitionFactory.CreateDocument("other_app", "mismatched_entity");
        var items = new List<(DefinitionDocument, string)>
        {
            (valid, TestDefinitionFactory.Hash(valid)),
            (mismatched, TestDefinitionFactory.Hash(mismatched))
        };

        var exception = await Assert.ThrowsAsync<DefinitionDomainException>(
            () => _database.Definitions.ImportPackageAtomicAsync(application, items, null));

        Assert.Equal(DiagnosticCode.ApplicationContextMismatch, exception.Code);
        Assert.Equal(422, exception.HttpStatusCode);

        Assert.Null(await _database.Applications.GetByCodeAsync("context_app"));
        Assert.Empty(await _database.Definitions.ListAsync("context_app"));
    }
}
