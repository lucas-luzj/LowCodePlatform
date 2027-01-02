using System.Text.Json;
using System.Text.Json.Nodes;
using LowCodePlatform.Definition.Application.Computation;
using LowCodePlatform.Definition.Application.Schema;
using LowCodePlatform.Definition.Contracts;
using LowCodePlatform.Definition.Infrastructure.Hashing;
using Npgsql;
using Xunit;

namespace LowCodePlatform.Definition.IntegrationTests.Repositories;

public sealed class ComputedDefinitionSnapshotPublicationTests : IAsyncLifetime
{
    private const string ApplicationCode = "computed_snapshot_app";
    private readonly PostgresTestDatabase _database = new();

    public async Task InitializeAsync()
    {
        await _database.InitializeAsync(GetType());
        await _database.MigrationRunner.MigrateAsync();
        await _database.Applications.CreateAsync(ApplicationCode, "计算字段快照测试应用", null, null);
    }

    public Task DisposeAsync() => _database.DisposeAsync();

    [PostgresFact]
    public async Task Publish_ComputedEntity_RequiresAndAtomicallyPersistsImmutableSnapshot()
    {
        var document = CreateComputedEntity("computed_order");
        var repository = _database.Definitions;
        var created = await repository.CreateAsync(document, TestDefinitionFactory.Hash(document), null);

        await Assert.ThrowsAsync<PostgresException>(() =>
            repository.UpdateStatusAsync(
                ApplicationCode,
                DefinitionContractConstants.TypeEntity,
                "computed_order",
                created.Version,
                DefinitionLifecycleStatus.Published));

        var stillDraft = await repository.GetAsync(
            ApplicationCode,
            DefinitionContractConstants.TypeEntity,
            "computed_order",
            created.Version);
        Assert.NotNull(stillDraft);
        Assert.Equal(DefinitionLifecycleStatus.Draft, stillDraft!.Status);

        var built = new ComputedDefinitionSnapshotBuilder(new CanonicalJsonHasher()).Build(created);
        Assert.NotNull(built.SnapshotId);
        Assert.NotNull(built.Snapshot);
        var write = new ComputedDefinitionSnapshotWriteRequest(
            built.SnapshotId!.Value,
            ComputedDefinitionSnapshotBuilder.SnapshotSchemaVersion,
            built.SnapshotHash!,
            built.Snapshot.Value);

        var published = await repository.PublishWithComputedSnapshotAsync(
            ApplicationCode,
            DefinitionContractConstants.TypeEntity,
            "computed_order",
            created.Version,
            write);

        Assert.Equal(DefinitionLifecycleStatus.Published, published.Status);
        var stored = await repository.GetComputedDefinitionSnapshotAsync(
            ApplicationCode,
            "computed_order",
            created.Version);
        Assert.NotNull(stored);
        Assert.Equal(write.SnapshotId, stored!.SnapshotId);
        Assert.Equal(write.SnapshotHash, stored.SnapshotHash);
        Assert.Equal(published.Id, stored.DefinitionVersionId);
        Assert.Equal("computed_order", stored.EntityId);
        Assert.Equal(ApplicationCode, stored.ApplicationId);
        var byId = await repository.GetComputedDefinitionSnapshotByIdAsync(stored.SnapshotId);
        Assert.NotNull(byId);
        Assert.Equal(stored.SnapshotHash, byId!.SnapshotHash);
        Assert.Equal(stored.DefinitionVersionId, byId.DefinitionVersionId);

        await using var connection = await _database.OpenConnectionAsync();
        await using var tamper = new NpgsqlCommand(
            """
            UPDATE definition.computed_definition_snapshot
            SET snapshot_hash = @hash
            WHERE snapshot_id = @snapshot_id
            """,
            connection);
        tamper.Parameters.AddWithValue("hash", "sha256:" + new string('f', 64));
        tamper.Parameters.AddWithValue("snapshot_id", stored.SnapshotId);
        var exception = await Assert.ThrowsAsync<PostgresException>(() => tamper.ExecuteNonQueryAsync());
        Assert.StartsWith("23", exception.SqlState, StringComparison.Ordinal);

        await repository.UpdateStatusAsync(
            ApplicationCode,
            DefinitionContractConstants.TypeEntity,
            "computed_order",
            created.Version,
            DefinitionLifecycleStatus.Deprecated);
        Assert.NotNull(await repository.GetComputedDefinitionSnapshotByIdAsync(stored.SnapshotId));
        Assert.NotNull(await repository.GetComputedDefinitionSnapshotAsync(
            ApplicationCode,
            "computed_order",
            created.Version));
    }

    [PostgresFact]
    public async Task Publish_EntityWithoutComputedFields_DoesNotRequireSnapshot()
    {
        var document = TestDefinitionFactory.CreateDocument(
            ApplicationCode,
            "plain_entity",
            schemaVersion: DefinitionContractConstants.ComputedEntitySchemaVersion,
            contentJson: """{"code":"PlainEntity","identity":{"strategy":"uuid"},"fields":[{"field_id":"name","name":"Name","type":"string","required":true}]}""");
        var created = await _database.Definitions.CreateAsync(document, TestDefinitionFactory.Hash(document), null);

        var published = await _database.Definitions.UpdateStatusAsync(
            ApplicationCode,
            DefinitionContractConstants.TypeEntity,
            "plain_entity",
            created.Version,
            DefinitionLifecycleStatus.Published);

        Assert.Equal(DefinitionLifecycleStatus.Published, published.Status);
        Assert.Null(await _database.Definitions.GetComputedDefinitionSnapshotAsync(
            ApplicationCode,
            "plain_entity",
            created.Version));
    }

    private static DefinitionDocument CreateComputedEntity(string definitionId)
    {
        var samplePath = Path.Combine(
            JsonDefinitionSchemaValidator.FindRepositoryRoot(),
            "definitions",
            "schemas",
            "definition",
            "samples",
            "valid-computed-entity-1.1.0.json");
        var root = JsonNode.Parse(File.ReadAllText(samplePath))!.AsObject();
        root["application_id"] = ApplicationCode;
        root["definition_id"] = definitionId;
        var fields = root["content"]!["fields"]!.AsArray();
        fields.Insert(fields.Count - 1, new JsonObject
        {
            ["field_id"] = "is_active",
            ["name"] = "Is Active",
            ["type"] = "boolean",
            ["required"] = false
        });
        var computed = fields[^1]!["computed"]!;
        computed["expression"] = new JsonObject
        {
            ["kind"] = "field_ref",
            ["field"] = "is_active"
        };
        computed["dependencies"] = new JsonArray("is_active");
        return JsonSerializer.Deserialize<DefinitionDocument>(root.ToJsonString())!;
    }
}
