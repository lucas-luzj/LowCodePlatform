using System.Text.Json;
using LowCodePlatform.Definition.Infrastructure.Hashing;
using Xunit;

namespace LowCodePlatform.Definition.UnitTests.Hashing;

public sealed class CanonicalJsonHasherTests
{
    private readonly CanonicalJsonHasher _hasher = new();

    [Fact]
    public void Canonicalize_SortsObjectKeysOrdinalRecursively()
    {
        using var document = JsonDocument.Parse("""
            {
              "b": 1,
              "a": { "z": true, "y": [3, 2, 1], "x": null },
              "B": 2,
              "A": 3,
              "中文键": "值"
            }
            """);

        var canonical = _hasher.Canonicalize(document.RootElement);

        Assert.Equal(
            """{"A":3,"B":2,"a":{"x":null,"y":[3,2,1],"z":true},"b":1,"中文键":"值"}""",
            canonical);
    }

    [Fact]
    public void Canonicalize_PreservesArrayOrder()
    {
        using var ascending = JsonDocument.Parse("""{"items":[1,2,3]}""");
        using var descending = JsonDocument.Parse("""{"items":[3,2,1]}""");

        Assert.Equal("""{"items":[1,2,3]}""", _hasher.Canonicalize(ascending.RootElement));
        Assert.Equal("""{"items":[3,2,1]}""", _hasher.Canonicalize(descending.RootElement));
        Assert.NotEqual(
            _hasher.ComputeSha256(ascending.RootElement),
            _hasher.ComputeSha256(descending.RootElement));
    }

    [Fact]
    public void ComputeSha256_IsIndependentOfKeyOrder()
    {
        using var first = JsonDocument.Parse("""
            {"name":"订单","fields":[{"id":"a","type":"string"},{"id":"b","type":"number"}],"nested":{"b":2,"a":1}}
            """);
        using var second = JsonDocument.Parse("""
            {"nested":{"a":1,"b":2},"fields":[{"type":"string","id":"a"},{"type":"number","id":"b"}],"name":"订单"}
            """);

        var firstHash = _hasher.ComputeSha256(first.RootElement);
        var secondHash = _hasher.ComputeSha256(second.RootElement);

        Assert.Equal(firstHash, secondHash);
        Assert.StartsWith("sha256:", firstHash, StringComparison.Ordinal);
        Assert.Equal(7 + 64, firstHash.Length);
        Assert.Matches("^sha256:[0-9a-f]{64}$", firstHash);
    }

    [Fact]
    public void ComputeSha256_MatchesKnownVector()
    {
        using var document = JsonDocument.Parse("""{"b":2,"a":1}""");

        Assert.Equal(
            "sha256:43258cff783fe7036d8a43033f830adfc60ec037382473548ac742b888292777",
            _hasher.ComputeSha256(document.RootElement));
    }

    [Fact]
    public void ComputeSha256_HandlesChineseUnicodeConsistently()
    {
        using var first = JsonDocument.Parse("""{"字段":"编号","名称":"销售订单"}""");
        using var second = JsonDocument.Parse("""{"名称":"销售订单","字段":"编号"}""");

        var canonical = _hasher.Canonicalize(first.RootElement);

        Assert.Equal("""{"名称":"销售订单","字段":"编号"}""", canonical);
        Assert.Equal(canonical, _hasher.Canonicalize(second.RootElement));
        Assert.Equal(
            "sha256:5bf1214b177142690fb1d74308a6be4217fffe5679117a1cb1351db1cfb8677c",
            _hasher.ComputeSha256(first.RootElement));
        Assert.Equal(
            _hasher.ComputeSha256(first.RootElement),
            _hasher.ComputeSha256(second.RootElement));
    }

    [Fact]
    public void ComputeSha256_NormalizesEquivalentNumbers()
    {
        using var integral = JsonDocument.Parse("""{"amount":1}""");
        using var fractional = JsonDocument.Parse("""{"amount":1.0}""");
        using var trailingZero = JsonDocument.Parse("""{"amount":1.500}""");
        using var canonical = JsonDocument.Parse("""{"amount":1.5}""");

        Assert.Equal(_hasher.ComputeSha256(integral.RootElement), _hasher.ComputeSha256(fractional.RootElement));
        Assert.Equal(_hasher.ComputeSha256(trailingZero.RootElement), _hasher.ComputeSha256(canonical.RootElement));
    }

    [Fact]
    public void ComputeSha256_PreservesHighPrecisionDecimalStringDefaults()
    {
        using var first = JsonDocument.Parse("""
            {"fields":[{"field_id":"amount","type":"decimal","default":"12345678901234567890.123456789012345678"}]}
            """);
        using var second = JsonDocument.Parse("""
            {"fields":[{"default":"12345678901234567890.123456789012345678","type":"decimal","field_id":"amount"}]}
            """);

        Assert.Equal(
            """{"fields":[{"default":"12345678901234567890.123456789012345678","field_id":"amount","type":"decimal"}]}""",
            _hasher.Canonicalize(first.RootElement));
        Assert.Equal(_hasher.ComputeSha256(first.RootElement), _hasher.ComputeSha256(second.RootElement));
    }

    [Fact]
    public void Canonicalize_HandlesEmptyContainersAndScalars()
    {
        using var emptyObject = JsonDocument.Parse("{}");
        using var emptyArray = JsonDocument.Parse("[]");
        using var scalars = JsonDocument.Parse("""[true,false,null,"带\"引号\"的文本"]""");

        Assert.Equal("{}", _hasher.Canonicalize(emptyObject.RootElement));
        Assert.Equal("[]", _hasher.Canonicalize(emptyArray.RootElement));
        Assert.Equal("""[true,false,null,"带\"引号\"的文本"]""", _hasher.Canonicalize(scalars.RootElement));
    }

    [Theory]
    [InlineData("1e999")]
    [InlineData("-1e999")]
    [InlineData("""{"value":1e999}""")]
    [InlineData("""{"nested":[1e999]}""")]
    public void Canonicalize_RejectsNonFiniteNumbers(string json)
    {
        using var document = JsonDocument.Parse(json);

        var exception = Assert.Throws<ArgumentException>(() => _hasher.Canonicalize(document.RootElement));
        Assert.Contains("finite", exception.Message, StringComparison.OrdinalIgnoreCase);
    }
}
