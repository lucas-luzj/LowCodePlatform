using LowCodePlatform.Definition.Contracts;
using Npgsql;
using Xunit;

namespace LowCodePlatform.Definition.IntegrationTests.Repositories;

public sealed class DefinitionRepositoryTests : IAsyncLifetime
{
    private const string ApplicationCode = "sales_order_app";

    private readonly PostgresTestDatabase _database = new();

    public async Task InitializeAsync()
    {
        await _database.InitializeAsync(GetType());
        await _database.MigrationRunner.MigrateAsync();
        await _database.Applications.CreateAsync(ApplicationCode, "销售订单应用", null, null);
    }

    public Task DisposeAsync() => _database.DisposeAsync();

    [PostgresFact]
    public async Task CreateAsync_PersistsVersionOneDraftAndRoundTripsDocument()
    {
        var repository = _database.Definitions;
        var createdBy = Guid.NewGuid();
        var document = TestDefinitionFactory.CreateDocument(
            ApplicationCode,
            "sales_order",
            contentJson: """{"fields":[{"id":"order_no","type":"string"}]}""",
            name: "销售订单",
            description: "销售订单实体");
        var hash = TestDefinitionFactory.Hash(document);

        var created = await repository.CreateAsync(document, hash, createdBy);

        Assert.NotEqual(Guid.Empty, created.Id);
        Assert.Equal(ApplicationCode, created.ApplicationId);
        Assert.Equal("sales_order", created.DefinitionId);
        Assert.Equal(DefinitionContractConstants.TypeEntity, created.DefinitionType);
        Assert.Equal(1, created.Version);
        Assert.Null(created.BaseVersion);
        Assert.Equal(DefinitionLifecycleStatus.Draft, created.Status);
        Assert.Equal(hash, created.ContentHash);
        Assert.Equal("1.0.0", created.SchemaVersion);
        Assert.Equal(createdBy, created.CreatedBy);
        Assert.Null(created.ValidatedAt);
        Assert.Null(created.PublishedAt);
        Assert.Equal("销售订单", created.Document.Name);
        Assert.Equal("销售订单实体", created.Document.Description);
        Assert.Equal(1, created.Document.DefinitionVersion);
        Assert.Equal("order_no", created.Document.Content.GetProperty("fields")[0].GetProperty("id").GetString());

        var loaded = await repository.GetAsync(ApplicationCode, DefinitionContractConstants.TypeEntity, "sales_order");
        Assert.NotNull(loaded);
        Assert.Equal(created.Id, loaded!.Id);

        var definitionDbId = await GetDefinitionDbIdAsync("sales_order");
        var byDbId = await repository.GetByDbIdAsync(definitionDbId);
        Assert.NotNull(byDbId);
        Assert.Equal(created.Id, byDbId!.Id);
        Assert.Equal(created.ApplicationDbId, byDbId.ApplicationDbId);

        var list = await repository.ListAsync(ApplicationCode);
        Assert.Single(list);
        Assert.Equal(created.Id, list[0].Id);

        var versions = await repository.ListVersionsAsync(
            ApplicationCode,
            DefinitionContractConstants.TypeEntity,
            "sales_order");
        Assert.Single(versions);
        Assert.Equal(1, versions[0].Version);
    }

    [PostgresFact]
    public async Task CreateAsync_DuplicateDefinition_ThrowsDefinitionAlreadyExistsConflict()
    {
        var repository = _database.Definitions;
        var document = TestDefinitionFactory.CreateDocument(ApplicationCode, "duplicate_entity");
        await repository.CreateAsync(document, TestDefinitionFactory.Hash(document), null);

        var exception = await Assert.ThrowsAsync<DefinitionDomainException>(
            () => repository.CreateAsync(document, TestDefinitionFactory.Hash(document), null));

        Assert.Equal(DiagnosticCode.DefinitionAlreadyExists, exception.Code);
        Assert.Equal(409, exception.HttpStatusCode);
    }

    [PostgresFact]
    public async Task CreateAsync_UnknownApplication_ThrowsApplicationNotFound()
    {
        var repository = _database.Definitions;
        var document = TestDefinitionFactory.CreateDocument("unknown_app", "sales_order");

        var exception = await Assert.ThrowsAsync<DefinitionDomainException>(
            () => repository.CreateAsync(document, TestDefinitionFactory.Hash(document), null));

        Assert.Equal(DiagnosticCode.ApplicationNotFound, exception.Code);
        Assert.Equal(404, exception.HttpStatusCode);
    }

    [PostgresFact]
    public async Task CreateVersionAsync_IncrementsVersionAndKeepsHistory()
    {
        var repository = _database.Definitions;
        var v1Document = TestDefinitionFactory.CreateDocument(
            ApplicationCode,
            "sales_order",
            version: 1,
            contentJson: """{"fields":[{"id":"order_no","type":"string"}]}""");
        var v1 = await repository.CreateAsync(v1Document, TestDefinitionFactory.Hash(v1Document), null);

        var v2Document = TestDefinitionFactory.CreateDocument(
            ApplicationCode,
            "sales_order",
            version: 2,
            contentJson: """{"fields":[{"id":"order_no","type":"string"},{"id":"amount","type":"number"}]}""");
        var v2 = await repository.CreateVersionAsync(
            v2Document,
            expectedBaseVersion: 1,
            TestDefinitionFactory.Hash(v2Document),
            createdBy: null);

        Assert.Equal(2, v2.Version);
        Assert.Equal(1, v2.BaseVersion);
        Assert.Equal(DefinitionLifecycleStatus.Draft, v2.Status);
        Assert.Equal(2, v2.Document.DefinitionVersion);
        Assert.Equal(2, v2.Document.Content.GetProperty("fields").GetArrayLength());

        var current = await repository.GetAsync(ApplicationCode, DefinitionContractConstants.TypeEntity, "sales_order");
        Assert.NotNull(current);
        Assert.Equal(2, current!.Version);

        var firstVersion = await repository.GetAsync(
            ApplicationCode,
            DefinitionContractConstants.TypeEntity,
            "sales_order",
            version: 1);
        Assert.NotNull(firstVersion);
        Assert.Equal(v1.Id, firstVersion!.Id);
        Assert.Equal(1, firstVersion.Document.Content.GetProperty("fields").GetArrayLength());

        var history = await repository.ListVersionsAsync(
            ApplicationCode,
            DefinitionContractConstants.TypeEntity,
            "sales_order");
        Assert.Equal(new[] { 1, 2 }, history.Select(item => item.Version).ToArray());

        var list = await repository.ListAsync(ApplicationCode, DefinitionContractConstants.TypeEntity);
        Assert.Single(list);
        Assert.Equal(2, list[0].Version);
    }

