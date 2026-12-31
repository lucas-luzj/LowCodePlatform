using LowCodePlatform.Authorization.Application.Abstractions;
using LowCodePlatform.Authorization.Application.Services;
using LowCodePlatform.Authorization.Contracts;
using Xunit;

namespace LowCodePlatform.Authorization.UnitTests.Services;

public sealed class ResourceAuthorizationCacheTests
{
    private static readonly Guid PrincipalId = Guid.Parse("11111111-1111-4111-8111-111111111111");
    private static readonly Guid ApplicationId = Guid.Parse("22222222-2222-4222-8222-222222222222");

    [Fact]
    public void TryGet_ExpiresEntriesAfterConfiguredTtl()
    {
        var clock = new MutableTimeProvider(DateTimeOffset.Parse("2026-12-31T00:00:00Z"));
        var cache = new ResourceAuthorizationCache(clock);
        var key = CreateKey("orders");
        var decision = ResourceAuthorizationDecision.Permit(policyRevision: 1);

        cache.Set(key, decision);
        Assert.True(cache.TryGet(key, out var hit));
        Assert.Same(decision, hit);

        clock.Advance(ResourceAuthorizationCache.EntryTimeToLive + TimeSpan.FromMilliseconds(1));

        Assert.False(cache.TryGet(key, out var expired));
        Assert.Null(expired);
    }

    [Fact]
    public void Set_EnforcesMaximumCapacityAndEvictsOldestEntry()
    {
        var clock = new MutableTimeProvider(DateTimeOffset.Parse("2026-12-31T00:00:00Z"));
        var cache = new ResourceAuthorizationCache(clock);
        var decision = ResourceAuthorizationDecision.Permit(policyRevision: 1);

        for (var i = 0; i < ResourceAuthorizationCache.MaximumEntries + 1; i++)
        {
            cache.Set(CreateKey($"resource_{i:D5}"), decision);
            clock.Advance(TimeSpan.FromTicks(1));
        }

        Assert.False(cache.TryGet(CreateKey("resource_00000"), out _));
        Assert.True(cache.TryGet(
            CreateKey($"resource_{ResourceAuthorizationCache.MaximumEntries:D5}"),
            out _));
    }

    [Fact]
    public void Set_DoesNotCacheIndeterminateDecisions()
    {
        var cache = new ResourceAuthorizationCache(TimeProvider.System);
        var key = CreateKey("orders");

        cache.Set(key, ResourceAuthorizationDecision.Indeterminate("POLICY_STORE_UNAVAILABLE"));

        Assert.False(cache.TryGet(key, out _));
    }

    private static ResourceAuthorizationCacheKey CreateKey(string resourceId) =>
        new(
            PrincipalId,
            null,
            "role-revision",
            ApplicationId,
            AuthorizationContractConstants.ResourceTypePage,
            resourceId,
            AuthorizationContractConstants.ActionRead,
            1);

    private sealed class MutableTimeProvider(DateTimeOffset now) : TimeProvider
    {
        private DateTimeOffset _now = now;

        public override DateTimeOffset GetUtcNow() => _now;

        public void Advance(TimeSpan duration) => _now = _now.Add(duration);
    }
}
