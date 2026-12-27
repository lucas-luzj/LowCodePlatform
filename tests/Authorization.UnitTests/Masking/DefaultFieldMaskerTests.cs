using LowCodePlatform.Authorization.Application.Services;
using Xunit;

namespace LowCodePlatform.Authorization.UnitTests.Masking;

public sealed class DefaultFieldMaskerTests
{
    private readonly DefaultFieldMasker _masker = new();

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public void Mask_EmptyOrNull_ReturnsEmptyForEveryStrategy(string? value)
    {
        Assert.Equal(string.Empty, _masker.Mask(value));
        Assert.Equal(string.Empty, _masker.Mask(value, "default"));
        Assert.Equal(string.Empty, _masker.Mask(value, "phone"));
        Assert.Equal(string.Empty, _masker.Mask(value, "email"));
        Assert.Equal(string.Empty, _masker.Mask(value, "full"));
    }

    [Theory]
    [InlineData("a", "*")]
    [InlineData("ab", "**")]
    [InlineData("abc", "a*c")]
    [InlineData("abcdef", "a****f")]
    [InlineData("张三丰", "张*丰")]
    public void Mask_DefaultStrategy_KeepsFirstAndLastCharacters(string value, string expected)
    {
        Assert.Equal(expected, _masker.Mask(value));
        Assert.Equal(expected, _masker.Mask(value, "default"));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void Mask_MissingStrategy_FallsBackToDefault(string? strategy)
    {
        Assert.Equal("a****f", _masker.Mask("abcdef", strategy));
    }

    [Theory]
    [InlineData("unknown")]
    [InlineData("PHONE_XX")]
    [InlineData("DEFAULT")]
    public void Mask_UnknownStrategy_FallsBackToDefaultAndNeverReturnsRawValue(string strategy)
    {
        var result = _masker.Mask("13812340000", strategy);

        Assert.NotEqual("13812340000", result);
        Assert.Equal("1*********0", result);
    }

    [Fact]
    public void Mask_PhoneStrategy_MasksMiddleDigits()
    {
        Assert.Equal("138****0000", _masker.Mask("13812340000", "phone"));
        Assert.Equal("138****0000", _masker.Mask("13812340000", " PHONE "));
    }

    [Theory]
    [InlineData("1234567", "*******")]
    [InlineData("123456", "******")]
    [InlineData("12345678", "123****5678")]
    public void Mask_PhoneStrategy_ShortOrBoundaryValues(string value, string expected)
    {
        Assert.Equal(expected, _masker.Mask(value, "phone"));
    }

    [Theory]
    [InlineData("alice@example.com", "a***@example.com")]
    [InlineData("a@b.com", "a***@b.com")]
    [InlineData("user.name+tag@corp.example.org", "u***@corp.example.org")]
    public void Mask_EmailStrategy_KeepsFirstCharacterAndDomain(string value, string expected)
    {
        Assert.Equal(expected, _masker.Mask(value, "email"));
    }

    [Theory]
    [InlineData("no-at-sign", "**********")]
    [InlineData("@domain.com", "***********")]
    [InlineData("alice@", "******")]
    public void Mask_EmailStrategy_MalformedEmail_FullyMasked(string value, string expected)
    {
        Assert.Equal(expected, _masker.Mask(value, "email"));
    }

    [Theory]
    [InlineData("secret", "******")]
    [InlineData("x", "*")]
    [InlineData("张三丰", "***")]
    public void Mask_FullStrategy_ReturnsOnlyAsterisks(string value, string expected)
    {
        Assert.Equal(expected, _masker.Mask(value, "full"));
    }

    [Fact]
    public void Mask_DefaultStrategy_NeverContainsOriginalWhenLongEnough()
    {
        const string value = "sensitive-value-123";

        var masked = _masker.Mask(value, "default");

        Assert.DoesNotContain(value, masked);
        Assert.Equal("s*****************3", masked);
    }
}
