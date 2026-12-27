using LowCodePlatform.Authorization.Application.Abstractions;
using LowCodePlatform.Authorization.Contracts;

namespace LowCodePlatform.Authorization.Application.Services;

/// <summary>
/// Thread-safe in-memory principal directory used by unit tests and local seed scenarios.
/// Inactive principals are returned as-is so the PDP can fail closed on <see cref="PrincipalContext.IsActive"/>.
/// </summary>
public sealed class InMemoryPrincipalDirectory : IPrincipalDirectory
{
    private readonly object _sync = new();
    private readonly Dictionary<Guid, PrincipalContext> _principals = new();
    private readonly Dictionary<string, Guid> _apiKeyIndex = new(StringComparer.OrdinalIgnoreCase);

    public void Register(PrincipalContext principal, string? apiKeySha256Hex = null)
    {
        ArgumentNullException.ThrowIfNull(principal);

        var copy = Copy(principal);
        lock (_sync)
        {
            _principals[copy.PrincipalId] = copy;
            if (!string.IsNullOrWhiteSpace(apiKeySha256Hex))
            {
                _apiKeyIndex[apiKeySha256Hex.Trim()] = copy.PrincipalId;
            }
        }
    }

    public void RegisterApiKey(string apiKeySha256Hex, Guid principalId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(apiKeySha256Hex);

        lock (_sync)
        {
            _apiKeyIndex[apiKeySha256Hex.Trim()] = principalId;
        }
    }

    public Task<PrincipalContext?> FindByApiKeyHashAsync(
        string apiKeySha256Hex,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (string.IsNullOrWhiteSpace(apiKeySha256Hex))
        {
            return Task.FromResult<PrincipalContext?>(null);
        }

        lock (_sync)
        {
            if (_apiKeyIndex.TryGetValue(apiKeySha256Hex.Trim(), out var principalId)
                && _principals.TryGetValue(principalId, out var principal))
            {
                return Task.FromResult<PrincipalContext?>(principal);
            }
        }

        return Task.FromResult<PrincipalContext?>(null);
    }

    public Task<PrincipalContext?> GetByIdAsync(Guid principalId, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        lock (_sync)
        {
            return Task.FromResult(_principals.TryGetValue(principalId, out var principal) ? principal : null);
        }
    }

    private static PrincipalContext Copy(PrincipalContext principal) =>
        new(
            principal.PrincipalId,
            principal.Username,
            principal.DisplayName,
            principal.DepartmentId,
            principal.RoleCodes?.ToArray() ?? [],
            principal.ManagedDepartmentIds?.ToArray() ?? [],
            principal.IsActive);
}
