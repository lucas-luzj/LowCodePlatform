using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using LowCodePlatform.Api.Auth;
using LowCodePlatform.Authorization.Infrastructure.Security;
using LowCodePlatform.BusinessData.Application.Abstractions;
using LowCodePlatform.BusinessData.Contracts;
using LowCodePlatform.BusinessData.IntegrationTests.Support;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace LowCodePlatform.BusinessData.IntegrationTests.Api;

internal sealed class RuntimeApiFactory : WebApplicationFactory<Program>
{
    private readonly string _connectionString;
    private readonly string _apiKey;
    private readonly Guid _operatorId;

    public RuntimeApiFactory(string connectionString, string apiKey, Guid operatorId)
    {
        _connectionString = connectionString;
        _apiKey = apiKey;
        _operatorId = operatorId;
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Development");
        builder.ConfigureAppConfiguration((_, configuration) =>
        {
            configuration.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:PostgreSQL"] = _connectionString,
                // Point the connection factory at a non-existent environment variable so
                // test databases are always selected through the in-memory configuration.
                ["Database:ConnectionStringEnvVar"] = "LOWCODE_RUNTIME_API_TEST_UNUSED_ENV_VAR",
                ["Admin:ApiKey"] = _apiKey,
                ["Admin:OperatorId"] = _operatorId.ToString("D")
            });
        });
    }
}

public abstract class RuntimeApiTestBase : IAsyncLifetime
{
    protected const string DefaultApiKey = "runtime-test-admin-key";
    protected const string RuntimePrincipalApiKey = "runtime-test-principal-key";
    protected static readonly Guid DefaultOperatorId = Guid.Parse("22222222-2222-4222-8222-222222222222");

    private readonly BusinessDataTestDatabase _database = new();
    private RuntimeApiFactory? _factory;

    protected HttpClient Client { get; private set; } = null!;

    public async Task InitializeAsync()
    {
        await _database.InitializeAsync(GetType());

        // Runtime business endpoints reject the shared bootstrap Admin key; seed an independent
        // database-backed principal that reuses DefaultOperatorId so audit assertions stay stable.
        var principalHash = ApiKeyHasher.ComputeSha256Hex(RuntimePrincipalApiKey);
        await _database.ExecuteSqlAsync(
            $$"""
            INSERT INTO auth.principal (id, username, display_name, api_key_hash, is_active)
            VALUES ('{{DefaultOperatorId:D}}', 'runtime.tester', 'Runtime Tester', '{{principalHash}}', TRUE);
            """);

        _factory = new RuntimeApiFactory(_database.ConnectionString, DefaultApiKey, DefaultOperatorId);
        Client = _factory.CreateClient();
        await OnInitializedAsync();
    }

    protected virtual Task OnInitializedAsync() => Task.CompletedTask;

    public async Task DisposeAsync()
    {
        Client?.Dispose();
        if (_factory is not null)
        {
            await _factory.DisposeAsync();
        }

        await _database.DisposeAsync();
    }

    protected Task<long> CountRowsAsync(string tableName) => _database.CountRowsAsync(tableName);

    protected Task ExecuteSqlAsync(string sql) => _database.ExecuteSqlAsync(sql);

