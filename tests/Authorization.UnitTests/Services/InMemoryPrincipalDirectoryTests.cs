using LowCodePlatform.Authorization.Application.Services;
using LowCodePlatform.Authorization.Contracts;
using Xunit;

namespace LowCodePlatform.Authorization.UnitTests.Services;

public sealed class InMemoryPrincipalDirectoryTests
{
    private static readonly Guid PrincipalId = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid DepartmentId = Guid.Parse("22222222-2222-2222-2222-222222222222");
    private static readonly Guid OtherDepartmentId = Guid.Parse("44444444-4444-4444-4444-444444444444");
    private static readonly Guid ManagedDepartmentId = Guid.Parse("33333333-3333-3333-3333-333333333333");

    [Fact]
    public async Task GetByIdAsync_ReturnsRegisteredPrincipal()
    {
        var directory = new InMemoryPrincipalDirectory();
        directory.Register(CreatePrincipal());

        var found = await directory.GetByIdAsync(PrincipalId);

        Assert.NotNull(found);
        Assert.Equal(PrincipalId, found!.PrincipalId);
        Assert.Equal("alice", found.Username);
        Assert.Equal(DepartmentId, found.ActiveDepartmentId);
        Assert.Equal(["sales"], found.RoleCodes);
        Assert.Equal([ManagedDepartmentId], found.ManagedDepartmentIds);
    }

    [Fact]
    public async Task GetByIdAsync_UnknownPrincipal_ReturnsNull()
    {
        var directory = new InMemoryPrincipalDirectory();

        Assert.Null(await directory.GetByIdAsync(Guid.NewGuid()));
    }

    [Fact]
    public async Task FindByApiKeyHashAsync_FindsRegisteredKeyCaseInsensitively()
    {
        const string hash = "ABCDEF0123456789";
        var directory = new InMemoryPrincipalDirectory();
        directory.Register(CreatePrincipal(), hash);

        var found = await directory.FindByApiKeyHashAsync("  abcdef0123456789  ");

        Assert.NotNull(found);
        Assert.Equal(PrincipalId, found!.PrincipalId);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("not-registered")]
    public async Task FindByApiKeyHashAsync_UnknownOrEmptyHash_ReturnsNull(string hash)
    {
        var directory = new InMemoryPrincipalDirectory();
        directory.Register(CreatePrincipal(), "known-hash");

        Assert.Null(await directory.FindByApiKeyHashAsync(hash));
    }

    [Fact]
    public async Task Register_InactivePrincipal_IsReturnedWithInactiveFlag()
    {
        var directory = new InMemoryPrincipalDirectory();
        directory.Register(CreatePrincipal(isActive: false), "hash");

        var byId = await directory.GetByIdAsync(PrincipalId);
        var byKey = await directory.FindByApiKeyHashAsync("hash");

        Assert.NotNull(byId);
        Assert.False(byId!.IsActive);
        Assert.NotNull(byKey);
        Assert.False(byKey!.IsActive);
    }

    [Fact]
    public async Task Register_SameIdTwice_ReplacesPrincipal()
    {
        var directory = new InMemoryPrincipalDirectory();
        directory.Register(CreatePrincipal());
        directory.Register(CreatePrincipal(roleCodes: ["manager"]));

        var found = await directory.GetByIdAsync(PrincipalId);

        Assert.NotNull(found);
        Assert.Equal(["manager"], found!.RoleCodes);
    }

    [Fact]
    public async Task Register_CopiesCollections_SoCallerMutationDoesNotAffectDirectory()
    {
        var directory = new InMemoryPrincipalDirectory();
        var roles = new List<string> { "sales" };
        var managed = new List<Guid> { ManagedDepartmentId };
        var principal = CreatePrincipal(roleCodes: roles, managedDepartmentIds: managed);
        directory.Register(principal);

        roles.Add("manager");
        managed.Clear();

        var found = await directory.GetByIdAsync(PrincipalId);
        Assert.NotNull(found);
        Assert.Equal(["sales"], found!.RoleCodes);
        Assert.Equal([ManagedDepartmentId], found.ManagedDepartmentIds);
    }

    [Fact]
    public async Task RegisterApiKey_MapsHashToExistingPrincipal()
    {
        var directory = new InMemoryPrincipalDirectory();
        directory.Register(CreatePrincipal());
        directory.RegisterApiKey("another-hash", PrincipalId);

        var found = await directory.FindByApiKeyHashAsync("another-hash");

        Assert.NotNull(found);
        Assert.Equal(PrincipalId, found!.PrincipalId);
    }

    [Fact]
    public async Task RegisterApiKey_UnknownPrincipal_ReturnsNull()
    {
        var directory = new InMemoryPrincipalDirectory();
        directory.RegisterApiKey("orphan-hash", Guid.NewGuid());

        Assert.Null(await directory.FindByApiKeyHashAsync("orphan-hash"));
    }

