using LowCodePlatform.Authorization.Application.Services;
using LowCodePlatform.Authorization.Contracts;
using Xunit;

namespace LowCodePlatform.Authorization.UnitTests.Services;

public sealed class InMemoryAuthorizationPolicyStoreTests
{
    private static readonly Guid AppId = Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa");
    private static readonly Guid OtherAppId = Guid.Parse("bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb");

    [Fact]
    public async Task ListPoliciesAsync_FiltersByApplicationEntityRoleAndActiveFlag()
    {
        var store = new InMemoryAuthorizationPolicyStore();
        var matching = CreatePolicy("sales", "permit", isActive: true);
        await store.SavePolicyAsync(matching);
        await store.SavePolicyAsync(CreatePolicy("sales", "permit", applicationId: OtherAppId));
        await store.SavePolicyAsync(CreatePolicy("sales", "permit", entityCode: "customer"));
        await store.SavePolicyAsync(CreatePolicy("manager", "permit"));
        await store.SavePolicyAsync(CreatePolicy("sales", "permit", isActive: false));

        var result = await store.ListPoliciesAsync(AppId, "order", ["sales"]);

        var policy = Assert.Single(result);
        Assert.Equal(matching.Id, policy.Id);
    }

    [Fact]
    public async Task ListPoliciesAsync_RoleMatchingIsCaseInsensitive()
    {
        var store = new InMemoryAuthorizationPolicyStore();
        await store.SavePolicyAsync(CreatePolicy("SalesRep", "permit"));

        var result = await store.ListPoliciesAsync(AppId, "order", ["salesrep"]);

        Assert.Single(result);
    }

    [Fact]
    public async Task ListPoliciesAsync_NoRoleMatches_ReturnsEmpty()
    {
        var store = new InMemoryAuthorizationPolicyStore();
        await store.SavePolicyAsync(CreatePolicy("sales", "permit"));

        var result = await store.ListPoliciesAsync(AppId, "order", ["manager"]);

        Assert.Empty(result);
    }

    [Fact]
    public async Task GetPolicyRevisionAsync_IncrementsPerApplicationOnEveryMutation()
    {
        var store = new InMemoryAuthorizationPolicyStore();
        Assert.Equal(0L, await store.GetPolicyRevisionAsync(AppId));
        Assert.Equal(0L, await store.GetPolicyRevisionAsync(OtherAppId));

        var first = CreatePolicy("sales", "permit");
        await store.SavePolicyAsync(first);
        Assert.Equal(1L, await store.GetPolicyRevisionAsync(AppId));
        Assert.Equal(0L, await store.GetPolicyRevisionAsync(OtherAppId));

        await store.SavePolicyAsync(first with { Effect = "deny" });
        Assert.Equal(2L, await store.GetPolicyRevisionAsync(AppId));

        await store.SavePolicyAsync(CreatePolicy("manager", "permit", applicationId: OtherAppId));
        Assert.Equal(2L, await store.GetPolicyRevisionAsync(AppId));
        Assert.Equal(1L, await store.GetPolicyRevisionAsync(OtherAppId));
    }

    [Fact]
    public async Task SavePolicyAsync_SameId_Upserts()
    {
        var store = new InMemoryAuthorizationPolicyStore();
        var policy = CreatePolicy("sales", "permit");
        await store.SavePolicyAsync(policy);
        await store.SavePolicyAsync(policy with { Effect = "deny" });

        var result = await store.ListPoliciesAsync(AppId, "order", ["sales"]);

        var stored = Assert.Single(result);
        Assert.Equal("deny", stored.Effect);
    }

    [Fact]
    public async Task ListPoliciesAsync_OrdersByPriorityDescendingThenId()
    {
        var store = new InMemoryAuthorizationPolicyStore();
        var low = CreatePolicy("sales", "permit", priority: 10, id: Guid.Parse("00000000-0000-0000-0000-000000000001"));
        var highA = CreatePolicy("sales", "permit", priority: 200, id: Guid.Parse("00000000-0000-0000-0000-000000000003"));
        var highB = CreatePolicy("sales", "permit", priority: 200, id: Guid.Parse("00000000-0000-0000-0000-000000000002"));
        await store.SavePolicyAsync(low);
        await store.SavePolicyAsync(highA);
        await store.SavePolicyAsync(highB);

        var result = await store.ListPoliciesAsync(AppId, "order", ["sales"]);

        Assert.Equal([highB.Id, highA.Id, low.Id], result.Select(policy => policy.Id));
    }

    [Fact]
    public async Task SavePolicyAsync_ConcurrentWrites_AreThreadSafe()
    {
        var store = new InMemoryAuthorizationPolicyStore();

        await Task.WhenAll(Enumerable.Range(0, 100).Select(index => Task.Run(async () =>
        {
            var policy = CreatePolicy("sales", "permit", id: Guid.Parse($"00000000-0000-0000-0000-{index:D12}"));
            await store.SavePolicyAsync(policy);
        })));

        var result = await store.ListPoliciesAsync(AppId, "order", ["sales"]);

        Assert.Equal(100, result.Count);
    }

    [Fact]
    public async Task ListPoliciesAsync_WithNullRoleCodes_ThrowsArgumentNullException()
    {
        var store = new InMemoryAuthorizationPolicyStore();

        await Assert.ThrowsAsync<ArgumentNullException>(
            () => store.ListPoliciesAsync(AppId, "order", null!));
    }

    [Fact]
    public async Task SavePolicyAsync_WithNullPolicy_ThrowsArgumentNullException()
    {
        var store = new InMemoryAuthorizationPolicyStore();

        await Assert.ThrowsAsync<ArgumentNullException>(() => store.SavePolicyAsync(null!));
    }

    [Fact]
    public async Task CanceledToken_ThrowsOperationCanceledException()
    {
        var store = new InMemoryAuthorizationPolicyStore();
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => store.ListPoliciesAsync(AppId, "order", ["sales"], cts.Token));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => store.SavePolicyAsync(CreatePolicy("sales", "permit"), cts.Token));
    }

    private static EntityAccessPolicy CreatePolicy(
        string roleCode,
        string effect,
        Guid? applicationId = null,
        string entityCode = "order",
        int priority = 100,
        bool isActive = true,
        Guid? id = null) =>
        new(
            id ?? Guid.NewGuid(),
            applicationId ?? AppId,
            entityCode,
            roleCode,
            effect,
            RecordScopeAst.OwnedBySelf(),
            new Dictionary<string, FieldPolicyRule>(StringComparer.Ordinal),
            AllowAggregate: false,
            Priority: priority,
            IsActive: isActive);
}
