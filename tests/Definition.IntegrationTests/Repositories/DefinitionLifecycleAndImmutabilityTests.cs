using LowCodePlatform.Definition.Contracts;
using Npgsql;
using Xunit;

namespace LowCodePlatform.Definition.IntegrationTests.Repositories;

public sealed class DefinitionLifecycleAndImmutabilityTests : IAsyncLifetime
{
    private const string ApplicationCode = "lifecycle_app";

    private readonly PostgresTestDatabase _database = new();

    public async Task InitializeAsync()
    {
        await _database.InitializeAsync();
        await _database.MigrationRunner.MigrateAsync();
        await _database.Applications.CreateAsync(ApplicationCode, "生命周期测试应用", null, null);
    }

    public Task DisposeAsync() => _database.DisposeAsync();

    [PostgresFact]
    public async Task UpdateStatusAsync_FollowsDraftValidatedPublishedDeprecatedFlow()
    {
        var repository = _database.Definitions;
        var created = await CreateDefinitionAsync("order_entity");

        var validated = await repository.UpdateStatusAsync(
            ApplicationCode,
            DefinitionContractConstants.TypeEntity,
            "order_entity",
            created.Version,
            DefinitionLifecycleStatus.Validated);

        Assert.Equal(DefinitionLifecycleStatus.Validated, validated.Status);
        Assert.NotNull(validated.ValidatedAt);
        Assert.Null(validated.PublishedAt);

        var published = await repository.UpdateStatusAsync(
            ApplicationCode,
            DefinitionContractConstants.TypeEntity,
            "order_entity",
            created.Version,
            DefinitionLifecycleStatus.Published);

        Assert.Equal(DefinitionLifecycleStatus.Published, published.Status);
        Assert.NotNull(published.ValidatedAt);
        Assert.NotNull(published.PublishedAt);

        var deprecated = await repository.UpdateStatusAsync(
            ApplicationCode,
            DefinitionContractConstants.TypeEntity,
            "order_entity",
            created.Version,
            DefinitionLifecycleStatus.Deprecated);

        Assert.Equal(DefinitionLifecycleStatus.Deprecated, deprecated.Status);
        Assert.NotNull(deprecated.PublishedAt);
    }

    [PostgresFact]
    public async Task UpdateStatusAsync_AllowsDraftDirectlyToPublished()
    {
        var repository = _database.Definitions;
        await CreateDefinitionAsync("direct_publish");

        var published = await repository.UpdateStatusAsync(
            ApplicationCode,
            DefinitionContractConstants.TypeEntity,
            "direct_publish",
            1,
            DefinitionLifecycleStatus.Published);

        Assert.Equal(DefinitionLifecycleStatus.Published, published.Status);
        Assert.NotNull(published.PublishedAt);
    }

    [PostgresTheory]
    [InlineData(DefinitionLifecycleStatus.Draft, DefinitionLifecycleStatus.Deprecated)]
    [InlineData(DefinitionLifecycleStatus.Validated, DefinitionLifecycleStatus.Draft)]
    [InlineData(DefinitionLifecycleStatus.Published, DefinitionLifecycleStatus.Draft)]
    [InlineData(DefinitionLifecycleStatus.Published, DefinitionLifecycleStatus.Validated)]
    public async Task UpdateStatusAsync_InvalidTransition_ThrowsVersionImmutableConflict(
        string startingStatus,
        string targetStatus)
    {
        var repository = _database.Definitions;
        var created = await CreateDefinitionAsync("invalid_transition");
        await TransitionToAsync(repository, "invalid_transition", created.Version, startingStatus);

        var exception = await Assert.ThrowsAsync<DefinitionDomainException>(
            () => repository.UpdateStatusAsync(
                ApplicationCode,
                DefinitionContractConstants.TypeEntity,
                "invalid_transition",
                created.Version,
                targetStatus));

        Assert.Equal(DiagnosticCode.DefinitionVersionImmutable, exception.Code);
        Assert.Equal(409, exception.HttpStatusCode);

        var current = await repository.GetAsync(
            ApplicationCode,
            DefinitionContractConstants.TypeEntity,
            "invalid_transition",
            version: created.Version);
        Assert.NotNull(current);
        Assert.Equal(startingStatus, current!.Status);
    }

