using System.Text.Json;
using LowCodePlatform.Operation.UnitTests.TestSupport;
using Xunit;

namespace LowCodePlatform.Operation.UnitTests.Schema;

public sealed class ComputationProtocolSchemaTests
{
    private const string SchemaPath = "definitions/schemas/remaining/computation-protocol.v1.1.0.schema.json";
    private const string VectorsPath = "definitions/schemas/remaining/vectors/computation-protocol.v1.1.0.vectors.json";

    [Fact]
    public void TypedProtocolSchema_UsesNewVersionedUriAndPreservesLegacySchema()
    {
        using var legacy = JsonDocument.Parse(
            SchemaTestHelper.ReadRepoText("definitions/schemas/remaining/computation-protocol.schema.json"));
        using var current = JsonDocument.Parse(SchemaTestHelper.ReadRepoText(SchemaPath));

        Assert.Equal(
            "https://schemas.lowcode-platform.local/remaining/computation-protocol/1.0.0-draft",
            legacy.RootElement.GetProperty("$id").GetString());
        Assert.Equal(
            "https://schemas.lowcode-platform.local/remaining/computation-protocol/1.1.0",
            current.RootElement.GetProperty("$id").GetString());
    }

    [Fact]
    public void TypedProtocolVectors_MatchVersionedSchemaExpectations()
    {
        var schema = SchemaTestHelper.LoadSchema(SchemaPath);
        using var vectors = JsonDocument.Parse(SchemaTestHelper.ReadRepoText(VectorsPath));

        foreach (var vector in vectors.RootElement.GetProperty("vectors").EnumerateArray())
        {
            var name = vector.GetProperty("name").GetString();
            var expected = string.Equals(
                vector.GetProperty("expected").GetString(),
                "valid",
                StringComparison.Ordinal);
            var instance = vector.GetProperty("instance").GetRawText();

            Assert.True(
                SchemaTestHelper.Validate(schema, instance) == expected,
                $"Computation protocol vector '{name}' did not match its expected result.");
        }
    }
}
