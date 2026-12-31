using System.Text.Json;
using System.Text.Json.Nodes;
using Json.Schema;
using LowCodePlatform.Protocol.ContractTests.TestSupport;
using Xunit;

namespace LowCodePlatform.Protocol.ContractTests;

public sealed class AuthorizationSchemaTests
{
    private const string Draft202012 = "https://json-schema.org/draft/2020-12/schema";
    private const string SchemasDir = "definitions/schemas/authorization";
    private const string VectorsDir = "definitions/schemas/authorization/vectors";

    private static IReadOnlyDictionary<string, JsonSchema> LoadSchemasById()
    {
        var map = new Dictionary<string, JsonSchema>(StringComparer.Ordinal);
        var files = Directory.GetFiles(ProtocolSchemaCatalog.RepoPath(SchemasDir), "*.schema.json", SearchOption.TopDirectoryOnly)
            .OrderBy(p => p, StringComparer.Ordinal)
            .ToArray();

        Assert.NotEmpty(files);
        foreach (var file in files)
        {
            var text = File.ReadAllText(file);
            var id = JsonNode.Parse(text)!["$id"]?.GetValue<string>()
                ?? throw new InvalidOperationException($"Schema missing $id: {file}");
            Assert.True(map.TryAdd(id, JsonSchema.FromText(text)), $"Duplicate authorization schema $id '{id}'.");
        }

        return map;
    }

    public static IEnumerable<object[]> VectorFiles()
    {
        foreach (var file in Directory.GetFiles(ProtocolSchemaCatalog.RepoPath(VectorsDir), "*.vectors.json", SearchOption.TopDirectoryOnly)
                     .OrderBy(p => p, StringComparer.Ordinal))
        {
            yield return new object[] { Path.GetFileName(file) };
        }
    }

    [Fact]
    public void AuthorizationSchemas_DeclareDraft202012_AndHaveVectors()
    {
        var schemaFiles = Directory.GetFiles(ProtocolSchemaCatalog.RepoPath(SchemasDir), "*.schema.json", SearchOption.TopDirectoryOnly);
        var vectorFiles = Directory.GetFiles(ProtocolSchemaCatalog.RepoPath(VectorsDir), "*.vectors.json", SearchOption.TopDirectoryOnly);
        var vectorNames = vectorFiles
            .Select(f => Path.GetFileName(f).Replace(".vectors.json", string.Empty, StringComparison.Ordinal))
            .ToHashSet(StringComparer.Ordinal);

        Assert.Equal(2, schemaFiles.Length);
        foreach (var schemaFile in schemaFiles)
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(schemaFile));
            Assert.Equal(Draft202012, doc.RootElement.GetProperty("$schema").GetString());
            var name = Path.GetFileName(schemaFile).Replace(".schema.json", string.Empty, StringComparison.Ordinal);
            Assert.True(vectorNames.Contains(name), $"Missing vector file for authorization schema '{name}'.");
        }
    }

    [Theory]
    [MemberData(nameof(VectorFiles))]
    public void AuthorizationVectors_MatchSchemaExpectation(string vectorFileName)
    {
        var schemasById = LoadSchemasById();
        var allSchemas = schemasById.Values.ToArray();
        var vectorPath = ProtocolSchemaCatalog.RepoPath($"{VectorsDir}/{vectorFileName}");
        var doc = JsonNode.Parse(File.ReadAllText(vectorPath))!.AsObject();
        var schemaId = doc["schema_id"]!.GetValue<string>();
        Assert.True(schemasById.TryGetValue(schemaId, out var schema), $"Unknown schema_id '{schemaId}'.");

        var vectors = doc["vectors"]!.AsArray();
        Assert.True(vectors.Count(v => v!["expected"]!.GetValue<string>() == "valid") >= 1);
        Assert.True(vectors.Count(v => v!["expected"]!.GetValue<string>() == "invalid") >= 2);

        foreach (var vectorNode in vectors)
        {
            var vector = vectorNode!.AsObject();
            var name = vector["name"]!.GetValue<string>();
            var expected = vector["expected"]!.GetValue<string>();
            var instance = vector["instance"]!.AsObject();

            var actual = ProtocolSchemaCatalog.Validate(schema!, instance, allSchemas);
            Assert.True(
                expected == "valid" ? actual : !actual,
                $"Authorization vector '{vectorFileName}:{name}' expected {expected} but got {actual}.");
        }
    }
}
