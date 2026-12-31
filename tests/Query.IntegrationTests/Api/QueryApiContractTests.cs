using System.Net;
using System.Text;
using System.Text.Json;
using LowCodePlatform.Authorization.Application.Abstractions;
using LowCodePlatform.Authorization.Application.Services;
using LowCodePlatform.Authorization.Contracts;
using LowCodePlatform.Authorization.Infrastructure.Security;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Xunit;

namespace LowCodePlatform.Query.IntegrationTests.Api;

public sealed class QueryApiContractTests
{
    private const string DummyConnectionString =
        "Host=127.0.0.1;Port=5432;Database=postgres;Username=postgres;Password=unused";

    private static readonly string DefaultApiKey = "query-contract-test-key";

    private static Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactory<Program> CreateFactory()
    {
        var factory = new QueryApiFactory(
            DummyConnectionString,
            "contract-admin-bootstrap-key",
            Guid.Parse("55555555-5555-4555-8555-555555555555"));
        return factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            // Contract tests do not connect to PostgreSQL; resolve the business principal from
            // an in-memory directory while keeping the production authentication pipeline.
            services.RemoveAll<IPrincipalDirectory>();
            var directory = new InMemoryPrincipalDirectory();
            var principal = new PrincipalContext(
                Guid.Parse("66666666-6666-4666-8666-666666666666"),
                "contract.tester",
                "Contract Tester",
                ActiveDepartmentId: null,
                RoleCodes: ["reader"],
                ManagedDepartmentIds: [],
                IsActive: true);
            directory.Register(principal, ApiKeyHasher.ComputeSha256Hex(DefaultApiKey));
            services.AddSingleton<IPrincipalDirectory>(directory);
        }));
    }

    [Fact]
    public async Task OpenApiDocument_ExposesQueryAndAggregateEndpoints()
    {
        await using var factory = CreateFactory();
        using var client = factory.CreateClient();

        var response = await client.GetAsync("/openapi/v1.json");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var document = await ReadJsonAsync(response);
        var paths = document.GetProperty("paths");

        const string queryPath = "/api/v1/runtime/applications/{applicationCode}/query";
        const string aggregatePath = queryPath + "/aggregate";

        AssertOperation(paths, queryPath, "post");
        AssertOperation(paths, aggregatePath, "post");
    }

    [Fact]
    public async Task QueryEndpoints_WithoutCredentials_Return401Unauthorized()
    {
        await using var factory = CreateFactory();
        using var client = factory.CreateClient();

        foreach (var path in new[]
                 {
                     "/api/v1/runtime/applications/sales_demo/query",
                     "/api/v1/runtime/applications/sales_demo/query/aggregate"
                 })
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, path)
            {
                Content = new StringContent(
                    """{ "source": { "entity_id": "customer" } }""",
                    Encoding.UTF8,
                    "application/json")
            };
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
    public async Task Query_RequestBodyExceeding256KiB_Returns413WithStableCode()
    {
        await using var factory = CreateFactory();
        using var client = factory.CreateClient();

        var oversized = "{\"source\":{\"entity_id\":\"customer\"},\"query_id\":\"" +
                        new string('a', 300 * 1024) + "\"}";
        using var request = new HttpRequestMessage(
            HttpMethod.Post,
            "/api/v1/runtime/applications/sales_demo/query")
        {
            Content = new StringContent(oversized, Encoding.UTF8, "application/json")
        };
        request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", DefaultApiKey);

        using var response = await client.SendAsync(request);

        var error = await AssertErrorAsync(response, 413, "QUERY_REQUEST_SIZE_EXCEEDED");
        Assert.False(error.TryGetProperty("stackTrace", out _));
    }

    [Fact]
    public async Task Query_InvalidSchema_Returns400WithDiagnostics()
    {
        await using var factory = CreateFactory();
        using var client = factory.CreateClient();

        using var request = new HttpRequestMessage(
            HttpMethod.Post,
            "/api/v1/runtime/applications/sales_demo/query")
        {
            Content = new StringContent(
                """{ "source": { "entity_id": "Bad Entity" } }""",
                Encoding.UTF8,
                "application/json")
        };
        request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", DefaultApiKey);

        using var response = await client.SendAsync(request);

        var error = await AssertErrorAsync(response, 400, "QUERY_SCHEMA_INVALID");
        var diagnostics = error.GetProperty("diagnostics");
        Assert.Equal(JsonValueKind.Array, diagnostics.ValueKind);
        Assert.True(diagnostics.GetArrayLength() > 0);
    }

    private static async Task<JsonElement> ReadJsonAsync(HttpResponseMessage response)
    {
        var text = await response.Content.ReadAsStringAsync();
        using var document = JsonDocument.Parse(text);
        return document.RootElement.Clone();
    }

    private static async Task<JsonElement> AssertErrorAsync(
        HttpResponseMessage response,
        int expectedStatusCode,
        string expectedCode)
    {
        Assert.Equal(expectedStatusCode, (int)response.StatusCode);
        var body = await ReadJsonAsync(response);
        Assert.Equal(expectedCode, body.GetProperty("code").GetString());
        Assert.False(string.IsNullOrWhiteSpace(body.GetProperty("message").GetString()));
        Assert.False(string.IsNullOrWhiteSpace(body.GetProperty("correlation_id").GetString()));
        return body;
    }

    private static void AssertOperation(JsonElement paths, string path, string method)
    {
        Assert.True(paths.TryGetProperty(path, out var pathItem), $"OpenAPI document is missing path '{path}'.");
        Assert.True(pathItem.TryGetProperty(method, out _), $"OpenAPI path '{path}' is missing method '{method}'.");
    }
}
