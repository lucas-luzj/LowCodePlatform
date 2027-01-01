using LowCodePlatform.Authorization.Application.Abstractions;
using LowCodePlatform.Authorization.Contracts;

namespace LowCodePlatform.Authorization.Application.Services;

/// <summary>
/// Thread-safe in-memory policy store used by unit tests and local seed scenarios.
/// </summary>
public sealed class InMemoryAuthorizationPolicyStore : IAuthorizationPolicyStore
{
    private readonly object _sync = new();
    private readonly Dictionary<Guid, EntityAccessPolicy> _policies = new();
    private readonly Dictionary<Guid, long> _revisions = new();

    public Task<long> GetPolicyRevisionAsync(
        Guid applicationId,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_sync)
        {
            return Task.FromResult(_revisions.TryGetValue(applicationId, out var revision) ? revision : 0L);
        }
    }

    public Task<IReadOnlyList<EntityAccessPolicy>> ListPoliciesAsync(
        Guid applicationId,
        string entityCode,
        IReadOnlyCollection<string> roleCodes,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(roleCodes);
        cancellationToken.ThrowIfCancellationRequested();

        var roles = new HashSet<string>(
            roleCodes.Where(static role => !string.IsNullOrWhiteSpace(role)),
            StringComparer.OrdinalIgnoreCase);

        IReadOnlyList<EntityAccessPolicy> result;
        lock (_sync)
        {
            result = _policies.Values
                .Where(policy => policy.IsActive)
                .Where(policy => policy.ApplicationId == applicationId)
                .Where(policy => string.Equals(policy.EntityCode, entityCode, StringComparison.OrdinalIgnoreCase))
                .Where(policy => !string.IsNullOrWhiteSpace(policy.RoleCode) && roles.Contains(policy.RoleCode))
                .OrderByDescending(policy => policy.Priority)
                .ThenBy(policy => policy.Id)
                .ToArray();
        }

        return Task.FromResult(result);
    }

    public Task SavePolicyAsync(EntityAccessPolicy policy, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(policy);
        cancellationToken.ThrowIfCancellationRequested();
        FieldPolicyValidation.ValidateFieldPolicies(policy.FieldPolicies);

        lock (_sync)
        {
            _policies[policy.Id] = policy;
            _revisions[policy.ApplicationId] = _revisions.TryGetValue(policy.ApplicationId, out var revision)
                ? checked(revision + 1)
                : 1L;
        }

        return Task.CompletedTask;
    }
}
