using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using LowCodePlatform.Operation.Application.Abstractions;

namespace LowCodePlatform.Operation.Infrastructure.Security;

/// <summary>
/// AES-256-GCM envelope for workflow task input stored in Outbox JSON. The key must be
/// supplied through secret configuration; there is deliberately no development fallback.
/// </summary>
public sealed class AesGcmWorkflowTaskInputProtector : IWorkflowTaskInputProtector
{
    private const string EnvelopePrefix = "v1.";
    private const int NonceSize = 12;
    private const int TagSize = 16;
    private static readonly byte[] AssociatedDataPrefix = Encoding.UTF8.GetBytes("LowCodePlatform.WorkflowTaskInput.v1|");
    private readonly byte[]? _key;

    public AesGcmWorkflowTaskInputProtector(string? base64Key)
    {
        if (string.IsNullOrWhiteSpace(base64Key))
            return;

        try
        {
            _key = Convert.FromBase64String(base64Key);
        }
        catch (FormatException exception)
        {
            throw new InvalidOperationException("WorkflowTaskInputEncryption:Key must be a base64-encoded 256-bit key.", exception);
        }

        if (_key.Length != 32)
            throw new InvalidOperationException("WorkflowTaskInputEncryption:Key must decode to exactly 32 bytes.");
    }

    public string Protect(JsonElement input, Guid applicationId, Guid operationExecutionId)
    {
        if (input.ValueKind != JsonValueKind.Object)
            throw new ArgumentException("Workflow task input must be a JSON object.", nameof(input));

        var key = RequireKey();
        var plaintext = Encoding.UTF8.GetBytes(input.GetRawText());
        var nonce = RandomNumberGenerator.GetBytes(NonceSize);
        var ciphertext = new byte[plaintext.Length];
        var tag = new byte[TagSize];

        using (var aes = new AesGcm(key, TagSize))
            aes.Encrypt(nonce, plaintext, ciphertext, tag, BuildAssociatedData(applicationId, operationExecutionId));

        var envelope = new byte[NonceSize + TagSize + ciphertext.Length];
        Buffer.BlockCopy(nonce, 0, envelope, 0, NonceSize);
        Buffer.BlockCopy(tag, 0, envelope, NonceSize, TagSize);
        Buffer.BlockCopy(ciphertext, 0, envelope, NonceSize + TagSize, ciphertext.Length);
        return EnvelopePrefix + Convert.ToBase64String(envelope);
    }

    public JsonElement Unprotect(string protectedPayload, Guid applicationId, Guid operationExecutionId)
    {
        if (string.IsNullOrWhiteSpace(protectedPayload)
            || !protectedPayload.StartsWith(EnvelopePrefix, StringComparison.Ordinal))
            throw new CryptographicException("Workflow task input envelope version is invalid.");

        byte[] envelope;
        try
        {
            envelope = Convert.FromBase64String(protectedPayload[EnvelopePrefix.Length..]);
        }
        catch (FormatException exception)
        {
            throw new CryptographicException("Workflow task input envelope encoding is invalid.", exception);
        }

        if (envelope.Length < NonceSize + TagSize)
            throw new CryptographicException("Workflow task input envelope is truncated.");

        var key = RequireKey();
        var nonce = envelope.AsSpan(0, NonceSize);
        var tag = envelope.AsSpan(NonceSize, TagSize);
        var ciphertext = envelope.AsSpan(NonceSize + TagSize);
        var plaintext = new byte[ciphertext.Length];

        using (var aes = new AesGcm(key, TagSize))
            aes.Decrypt(nonce, ciphertext, tag, plaintext, BuildAssociatedData(applicationId, operationExecutionId));

        using var document = JsonDocument.Parse(plaintext);
        if (document.RootElement.ValueKind != JsonValueKind.Object)
            throw new CryptographicException("Decrypted workflow task input is not a JSON object.");
        return document.RootElement.Clone();
    }

    private static byte[] BuildAssociatedData(Guid applicationId, Guid operationExecutionId)
    {
        if (applicationId == Guid.Empty || operationExecutionId == Guid.Empty)
            throw new ArgumentException("Workflow task input protection requires stable application and execution identities.");
        var identity = Encoding.UTF8.GetBytes(
            applicationId.ToString("D") + "|" + operationExecutionId.ToString("D"));
        var associatedData = new byte[AssociatedDataPrefix.Length + identity.Length];
        Buffer.BlockCopy(AssociatedDataPrefix, 0, associatedData, 0, AssociatedDataPrefix.Length);
        Buffer.BlockCopy(identity, 0, associatedData, AssociatedDataPrefix.Length, identity.Length);
        return associatedData;
    }

    private byte[] RequireKey() =>
        _key ?? throw new InvalidOperationException(
            "WorkflowTaskInputEncryption:Key is required before workflow task completion input can be persisted.");
}