    protected async Task SeedRuntimeReadAuthorizationAsync(string applicationCode, IReadOnlyList<string> entityCodes)
    {
        // Runtime record/relation read integration tests use an explicit role and both
        // independent authorization layers: application.access (A3) and entity read
        // (legacy EntityAccessPolicy, which still carries record/field scopes).
        var entityPolicies = string.Join(
            Environment.NewLine,
            entityCodes.Select(entityCode => $$"""
                INSERT INTO auth.access_policy
                    (id, application_id, entity_code, role_code, effect, record_scope_json,
                     field_policies_json, allow_aggregate, priority, is_active)
                SELECT gen_random_uuid(), app.id, '{{entityCode}}', 'runtime_tester', 'permit',
                       '{"kind":"all"}'::jsonb, '{}'::jsonb, TRUE, 100, TRUE
                FROM definition.application app
                WHERE app.application_code = '{{applicationCode}}'
                ON CONFLICT (application_id, entity_code, role_code) DO NOTHING;
                """));

        await _database.ExecuteSqlAsync($$"""
            INSERT INTO auth.role (id, code, name)
            VALUES (gen_random_uuid(), 'runtime_tester', 'Runtime Integration Tester')
            ON CONFLICT (code) DO NOTHING;

            INSERT INTO auth.principal_role (principal_id, role_id)
            SELECT '{{DefaultOperatorId:D}}', role.id
            FROM auth.role role
            WHERE role.code = 'runtime_tester'
            ON CONFLICT DO NOTHING;

            INSERT INTO auth.resource_policy
                (id, application_id, resource_type, resource_id, action, effect,
                 subject_type, subject_id, department_scope, department_id, status)
            SELECT gen_random_uuid(), app.id, 'application', app.application_code, 'access', 'permit',
                   'role', 'runtime_tester', 'global', NULL, 'active'
            FROM definition.application app
            WHERE app.application_code = '{{applicationCode}}'
            ON CONFLICT DO NOTHING;

            INSERT INTO auth.resource_policy_revision (application_id, revision)
            SELECT app.id, 1
            FROM definition.application app
            WHERE app.application_code = '{{applicationCode}}'
            ON CONFLICT (application_id) DO NOTHING;
            {{entityPolicies}}
            """);
    }

    protected Task<HttpResponseMessage> SendAsync(
        HttpMethod method,
        string path,
        string? json = null,
        bool authenticated = true,
        Action<HttpRequestMessage>? configure = null)
    {
        var request = new HttpRequestMessage(method, path);
        if (authenticated)
        {
            var credential = path.StartsWith("/api/v1/management/", StringComparison.Ordinal)
                ? DefaultApiKey
                : RuntimePrincipalApiKey;
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", credential);
        }

        if (json is not null)
        {
            request.Content = new StringContent(json, Encoding.UTF8, "application/json");
        }

        configure?.Invoke(request);
        return Client.SendAsync(request);
    }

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
        var correlationId = body.GetProperty("correlation_id").GetString();
        Assert.False(string.IsNullOrWhiteSpace(correlationId));
        Assert.False(body.TryGetProperty("stackTrace", out _));

        var headerCorrelation = response.Headers.TryGetValues("X-Correlation-Id", out var values)
            ? values.FirstOrDefault()
            : null;
        if (headerCorrelation is not null)
        {
            Assert.Equal(correlationId, headerCorrelation);
        }

