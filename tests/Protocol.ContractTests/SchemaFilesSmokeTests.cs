using System.Text.Json;
using System.Text.Json.Nodes;
using Xunit;
using LowCodePlatform.Protocol.ContractTests.TestSupport;

namespace LowCodePlatform.Protocol.ContractTests;

public sealed class SchemaFilesSmokeTests
{
    private const string Draft202012 = "https://json-schema.org/draft/2020-12/schema";

    [Fact]
    public void AllRepositorySchemas_ShouldDeclareDraft202012AndHaveUniqueId()
    {
        var schemasRoot = ProtocolSchemaCatalog.RepoPath("definitions/schemas");
        var files = Directory.GetFiles(schemasRoot, "*.schema.json", SearchOption.AllDirectories)
            .OrderBy(p => p, StringComparer.Ordinal)
            .ToArray();
        Assert.NotEmpty(files);

        var ids = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var file in files)
        {
            using var document = JsonDocument.Parse(File.ReadAllText(file));
            var root = document.RootElement;
            Assert.Equal(Draft202012, root.GetProperty("$schema").GetString());

            var id = root.GetProperty("$id").GetString();
            Assert.False(string.IsNullOrWhiteSpace(id), $"Schema missing $id: {file}");
            Assert.True(
                ids.TryAdd(id!, file),
                $"Duplicate schema $id '{id}' in {file} and {ids[id!]}");
        }
    }

    [Fact]
    public void RemainingSchemas_ShouldHaveUniqueIdsAndAtLeastOneVectorFileEach()
    {
        var schemaFiles = ProtocolSchemaCatalog.EnumerateRemainingSchemaFiles();
        Assert.NotEmpty(schemaFiles);

        var vectorFiles = ProtocolSchemaCatalog.EnumerateVectorFiles();
        Assert.NotEmpty(vectorFiles);

        var vectorSchemaNames = vectorFiles
            .Select(f => Path.GetFileName(f).Replace(".vectors.json", string.Empty, StringComparison.Ordinal))
            .ToHashSet(StringComparer.Ordinal);

        foreach (var schemaFile in schemaFiles)
        {
            var expectedName = Path.GetFileName(schemaFile).Replace(".schema.json", string.Empty, StringComparison.Ordinal);
            Assert.True(
                vectorSchemaNames.Contains(expectedName),
                $"Missing vector file for schema '{expectedName}'.");
        }

        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var schemaFile in schemaFiles)
        {
            using var document = JsonDocument.Parse(File.ReadAllText(schemaFile));
            var id = document.RootElement.GetProperty("$id").GetString();
            Assert.False(string.IsNullOrWhiteSpace(id), $"Schema missing $id: {schemaFile}");
            Assert.True(ids.Add(id!), $"Duplicate remaining schema $id '{id}'.");
        }
    }

    [Fact]
    public void EveryVectorFile_ShouldContainPositiveAndNegativeVectors()
    {
        var schemas = ProtocolSchemaCatalog.LoadRemainingSchemasById();
        foreach (var vectorFile in ProtocolSchemaCatalog.EnumerateVectorFiles())
        {
            var document = JsonNode.Parse(File.ReadAllText(vectorFile))!.AsObject();
            var schemaId = document["schema_id"]!.GetValue<string>();
            Assert.True(schemas.ContainsKey(schemaId), $"Vector file references unknown schema_id: {schemaId}");

            var vectors = document["vectors"]!.AsArray();
            var validCount = vectors.Count(v => v!["expected"]!.GetValue<string>() == "valid");
            var invalidCount = vectors.Count(v => v!["expected"]!.GetValue<string>() == "invalid");

            Assert.True(validCount >= 1, $"Vector file {vectorFile} requires at least 1 positive vector.");
            Assert.True(invalidCount >= 2, $"Vector file {vectorFile} requires at least 2 negative vectors.");
        }
    }
}