    [PostgresFact]
    public async Task UpdateStatusAsync_DeprecatedVersion_CannotTransitionAgain()
    {
        var repository = _database.Definitions;
        var created = await CreateDefinitionAsync("deprecated_entity");
        await repository.UpdateStatusAsync(
            ApplicationCode,
            DefinitionContractConstants.TypeEntity,
            "deprecated_entity",
            created.Version,
            DefinitionLifecycleStatus.Published);
        await repository.UpdateStatusAsync(
            ApplicationCode,
            DefinitionContractConstants.TypeEntity,
            "deprecated_entity",
            created.Version,
            DefinitionLifecycleStatus.Deprecated);

        foreach (var target in new[]
                 {
                     DefinitionLifecycleStatus.Draft,
                     DefinitionLifecycleStatus.Validated,
                     DefinitionLifecycleStatus.Published,
                     DefinitionLifecycleStatus.Deprecated
                 })
        {
            var exception = await Assert.ThrowsAsync<DefinitionDomainException>(
                () => repository.UpdateStatusAsync(
                    ApplicationCode,
                    DefinitionContractConstants.TypeEntity,
                    "deprecated_entity",
                    created.Version,
                    target));
            Assert.Equal(DiagnosticCode.DefinitionVersionImmutable, exception.Code);
            Assert.Equal(409, exception.HttpStatusCode);
        }
    }

    [PostgresFact]
    public async Task UpdateStatusAsync_UnknownVersion_ThrowsDefinitionNotFound()
    {
        var repository = _database.Definitions;
        await CreateDefinitionAsync("missing_version_entity");

        var exception = await Assert.ThrowsAsync<DefinitionDomainException>(
            () => repository.UpdateStatusAsync(
                ApplicationCode,
                DefinitionContractConstants.TypeEntity,
                "missing_version_entity",
                99,
                DefinitionLifecycleStatus.Published));

        Assert.Equal(DiagnosticCode.DefinitionNotFound, exception.Code);
        Assert.Equal(404, exception.HttpStatusCode);
    }

    [PostgresFact]
    public async Task PublishedVersion_CannotBeUpdatedOrDeletedEvenByRawSql()
    {
        var repository = _database.Definitions;
        var created = await CreateDefinitionAsync("immutable_published");
        await repository.UpdateStatusAsync(
            ApplicationCode,
            DefinitionContractConstants.TypeEntity,
            "immutable_published",
            created.Version,
            DefinitionLifecycleStatus.Published);

        await using var connection = await _database.OpenConnectionAsync();

        await using (var updateCommand = new NpgsqlCommand(
            """
            UPDATE definition.definition_version
            SET content = '{"fields":[{"id":"tampered"}]}'::jsonb,
                content_hash = 'sha256:0000000000000000000000000000000000000000000000000000000000000000'
            WHERE id = @version_id
            """,
            connection))
        {
            updateCommand.Parameters.AddWithValue("version_id", created.Id);
            var exception = await Assert.ThrowsAsync<PostgresException>(() => updateCommand.ExecuteNonQueryAsync());
            Assert.Equal("23000", exception.SqlState);
        }

        await using (var deleteCommand = new NpgsqlCommand(
            "DELETE FROM definition.definition_version WHERE id = @version_id",
            connection))
        {
            deleteCommand.Parameters.AddWithValue("version_id", created.Id);
            var exception = await Assert.ThrowsAsync<PostgresException>(() => deleteCommand.ExecuteNonQueryAsync());
            Assert.Equal("23000", exception.SqlState);
        }

        var reloaded = await repository.GetAsync(
            ApplicationCode,
            DefinitionContractConstants.TypeEntity,
            "immutable_published",
            version: created.Version);
        Assert.NotNull(reloaded);
        Assert.Equal(created.ContentHash, reloaded!.ContentHash);
        Assert.Equal(DefinitionLifecycleStatus.Published, reloaded.Status);
    }