        return body;
    }

    protected async Task<JsonElement> ImportPackageAsync(IReadOnlyList<string> documents)
    {
        var body = "[" + string.Join(",", documents) + "]";
        var response = await SendAsync(HttpMethod.Post, "/api/v1/management/packages/import", body);
        Assert.Equal(201, (int)response.StatusCode);
        return await ReadJsonAsync(response);
    }

    protected async Task PublishDefinitionAsync(string applicationCode, string definitionType, string definitionId)
    {
        var response = await SendAsync(
            HttpMethod.Post,
            $"/api/v1/management/definitions/{Uri.EscapeDataString(applicationCode)}/{definitionType}/{Uri.EscapeDataString(definitionId)}/publish");
        Assert.Equal(200, (int)response.StatusCode);
    }

    protected async Task SeedSalesDemoAsync()
    {
        var packageDirectory = Path.Combine(
            FindRepositoryRoot(),
            "definitions",
            "applications",
            "sales-demo");
        var files = Directory
            .EnumerateFiles(packageDirectory, "*.json", SearchOption.AllDirectories)
            .OrderBy(path => path, StringComparer.Ordinal)
            .ToList();
        Assert.Equal(8, files.Count);

        await ImportPackageAsync(files.Select(File.ReadAllText).ToList());

        foreach (var entity in new[] { "customer", "product", "sales_order", "sales_order_item" })
        {
            await PublishDefinitionAsync("sales_demo", "entity", entity);
        }

        foreach (var relationship in new[] { "customer_orders", "order_items", "item_product" })
        {
            await PublishDefinitionAsync("sales_demo", "relationship", relationship);
        }

        await SeedRuntimeReadAuthorizationAsync(
            "sales_demo",
            ["customer", "product", "sales_order", "sales_order_item"]);
    }

    protected async Task SeedAggregatePackageAsync()
    {
        await ImportPackageAsync(RuntimeApiPayloads.AggregatePackage);
        await PublishDefinitionAsync("agg_app", "entity", "agg_parent");
        await PublishDefinitionAsync("agg_app", "entity", "agg_child");
        await PublishDefinitionAsync("agg_app", "relationship", "agg_parent_children");
        await SeedRuntimeReadAuthorizationAsync("agg_app", ["agg_parent", "agg_child"]);
    }

    protected async Task SeedRelationPackageAsync()
    {
        await ImportPackageAsync(RuntimeApiPayloads.RelationPackage);
        await PublishDefinitionAsync("rel_app", "entity", "rel_article");
        await PublishDefinitionAsync("rel_app", "entity", "rel_tag");
        await PublishDefinitionAsync("rel_app", "entity", "rel_article_tag");
        await PublishDefinitionAsync("rel_app", "relationship", "rel_article_tags");
        await SeedRuntimeReadAuthorizationAsync("rel_app", ["rel_article", "rel_tag", "rel_article_tag"]);
    }

    protected static string RecordPath(string applicationCode, string entityCode) =>
        $"/api/v1/runtime/applications/{applicationCode}/entities/{entityCode}/records";

    protected static string RelationLinksPath(string applicationCode, string relationshipCode) =>
        $"/api/v1/runtime/applications/{applicationCode}/relationships/{relationshipCode}/links";

    protected async Task<JsonElement> CreateCustomerAsync(string customerCode, string name)
    {
        var id = await SeedBusinessRecordAsync(
            "sales_demo", "customer",
            $$""" { "customer_code": "{{customerCode}}", "name": "{{name}}" } """);
        using var document = JsonDocument.Parse($$""" { "id": "{{id:D}}" } """);
        return document.RootElement.Clone();
    }

    protected async Task<Guid> SeedBusinessRecordAsync(string applicationCode, string entityCode, string dataJson)
    {
        var factory = _factory ?? throw new InvalidOperationException("Runtime API factory is not initialized.");
        await using var scope = factory.Services.CreateAsyncScope();
        var services = scope.ServiceProvider;
        var identityResolver = services.GetRequiredService<IRecordIdentityResolver>();
        var mappingResolver = services.GetRequiredService<IStorageMappingResolver>();
        var entity = await identityResolver.ResolvePublishedEntityAsync(
            applicationCode, entityCode, cancellationToken: CancellationToken.None);
        var executionContext = new BusinessExecutionContext
        {
            ExecutionId = Guid.NewGuid(),
            PrincipalId = DefaultOperatorId,
            InitiatorId = DefaultOperatorId,
            CurrentDepartmentId = null,
            Source = "business-data-integration-fixture",
            CorrelationId = Guid.NewGuid().ToString("N"),
            ApplicationReleaseId = string.Empty
        };
        var mapping = await mappingResolver.ResolveOrCompileAsync(entity, executionContext, CancellationToken.None);
        return await _database.SeedBusinessRecordAsync(
            entity.ApplicationDbId, entity.EntityCode, DefaultOperatorId,
            entity.DefinitionVersion, mapping.MappingVersion, dataJson);
    }

    private static string FindRepositoryRoot()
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
}

