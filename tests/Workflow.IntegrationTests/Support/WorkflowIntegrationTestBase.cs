using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using LowCodePlatform.Authorization.Application.Abstractions;
using LowCodePlatform.Authorization.Contracts;
using LowCodePlatform.Authorization.Infrastructure.Security;
using LowCodePlatform.BusinessData.Application.Abstractions;
using LowCodePlatform.BusinessData.Contracts;
using LowCodePlatform.Workflow.Application.Abstractions;
using LowCodePlatform.Workflow.Contracts;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Xunit;

namespace LowCodePlatform.Workflow.IntegrationTests.Support;

public abstract class WorkflowIntegrationTestBase : IAsyncLifetime
{
    protected const string DefaultApiKey = "workflow-test-admin-key";
    protected const string RuntimeWriterApiKey = "sk-workflow-runtime-writer-key";
    protected const string OperatorApiKey = "sk-workflow-operator-key";
    protected const string ManagerApiKey = "sk-workflow-manager-key";
    protected const string Manager2ApiKey = "sk-workflow-manager2-key";
    protected const string OutsiderApiKey = "sk-workflow-outsider-key";
    protected const string SalesDemoApplication = "sales_demo";
    protected const string SalesOperatorRole = "sales_operator";
    protected const string SalesManagerRole = "sales_manager";
    protected const string ViewerRole = "viewer";
    protected static readonly Guid DefaultOperatorId = Guid.Parse("44444444-4444-4444-8444-444444444444");

    private readonly WorkflowTestDatabase _database = new();
    private readonly List<WorkflowApiFactory> _factories = [];
    private WorkflowApiFactory? _factory;

    protected HttpClient Client { get; private set; } = null!;

    protected WorkflowTestDatabase Database => _database;

    protected WorkflowApiFactory Factory => _factory!;

    protected Guid ApplicationId { get; private set; }

    protected Guid DepartmentId { get; private set; }

    protected Guid RuntimeWriterId { get; private set; }

    protected Guid OperatorId { get; private set; }

    protected Guid ManagerId { get; private set; }

    protected Guid Manager2Id { get; private set; }

