using System.Net;
using System.Text;
using LowCodePlatform.Authorization.Infrastructure.Migrations;
using LowCodePlatform.Authorization.Infrastructure.Security;
using LowCodePlatform.Definition.IntegrationTests.Repositories;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Authorization.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Npgsql;
using Xunit;

namespace LowCodePlatform.Definition.IntegrationTests.Api;

/// <summary>
/// PCR-001 management API negative and positive authorization tests over the real HTTP pipeline
/// and PostgreSQL <c>auth.*</c> tables.
/// </summary>
public sealed class ManagementApiAuthorizationTests : ManagementApiTestBase
{
    private const string BusinessApiKey = "sk-pcr001-sales-user-key";
    private const string PlatformAdminApiKey = "sk-pcr001-platform-admin-key";
    private const string OpsAdminApiKey = "sk-pcr001-ops-admin-key";
    private const string BusinessRole = "sales_user";

    private static readonly IReadOnlyList<ManagementRoute> ManagementRoutes =
    [
        new("POST", "/api/v1/management/definitions", "{}"),
        new("GET", "/api/v1/management/definitions?applicationId=sales_demo"),
        new("GET", "/api/v1/management/definitions/sales_demo/entity/customer"),
        new("POST", "/api/v1/management/definitions/sales_demo/entity/customer/versions", "{}"),
        new("POST", "/api/v1/management/definitions/sales_demo/entity/customer/validate"),
        new("POST", "/api/v1/management/definitions/sales_demo/entity/customer/publish"),
        new("GET", "/api/v1/management/definitions/sales_demo/entity/customer/versions"),
        new("GET", "/api/v1/management/definitions/sales_demo/entity/customer/versions/1"),
        new("POST", "/api/v1/management/applications", "{}"),
        new("GET", "/api/v1/management/applications"),
        new("GET", "/api/v1/management/applications/sales_demo"),
        new("PUT", "/api/v1/management/applications/sales_demo", "{}"),
        new("POST", "/api/v1/management/packages/import", "[]"),
        new("GET", "/api/v1/management/applications/sales_demo/ui-definitions"),
        new("GET", "/api/v1/management/applications/sales_demo/ui-definitions/page_x"),
        new("PUT", "/api/v1/management/applications/sales_demo/ui-definitions/page_x", "{}"),
        new("POST", "/api/v1/management/applications/sales_demo/ui-definitions/page_x/validate", "{}"),
        new("POST", "/api/v1/management/applications/sales_demo/ui-definitions/page_x/preview", "{}"),
        new("POST", "/api/v1/management/applications/sales_demo/ui-definitions/page_x/publish", "{\"expected_revision\":1}"),
        new("GET", "/api/v1/management/applications/sales_demo/resource-policies"),
        new("POST", "/api/v1/management/applications/sales_demo/resource-policies", "{}"),
        new("PUT", "/api/v1/management/applications/sales_demo/resource-policies/00000000-0000-0000-0000-000000000001", "{}"),
        new("POST", "/api/v1/management/applications/sales_demo/resource-policies/00000000-0000-0000-0000-000000000001/revoke", "{}"),
        new("POST", "/api/v1/management/operations", "{}"),
        new("POST", "/api/v1/management/operations/sales_demo/op_x/publish"),
        new("GET", "/api/v1/management/operations/sales_demo/op_x"),
        new("POST", "/api/v1/management/beps", "{}"),
        new("POST", "/api/v1/management/beps/sales_demo/bep_x/publish"),
        new("GET", "/api/v1/management/beps/sales_demo/bep_x"),
        new("POST", "/api/v1/management/workflows", "{}"),
        new("POST", "/api/v1/management/workflows/sales_demo/wf_x/publish"),
        new("GET", "/api/v1/management/workflows/sales_demo/wf_x"),
        new("GET", "/api/v1/management/operations/audit"),
        new("POST", "/api/v1/management/outbox/dispatch"),
        new("GET", "/api/v1/management/outbox")
    ];

    [PostgresFact]
    public async Task AllManagementRoutes_Anonymous_Return401Unauthorized()
    {
        Assert.Equal(35, ManagementRoutes.Count);

        foreach (var route in ManagementRoutes)
        {
            using var response = await SendAsync(
                new HttpMethod(route.Method),
                route.Path,
                route.Json,
                authenticated: false);
            await AssertErrorAsync(response, 401, "AUTH_UNAUTHORIZED");
        }
    }

    [PostgresFact]
    public async Task AllManagementRoutes_BusinessPrincipal_Return403AdminPermissionRequired_WithoutSideEffects()
    {
        await EnsureAuthSchemaAsync();
        await SeedPrincipalAsync("sales.user", BusinessApiKey, BusinessRole);

        foreach (var route in ManagementRoutes)
        {
            using var response = await SendAsync(
                new HttpMethod(route.Method),
                route.Path,
                route.Json,
                apiKeyOverride: BusinessApiKey);
            await AssertErrorAsync(response, 403, "AUTH_ADMIN_PERMISSION_REQUIRED");
        }

        // The rejected write attempts must not create applications or definitions.
        Assert.Equal(0L, await CountDefinitionRowsAsync("definition.application"));
        Assert.Equal(0L, await CountDefinitionRowsAsync("definition.definition"));
    }

