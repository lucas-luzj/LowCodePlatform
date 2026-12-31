using System.Text.Json.Nodes;
using Xunit;
using LowCodePlatform.Protocol.ContractTests.TestSupport;

namespace LowCodePlatform.Protocol.ContractTests;

public sealed class SchemaVectorTests
{
    public static IEnumerable<object[]> VectorFiles()
    {
        foreach (var file in ProtocolSchemaCatalog.EnumerateVectorFiles())
        {
            yield return new object[] { Path.GetFileName(file) };
        }
    }

    [Theory]
    [MemberData(nameof(VectorFiles))]
    public void Vectors_ShouldMatchSchemaValidationExpectation(string vectorFileName)
    {
        var schemasById = ProtocolSchemaCatalog.LoadRemainingSchemasById();
        var allSchemas = schemasById.Values.ToArray();

        var vectorPath = ProtocolSchemaCatalog.RepoPath(
            $"{ProtocolSchemaCatalog.VectorsRelativeDir}/{vectorFileName}");
        Assert.True(File.Exists(vectorPath), $"Vector file missing: {vectorPath}");

        var document = JsonNode.Parse(File.ReadAllText(vectorPath))!.AsObject();
        var schemaId = document["schema_id"]!.GetValue<string>();
        Assert.True(schemasById.TryGetValue(schemaId, out var schema), $"Unknown schema_id '{schemaId}'.");

        var vectors = document["vectors"]!.AsArray();
        Assert.NotEmpty(vectors);

        foreach (var vectorNode in vectors)
        {
            var vector = vectorNode!.AsObject();
            var name = vector["name"]!.GetValue<string>();
            var expected = vector["expected"]!.GetValue<string>();
            var instance = vector["instance"]!.AsObject();

            Assert.True(expected is "valid" or "invalid", $"Vector '{name}' has invalid expected value '{expected}'.");

            var actual = ProtocolSchemaCatalog.Validate(schema!, instance, allSchemas);
            Assert.True(
                expected == "valid" ? actual : !actual,
                $"Vector '{vectorFileName}:{name}' expected {expected} but validation returned {actual}.");
        }
    }
}
