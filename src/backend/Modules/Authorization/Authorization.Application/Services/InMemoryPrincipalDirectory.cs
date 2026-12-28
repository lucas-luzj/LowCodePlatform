using LowCodePlatform.Authorization.Application.Abstractions;
using LowCodePlatform.Authorization.Contracts;

namespace LowCodePlatform.Authorization.Application.Services;

/// <summary>
/// Thread-safe in-memory principal directory used by unit tests and local seed scenarios.
/// Inactive principals are returned as-is so the PDP can fail closed on <see cref="PrincipalContext.IsActive"/>.
/// Requested active departments are validated against the principal's memberships using the same
/// fail-closed semantics as the PostgreSQL directory.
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
        Guid? requestedDepartmentId = null,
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
                return Task.FromResult<PrincipalContext?>(ResolveActiveDepartment(principal, requestedDepartmentId));
            }
        }

        return Task.FromResult<PrincipalContext?>(null);
    }

    public Task<PrincipalContext?> GetByIdAsync(
        Guid principalId,
        Guid? requestedDepartmentId = null,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        lock (_sync)
        {
            return Task.FromResult(_principals.TryGetValue(principalId, out var principal)
                ? ResolveActiveDepartment(principal, requestedDepartmentId)
                : null);
        }
    }

    private static PrincipalContext ResolveActiveDepartment(PrincipalContext principal, Guid? requestedDepartmentId)
    {
        if (requestedDepartmentId is not { } requested)
        {
            return principal;
        }

        var isMember = principal.DepartmentMemberships.Any(membership => membership.DepartmentId == requested)
            || (principal.DepartmentMemberships.Count == 0 && principal.ActiveDepartmentId == requested);
        if (!isMember)
        {
            throw AuthorizationException.Forbidden(
                AuthorizationErrorCodes.DepartmentForbidden,
                $"Department '{requested:D}' is not an active membership of principal '{principal.PrincipalId:D}'.");
        }

        return principal with { ActiveDepartmentId = requested };
    }

    private static PrincipalContext Copy(PrincipalContext principal) =>
        new(
            principal.PrincipalId,
            principal.Username,
            principal.DisplayName,
            principal.ActiveDepartmentId,
            principal.RoleCodes?.ToArray() ?? [],
            principal.ManagedDepartmentIds?.ToArray() ?? [],
            principal.IsActive,
            principal.DepartmentMemberships.Select(static membership => membership with { }).ToArray(),
            principal.IsBootstrapCredential);
}
