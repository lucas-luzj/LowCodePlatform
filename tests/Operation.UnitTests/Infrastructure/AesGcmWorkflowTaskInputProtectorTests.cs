using System.Security.Cryptography;
using System.Text.Json;
using LowCodePlatform.Operation.Infrastructure.Security;
using Xunit;

namespace LowCodePlatform.Operation.UnitTests.Infrastructure;

public sealed class AesGcmWorkflowTaskInputProtectorTests
{
    private static readonly string Key = Convert.ToBase64String(
        Enumerable.Range(0, 32).Select(value => (byte)value).ToArray());

    [Fact]
    public void Protect_EncryptsSensitiveTaskInput_AndUnprotectRestoresIt()
    {
        var protector = new AesGcmWorkflowTaskInputProtector(Key);
        using var input = JsonDocument.Parse("""{"comment":"confidential salary review","approved":true}""");

        var protectedPayload = protector.Protect(input.RootElement, Guid.Parse("11111111-1111-1111-1111-111111111111"), Guid.Parse("22222222-2222-2222-2222-222222222222"));

        Assert.StartsWith("v1.", protectedPayload, StringComparison.Ordinal);
        Assert.DoesNotContain("confidential salary review", protectedPayload, StringComparison.Ordinal);
        using var restored = JsonDocument.Parse(protector.Unprotect(protectedPayload, Guid.Parse("11111111-1111-1111-1111-111111111111"), Guid.Parse("22222222-2222-2222-2222-222222222222")).GetRawText());
        Assert.Equal("confidential salary review", restored.RootElement.GetProperty("comment").GetString());
        Assert.True(restored.RootElement.GetProperty("approved").GetBoolean());
    }

    [Fact]
    public void Protect_UsesFreshNonceForEachEnvelope()
    {
        var protector = new AesGcmWorkflowTaskInputProtector(Key);
        using var input = JsonDocument.Parse("""{"value":"same"}""");

        var first = protector.Protect(input.RootElement);
        var second = protector.Protect(input.RootElement);

        Assert.NotEqual(first, second);
    }

    [Fact]
    public void Unprotect_RejectsTamperedCiphertext()
    {
        var protector = new AesGcmWorkflowTaskInputProtector(Key);
        using var input = JsonDocument.Parse("""{"value":"secret"}""");
        var protectedPayload = protector.Protect(input.RootElement);
        var tampered = protectedPayload[..^2] + (protectedPayload[^2] == 'A' ? "B" : "A") + protectedPayload[^1];

        Assert.Throws<CryptographicException>(() => protector.Unprotect(tampered, Guid.Parse("11111111-1111-1111-1111-111111111111"), Guid.Parse("22222222-2222-2222-2222-222222222222")));
    }

    [Fact]
    public void Protect_FailsClosedWhenEncryptionKeyIsMissing()
    {
        var protector = new AesGcmWorkflowTaskInputProtector(null);
        using var input = JsonDocument.Parse("""{}""");

        Assert.Throws<InvalidOperationException>(() => protector.Protect(input.RootElement));
    }
}