    [PostgresFact]
    public async Task DeprecatedVersion_CannotBeUpdatedOrDeletedEvenByRawSql()
    {
        var repository = _database.Definitions;
        var created = await CreateDefinitionAsync("immutable_deprecated");
        await repository.UpdateStatusAsync(
            ApplicationCode,
            DefinitionContractConstants.TypeEntity,
            "immutable_deprecated",
            created.Version,
            DefinitionLifecycleStatus.Published);
        await repository.UpdateStatusAsync(
            ApplicationCode,
            DefinitionContractConstants.TypeEntity,
            "immutable_deprecated",
            created.Version,
            DefinitionLifecycleStatus.Deprecated);

        await using var connection = await _database.OpenConnectionAsync();

        await using (var updateCommand = new NpgsqlCommand(
            "UPDATE definition.definition_version SET status = 'published' WHERE id = @version_id",
            connection))
        {
            updateCommand.Parameters.AddWithValue("version_id", created.Id);
            var exception = await Assert.ThrowsAsync<PostgresException>(() => updateCommand.ExecuteNonQueryAsync());
            Assert.Equal("23000", exception.SqlState);
        }

        await using (var deleteCommand = new NpgsqlCommand(
            "DELETE FROM definition.definition_version WHERE id = @version_id",
            connection))
        {
            deleteCommand.Parameters.AddWithValue("version_id", created.Id);
            var exception = await Assert.ThrowsAsync<PostgresException>(() => deleteCommand.ExecuteNonQueryAsync());
            Assert.Equal("23000", exception.SqlState);
        }
    }

    [PostgresFact]
    public async Task DraftVersion_CannotTransitionToSameStatus()
    {
        var repository = _database.Definitions;
        await CreateDefinitionAsync("same_status_entity");

        var exception = await Assert.ThrowsAsync<DefinitionDomainException>(
            () => repository.UpdateStatusAsync(
                ApplicationCode,
                DefinitionContractConstants.TypeEntity,
                "same_status_entity",
                1,
                DefinitionLifecycleStatus.Draft));

        Assert.Equal(DiagnosticCode.DefinitionVersionImmutable, exception.Code);
        Assert.Equal(409, exception.HttpStatusCode);
    }

    private async Task<StoredDefinitionRecord> CreateDefinitionAsync(string definitionId)
    {
        var document = TestDefinitionFactory.CreateDocument(ApplicationCode, definitionId);
        return await _database.Definitions.CreateAsync(document, TestDefinitionFactory.Hash(document), null);
    }

    private static async Task TransitionToAsync(
        LowCodePlatform.Definition.Application.Abstractions.IDefinitionRepository repository,
        string definitionId,
        int version,
        string targetStatus)
    {
        if (targetStatus == DefinitionLifecycleStatus.Draft)
        {
            return;
        }

        if (targetStatus is DefinitionLifecycleStatus.Validated or DefinitionLifecycleStatus.Published)
        {
            await repository.UpdateStatusAsync(
                ApplicationCode,
                DefinitionContractConstants.TypeEntity,
                definitionId,
                version,
                DefinitionLifecycleStatus.Validated);
        }

        if (targetStatus == DefinitionLifecycleStatus.Published)
        {
            await repository.UpdateStatusAsync(
                ApplicationCode,
                DefinitionContractConstants.TypeEntity,
                definitionId,
                version,
                DefinitionLifecycleStatus.Published);
        }

        if (targetStatus == DefinitionLifecycleStatus.Deprecated)
        {
            await repository.UpdateStatusAsync(
                ApplicationCode,
                DefinitionContractConstants.TypeEntity,
                definitionId,
                version,
                DefinitionLifecycleStatus.Deprecated);
        }
    }
}
