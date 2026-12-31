using System.Globalization;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using LowCodePlatform.Definition.Infrastructure.Persistence;
using LowCodePlatform.Definition.IntegrationTests.Api;
using LowCodePlatform.Definition.IntegrationTests.Repositories;
using Npgsql;
using Xunit;

namespace LowCodePlatform.Definition.IntegrationTests.Import;

public abstract class PackageImportTestBase : IAsyncLifetime
{
    protected const string DefaultApiKey = "test-admin-api-key";
    protected static readonly Guid DefaultOperatorId = Guid.Parse("11111111-1111-4111-8111-111111111111");

    private readonly PostgresTestDatabase _database = new();
    private ManagementApiFactory? _factory;

    protected PostgresDefinitionRepository Definitions => _database.Definitions;

    protected PostgresApplicationRepository Applications => _database.Applications;

    protected Task<NpgsqlConnection> OpenConnectionAsync() => _database.OpenConnectionAsync();

    protected HttpClient Client { get; private set; } = null!;

    public async Task InitializeAsync()
    {
        await _database.InitializeAsync(GetType());
        await _database.MigrationRunner.MigrateAsync();
        _factory = new ManagementApiFactory(_database.ConnectionString, DefaultApiKey, DefaultOperatorId);
        Client = _factory.CreateClient();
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

    protected HttpRequestMessage CreateRequest(
        HttpMethod method,
        string path,
        string? json = null,
        bool authenticated = true)
    {
        var request = new HttpRequestMessage(method, path);
        if (authenticated)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", DefaultApiKey);
        }

        if (json is not null)
        {
            request.Content = new StringContent(json, Encoding.UTF8, "application/json");
        }

        return request;
    }

    protected Task<HttpResponseMessage> SendAsync(
        HttpMethod method,
        string path,
        string? json = null,
        bool authenticated = true) =>
        Client.SendAsync(CreateRequest(method, path, json, authenticated));

    protected static async Task<JsonElement> ReadJsonAsync(HttpResponseMessage response)
    {
        var text = await response.Content.ReadAsStringAsync();
        using var document = JsonDocument.Parse(text);
        return document.RootElement.Clone();
    }

    protected static string FindRepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null)
        {
            if (File.Exists(Path.Combine(directory.FullName, "global.json"))
                && Directory.Exists(Path.Combine(directory.FullName, "definitions", "applications", "sales-demo")))
            {
                return directory.FullName;
            }

            directory = directory.Parent;
        }

        throw new DirectoryNotFoundException(
            "Repository root containing 'definitions/applications/sales-demo' was not found.");
    }

    protected static string SalesDemoPackageDirectory() =>
        Path.Combine(FindRepositoryRoot(), "definitions", "applications", "sales-demo");

    protected static IReadOnlyList<string> LoadSalesDemoPackageFiles()
    {
        var directory = SalesDemoPackageDirectory();
        return Directory
            .EnumerateFiles(directory, "*.json", SearchOption.AllDirectories)
            .OrderBy(path => path, StringComparer.Ordinal)
            .ToList();
    }

    protected static string BuildJsonArray(IEnumerable<string> rawJsonDocuments) =>
        "[" + string.Join(",", rawJsonDocuments) + "]";

    protected async Task<long> CountRowsAsync(string sql)
    {
        await using var connection = await _database.OpenConnectionAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        var result = await command.ExecuteScalarAsync();
        return Convert.ToInt64(result, CultureInfo.InvariantCulture);
    }

    protected async Task AssertDatabaseIsEmptyAsync()
    {
        Assert.Equal(0L, await CountRowsAsync("SELECT count(*) FROM definition.application"));
        Assert.Equal(0L, await CountRowsAsync("SELECT count(*) FROM definition.definition"));
        Assert.Equal(0L, await CountRowsAsync("SELECT count(*) FROM definition.definition_version"));
    }
}
