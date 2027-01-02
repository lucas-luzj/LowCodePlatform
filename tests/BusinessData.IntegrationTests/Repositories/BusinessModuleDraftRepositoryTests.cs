using System.Text.Json;
using LowCodePlatform.BusinessData.IntegrationTests.Support;
using LowCodePlatform.BusinessModule.Contracts;
using LowCodePlatform.BusinessModule.Infrastructure.Persistence;
using Xunit;

namespace LowCodePlatform.BusinessData.IntegrationTests.Repositories;

public sealed class BusinessModuleDraftRepositoryTests : IAsyncLifetime
{
    private readonly BusinessDataTestDatabase _database = new();

    public Task InitializeAsync() => _database.InitializeAsync(GetType());

    public Task DisposeAsync() => _database.DisposeAsync();

    [Fact]
    public async Task SaveDraft_RejectsRevisionValuesOutsideDatabaseIntegerRangeBeforeOpeningConnection()
    {
        var repository = new PostgresBusinessModuleDraftRepository("Host=127.0.0.1;Port=1;Database=unused;Username=unused;Password=unused");
        using var content = JsonDocument.Parse("""{"name":"Revision boundary"}""");

        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() =>
            repository.SaveDraftAsync(new BusinessModuleDraftWriteRequest(
                "sales", "order_center", 1, int.MaxValue, content.RootElement,
                BusinessModuleContentHasher.Compute(content.RootElement))));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() =>
            repository.SaveDraftAsync(new BusinessModuleDraftWriteRequest(
                "sales", "order_center", 1, -1, content.RootElement,
                BusinessModuleContentHasher.Compute(content.RootElement))));
    }

    [PostgresFact]
    public async Task SaveDraft_CreatesAndAdvancesRevision_AndRejectsStaleWriter()
    {
        var repository = new PostgresBusinessModuleDraftRepository(_database.ConnectionString);
        var applicationCode = "app_" + Guid.NewGuid().ToString("N");
        await _database.CreateApplicationAsync(applicationCode);
        const string moduleCode = "order_center";
        using var firstContent = JsonDocument.Parse("""{"name":"Order Center","fields":[]}""");
        using var secondContent = JsonDocument.Parse("""{"name":"Order Center v2","fields":[{"code":"order_no"}]}""");

        var created = await repository.SaveDraftAsync(new BusinessModuleDraftWriteRequest(
            applicationCode, moduleCode, 1, 0, firstContent.RootElement,
            BusinessModuleContentHasher.Compute(firstContent.RootElement)));

        Assert.Equal(1, created.DraftRevision);
        Assert.Equal("Draft", created.Status);
        Assert.Equal("Order Center", created.Content.GetProperty("name").GetString());

        var updated = await repository.SaveDraftAsync(new BusinessModuleDraftWriteRequest(
            applicationCode, moduleCode, 1, 1, secondContent.RootElement,
            BusinessModuleContentHasher.Compute(secondContent.RootElement)));

        Assert.Equal(2, updated.DraftRevision);
        Assert.Equal("Order Center v2", updated.Content.GetProperty("name").GetString());

        var stored = await repository.GetDraftAsync(applicationCode, moduleCode, 1);
        Assert.NotNull(stored);
        Assert.Equal(2, stored.DraftRevision);
        Assert.Equal(BusinessModuleContentHasher.Compute(secondContent.RootElement), stored.ContentHash);

        await Assert.ThrowsAsync<BusinessModuleDraftConcurrencyException>(() =>
            repository.SaveDraftAsync(new BusinessModuleDraftWriteRequest(
                applicationCode, moduleCode, 1, 1, firstContent.RootElement,
                BusinessModuleContentHasher.Compute(firstContent.RootElement))));
    }

    [PostgresFact]
    public async Task SaveDraft_ConcurrentWritersWithSameExpectedRevision_OnlyOneSucceeds()
    {
        var repository = new PostgresBusinessModuleDraftRepository(_database.ConnectionString);
        var applicationCode = "app_" + Guid.NewGuid().ToString("N");
        await _database.CreateApplicationAsync(applicationCode);
        using var initial = JsonDocument.Parse("""{"name":"Initial"}""");
        using var left = JsonDocument.Parse("""{"name":"Left"}""");
        using var right = JsonDocument.Parse("""{"name":"Right"}""");

        await repository.SaveDraftAsync(new BusinessModuleDraftWriteRequest(
            applicationCode, "concurrent_module", 1, 0, initial.RootElement,
            BusinessModuleContentHasher.Compute(initial.RootElement)));

        var writes = await Task.WhenAll(
            TrySaveAsync(repository, applicationCode, left.RootElement),
            TrySaveAsync(repository, applicationCode, right.RootElement));

        Assert.Equal(1, writes.Count(static result => result));
        var stored = await repository.GetDraftAsync(applicationCode, "concurrent_module", 1);
        Assert.NotNull(stored);
        Assert.Equal(2, stored.DraftRevision);
    }

    [PostgresFact]
    public async Task SaveDraft_ConcurrentInitialCreation_OnlyOneWriterCreatesTheModule()
    {
        var repository = new PostgresBusinessModuleDraftRepository(_database.ConnectionString);
        var applicationCode = "app_" + Guid.NewGuid().ToString("N");
        await _database.CreateApplicationAsync(applicationCode);
        using var left = JsonDocument.Parse("""{"name":"Left"}""");
        using var right = JsonDocument.Parse("""{"name":"Right"}""");

        var writes = await Task.WhenAll(
            TryCreateAsync(repository, applicationCode, left.RootElement),
            TryCreateAsync(repository, applicationCode, right.RootElement));

        Assert.Equal(1, writes.Count(static result => result));
        var stored = await repository.GetDraftAsync(applicationCode, "initial_race", 1);
        Assert.NotNull(stored);
        Assert.Equal(1, stored.DraftRevision);
    }

    [PostgresFact]
    public async Task Migration_IsIdempotentAndPublishedRowsAreImmutable()
    {
        var runner = new LowCodePlatform.BusinessModule.Infrastructure.Migrations.BusinessModuleMigrationRunner(
            _database.ConnectionString);
        await runner.MigrateAsync();
        await runner.MigrateAsync();

        await using var connection = await _database.OpenConnectionAsync();
        await using var command = new Npgsql.NpgsqlCommand(
            """
            SELECT COUNT(*)
            FROM pg_trigger
            WHERE tgname = 'trg_business_module_version_immutable'
              AND NOT tgisinternal
            """, connection);
        Assert.Equal(1L, Convert.ToInt64(await command.ExecuteScalarAsync()));

        var repository = new PostgresBusinessModuleDraftRepository(_database.ConnectionString);
        var applicationCode = "app_" + Guid.NewGuid().ToString("N");
        await _database.CreateApplicationAsync(applicationCode);
        using var content = JsonDocument.Parse("""{"name":"Immutable"}""");
        var draft = await repository.SaveDraftAsync(new BusinessModuleDraftWriteRequest(
            applicationCode, "immutable_module", 1, 0, content.RootElement,
            BusinessModuleContentHasher.Compute(content.RootElement)));

        await using (var publish = new Npgsql.NpgsqlCommand(
            """
            UPDATE business_module.module_version
            SET status = 'Published',
                publication_id = @publication_id,
                published_at = now(),
                artifact_hash = @artifact_hash
            WHERE id = @id
            """, connection))
        {
            publish.Parameters.AddWithValue("publication_id", Guid.NewGuid());
            publish.Parameters.AddWithValue("artifact_hash", "sha256:" + new string('e', 64));
            publish.Parameters.AddWithValue("id", draft.Id);
            await publish.ExecuteNonQueryAsync();
        }

        Assert.Null(await repository.GetDraftAsync(applicationCode, "immutable_module", 1));

        await using var mutate = new Npgsql.NpgsqlCommand(
            "UPDATE business_module.module_version SET content_hash = @hash WHERE id = @id", connection);
        mutate.Parameters.AddWithValue("hash", "sha256:" + new string('f', 64));
        mutate.Parameters.AddWithValue("id", draft.Id);
        await Assert.ThrowsAsync<Npgsql.PostgresException>(() => mutate.ExecuteNonQueryAsync());
    }

    [PostgresFact]
    public async Task PublicationSnapshot_IsImmutableAndActivationPointerUsesOptimisticRevision()
    {
        var applicationCode = "app_" + Guid.NewGuid().ToString("N");
        await _database.CreateApplicationAsync(applicationCode);
        var draftRepository = new PostgresBusinessModuleDraftRepository(_database.ConnectionString);
        var publicationRepository = new PostgresBusinessModulePublicationRepository(_database.ConnectionString);
        using var content = JsonDocument.Parse("""{"name":"Published order module","module_code":"publish_test"}""");
        var contentHash = BusinessModuleContentHasher.Compute(content.RootElement);
        var draft = await draftRepository.SaveDraftAsync(new BusinessModuleDraftWriteRequest(
            applicationCode, "publish_test", 1, 0, content.RootElement, contentHash));

        await using (var readyConnection = await _database.OpenConnectionAsync())
        await using (var ready = new Npgsql.NpgsqlCommand(
            """
            UPDATE business_module.module_version
            SET status = 'Ready'
            WHERE id = @id AND status = 'Draft'
            """,
            readyConnection))
        {
            ready.Parameters.AddWithValue("id", draft.Id);
            Assert.Equal(1, await ready.ExecuteNonQueryAsync());
        }

        var publicationId = Guid.NewGuid();
        var snapshotJson = $"{{\"schema_version\":\"1.1.0\",\"application_code\":\"{applicationCode}\",\"module_code\":\"publish_test\",\"module_version\":1,\"content_hash\":\"{contentHash}\",\"version_reference\":[]}}";
        using var snapshot = JsonDocument.Parse(snapshotJson);
        const string artifactHash = "sha256:2222222222222222222222222222222222222222222222222222222222222222";
        var published = await publicationRepository.PublishAsync(new BusinessModulePublicationWriteRequest(
            publicationId,
            applicationCode,
            "publish_test",
            1,
            1,
            "1.1.0",
            "1.1.0",
            contentHash,
            artifactHash,
            snapshot.RootElement,
            null));

        Assert.Equal(publicationId, published.PublicationId);
        Assert.Equal(contentHash, published.ContentHash);
        Assert.Equal(artifactHash, published.ArtifactHash);
        Assert.NotNull(await publicationRepository.GetPublicationAsync(publicationId));

        var activated = await publicationRepository.ActivateAsync(
            applicationCode, "publish_test", publicationId, 0, null);
        Assert.Equal(1, activated.ActivationRevision);
        Assert.Equal(publicationId, activated.PublicationId);

        var moved = await publicationRepository.ActivateAsync(
            applicationCode, "publish_test", publicationId, 1, null);
        Assert.Equal(2, moved.ActivationRevision);

        var current = await publicationRepository.GetActivationAsync(applicationCode, "publish_test");
        Assert.NotNull(current);
        Assert.Equal(2, current.ActivationRevision);
        Assert.Equal(publicationId, current.PublicationId);

        var resolved = await publicationRepository.ResolveActivePublicationAsync(applicationCode, "publish_test");
        Assert.NotNull(resolved);
        Assert.Equal(publicationId, resolved.Publication.PublicationId);
        Assert.Equal(2, resolved.Activation.ActivationRevision);

        await Assert.ThrowsAsync<BusinessModuleActivationConcurrencyException>(() =>
            publicationRepository.ActivateAsync(applicationCode, "publish_test", publicationId, 1, null));

        await using var connection = await _database.OpenConnectionAsync();
        await using (var deletePointer = new Npgsql.NpgsqlCommand(
            """
            DELETE FROM business_module.activation_pointer
            WHERE module_id = (
                SELECT id FROM business_module.module
                WHERE application_code = @application_code AND module_code = 'publish_test'
            )
            """,
            connection))
        {
            deletePointer.Parameters.AddWithValue("application_code", applicationCode);
            var pointerException = await Assert.ThrowsAsync<Npgsql.PostgresException>(() => deletePointer.ExecuteNonQueryAsync());
            Assert.Equal("23000", pointerException.SqlState);
        }
        await using var mutateSnapshot = new Npgsql.NpgsqlCommand(
            "UPDATE business_module.publication_snapshot SET compiler_version = 'tampered' WHERE publication_id = @id",
            connection);
        mutateSnapshot.Parameters.AddWithValue("id", publicationId);
        var immutable = await Assert.ThrowsAsync<Npgsql.PostgresException>(() => mutateSnapshot.ExecuteNonQueryAsync());
        Assert.Equal("23000", immutable.SqlState);
    }

    [PostgresFact]
    public async Task SaveDraft_RejectsApplicationCodeWithoutPersistedApplication()
    {
        var repository = new PostgresBusinessModuleDraftRepository(_database.ConnectionString);
        using var content = JsonDocument.Parse("""{"name":"Orphan"}""");

        var exception = await Assert.ThrowsAsync<Npgsql.PostgresException>(() =>
            repository.SaveDraftAsync(new BusinessModuleDraftWriteRequest(
                "missing_" + Guid.NewGuid().ToString("N"),
                "orphan_module",
                1,
                0,
                content.RootElement,
                BusinessModuleContentHasher.Compute(content.RootElement))));

        Assert.Equal("23503", exception.SqlState);
    }

    [PostgresFact]
    public async Task Migration_RejectsCurrentVersionPointerDriftAndDeletingCurrentVersion()
    {
        var applicationCode = "app_" + Guid.NewGuid().ToString("N");
        await _database.CreateApplicationAsync(applicationCode);
        var repository = new PostgresBusinessModuleDraftRepository(_database.ConnectionString);
        using var content = JsonDocument.Parse("""{"name":"Pointer protected"}""");
        var draft = await repository.SaveDraftAsync(new BusinessModuleDraftWriteRequest(
            applicationCode,
            "pointer_module",
            1,
            0,
            content.RootElement,
            BusinessModuleContentHasher.Compute(content.RootElement)));

        await using var connection = await _database.OpenConnectionAsync();
        await using var drift = new Npgsql.NpgsqlCommand(
            """
            UPDATE business_module.module
            SET current_version = 2
            WHERE application_code = @application_code AND module_code = 'pointer_module'
            """,
            connection);
        drift.Parameters.AddWithValue("application_code", applicationCode);
        var driftException = await Assert.ThrowsAsync<Npgsql.PostgresException>(() => drift.ExecuteNonQueryAsync());
        Assert.Equal("23000", driftException.SqlState);

        await using var delete = new Npgsql.NpgsqlCommand(
            "DELETE FROM business_module.module_version WHERE id = @id",
            connection);
        delete.Parameters.AddWithValue("id", draft.Id);
        var deleteException = await Assert.ThrowsAsync<Npgsql.PostgresException>(() => delete.ExecuteNonQueryAsync());
        Assert.Equal("23000", deleteException.SqlState);
    }

    private static async Task<bool> TryCreateAsync(
        PostgresBusinessModuleDraftRepository repository,
        string applicationCode,
        JsonElement content)
    {
        try
        {
            await repository.SaveDraftAsync(new BusinessModuleDraftWriteRequest(
                applicationCode, "initial_race", 1, 0, content,
                BusinessModuleContentHasher.Compute(content)));
            return true;
        }
        catch (BusinessModuleDraftConcurrencyException)
        {
            return false;
        }
    }

    private static async Task<bool> TrySaveAsync(
        PostgresBusinessModuleDraftRepository repository,
        string applicationCode,
        JsonElement content,
        char hashCharacter)
    {
        try
        {
            await repository.SaveDraftAsync(new BusinessModuleDraftWriteRequest(
                applicationCode, "concurrent_module", 1, 1, content,
                "sha256:" + new string(hashCharacter, 64)));
            return true;
        }
        catch (BusinessModuleDraftConcurrencyException)
        {
            return false;
        }
    }
}
