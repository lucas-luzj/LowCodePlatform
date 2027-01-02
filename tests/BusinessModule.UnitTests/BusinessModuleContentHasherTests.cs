using System.Text.Json;
using LowCodePlatform.BusinessModule.Contracts;
using Xunit;

namespace LowCodePlatform.BusinessModule.UnitTests;

public sealed class BusinessModuleContentHasherTests
{
    [Fact]
    public void Compute_MatchesFrozenCrossLanguageVectors()
    {
        var path = FindRepositoryFile(Path.Combine(
            "definitions", "schemas", "remaining", "vectors", "business-module-content-hash.vectors.json"));
        using var vectors = JsonDocument.Parse(File.ReadAllText(path));

        foreach (var vector in vectors.RootElement.GetProperty("vectors").EnumerateArray())
        {
            var input = vector.GetProperty("input");
            var canonical = vector.GetProperty("canonical_json").GetString();
            var expectedHash = vector.GetProperty("content_hash").GetString();

            Assert.Equal(canonical, BusinessModuleContentHasher.CanonicalizeContent(input));
            Assert.Equal(expectedHash, BusinessModuleContentHasher.Compute(input));
        }
    }

    [Fact]
    public void Compute_ObjectPropertyOrderDoesNotChangeDigest()
    {
        using var first = JsonDocument.Parse("""{"name":"Orders","module_code":"orders","application_code":"sales"}""");
        using var second = JsonDocument.Parse("""{"application_code":"sales","module_code":"orders","name":"Orders"}""");

        Assert.Equal(
            BusinessModuleContentHasher.Compute(first.RootElement),
            BusinessModuleContentHasher.Compute(second.RootElement));
    }

    [Fact]
    public void Compute_ExcludesOnlyRootServiceMetadata()
    {
        using var first = JsonDocument.Parse(
            """{"application_code":"sales","module_code":"orders","content_hash":"sha256:aaa","draft_revision":1,"updated_at":"2027-01-01T00:00:00Z","definition":{"updated_at":"business-value"}}""");
        using var second = JsonDocument.Parse(
            """{"application_code":"sales","module_code":"orders","content_hash":"sha256:bbb","draft_revision":99,"updated_at":"2027-02-01T00:00:00Z","definition":{"updated_at":"business-value"}}""");

        Assert.Equal(
            BusinessModuleContentHasher.Compute(first.RootElement),
            BusinessModuleContentHasher.Compute(second.RootElement));
    }

    [Fact]
    public void Compute_BusinessSemanticChangesAndArrayOrderChangeDigest()
    {
        using var first = JsonDocument.Parse("""{"module_code":"orders","fields":[{"code":"a"},{"code":"b"}]}""");
        using var changedValue = JsonDocument.Parse("""{"module_code":"orders_v2","fields":[{"code":"a"},{"code":"b"}]}""");
        using var changedOrder = JsonDocument.Parse("""{"module_code":"orders","fields":[{"code":"b"},{"code":"a"}]}""");

        var digest = BusinessModuleContentHasher.Compute(first.RootElement);
        Assert.NotEqual(digest, BusinessModuleContentHasher.Compute(changedValue.RootElement));
        Assert.NotEqual(digest, BusinessModuleContentHasher.Compute(changedOrder.RootElement));
    }

    [Theory]
    [InlineData("1.0", "1")]
    [InlineData("1e+0", "1")]
    [InlineData("-0", "0")]
    [InlineData("0.000001", "0.000001")]
    [InlineData("1e+21", "1e+21")]
    public void Canonicalize_NumberUsesEcmaCompatibleRepresentation(string input, string expected)
    {
        using var document = JsonDocument.Parse(input);
        Assert.Equal(expected, BusinessModuleContentHasher.Canonicalize(document.RootElement));
    }

    [Fact]
    public void Compute_RejectsDuplicateObjectProperties()
    {
        using var document = JsonDocument.Parse("""{"name":"first","name":"second"}""");

        Assert.Throws<JsonException>(() => BusinessModuleContentHasher.Compute(document.RootElement));
    }

    [Fact]
    public void Compute_RejectsNonFiniteNumberAfterIeee754Conversion()
    {
        using var document = JsonDocument.Parse("""{"amount":1e400}""");

        Assert.Throws<JsonException>(() => BusinessModuleContentHasher.Compute(document.RootElement));
    }

    [Fact]
    public void Compute_RejectsUnpairedUnicodeSurrogate()
    {
        Assert.ThrowsAny<JsonException>(() =>
        {
            using var document = JsonDocument.Parse("""{"name":"\\uD800"}""");
            BusinessModuleContentHasher.Compute(document.RootElement);
        });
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
