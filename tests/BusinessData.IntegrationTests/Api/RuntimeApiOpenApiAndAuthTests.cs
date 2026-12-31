using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using LowCodePlatform.Authorization.Contracts;
using LowCodePlatform.BusinessData.IntegrationTests.Support;
using Xunit;

namespace LowCodePlatform.BusinessData.IntegrationTests.Api;

public sealed class RuntimeApiOpenApiAndAuthTests
{
    private const string DummyConnectionString =
        "Host=127.0.0.1;Port=5432;Database=postgres;Username=postgres;Password=unused";

    private static RuntimeApiFactory CreateFactory() =>
        new(DummyConnectionString, "runtime-openapi-test-key", Guid.Parse("44444444-4444-4444-8444-444444444444"));

    [Fact]
    public async Task OpenApiDocument_ExposesAllSevenRuntimeOperations()
    {
        await using var factory = CreateFactory();
        using var client = factory.CreateClient();

        var response = await client.GetAsync("/openapi/v1.json");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var document = await ReadJsonAsync(response);
        var paths = document.GetProperty("paths");

        const string recordsPath = "/api/v1/runtime/applications/{applicationCode}/entities/{entityCode}/records";
        const string recordPath = recordsPath + "/{recordId}";
        const string linksPath = "/api/v1/runtime/applications/{applicationCode}/relationships/{relationshipCode}/links";

        AssertOperation(paths, recordsPath, "post");
        AssertOperation(paths, recordPath, "get");
        AssertOperation(paths, recordPath, "patch");
        AssertOperation(paths, recordPath, "delete");
        AssertOperation(paths, linksPath, "post");
        AssertOperation(paths, linksPath, "get");
        AssertOperation(paths, linksPath, "delete");
    }

    [Fact]
    public async Task RuntimeEndpoints_WithoutCredentials_Return401Unauthorized()
    {
        await using var factory = CreateFactory();
        using var client = factory.CreateClient();

        var recordId = Guid.NewGuid();
        var requests = new[]
        {
            new HttpRequestMessage(
                HttpMethod.Post,
                "/api/v1/runtime/applications/sales_demo/entities/customer/records")
            {
                Content = new StringContent(
                    """{ "data": { "customer_code": "C0001", "name": "未认证" } }""",
                    Encoding.UTF8,
                    "application/json")
            },
            new HttpRequestMessage(
                HttpMethod.Get,
                $"/api/v1/runtime/applications/sales_demo/entities/customer/records/{recordId:D}"),
            new HttpRequestMessage(
                HttpMethod.Patch,
                $"/api/v1/runtime/applications/sales_demo/entities/customer/records/{recordId:D}")
            {
                Content = new StringContent(
                    """{ "data": { "name": "未认证" } }""",
                    Encoding.UTF8,
                    "application/json")
            },
            new HttpRequestMessage(
                HttpMethod.Delete,
                $"/api/v1/runtime/applications/sales_demo/entities/customer/records/{recordId:D}"),
            new HttpRequestMessage(
                HttpMethod.Post,
                "/api/v1/runtime/applications/rel_app/relationships/rel_article_tags/links")
            {
                Content = new StringContent(
                    $$"""{ "source_record_id": "{{Guid.NewGuid():D}}", "target_record_id": "{{Guid.NewGuid():D}}" }""",
                    Encoding.UTF8,
                    "application/json")
            },
            new HttpRequestMessage(
                HttpMethod.Get,
                $"/api/v1/runtime/applications/rel_app/relationships/rel_article_tags/links?source_record_id={Guid.NewGuid():D}"),
            new HttpRequestMessage(
                HttpMethod.Delete,
                $"/api/v1/runtime/applications/rel_app/relationships/rel_article_tags/links?source_record_id={Guid.NewGuid():D}&target_record_id={Guid.NewGuid():D}")
        };

        foreach (var request in requests)
        {
            using var response = await client.SendAsync(request);
            Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
            var body = await ReadJsonAsync(response);
            Assert.Equal("AUTH_UNAUTHORIZED", body.GetProperty("code").GetString());
            Assert.False(string.IsNullOrWhiteSpace(body.GetProperty("message").GetString()));
            Assert.False(string.IsNullOrWhiteSpace(body.GetProperty("correlation_id").GetString()));
            Assert.False(body.TryGetProperty("stackTrace", out _));
        }
    }

    [Fact]
    public async Task RuntimeEndpoints_WithBootstrapAdminKey_AreRejectedWith403()
    {
        await using var factory = CreateFactory();
        using var client = factory.CreateClient();

        using var request = new HttpRequestMessage(
            HttpMethod.Post,
            "/api/v1/runtime/applications/sales_demo/entities/customer/records")
        {
            Content = new StringContent(
                """{ "data": { "customer_code": "C0001", "name": "引导凭据拒绝" } }""",
                Encoding.UTF8,
                "application/json")
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", "runtime-openapi-test-key");

        using var response = await client.SendAsync(request);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        var body = await ReadJsonAsync(response);
        Assert.Equal(AuthorizationErrorCodes.BootstrapCredentialForbidden, body.GetProperty("code").GetString());
        Assert.False(body.TryGetProperty("stackTrace", out _));
    }

    private static async Task<JsonElement> ReadJsonAsync(HttpResponseMessage response)
    {
        var text = await response.Content.ReadAsStringAsync();
        using var document = JsonDocument.Parse(text);
        return document.RootElement.Clone();
    }

    private static void AssertOperation(JsonElement paths, string path, string method)
    {
        Assert.True(paths.TryGetProperty(path, out var pathItem), $"OpenAPI document is missing path '{path}'.");
        Assert.True(pathItem.TryGetProperty(method, out _), $"OpenAPI path '{path}' is missing method '{method}'.");
    }
}
