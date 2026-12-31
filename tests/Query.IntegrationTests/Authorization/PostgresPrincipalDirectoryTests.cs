using Npgsql;
using LowCodePlatform.Authorization.Contracts;
using LowCodePlatform.Authorization.Infrastructure.Security;
using LowCodePlatform.Query.IntegrationTests.Support;
using Xunit;

namespace LowCodePlatform.Query.IntegrationTests.Authorization;

public sealed class PostgresPrincipalDirectoryTests : IAsyncLifetime
{
    private readonly AuthorizationTestDatabase _database = new();

    public Task InitializeAsync() => _database.InitializeAsync(GetType());

    public Task DisposeAsync() => _database.DisposeAsync();

    [PostgresFact]
    public async Task FindByApiKeyHash_ResolvesMembershipsDepartmentScopedRolesAndManagers()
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

        // Additional active memberships: east (manager) and west (manager).
        await _database.UpsertMembershipAsync(principalId, eastDepartmentId, isPrimary: false, isManager: true);
        await _database.UpsertMembershipAsync(principalId, westDepartmentId, isPrimary: false, isManager: true);

        await _database.CreateRoleAsync("sales_rep", "销售员");
        await _database.CreateRoleAsync("sales_manager", "销售经理");
        await _database.CreateRoleAsync("regional_director", "区域总监");
        await _database.CreateRoleAsync("auditor", "审计员");

        // Global role applies in every department context.
        await _database.AssignRoleAsync(principalId, "sales_rep");
        // Same role granted in two different departments must be representable as two rows.
        await _database.AssignRoleAsync(principalId, "auditor", eastDepartmentId);
        await _database.AssignRoleAsync(principalId, "auditor", westDepartmentId);
        await _database.AssignRoleAsync(principalId, "sales_manager", eastDepartmentId);
        await _database.AssignRoleAsync(principalId, "regional_director", westDepartmentId);

        var hash = ApiKeyHasher.ComputeSha256Hex(rawApiKey);

        // Default context: primary membership (legacy principal.department_id) is active.
        var defaultContext = await _database.Principals.FindByApiKeyHashAsync(hash);
        Assert.NotNull(defaultContext);
        Assert.Equal(principalId, defaultContext!.PrincipalId);
        Assert.Equal("alice.manager", defaultContext.Username);
        Assert.Equal("Alice Manager", defaultContext.DisplayName);
        Assert.Equal(salesDepartmentId, defaultContext.ActiveDepartmentId);
        Assert.True(defaultContext.IsActive);
        Assert.Equal(["sales_rep"], defaultContext.RoleCodes);
        Assert.Equal(
            new[] { eastDepartmentId, westDepartmentId }.OrderBy(static id => id),
            defaultContext.ManagedDepartmentIds.OrderBy(static id => id));
        Assert.Equal(3, defaultContext.DepartmentMemberships.Count);
        Assert.Equal(salesDepartmentId, defaultContext.DepartmentMemberships.Single(static m => m.IsPrimary).DepartmentId);

        // Switching to east yields east-scoped roles plus global roles.
        var eastContext = await _database.Principals.FindByApiKeyHashAsync(hash, eastDepartmentId);
        Assert.NotNull(eastContext);
        Assert.Equal(eastDepartmentId, eastContext!.ActiveDepartmentId);
        Assert.Equal(["auditor", "sales_manager", "sales_rep"], eastContext.RoleCodes);
        Assert.Equal(
            new[] { eastDepartmentId, westDepartmentId }.OrderBy(static id => id),
            eastContext.ManagedDepartmentIds.OrderBy(static id => id));

        // Switching to west yields west-scoped roles plus global roles.
        var westContext = await _database.Principals.FindByApiKeyHashAsync(hash, westDepartmentId);
        Assert.NotNull(westContext);
        Assert.Equal(westDepartmentId, westContext!.ActiveDepartmentId);
        Assert.Equal(["auditor", "regional_director", "sales_rep"], westContext.RoleCodes);

