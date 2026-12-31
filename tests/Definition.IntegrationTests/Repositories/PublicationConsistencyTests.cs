using LowCodePlatform.Definition.Contracts;
using Npgsql;
using Xunit;

namespace LowCodePlatform.Definition.IntegrationTests.Repositories;

/// <summary>
/// PCR-003 publication consistency coverage against a real PostgreSQL database:
/// latest-published resolution (ignoring drafts), explicit published-version reads,
/// concurrent same-version publish, published immutability and atomic import recovery.
/// </summary>
public sealed class PublicationConsistencyTests : IAsyncLifetime
{
    private const string ApplicationCode = "publication_app";

    private readonly PostgresTestDatabase _database = new();

    public async Task InitializeAsync()
    {
        await _database.InitializeAsync(GetType());
        await _database.MigrationRunner.MigrateAsync();
        await _database.Applications.CreateAsync(ApplicationCode, "发布一致性测试应用", null, null);
    }

    public Task DisposeAsync() => _database.DisposeAsync();

    [PostgresFact]
    public async Task GetLatestPublishedAsync_IgnoresNewerDraft_WhileManagementGetUsesCurrentVersion()
    {
        var repository = _database.Definitions;
        var v1 = await CreateAndPublishAsync(repository, "order_entity", version: 1, fieldsJson: """[{"field_id":"order_no","type":"string","required":true}]""");
        var v2Document = TestDefinitionFactory.CreateDocument(
            ApplicationCode,
            "order_entity",
            version: 2,
            contentJson: """{"fields":[{"field_id":"order_no","type":"string","required":true},{"field_id":"note","type":"string"}]}""");
        var v2 = await repository.CreateVersionAsync(v2Document, expectedBaseVersion: 1, TestDefinitionFactory.Hash(v2Document), null);

        var latestPublished = await repository.GetLatestPublishedAsync(
            ApplicationCode,
            DefinitionContractConstants.TypeEntity,
            "order_entity");
        Assert.NotNull(latestPublished);
        Assert.Equal(1, latestPublished!.Version);
        Assert.Equal(v1.Id, latestPublished.Id);
        Assert.Equal(DefinitionLifecycleStatus.Published, latestPublished.Status);

        var publishedV1 = await repository.GetPublishedAsync(
            ApplicationCode,
            DefinitionContractConstants.TypeEntity,
            "order_entity",
            1);
        Assert.NotNull(publishedV1);
        Assert.Equal(v1.Id, publishedV1!.Id);

        var publishedV2 = await repository.GetPublishedAsync(
            ApplicationCode,
            DefinitionContractConstants.TypeEntity,
            "order_entity",
            2);
        Assert.Null(publishedV2);

        // Management semantics are intentionally unchanged: GetAsync(version: null) follows current_version.
        var current = await repository.GetAsync(ApplicationCode, DefinitionContractConstants.TypeEntity, "order_entity");
        Assert.NotNull(current);
        Assert.Equal(2, current!.Version);
        Assert.Equal(v2.Id, current.Id);
        Assert.Equal(DefinitionLifecycleStatus.Draft, current.Status);
    }

    [PostgresFact]
    public async Task ListLatestPublishedAsync_IgnoresDraftCurrentVersion()
    {
        var repository = _database.Definitions;
        await CreateAndPublishAsync(repository, "customer_entity", version: 1, fieldsJson: """[{"field_id":"name","type":"string","required":true}]""");
        var draftDocument = TestDefinitionFactory.CreateDocument(
            ApplicationCode,
            "customer_entity",
            version: 2,
            contentJson: """{"fields":[{"field_id":"name","type":"string","required":true},{"field_id":"note","type":"string"}]}""");
        await repository.CreateVersionAsync(draftDocument, 1, TestDefinitionFactory.Hash(draftDocument), null);
        await CreateAndPublishAsync(repository, "product_entity", version: 1, fieldsJson: """[{"field_id":"title","type":"string","required":true}]""");

        var latestPublished = await repository.ListLatestPublishedAsync(
            ApplicationCode,
            DefinitionContractConstants.TypeEntity);

        Assert.Equal(2, latestPublished.Count);
        Assert.All(latestPublished, record =>
        {
            Assert.Equal(DefinitionLifecycleStatus.Published, record.Status);
            Assert.Equal(1, record.Version);
        });
        Assert.Equal(
            new[] { "customer_entity", "product_entity" },
            latestPublished.Select(record => record.DefinitionId).ToArray());

        // Management list still reports current_version (v2 draft) for customer_entity.
        var managementList = await repository.ListAsync(ApplicationCode, DefinitionContractConstants.TypeEntity);
        Assert.Equal(2, managementList.Single(record => record.DefinitionId == "customer_entity").Version);
    }