    [PostgresFact]
    public async Task AdminRolePrincipalsAndBootstrapCredential_AreAllowedOnManagementRoutes()
    {
        await EnsureAuthSchemaAsync();
        var platformAdminId = await SeedPrincipalAsync("platform.admin", PlatformAdminApiKey, "platform_admin");
        await SeedPrincipalAsync("ops.admin", OpsAdminApiKey, "ops_admin");
        await SeedPrincipalAsync("sales.user", BusinessApiKey, BusinessRole);

        using (var bootstrapList = await SendAsync(HttpMethod.Get, "/api/v1/management/applications"))
        {
            Assert.Equal(HttpStatusCode.OK, bootstrapList.StatusCode);
        }

        using (var platformList = await SendAsync(
                   HttpMethod.Get,
                   "/api/v1/management/applications",
                   apiKeyOverride: PlatformAdminApiKey))
        {
            Assert.Equal(HttpStatusCode.OK, platformList.StatusCode);
        }

        using (var opsList = await SendAsync(
                   HttpMethod.Get,
                   "/api/v1/management/applications",
                   apiKeyOverride: OpsAdminApiKey))
        {
            Assert.Equal(HttpStatusCode.OK, opsList.StatusCode);
        }

        using (var created = await SendAsync(
                   HttpMethod.Post,
                   "/api/v1/management/applications",
                   """{ "application_code": "platform_created_app", "display_name": "平台管理员创建" }""",
                   apiKeyOverride: PlatformAdminApiKey))
        {
            Assert.Equal(HttpStatusCode.Created, created.StatusCode);
            var body = await ReadJsonAsync(created);
            Assert.Equal(platformAdminId, body.GetProperty("created_by").GetGuid());
        }

        using (var businessDenied = await SendAsync(
                   HttpMethod.Get,
                   "/api/v1/management/applications",
                   apiKeyOverride: BusinessApiKey))
        {
            await AssertErrorAsync(businessDenied, 403, "AUTH_ADMIN_PERMISSION_REQUIRED");
        }
    }

    [PostgresFact]
    public async Task FallbackPolicy_RequiresAuthenticatedUser_AndUnannotatedRuntimeRouteDeniesAnonymous()
    {
        await using var factory = new ManagementApiFactory(DatabaseConnectionString, DefaultApiKey, DefaultOperatorId);
        using var client = factory.CreateClient();

        var options = factory.Services.GetRequiredService<IOptions<AuthorizationOptions>>().Value;
        Assert.NotNull(options.FallbackPolicy);
        Assert.Contains(
            options.FallbackPolicy!.Requirements,
            requirement => requirement is DenyAnonymousAuthorizationRequirement);

        using var runtimeResponse = await client.PostAsync(
            "/api/v1/runtime/applications/sales_demo/query",
            new StringContent("{}", Encoding.UTF8, "application/json"));
        await AssertErrorAsync(runtimeResponse, 401, "AUTH_UNAUTHORIZED");

        using var health = await client.GetAsync("/health");
        Assert.Equal(HttpStatusCode.OK, health.StatusCode);

        using var openApi = await client.GetAsync("/openapi/v1.json");
        Assert.Equal(HttpStatusCode.OK, openApi.StatusCode);
    }

    private async Task EnsureAuthSchemaAsync()
    {
        var runner = new AuthorizationMigrationRunner(DatabaseConnectionString);
        await runner.MigrateAsync();
    }

    private async Task<Guid> SeedPrincipalAsync(string username, string apiKey, string roleCode)
    {
        var principalId = Guid.NewGuid();
        var hash = ApiKeyHasher.ComputeSha256Hex(apiKey);

        await using var connection = await OpenConnectionAsync();
        await using (var roleCommand = new NpgsqlCommand(
                         """
                         INSERT INTO auth.role (id, code, name)
                         VALUES (@id, @code, @name)
                         ON CONFLICT (code) DO NOTHING
                         """,
                         connection))
        {
            roleCommand.Parameters.AddWithValue("id", Guid.NewGuid());
            roleCommand.Parameters.AddWithValue("code", roleCode);
            roleCommand.Parameters.AddWithValue("name", roleCode);
            await roleCommand.ExecuteNonQueryAsync();
        }

        await using (var principalCommand = new NpgsqlCommand(
                         """
                         INSERT INTO auth.principal (id, username, display_name, api_key_hash, is_active)
                         VALUES (@id, @username, @display_name, @api_key_hash, TRUE)
                         """,
                         connection))
        {
            principalCommand.Parameters.AddWithValue("id", principalId);
            principalCommand.Parameters.AddWithValue("username", username);
            principalCommand.Parameters.AddWithValue("display_name", username);
            principalCommand.Parameters.AddWithValue("api_key_hash", hash);
            await principalCommand.ExecuteNonQueryAsync();
        }

        await using (var assignCommand = new NpgsqlCommand(
                         """
                         INSERT INTO auth.principal_role (principal_id, role_id)
                         SELECT @principal_id, id FROM auth.role WHERE code = @role_code
                         """,
                         connection))
        {
            assignCommand.Parameters.AddWithValue("principal_id", principalId);
            assignCommand.Parameters.AddWithValue("role_code", roleCode);
            Assert.Equal(1, await assignCommand.ExecuteNonQueryAsync());
        }

        return principalId;
    }

    private async Task<long> CountDefinitionRowsAsync(string table)
    {
        await using var connection = await OpenConnectionAsync();
        await using var command = new NpgsqlCommand($"SELECT COUNT(*) FROM {table}", connection);
        return Convert.ToInt64(await command.ExecuteScalarAsync());
    }

    private sealed record ManagementRoute(string Method, string Path, string? Json = null);
}
