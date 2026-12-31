using System.Net;
using System.Net.Http.Headers;
using System.Text;
using LowCodePlatform.Definition.IntegrationTests.Repositories;
using Xunit;

namespace LowCodePlatform.Definition.IntegrationTests.Api;

public sealed class ManagementApiAuthConfigurationTests : ManagementApiTestBase
{
    private const string CustomApiKey = "custom-admin-key-123";
    private static readonly Guid CustomOperatorId = Guid.Parse("22222222-2222-4222-8222-222222222222");
    private const string DummyConnectionString =
        "Host=127.0.0.1;Port=5432;Database=postgres;Username=postgres;Password=unused";
    private static readonly string StrongKey = "StrongAdminKey-0123456789-ABCDEFGHIJKLMNOPQRSTUVWXYZ";

    protected override string ApiKey => CustomApiKey;

    protected override Guid OperatorId => CustomOperatorId;

    [PostgresFact]
    public async Task ConfiguredApiKeyAndOperatorId_DriveAuthenticationAndAuditColumns()
    {
        var rejected = await SendAsync(
            HttpMethod.Post,
            "/api/v1/management/applications",
            """{ "application_code": "rejected_app", "display_name": "被拒绝应用" }""",
            apiKeyOverride: DefaultApiKey);
        await AssertErrorAsync(rejected, 401, "AUTH_UNAUTHORIZED");

        var bearerResponse = await SendAsync(
            HttpMethod.Post,
            "/api/v1/management/applications",
            """{ "application_code": "custom_app", "display_name": "自定义应用" }""");
        Assert.Equal(HttpStatusCode.Created, bearerResponse.StatusCode);
        var created = await ReadJsonAsync(bearerResponse);
        Assert.Equal(CustomOperatorId, created.GetProperty("created_by").GetGuid());

        var headerResponse = await SendAsync(
            HttpMethod.Post,
            "/api/v1/management/applications",
            """{ "application_code": "header_custom_app", "display_name": "Header 应用" }""",
            bearer: false);
        Assert.Equal(HttpStatusCode.Created, headerResponse.StatusCode);
        var headerCreated = await ReadJsonAsync(headerResponse);
        Assert.Equal(CustomOperatorId, headerCreated.GetProperty("created_by").GetGuid());

        var definitionResponse = await SendAsync(
            HttpMethod.Post,
            "/api/v1/management/definitions",
            ApiTestPayloads.WrapDefinition("custom_app", "entity", ApiTestPayloads.CustomerDefinition(applicationId: "custom_app")));
        Assert.Equal(HttpStatusCode.Created, definitionResponse.StatusCode);
        var definition = await ReadJsonAsync(definitionResponse);
        Assert.Equal(CustomOperatorId, definition.GetProperty("created_by").GetGuid());
    }

    [PostgresFact]
    public async Task PreviousApiKeys_DuringRotation_AreAcceptedAndMapToSameOperator()
    {
        await using var factory = new ManagementApiFactory(
            DatabaseConnectionString,
            CustomApiKey,
            CustomOperatorId,
            new Dictionary<string, string?>
            {
                ["Admin:PreviousApiKeys"] = "old-rotated-key-1;old-rotated-key-2"
            });
        using var client = factory.CreateClient();

        foreach (var key in new[] { CustomApiKey, "old-rotated-key-2" })
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/management/applications")
            {
                Content = new StringContent(
                    $$"""{ "application_code": "rot_{{key.Length}}", "display_name": "轮换应用" }""",
                    Encoding.UTF8,
                    "application/json")
            };
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
            using var response = await client.SendAsync(request);
            Assert.Equal(HttpStatusCode.Created, response.StatusCode);
            var created = await ReadJsonAsync(response);
            Assert.Equal(CustomOperatorId, created.GetProperty("created_by").GetGuid());
        }

        using var rejectedRequest = new HttpRequestMessage(HttpMethod.Post, "/api/v1/management/applications")
        {
            Content = new StringContent(
                """{ "application_code": "rot_rejected", "display_name": "拒绝应用" }""",
                Encoding.UTF8,
                "application/json")
        };
        rejectedRequest.Headers.Authorization = new AuthenticationHeaderValue("Bearer", "retired-unknown-key");
        using var rejected = await client.SendAsync(rejectedRequest);
        Assert.Equal(HttpStatusCode.Unauthorized, rejected.StatusCode);
    }

    [Fact]
    public void Production_WithoutAdminKey_FailsFastAtStartup()
    {
        using var factory = new ManagementApiFactory(
            DummyConnectionString,
            apiKey: null,
            CustomOperatorId,
            new Dictionary<string, string?> { ["Query:CursorSigningKey"] = StrongKey },
            environment: "Production");

        var exception = Assert.Throws<InvalidOperationException>(() => factory.CreateClient());
        Assert.Contains("Admin:ApiKey", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Production_WithWeakOrPlaceholderAdminKey_FailsFastAtStartup()
    {
        foreach (var weakKey in new[] { "test-admin-api-key", "short", new string('a', 40) })
        {
            using var factory = new ManagementApiFactory(
                DummyConnectionString,
                weakKey,
                CustomOperatorId,
                new Dictionary<string, string?> { ["Query:CursorSigningKey"] = StrongKey },
                environment: "Production");

            var exception = Assert.Throws<InvalidOperationException>(() => factory.CreateClient());
            Assert.Contains("Admin:ApiKey", exception.Message, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void Production_WithoutCursorSigningKey_FailsFastAtStartup()
    {
        using var factory = new ManagementApiFactory(
            DummyConnectionString,
            StrongKey,
            CustomOperatorId,
            environment: "Production");

        var exception = Assert.Throws<InvalidOperationException>(() => factory.CreateClient());
        Assert.Contains("Query:CursorSigningKey", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Production_WithStrongAdminAndCursorKeys_StartsSuccessfully()
    {
        using var factory = new ManagementApiFactory(
            DummyConnectionString,
            StrongKey,
            CustomOperatorId,
            new Dictionary<string, string?> { ["Query:CursorSigningKey"] = StrongKey },
            environment: "Production");
        using var client = factory.CreateClient();

        using var response = await client.GetAsync("/health");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }
}