    [PostgresFact]
    public async Task ConcurrentPublish_SameVersion_OnlyOneSucceeds()
    {
        var repository = _database.Definitions;
        var document = TestDefinitionFactory.CreateDocument(ApplicationCode, "concurrent_entity", version: 1);
        var created = await repository.CreateAsync(document, TestDefinitionFactory.Hash(document), null);

        var results = await Task.WhenAll(
            AttemptPublishAsync(repository, "concurrent_entity", created.Version),
            AttemptPublishAsync(repository, "concurrent_entity", created.Version));

        Assert.Equal(1, results.Count(result => result.Succeeded));
        Assert.Equal(1, results.Count(result => !result.Succeeded));
        var conflict = results.Single(result => !result.Succeeded).Exception;
        Assert.NotNull(conflict);
        Assert.Equal(DiagnosticCode.DefinitionVersionImmutable, conflict!.Code);
        Assert.Equal(409, conflict.HttpStatusCode);

        var published = await repository.GetPublishedAsync(
            ApplicationCode,
            DefinitionContractConstants.TypeEntity,
            "concurrent_entity",
            created.Version);
        Assert.NotNull(published);
        Assert.Equal(DefinitionLifecycleStatus.Published, published!.Status);
        Assert.NotNull(published.PublishedAt);

        var versions = await repository.ListVersionsAsync(
            ApplicationCode,
            DefinitionContractConstants.TypeEntity,
            "concurrent_entity");
        Assert.Single(versions);
        Assert.Equal(DefinitionLifecycleStatus.Published, versions[0].Status);
    }

    [PostgresFact]
    public async Task PublishedVersion_IsImmutable_AndCannotBeRepublishedOrReverted()
    {
        var repository = _database.Definitions;
        var published = await CreateAndPublishAsync(
            repository,
            "immutable_entity",
            version: 1,
            fieldsJson: """[{"field_id":"name","type":"string","required":true}]""");
        Assert.NotNull(published.PublishedAt);

        var republish = await Assert.ThrowsAsync<DefinitionDomainException>(() =>
            repository.UpdateStatusAsync(
                ApplicationCode,
                DefinitionContractConstants.TypeEntity,
                "immutable_entity",
                published.Version,
                DefinitionLifecycleStatus.Published));
        Assert.Equal(DiagnosticCode.DefinitionVersionImmutable, republish.Code);
        Assert.Equal(409, republish.HttpStatusCode);

        var revert = await Assert.ThrowsAsync<DefinitionDomainException>(() =>
            repository.UpdateStatusAsync(
                ApplicationCode,
                DefinitionContractConstants.TypeEntity,
                "immutable_entity",
                published.Version,
                DefinitionLifecycleStatus.Validated));
        Assert.Equal(DiagnosticCode.DefinitionVersionImmutable, revert.Code);
        Assert.Equal(409, revert.HttpStatusCode);

        await using (var connection = await _database.OpenConnectionAsync())
        {
            await using var tamper = new NpgsqlCommand(
                """
                UPDATE definition.definition_version
                SET content_hash = @tampered_hash
                WHERE id = @version_id
                """,
                connection);
            tamper.Parameters.AddWithValue("tampered_hash", "sha256:" + new string('f', 64));
            tamper.Parameters.AddWithValue("version_id", published.Id);
            var exception = await Assert.ThrowsAsync<PostgresException>(() => tamper.ExecuteNonQueryAsync());
            Assert.StartsWith("23", exception.SqlState, StringComparison.Ordinal);
        }

        var reloaded = await repository.GetPublishedAsync(
            ApplicationCode,
            DefinitionContractConstants.TypeEntity,
            "immutable_entity",
            published.Version);
        Assert.NotNull(reloaded);
        Assert.Equal(published.ContentHash, reloaded!.ContentHash);
        Assert.Equal(published.PublishedAt, reloaded.PublishedAt);
        Assert.Equal(DefinitionLifecycleStatus.Published, reloaded.Status);
    }

