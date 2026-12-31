using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using LowCodePlatform.Api.Auth;
using LowCodePlatform.Definition.Contracts;
using LowCodePlatform.Definition.Infrastructure.Persistence;
using LowCodePlatform.Definition.IntegrationTests.Repositories;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using Npgsql;
using Xunit;

namespace LowCodePlatform.Definition.IntegrationTests.Api;

internal sealed class ManagementApiFactory : WebApplicationFactory<Program>
{
    private readonly string _connectionString;
    private readonly string? _apiKey;
    private readonly Guid _operatorId;
    private readonly string _environment;
    private readonly IReadOnlyDictionary<string, string?> _extraConfiguration;

    public ManagementApiFactory(
        string connectionString,
        string? apiKey,
        Guid operatorId,
        IReadOnlyDictionary<string, string?>? extraConfiguration = null,
        string environment = "Development")
    {
        _connectionString = connectionString;
        _apiKey = apiKey;
        _operatorId = operatorId;
        _extraConfiguration = extraConfiguration ?? new Dictionary<string, string?>();
        _environment = environment;
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment(_environment);
        builder.ConfigureAppConfiguration((_, configuration) =>
        {
            var settings = new Dictionary<string, string?>
            {
                ["ConnectionStrings:PostgreSQL"] = _connectionString,
                // Point the connection factory at a non-existent environment variable so
                // test databases are always selected through the in-memory configuration.
                ["Database:ConnectionStringEnvVar"] = "LOWCODE_API_TEST_UNUSED_ENV_VAR",
                ["Admin:OperatorId"] = _operatorId.ToString("D")
            };
            if (!string.IsNullOrWhiteSpace(_apiKey))
            {
                settings["Admin:ApiKey"] = _apiKey;
            }

            foreach (var (key, value) in _extraConfiguration)
            {
                settings[key] = value;
            }

            configuration.AddInMemoryCollection(settings);
        });
    }
}

public abstract class ManagementApiTestBase : IAsyncLifetime
{
    protected const string DefaultApiKey = "test-admin-api-key";
    protected static readonly Guid DefaultOperatorId = Guid.Parse("11111111-1111-4111-8111-111111111111");

    private readonly PostgresTestDatabase _database = new();
    private ManagementApiFactory? _factory;

    protected PostgresDefinitionRepository DefinitionsRepository => _database.Definitions;

    protected Task<NpgsqlConnection> OpenConnectionAsync() => _database.OpenConnectionAsync();

    protected HttpClient Client { get; private set; } = null!;

    protected virtual string ApiKey => DefaultApiKey;

    protected virtual Guid OperatorId => DefaultOperatorId;

    protected string DatabaseConnectionString => _database.ConnectionString;