    protected Guid OutsiderId { get; private set; }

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
    }

    public async Task DisposeAsync()
    {
        Client?.Dispose();
        foreach (var factory in _factories)
        {
            await factory.DisposeAsync();
        }

        await _database.DisposeAsync();
    }

    protected WorkflowApiFactory CreateFactory(Action<IServiceCollection>? configureServices = null)
    {
        var factory = new WorkflowApiFactory(_database.ConnectionString, DefaultApiKey, DefaultOperatorId, configureServices);
        _factories.Add(factory);
        return factory;
    }

    protected async Task<T> WithRuntimeAsync<T>(
        Func<IWorkflowRuntime, Task<T>> action,
        WorkflowApiFactory? factory = null)
    {
        await using var scope = (factory ?? Factory).Services.CreateAsyncScope();
        var runtime = scope.ServiceProvider.GetRequiredService<IWorkflowRuntime>();
        return await action(runtime).ConfigureAwait(false);
    }

    protected async Task WithRuntimeAsync(
        Func<IWorkflowRuntime, Task> action,
        WorkflowApiFactory? factory = null)
    {
        await using var scope = (factory ?? Factory).Services.CreateAsyncScope();
        var runtime = scope.ServiceProvider.GetRequiredService<IWorkflowRuntime>();
        await action(runtime).ConfigureAwait(false);
    }

    protected async Task<PrincipalContext> GetPrincipalAsync(Guid principalId, WorkflowApiFactory? factory = null)
    {
        await using var scope = (factory ?? Factory).Services.CreateAsyncScope();
        var directory = scope.ServiceProvider.GetRequiredService<IPrincipalDirectory>();
        return await directory.GetByIdAsync(principalId, null).ConfigureAwait(false)
            ?? throw new InvalidOperationException($"Principal '{principalId:D}' was not found.");
    }

    protected async Task<WorkflowDefinitionRecord> RegisterWorkflowAsync(
        WorkflowDefinitionDocument document,
        bool publish = true)
    {
        await using var scope = Factory.Services.CreateAsyncScope();
        var repository = scope.ServiceProvider.GetRequiredService<IWorkflowDefinitionRepository>();
        var record = await repository
            .RegisterDraftAsync(SalesDemoApplication, document, DefaultOperatorId)
            .ConfigureAwait(false);
        if (publish)
        {
            record = await repository
                .PublishAsync(SalesDemoApplication, document.WorkflowId, record.Version, DefaultOperatorId)
                .ConfigureAwait(false);
        }

        return record;
    }

    protected async Task<WorkflowInstanceDetail> StartWorkflowAsync(
        string workflowId,
        int? version = null,
        JsonElement? input = null,
        JsonElement? context = null,
        Guid? principalId = null,
        string? businessKey = null,
        WorkflowApiFactory? factory = null)
    {
        var principal = await GetPrincipalAsync(principalId ?? OperatorId, factory).ConfigureAwait(false);
        var targetFactory = factory ?? Factory;
        return await WithRuntimeAsync(
            runtime => runtime.StartAsync(new WorkflowStartCommand(
                SalesDemoApplication,
                workflowId,
                version,
                businessKey,
                "sales_order",
                OrderId,
                input,
                context,
                principal,
                "corr-" + Guid.NewGuid().ToString("N"))),
            targetFactory).ConfigureAwait(false);
    }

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

    protected static async Task<JsonElement> ReadJsonAsync(HttpResponseMessage response)
    {
        var text = await response.Content.ReadAsStringAsync();
        using var document = JsonDocument.Parse(text);
        return document.RootElement.Clone();
    }

    protected static JsonElement Json(string json)
    {
        using var document = JsonDocument.Parse(json);
        return document.RootElement.Clone();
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

    protected async Task GrantApplicationAccessAsync(string roleCode)
    {
        await using var connection = await Database.OpenConnectionAsync();
        await using var command = new NpgsqlCommand(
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
        command.Parameters.AddWithValue("application_id", ApplicationId);
        command.Parameters.AddWithValue("role_code", roleCode);
        await command.ExecuteNonQueryAsync();
    }

    protected async Task SeedAuthorizationAsync()
    {
        var applicationId = await Database.GetApplicationDbIdAsync(SalesDemoApplication)
            ?? throw new InvalidOperationException("sales_demo application was not seeded.");
        ApplicationId = applicationId;

        DepartmentId = await Database.CreateDepartmentAsync("sales", "销售部");
        await Database.CreateRoleAsync(SalesOperatorRole, "销售操作员");
        await Database.CreateRoleAsync(SalesManagerRole, "销售经理");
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

        ManagerId = await Database.CreatePrincipalAsync(
            "sales.manager",
            ApiKeyHasher.ComputeSha256Hex(ManagerApiKey),
            isActive: true,
            departmentId: DepartmentId,
            displayName: "Sales Manager");
        await Database.AssignRoleAsync(ManagerId, SalesManagerRole);
        await Database.UpsertMembershipAsync(ManagerId, DepartmentId, isPrimary: true);

        Manager2Id = await Database.CreatePrincipalAsync(
            "sales.manager2",
            ApiKeyHasher.ComputeSha256Hex(Manager2ApiKey),
            isActive: true,
            departmentId: DepartmentId,
            displayName: "Sales Manager 2");
        await Database.AssignRoleAsync(Manager2Id, SalesManagerRole);
        await Database.UpsertMembershipAsync(Manager2Id, DepartmentId, isPrimary: true);

        OutsiderId = await Database.CreatePrincipalAsync(
            "sales.viewer",
            ApiKeyHasher.ComputeSha256Hex(OutsiderApiKey),
            isActive: true,
            departmentId: DepartmentId,
            displayName: "Sales Viewer");
        await Database.AssignRoleAsync(OutsiderId, ViewerRole);
        await Database.UpsertMembershipAsync(OutsiderId, DepartmentId, isPrimary: true);

        foreach (var roleCode in new[] { SalesOperatorRole, SalesManagerRole, ViewerRole })
        {
            var policy = new EntityAccessPolicy(
                Id: Guid.NewGuid(),
                ApplicationId: ApplicationId,
                EntityCode: "sales_order",
                RoleCode: roleCode,
                Effect: AuthorizationContractConstants.EffectPermit,
                RecordScope: RecordScopeAst.All(),
                FieldPolicies: new Dictionary<string, FieldPolicyRule>(StringComparer.Ordinal),
                AllowAggregate: false,
                Priority: 100,
                IsActive: true);
            await Database.Policies.SavePolicyAsync(policy);
        }

        await using var connection = await Database.OpenConnectionAsync();
        foreach (var roleCode in new[] { SalesOperatorRole, SalesManagerRole, ViewerRole })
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

        OrderId = await CreateRecordAsync(
            "sales_order",
            $$"""
            {
              "order_no": "SO-001",
              "customer_id": "{{CustomerId:D}}",
              "order_date": "2026-12-28",
              "business_status": "draft",
              "total_amount": { "amount": "100.00", "currency": "CNY" }
            }
            """);
    }

    protected async Task<Guid> CreateRecordAsync(string entityCode, string dataJson)
    {
        var factory = Factory;
        await using var scope = factory.Services.CreateAsyncScope();
        var services = scope.ServiceProvider;
        var identityResolver = services.GetRequiredService<IRecordIdentityResolver>();
        var mappingResolver = services.GetRequiredService<IStorageMappingResolver>();

        var entity = await identityResolver.ResolvePublishedEntityAsync(
            SalesDemoApplication,
            entityCode,
            cancellationToken: CancellationToken.None);
        var context = new BusinessExecutionContext
        {
            ExecutionId = Guid.NewGuid(),
            PrincipalId = RuntimeWriterId,
            InitiatorId = RuntimeWriterId,
            CurrentDepartmentId = DepartmentId,
            Source = "workflow-integration-fixture",
            CorrelationId = Guid.NewGuid().ToString("N"),
            ApplicationReleaseId = string.Empty
        };
        var mapping = await mappingResolver.ResolveOrCompileAsync(entity, context, CancellationToken.None);

        return await Database.SeedBusinessRecordAsync(
            entity.ApplicationDbId,
            entity.EntityCode,
            RuntimeWriterId,
            entity.DefinitionVersion,
            mapping.MappingVersion,
            dataJson);
    }

    protected async Task RegisterAndPublishOperationAsync(string operationId, JsonObject definition)
    {
        using var registerResponse = await SendAsync(
            HttpMethod.Post,
            "/api/v1/management/operations",
            $$"""{ "application_code": "{{SalesDemoApplication}}", "definition": {{definition.ToJsonString()}} }""");
        Assert.Equal(201, (int)registerResponse.StatusCode);

        using var publishResponse = await SendAsync(
            HttpMethod.Post,
            $"/api/v1/management/operations/{SalesDemoApplication}/{operationId}/publish");
        Assert.Equal(200, (int)publishResponse.StatusCode);
    }

    protected static JsonObject CreateOperationDefinition(
        string operationId,
        int version = 1,
        JsonObject? inputSchema = null,
        JsonArray? preconditions = null,
        JsonArray? effects = null,
        JsonArray? domainEvents = null,
        string? compensationOperationId = null,
        string compensationMode = "none")
    {
        var mode = compensationMode;
        if (!string.IsNullOrWhiteSpace(compensationOperationId) && string.Equals(mode, "none", StringComparison.Ordinal))
        {
            mode = "compensating_operation";
        }

        var compensationPolicy = new JsonObject { ["mode"] = mode };
        if (!string.IsNullOrWhiteSpace(compensationOperationId))
        {
            compensationPolicy["compensation_operation_id"] = compensationOperationId;
        }

        return new JsonObject
        {
            ["operation_id"] = operationId,
            ["version"] = version,
            ["name"] = $"Workflow test operation {operationId}",
            ["description"] = "Operation used by workflow integration tests",
            ["target"] = new JsonObject { ["entity_id"] = "sales_order" },
            ["input_schema"] = inputSchema ?? new JsonObject { ["type"] = "object" },
            ["output_schema"] = new JsonObject { ["type"] = "object" },
            ["preconditions"] = preconditions ?? new JsonArray(),
            ["authorization"] = new JsonObject { ["action"] = "sales_order.workflow_action" },
            ["invariants"] = new JsonArray(),
            ["rules"] = new JsonArray(),
            ["state_transitions"] = new JsonArray(),
            ["transaction_policy"] = new JsonObject { ["mode"] = "single_transaction" },
            ["concurrency_policy"] = new JsonObject { ["mode"] = "none" },
            ["idempotency_policy"] = new JsonObject
            {
                ["required"] = false,
                ["retention_seconds"] = 86400
            },
            ["effects"] = effects ?? new JsonArray(),
            ["domain_events"] = domainEvents ?? new JsonArray(),
            ["audit_policy"] = new JsonObject
            {
                ["strong"] = true,
                ["sensitive_fields"] = new JsonArray()
            },
            ["failure_policy"] = new JsonObject
            {
                ["business_rejection"] = "Rejected",
                ["technical_failure"] = "Failed",
                ["outcome_unknown"] = "OutcomeUnknown",
                ["retry_on_unknown"] = false
            },
            ["compensation_policy"] = compensationPolicy
        };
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
