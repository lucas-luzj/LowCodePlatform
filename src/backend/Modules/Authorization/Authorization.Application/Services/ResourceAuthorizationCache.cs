using System.Collections.Concurrent;
using LowCodePlatform.Authorization.Application.Abstractions;
using LowCodePlatform.Authorization.Contracts;

namespace LowCodePlatform.Authorization.Application.Services;

/// <summary>
/// Thread-safe in-memory decision cache keyed by principal, active department, role revision,
/// resource, action, and authoritative policy revision. Indeterminate decisions are never cached.
/// </summary>
public sealed class ResourceAuthorizationCache : IResourceAuthorizationCache
{
    private readonly ConcurrentDictionary<ResourceAuthorizationCacheKey, ResourceAuthorizationDecision> _entries = new();

    public bool TryGet(ResourceAuthorizationCacheKey key, out ResourceAuthorizationDecision? decision)
    {
        if (_entries.TryGetValue(key, out var cached)
            && cached.Decision != AuthorizationDecisionType.Indeterminate)
        {
            decision = cached;
            return true;
        }

        decision = null;
        return false;
    }

    public void Set(ResourceAuthorizationCacheKey key, ResourceAuthorizationDecision decision)
    {
        ArgumentNullException.ThrowIfNull(decision);

        if (decision.Decision == AuthorizationDecisionType.Indeterminate)
        {
            return;
        }

        _entries[key] = decision;
    }

    public void InvalidateApplication(Guid applicationId)
    {
        foreach (var key in _entries.Keys)
        {
            if (key.ApplicationId == applicationId)
            {
                _entries.TryRemove(key, out _);
            }
        }
    }

    public void InvalidatePrincipal(Guid principalId)
    {
        foreach (var key in _entries.Keys)
        {
            if (key.PrincipalId == principalId)
            {
                _entries.TryRemove(key, out _);
            }
        }
    }

    public void InvalidateAll()
    {
        _entries.Clear();
    }
}
