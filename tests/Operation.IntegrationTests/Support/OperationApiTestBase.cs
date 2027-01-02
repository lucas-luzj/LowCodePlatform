using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using LowCodePlatform.Authorization.Contracts;
using LowCodePlatform.Authorization.Infrastructure.Security;
using LowCodePlatform.BusinessData.Application.Abstractions;
using LowCodePlatform.BusinessData.Contracts;
using LowCodePlatform.Operation.IntegrationTests.Support;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Xunit;

namespace LowCodePlatform.Operation.IntegrationTests.Support;

public sealed class OperationApiFactory : WebApplicationFactory<Program>
{
    private readonly string _connectionString;
    private readonly string _apiKey;
    private readonly Guid _operatorId;
    private readonly Action<IServiceCollection>? _configureServices;

    public OperationApiFactory(
        string connectionString,
        string apiKey,
        Guid operatorId,
        Action<IServiceCollection>? configureServices = null)
    {
        _connectionString = connectionString;
        _apiKey = apiKey;
        _operatorId = operatorId;
        _configureServices = configureServices;
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Development");
        builder.ConfigureAppConfiguration((_, configuration) =>
        {
            var settings = new Dictionary<string, string?>
            {
                ["ConnectionStrings:PostgreSQL"] = _connectionString,
                ["Database:ConnectionStringEnvVar"] = "LOWCODE_OPERATION_API_TEST_UNUSED_ENV_VAR",
                ["Admin:ApiKey"] = _apiKey,
                ["Admin:OperatorId"] = _operatorId.ToString("D"),
                ["Query:CursorSigningKey"] = "operation-api-test-cursor-signing-key-0123456789",
                ["WorkflowTaskInputEncryption:Key"] = "AAECAwQFBgcICQoLDA0ODxAREhMUFRYXGBkaGxwdHh8="
            };
            configuration.AddInMemoryCollection(settings);
        });

        if (_configureServices is not null)
        {
            builder.ConfigureTestServices(_configureServices);
        }
    }
}

public abstract class OperationApiTestBase : IAsyncLifetime
{
    protected const string DefaultApiKey = "operation-test-admin-key";
    protected const string RuntimeWriterApiKey = "sk-operation-runtime-writer-key";
    protected const string OperatorApiKey = "sk-operation-operator-key";
    protected const string DeniedApiKey = "sk-operation-denied-key";
    protected const string SalesDemoApplication = "sales_demo";
    protected const string SalesOperatorRole = "sales_operator";
    protected const string ViewerRole = "viewer";
    protected const string SubmitOperationId = "submit_sales_order";
    protected static readonly Guid DefaultOperatorId = Guid.Parse("44444444-4444-4444-8444-444444444444");

    private readonly OperationTestDatabase _database = new();
    private OperationApiFactory? _factory;

    protected HttpClient Client { get; private set; } = null!;

    protected OperationTestDatabase Database => _database;

    protected Guid ApplicationId { get; private set; }

    protected Guid DepartmentId { get; private set; }

    protected Guid RuntimeWriterId { get; private set; }

    protected Guid OperatorId { get; private set; }

    protected Guid DeniedPrincipalId { get; private set; }

    protected Guid CustomerId { get; private set; }

    protected Guid OrderId { get; private set; }

    public async Task InitializeAsync()
    {
        await _database.InitializeAsync(GetType());

        _factory = CreateFactory();
        Client = _factory.CreateClient();

        await SeedSalesDemoAsync();
        await SeedAuthorizationAsync();
        await SeedBusinessRecordsAsync();
        await RegisterAndPublishAsync(SubmitOperationId, BuildSubmitSalesOrderDefinition());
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

    protected OperationApiFactory CreateFactory(Action<IServiceCollection>? configureServices = null) =>
        new(_database.ConnectionString, DefaultApiKey, DefaultOperatorId, configureServices);

    protected Task<HttpResponseMessage> SendAsync(
        HttpMethod method,
        string path,
        string? json = null,
        string? apiKey = DefaultApiKey,
        Action<HttpRequestMessage>? configure = null)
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

        configure?.Invoke(request);
        return Client.SendAsync(request);
    }

    protected Task<HttpResponseMessage> ExecuteOperationAsync(
        string operationId,
        string bodyJson,
        string? apiKey = OperatorApiKey,
        Action<HttpRequestMessage>? configure = null) =>
        SendAsync(
            HttpMethod.Post,
            $"/api/v1/runtime/applications/{SalesDemoApplication}/operations/{operationId}/execute",
            bodyJson,
            apiKey,
            configure);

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
        var body = await ReadJsonAsync(response);
        Assert.True(expectedStatusCode == (int)response.StatusCode, body.ToString());
        Assert.Equal(expectedCode, body.GetProperty("code").GetString());
        Assert.False(string.IsNullOrWhiteSpace(body.GetProperty("message").GetString()));
        Assert.False(string.IsNullOrWhiteSpace(body.GetProperty("correlation_id").GetString()));
        Assert.False(body.TryGetProperty("stackTrace", out _));
        return body;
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

