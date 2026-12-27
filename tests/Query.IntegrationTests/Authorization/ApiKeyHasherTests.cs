using LowCodePlatform.Authorization.Infrastructure.Security;
using Xunit;

namespace LowCodePlatform.Query.IntegrationTests.Authorization;

public sealed class ApiKeyHasherTests
{
    [Fact]
    public void ComputeSha256Hex_MatchesKnownVector_AndIsLowercaseHex64()
    {
        var hash = ApiKeyHasher.ComputeSha256Hex("abc");

        Assert.Equal("ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad", hash);
        Assert.Equal(64, hash.Length);
        Assert.Equal(hash.ToLowerInvariant(), hash);
        Assert.Matches("^[0-9a-f]{64}$", hash);
    }

    [Fact]
    public void ComputeSha256Hex_IsDeterministic_AndDistinctForDifferentKeys()
    {
        const string rawKey = "sk-demo-0123456789abcdef";
        var first = ApiKeyHasher.ComputeSha256Hex(rawKey);
        var second = ApiKeyHasher.ComputeSha256Hex(rawKey);
        var other = ApiKeyHasher.ComputeSha256Hex(rawKey + "-x");

        Assert.Equal(first, second);
        Assert.NotEqual(first, other);
        Assert.DoesNotContain(rawKey, first, StringComparison.Ordinal);
    }

    [Fact]
    public void ComputeSha256Hex_RejectsEmptyOrWhitespaceKey()
    {
        Assert.Throws<ArgumentException>(() => ApiKeyHasher.ComputeSha256Hex(string.Empty));
        Assert.Throws<ArgumentException>(() => ApiKeyHasher.ComputeSha256Hex("   "));
    }
}
