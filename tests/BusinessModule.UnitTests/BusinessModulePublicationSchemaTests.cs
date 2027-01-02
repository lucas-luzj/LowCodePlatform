using System.Text.Json;
using LowCodePlatform.BusinessModule.Application.Schema;
using Xunit;

namespace LowCodePlatform.BusinessModule.UnitTests;

public sealed class BusinessModulePublicationSchemaTests
{
    [Theory]
    [InlineData("business-module-publication.schema.json", "business-module-publication.vectors.json")]
    [InlineData("business-module-published-snapshot.schema.json", "business-module-published-snapshot.vectors.json")]
    [InlineData("business-module-activation.schema.json", "business-module-activation.vectors.json")]
    public void Schema_AcceptsAndRejectsEveryFrozenVector(string schemaFile, string vectorsFile)
    {
        var schemaPath = FindRepositoryFile(Path.Combine("definitions", "schemas", "remaining", schemaFile));
        var vectorsPath = FindRepositoryFile(Path.Combine("definitions", "schemas", "remaining", "vectors", vectorsFile));
        var validator = new JsonBusinessModuleSchemaValidator(schemaPath);
        using var vectors = JsonDocument.Parse(File.ReadAllText(vectorsPath));

        foreach (var vector in vectors.RootElement.GetProperty("vectors").EnumerateArray())
        {
            var expected = vector.GetProperty("expected").GetString();
            var diagnostics = validator.Validate(vector.GetProperty("instance"));
            Assert.Equal(string.Equals(expected, "valid", StringComparison.Ordinal), diagnostics.Count == 0);
        }
    }

    private static string FindRepositoryFile(string relativePath)
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null)
        {
            var candidate = Path.Combine(directory.FullName, relativePath);
            if (File.Exists(candidate)) return candidate;
            directory = directory.Parent;
        }

        throw new FileNotFoundException($"Repository file '{relativePath}' was not found.");
    }
}
