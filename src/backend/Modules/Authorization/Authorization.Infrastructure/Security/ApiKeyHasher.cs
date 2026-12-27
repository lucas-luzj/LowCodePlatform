using System.Security.Cryptography;
using System.Text;

namespace LowCodePlatform.Authorization.Infrastructure.Security;

/// <summary>
/// Computes the deterministic SHA-256 hex digest used as the only persisted representation
/// of an API key. Plaintext API keys must never be stored, logged or returned.
/// </summary>
public static class ApiKeyHasher
{
    public const int HexLength = 64;

    /// <summary>
    /// Computes the lowercase 64-character SHA-256 hex digest of a raw API key.
    /// </summary>
    public static string ComputeSha256Hex(string rawKey)
    {
        if (string.IsNullOrWhiteSpace(rawKey))
        {
            throw new ArgumentException("API key must not be empty.", nameof(rawKey));
        }

        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(rawKey));
        return Convert.ToHexStringLower(hash);
    }
}
