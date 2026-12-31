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
        await _database.InitializeAsync(GetType());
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

    [PostgresFact]
    public async Task PublishedVersion_MetadataColumnsCannotBeModifiedEvenByRawSql()
    {
        var repository = _database.Definitions;
        var created = await CreateDefinitionAsync("immutable_metadata");
        var published = await repository.UpdateStatusAsync(
            ApplicationCode,
            DefinitionContractConstants.TypeEntity,
            "immutable_metadata",
            created.Version,
            DefinitionLifecycleStatus.Published);

        await using var connection = await _database.OpenConnectionAsync();

        string[] tamperingUpdates =
        [
            "UPDATE definition.definition_version SET created_at = created_at + interval '1 day' WHERE id = @version_id",
            "UPDATE definition.definition_version SET created_by = gen_random_uuid() WHERE id = @version_id",
            "UPDATE definition.definition_version SET validated_at = now() WHERE id = @version_id",
            "UPDATE definition.definition_version SET published_at = published_at + interval '1 day' WHERE id = @version_id",
            "UPDATE definition.definition_version SET schema_version = '9.9.9' WHERE id = @version_id",
            "UPDATE definition.definition_version SET version = 99 WHERE id = @version_id",
            "UPDATE definition.definition_version SET base_version = 1 WHERE id = @version_id",
            "UPDATE definition.definition_version SET status = 'published' WHERE id = @version_id",
            "UPDATE definition.definition_version SET status = 'deprecated', published_at = published_at + interval '1 day' WHERE id = @version_id"
        ];

        foreach (var sql in tamperingUpdates)
        {
            await using var command = new NpgsqlCommand(sql, connection);
            command.Parameters.AddWithValue("version_id", created.Id);
            var exception = await Assert.ThrowsAsync<PostgresException>(() => command.ExecuteNonQueryAsync());
            Assert.Equal("23000", exception.SqlState);
        }

        // Only the bare published -> deprecated transition succeeds and leaves metadata intact.
        await using (var deprecateCommand = new NpgsqlCommand(
            "UPDATE definition.definition_version SET status = 'deprecated' WHERE id = @version_id",
            connection))
        {
            deprecateCommand.Parameters.AddWithValue("version_id", created.Id);
            Assert.Equal(1, await deprecateCommand.ExecuteNonQueryAsync());
        }

        var deprecated = await repository.GetAsync(
            ApplicationCode,
            DefinitionContractConstants.TypeEntity,
            "immutable_metadata",
            version: created.Version);
        Assert.NotNull(deprecated);
        Assert.Equal(DefinitionLifecycleStatus.Deprecated, deprecated!.Status);
        Assert.Equal(published.CreatedAt, deprecated.CreatedAt);
        Assert.Equal(published.CreatedBy, deprecated.CreatedBy);
        Assert.Equal(published.ValidatedAt, deprecated.ValidatedAt);
        Assert.Equal(published.PublishedAt, deprecated.PublishedAt);
    }

    [PostgresFact]
    public async Task CurrentVersionPointer_OutOfBandStaleOrMissingVersion_FailsAtCommit()
    {
        var repository = _database.Definitions;
        var created = await CreateDefinitionAsync("pointer_consistency");

        await using var connection = await _database.OpenConnectionAsync();
        var definitionDbId = await GetDefinitionDbIdAsync(connection, "pointer_consistency");

        // 1) Moving current_version to a non-existent version must fail at COMMIT.
        await using (var transaction = await connection.BeginTransactionAsync())
        {
            await using var update = new NpgsqlCommand(
                "UPDATE definition.definition SET current_version = 99 WHERE id = @definition_id",
                connection,
                transaction);
            update.Parameters.AddWithValue("definition_id", definitionDbId);
            await update.ExecuteNonQueryAsync();

            var exception = await Assert.ThrowsAsync<PostgresException>(() => transaction.CommitAsync());
            Assert.Equal("23000", exception.SqlState);
        }

        // 2) Inserting a newer version without advancing the pointer must fail at COMMIT and roll back.
        await using (var transaction = await connection.BeginTransactionAsync())
        {
            await using (var insert = new NpgsqlCommand(
                """
                INSERT INTO definition.definition_version
                    (id, definition_id, version, schema_version, status, base_version, content, content_hash)
                VALUES
                    (@id, @definition_id, 2, '1.0.0', 'draft', 1, '{}'::jsonb, @content_hash)
                """,
                connection,
                transaction))
            {
                insert.Parameters.AddWithValue("id", Guid.NewGuid());
                insert.Parameters.AddWithValue("definition_id", definitionDbId);
                insert.Parameters.AddWithValue("content_hash", "sha256:" + new string('1', 64));
                await insert.ExecuteNonQueryAsync();
            }

            var exception = await Assert.ThrowsAsync<PostgresException>(() => transaction.CommitAsync());
            Assert.Equal("23000", exception.SqlState);
        }

        var versions = await repository.ListVersionsAsync(
            ApplicationCode,
            DefinitionContractConstants.TypeEntity,
            "pointer_consistency");
        var onlyVersion = Assert.Single(versions);
        Assert.Equal(1, onlyVersion.Version);
        Assert.Equal(created.Version, onlyVersion.Version);
    }

    [PostgresFact]
    public async Task UpdateStatusAsync_ConcurrentPublish_OnlyOneSucceedsAndPointerStaysConsistent()
    {
        var repository = _database.Definitions;
        var created = await CreateDefinitionAsync("concurrent_publish");

        async Task<(bool Succeeded, DefinitionDomainException? Exception)> AttemptPublishAsync()
        {
            try
            {
                await repository.UpdateStatusAsync(
                    ApplicationCode,
                    DefinitionContractConstants.TypeEntity,
                    "concurrent_publish",
                    created.Version,
                    DefinitionLifecycleStatus.Published);
                return (true, null);
            }
            catch (DefinitionDomainException exception)
            {
                return (false, exception);
            }
        }

        var results = await Task.WhenAll(AttemptPublishAsync(), AttemptPublishAsync());

        Assert.Equal(1, results.Count(static result => result.Succeeded));
        var failure = Assert.Single(results, static result => !result.Succeeded).Exception;
        Assert.NotNull(failure);
        Assert.Equal(DiagnosticCode.DefinitionVersionImmutable, failure!.Code);
        Assert.Equal(409, failure.HttpStatusCode);

        await using var connection = await _database.OpenConnectionAsync();
        await using (var pointerCommand = new NpgsqlCommand(
            """
            SELECT d.current_version, dv.status, dv.version
            FROM definition.definition d
            JOIN definition.definition_version dv
              ON dv.definition_id = d.id AND dv.version = d.current_version
            WHERE d.definition_code = 'concurrent_publish'
            """,
            connection))
        {
            await using var reader = await pointerCommand.ExecuteReaderAsync();
            Assert.True(await reader.ReadAsync());
            Assert.Equal(1, reader.GetInt32(0));
            Assert.Equal(DefinitionLifecycleStatus.Published, reader.GetString(1));
            Assert.Equal(1, reader.GetInt32(2));
        }
    }

    private static async Task<Guid> GetDefinitionDbIdAsync(NpgsqlConnection connection, string definitionCode)
    {
        await using var command = new NpgsqlCommand(
            "SELECT id FROM definition.definition WHERE definition_code = @code",
            connection);
        command.Parameters.AddWithValue("code", definitionCode);
        var result = await command.ExecuteScalarAsync();
        return result is Guid id ? id : throw new InvalidOperationException("Definition was not found.");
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