    [PostgresFact]
    public async Task ImportPackageAtomicAsync_FailureLeavesNoPartialState_AndRetrySucceeds()
    {
        var repository = _database.Definitions;
        var application = TestDefinitionFactory.NewApplication("retry_package_app", "重试导入应用");
        var first = TestDefinitionFactory.CreateDocument("retry_package_app", "entity_first");
        var duplicate = TestDefinitionFactory.CreateDocument("retry_package_app", "entity_first");
        var failingItems = new List<(DefinitionDocument, string)>
        {
            (first, TestDefinitionFactory.Hash(first)),
            (duplicate, TestDefinitionFactory.Hash(duplicate))
        };

        var exception = await Assert.ThrowsAsync<DefinitionDomainException>(() =>
            repository.ImportPackageAtomicAsync(application, failingItems, null));
        Assert.Equal(DiagnosticCode.DefinitionAlreadyExists, exception.Code);
        Assert.Null(await _database.Applications.GetByCodeAsync("retry_package_app"));
        Assert.Empty(await repository.ListAsync("retry_package_app"));

        var validFirst = TestDefinitionFactory.CreateDocument("retry_package_app", "entity_first");
        var validSecond = TestDefinitionFactory.CreateDocument("retry_package_app", "entity_second");
        var retryItems = new List<(DefinitionDocument, string)>
        {
            (validFirst, TestDefinitionFactory.Hash(validFirst)),
            (validSecond, TestDefinitionFactory.Hash(validSecond))
        };

        var imported = await repository.ImportPackageAtomicAsync(application, retryItems, null);

        Assert.Equal(2, imported.Count);
        Assert.NotNull(await _database.Applications.GetByCodeAsync("retry_package_app"));
        Assert.Equal(2, (await repository.ListAsync("retry_package_app")).Count);
        Assert.All(imported, record => Assert.Equal(1, record.Version));
    }

    private static async Task<StoredDefinitionRecord> CreateAndPublishAsync(
        LowCodePlatform.Definition.Application.Abstractions.IDefinitionRepository repository,
        string definitionId,
        int version,
        string fieldsJson)
    {
        var document = TestDefinitionFactory.CreateDocument(
            ApplicationCode,
            definitionId,
            version: version,
            contentJson: $$"""{"fields":{{fieldsJson}}}""");
        var created = await repository.CreateAsync(document, TestDefinitionFactory.Hash(document), null);
        return await repository.UpdateStatusAsync(
            ApplicationCode,
            DefinitionContractConstants.TypeEntity,
            definitionId,
            created.Version,
            DefinitionLifecycleStatus.Published);
    }

    private static async Task<(bool Succeeded, DefinitionDomainException? Exception)> AttemptPublishAsync(
        LowCodePlatform.Definition.Application.Abstractions.IDefinitionRepository repository,
        string definitionId,
        int version)
    {
        try
        {
            await repository.UpdateStatusAsync(
                ApplicationCode,
                DefinitionContractConstants.TypeEntity,
                definitionId,
                version,
                DefinitionLifecycleStatus.Published);
            return (true, null);
        }
        catch (DefinitionDomainException exception)
        {
            return (false, exception);
        }
    }
}
