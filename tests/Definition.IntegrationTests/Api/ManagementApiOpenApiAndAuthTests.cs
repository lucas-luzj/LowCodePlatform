using System.Net;
using System.Text.Json;
using LowCodePlatform.Api.Auth;
using Xunit;

namespace LowCodePlatform.Definition.IntegrationTests.Api;

public sealed class ManagementApiOpenApiAndAuthTests
{
    private const string DummyConnectionString =
        "Host=127.0.0.1;Port=5432;Database=postgres;Username=postgres;Password=unused";

    private static ManagementApiFactory CreateFactory() =>
        new(DummyConnectionString, "openapi-test-key", Guid.Parse("33333333-3333-4333-8333-333333333333"));

    [Fact]
    public async Task OpenApiDocument_ExposesAllElevenManagementOperations()
    {
        await using var factory = CreateFactory();
        using var client = factory.CreateClient();

        var response = await client.GetAsync("/openapi/v1.json");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var document = await ManagementApiTestBase.ReadJsonAsync(response);
        var paths = document.GetProperty("paths");

        AssertOperation(paths, "/api/v1/management/applications", "post");
        AssertOperation(paths, "/api/v1/management/applications", "get");
        AssertOperation(paths, "/api/v1/management/applications/{applicationCode}", "get");
        AssertOperation(paths, "/api/v1/management/definitions", "post");
        AssertOperation(paths, "/api/v1/management/definitions", "get");
        AssertOperation(paths, "/api/v1/management/definitions/{applicationId}/{definitionType}/{definitionId}", "get");
        AssertOperation(paths, "/api/v1/management/definitions/{applicationId}/{definitionType}/{definitionId}/versions", "post");
        AssertOperation(paths, "/api/v1/management/definitions/{applicationId}/{definitionType}/{definitionId}/versions", "get");
        AssertOperation(paths, "/api/v1/management/definitions/{applicationId}/{definitionType}/{definitionId}/validate", "post");
        AssertOperation(paths, "/api/v1/management/definitions/{applicationId}/{definitionType}/{definitionId}/publish", "post");
        AssertOperation(paths, "/api/v1/management/definitions/{applicationId}/{definitionType}/{definitionId}/versions/{version}", "get");
    }

    [Fact]
    public async Task WriteEndpoints_WithoutValidCredentials_Return401Unauthorized()
    {
        await using var factory = CreateFactory();
        using var client = factory.CreateClient();

        var applicationJson = """{ "application_code": "unauth_app", "display_name": "未认证应用" }""";
        var definitionJson = ApiTestPayloads.WrapDefinition(
            "unauth_app",
            "entity",
            ApiTestPayloads.CustomerDefinition(applicationId: "unauth_app"));

        var missingHeader = await client.PostAsync(
            "/api/v1/management/applications",
            new StringContent(applicationJson, System.Text.Encoding.UTF8, "application/json"));
        var missingBody = await ManagementApiTestBase.AssertErrorAsync(
            missingHeader,
            (int)HttpStatusCode.Unauthorized,
            "AUTH_UNAUTHORIZED");
        Assert.False(string.IsNullOrWhiteSpace(missingBody.GetProperty("correlation_id").GetString()));

        var wrongBearer = await client.SendAsync(CreateRawRequest(
            HttpMethod.Post,
            "/api/v1/management/definitions",
            definitionJson,
            bearerToken: "wrong-key"));
        await ManagementApiTestBase.AssertErrorAsync(wrongBearer, 401, "AUTH_UNAUTHORIZED");

        var wrongHeader = await client.SendAsync(CreateRawRequest(
            HttpMethod.Post,
            "/api/v1/management/applications",
            applicationJson,
            headerKey: "wrong-key"));
        await ManagementApiTestBase.AssertErrorAsync(wrongHeader, 401, "AUTH_UNAUTHORIZED");
    }

    [Fact]
    public async Task HealthAndReadEndpoints_RemainAccessibleWithoutAuthentication()
    {
        await using var factory = CreateFactory();
        using var client = factory.CreateClient();

        var health = await client.GetAsync("/health");
        Assert.Equal(HttpStatusCode.OK, health.StatusCode);

        var openApi = await client.GetAsync("/openapi/v1.json");
        Assert.Equal(HttpStatusCode.OK, openApi.StatusCode);
    }

    private static HttpRequestMessage CreateRawRequest(
        HttpMethod method,
        string path,
        string? json = null,
        string? bearerToken = null,
        string? headerKey = null)
    {
        var request = new HttpRequestMessage(method, path);
        if (bearerToken is not null)
        {
            request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", bearerToken);
        }

        if (headerKey is not null)
        {
            request.Headers.Add(AdminAuthenticationDefaults.ApiKeyHeader, headerKey);
        }

        if (json is not null)
        {
            request.Content = new StringContent(json, System.Text.Encoding.UTF8, "application/json");
        }

        return request;
    }

    private static void AssertOperation(JsonElement paths, string path, string method)
    {
        Assert.True(paths.TryGetProperty(path, out var pathItem), $"OpenAPI document is missing path '{path}'.");
        Assert.True(pathItem.TryGetProperty(method, out _), $"OpenAPI path '{path}' is missing method '{method}'.");
    }
}
