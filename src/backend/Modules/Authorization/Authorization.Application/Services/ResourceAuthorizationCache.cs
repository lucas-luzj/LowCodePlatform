using LowCodePlatform.Authorization.Application.Abstractions;
using LowCodePlatform.Authorization.Contracts;

namespace LowCodePlatform.Authorization.Application.Services;

/// <summary>
/// Bounded, expiring in-memory decision cache keyed by principal, active department, role
/// revision, resource, action, and authoritative policy revision. Indeterminate decisions are
/// never cached. Expiration bounds stale entries after policy or resource churn; capacity bounds
/// memory use even when authenticated callers request unbounded distinct resource identifiers.
/// </summary>
public sealed class ResourceAuthorizationCache : IResourceAuthorizationCache
{
    public const int MaximumEntries = 10_000;
    public static readonly TimeSpan EntryTimeToLive = TimeSpan.FromMinutes(2);

    private readonly object _gate = new();
    private readonly Dictionary<ResourceAuthorizationCacheKey, CacheEntry> _entries = [];
    private readonly TimeProvider _timeProvider;

    public ResourceAuthorizationCache(TimeProvider? timeProvider = null)
    {
        // Preserve source compatibility for existing tests and callers while production DI
        // supplies the shared system clock for deterministic expiration behavior.
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    public bool TryGet(ResourceAuthorizationCacheKey key, out ResourceAuthorizationDecision? decision)
    {
        var now = _timeProvider.GetUtcNow();
        lock (_gate)
        {
            if (_entries.TryGetValue(key, out var cached))
            {
                if (cached.ExpiresAt > now
                    && cached.Decision.Decision != AuthorizationDecisionType.Indeterminate)
                {
                    decision = cached.Decision;
                    return true;
                }

                _entries.Remove(key);
            }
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

        var now = _timeProvider.GetUtcNow();
        lock (_gate)
        {
            RemoveExpiredEntries(now);

            if (!_entries.ContainsKey(key) && _entries.Count >= MaximumEntries)
            {
                // Evict the entry closest to expiry (the oldest inserted under a fixed TTL).
                // This path is only reached at capacity, so the bounded O(n) scan is rare.
                var oldest = _entries.MinBy(static pair => pair.Value.ExpiresAt);
                if (!oldest.Equals(default(KeyValuePair<ResourceAuthorizationCacheKey, CacheEntry>)))
                {
                    _entries.Remove(oldest.Key);
                }
            }

            _entries[key] = new CacheEntry(decision, now.Add(EntryTimeToLive));
        }
    }

    public void InvalidateApplication(Guid applicationId)
    {
        lock (_gate)
        {
            foreach (var key in _entries.Keys.Where(key => key.ApplicationId == applicationId).ToArray())
            {
                _entries.Remove(key);
            }
        }
    }

    public void InvalidatePrincipal(Guid principalId)
    {
        lock (_gate)
        {
            foreach (var key in _entries.Keys.Where(key => key.PrincipalId == principalId).ToArray())
            {
                _entries.Remove(key);
            }
        }
    }

    public void InvalidateAll()
    {
        lock (_gate)
        {
            _entries.Clear();
        }
    }

    private void RemoveExpiredEntries(DateTimeOffset now)
    {
        foreach (var key in _entries
                     .Where(pair => pair.Value.ExpiresAt <= now)
                     .Select(pair => pair.Key)
                     .ToArray())
        {
            _entries.Remove(key);
        }
    }

    private sealed record CacheEntry(
        ResourceAuthorizationDecision Decision,
        DateTimeOffset ExpiresAt);
}