    public async Task InitializeAsync()
    {
        await _database.InitializeAsync(GetType());
        await _database.MigrationRunner.MigrateAsync();
        _factory = new ManagementApiFactory(_database.ConnectionString, ApiKey, OperatorId);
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
        bool authenticated = true,
        bool bearer = true,
        string? apiKeyOverride = null)
    {
        var request = new HttpRequestMessage(method, path);
        if (authenticated)
        {
            var key = apiKeyOverride ?? ApiKey;
            if (bearer)
            {
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
            }
            else
            {
                request.Headers.Add(AdminAuthenticationDefaults.ApiKeyHeader, key);
            }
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
        bool authenticated = true,
        bool bearer = true,
        string? apiKeyOverride = null) =>
        Client.SendAsync(CreateRequest(method, path, json, authenticated, bearer, apiKeyOverride));

    public static async Task<JsonElement> ReadJsonAsync(HttpResponseMessage response)
    {
        var text = await response.Content.ReadAsStringAsync();
        using var document = JsonDocument.Parse(text);
        return document.RootElement.Clone();
    }

    public static async Task<JsonElement> AssertErrorAsync(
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

    public static async Task<JsonElement> AssertValidationFailureAsync(HttpResponseMessage response)
    {
        Assert.Equal(422, (int)response.StatusCode);
        var body = await ReadJsonAsync(response);
        Assert.False(body.GetProperty("valid").GetBoolean());
        Assert.True(body.GetProperty("summary").GetProperty("errors").GetInt32() > 0);
        Assert.Equal(JsonValueKind.Array, body.GetProperty("diagnostics").ValueKind);
        return body;
    }

    protected async Task CreateApplicationAsync(string applicationCode = ApiTestPayloads.ApplicationCode)
    {
        var response = await SendAsync(
            HttpMethod.Post,
            "/api/v1/management/applications",
            $$"""{ "application_code": "{{applicationCode}}", "display_name": "测试应用" }""");
        Assert.Equal(201, (int)response.StatusCode);
    }

    protected async Task<JsonElement> CreateDefinitionAsync(
        string applicationId,
        string definitionType,
        string definitionJson)
    {
        var response = await SendAsync(
            HttpMethod.Post,
            "/api/v1/management/definitions",
            ApiTestPayloads.WrapDefinition(applicationId, definitionType, definitionJson));
        Assert.Equal(201, (int)response.StatusCode);
        return await ReadJsonAsync(response);
    }

    protected async Task SeedValidApplicationPackageAsync()
    {
        await CreateApplicationAsync();
        await CreateDefinitionAsync(
            ApiTestPayloads.ApplicationCode,
            DefinitionContractConstants.TypeEntity,
            ApiTestPayloads.CustomerDefinition());
        await CreateDefinitionAsync(
            ApiTestPayloads.ApplicationCode,
            DefinitionContractConstants.TypeEntity,
            ApiTestPayloads.SalesOrderDefinition());
        await CreateDefinitionAsync(
            ApiTestPayloads.ApplicationCode,
            DefinitionContractConstants.TypeRelationship,
            ApiTestPayloads.RelationshipDefinition());
        await CreateDefinitionAsync(
            ApiTestPayloads.ApplicationCode,
            DefinitionContractConstants.TypeApplication,
            ApiTestPayloads.ApplicationDefinition());
    }
}

internal static class ApiTestPayloads
{
    public const string ApplicationCode = "sales_demo";

    public static string CustomerDefinition(
        int version = 1,
        string applicationId = ApplicationCode,
        string extraField = "") =>
        $$"""
        {
          "definition_id": "customer",
          "definition_type": "entity",
          "schema_version": "1.0.0",
          "definition_version": {{version}},
          "application_id": "{{applicationId}}",
          "name": "客户",
          "content": {
            "code": "Customer",
            "identity": { "strategy": "uuid" },
            "fields": [
              { "field_id": "customer_code", "name": "客户编码", "type": "string", "required": true }{{extraField}}
            ]
          }
        }
        """;

    public static string SalesOrderDefinition(int version = 1, string applicationId = ApplicationCode) =>
        $$"""
        {
          "definition_id": "sales_order",
          "definition_type": "entity",
          "schema_version": "1.0.0",
          "definition_version": {{version}},
          "application_id": "{{applicationId}}",
          "name": "销售订单",
          "content": {
            "code": "SalesOrder",
            "identity": { "strategy": "uuid" },
            "fields": [
              { "field_id": "order_no", "name": "订单编号", "type": "string", "required": true },
              {
                "field_id": "customer_id",
                "name": "客户",
                "type": "reference",
                "required": true,
                "type_config": { "target_entity_id": "customer" }
              }
            ]
          }
        }
        """;

    public static string RelationshipDefinition(int version = 1, string applicationId = ApplicationCode) =>
        $$"""
        {
          "definition_id": "customer_orders",
          "definition_type": "relationship",
          "schema_version": "1.0.0",
          "definition_version": {{version}},
          "application_id": "{{applicationId}}",
          "name": "客户订单",
          "content": {
            "relationship_type": "one_to_many",
            "source": { "entity_id": "customer" },
            "target": { "entity_id": "sales_order" },
            "mapping": { "source_key": "id", "target_field_id": "customer_id" },
            "ownership": "independent",
            "lifecycle": { "delete_policy": "restrict" }
          }
        }
        """;

    public static string ApplicationDefinition(int version = 1, string applicationId = ApplicationCode) =>
        $$"""
        {
          "definition_id": "sales_demo",
          "definition_type": "application",
          "schema_version": "1.0.0",
          "definition_version": {{version}},
          "application_id": "{{applicationId}}",
          "name": "销售管理系统",
          "content": {
            "code": "sales_demo",
            "display_name": "销售管理系统",
            "settings": {
              "default_currency": "CNY",
              "timezone": "Asia/Shanghai",
              "default_language": "zh-CN"
            },
            "definition_references": {
              "entities": ["customer", "sales_order"],
              "relationships": ["customer_orders"]
            }
          }
        }
        """;

    public static string OrphanReferenceEntityDefinition() =>
        """
        {
          "definition_id": "orphan_order",
          "definition_type": "entity",
          "schema_version": "1.0.0",
          "definition_version": 1,
          "application_id": "sales_demo",
          "name": "孤立订单",
          "content": {
            "code": "OrphanOrder",
            "identity": { "strategy": "uuid" },
            "fields": [
              {
                "field_id": "missing_id",
                "name": "缺失引用",
                "type": "reference",
                "required": true,
                "type_config": { "target_entity_id": "missing_entity" }
              }
            ]
          }
        }
        """;

    public static string WrapDefinition(string applicationId, string definitionType, string definitionJson) =>
        $$"""
        {
          "application_id": "{{applicationId}}",
          "definition_type": "{{definitionType}}",
          "definition": {{definitionJson}}
        }
        """;

    public static string WrapVersion(
        string definitionJson,
        string? forgedCreatedBy = null,
        string? forgedModifiedBy = null)
    {
        var forged = new StringBuilder();
        if (!string.IsNullOrWhiteSpace(forgedCreatedBy))
        {
            forged.Append("  \"created_by\": \"").Append(forgedCreatedBy).Append("\",\n");
        }

        if (!string.IsNullOrWhiteSpace(forgedModifiedBy))
        {
            forged.Append("  \"modified_by\": \"").Append(forgedModifiedBy).Append("\",\n");
        }

        return "{\n" + forged + "  \"definition\": " + definitionJson + "\n}";
    }
}
