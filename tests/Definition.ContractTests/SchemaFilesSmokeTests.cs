using System.Text.Json;
using Xunit;

namespace LowCodePlatform.Definition.ContractTests;

public sealed class SchemaFilesSmokeTests
{
    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "global.json")))
        {
            dir = dir.Parent;
        }
        return dir?.FullName ?? throw new DirectoryNotFoundException("Repository root (global.json) not found.");
    }

    [Theory]
    [InlineData("definitions/schemas/common/definition-envelope.schema.json")]
    [InlineData("definitions/schemas/definition/application.schema.json")]
    [InlineData("definitions/schemas/definition/field.schema.json")]
    [InlineData("definitions/schemas/definition/entity.schema.json")]
    [InlineData("definitions/schemas/definition/relationship.schema.json")]
    public void SchemaFile_ShouldExistAndBeValidJsonWithDraft202012(string relativePath)
    {
        var fullPath = Path.Combine(FindRepoRoot(), relativePath.Replace('/', Path.DirectorySeparatorChar));
        Assert.True(File.Exists(fullPath), $"Schema file missing: {fullPath}");

        using var doc = JsonDocument.Parse(File.ReadAllText(fullPath));
        Assert.Equal("https://json-schema.org/draft/2020-12/schema", doc.RootElement.GetProperty("$schema").GetString());
        Assert.False(string.IsNullOrWhiteSpace(doc.RootElement.GetProperty("$id").GetString()));
    }
}