internal static class RuntimeApiPayloads
{
    public static readonly IReadOnlyList<string> AggregatePackage =
    [
        """
        {
          "definition_id": "agg_app",
          "definition_type": "application",
          "schema_version": "1.0.0",
          "definition_version": 1,
          "application_id": "agg_app",
          "name": "聚合测试应用",
          "content": {
            "code": "agg_app",
            "display_name": "聚合测试应用",
            "settings": {
              "default_currency": "CNY",
              "timezone": "Asia/Shanghai",
              "default_language": "zh-CN"
            },
            "definition_references": {
              "entities": ["agg_parent", "agg_child"],
              "relationships": ["agg_parent_children"]
            }
          }
        }
        """,
        """
        {
          "definition_id": "agg_parent",
          "definition_type": "entity",
          "schema_version": "1.0.0",
          "definition_version": 1,
          "application_id": "agg_app",
          "name": "聚合父实体",
          "content": {
            "code": "AggParent",
            "identity": { "strategy": "uuid" },
            "fields": [
              { "field_id": "title", "name": "标题", "type": "string", "required": true }
            ]
          }
        }
        """,
        """
        {
          "definition_id": "agg_child",
          "definition_type": "entity",
          "schema_version": "1.0.0",
          "definition_version": 1,
          "application_id": "agg_app",
          "name": "聚合子实体",
          "content": {
            "code": "AggChild",
            "identity": { "strategy": "uuid" },
            "fields": [
              {
                "field_id": "parent_id",
                "name": "父记录",
                "type": "reference",
                "required": true,
                "type_config": { "target_entity_id": "agg_parent" }
              },
              { "field_id": "label", "name": "标签", "type": "string", "required": true }
            ]
          }
        }
        """,
        """
        {
          "definition_id": "agg_parent_children",
          "definition_type": "relationship",
          "schema_version": "1.0.0",
          "definition_version": 1,
          "application_id": "agg_app",
          "name": "父子关系",
          "content": {
            "relationship_type": "one_to_many",
            "source": { "entity_id": "agg_parent" },
            "target": { "entity_id": "agg_child" },
            "mapping": { "source_key": "id", "target_field_id": "parent_id" },
            "ownership": "aggregate_child",
            "lifecycle": { "delete_policy": "cascade" }
          }
        }
        """
    ];

    public static readonly IReadOnlyList<string> RelationPackage =
    [
        """
        {
          "definition_id": "rel_app",
          "definition_type": "application",
          "schema_version": "1.0.0",
          "definition_version": 1,
          "application_id": "rel_app",
          "name": "关系测试应用",
          "content": {
            "code": "rel_app",
            "display_name": "关系测试应用",
            "settings": {
              "default_currency": "CNY",
              "timezone": "Asia/Shanghai",
              "default_language": "zh-CN"
            },
            "definition_references": {
              "entities": ["rel_article", "rel_tag", "rel_article_tag"],
              "relationships": ["rel_article_tags"]
            }
          }
        }
        """,
        """
        {
          "definition_id": "rel_article",
          "definition_type": "entity",
          "schema_version": "1.0.0",
          "definition_version": 1,
          "application_id": "rel_app",
          "name": "文章",
          "content": {
            "code": "RelArticle",
            "identity": { "strategy": "uuid" },
            "fields": [
              { "field_id": "title", "name": "标题", "type": "string", "required": true }
            ]
          }
        }
        """,
        """
        {
          "definition_id": "rel_tag",
          "definition_type": "entity",
          "schema_version": "1.0.0",
          "definition_version": 1,
          "application_id": "rel_app",
          "name": "标签",
          "content": {
            "code": "RelTag",
            "identity": { "strategy": "uuid" },
            "fields": [
              { "field_id": "name", "name": "名称", "type": "string", "required": true }
            ]
          }
        }
        """,
        """
        {
          "definition_id": "rel_article_tag",
          "definition_type": "entity",
          "schema_version": "1.0.0",
          "definition_version": 1,
          "application_id": "rel_app",
          "name": "文章标签关联",
          "content": {
            "code": "RelArticleTag",
            "identity": { "strategy": "uuid" },
            "fields": [
              {
                "field_id": "article_id",
                "name": "文章",
                "type": "reference",
                "required": true,
                "type_config": { "target_entity_id": "rel_article" }
              },
              {
                "field_id": "tag_id",
                "name": "标签",
                "type": "reference",
                "required": true,
                "type_config": { "target_entity_id": "rel_tag" }
              }
            ]
          }
        }
        """,
        """
        {
          "definition_id": "rel_article_tags",
          "definition_type": "relationship",
          "schema_version": "1.0.0",
          "definition_version": 1,
          "application_id": "rel_app",
          "name": "文章标签关系",
          "content": {
            "relationship_type": "many_to_many",
            "source": { "entity_id": "rel_article" },
            "target": { "entity_id": "rel_tag" },
            "mapping": {
              "junction_entity_id": "rel_article_tag",
              "source_field_id": "article_id",
              "target_field_id": "tag_id"
            },
            "ownership": "independent",
            "lifecycle": { "delete_policy": "restrict" }
          }
        }
        """
    ];
}
