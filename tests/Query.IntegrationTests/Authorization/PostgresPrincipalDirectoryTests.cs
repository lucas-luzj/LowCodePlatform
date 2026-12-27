using LowCodePlatform.Authorization.Contracts;
using LowCodePlatform.Authorization.Infrastructure.Security;
using LowCodePlatform.Query.IntegrationTests.Support;
using Xunit;

namespace LowCodePlatform.Query.IntegrationTests.Authorization;

public sealed class PostgresPrincipalDirectoryTests : IAsyncLifetime
{
    private readonly AuthorizationTestDatabase _database = new();

    public Task InitializeAsync() => _database.InitializeAsync();

    public Task DisposeAsync() => _database.DisposeAsync();

    [PostgresFact]
    public async Task FindByApiKeyHash_LoadsPrincipalDepartmentRolesAndManagedDepartments()
    {
        var salesDepartmentId = await _database.CreateDepartmentAsync("sales", "销售部");
        var eastDepartmentId = await _database.CreateDepartmentAsync("east_region", "华东大区", salesDepartmentId);
        var westDepartmentId = await _database.CreateDepartmentAsync("west_region", "华西大区", salesDepartmentId);

        const string rawApiKey = "sk-principal-directory-test-key";
        var principalId = await _database.CreatePrincipalAsync(
            "alice.manager",
            ApiKeyHasher.ComputeSha256Hex(rawApiKey),
            isActive: true,
            departmentId: salesDepartmentId,
            displayName: "Alice Manager");

        await _database.CreateRoleAsync("sales_rep", "销售员");
        await _database.CreateRoleAsync("sales_manager", "销售经理");
        await _database.CreateRoleAsync("regional_director", "区域总监");
        await _database.AssignRoleAsync(principalId, "sales_rep");
        await _database.AssignRoleAsync(principalId, "sales_manager", eastDepartmentId);
        await _database.AssignRoleAsync(principalId, "regional_director", westDepartmentId);

        var context = await _database.Principals.FindByApiKeyHashAsync(
            ApiKeyHasher.ComputeSha256Hex(rawApiKey));

        Assert.NotNull(context);
        Assert.Equal(principalId, context!.PrincipalId);
        Assert.Equal("alice.manager", context.Username);
        Assert.Equal("Alice Manager", context.DisplayName);
        Assert.Equal(salesDepartmentId, context.DepartmentId);
        Assert.True(context.IsActive);
        Assert.Equal(new[] { "regional_director", "sales_manager", "sales_rep" }, context.RoleCodes);
        Assert.Equal(
            new[] { eastDepartmentId, westDepartmentId }.OrderBy(static id => id),
            context.ManagedDepartmentIds.OrderBy(static id => id));
    }

    [PostgresFact]
    public async Task FindByApiKeyHash_ReturnsNullForWrongOrUnknownKey()
    {
        const string rawApiKey = "sk-correct-key";
        var principalId = await _database.CreatePrincipalAsync(
            "bob.sales",
            ApiKeyHasher.ComputeSha256Hex(rawApiKey));

        Assert.Null(await _database.Principals.FindByApiKeyHashAsync(ApiKeyHasher.ComputeSha256Hex("sk-wrong-key")));
        Assert.Null(await _database.Principals.FindByApiKeyHashAsync(new string('0', 64)));
        Assert.Null(await _database.Principals.FindByApiKeyHashAsync(string.Empty));
        Assert.Null(await _database.Principals.FindByApiKeyHashAsync("   "));

        // The seeded principal remains untouched and retrievable by id.
        var context = await _database.Principals.GetByIdAsync(principalId);
        Assert.NotNull(context);
        Assert.Equal(principalId, context!.PrincipalId);
    }

    [PostgresFact]
    public async Task FindByApiKeyHash_ReturnsInactivePrincipalWithIsActiveFalse()
    {
        var departmentId = await _database.CreateDepartmentAsync("sales", "销售部");
        const string rawApiKey = "sk-disabled-key";
        var principalId = await _database.CreatePrincipalAsync(
            "carol.disabled",
            ApiKeyHasher.ComputeSha256Hex(rawApiKey),
            isActive: false,
            departmentId: departmentId);
        await _database.CreateRoleAsync("sales_rep");
        await _database.AssignRoleAsync(principalId, "sales_rep");

        var context = await _database.Principals.FindByApiKeyHashAsync(
            ApiKeyHasher.ComputeSha256Hex(rawApiKey));

        Assert.NotNull(context);
        Assert.Equal(principalId, context!.PrincipalId);
        Assert.False(context.IsActive);
        Assert.Equal(departmentId, context.DepartmentId);
        Assert.Equal(new[] { "sales_rep" }, context.RoleCodes);
    }

    [PostgresFact]
    public async Task GetById_ReturnsContextOrNull()
    {
        const string rawApiKey = "sk-by-id-key";
        var principalId = await _database.CreatePrincipalAsync(
            "dave.reader",
            ApiKeyHasher.ComputeSha256Hex(rawApiKey),
            displayName: "Dave Reader");

        var context = await _database.Principals.GetByIdAsync(principalId);
        Assert.NotNull(context);
        Assert.Equal(principalId, context!.PrincipalId);
        Assert.Equal("dave.reader", context.Username);
        Assert.Equal("Dave Reader", context.DisplayName);
        Assert.Null(context.DepartmentId);
        Assert.True(context.IsActive);
        Assert.Empty(context.RoleCodes);
        Assert.Empty(context.ManagedDepartmentIds);

        Assert.Null(await _database.Principals.GetByIdAsync(Guid.NewGuid()));
    }

    [PostgresFact]
    public async Task FindByApiKeyHash_TreatsInjectionPayloadAsLiteralParameter()
    {
        const string rawApiKey = "sk-injection-guard-key";
        var principalId = await _database.CreatePrincipalAsync(
            "erin.safe",
            ApiKeyHasher.ComputeSha256Hex(rawApiKey));

        string[] payloads =
        [
            "' OR '1'='1",
            "x' OR api_key_hash IS NOT NULL --",
            "'; DROP TABLE auth.principal; --"
        ];

        foreach (var payload in payloads)
        {
            Assert.Null(await _database.Principals.FindByApiKeyHashAsync(payload));
        }

        Assert.Equal(1, await _database.CountRowsAsync("principal"));
        var context = await _database.Principals.GetByIdAsync(principalId);
        Assert.NotNull(context);
        Assert.Equal(principalId, context!.PrincipalId);
    }
}