        // Requesting a department the principal is not a member of is rejected with 403.
        var forbidden = await Assert.ThrowsAsync<AuthorizationException>(
            () => _database.Principals.FindByApiKeyHashAsync(hash, Guid.NewGuid()));
        Assert.Equal(AuthorizationErrorCodes.DepartmentForbidden, forbidden.Code);
        Assert.Equal(403, forbidden.HttpStatusCode);
    }

    [PostgresFact]
    public async Task FindByApiKeyHash_InactiveOrExpiredMembership_IsNotSelectable()
    {
        var salesDepartmentId = await _database.CreateDepartmentAsync("sales", "销售部");
        var expiredDepartmentId = await _database.CreateDepartmentAsync("expired_dept", "过期部门");
        var disabledDepartmentId = await _database.CreateDepartmentAsync("disabled_dept", "停用部门");
        var futureDepartmentId = await _database.CreateDepartmentAsync("future_dept", "未来部门");
        var validWindowDepartmentId = await _database.CreateDepartmentAsync("valid_window_dept", "有效期内部门");

        const string rawApiKey = "sk-membership-validity-key";
        var principalId = await _database.CreatePrincipalAsync(
            "bob.sales",
            ApiKeyHasher.ComputeSha256Hex(rawApiKey),
            isActive: true,
            departmentId: salesDepartmentId);

        await _database.UpsertMembershipAsync(
            principalId,
            expiredDepartmentId,
            validFrom: DateTimeOffset.UtcNow.AddDays(-10),
            validTo: DateTimeOffset.UtcNow.AddDays(-1));
        await _database.UpsertMembershipAsync(principalId, disabledDepartmentId, isActive: false);
        await _database.UpsertMembershipAsync(
            principalId,
            futureDepartmentId,
            validFrom: DateTimeOffset.UtcNow.AddDays(1));
        await _database.UpsertMembershipAsync(
            principalId,
            validWindowDepartmentId,
            validFrom: DateTimeOffset.UtcNow.AddDays(-1),
            validTo: DateTimeOffset.UtcNow.AddDays(30));

        var hash = ApiKeyHasher.ComputeSha256Hex(rawApiKey);
        var context = await _database.Principals.FindByApiKeyHashAsync(hash);
        Assert.NotNull(context);
        Assert.Equal(salesDepartmentId, context!.ActiveDepartmentId);
        Assert.Equal(2, context.DepartmentMemberships.Count);
        var validWindow = Assert.Single(
            context.DepartmentMemberships,
            membership => membership.DepartmentId == validWindowDepartmentId);
        Assert.NotNull(validWindow.ValidFrom);
        Assert.NotNull(validWindow.ValidTo);

        var validWindowContext = await _database.Principals.FindByApiKeyHashAsync(hash, validWindowDepartmentId);
        Assert.NotNull(validWindowContext);
        Assert.Equal(validWindowDepartmentId, validWindowContext!.ActiveDepartmentId);

        foreach (var invalidDepartment in new[] { expiredDepartmentId, disabledDepartmentId, futureDepartmentId })
        {
            var exception = await Assert.ThrowsAsync<AuthorizationException>(
                () => _database.Principals.FindByApiKeyHashAsync(hash, invalidDepartment));
            Assert.Equal(AuthorizationErrorCodes.DepartmentForbidden, exception.Code);
        }
    }

    [PostgresFact]
    public async Task GetById_DoesNotRecreateMembershipFromLegacyDepartmentColumn()
    {
        var departmentId = await _database.CreateDepartmentAsync("legacy_fallback", "旧字段回退测试");
        var principalId = await _database.CreatePrincipalAsync(
            "legacy.fallback", null, departmentId: departmentId);

        await using (var connection = await _database.OpenConnectionAsync())
        await using (var command = new NpgsqlCommand(
            "DELETE FROM auth.principal_department WHERE principal_id = @principal_id", connection))
        {
            command.Parameters.AddWithValue("principal_id", principalId);
            Assert.Equal(1, await command.ExecuteNonQueryAsync());
        }

        var context = await _database.Principals.GetByIdAsync(principalId);

        Assert.NotNull(context);
        Assert.Null(context!.ActiveDepartmentId);
        Assert.Empty(context.DepartmentMemberships);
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
        Assert.Equal(departmentId, context.ActiveDepartmentId);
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
        Assert.Null(context.ActiveDepartmentId);
        Assert.True(context.IsActive);
        Assert.Empty(context.RoleCodes);
        Assert.Empty(context.ManagedDepartmentIds);
        Assert.Empty(context.DepartmentMemberships);

        Assert.Null(await _database.Principals.GetByIdAsync(Guid.NewGuid()));
    }

    [PostgresFact]
    public async Task FindByApiKeyHash_ConcurrentDepartmentSelections_DoNotLeakContext()
    {
        var departmentA = await _database.CreateDepartmentAsync("conc_a", "并发部门A");
        var departmentB = await _database.CreateDepartmentAsync("conc_b", "并发部门B");
        const string rawApiKey = "sk-concurrent-context-key";
        var principalId = await _database.CreatePrincipalAsync(
            "concurrent.user",
            ApiKeyHasher.ComputeSha256Hex(rawApiKey),
            isActive: true,
            departmentId: departmentA);
        await _database.UpsertMembershipAsync(principalId, departmentB, isPrimary: false);

        await _database.CreateRoleAsync("role_a");
        await _database.CreateRoleAsync("role_b");
        await _database.AssignRoleAsync(principalId, "role_a", departmentA);
        await _database.AssignRoleAsync(principalId, "role_b", departmentB);

        var hash = ApiKeyHasher.ComputeSha256Hex(rawApiKey);
        var tasks = Enumerable.Range(0, 30)
            .Select(index => index % 2 == 0
                ? _database.Principals.FindByApiKeyHashAsync(hash, departmentA)
                : _database.Principals.FindByApiKeyHashAsync(hash, departmentB))
            .ToArray();

        var results = await Task.WhenAll(tasks);
        for (var index = 0; index < results.Length; index++)
        {
            var context = Assert.IsType<PrincipalContext>(results[index]);
            if (index % 2 == 0)
            {
                Assert.Equal(departmentA, context.ActiveDepartmentId);
                Assert.Equal(["role_a"], context.RoleCodes);
            }
            else
            {
                Assert.Equal(departmentB, context.ActiveDepartmentId);
                Assert.Equal(["role_b"], context.RoleCodes);
            }
        }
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
