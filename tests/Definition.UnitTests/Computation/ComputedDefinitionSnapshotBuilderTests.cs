using System.Text.Json;
using System.Text.Json.Nodes;
using LowCodePlatform.Definition.Application.Computation;
using LowCodePlatform.Definition.Contracts;
using LowCodePlatform.Definition.Infrastructure.Hashing;
using Xunit;

namespace LowCodePlatform.Definition.UnitTests.Computation;

public sealed class ComputedDefinitionSnapshotBuilderTests
{
    private static readonly string Sample = File.ReadAllText(Path.Combine(
        LowCodePlatform.Definition.Application.Schema.JsonDefinitionSchemaValidator.FindRepositoryRoot(),
        "definitions",
        "schemas",
        "definition",
        "samples",
        "valid-computed-entity-1.1.0.json"));

    [Fact]
    public void Build_PinsDefinitionRegistryEngineAndDependencyGraph()
    {
        var json = Mutate(Sample, root =>
        {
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
        });
        var record = CreateRecord(json);
        var hasher = new CanonicalJsonHasher();

        var result = new ComputedDefinitionSnapshotBuilder(hasher).Build(record);

        Assert.NotNull(result.SnapshotId);
        Assert.NotNull(result.Snapshot);
        Assert.StartsWith("sha256:", result.SnapshotHash, StringComparison.Ordinal);
        Assert.Equal(result.SnapshotHash, hasher.ComputeSha256(result.Snapshot!.Value));

        var snapshot = result.Snapshot.Value;
        Assert.Equal("1.0.0", snapshot.GetProperty("schema_version").GetString());
        Assert.Equal("sales_demo", snapshot.GetProperty("application_id").GetString());
        Assert.Equal("sales_order", snapshot.GetProperty("entity_id").GetString());
        Assert.Equal(1, snapshot.GetProperty("definition_version").GetInt32());
        Assert.Equal("2.0.0", snapshot.GetProperty("engine_semantic_version").GetString());
        Assert.Equal("function-registry", snapshot.GetProperty("registry").GetProperty("registry_id").GetString());

        var computed = Assert.Single(snapshot.GetProperty("computed_fields").EnumerateArray());
        Assert.Equal("is_priority", computed.GetProperty("field_id").GetString());
        Assert.Equal("1.0.0", computed.GetProperty("computed_schema_version").GetString());
        Assert.Equal(ComputedDefinitionSnapshotBuilder.ExpressionProfile, computed.GetProperty("expression_profile").GetString());
        Assert.Contains(
            "is_active",
            computed.GetProperty("dependency_closure").EnumerateArray().Select(item => item.GetString()));
        Assert.Contains(
            snapshot.GetProperty("dependency_fields").EnumerateArray(),
            field => field.GetProperty("field_id").GetString() == "is_active");
        Assert.True(computed.GetProperty("dependency_graph").GetProperty("acyclic").GetBoolean());
    }

    [Fact]
    public void Build_WithoutComputedFields_ReturnsNoSnapshot()
    {
        var json = Mutate(Sample, root =>
            root["content"]!["fields"]!.AsArray().RemoveAt(root["content"]!["fields"]!.AsArray().Count - 1));

        var result = new ComputedDefinitionSnapshotBuilder(new CanonicalJsonHasher())
            .Build(CreateRecord(json));

        Assert.Null(result.SnapshotId);
        Assert.Null(result.Snapshot);
        Assert.Null(result.SnapshotHash);
    }

    [Fact]
    public void Build_RelationshipScopedDependencyFailsClosed()
    {
        var json = Mutate(Sample, root =>
        {
            var computed = root["content"]!["fields"]!.AsArray()[^1]!["computed"]!;
            computed["expression"] = new JsonObject
            {
                ["kind"] = "field_path_ref",
                ["relationship_path"] = new JsonArray("customer_orders"),
                ["field"] = "name"
            };
            computed["dependencies"] = new JsonArray("name");
        });

        var exception = Assert.Throws<ComputedDefinitionSnapshotException>(() =>
            new ComputedDefinitionSnapshotBuilder(new CanonicalJsonHasher()).Build(CreateRecord(json)));

        Assert.Equal("COMPUTED_FIELD_SNAPSHOT_INVALID", exception.Code);
    }

    private static StoredDefinitionRecord CreateRecord(string json)
    {
        var document = JsonSerializer.Deserialize<DefinitionDocument>(json)!;
        var now = DateTimeOffset.UtcNow;
        return new StoredDefinitionRecord(
            Guid.NewGuid(),
            Guid.NewGuid(),
            document.ApplicationId,
            document.DefinitionId,
            document.DefinitionType,
            document.DefinitionVersion,
            null,
            document.SchemaVersion,
            "published",
            "sha256:" + new string('a', 64),
            document,
            now,
            null,
            now,
            now);
    }

    private static string Mutate(string json, Action<JsonObject> mutation)
    {
        var root = JsonNode.Parse(json)!.AsObject();
        mutation(root);
        return root.ToJsonString();
    }
}
