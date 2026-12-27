using System.Net;
using LowCodePlatform.Definition.IntegrationTests.Repositories;
using Xunit;

namespace LowCodePlatform.Definition.IntegrationTests.Api;

public sealed class ManagementApiAuthConfigurationTests : ManagementApiTestBase
{
    private const string CustomApiKey = "custom-admin-key-123";
    private static readonly Guid CustomOperatorId = Guid.Parse("22222222-2222-4222-8222-222222222222");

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
        await AssertErrorAsync(rejected, 401, "UNAUTHORIZED");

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
}