    [PostgresFact]
    public async Task CreateVersionAsync_StaleBaseVersion_ThrowsVersionConflict()
    {
        var repository = _database.Definitions;
        var v1Document = TestDefinitionFactory.CreateDocument(ApplicationCode, "sales_order", version: 1);
        await repository.CreateAsync(v1Document, TestDefinitionFactory.Hash(v1Document), null);

        var v2Document = TestDefinitionFactory.CreateDocument(ApplicationCode, "sales_order", version: 2);
        await repository.CreateVersionAsync(v2Document, 1, TestDefinitionFactory.Hash(v2Document), null);

        var staleDocument = TestDefinitionFactory.CreateDocument(ApplicationCode, "sales_order", version: 2);
        var exception = await Assert.ThrowsAsync<DefinitionDomainException>(
            () => repository.CreateVersionAsync(staleDocument, 1, TestDefinitionFactory.Hash(staleDocument), null));

        Assert.Equal(DiagnosticCode.DefinitionVersionConflict, exception.Code);
        Assert.Equal(409, exception.HttpStatusCode);

        var history = await repository.ListVersionsAsync(
            ApplicationCode,
            DefinitionContractConstants.TypeEntity,
            "sales_order");
        Assert.Equal(2, history.Count);
    }

    [PostgresFact]
    public async Task CreateVersionAsync_ConcurrentRequests_OnlyOneSucceeds()
    {
        var repository = _database.Definitions;
        var v1Document = TestDefinitionFactory.CreateDocument(ApplicationCode, "sales_order", version: 1);
        await repository.CreateAsync(v1Document, TestDefinitionFactory.Hash(v1Document), null);

        var documentA = TestDefinitionFactory.CreateDocument(
            ApplicationCode,
            "sales_order",
            version: 2,
            contentJson: """{"fields":[{"id":"from_a","type":"string"}]}""");
        var documentB = TestDefinitionFactory.CreateDocument(
            ApplicationCode,
            "sales_order",
            version: 2,
            contentJson: """{"fields":[{"id":"from_b","type":"string"}]}""");

        var taskA = AttemptCreateVersionAsync(repository, documentA);
        var taskB = AttemptCreateVersionAsync(repository, documentB);
        var results = await Task.WhenAll(taskA, taskB);

        Assert.Equal(1, results.Count(result => result.Succeeded));
        Assert.Equal(1, results.Count(result => !result.Succeeded));

        var conflict = results.Single(result => !result.Succeeded).Exception;
        Assert.NotNull(conflict);
        Assert.Equal(DiagnosticCode.DefinitionVersionConflict, conflict!.Code);
        Assert.Equal(409, conflict.HttpStatusCode);

        var history = await repository.ListVersionsAsync(
            ApplicationCode,
            DefinitionContractConstants.TypeEntity,
            "sales_order");
        Assert.Equal(new[] { 1, 2 }, history.Select(item => item.Version).ToArray());
        Assert.Equal(1, history[1].BaseVersion);
    }

    [PostgresFact]
    public async Task GetAsync_MissingDefinition_ReturnsNull()
    {
        var repository = _database.Definitions;

        Assert.Null(await repository.GetAsync(ApplicationCode, DefinitionContractConstants.TypeEntity, "missing"));
        Assert.Null(await repository.GetByDbIdAsync(Guid.NewGuid()));
        Assert.Empty(await repository.ListAsync(ApplicationCode));
        Assert.Empty(await repository.ListVersionsAsync(
            ApplicationCode,
            DefinitionContractConstants.TypeEntity,
            "missing"));
    }

    private async Task<Guid> GetDefinitionDbIdAsync(string definitionCode)
    {
        await using var connection = await _database.OpenConnectionAsync();
        await using var command = new NpgsqlCommand(
            """
            SELECT d.id
            FROM definition.definition d
            JOIN definition.application a ON a.id = d.application_id
            WHERE a.application_code = @application_code
              AND d.definition_type = @definition_type
              AND d.definition_code = @definition_code
            """,
            connection);
        command.Parameters.AddWithValue("application_code", ApplicationCode);
        command.Parameters.AddWithValue("definition_type", DefinitionContractConstants.TypeEntity);
        command.Parameters.AddWithValue("definition_code", definitionCode);
        return (Guid)(await command.ExecuteScalarAsync())!;
    }

    private static async Task<(bool Succeeded, DefinitionDomainException? Exception)> AttemptCreateVersionAsync(
        LowCodePlatform.Definition.Application.Abstractions.IDefinitionRepository repository,
        DefinitionDocument document)
    {
        try
        {
            await repository.CreateVersionAsync(document, 1, TestDefinitionFactory.Hash(document), null);
            return (true, null);
        }
        catch (DefinitionDomainException exception)
        {
            return (false, exception);
        }
    }
}
