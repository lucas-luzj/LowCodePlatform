using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace LowCodePlatform.Ui.IntegrationTests.Support;

public abstract class UiApiTestBase : IAsyncLifetime
{
    protected const string DefaultApiKey = "ui-test-admin-key";
    protected const string ApplicationCode = "sales_demo";
    protected static readonly Guid DefaultOperatorId = Guid.Parse("55555555-5555-4555-8555-555555555555");

    private readonly UiTestDatabase _database = new();
    private UiApiFactory? _factory;

    protected HttpClient Client { get; private set; } = null!;

    protected UiTestDatabase Database => _database;

    protected IServiceProvider Services => _factory!.Services;

    protected Guid ApplicationId { get; private set; }

    public async Task InitializeAsync()
    {
        await _database.InitializeAsync(GetType());
        _factory = new UiApiFactory(_database.ConnectionString, DefaultApiKey, DefaultOperatorId);
        Client = _factory.CreateClient();
        ApplicationId = await _database.SeedApplicationAsync(ApplicationCode);
    }

    public async Task DisposeAsync()
    {
        Client?.Dispose();
        if (_factory is not null)
        {
            await _factory.DisposeAsync();
        }

        await _database.DisposeAsync();
    }

    protected Task<HttpResponseMessage> SendAsync(
        HttpMethod method,
        string path,
        string? json = null,
        string? apiKey = DefaultApiKey)
    {
        var request = new HttpRequestMessage(method, path);
        if (apiKey is not null)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);
        }

        if (json is not null)
        {
            request.Content = new StringContent(json, Encoding.UTF8, "application/json");
        }

        return Client.SendAsync(request);
    }

    protected string PagePath(string pageId) =>
        $"/api/v1/management/applications/{ApplicationCode}/ui-definitions/{pageId}";

    protected string RuntimePagePath(string pageId) =>
        $"/api/v1/runtime/applications/{ApplicationCode}/ui-definitions/{pageId}";

    protected string ListPath => $"/api/v1/management/applications/{ApplicationCode}/ui-definitions";

    protected string SaveBody(long baseRevision, string definitionJson) =>
        $$"""{ "base_revision": {{baseRevision}}, "definition": {{definitionJson}} }""";

    protected string DefinitionBody(string definitionJson) =>
        $$"""{ "definition": {{definitionJson}} }""";

    protected static async Task<JsonElement> ReadJsonAsync(HttpResponseMessage response)
    {
        var text = await response.Content.ReadAsStringAsync();
        using var document = JsonDocument.Parse(text);
        return document.RootElement.Clone();
    }

    protected static async Task<JsonElement> AssertErrorAsync(
        HttpResponseMessage response,
        int expectedStatusCode,
        string expectedCode)
    {
        Assert.Equal(expectedStatusCode, (int)response.StatusCode);
        var body = await ReadJsonAsync(response);
        Assert.Equal(expectedCode, body.GetProperty("code").GetString());
        Assert.False(string.IsNullOrWhiteSpace(body.GetProperty("message").GetString()));
        Assert.False(string.IsNullOrWhiteSpace(body.GetProperty("correlation_id").GetString()));
        Assert.False(body.TryGetProperty("stackTrace", out _));
        return body;
    }

    protected static JsonObject ParseValidDefinition() => (JsonObject)JsonNode.Parse(LoadSample("ui-definition.valid.json"))!;

    protected static string LoadSample(string fileName)
    {
        var path = Path.Combine(FindRepositoryRoot(), "definitions", "schemas", "ui", "samples", fileName);
        return File.ReadAllText(path);
    }

    protected static string FindRepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null)
        {
            if (File.Exists(Path.Combine(directory.FullName, "global.json"))
                && Directory.Exists(Path.Combine(directory.FullName, "definitions", "schemas", "ui")))
            {
                return directory.FullName;
            }

            directory = directory.Parent;
        }

        throw new DirectoryNotFoundException("Repository root containing 'definitions/schemas/ui' was not found.");
    }
}
