using System.Security.Cryptography;
using System.Text;

namespace LowCodePlatform.Api.Auth;

/// <summary>
/// Startup security guards. Production deployments must explicitly provide high-entropy
/// bootstrap Admin API key and query cursor signing key; weak/default/placeholder values fail
/// fast instead of silently weakening authentication or cursor integrity. Non-production
/// environments remain fail-closed for authentication (missing Admin key rejects requests) and
/// fall back to a process-ephemeral random cursor signing key for local development.
/// </summary>
public static class StartupSecurityValidator
{
    public const int MinimumAdminKeyLength = 32;
    public const int MinimumCursorKeyBytes = 32;

    private static readonly HashSet<string> WeakAdminKeys = new(StringComparer.OrdinalIgnoreCase)
    {
        "admin",
        "admin-key",
        "changeme",
        "change-me",
        "change_me",
        "secret",
        "password",
        "default",
        "test-admin-api-key",
        "runtime-test-admin-key",
        "query-test-admin-key",
        "query-contract-test-key",
        "runtime-openapi-test-key"
    };

    public static void Validate(IConfiguration configuration, IHostEnvironment environment)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        ArgumentNullException.ThrowIfNull(environment);

        if (!environment.IsProduction())
        {
            return;
        }

        var adminKey = ResolveAdminKey(configuration);
        if (string.IsNullOrWhiteSpace(adminKey)
            || adminKey.Length < MinimumAdminKeyLength
            || WeakAdminKeys.Contains(adminKey.Trim())
            || adminKey.Distinct().Count() < 8)
        {
            throw new InvalidOperationException(
                $"Production requires Admin:ApiKey (or ADMIN_API_KEY) with at least {MinimumAdminKeyLength} characters of high-entropy secret. " +
                "The shared Admin API key is a bootstrap/operations credential only and must not use a default, placeholder or low-entropy value.");
        }

        var cursorKey = ResolveCursorKey(configuration);
        if (string.IsNullOrWhiteSpace(cursorKey)
            || Encoding.UTF8.GetByteCount(cursorKey) < MinimumCursorKeyBytes
            || cursorKey.Distinct().Count() < 8)
        {
            throw new InvalidOperationException(
                $"Production requires Query:CursorSigningKey (or QUERY_CURSOR_SIGNING_KEY) with at least {MinimumCursorKeyBytes} bytes of high-entropy secret.");
        }
    }

    public static byte[] ResolveCursorSigningKey(IConfiguration configuration, IHostEnvironment environment)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        ArgumentNullException.ThrowIfNull(environment);

        var raw = ResolveCursorKey(configuration);
        if (!string.IsNullOrWhiteSpace(raw))
        {
            var bytes = Encoding.UTF8.GetBytes(raw);
            if (bytes.Length >= MinimumCursorKeyBytes)
            {
                return bytes;
            }
        }

        if (environment.IsProduction())
        {
            throw new InvalidOperationException(
                $"Production requires Query:CursorSigningKey (or QUERY_CURSOR_SIGNING_KEY) with at least {MinimumCursorKeyBytes} bytes of high-entropy secret.");
        }

        // Local development/test fallback: random per-process key. Cursors issued by another
        // process/instance will not validate, which is intentional for an unconfigured dev host.
        return RandomNumberGenerator.GetBytes(MinimumCursorKeyBytes);
    }

    public static string? ResolveAdminKey(IConfiguration configuration)
    {
        var key = configuration["Admin:ApiKey"];
        if (string.IsNullOrWhiteSpace(key))
        {
            key = configuration["ADMIN_API_KEY"];
        }

        return string.IsNullOrWhiteSpace(key) ? null : key;
    }

    public static string? ResolveCursorKey(IConfiguration configuration)
    {
        var key = configuration["Query:CursorSigningKey"];
        if (string.IsNullOrWhiteSpace(key))
        {
            key = configuration["QUERY_CURSOR_SIGNING_KEY"];
        }

        return string.IsNullOrWhiteSpace(key) ? null : key;
    }
}
