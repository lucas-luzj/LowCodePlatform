using LowCodePlatform.Authorization.Application.Abstractions;
using LowCodePlatform.Authorization.Application.Services;
using LowCodePlatform.Authorization.Contracts;
using Xunit;

namespace LowCodePlatform.Authorization.UnitTests.Services;

public sealed class ComputedFieldAuthorizationCacheTests
{
    private static readonly Guid PrincipalId = Guid.Parse("11111111-1111-4111-8111-111111111111");
    private static readonly Guid ApplicationId = Guid.Parse("22222222-2222-4222-8222-222222222222");
    private static readonly Guid OtherApplicationId = Guid.Parse("33333333-3333-4333-8333-333333333333");

    [Fact]
    public void TryGet_ExpiresEntriesAfterConfiguredTtl()
    {
        var clock = new MutableTimeProvider(DateTimeOffset.Parse("2027-01-01T00:00:00Z"));
        var cache = new ComputedFieldAuthorizationCache(clock);
        var key = CreateKey();
        var decision = ComputedFieldAuthorizationDecision.Permit(1, [new ComputedFieldEntityRecordScope("sales_order", RecordScopeAst.All(), false)]);

        cache.Set(key, decision);
        Assert.True(cache.TryGet(key, out var hit));
        Assert.Same(decision, hit);

        clock.Advance(ComputedFieldAuthorizationCache.EntryTimeToLive + TimeSpan.FromMilliseconds(1));

        Assert.False(cache.TryGet(key, out var expired));
        Assert.Null(expired);
    }

    [Fact]
    public void Set_DoesNotCacheDeniedDecisions()
    {
        var cache = new ComputedFieldAuthorizationCache();
        var key = CreateKey();

        cache.Set(key, ComputedFieldAuthorizationDecision.Deny("COMPUTED_FIELD_DEPENDENCY_FORBIDDEN"));

        Assert.False(cache.TryGet(key, out _));
    }

    [Fact]
    public void InvalidateApplicationAndPrincipal_RemoveOnlyMatchingEntries()
    {
        var cache = new ComputedFieldAuthorizationCache();
        var decision = ComputedFieldAuthorizationDecision.Permit(1, [new ComputedFieldEntityRecordScope("sales_order", RecordScopeAst.All(), false)]);
        var principalKey = CreateKey();
        var otherApplicationKey = CreateKey(principalId: Guid.NewGuid(), applicationId: OtherApplicationId);
        var otherPrincipalKey = CreateKey(principalId: Guid.NewGuid());

        cache.Set(principalKey, decision);
        cache.Set(otherApplicationKey, decision);
        cache.Set(otherPrincipalKey, decision);

        cache.InvalidatePrincipal(PrincipalId);
        Assert.False(cache.TryGet(principalKey, out _));
        Assert.True(cache.TryGet(otherApplicationKey, out _));
        Assert.True(cache.TryGet(otherPrincipalKey, out _));

        cache.InvalidateApplication(OtherApplicationId);
        Assert.False(cache.TryGet(otherApplicationKey, out _));
        Assert.True(cache.TryGet(otherPrincipalKey, out _));

        cache.InvalidateAll();
        Assert.False(cache.TryGet(otherPrincipalKey, out _));
    }

    private static ComputedFieldAuthorizationCacheKey CreateKey(
        Guid? principalId = null,
        Guid? applicationId = null) =>
        new(
            principalId ?? PrincipalId,
            null,
            "role-hash",
            applicationId ?? ApplicationId,
            "sales_demo",
            "sales_order",
            "order_total",
            1,
            2,
            "2.0.0",
            "dependency-hash",
            1);

    private sealed class MutableTimeProvider(DateTimeOffset now) : TimeProvider
    {
        private DateTimeOffset _now = now;
        public override DateTimeOffset GetUtcNow() => _now;
        public void Advance(TimeSpan duration) => _now = _now.Add(duration);
    }
}
