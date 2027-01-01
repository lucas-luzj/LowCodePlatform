using LowCodePlatform.Authorization.Application.Abstractions;

namespace LowCodePlatform.Authorization.Application.Services;

/// <summary>
/// Bounded TTL cache for A3 computed-field authorization decisions. Entries are partitioned by
/// the complete principal/department/role/application/definition/engine/dependency/policy identity.
/// Indeterminate decisions are never cached; policy revision is part of the key, so committed
/// mutations naturally make all previous entries unreachable.
/// </summary>
public sealed class ComputedFieldAuthorizationCache : IComputedFieldAuthorizationCache
{
    public const int MaximumEntries = 10_000;
    public static readonly TimeSpan EntryTimeToLive = TimeSpan.FromMinutes(2);

    private readonly object _gate = new();
    private readonly Dictionary<ComputedFieldAuthorizationCacheKey, CacheEntry> _entries = [];
    private readonly TimeProvider _timeProvider;

    public ComputedFieldAuthorizationCache(TimeProvider? timeProvider = null)
    {
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    public bool TryGet(
        ComputedFieldAuthorizationCacheKey key,
        out ComputedFieldAuthorizationDecision? decision)
    {
        var now = _timeProvider.GetUtcNow();
        lock (_gate)
        {
            if (_entries.TryGetValue(key, out var entry))
            {
                if (entry.ExpiresAt > now)
                {
                    decision = entry.Decision;
                    return true;
                }

                _entries.Remove(key);
            }
        }

        decision = null;
        return false;
    }

    public void Set(
        ComputedFieldAuthorizationCacheKey key,
        ComputedFieldAuthorizationDecision decision)
    {
        ArgumentNullException.ThrowIfNull(decision);
        if (!decision.Allowed)
        {
            return;
        }

        var now = _timeProvider.GetUtcNow();
        lock (_gate)
        {
            RemoveExpired(now);
            if (!_entries.ContainsKey(key) && _entries.Count >= MaximumEntries)
            {
                var oldest = _entries.MinBy(static pair => pair.Value.ExpiresAt);
                if (!oldest.Equals(default(KeyValuePair<ComputedFieldAuthorizationCacheKey, CacheEntry>)))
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

    private void RemoveExpired(DateTimeOffset now)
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
        ComputedFieldAuthorizationDecision Decision,
        DateTimeOffset ExpiresAt);
}