        var body = "[" + string.Join(",", files.Select(File.ReadAllText)) + "]";
        using var importResponse = await SendAsync(HttpMethod.Post, "/api/v1/management/packages/import", body);
        Assert.Equal(201, (int)importResponse.StatusCode);

        foreach (var entity in new[] { "customer", "product", "sales_order", "sales_order_item" })
        {
            await PublishDefinitionAsync("entity", entity);
        }

        foreach (var relationship in new[] { "customer_orders", "order_items", "item_product" })
        {
            await PublishDefinitionAsync("relationship", relationship);
        }
    }

    protected async Task PublishDefinitionAsync(string definitionType, string definitionId)
    {
        using var response = await SendAsync(
            HttpMethod.Post,
            $"/api/v1/management/definitions/{SalesDemoApplication}/{definitionType}/{Uri.EscapeDataString(definitionId)}/publish");
        Assert.Equal(200, (int)response.StatusCode);
    }

    protected async Task SeedAuthorizationAsync()
    {
        var applicationId = await Database.GetApplicationDbIdAsync(SalesDemoApplication)
            ?? throw new InvalidOperationException("sales_demo application was not seeded.");
        ApplicationId = applicationId;

        DepartmentId = await Database.CreateDepartmentAsync("dept_sales", "销售部");
        await Database.CreateRoleAsync(SalesOperatorRole, "销售操作员");
        await Database.CreateRoleAsync(ViewerRole, "只读观察者");

        RuntimeWriterId = await Database.CreatePrincipalAsync(
            "runtime.writer",
            ApiKeyHasher.ComputeSha256Hex(RuntimeWriterApiKey),
            isActive: true,
            departmentId: DepartmentId,
            displayName: "Runtime Writer");
        await Database.AssignRoleAsync(RuntimeWriterId, SalesOperatorRole);
        await Database.UpsertMembershipAsync(RuntimeWriterId, DepartmentId, isPrimary: true);

        OperatorId = await Database.CreatePrincipalAsync(
            "sales.operator",
            ApiKeyHasher.ComputeSha256Hex(OperatorApiKey),
            isActive: true,
            departmentId: DepartmentId,
            displayName: "Sales Operator");
        await Database.AssignRoleAsync(OperatorId, SalesOperatorRole);
        await Database.UpsertMembershipAsync(OperatorId, DepartmentId, isPrimary: true);

        DeniedPrincipalId = await Database.CreatePrincipalAsync(
            "sales.viewer",
            ApiKeyHasher.ComputeSha256Hex(DeniedApiKey),
            isActive: true,
            departmentId: DepartmentId,
            displayName: "Sales Viewer");
        await Database.AssignRoleAsync(DeniedPrincipalId, ViewerRole);
        await Database.UpsertMembershipAsync(DeniedPrincipalId, DepartmentId, isPrimary: true);

        // The shared legacy-record fixture creates customer and sales_order before each
        // test; other Operation/BEP scenarios also seed product and sales_order_item. Every
        // fixture entity therefore needs its own explicit entity PDP policy. Application access
        // remains an independent A3 resource policy below and is never inferred from these rows.
        foreach (var entityCode in new[] { "customer", "product", "sales_order", "sales_order_item" })
        {
            var policy = new EntityAccessPolicy(
                Id: Guid.NewGuid(),
                ApplicationId: ApplicationId,
                EntityCode: entityCode,
                RoleCode: SalesOperatorRole,
                Effect: AuthorizationContractConstants.EffectPermit,
                RecordScope: RecordScopeAst.All(),
                FieldPolicies: new Dictionary<string, FieldPolicyRule>(StringComparer.Ordinal),
                AllowAggregate: false,
                Priority: 100,
                IsActive: true);
            await Database.Policies.SavePolicyAsync(policy);
        }

        await using var connection = await Database.OpenConnectionAsync();
        foreach (var roleCode in new[] { SalesOperatorRole, ViewerRole })
        {
            await using var applicationPolicy = new NpgsqlCommand(
                """
                INSERT INTO auth.resource_policy
                    (id, application_id, resource_type, resource_id, action, effect,
                     subject_type, subject_id, department_scope, department_id, status)
                VALUES
                    (gen_random_uuid(), @application_id, 'application', 'sales_demo', 'access', 'permit',
                     'role', @role_code, 'global', NULL, 'active')
                ON CONFLICT DO NOTHING;

                INSERT INTO auth.resource_policy_revision (application_id, revision)
                VALUES (@application_id, 1)
                ON CONFLICT (application_id) DO UPDATE
                SET revision = auth.resource_policy_revision.revision + 1,
                    updated_at = now();
                """,
                connection);
            applicationPolicy.Parameters.AddWithValue("application_id", ApplicationId);
            applicationPolicy.Parameters.AddWithValue("role_code", roleCode);
            await applicationPolicy.ExecuteNonQueryAsync();
        }
    }

    protected async Task SeedBusinessRecordsAsync()
    {
        CustomerId = await CreateRecordAsync(
            "customer",
            """
            {
              "customer_code": "C-001",
              "name": "测试客户",
              "contact_phone": "13800138000",
              "address": "测试地址"
            }
            """);

        OrderId = await CreateOrderAsync("SO-001", "draft");
    }

    protected Task<Guid> CreateRecordAsync(string entityCode, string dataJson) =>
        SeedBusinessRecordAsync(SalesDemoApplication, entityCode, RuntimeWriterId, dataJson);

    /// <summary>
    /// Provisions the production storage mapping, then seeds data into the isolated PostgreSQL
    /// database without using disabled legacy runtime CRUD endpoints.
    /// </summary>
    protected async Task<Guid> SeedBusinessRecordAsync(
        string applicationCode,
        string entityCode,
        Guid ownerPrincipalId,
        string dataJson)
    {
        var factory = _factory ?? throw new InvalidOperationException("The Operation test API factory is not initialized.");
        using var scope = factory.Services.CreateScope();
        var services = scope.ServiceProvider;
        var identityResolver = services.GetRequiredService<IRecordIdentityResolver>();
        var mappingResolver = services.GetRequiredService<IStorageMappingResolver>();

        var entity = await identityResolver.ResolvePublishedEntityAsync(
            applicationCode,
            entityCode,
            cancellationToken: CancellationToken.None);
        var context = new BusinessExecutionContext
        {
            ExecutionId = Guid.NewGuid(),
            PrincipalId = ownerPrincipalId,
            InitiatorId = ownerPrincipalId,
            CurrentDepartmentId = DepartmentId,
            Source = "integration-test-fixture",
            CorrelationId = Guid.NewGuid().ToString("N"),
            ApplicationReleaseId = string.Empty
        };
        var mapping = await mappingResolver.ResolveOrCompileAsync(entity, context, CancellationToken.None);

        return await Database.SeedBusinessRecordAsync(
            entity.ApplicationDbId,
            entity.EntityCode,
            ownerPrincipalId,
            entity.DefinitionVersion,
            mapping.MappingVersion,
            dataJson);
    }

    protected Task<Guid> CreateOrderAsync(string orderNo, string businessStatus) =>
        CreateRecordAsync(
            "sales_order",
            $$"""
            {
              "order_no": "{{orderNo}}",
              "customer_id": "{{CustomerId:D}}",
              "order_date": "2026-12-28",
              "business_status": "{{businessStatus}}",
              "total_amount": { "amount": "100.00", "currency": "CNY" }
            }
            """);

    protected async Task RegisterAndPublishAsync(string operationId, string definitionJson)
    {
        using var registerResponse = await SendAsync(
            HttpMethod.Post,
            "/api/v1/management/operations",
            $$"""{ "application_code": "{{SalesDemoApplication}}", "definition": {{definitionJson}} }""");
        Assert.Equal(201, (int)registerResponse.StatusCode);

        using var publishResponse = await SendAsync(
            HttpMethod.Post,
            $"/api/v1/management/operations/{SalesDemoApplication}/{operationId}/publish");
        Assert.Equal(200, (int)publishResponse.StatusCode);
    }

    protected string BuildExecuteBody(
        Guid targetRecordId,
        string? idempotencyKey = null,
        int? expectedVersion = 1,
        string inputJson = """{ "confirm": true }""",
        int? operationVersion = null)
    {
        var node = new JsonObject
        {
            ["input"] = JsonNode.Parse(inputJson),
            ["target_record_id"] = targetRecordId.ToString("D")
        };
        if (operationVersion is { } version)
        {
            node["operation_version"] = version;
        }

        if (idempotencyKey is not null)
        {
            node["idempotency_key"] = idempotencyKey;
        }

        if (expectedVersion is { } expected)
        {
            node["expected_version"] = expected;
        }

        return node.ToJsonString();
    }

    protected static string BuildSubmitSalesOrderDefinition(
        string operationId = SubmitOperationId,
        int version = 1,
        string targetEntityId = "sales_order")
    {
        var node = CreateBaseSubmitDefinition(operationId, version, targetEntityId);
        return node.ToJsonString();
    }

    protected static JsonObject CreateBaseSubmitDefinition(
        string operationId = SubmitOperationId,
        int version = 1,
        string targetEntityId = "sales_order") =>
        new()
        {
            ["operation_id"] = operationId,
            ["version"] = version,
            ["name"] = "提交销售订单",
            ["description"] = "将草稿销售订单提交审批",
            ["target"] = new JsonObject
            {
                ["entity_id"] = targetEntityId
            },
            ["input_schema"] = new JsonObject
            {
                ["type"] = "object",
                ["additionalProperties"] = false,
                ["required"] = new JsonArray("confirm"),
                ["properties"] = new JsonObject
                {
                    ["confirm"] = new JsonObject { ["type"] = "boolean" },
                    ["note"] = new JsonObject { ["type"] = "string" }
                }
            },
            ["output_schema"] = new JsonObject
            {
                ["type"] = "object",
                ["additionalProperties"] = false,
                ["required"] = new JsonArray("record_id", "version", "data"),
                ["properties"] = new JsonObject
                {
                    ["record_id"] = new JsonObject { ["type"] = "string" },
                    ["version"] = new JsonObject { ["type"] = "integer" },
                    ["data"] = new JsonObject { ["type"] = "object" }
                }
            },
            ["preconditions"] = new JsonArray
            {
                new JsonObject
                {
                    ["precondition_id"] = "confirm_submit",
                    ["expression"] = new JsonObject
                    {
                        ["kind"] = "binary",
                        ["op"] = "eq",
                        ["left"] = new JsonObject { ["kind"] = "input_ref", ["path"] = "confirm" },
                        ["right"] = new JsonObject { ["kind"] = "literal", ["value"] = true }
                    },
                    ["message"] = "提交需要确认"
                }
            },
            ["authorization"] = new JsonObject
            {
                ["action"] = "sales_order.submit"
            },
            ["invariants"] = new JsonArray
            {
                new JsonObject
                {
                    ["invariant_id"] = "status_becomes_submitted",
                    ["expression"] = new JsonObject
                    {
                        ["kind"] = "binary",
                        ["op"] = "eq",
                        ["left"] = new JsonObject { ["kind"] = "field_ref", ["field"] = "business_status" },
                        ["right"] = new JsonObject { ["kind"] = "literal", ["value"] = "submitted" }
                    },
                    ["message"] = "订单状态必须为 submitted"
                }
            },
            ["rules"] = new JsonArray
            {
                new JsonObject
                {
                    ["rule_id"] = "status_not_cancelled",
                    ["version"] = 1,
                    ["phase"] = "validation",
                    ["expression"] = new JsonObject
                    {
                        ["kind"] = "binary",
                        ["op"] = "ne",
                        ["left"] = new JsonObject { ["kind"] = "field_ref", ["field"] = "business_status" },
                        ["right"] = new JsonObject { ["kind"] = "literal", ["value"] = "cancelled" }
                    }
                }
            },
            ["state_transitions"] = new JsonArray
            {
                new JsonObject
                {
                    ["field_id"] = "business_status",
                    ["from"] = "draft",
                    ["to"] = "submitted"
                }
            },
            ["transaction_policy"] = new JsonObject { ["mode"] = "single_transaction" },
            ["concurrency_policy"] = new JsonObject
            {
                ["mode"] = "version",
                ["field_id"] = "version"
            },
            ["idempotency_policy"] = new JsonObject
            {
                ["required"] = true,
                ["retention_seconds"] = 86400
            },
            ["effects"] = new JsonArray
            {
                new JsonObject
                {
                    ["type"] = "set_field",
                    ["field_id"] = "business_status",
                    ["value"] = new JsonObject { ["kind"] = "literal", ["value"] = "submitted" }
                }
            },
            ["domain_events"] = new JsonArray
            {
                new JsonObject
                {
                    ["event_type"] = "sales_order.submitted",
                    ["payload_schema"] = new JsonObject { ["type"] = "object" }
                }
            },
            ["audit_policy"] = new JsonObject
            {
                ["strong"] = true,
                ["sensitive_fields"] = new JsonArray("customer_id", "total_amount")
            },
            ["failure_policy"] = new JsonObject
            {
                ["business_rejection"] = "Rejected",
                ["technical_failure"] = "Failed",
                ["outcome_unknown"] = "OutcomeUnknown",
                ["retry_on_unknown"] = false
            },
            ["compensation_policy"] = new JsonObject { ["mode"] = "none" }
        };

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