    [Fact]
    public async Task Register_ConcurrentWrites_AreThreadSafe()
    {
        var directory = new InMemoryPrincipalDirectory();

        await Task.WhenAll(Enumerable.Range(0, 100).Select(index => Task.Run(() =>
        {
            var id = Guid.Parse($"00000000-0000-0000-0000-{index:D12}");
            directory.Register(CreatePrincipal(principalId: id), $"hash-{index}");
        })));

        for (var index = 0; index < 100; index++)
        {
            var found = await directory.FindByApiKeyHashAsync($"hash-{index}");
            Assert.NotNull(found);
        }
    }

    [Fact]
    public async Task NullArguments_ThrowExpectedExceptions()
    {
        var directory = new InMemoryPrincipalDirectory();

        Assert.Throws<ArgumentNullException>(() => directory.Register(null!));
        Assert.ThrowsAny<ArgumentException>(() => directory.RegisterApiKey("  ", PrincipalId));
        Assert.Null(await directory.FindByApiKeyHashAsync(null!));
    }

    [Fact]
    public async Task CanceledToken_ThrowsOperationCanceledException()
    {
        var directory = new InMemoryPrincipalDirectory();
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => directory.GetByIdAsync(PrincipalId, cancellationToken: cts.Token));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => directory.FindByApiKeyHashAsync("hash", cancellationToken: cts.Token));
    }

    [Fact]
    public async Task GetByIdAsync_RequestedDepartmentMember_SwitchesActiveDepartment()
    {
        var directory = new InMemoryPrincipalDirectory();
        directory.Register(CreatePrincipal());

        var found = await directory.GetByIdAsync(PrincipalId, OtherDepartmentId);

        Assert.NotNull(found);
        Assert.Equal(OtherDepartmentId, found!.ActiveDepartmentId);
        Assert.Equal(2, found.DepartmentMemberships.Count);
    }

    [Fact]
    public async Task GetByIdAsync_RequestedDepartmentNotMember_ThrowsDepartmentForbidden()
    {
        var directory = new InMemoryPrincipalDirectory();
        directory.Register(CreatePrincipal());

        var exception = await Assert.ThrowsAsync<AuthorizationException>(
            () => directory.GetByIdAsync(PrincipalId, Guid.NewGuid()));

        Assert.Equal(AuthorizationErrorCodes.DepartmentForbidden, exception.Code);
        Assert.Equal(403, exception.HttpStatusCode);
    }

    [Fact]
    public async Task GetByIdAsync_EmptyMembershipsCannotUseLegacyActiveDepartmentFallback()
    {
        var directory = new InMemoryPrincipalDirectory();
        directory.Register(CreatePrincipal() with { DepartmentMemberships = [] });

        var exception = await Assert.ThrowsAsync<AuthorizationException>(
            () => directory.GetByIdAsync(PrincipalId, DepartmentId));

        Assert.Equal(AuthorizationErrorCodes.DepartmentForbidden, exception.Code);
    }

    [Fact]
    public async Task GetByIdAsync_ExpiredMembershipCannotBeSelected()
    {
        var directory = new InMemoryPrincipalDirectory();
        directory.Register(CreatePrincipal() with
        {
            DepartmentMemberships = [new DepartmentMembership(DepartmentId, IsPrimary: true, ValidTo: DateTimeOffset.UtcNow.AddMinutes(-1))]
        });

        var exception = await Assert.ThrowsAsync<AuthorizationException>(
            () => directory.GetByIdAsync(PrincipalId, DepartmentId));

        Assert.Equal(AuthorizationErrorCodes.DepartmentForbidden, exception.Code);
    }

    [Fact]
    public async Task FindByApiKeyHashAsync_RequestedDepartmentNotMember_ThrowsDepartmentForbidden()
    {
        var directory = new InMemoryPrincipalDirectory();
        directory.Register(CreatePrincipal(), "hash");

        var exception = await Assert.ThrowsAsync<AuthorizationException>(
            () => directory.FindByApiKeyHashAsync("hash", Guid.NewGuid()));

        Assert.Equal(AuthorizationErrorCodes.DepartmentForbidden, exception.Code);
    }

    private static PrincipalContext CreatePrincipal(
        Guid? principalId = null,
        IReadOnlyList<string>? roleCodes = null,
        IReadOnlyList<Guid>? managedDepartmentIds = null,
        bool isActive = true) =>
        new(
            principalId ?? PrincipalId,
            "alice",
            "Alice",
            DepartmentId,
            roleCodes ?? ["sales"],
            managedDepartmentIds ?? [ManagedDepartmentId],
            isActive,
            [
                new DepartmentMembership(DepartmentId, IsPrimary: true),
                new DepartmentMembership(OtherDepartmentId)
            ]);
}
