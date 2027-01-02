using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using LowCodePlatform.Authorization.Contracts;
using LowCodePlatform.Authorization.Application.Abstractions;
using LowCodePlatform.Authorization.Infrastructure.Security;
using LowCodePlatform.BusinessData.Application.Abstractions;
using LowCodePlatform.BusinessData.Contracts;
using LowCodePlatform.Operation.Application.Abstractions;
using LowCodePlatform.Operation.Contracts;
using LowCodePlatform.Operation.IntegrationTests.Support;
using LowCodePlatform.Workflow.Application.Abstractions;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Xunit;

namespace LowCodePlatform.Operation.IntegrationTests.Acceptance;

/// <summary>
/// B5-01 Phase B end-to-end acceptance over a real PostgreSQL 18 database (migrations 001 -> 006):
/// admin imports/publishes sales-demo definitions, seeds auth departments/roles/principals/policies,
/// test fixtures seed customer and draft sales orders directly in the isolated PostgreSQL database, admin
/// registers and publishes Operation / BEP / Workflow definitions over HTTP, and the full chain
/// create -> submit (BEP) -> approval workflow (HumanTask + approve Operation) is exercised with
/// idempotency, concurrency, authorization, admin-key bootstrap rejection and database consistency
/// assertions.
/// </summary>
public sealed class B5PhaseBEndToEndTests : IAsyncLifetime
{
    private const string AdminApiKey = "b5-phase-b-admin-key-0123456789abcdef";
    private const string RepApiKey = "sk-b5-sales-rep-key";
    private const string ManagerApiKey = "sk-b5-sales-manager-key";
    private const string OutsiderApiKey = "sk-b5-outsider-key";
    private const string SalesDemoApplication = "sales_demo";
    private const string SalesRepRole = "sales_rep";
    private const string SalesManagerRole = "sales_manager";
    private const string ViewerRole = "viewer";
    private const string SubmitOperationId = "submit_sales_order";
    private const string ApproveOperationId = "approve_sales_order";
    private const string BepId = "bep_sales_order_submit";
    private const string WorkflowId = "sales_order_approval";
    private const string BootstrapForbiddenCode = "AUTH_BOOTSTRAP_CREDENTIAL_FORBIDDEN";
    private static readonly Guid AdminOperatorId = Guid.Parse("55555555-5555-4555-8555-555555555555");

    private readonly OperationTestDatabase _database = new();
    private OperationApiFactory? _factory;
    private HttpClient _client = null!;

    private Guid ApplicationId { get; set; }

    private Guid DepartmentId { get; set; }

    private Guid RepId { get; set; }

    private Guid ManagerId { get; set; }

    private Guid OutsiderId { get; set; }

    private OperationTestDatabase Database => _database;

    public async Task InitializeAsync()
    {
        await _database.InitializeAsync(GetType());
        _factory = new OperationApiFactory(_database.ConnectionString, AdminApiKey, AdminOperatorId);
        _client = _factory.CreateClient();
    }

    public async Task DisposeAsync()
    {
        _client?.Dispose();
        if (_factory is not null)
        {
            await _factory.DisposeAsync();
        }

        await _database.DisposeAsync();
    }

    [PostgresFact]
    public async Task WorkflowStartConsumer_BindingMismatchFinalizesFailedWithoutStartingWorkflow()
    {
        await ImportAndPublishSalesDemoAsync();
        await SeedAuthorizationAsync();
        await RegisterAndPublishWorkflowAsync(WorkflowId, BuildSalesOrderApprovalWorkflow());
        var customerId = await CreateRecordAsync(
            "customer",
            """{ "customer_code": "C-WF-OP-04", "name": "Workflow Binding Guard", "contact_phone": "13800138044", "address": "Test" }""",
            RepId);
        var orderId = await CreateOrderAsync("SO-WF-OP-04", customerId, RepId);
        const string operationId = "start_workflow_binding_guard";
        await RegisterAndPublishOperationAsync(operationId, BuildWorkflowStartOperationDefinition(operationId));

        var request = new JsonObject
        {
            ["target_record_id"] = orderId.ToString("D"),
            ["idempotency_key"] = "workflow-binding-guard",
            ["input"] = new JsonObject { ["business_key"] = "SO-WF-OP-04" }
        };
        Guid executionId;
        using (var response = await ExecuteOperationAsync(operationId, request.ToJsonString(), RepApiKey))
        {
            Assert.Equal(200, (int)response.StatusCode);
            var accepted = await ReadJsonAsync(response);
            Assert.Equal("Accepted", accepted.GetProperty("status").GetString());
            executionId = accepted.GetProperty("execution_id").GetGuid();
        }

        await Database.ExecuteSqlAsync($$"""
            UPDATE operation.outbox_event
            SET payload = jsonb_set(payload, '{workflow_id}', '"tampered_workflow"'::jsonb, false)
            WHERE execution_id = '{{executionId:D}}'
              AND event_type = 'workflow.start.requested'
            """);

        using (var scope = _factory!.Services.CreateScope())
        {
            var dispatcher = scope.ServiceProvider.GetRequiredService<IOutboxDispatcher>();
            var dispatch = await dispatcher.DispatchAsync(10, "b5-workflow-binding-guard");
            Assert.Equal(1, dispatch.DeadLettered);
            var transactions = scope.ServiceProvider.GetRequiredService<IOperationTransactionRunner>();
            var failed = await transactions.ExecuteAsync(
                (transaction, token) => transaction.GetExecutionAsync(executionId, token));
            Assert.NotNull(failed);
            Assert.Equal("Failed", failed!.Status);
            Assert.Equal(OperationContractConstants.WorkflowActionFailedResultCode, failed.ResultCode);
        }

        using (var replay = await ExecuteOperationAsync(operationId, request.ToJsonString(), RepApiKey))
        {
            var result = await ReadJsonAsync(replay);
            Assert.Equal("Failed", result.GetProperty("status").GetString());
            Assert.True(result.GetProperty("idempotency_replayed").GetBoolean());
            Assert.Equal(executionId, result.GetProperty("execution_id").GetGuid());
        }

        var audits = (await Database.ListAuditsAsync()).Where(row => row.ExecutionId == executionId).ToArray();
        Assert.Equal(2, audits.Length);
        Assert.Contains(audits, row => row.Result == "Accepted");
        Assert.Contains(audits, row => row.Action == "workflow.action.failed" && row.Result == "Failed");
    }

    [PostgresFact]
    public async Task WorkflowStartOperation_RuleRejectionIsAuditedAndIdempotentlyReplayed()
    {
        await ImportAndPublishSalesDemoAsync();
        await SeedAuthorizationAsync();
        var customerId = await CreateRecordAsync(
            "customer",
            """{ "customer_code": "C-WF-RULE-01", "name": "Workflow Rule", "contact_phone": "13800138021", "address": "Test" }""",
            RepId);
        var orderId = await CreateOrderAsync("SO-WF-RULE-01", customerId, RepId);
        await RegisterAndPublishOperationAsync(ApproveOperationId, BuildApproveSalesOrderDefinition());
        await RegisterAndPublishWorkflowAsync(WorkflowId, BuildSalesOrderApprovalWorkflow());

        const string operationId = "start_sales_order_approval_rule";
        await RegisterAndPublishOperationAsync(
            operationId,
            BuildWorkflowStartOperationDefinition(operationId, requireAllow: true));

        var request = new JsonObject
        {
            ["target_record_id"] = orderId.ToString("D"),
            ["idempotency_key"] = "workflow-start-rule-rejection",
            ["input"] = new JsonObject
            {
                ["business_key"] = "SO-WF-RULE-01",
                ["allow"] = false
            }
        };

        Guid executionId;
        using (var response = await ExecuteOperationAsync(operationId, request.ToJsonString(), RepApiKey))
        {
            Assert.Equal(200, (int)response.StatusCode);
            var result = await ReadJsonAsync(response);
            Assert.Equal("Rejected", result.GetProperty("status").GetString());
            Assert.False(result.GetProperty("idempotency_replayed").GetBoolean());
            Assert.Equal(
                "OPERATION_PRECONDITION_FAILED",
                result.GetProperty("error").GetProperty("code").GetString());
            executionId = result.GetProperty("execution_id").GetGuid();
            Assert.Empty(result.GetProperty("events").EnumerateArray());
        }

        using (var replay = await ExecuteOperationAsync(operationId, request.ToJsonString(), RepApiKey))
        {
            Assert.Equal(200, (int)replay.StatusCode);
            var result = await ReadJsonAsync(replay);
            Assert.Equal("Rejected", result.GetProperty("status").GetString());
            Assert.True(result.GetProperty("idempotency_replayed").GetBoolean());
            Assert.Equal(executionId, result.GetProperty("execution_id").GetGuid());
            Assert.Equal(
                "OPERATION_PRECONDITION_FAILED",
                result.GetProperty("error").GetProperty("code").GetString());
        }

        Assert.DoesNotContain(await Database.ListOutboxAsync(), row => row.ExecutionId == executionId);
        var audit = Assert.Single(await Database.ListAuditsAsync(), row => row.ExecutionId == executionId);
        Assert.Equal("Rejected", audit.Result);
    }

    [PostgresFact]
    public async Task WorkflowStartOperation_AcceptsPinnedVersionAndReplaysIdempotently()
    {
        await ImportAndPublishSalesDemoAsync();
        await SeedAuthorizationAsync();
        var customerId = await CreateRecordAsync(
            "customer",
            """{ "customer_code": "C-WF-OP-01", "name": "Workflow Operation", "contact_phone": "13800138001", "address": "Test" }""",
            RepId);
        var orderId = await CreateOrderAsync("SO-WF-OP-01", customerId, RepId);
        await RegisterAndPublishOperationAsync(ApproveOperationId, BuildApproveSalesOrderDefinition());
        await RegisterAndPublishWorkflowAsync(WorkflowId, BuildSalesOrderApprovalWorkflow());
        const string operationId = "start_sales_order_approval";
        await RegisterAndPublishOperationAsync(operationId, BuildWorkflowStartOperationDefinition(operationId));

        var executionCountBeforeStaleVersion = await Database.CountExecutionAsync();
        var staleVersionRequest = new JsonObject
        {
            ["target_record_id"] = orderId.ToString("D"),
            ["expected_version"] = 99,
            ["idempotency_key"] = "workflow-start-operation-stale-version",
            ["input"] = new JsonObject
            {
                ["business_key"] = "SO-WF-OP-01",
                ["note"] = "please approve"
            }
        };
        using (var staleVersion = await ExecuteOperationAsync(operationId, staleVersionRequest.ToJsonString(), RepApiKey))
        {
            await AssertErrorAsync(staleVersion, 409, "OPERATION_CONCURRENCY_CONFLICT");
        }
        Assert.Equal(executionCountBeforeStaleVersion, await Database.CountExecutionAsync());

        var orphanExpectedVersion = new JsonObject
        {
            ["expected_version"] = 1,
            ["idempotency_key"] = "workflow-start-operation-orphan-version",
            ["input"] = new JsonObject { ["business_key"] = "SO-WF-OP-01" }
        };
        using (var orphan = await ExecuteOperationAsync(operationId, orphanExpectedVersion.ToJsonString(), RepApiKey))
        {
            await AssertErrorAsync(orphan, 409, "OPERATION_CONCURRENCY_CONFLICT");
        }
        Assert.Equal(executionCountBeforeStaleVersion, await Database.CountExecutionAsync());

        var request = new JsonObject
        {
            ["target_record_id"] = orderId.ToString("D"),
            ["idempotency_key"] = "workflow-start-operation-acceptance",
            ["input"] = new JsonObject
            {
                ["business_key"] = "SO-WF-OP-01",
                ["note"] = "please approve"
            }
        };

        Guid executionId;
        using (var response = await ExecuteOperationAsync(operationId, request.ToJsonString(), RepApiKey))
        {
            Assert.Equal(200, (int)response.StatusCode);
            var result = await ReadJsonAsync(response);
            Assert.Equal("Accepted", result.GetProperty("status").GetString());
            Assert.False(result.GetProperty("idempotency_replayed").GetBoolean());
            executionId = result.GetProperty("execution_id").GetGuid();
            var events = result.GetProperty("events");
            Assert.Single(events.EnumerateArray());
            Assert.Equal(
                "workflow.start.requested",
                events[0].GetProperty("event_type").GetString());
            Assert.Equal(
                1,
                events[0].GetProperty("payload").GetProperty("workflow_version").GetInt32());
        }

        using (var replay = await ExecuteOperationAsync(operationId, request.ToJsonString(), RepApiKey))
        {
            Assert.Equal(200, (int)replay.StatusCode);
            var result = await ReadJsonAsync(replay);
            Assert.Equal("Accepted", result.GetProperty("status").GetString());
            Assert.True(result.GetProperty("idempotency_replayed").GetBoolean());
            Assert.Equal(executionId, result.GetProperty("execution_id").GetGuid());
            Assert.Empty(result.GetProperty("events").EnumerateArray());
        }

        using (var scope = _factory!.Services.CreateScope())
        {
            var dispatcher = scope.ServiceProvider.GetRequiredService<IOutboxDispatcher>();
            var dispatch = await dispatcher.DispatchAsync(10, "b5-workflow-start-consumer");
            Assert.Equal(1, dispatch.Succeeded);

            var operationTransactions = scope.ServiceProvider.GetRequiredService<IOperationTransactionRunner>();
            var completed = await operationTransactions.ExecuteAsync(
                (transaction, token) => transaction.GetExecutionAsync(executionId, token));
            Assert.NotNull(completed);
            Assert.Equal("Succeeded", completed!.Status);
            Assert.Equal("OPERATION_WORKFLOW_ACTION_SUCCEEDED", completed.ResultCode);
        }

        using (var completedReplay = await ExecuteOperationAsync(operationId, request.ToJsonString(), RepApiKey))
        {
            Assert.Equal(200, (int)completedReplay.StatusCode);
            var result = await ReadJsonAsync(completedReplay);
            Assert.Equal("Succeeded", result.GetProperty("status").GetString());
            Assert.True(result.GetProperty("idempotency_replayed").GetBoolean());
            Assert.Equal(executionId, result.GetProperty("execution_id").GetGuid());
        }

        var outbox = (await Database.ListOutboxAsync()).Where(row => row.ExecutionId == executionId).ToArray();
        var outboxEvent = Assert.Single(outbox);
        Assert.Equal("workflow.start.requested", outboxEvent.EventType);
        Assert.Equal("workflow", outboxEvent.AggregateType);
        var audits = (await Database.ListAuditsAsync()).Where(row => row.ExecutionId == executionId).ToArray();
        Assert.Equal(2, audits.Length);
        Assert.Contains(audits, row => row.Result == "Accepted");
        Assert.Contains(audits, row => row.Action == "workflow.action.completed" && row.Result == "Succeeded");
    }

    [PostgresFact]
    public async Task WorkflowTaskActionOperation_AcceptsAndReplaysClaimIdempotently()
    {
        await ImportAndPublishSalesDemoAsync();
        await SeedAuthorizationAsync();
        var customerId = await CreateRecordAsync(
            "customer",
            """{ "customer_code": "C-WF-OP-02", "name": "Workflow Task Operation", "contact_phone": "13800138002", "address": "Test" }""",
            RepId);
        var orderId = await CreateOrderAsync("SO-WF-OP-02", customerId, RepId);
        await RegisterAndPublishOperationAsync(ApproveOperationId, BuildApproveSalesOrderDefinition());
        await RegisterAndPublishWorkflowAsync(WorkflowId, BuildSalesOrderApprovalWorkflow());

        Guid taskId;
        using (var started = await StartWorkflowAsync(orderId, RepApiKey))
        {
            Assert.Equal(200, (int)started.StatusCode);
            var detail = await ReadJsonAsync(started);
            taskId = GetPropertyIgnoreCase(detail, "humanTasks")[0].GetProperty("id").GetGuid();
        }

        const string operationId = "claim_sales_order_approval_task";
        await RegisterAndPublishOperationAsync(
            operationId,
            BuildWorkflowTaskActionOperationDefinition(operationId, "claim"));

        var staleRequest = new JsonObject
        {
            ["idempotency_key"] = "workflow-task-claim-stale",
            ["input"] = new JsonObject
            {
                ["task_id"] = taskId.ToString("D"),
                ["expected_version"] = 99
            }
        };
        using (var stale = await ExecuteOperationAsync(operationId, staleRequest.ToJsonString(), ManagerApiKey))
        {
            await AssertErrorAsync(stale, 409, "OPERATION_WORKFLOW_TASK_CONFLICT");
        }

        var executionCountBeforeInvalidActionInput = await Database.CountExecutionAsync();
        var invalidActionInput = new JsonObject
        {
            ["idempotency_key"] = "workflow-task-claim-invalid-reason",
            ["input"] = new JsonObject
            {
                ["task_id"] = taskId.ToString("D"),
                ["expected_version"] = 1,
                ["reason"] = "claim must not carry a rejection reason"
            }
        };
        using (var invalid = await ExecuteOperationAsync(operationId, invalidActionInput.ToJsonString(), ManagerApiKey))
        {
            await AssertErrorAsync(invalid, 400, "OPERATION_INPUT_INVALID");
        }
        Assert.Equal(executionCountBeforeInvalidActionInput, await Database.CountExecutionAsync());

        var request = new JsonObject
        {
            ["idempotency_key"] = "workflow-task-claim-operation",
            ["input"] = new JsonObject
            {
                ["task_id"] = taskId.ToString("D"),
                ["expected_version"] = 1
            }
        };

        Guid executionId;
        using (var response = await ExecuteOperationAsync(operationId, request.ToJsonString(), ManagerApiKey))
        {
            Assert.Equal(200, (int)response.StatusCode);
            var result = await ReadJsonAsync(response);
            Assert.Equal("Accepted", result.GetProperty("status").GetString());
            Assert.False(result.GetProperty("idempotency_replayed").GetBoolean());
            executionId = result.GetProperty("execution_id").GetGuid();
            Assert.Equal(
                "workflow.task.action.requested",
                result.GetProperty("events")[0].GetProperty("event_type").GetString());
        }

        using (var replay = await ExecuteOperationAsync(operationId, request.ToJsonString(), ManagerApiKey))
        {
            Assert.Equal(200, (int)replay.StatusCode);
            var result = await ReadJsonAsync(replay);
            Assert.Equal("Accepted", result.GetProperty("status").GetString());
            Assert.True(result.GetProperty("idempotency_replayed").GetBoolean());
            Assert.Equal(executionId, result.GetProperty("execution_id").GetGuid());
        }

        using (var scope = _factory!.Services.CreateScope())
        {
            var dispatcher = scope.ServiceProvider.GetRequiredService<IOutboxDispatcher>();
            var dispatch = await dispatcher.DispatchAsync(10, "b5-workflow-task-consumer");
            Assert.Equal(1, dispatch.Succeeded);

            var operationTransactions = scope.ServiceProvider.GetRequiredService<IOperationTransactionRunner>();
            var completed = await operationTransactions.ExecuteAsync(
                (transaction, token) => transaction.GetExecutionAsync(executionId, token));
            Assert.NotNull(completed);
            Assert.Equal("Succeeded", completed!.Status);
            Assert.Equal("OPERATION_WORKFLOW_ACTION_SUCCEEDED", completed.ResultCode);
        }

        using (var completedReplay = await ExecuteOperationAsync(operationId, request.ToJsonString(), ManagerApiKey))
        {
            Assert.Equal(200, (int)completedReplay.StatusCode);
            var result = await ReadJsonAsync(completedReplay);
            Assert.Equal("Succeeded", result.GetProperty("status").GetString());
            Assert.True(result.GetProperty("idempotency_replayed").GetBoolean());
            Assert.Equal(executionId, result.GetProperty("execution_id").GetGuid());
        }

        var outbox = (await Database.ListOutboxAsync()).Where(row => row.ExecutionId == executionId).ToArray();
        var outboxEvent = Assert.Single(outbox);
        Assert.Equal("workflow.task.action.requested", outboxEvent.EventType);
        Assert.Equal("workflow", outboxEvent.AggregateType);
        var audits = (await Database.ListAuditsAsync()).Where(row => row.ExecutionId == executionId).ToArray();
        Assert.Equal(2, audits.Length);
        Assert.Contains(audits, row => row.Result == "Accepted");
        Assert.Contains(audits, row => row.Action == "workflow.action.completed" && row.Result == "Succeeded");
    }

    [PostgresFact]
    public async Task WorkflowTaskCompleteOperation_ValidatesPinnedInputAndCompletesWorkflow()
    {
        await ImportAndPublishSalesDemoAsync();
        await SeedAuthorizationAsync();
        var customerId = await CreateRecordAsync(
            "customer",
            """{ "customer_code": "C-WF-OP-05", "name": "Workflow Complete", "contact_phone": "13800138005", "address": "Test" }""",
            RepId);
        var orderId = await CreateOrderAsync("SO-WF-OP-05", customerId, RepId);
        await RegisterAndPublishWorkflowAsync(WorkflowId, BuildStandaloneTaskWorkflow());

        Guid instanceId;
        Guid taskId;
        using (var started = await StartWorkflowAsync(orderId, RepApiKey))
        {
            Assert.Equal(200, (int)started.StatusCode);
            var detail = await ReadJsonAsync(started);
            instanceId = GetPropertyIgnoreCase(detail, "instance").GetProperty("id").GetGuid();
            taskId = GetPropertyIgnoreCase(detail, "humanTasks")[0].GetProperty("id").GetGuid();
        }

        using (var scope = _factory!.Services.CreateScope())
        {
            var directory = scope.ServiceProvider.GetRequiredService<IPrincipalDirectory>();
            var manager = await directory.GetByIdAsync(ManagerId, DepartmentId);
            Assert.NotNull(manager);
            var workflow = scope.ServiceProvider.GetRequiredService<IWorkflowRuntime>();
            await workflow.ClaimTaskAsync(taskId, manager!, 1);
        }

        const string operationId = "complete_sales_order_approval_task";
        await RegisterAndPublishOperationAsync(
            operationId,
            BuildWorkflowTaskActionOperationDefinition(operationId, "complete"));
        var executionCountBeforeInvalidInput = await Database.CountExecutionAsync();
        var invalidRequest = new JsonObject
        {
            ["idempotency_key"] = "workflow-task-complete-invalid-input",
            ["input"] = new JsonObject
            {
                ["task_id"] = taskId.ToString("D"),
                ["expected_version"] = 2,
                ["input"] = new JsonObject { ["comment"] = "decision is required" }
            }
        };
        using (var invalid = await ExecuteOperationAsync(operationId, invalidRequest.ToJsonString(), ManagerApiKey))
        {
            await AssertErrorAsync(invalid, 422, "OPERATION_INPUT_INVALID");
        }
        Assert.Equal(executionCountBeforeInvalidInput, await Database.CountExecutionAsync());

        var request = new JsonObject
        {
            ["idempotency_key"] = "workflow-task-complete-operation",
            ["input"] = new JsonObject
            {
                ["task_id"] = taskId.ToString("D"),
                ["expected_version"] = 2,
                ["input"] = new JsonObject
                {
                    ["decision"] = "approved",
                    ["comment"] = "Reviewed by the assigned manager."
                }
            }
        };

        Guid executionId;
        using (var response = await ExecuteOperationAsync(operationId, request.ToJsonString(), ManagerApiKey))
        {
            Assert.Equal(200, (int)response.StatusCode);
            var result = await ReadJsonAsync(response);
            Assert.Equal("Accepted", result.GetProperty("status").GetString());
            executionId = result.GetProperty("execution_id").GetGuid();
        }

        using (var scope = _factory!.Services.CreateScope())
        {
            var dispatcher = scope.ServiceProvider.GetRequiredService<IOutboxDispatcher>();
            var dispatch = await dispatcher.DispatchAsync(10, "b5-workflow-task-complete");
            Assert.Equal(1, dispatch.Succeeded);
            var transactions = scope.ServiceProvider.GetRequiredService<IOperationTransactionRunner>();
            var execution = await transactions.ExecuteAsync(
                (transaction, token) => transaction.GetExecutionAsync(executionId, token));
            Assert.NotNull(execution);
            Assert.Equal("Succeeded", execution!.Status);
            Assert.Equal("OPERATION_WORKFLOW_ACTION_SUCCEEDED", execution.ResultCode);
        }

        var audit = Assert.Single(
            await Database.ListAuditsAsync(),
            entry => entry.ExecutionId == executionId
                && entry.PayloadJson.Contains("\"input\"", StringComparison.Ordinal));
        using (var auditPayload = JsonDocument.Parse(audit.PayloadJson))
        {
            var recordedTaskInput = auditPayload.RootElement
                .GetProperty("input")
                .GetProperty("input");
            Assert.Equal("***", recordedTaskInput.GetProperty("decision").GetString());
            Assert.Equal("***", recordedTaskInput.GetProperty("comment").GetString());
        }

        var taskOutbox = Assert.Single(
            await Database.ListOutboxAsync(),
            entry => entry.ExecutionId == executionId);
        Assert.Contains("input_protected", taskOutbox.PayloadJson, StringComparison.Ordinal);
        Assert.DoesNotContain("approved", taskOutbox.PayloadJson, StringComparison.Ordinal);
        Assert.DoesNotContain("Reviewed by the assigned manager.", taskOutbox.PayloadJson, StringComparison.Ordinal);

        var instance = await GetWorkflowInstanceRowAsync(instanceId);
        Assert.NotNull(instance);
        Assert.Equal("Completed", instance!.Status);

        using (var replay = await ExecuteOperationAsync(operationId, request.ToJsonString(), ManagerApiKey))
        {
            Assert.Equal(200, (int)replay.StatusCode);
            var result = await ReadJsonAsync(replay);
            Assert.Equal("Succeeded", result.GetProperty("status").GetString());
            Assert.True(result.GetProperty("idempotency_replayed").GetBoolean());
            Assert.Equal(executionId, result.GetProperty("execution_id").GetGuid());
        }
    }

    [PostgresFact]
    public async Task WorkflowTaskCompleteOperation_RejectsReadonlyEntityFieldBinding()
    {
        await ImportAndPublishSalesDemoAsync();
        await SeedAuthorizationAsync();
        var customerId = await CreateRecordAsync(
            "customer",
            """{ "customer_code": "C-WF-OP-RO", "name": "Readonly binding", "contact_phone": "13800138006", "address": "Test" }""",
            RepId);
        var orderId = await CreateOrderAsync("SO-WF-OP-RO", customerId, RepId);
        await RegisterAndPublishWorkflowAsync(WorkflowId, BuildEntityFieldTaskWorkflow("total_amount"));

        Guid taskId;
        using (var started = await StartWorkflowAsync(orderId, RepApiKey))
        {
            Assert.Equal(200, (int)started.StatusCode);
            var detail = await ReadJsonAsync(started);
            taskId = GetPropertyIgnoreCase(detail, "humanTasks")[0].GetProperty("id").GetGuid();
        }

        using (var scope = _factory!.Services.CreateScope())
        {
            var directory = scope.ServiceProvider.GetRequiredService<IPrincipalDirectory>();
            var manager = await directory.GetByIdAsync(ManagerId, DepartmentId);
            Assert.NotNull(manager);
            var workflow = scope.ServiceProvider.GetRequiredService<IWorkflowRuntime>();
            await workflow.ClaimTaskAsync(taskId, manager!, 1);
        }

        const string operationId = "complete_readonly_sales_order_field_task";
        await RegisterAndPublishOperationAsync(
            operationId,
            BuildWorkflowTaskActionOperationDefinition(operationId, "complete"));
        var executionCountBefore = await Database.CountExecutionAsync();
        var request = new JsonObject
        {
            ["idempotency_key"] = "workflow-task-readonly-field",
            ["input"] = new JsonObject
            {
                ["task_id"] = taskId.ToString("D"),
                ["expected_version"] = 2,
                ["input"] = new JsonObject { ["decision"] = "approved" }
            }
        };

        using (var response = await ExecuteOperationAsync(operationId, request.ToJsonString(), ManagerApiKey))
        {
            await AssertErrorAsync(response, 403, "AUTH_FORBIDDEN");
        }

        Assert.Equal(executionCountBefore, await Database.CountExecutionAsync());
        var task = await GetHumanTaskRowAsync(taskId);
        Assert.NotNull(task);
        Assert.Equal("Claimed", task!.Status);
    }

    [PostgresFact]
    public async Task WorkflowTaskCompleteOperation_RechecksCurrentFieldPolicyInConsumer()
    {
        await ImportAndPublishSalesDemoAsync();
        await SeedAuthorizationAsync();
        var customerId = await CreateRecordAsync(
            "customer",
            """{ "customer_code": "C-WF-OP-A3", "name": "A3 task input", "contact_phone": "13800138007", "address": "Test" }""",
            RepId);
        var orderId = await CreateOrderAsync("SO-WF-OP-A3", customerId, RepId);
        await RegisterAndPublishWorkflowAsync(WorkflowId, BuildEntityFieldTaskWorkflow("business_status"));

        Guid taskId;
        using (var started = await StartWorkflowAsync(orderId, RepApiKey))
        {
            Assert.Equal(200, (int)started.StatusCode);
            var detail = await ReadJsonAsync(started);
            taskId = GetPropertyIgnoreCase(detail, "humanTasks")[0].GetProperty("id").GetGuid();
        }

        using (var scope = _factory!.Services.CreateScope())
        {
            var directory = scope.ServiceProvider.GetRequiredService<IPrincipalDirectory>();
            var manager = await directory.GetByIdAsync(ManagerId, DepartmentId);
            Assert.NotNull(manager);
            var workflow = scope.ServiceProvider.GetRequiredService<IWorkflowRuntime>();
            await workflow.ClaimTaskAsync(taskId, manager!, 1);
        }

        const string operationId = "complete_a3_sales_order_field_task";
        await RegisterAndPublishOperationAsync(
            operationId,
            BuildWorkflowTaskActionOperationDefinition(operationId, "complete"));
        await SetSalesOrderFieldPolicyAsync(
            SalesManagerRole,
            "business_status",
            FieldPermissionLevel.Edit,
            ["write"]);
        var request = new JsonObject
        {
            ["idempotency_key"] = "workflow-task-a3-policy-change",
            ["input"] = new JsonObject
            {
                ["task_id"] = taskId.ToString("D"),
                ["expected_version"] = 2,
                ["input"] = new JsonObject { ["decision"] = "approved" }
            }
        };

        Guid executionId;
        using (var response = await ExecuteOperationAsync(operationId, request.ToJsonString(), ManagerApiKey))
        {
            Assert.Equal(200, (int)response.StatusCode);
            var result = await ReadJsonAsync(response);
            Assert.Equal("Accepted", result.GetProperty("status").GetString());
            executionId = result.GetProperty("execution_id").GetGuid();
        }

        // The input is authorized at acceptance, then the field policy is tightened before
        // the Outbox consumer runs. The consumer must re-evaluate the current A3 write policy.
        await SetSalesOrderFieldPolicyAsync(
            SalesManagerRole,
            "business_status",
            FieldPermissionLevel.Read,
            ["read"]);

        using (var scope = _factory!.Services.CreateScope())
        {
            var dispatcher = scope.ServiceProvider.GetRequiredService<IOutboxDispatcher>();
            await dispatcher.DispatchAsync(10, "b5-workflow-task-a3-recheck");
            var transactions = scope.ServiceProvider.GetRequiredService<IOperationTransactionRunner>();
            var execution = await transactions.ExecuteAsync(
                (transaction, token) => transaction.GetExecutionAsync(executionId, token));
            Assert.NotNull(execution);
            Assert.Equal("Failed", execution!.Status);
            Assert.Equal(OperationContractConstants.WorkflowActionFailedResultCode, execution.ResultCode);
        }

        var task = await GetHumanTaskRowAsync(taskId);
        Assert.NotNull(task);
        Assert.Equal("Claimed", task!.Status);
    }

    [PostgresFact]
    public async Task WorkflowTaskResult_ReadProjectionHidesWriteOnlyEntityFieldValues()
    {
        await ImportAndPublishSalesDemoAsync();
        await SeedAuthorizationAsync();
        var customerId = await CreateRecordAsync(
            "customer",
            """{ "customer_code": "C-WF-OP-MASK", "name": "Masked task result", "contact_phone": "13800138008", "address": "Test" }""",
            RepId);
        var orderId = await CreateOrderAsync("SO-WF-OP-MASK", customerId, RepId);
        await RegisterAndPublishWorkflowAsync(WorkflowId, BuildEntityFieldTaskWorkflow("business_status"));

        Guid instanceId;
        Guid taskId;
        using (var started = await StartWorkflowAsync(orderId, RepApiKey))
        {
            Assert.Equal(200, (int)started.StatusCode);
            var detail = await ReadJsonAsync(started);
            instanceId = GetPropertyIgnoreCase(detail, "instance").GetProperty("id").GetGuid();
            taskId = GetPropertyIgnoreCase(detail, "humanTasks")[0].GetProperty("id").GetGuid();
        }

        using (var scope = _factory!.Services.CreateScope())
        {
            var directory = scope.ServiceProvider.GetRequiredService<IPrincipalDirectory>();
            var manager = await directory.GetByIdAsync(ManagerId, DepartmentId);
            Assert.NotNull(manager);
            var workflow = scope.ServiceProvider.GetRequiredService<IWorkflowRuntime>();
            await workflow.ClaimTaskAsync(taskId, manager!, 1);
        }

        const string operationId = "complete_writeonly_sales_order_field_task";
        await RegisterAndPublishOperationAsync(
            operationId,
            BuildWorkflowTaskActionOperationDefinition(operationId, "complete"));
        await SetSalesOrderFieldPolicyAsync(
            SalesManagerRole,
            "business_status",
            FieldPermissionLevel.WriteOnly,
            ["write"]);
        var request = new JsonObject
        {
            ["idempotency_key"] = "workflow-task-writeonly-result",
            ["input"] = new JsonObject
            {
                ["task_id"] = taskId.ToString("D"),
                ["expected_version"] = 2,
                ["input"] = new JsonObject
                {
                    ["decision"] = "approved",
                    ["comment"] = "Workflow-only comment remains visible."
                }
            }
        };

        Guid executionId;
        using (var response = await ExecuteOperationAsync(operationId, request.ToJsonString(), ManagerApiKey))
        {
            Assert.Equal(200, (int)response.StatusCode);
            executionId = (await ReadJsonAsync(response)).GetProperty("execution_id").GetGuid();
        }

        using (var scope = _factory!.Services.CreateScope())
        {
            var dispatcher = scope.ServiceProvider.GetRequiredService<IOutboxDispatcher>();
            await dispatcher.DispatchAsync(10, "b5-workflow-task-writeonly");
            var transactions = scope.ServiceProvider.GetRequiredService<IOperationTransactionRunner>();
            var execution = await transactions.ExecuteAsync(
                (transaction, token) => transaction.GetExecutionAsync(executionId, token));
            Assert.NotNull(execution);
            Assert.Equal("Succeeded", execution!.Status);
        }

        var audit = Assert.Single(
            await Database.ListAuditsAsync(),
            item => item.ExecutionId == executionId
                && item.PayloadJson.Contains("\"input\"", StringComparison.Ordinal));
        Assert.DoesNotContain("approved", audit.PayloadJson);
        Assert.DoesNotContain("Workflow-only comment remains visible.", audit.PayloadJson);

        var outbox = Assert.Single(
            await Database.ListOutboxAsync(),
            item => item.ExecutionId == executionId
                && item.EventType == OperationContractConstants.WorkflowTaskActionRequestedEvent);
        Assert.Contains("input_protected", outbox.PayloadJson);
        Assert.DoesNotContain("approved", outbox.PayloadJson);
        Assert.DoesNotContain("Workflow-only comment remains visible.", outbox.PayloadJson);

        using (var response = await SendAsync(
            HttpMethod.Get,
            $"/api/v1/runtime/workflows/instances/{instanceId:D}",
            apiKey: ManagerApiKey))
        {
            Assert.Equal(200, (int)response.StatusCode);
            var detail = await ReadJsonAsync(response);
            var task = GetPropertyIgnoreCase(detail, "humanTasks").EnumerateArray()
                .Single(item => GetPropertyIgnoreCase(item, "id").GetGuid() == taskId);
            var result = GetPropertyIgnoreCase(task, "result");
            Assert.False(result.TryGetProperty("decision", out _));
            Assert.Equal(
                "Workflow-only comment remains visible.",
                result.GetProperty("comment").GetString());
        }
    }

    [PostgresFact]
    public async Task WorkflowTaskRejectOperation_RejectsTaskAndReplays()
    {
        await ImportAndPublishSalesDemoAsync();
        await SeedAuthorizationAsync();
        var customerId = await CreateRecordAsync(
            "customer",
            """{ "customer_code": "C-WF-OP-07", "name": "Workflow Reject", "contact_phone": "13800138007", "address": "Test" }""",
            RepId);
        var orderId = await CreateOrderAsync("SO-WF-OP-07", customerId, RepId);
        await RegisterAndPublishWorkflowAsync(WorkflowId, BuildStandaloneTaskWorkflow());

        Guid taskId;
        using (var started = await StartWorkflowAsync(orderId, RepApiKey))
        {
            Assert.Equal(200, (int)started.StatusCode);
            var detail = await ReadJsonAsync(started);
            taskId = GetPropertyIgnoreCase(detail, "humanTasks")[0].GetProperty("id").GetGuid();
        }

        const string operationId = "reject_sales_order_approval_task";
        await RegisterAndPublishOperationAsync(
            operationId,
            BuildWorkflowTaskActionOperationDefinition(operationId, "reject"));
        var request = new JsonObject
        {
            ["idempotency_key"] = "workflow-task-reject-operation",
            ["input"] = new JsonObject
            {
                ["task_id"] = taskId.ToString("D"),
                ["expected_version"] = 1,
                ["reason"] = "The submitted information is incomplete."
            }
        };

        Guid executionId;
        using (var response = await ExecuteOperationAsync(operationId, request.ToJsonString(), ManagerApiKey))
        {
            Assert.Equal(200, (int)response.StatusCode);
            var result = await ReadJsonAsync(response);
            Assert.Equal("Accepted", result.GetProperty("status").GetString());
            executionId = result.GetProperty("execution_id").GetGuid();
        }

        using (var scope = _factory!.Services.CreateScope())
        {
            var dispatcher = scope.ServiceProvider.GetRequiredService<IOutboxDispatcher>();
            var dispatch = await dispatcher.DispatchAsync(10, "b5-workflow-task-reject");
            Assert.Equal(1, dispatch.Succeeded);
            var directory = scope.ServiceProvider.GetRequiredService<IPrincipalDirectory>();
            var manager = await directory.GetByIdAsync(ManagerId, DepartmentId);
            Assert.NotNull(manager);
            var workflow = scope.ServiceProvider.GetRequiredService<IWorkflowRuntime>();
            var task = await workflow.GetTaskAsync(taskId, manager!);
            Assert.Equal("Rejected", task.Status);
            Assert.Equal(
                "The submitted information is incomplete.",
                task.Result!.Value.GetProperty("reason").GetString());

            var transactions = scope.ServiceProvider.GetRequiredService<IOperationTransactionRunner>();
            var execution = await transactions.ExecuteAsync(
                (transaction, token) => transaction.GetExecutionAsync(executionId, token));
            Assert.NotNull(execution);
            Assert.Equal("Succeeded", execution!.Status);
        }

        using (var replay = await ExecuteOperationAsync(operationId, request.ToJsonString(), ManagerApiKey))
        {
            Assert.Equal(200, (int)replay.StatusCode);
            var result = await ReadJsonAsync(replay);
            Assert.Equal("Succeeded", result.GetProperty("status").GetString());
            Assert.True(result.GetProperty("idempotency_replayed").GetBoolean());
            Assert.Equal(executionId, result.GetProperty("execution_id").GetGuid());
        }
    }

    [PostgresFact]
    public async Task WorkflowTaskTransferOperation_TransfersToAuthorizedCandidateAndReplays()
    {
        await ImportAndPublishSalesDemoAsync();
        await SeedAuthorizationAsync();
        var customerId = await CreateRecordAsync(
            "customer",
            """{ "customer_code": "C-WF-OP-06", "name": "Workflow Transfer", "contact_phone": "13800138006", "address": "Test" }""",
            RepId);
        var orderId = await CreateOrderAsync("SO-WF-OP-06", customerId, RepId);
        await RegisterAndPublishWorkflowAsync(WorkflowId, BuildStandaloneTaskWorkflow());

        Guid taskId;
        using (var started = await StartWorkflowAsync(orderId, RepApiKey))
        {
            Assert.Equal(200, (int)started.StatusCode);
            var detail = await ReadJsonAsync(started);
            taskId = GetPropertyIgnoreCase(detail, "humanTasks")[0].GetProperty("id").GetGuid();
        }

        var targetManagerId = await Database.CreatePrincipalAsync(
            "b5.transfer.manager",
            ApiKeyHasher.ComputeSha256Hex("b5-transfer-manager-key"),
            isActive: true,
            departmentId: DepartmentId,
            displayName: "B5 Transfer Manager");
        await Database.AssignRoleAsync(targetManagerId, SalesManagerRole);
        await Database.UpsertMembershipAsync(
            targetManagerId,
            DepartmentId,
            isPrimary: true,
            isManager: false);

        const string operationId = "transfer_sales_order_approval_task";
        await RegisterAndPublishOperationAsync(
            operationId,
            BuildWorkflowTaskActionOperationDefinition(operationId, "transfer"));
        var executionCountBeforeInvalidTransfer = await Database.CountExecutionAsync();
        var invalidTransfer = new JsonObject
        {
            ["idempotency_key"] = "workflow-task-transfer-empty-target",
            ["input"] = new JsonObject
            {
                ["task_id"] = taskId.ToString("D"),
                ["expected_version"] = 1,
                ["to_principal_id"] = Guid.Empty.ToString("D")
            }
        };
        using (var invalid = await ExecuteOperationAsync(operationId, invalidTransfer.ToJsonString(), ManagerApiKey))
        {
            await AssertErrorAsync(invalid, 400, "OPERATION_INPUT_INVALID");
        }
        Assert.Equal(executionCountBeforeInvalidTransfer, await Database.CountExecutionAsync());

        var request = new JsonObject
        {
            ["idempotency_key"] = "workflow-task-transfer-operation",
            ["input"] = new JsonObject
            {
                ["task_id"] = taskId.ToString("D"),
                ["expected_version"] = 1,
                ["to_principal_id"] = targetManagerId.ToString("D")
            }
        };

        Guid executionId;
        using (var response = await ExecuteOperationAsync(operationId, request.ToJsonString(), ManagerApiKey))
        {
            Assert.Equal(200, (int)response.StatusCode);
            var result = await ReadJsonAsync(response);
            Assert.Equal("Accepted", result.GetProperty("status").GetString());
            executionId = result.GetProperty("execution_id").GetGuid();
        }

        using (var scope = _factory!.Services.CreateScope())
        {
            var dispatcher = scope.ServiceProvider.GetRequiredService<IOutboxDispatcher>();
            var dispatch = await dispatcher.DispatchAsync(10, "b5-workflow-task-transfer");
            Assert.Equal(1, dispatch.Succeeded);

            var directory = scope.ServiceProvider.GetRequiredService<IPrincipalDirectory>();
            var targetManager = await directory.GetByIdAsync(targetManagerId, DepartmentId);
            Assert.NotNull(targetManager);
            var workflow = scope.ServiceProvider.GetRequiredService<IWorkflowRuntime>();
            var transferred = await workflow.GetTaskAsync(taskId, targetManager!);
            Assert.Equal(targetManagerId, transferred.AssigneePrincipalId);

            var transactions = scope.ServiceProvider.GetRequiredService<IOperationTransactionRunner>();
            var execution = await transactions.ExecuteAsync(
                (transaction, token) => transaction.GetExecutionAsync(executionId, token));
            Assert.NotNull(execution);
            Assert.Equal("Succeeded", execution!.Status);
        }

        using (var replay = await ExecuteOperationAsync(operationId, request.ToJsonString(), ManagerApiKey))
        {
            Assert.Equal(200, (int)replay.StatusCode);
            var result = await ReadJsonAsync(replay);
            Assert.Equal("Succeeded", result.GetProperty("status").GetString());
            Assert.True(result.GetProperty("idempotency_replayed").GetBoolean());
            Assert.Equal(executionId, result.GetProperty("execution_id").GetGuid());
        }
    }

    [PostgresFact]
    public async Task WorkflowTaskAction_AllowsVisibleCandidateWithoutInstanceOwnerAccess()
    {
        await ImportAndPublishSalesDemoAsync();
        await SeedAuthorizationAsync();
        await Database.Policies.SavePolicyAsync(new EntityAccessPolicy(
            Id: Guid.NewGuid(),
            ApplicationId: ApplicationId,
            EntityCode: "sales_order",
            RoleCode: ViewerRole,
            Effect: AuthorizationContractConstants.EffectPermit,
            RecordScope: RecordScopeAst.All(),
            FieldPolicies: new Dictionary<string, FieldPolicyRule>(StringComparer.Ordinal),
            AllowAggregate: false,
            Priority: 100,
            IsActive: true));

        var customerId = await CreateRecordAsync(
            "customer",
            """{ "customer_code": "C-WF-OP-04", "name": "Workflow Candidate", "contact_phone": "13800138004", "address": "Test" }""",
            RepId);
        var orderId = await CreateOrderAsync("SO-WF-OP-04", customerId, RepId);
        await RegisterAndPublishOperationAsync(ApproveOperationId, BuildApproveSalesOrderDefinition());
        var workflowDefinition = BuildSalesOrderApprovalWorkflow()
            .Replace("\"sales_manager\"", "\"viewer\"", StringComparison.Ordinal);
        await RegisterAndPublishWorkflowAsync(WorkflowId, workflowDefinition);

        Guid taskId;
        using (var started = await StartWorkflowAsync(orderId, RepApiKey))
        {
            Assert.Equal(200, (int)started.StatusCode);
            var detail = await ReadJsonAsync(started);
            taskId = GetPropertyIgnoreCase(detail, "humanTasks")[0].GetProperty("id").GetGuid();
        }

        const string operationId = "claim_sales_order_approval_viewer_task";
        await RegisterAndPublishOperationAsync(
            operationId,
            BuildWorkflowTaskActionOperationDefinition(operationId, "claim"));
        var request = new JsonObject
        {
            ["idempotency_key"] = "workflow-task-viewer-candidate-claim",
            ["input"] = new JsonObject
            {
                ["task_id"] = taskId.ToString("D"),
                ["expected_version"] = 1
            }
        };

        Guid executionId;
        using (var response = await ExecuteOperationAsync(operationId, request.ToJsonString(), OutsiderApiKey))
        {
            Assert.Equal(200, (int)response.StatusCode);
            var accepted = await ReadJsonAsync(response);
            Assert.Equal("Accepted", accepted.GetProperty("status").GetString());
            executionId = accepted.GetProperty("execution_id").GetGuid();
        }

        using (var scope = _factory!.Services.CreateScope())
        {
            var dispatcher = scope.ServiceProvider.GetRequiredService<IOutboxDispatcher>();
            var dispatch = await dispatcher.DispatchAsync(10, "b5-workflow-visible-candidate");
            Assert.Equal(1, dispatch.Succeeded);
        }

        using (var replay = await ExecuteOperationAsync(operationId, request.ToJsonString(), OutsiderApiKey))
        {
            Assert.Equal(200, (int)replay.StatusCode);
            var result = await ReadJsonAsync(replay);
            Assert.Equal("Succeeded", result.GetProperty("status").GetString());
            Assert.True(result.GetProperty("idempotency_replayed").GetBoolean());
            Assert.Equal(executionId, result.GetProperty("execution_id").GetGuid());
        }
    }

    [PostgresFact]
    public async Task WorkflowTaskAction_ConsumerConflictFinalizesFailedAndReplayReturnsFailure()
    {
        await ImportAndPublishSalesDemoAsync();
        await SeedAuthorizationAsync();
        var customerId = await CreateRecordAsync(
            "customer",
            """{ "customer_code": "C-WF-OP-03", "name": "Workflow Consumer Conflict", "contact_phone": "13800138003", "address": "Test" }""",
            RepId);
        var orderId = await CreateOrderAsync("SO-WF-OP-03", customerId, RepId);
        await RegisterAndPublishOperationAsync(ApproveOperationId, BuildApproveSalesOrderDefinition());
        await RegisterAndPublishWorkflowAsync(WorkflowId, BuildSalesOrderApprovalWorkflow());

        Guid taskId;
        using (var started = await StartWorkflowAsync(orderId, RepApiKey))
        {
            Assert.Equal(200, (int)started.StatusCode);
            var detail = await ReadJsonAsync(started);
            taskId = GetPropertyIgnoreCase(detail, "humanTasks")[0].GetProperty("id").GetGuid();
        }

        const string operationId = "claim_sales_order_approval_task_conflict";
        await RegisterAndPublishOperationAsync(
            operationId,
            BuildWorkflowTaskActionOperationDefinition(operationId, "claim"));
        var request = new JsonObject
        {
            ["idempotency_key"] = "workflow-task-claim-consumer-conflict",
            ["input"] = new JsonObject
            {
                ["task_id"] = taskId.ToString("D"),
                ["expected_version"] = 1
            }
        };

        Guid executionId;
        using (var response = await ExecuteOperationAsync(operationId, request.ToJsonString(), ManagerApiKey))
        {
            Assert.Equal(200, (int)response.StatusCode);
            var result = await ReadJsonAsync(response);
            Assert.Equal("Accepted", result.GetProperty("status").GetString());
            executionId = result.GetProperty("execution_id").GetGuid();
        }

        // Simulate a concurrent Workflow action after Operation acceptance but before Outbox
        // delivery. The consumer must not execute the stale claim and must finalize the
        // accepted Operation execution as a non-retryable failure.
        var concurrentManagerId = await Database.CreatePrincipalAsync(
            "b5.concurrent.manager",
            ApiKeyHasher.ComputeSha256Hex("b5-concurrent-manager-key"),
            isActive: true,
            departmentId: DepartmentId,
            displayName: "B5 Concurrent Manager");
        await Database.AssignRoleAsync(concurrentManagerId, SalesManagerRole);
        await Database.UpsertMembershipAsync(
            concurrentManagerId,
            DepartmentId,
            isPrimary: true,
            isManager: false);

        using (var scope = _factory!.Services.CreateScope())
        {
            var directory = scope.ServiceProvider.GetRequiredService<IPrincipalDirectory>();
            var concurrentManager = await directory.GetByIdAsync(concurrentManagerId, DepartmentId);
            Assert.NotNull(concurrentManager);
            var workflow = scope.ServiceProvider.GetRequiredService<IWorkflowRuntime>();
            await workflow.ClaimTaskAsync(taskId, concurrentManager!, 1);
            var dispatcher = scope.ServiceProvider.GetRequiredService<IOutboxDispatcher>();
            await dispatcher.DispatchAsync(10, "b5-workflow-task-conflict-consumer");

            var operationTransactions = scope.ServiceProvider.GetRequiredService<IOperationTransactionRunner>();
            var failed = await operationTransactions.ExecuteAsync(
                (transaction, token) => transaction.GetExecutionAsync(executionId, token));
            Assert.NotNull(failed);
            Assert.Equal("Failed", failed!.Status);
            Assert.Equal("OPERATION_WORKFLOW_ACTION_FAILED", failed.ResultCode);
        }

        using (var replay = await ExecuteOperationAsync(operationId, request.ToJsonString(), ManagerApiKey))
        {
            Assert.Equal(200, (int)replay.StatusCode);
            var result = await ReadJsonAsync(replay);
            Assert.Equal("Failed", result.GetProperty("status").GetString());
            Assert.True(result.GetProperty("idempotency_replayed").GetBoolean());
            Assert.Equal(executionId, result.GetProperty("execution_id").GetGuid());
            Assert.Equal("OPERATION_WORKFLOW_ACTION_FAILED", result.GetProperty("error").GetProperty("code").GetString());
        }

        var audits = (await Database.ListAuditsAsync()).Where(row => row.ExecutionId == executionId).ToArray();
        Assert.Equal(2, audits.Length);
        Assert.Contains(audits, row => row.Result == "Accepted");
        Assert.Contains(audits, row => row.Action == "workflow.action.failed" && row.Result == "Failed");
    }

    [PostgresFact]
    public async Task BusinessActionBep_AcceptsPinnedVersionAndDispatchesIdempotently()
    {
        await ImportAndPublishSalesDemoAsync();
        await SeedAuthorizationAsync();
        var customerId = await CreateRecordAsync(
            "customer",
            """{ "customer_code": "C-BA-OP-01", "name": "Business Action", "contact_phone": "13800138011", "address": "Test" }""",
            RepId);
        var orderId = await CreateOrderAsync("SO-BA-OP-01", customerId, RepId);

        const string bepId = "bep_business_action_idempotent";
        await RegisterAndPublishBepAsync(bepId, BuildSimpleBusinessActionBepDefinition(bepId));

        const string operationId = "start_business_action_bep";
        await RegisterAndPublishOperationAsync(
            operationId,
            BuildBusinessActionOperationDefinition(operationId, bepId));

        var request = new JsonObject
        {
            ["target_record_id"] = orderId.ToString("D"),
            ["idempotency_key"] = "business-action-bep-acceptance",
            ["input"] = new JsonObject
            {
                ["business_key"] = "SO-BA-OP-01",
                ["requested_by"] = "sales"
            }
        };

        Guid executionId;
        using (var response = await ExecuteOperationAsync(operationId, request.ToJsonString(), RepApiKey))
        {
            Assert.Equal(200, (int)response.StatusCode);
            var result = await ReadJsonAsync(response);
            Assert.Equal("Accepted", result.GetProperty("status").GetString());
            Assert.False(result.GetProperty("idempotency_replayed").GetBoolean());
            executionId = result.GetProperty("execution_id").GetGuid();
            Assert.Equal(
                "business_action.execute.requested",
                result.GetProperty("events")[0].GetProperty("event_type").GetString());
        }

        using (var replay = await ExecuteOperationAsync(operationId, request.ToJsonString(), RepApiKey))
        {
            Assert.Equal(200, (int)replay.StatusCode);
            var result = await ReadJsonAsync(replay);
            Assert.Equal("Accepted", result.GetProperty("status").GetString());
            Assert.True(result.GetProperty("idempotency_replayed").GetBoolean());
            Assert.Equal(executionId, result.GetProperty("execution_id").GetGuid());
        }

        using (var preDispatchScope = _factory!.Services.CreateScope())
        {
            var preDispatchStore = preDispatchScope.ServiceProvider.GetRequiredService<IBepExecutionStore>();
            Assert.Null(await preDispatchStore.GetInstanceByOperationExecutionIdAsync(executionId));
        }

        using var scope = _factory!.Services.CreateScope();
        var dispatcher = scope.ServiceProvider.GetRequiredService<IOutboxDispatcher>();
        var dispatch = await dispatcher.DispatchAsync(10, "b5-business-action-consumer");
        Assert.Equal(1, dispatch.Succeeded);

        var bepStore = scope.ServiceProvider.GetRequiredService<IBepExecutionStore>();
        var instance = await bepStore.GetInstanceByOperationExecutionIdAsync(executionId);
        Assert.NotNull(instance);
        Assert.Equal(bepId, instance!.BepId);
        Assert.Equal(1, instance.BepVersion);
        Assert.Equal("Succeeded", instance.Status);

        var operationTransactions = scope.ServiceProvider.GetRequiredService<IOperationTransactionRunner>();
        var completed = await operationTransactions.ExecuteAsync(
            (transaction, token) => transaction.GetExecutionAsync(executionId, token));
        Assert.NotNull(completed);
        Assert.Equal("Succeeded", completed!.Status);
        Assert.Equal("OPERATION_BUSINESS_ACTION_STARTED", completed.ResultCode);
        Assert.Equal(instance.Id, completed.Output!.Value.GetProperty("bep_instance_id").GetGuid());

        using (var completedReplay = await ExecuteOperationAsync(operationId, request.ToJsonString(), RepApiKey))
        {
            Assert.Equal(200, (int)completedReplay.StatusCode);
            var result = await ReadJsonAsync(completedReplay);
            Assert.Equal("Succeeded", result.GetProperty("status").GetString());
            Assert.True(result.GetProperty("idempotency_replayed").GetBoolean());
            Assert.Equal(executionId, result.GetProperty("execution_id").GetGuid());
        }

        var outbox = (await Database.ListOutboxAsync()).Where(row => row.ExecutionId == executionId).ToArray();
        Assert.Single(outbox);
        var audits = (await Database.ListAuditsAsync()).Where(row => row.ExecutionId == executionId).ToArray();
        Assert.Equal(2, audits.Length);
        Assert.Contains(audits, row => row.Result == "Accepted");
        Assert.Contains(audits, row => row.Action == "business_action.bep.started" && row.Result == "Succeeded");
    }

    [PostgresFact]
    public async Task BusinessActionBep_FinalizesParentAsFailedWhenBepFails()
    {
        await ImportAndPublishSalesDemoAsync();
        await SeedAuthorizationAsync();
        var customerId = await CreateRecordAsync(
            "customer",
            """{ "customer_code": "C-BA-OP-FAIL", "name": "Business Action failure", "contact_phone": "13800138019", "address": "Test" }""",
            RepId);
        var orderId = await CreateOrderAsync("SO-BA-OP-FAIL", customerId, RepId);

        const string bepId = "bep_business_action_failure";
        await RegisterAndPublishBepAsync(bepId, BuildFailingBusinessActionBepDefinition(bepId));

        const string operationId = "start_failing_business_action_bep";
        await RegisterAndPublishOperationAsync(
            operationId,
            BuildBusinessActionOperationDefinition(operationId, bepId));

        var request = new JsonObject
        {
            ["target_record_id"] = orderId.ToString("D"),
            ["idempotency_key"] = "business-action-bep-failure",
            ["input"] = new JsonObject { ["business_key"] = "SO-BA-OP-FAIL" }
        };

        Guid executionId;
        using (var response = await ExecuteOperationAsync(operationId, request.ToJsonString(), RepApiKey))
        {
            Assert.Equal(200, (int)response.StatusCode);
            var accepted = await ReadJsonAsync(response);
            Assert.Equal("Accepted", accepted.GetProperty("status").GetString());
            executionId = accepted.GetProperty("execution_id").GetGuid();
        }

        using (var scope = _factory!.Services.CreateScope())
        {
            var dispatcher = scope.ServiceProvider.GetRequiredService<IOutboxDispatcher>();
            var dispatch = await dispatcher.DispatchAsync(10, "b5-business-action-bep-failure");
            Assert.Equal(1, dispatch.Succeeded);

            var bepStore = scope.ServiceProvider.GetRequiredService<IBepExecutionStore>();
            var bepInstance = await bepStore.GetInstanceByOperationExecutionIdAsync(executionId);
            Assert.NotNull(bepInstance);
            Assert.Equal(OperationContractConstants.BepStatusFailed, bepInstance!.Status);

            var transactions = scope.ServiceProvider.GetRequiredService<IOperationTransactionRunner>();
            var execution = await transactions.ExecuteAsync(
                (transaction, token) => transaction.GetExecutionAsync(executionId, token));
            Assert.NotNull(execution);
            Assert.Equal(OperationContractConstants.ExecutionStatusFailed, execution!.Status);
            Assert.Equal(OperationContractConstants.BusinessActionFailedResultCode, execution.ResultCode);
            Assert.Equal(
                OperationContractConstants.BepStatusFailed,
                execution.Output!.Value.GetProperty("bep_status").GetString());
        }

        using (var replay = await ExecuteOperationAsync(operationId, request.ToJsonString(), RepApiKey))
        {
            Assert.Equal(200, (int)replay.StatusCode);
            var result = await ReadJsonAsync(replay);
            Assert.Equal(OperationContractConstants.ExecutionStatusFailed, result.GetProperty("status").GetString());
            Assert.Equal(OperationContractConstants.BusinessActionFailedResultCode, result.GetProperty("result_code").GetString());
            Assert.True(result.GetProperty("idempotency_replayed").GetBoolean());
            Assert.Equal(executionId, result.GetProperty("execution_id").GetGuid());
        }

        var audits = (await Database.ListAuditsAsync())
            .Where(item => item.ExecutionId == executionId)
            .ToArray();
        Assert.Contains(audits, item =>
            item.Action == "business_action.bep.failed"
            && item.Result == OperationContractConstants.ExecutionStatusFailed);
    }

    [PostgresFact]
    public async Task BusinessActionSequence_AcceptsDispatchesChildAndFinalizesParentIdempotently()
    {
        await ImportAndPublishSalesDemoAsync();
        await SeedAuthorizationAsync();
        var customerId = await CreateRecordAsync(
            "customer",
            """{ "customer_code": "C-BA-SEQ-01", "name": "Sequence Action", "contact_phone": "13800138031", "address": "Test" }""",
            RepId);
        var orderId = await CreateOrderAsync("SO-BA-SEQ-01", customerId, RepId);

        await RegisterAndPublishOperationAsync(SubmitOperationId, BuildSubmitSalesOrderDefinition());
        const string operationId = "submit_sales_order_sequence";
        await RegisterAndPublishOperationAsync(operationId, BuildSequenceBusinessActionOperationDefinition(operationId));

        var request = new JsonObject
        {
            ["target_record_id"] = orderId.ToString("D"),
            ["idempotency_key"] = "business-action-sequence-acceptance",
            ["input"] = new JsonObject()
        };

        Guid parentExecutionId;
        using (var response = await ExecuteOperationAsync(operationId, request.ToJsonString(), RepApiKey))
        {
            Assert.Equal(200, (int)response.StatusCode);
            var accepted = await ReadJsonAsync(response);
            Assert.Equal("Accepted", accepted.GetProperty("status").GetString());
            parentExecutionId = accepted.GetProperty("execution_id").GetGuid();
            Assert.Equal("business_action.execute.requested", accepted.GetProperty("events")[0].GetProperty("event_type").GetString());
        }

        using (var beforeDispatch = _factory!.Services.CreateScope())
        {
            var receipts = beforeDispatch.ServiceProvider.GetRequiredService<IOperationSequenceStepReceiptRepository>();
            Assert.Null(await receipts.GetAsync(parentExecutionId, "submit"));
        }

        using (var scope = _factory!.Services.CreateScope())
        {
            var dispatcher = scope.ServiceProvider.GetRequiredService<IOutboxDispatcher>();
            var dispatch = await dispatcher.DispatchAsync(10, "b5-business-action-sequence-consumer");
            Assert.Equal(1, dispatch.Succeeded);

            var transactions = scope.ServiceProvider.GetRequiredService<IOperationTransactionRunner>();
            var parent = await transactions.ExecuteAsync(
                (transaction, token) => transaction.GetExecutionAsync(parentExecutionId, token));
            Assert.NotNull(parent);
            Assert.Equal("Succeeded", parent!.Status);
            Assert.Equal("OPERATION_BUSINESS_ACTION_SEQUENCE_COMPLETED", parent.ResultCode);
            Assert.Equal(orderId, parent.TargetRecordId);
            Assert.Equal("submitted", parent.Output!.Value.GetProperty("data").GetProperty("business_status").GetString());

            var receipts = scope.ServiceProvider.GetRequiredService<IOperationSequenceStepReceiptRepository>();
            var receipt = await receipts.GetAsync(parentExecutionId, "submit");
            Assert.NotNull(receipt);
            Assert.Equal("Succeeded", receipt!.Status);
            Assert.NotNull(receipt.ChildExecutionId);
            Assert.Equal("submit_sales_order", receipt.OperationId);
            Assert.Equal(1, receipt.OperationVersion);
        }

        using (var replay = await ExecuteOperationAsync(operationId, request.ToJsonString(), RepApiKey))
        {
            Assert.Equal(200, (int)replay.StatusCode);
            var result = await ReadJsonAsync(replay);
            Assert.Equal("Succeeded", result.GetProperty("status").GetString());
            Assert.True(result.GetProperty("idempotency_replayed").GetBoolean());
            Assert.Equal(parentExecutionId, result.GetProperty("execution_id").GetGuid());
        }

        var audits = (await Database.ListAuditsAsync()).Where(row => row.ExecutionId == parentExecutionId).ToArray();
        Assert.Equal(2, audits.Length);
        Assert.Contains(audits, row => row.Result == "Accepted");
        Assert.Contains(audits, row => row.Action == "business_action.sequence.completed" && row.Result == "Succeeded");
    }

    [PostgresFact]
    public async Task BusinessActionSequence_CompensatesCommittedStepsInReverseOrder()
    {
        await ImportAndPublishSalesDemoAsync();
        await SeedAuthorizationAsync();
        var customerId = await CreateRecordAsync(
            "customer",
            """{ "customer_code": "C-BA-SEQ-02", "name": "Sequence Compensation", "contact_phone": "13800138032", "address": "Test" }""",
            RepId);
        var orderId = await CreateOrderAsync("SO-BA-SEQ-02", customerId, RepId);

        await RegisterAndPublishOperationAsync(SubmitOperationId, BuildSubmitSalesOrderDefinition());
        const string restoreOperationId = "restore_sales_order_sequence";
        await RegisterAndPublishOperationAsync(restoreOperationId, BuildRestoreSalesOrderDefinition(restoreOperationId));

        var steps = new JsonArray
        {
            BuildSequenceStep("submit_first", SubmitOperationId, 1, 1, restoreOperationId, 2),
            BuildSequenceStep("submit_again", SubmitOperationId, 1, 2, restoreOperationId, 3)
        };
        const string operationId = "submit_sales_order_sequence_compensate";
        await RegisterAndPublishOperationAsync(
            operationId,
            BuildSequenceBusinessActionOperationDefinition(operationId, steps, "compensate"));

        var request = new JsonObject
        {
            ["target_record_id"] = orderId.ToString("D"),
            ["idempotency_key"] = "business-action-sequence-compensation",
            ["input"] = new JsonObject()
        };

        Guid parentExecutionId;
        using (var response = await ExecuteOperationAsync(operationId, request.ToJsonString(), RepApiKey))
        {
            Assert.Equal(200, (int)response.StatusCode);
            var accepted = await ReadJsonAsync(response);
            Assert.Equal("Accepted", accepted.GetProperty("status").GetString());
            parentExecutionId = accepted.GetProperty("execution_id").GetGuid();
        }

        using (var scope = _factory!.Services.CreateScope())
        {
            var dispatcher = scope.ServiceProvider.GetRequiredService<IOutboxDispatcher>();
            var dispatch = await dispatcher.DispatchAsync(10, "b5-business-action-sequence-compensate");
            Assert.Equal(1, dispatch.Succeeded);

            var receipts = scope.ServiceProvider.GetRequiredService<IOperationSequenceStepReceiptRepository>();
            var first = await receipts.GetAsync(parentExecutionId, "submit_first");
            var second = await receipts.GetAsync(parentExecutionId, "submit_again");
            Assert.NotNull(first);
            Assert.NotNull(second);
            Assert.Equal("Succeeded", first!.Status);
            Assert.Equal("Compensated", first.CompensationStatus);
            Assert.NotNull(first.CompensationExecutionId);
            Assert.Equal("Failed", second!.Status);
        }

        await AssertBusinessRecordStateAsync(orderId, 3, "draft");
        var parentExecution = (await Database.ListExecutionsAsync()).Single(item => item.Id == parentExecutionId);
        Assert.Equal("Failed", parentExecution.Status);
        Assert.Equal("OPERATION_BUSINESS_ACTION_FAILED", parentExecution.ResultCode);
        var audits = (await Database.ListAuditsAsync()).Where(row => row.ExecutionId == parentExecutionId).ToArray();
        Assert.Equal(2, audits.Length);
        Assert.Contains(audits, row => row.Result == "Accepted");
        Assert.Contains(audits, row => row.Action == "business_action.sequence.failed" && row.Result == "Failed");
    }

    [PostgresFact]
    public async Task BusinessActionSequence_PersistsCompensationFailureWithoutPretendingRollback()
    {
        await ImportAndPublishSalesDemoAsync();
        await SeedAuthorizationAsync();
        var customerId = await CreateRecordAsync(
            "customer",
            """{ "customer_code": "C-BA-SEQ-03", "name": "Sequence Compensation Failure", "contact_phone": "13800138033", "address": "Test" }""",
            RepId);
        var orderId = await CreateOrderAsync("SO-BA-SEQ-03", customerId, RepId);

        await RegisterAndPublishOperationAsync(SubmitOperationId, BuildSubmitSalesOrderDefinition());
        const string restoreOperationId = "restore_sales_order_sequence_failure";
        await RegisterAndPublishOperationAsync(restoreOperationId, BuildFailingRestoreSalesOrderDefinition(restoreOperationId));
        var steps = new JsonArray
        {
            BuildSequenceStep("submit_first", SubmitOperationId, 1, 1, restoreOperationId, 2),
            BuildSequenceStep("submit_again", SubmitOperationId, 1, 2, restoreOperationId, 3)
        };
        const string operationId = "submit_sales_order_sequence_compensation_failure";
        await RegisterAndPublishOperationAsync(
            operationId,
            BuildSequenceBusinessActionOperationDefinition(operationId, steps, "compensate"));

        var request = new JsonObject
        {
            ["target_record_id"] = orderId.ToString("D"),
            ["idempotency_key"] = "business-action-sequence-compensation-failure",
            ["input"] = new JsonObject()
        };
        Guid parentExecutionId;
        using (var response = await ExecuteOperationAsync(operationId, request.ToJsonString(), RepApiKey))
        {
            Assert.Equal(200, (int)response.StatusCode);
            var accepted = await ReadJsonAsync(response);
            parentExecutionId = accepted.GetProperty("execution_id").GetGuid();
        }

        using (var scope = _factory!.Services.CreateScope())
        {
            var dispatcher = scope.ServiceProvider.GetRequiredService<IOutboxDispatcher>();
            var dispatch = await dispatcher.DispatchAsync(10, "b5-business-action-sequence-compensation-failure");
            Assert.Equal(1, dispatch.Succeeded);

            var receipts = scope.ServiceProvider.GetRequiredService<IOperationSequenceStepReceiptRepository>();
            var first = await receipts.GetAsync(parentExecutionId, "submit_first");
            Assert.NotNull(first);
            Assert.Equal("Succeeded", first!.Status);
            Assert.Equal("CompensationFailed", first.CompensationStatus);
            Assert.NotNull(first.CompensationErrorCode);
            Assert.NotNull(first.CompensationCompletedAt);
        }

        await AssertBusinessRecordStateAsync(orderId, 2, "submitted");
        var parent = (await Database.ListExecutionsAsync()).Single(item => item.Id == parentExecutionId);
        Assert.Equal("Failed", parent.Status);
        Assert.Equal("OPERATION_BUSINESS_ACTION_FAILED", parent.ResultCode);
    }

    [PostgresFact]
    public async Task BusinessActionUnsupportedFailurePolicies_RemainFailClosedBeforeAcceptance()
    {
        await ImportAndPublishSalesDemoAsync();
        await SeedAuthorizationAsync();
        var customerId = await CreateRecordAsync(
            "customer",
            """{ "customer_code": "C-BA-OP-02", "name": "Business Action Failure Policy", "contact_phone": "13800138012", "address": "Test" }""",
            RepId);
        var orderId = await CreateOrderAsync("SO-BA-OP-02", customerId, RepId);

        const string bepId = "bep_business_action_failure_policy_blocked";
        await RegisterAndPublishBepAsync(bepId, BuildSimpleBusinessActionBepDefinition(bepId));

        foreach (var failurePolicy in new[] { "reject", "compensate" })
        {
            var operationId = "start_business_action_" + failurePolicy + "_blocked";
            var definition = BuildBusinessActionOperationDefinition(operationId, bepId);
            var action = (JsonObject)definition["business_action"]!;
            action["failure_policy"] = failurePolicy;
            if (failurePolicy == "compensate")
                ((JsonObject)definition["compensation_policy"]!)["mode"] = "manual_recovery";
            await RegisterAndPublishOperationAsync(operationId, definition);

            var executionCount = await Database.CountExecutionAsync();
            var idempotencyCount = await Database.CountIdempotencyAsync();
            var auditCount = await Database.CountAuditAsync();
            var outboxCount = await Database.CountOutboxAsync();
            var request = new JsonObject
            {
                ["target_record_id"] = orderId.ToString("D"),
                ["idempotency_key"] = "business-action-" + failurePolicy + "-blocked",
                ["input"] = new JsonObject { ["business_key"] = "SO-BA-OP-02" }
            };

            using var response = await ExecuteOperationAsync(operationId, request.ToJsonString(), RepApiKey);
            await AssertErrorAsync(response, 501, "OPERATION_UNSUPPORTED");

            Assert.Equal(executionCount, await Database.CountExecutionAsync());
            Assert.Equal(idempotencyCount, await Database.CountIdempotencyAsync());
            Assert.Equal(auditCount, await Database.CountAuditAsync());
            Assert.Equal(outboxCount, await Database.CountOutboxAsync());
        }
    }

    [PostgresFact]
    public async Task BusinessActionConsumer_BindingMismatchFinalizesFailedAndReplayReturnsFailure()
    {
        await ImportAndPublishSalesDemoAsync();
        await SeedAuthorizationAsync();
        var customerId = await CreateRecordAsync(
            "customer",
            """{ "customer_code": "C-BA-OP-03", "name": "Business Action Binding Mismatch", "contact_phone": "13800138013", "address": "Test" }""",
            RepId);
        var orderId = await CreateOrderAsync("SO-BA-OP-03", customerId, RepId);

        const string bepId = "bep_business_action_binding_mismatch";
        await RegisterAndPublishBepAsync(bepId, BuildSimpleBusinessActionBepDefinition(bepId));
        const string operationId = "start_business_action_binding_mismatch";
        await RegisterAndPublishOperationAsync(
            operationId,
            BuildBusinessActionOperationDefinition(operationId, bepId));

        var request = new JsonObject
        {
            ["target_record_id"] = orderId.ToString("D"),
            ["idempotency_key"] = "business-action-binding-mismatch",
            ["input"] = new JsonObject { ["business_key"] = "SO-BA-OP-03" }
        };

        Guid executionId;
        using (var response = await ExecuteOperationAsync(operationId, request.ToJsonString(), RepApiKey))
        {
            Assert.Equal(200, (int)response.StatusCode);
            var accepted = await ReadJsonAsync(response);
            Assert.Equal("Accepted", accepted.GetProperty("status").GetString());
            executionId = accepted.GetProperty("execution_id").GetGuid();
        }

        // Simulate an invalid persisted envelope. The consumer must compare the event's
        // pinned BEP version with the immutable published Operation binding and fail closed.
        await Database.ExecuteSqlAsync($$"""
            UPDATE operation.outbox_event
            SET payload = jsonb_set(payload, '{bep_version}', '2'::jsonb, false)
            WHERE execution_id = '{{executionId:D}}'
              AND event_type = 'business_action.execute.requested'
            """);

        using (var scope = _factory!.Services.CreateScope())
        {
            var dispatcher = scope.ServiceProvider.GetRequiredService<IOutboxDispatcher>();
            await dispatcher.DispatchAsync(10, "b5-business-action-binding-mismatch");
            var transactions = scope.ServiceProvider.GetRequiredService<IOperationTransactionRunner>();
            var failed = await transactions.ExecuteAsync(
                (transaction, token) => transaction.GetExecutionAsync(executionId, token));
            Assert.NotNull(failed);
            Assert.Equal("Failed", failed!.Status);
            Assert.Equal("OPERATION_BUSINESS_ACTION_FAILED", failed.ResultCode);

            var bepStore = scope.ServiceProvider.GetRequiredService<IBepExecutionStore>();
            Assert.Null(await bepStore.GetInstanceByOperationExecutionIdAsync(executionId));
        }

        using (var replay = await ExecuteOperationAsync(operationId, request.ToJsonString(), RepApiKey))
        {
            Assert.Equal(200, (int)replay.StatusCode);
            var result = await ReadJsonAsync(replay);
            Assert.Equal("Failed", result.GetProperty("status").GetString());
            Assert.True(result.GetProperty("idempotency_replayed").GetBoolean());
            Assert.Equal(executionId, result.GetProperty("execution_id").GetGuid());
        }

        var audits = (await Database.ListAuditsAsync()).Where(row => row.ExecutionId == executionId).ToArray();
        Assert.Equal(2, audits.Length);
        Assert.Contains(audits, row => row.Result == "Accepted");
        Assert.Contains(audits, row => row.Action == "business_action.failed" && row.Result == "Failed");
        Assert.Single(await Database.ListOutboxAsync(), row => row.ExecutionId == executionId);
    }

    [PostgresFact]
    public async Task B5_SalesOrder_EndToEnd_Import_Records_Operation_Bep_Workflow_And_Guards()
    {
        // (a) Admin imports and publishes the sales-demo definition package.
        await ImportAndPublishSalesDemoAsync();

        // (b) Seed auth.* department, roles, business principals, memberships and access policies.
        await SeedAuthorizationAsync();

        // (c) Seed customer and draft sales-order fixtures in the isolated PostgreSQL database.
        var customerId = await CreateRecordAsync(
            "customer",
            """
            {
              "customer_code": "C-B5-001",
              "name": "B5 验收客户",
              "contact_phone": "13800138001",
              "address": "上海市浦东新区验收路 1 号"
            }
            """,
            RepId);
        var order1Id = await CreateOrderAsync("SO-B5-001", customerId, RepId);
        var order2Id = await CreateOrderAsync("SO-B5-002", customerId, RepId);
        var order3Id = await CreateOrderAsync("SO-B5-003", customerId, RepId);

        // (d) Admin registers and publishes the submit and approve operations over HTTP.
        await RegisterAndPublishOperationAsync(SubmitOperationId, BuildSubmitSalesOrderDefinition());
        await RegisterAndPublishOperationAsync(ApproveOperationId, BuildApproveSalesOrderDefinition());

        // (e) Admin registers and publishes the BEP; business principal executes it over HTTP.
        await RegisterAndPublishBepAsync(BepId, BuildSalesOrderBepDefinition());

        using (var adminExecuteBep = await ExecuteBepAsync(
                   BepId,
                   $$"""{ "context": { "target_record_id": "{{order1Id:D}}", "expected_version": 1 } }""",
                   AdminApiKey))
        {
            await AssertErrorAsync(adminExecuteBep, 403, BootstrapForbiddenCode);
        }

        Guid bepInstanceId;
        using (var executeBep = await ExecuteBepAsync(
                   BepId,
                   $$"""{ "context": { "target_record_id": "{{order1Id:D}}", "expected_version": 1 } }""",
                   RepApiKey))
        {
            Assert.Equal(200, (int)executeBep.StatusCode);
            var bep = await ReadJsonAsync(executeBep);
            bepInstanceId = bep.GetProperty("instance_id").GetGuid();
            Assert.NotEqual(Guid.Empty, bepInstanceId);
            Assert.Equal("Succeeded", bep.GetProperty("status").GetString());
            Assert.Equal(BepId, bep.GetProperty("bep_id").GetString());
            Assert.Equal(1, bep.GetProperty("bep_version").GetInt32());
            Assert.Equal(RepId, bep.GetProperty("principal_id").GetGuid());
            Assert.Equal(DepartmentId, bep.GetProperty("active_department_id").GetGuid());
            Assert.Equal("submitted", bep.GetProperty("output").GetProperty("business_status").GetString());

            var nodes = bep.GetProperty("nodes");
            Assert.Equal(9, nodes.GetArrayLength());
            var nodeIds = nodes.EnumerateArray().Select(node => node.GetProperty("node_id").GetString()!).ToArray();
            Assert.Equal(
                new[]
                {
                    "n_read_order", "n_prepare", "n_decision", "n_split", "n_check_amount",
                    "n_check_customer", "n_join", "n_submit_order", "n_end"
                }.OrderBy(id => id, StringComparer.Ordinal),
                nodeIds.OrderBy(id => id, StringComparer.Ordinal));
            Assert.All(nodes.EnumerateArray(), node =>
            {
                Assert.Equal("Succeeded", node.GetProperty("status").GetString());
                Assert.Equal(1, node.GetProperty("attempt").GetInt32());
                Assert.NotEqual(JsonValueKind.Null, node.GetProperty("started_at").ValueKind);
                Assert.NotEqual(JsonValueKind.Null, node.GetProperty("completed_at").ValueKind);
            });
            Assert.Equal(
                "SO-B5-001",
                nodes.EnumerateArray()
                    .Single(node => node.GetProperty("node_id").GetString() == "n_read_order")
                    .GetProperty("output").GetProperty("data").GetProperty("order_no").GetString());
            Assert.True(
                nodes.EnumerateArray()
                    .Single(node => node.GetProperty("node_id").GetString() == "n_prepare")
                    .GetProperty("output").GetProperty("ready").GetBoolean());
        }

        using (var adminGetBep = await SendAsync(
                   HttpMethod.Get,
                   $"/api/v1/runtime/bep-instances/{bepInstanceId:D}",
                   apiKey: AdminApiKey))
        {
            await AssertErrorAsync(adminGetBep, 403, BootstrapForbiddenCode);
        }

        using (var getBep = await SendAsync(
                   HttpMethod.Get,
                   $"/api/v1/runtime/bep-instances/{bepInstanceId:D}",
                   apiKey: RepApiKey))
        {
            Assert.Equal(200, (int)getBep.StatusCode);
            var loaded = await ReadJsonAsync(getBep);
            Assert.Equal(bepInstanceId, loaded.GetProperty("instance_id").GetGuid());
            Assert.Equal("Succeeded", loaded.GetProperty("status").GetString());
            Assert.Equal(9, loaded.GetProperty("nodes").GetArrayLength());
        }

        // (f) Admin registers and publishes the approval workflow; business principal submits
        // order 2 and starts the workflow over HTTP; manager claims and completes the HumanTask.
        await RegisterAndPublishWorkflowAsync(WorkflowId, BuildSalesOrderApprovalWorkflow());

        using (var submitOrder2 = await ExecuteOperationAsync(
                   SubmitOperationId,
                   BuildExecuteBody(order2Id, "b5-order2-submit", expectedVersion: 1),
                   RepApiKey))
        {
            Assert.Equal(200, (int)submitOrder2.StatusCode);
            var result = await ReadJsonAsync(submitOrder2);
            Assert.Equal("Succeeded", result.GetProperty("status").GetString());
            Assert.Equal(2, result.GetProperty("output").GetProperty("version").GetInt32());
            Assert.Equal("submitted", result.GetProperty("output").GetProperty("data").GetProperty("business_status").GetString());
        }

        using (var adminStartWorkflow = await StartWorkflowAsync(order2Id, AdminApiKey))
        {
            await AssertErrorAsync(adminStartWorkflow, 403, BootstrapForbiddenCode);
        }

        Guid workflowInstanceId;
        Guid taskId;
        using (var startWorkflow = await StartWorkflowAsync(order2Id, RepApiKey))
        {
            Assert.Equal(200, (int)startWorkflow.StatusCode);
            var detail = await ReadJsonAsync(startWorkflow);
            var instance = GetPropertyIgnoreCase(detail, "instance");
            workflowInstanceId = instance.GetProperty("id").GetGuid();
            Assert.NotEqual(Guid.Empty, workflowInstanceId);
            Assert.Equal(1, instance.GetProperty("workflow_version").GetInt32());
            Assert.Equal("Waiting", instance.GetProperty("status").GetString());
            Assert.Equal("manager_approval", instance.GetProperty("current_step_id").GetString());
            Assert.Equal(order2Id, instance.GetProperty("target_record_id").GetGuid());
            Assert.Equal(RepId, instance.GetProperty("principal_id").GetGuid());

            var tasks = GetPropertyIgnoreCase(detail, "humanTasks");
            Assert.Equal(1, tasks.GetArrayLength());
            var task = tasks[0];
            taskId = task.GetProperty("id").GetGuid();
            Assert.NotEqual(Guid.Empty, taskId);
            Assert.Equal("manager_approval", task.GetProperty("step_id").GetString());
            Assert.Equal("Pending", task.GetProperty("status").GetString());
            Assert.Contains(
                SalesManagerRole,
                task.GetProperty("candidate_roles").EnumerateArray().Select(item => item.GetString()));
            Assert.NotEqual(JsonValueKind.Null, task.GetProperty("due_at").ValueKind);
        }

        using (var adminClaim = await SendAsync(
                   HttpMethod.Post,
                   $"/api/v1/runtime/workflow-tasks/{taskId:D}/claim",
                   apiKey: AdminApiKey))
        {
            await AssertErrorAsync(adminClaim, 403, BootstrapForbiddenCode);
        }

        using (var outsiderClaim = await SendAsync(
                   HttpMethod.Post,
                   $"/api/v1/runtime/workflow-tasks/{taskId:D}/claim",
                   apiKey: OutsiderApiKey))
        {
            await AssertErrorAsync(outsiderClaim, 403, "WORKFLOW_FORBIDDEN");
        }

        using (var claimTask = await SendAsync(
                   HttpMethod.Post,
                   $"/api/v1/runtime/workflow-tasks/{taskId:D}/claim",
                   apiKey: ManagerApiKey))
        {
            Assert.Equal(200, (int)claimTask.StatusCode);
            var claimed = await ReadJsonAsync(claimTask);
            Assert.Equal("Claimed", claimed.GetProperty("status").GetString());
            Assert.Equal(ManagerId, claimed.GetProperty("claimed_by").GetGuid());
        }

        using (var completeTask = await SendAsync(
                   HttpMethod.Post,
                   $"/api/v1/runtime/workflow-tasks/{taskId:D}/complete",
                   """{ "input": { "decision": "approved", "comment": "同意提交" } }""",
                   ManagerApiKey))
        {
            Assert.Equal(200, (int)completeTask.StatusCode);
            var detail = await ReadJsonAsync(completeTask);
            var instance = GetPropertyIgnoreCase(detail, "instance");
            Assert.Equal("Completed", instance.GetProperty("status").GetString());
            Assert.Equal("done", instance.GetProperty("current_step_id").GetString());
            Assert.NotEqual(JsonValueKind.Null, instance.GetProperty("completed_at").ValueKind);

            var tasks = GetPropertyIgnoreCase(detail, "humanTasks");
            Assert.Equal(1, tasks.GetArrayLength());
            Assert.Equal("Completed", tasks[0].GetProperty("status").GetString());
            Assert.Equal(ManagerId, tasks[0].GetProperty("completed_by").GetGuid());
            Assert.Equal("approved", tasks[0].GetProperty("result").GetProperty("decision").GetString());
        }

        using (var getWorkflow = await SendAsync(
                   HttpMethod.Get,
                   $"/api/v1/runtime/workflows/instances/{workflowInstanceId:D}",
                   apiKey: ManagerApiKey))
        {
            Assert.Equal(200, (int)getWorkflow.StatusCode);
            var detail = await ReadJsonAsync(getWorkflow);
            Assert.Equal("Completed", GetPropertyIgnoreCase(detail, "instance").GetProperty("status").GetString());
        }

        // (g) Idempotency / concurrency / authorization checks on order 3 via direct runtime API.
        using (var unauthorized = await ExecuteOperationAsync(
                   SubmitOperationId,
                   BuildExecuteBody(order3Id, "b5-order3-unauthorized", expectedVersion: 1),
                   OutsiderApiKey))
        {
            await AssertErrorAsync(unauthorized, 403, "OPERATION_FORBIDDEN");
        }

        using (var concurrencyConflict = await ExecuteOperationAsync(
                   SubmitOperationId,
                   BuildExecuteBody(order3Id, "b5-order3-concurrency", expectedVersion: 2),
                   RepApiKey))
        {
            await AssertErrorAsync(concurrencyConflict, 409, "OPERATION_CONCURRENCY_CONFLICT");
        }

        using (var adminExecuteOperation = await ExecuteOperationAsync(
                   SubmitOperationId,
                   BuildExecuteBody(order3Id, "b5-order3-admin", expectedVersion: 1),
                   AdminApiKey))
        {
            await AssertErrorAsync(adminExecuteOperation, 403, BootstrapForbiddenCode);
        }

        Guid order3ExecutionId;
        using (var firstSubmit = await ExecuteOperationAsync(
                   SubmitOperationId,
                   BuildExecuteBody(order3Id, "b5-order3-idem", expectedVersion: 1, inputJson: """{ "confirm": true, "note": "first" }"""),
                   RepApiKey))
        {
            Assert.Equal(200, (int)firstSubmit.StatusCode);
            var result = await ReadJsonAsync(firstSubmit);
            Assert.Equal("Succeeded", result.GetProperty("status").GetString());
            Assert.False(result.GetProperty("idempotency_replayed").GetBoolean());
            order3ExecutionId = result.GetProperty("execution_id").GetGuid();
        }

        using (var replay = await ExecuteOperationAsync(
                   SubmitOperationId,
                   BuildExecuteBody(order3Id, "b5-order3-idem", expectedVersion: 1, inputJson: """{ "confirm": true, "note": "first" }"""),
                   RepApiKey))
        {
            Assert.Equal(200, (int)replay.StatusCode);
            var result = await ReadJsonAsync(replay);
            Assert.Equal("Succeeded", result.GetProperty("status").GetString());
            Assert.True(result.GetProperty("idempotency_replayed").GetBoolean());
            Assert.Equal(order3ExecutionId, result.GetProperty("execution_id").GetGuid());
        }

        using (var conflict = await ExecuteOperationAsync(
                   SubmitOperationId,
                   BuildExecuteBody(order3Id, "b5-order3-idem", expectedVersion: 1, inputJson: """{ "confirm": true, "note": "different" }"""),
                   RepApiKey))
        {
            await AssertErrorAsync(conflict, 409, "OPERATION_IDEMPOTENCY_CONFLICT");
        }

        using (var invalidTransition = await ExecuteOperationAsync(
                   SubmitOperationId,
                   BuildExecuteBody(order3Id, "b5-order3-rejected", expectedVersion: 2),
                   RepApiKey))
        {
            Assert.Equal(200, (int)invalidTransition.StatusCode);
            var result = await ReadJsonAsync(invalidTransition);
            Assert.Equal("Rejected", result.GetProperty("status").GetString());
            Assert.Equal("OPERATION_STATE_TRANSITION_INVALID", result.GetProperty("error").GetProperty("code").GetString());
            Assert.Equal(0, result.GetProperty("events").GetArrayLength());
        }

        // (h) Database consistency across business data, Operation, BEP and Workflow tables.
        await AssertBusinessRecordStateAsync(order1Id, expectedVersion: 2, expectedStatus: "submitted");
        await AssertBusinessRecordStateAsync(order2Id, expectedVersion: 3, expectedStatus: "approved");
        await AssertBusinessRecordStateAsync(order3Id, expectedVersion: 2, expectedStatus: "submitted");

        Assert.Equal(5, await Database.CountExecutionAsync());
        Assert.Equal(5, await Database.CountIdempotencyAsync());
        Assert.Equal(5, await Database.CountAuditAsync());
        Assert.Equal(4, await Database.CountOutboxAsync());

        // BEP instance + node execution trajectory persisted.
        var bepInstance = await GetBepInstanceRowAsync(bepInstanceId);
        Assert.NotNull(bepInstance);
        Assert.Equal("Succeeded", bepInstance!.Status);
        Assert.Equal(BepId, bepInstance.BepId);
        Assert.Equal(1, bepInstance.BepVersion);
        Assert.Equal(RepId, bepInstance.PrincipalId);
        Assert.Null(bepInstance.ErrorCode);
        Assert.False(string.IsNullOrWhiteSpace(bepInstance.CorrelationId));

        var bepNodes = await ListBepNodeRowsAsync(bepInstanceId);
        Assert.Equal(9, bepNodes.Count);
        Assert.All(bepNodes, node =>
        {
            Assert.Equal("Succeeded", node.Status);
            Assert.Equal(1, node.Attempt);
            Assert.NotNull(node.StartedAt);
            Assert.NotNull(node.CompletedAt);
        });

        var bepExecution = await GetExecutionByKeyAsync($"bep:{bepInstanceId:D}:n_submit_order");
        Assert.NotNull(bepExecution);
        Assert.Equal(SubmitOperationId, bepExecution!.OperationId);
        Assert.Equal("Succeeded", bepExecution.Status);
        Assert.Equal(RepId, bepExecution.PrincipalId);
        Assert.Equal(order1Id, bepExecution.TargetRecordId);
        await AssertExecutionAuditAndOutboxAsync(bepExecution.Id, expectedEventType: "sales_order.submitted", expectOutbox: true);

        // Workflow instance + HumanTask rows persisted, with traceable Operation execution/audit.
        var workflowInstance = await GetWorkflowInstanceRowAsync(workflowInstanceId);
        Assert.NotNull(workflowInstance);
        Assert.Equal("Completed", workflowInstance!.Status);
        Assert.Equal(WorkflowId, workflowInstance.WorkflowId);
        Assert.Equal(1, workflowInstance.WorkflowVersion);
        Assert.Equal("done", workflowInstance.CurrentStepId);
        Assert.Equal(RepId, workflowInstance.PrincipalId);
        Assert.Equal(order2Id, workflowInstance.TargetRecordId);

        var humanTask = await GetHumanTaskRowAsync(taskId);
        Assert.NotNull(humanTask);
        Assert.Equal("Completed", humanTask!.Status);
        Assert.Equal("manager_approval", humanTask.StepId);
        Assert.Equal(ManagerId, humanTask.ClaimedBy);
        Assert.Equal(ManagerId, humanTask.CompletedBy);
        Assert.NotNull(humanTask.DueAt);
        Assert.Contains(SalesManagerRole, humanTask.CandidateRolesJson);
        Assert.Contains("approved", humanTask.ResultJson);

        var workflowContext = ParseJson(workflowInstance.ContextJson);
        var trace = workflowContext.GetProperty("_workflow")
            .GetProperty("operation_executions")
            .GetProperty("approve_order");
        var approveExecutionId = trace.GetProperty("execution_id").GetGuid();
        var approveAuditId = trace.GetProperty("audit_id").GetGuid();
        Assert.Equal("Succeeded", trace.GetProperty("status").GetString());

        var approveExecution = await GetExecutionByIdAsync(approveExecutionId);
        Assert.NotNull(approveExecution);
        Assert.Equal(ApproveOperationId, approveExecution!.OperationId);
        Assert.Equal("Succeeded", approveExecution.Status);
        Assert.Equal(ManagerId, approveExecution.PrincipalId);
        Assert.Equal(order2Id, approveExecution.TargetRecordId);
        Assert.Equal($"workflow:{workflowInstanceId:D}:approve_order", approveExecution.IdempotencyKey);
        await AssertExecutionAuditAndOutboxAsync(
            approveExecutionId,
            expectedEventType: "sales_order.approved",
            expectOutbox: true,
            expectedAuditId: approveAuditId);

        // Direct order-2 submit and order-3 executions are persisted with expected outcomes.
        var order2SubmitExecution = await GetExecutionByKeyAsync("b5-order2-submit");
        Assert.NotNull(order2SubmitExecution);
        Assert.Equal("Succeeded", order2SubmitExecution!.Status);
        Assert.Equal(RepId, order2SubmitExecution.PrincipalId);

        var order3Execution = await GetExecutionByIdAsync(order3ExecutionId);
        Assert.NotNull(order3Execution);
        Assert.Equal("Succeeded", order3Execution!.Status);
        Assert.Equal("b5-order3-idem", order3Execution.IdempotencyKey);
        await AssertExecutionAuditAndOutboxAsync(order3Execution.Id, expectedEventType: "sales_order.submitted", expectOutbox: true);

        var rejectedExecution = await GetExecutionByKeyAsync("b5-order3-rejected");
        Assert.NotNull(rejectedExecution);
        Assert.Equal("Rejected", rejectedExecution!.Status);
        Assert.Equal("OPERATION_STATE_TRANSITION_INVALID", rejectedExecution.ResultCode);
        await AssertExecutionAuditAndOutboxAsync(
            rejectedExecution.Id,
            expectedEventType: null,
            expectOutbox: false,
            expectedAuditId: null,
            expectedResult: "Rejected");

        Assert.Null(await GetExecutionByKeyAsync("b5-order3-unauthorized"));
        Assert.Null(await GetExecutionByKeyAsync("b5-order3-concurrency"));
        Assert.Null(await GetExecutionByKeyAsync("b5-order3-admin"));

        // Sensitive fields are masked in audit payloads.
        var audits = await Database.ListAuditsAsync();
        foreach (var audit in audits)
        {
            Assert.DoesNotContain(customerId.ToString("D"), audit.PayloadJson, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("100.00", audit.PayloadJson, StringComparison.Ordinal);
            Assert.Contains("***", audit.PayloadJson, StringComparison.Ordinal);
        }

        // Outbox rows are pending under the default NoOp dispatcher (no background worker enabled).
        var outboxRows = await Database.ListOutboxAsync();
        Assert.Equal(4, outboxRows.Count);
        Assert.All(outboxRows, row => Assert.Equal("pending", row.Status));
        Assert.Equal(3, outboxRows.Count(row => row.EventType == "sales_order.submitted"));
        Assert.Equal(1, outboxRows.Count(row => row.EventType == "sales_order.approved"));
    }

    private async Task ImportAndPublishSalesDemoAsync()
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
        using (var importResponse = await SendAsync(
                   HttpMethod.Post,
                   "/api/v1/management/packages/import",
                   body,
                   AdminApiKey))
        {
            Assert.Equal(201, (int)importResponse.StatusCode);
        }

        foreach (var entity in new[] { "customer", "product", "sales_order", "sales_order_item" })
        {
            await PublishDefinitionAsync("entity", entity);
        }

        foreach (var relationship in new[] { "customer_orders", "order_items", "item_product" })
        {
            await PublishDefinitionAsync("relationship", relationship);
        }
    }

    private async Task PublishDefinitionAsync(string definitionType, string definitionId)
    {
        using var response = await SendAsync(
            HttpMethod.Post,
            $"/api/v1/management/definitions/{SalesDemoApplication}/{definitionType}/{Uri.EscapeDataString(definitionId)}/publish",
            apiKey: AdminApiKey);
        Assert.Equal(200, (int)response.StatusCode);
    }

    private async Task SetSalesOrderFieldPolicyAsync(
        string roleCode,
        string fieldId,
        FieldPermissionLevel level,
        IReadOnlyList<string> usages)
    {
        var policy = Assert.Single(await Database.Policies.ListPoliciesAsync(
            ApplicationId,
            "sales_order",
            [roleCode]));
        var fieldPolicies = policy.FieldPolicies.ToDictionary(
            pair => pair.Key,
            pair => pair.Value,
            StringComparer.Ordinal);
        fieldPolicies[fieldId] = new FieldPolicyRule(level, Usages: usages);
        await Database.Policies.SavePolicyAsync(policy with { FieldPolicies = fieldPolicies });
    }

    private async Task SeedAuthorizationAsync()
    {
        var applicationId = await Database.GetApplicationDbIdAsync(SalesDemoApplication)
            ?? throw new InvalidOperationException("sales_demo application was not seeded.");
        ApplicationId = applicationId;

        DepartmentId = await Database.CreateDepartmentAsync("dept_b5_sales", "B5 销售部");
        await Database.CreateRoleAsync(SalesRepRole, "销售代表");
        await Database.CreateRoleAsync(SalesManagerRole, "销售经理");
        await Database.CreateRoleAsync(ViewerRole, "只读观察者");

        RepId = await Database.CreatePrincipalAsync(
            "b5.sales.rep",
            ApiKeyHasher.ComputeSha256Hex(RepApiKey),
            isActive: true,
            departmentId: DepartmentId,
            displayName: "B5 Sales Rep");
        await Database.AssignRoleAsync(RepId, SalesRepRole);
        await Database.UpsertMembershipAsync(RepId, DepartmentId, isPrimary: true, isManager: false);

        ManagerId = await Database.CreatePrincipalAsync(
            "b5.sales.manager",
            ApiKeyHasher.ComputeSha256Hex(ManagerApiKey),
            isActive: true,
            departmentId: DepartmentId,
            displayName: "B5 Sales Manager");
        await Database.AssignRoleAsync(ManagerId, SalesManagerRole);
        await Database.UpsertMembershipAsync(ManagerId, DepartmentId, isPrimary: true, isManager: true);

        OutsiderId = await Database.CreatePrincipalAsync(
            "b5.outsider",
            ApiKeyHasher.ComputeSha256Hex(OutsiderApiKey),
            isActive: true,
            departmentId: DepartmentId,
            displayName: "B5 Outsider");
        await Database.AssignRoleAsync(OutsiderId, ViewerRole);
        await Database.UpsertMembershipAsync(OutsiderId, DepartmentId, isPrimary: true, isManager: false);

        foreach (var roleCode in new[] { SalesRepRole, SalesManagerRole })
        {
            foreach (var entityCode in new[] { "sales_order", "customer" })
            {
                var policy = new EntityAccessPolicy(
                    Id: Guid.NewGuid(),
                    ApplicationId: ApplicationId,
                    EntityCode: entityCode,
                    RoleCode: roleCode,
                    Effect: AuthorizationContractConstants.EffectPermit,
                    RecordScope: RecordScopeAst.All(),
                    FieldPolicies: new Dictionary<string, FieldPolicyRule>(StringComparer.Ordinal),
                    AllowAggregate: false,
                    Priority: 100,
                    IsActive: true);
                await Database.Policies.SavePolicyAsync(policy);
            }

            await Database.ExecuteSqlAsync($$"""
                INSERT INTO auth.resource_policy
                    (id, application_id, resource_type, resource_id, action, effect,
                     subject_type, subject_id, department_scope, department_id, status)
                VALUES
                    (gen_random_uuid(), '{{ApplicationId:D}}', 'application', 'sales_demo', 'access', 'permit',
                     'role', '{{roleCode}}', 'global', NULL, 'active')
                ON CONFLICT DO NOTHING;

                INSERT INTO auth.resource_policy_revision (application_id, revision)
                VALUES ('{{ApplicationId:D}}', 1)
                ON CONFLICT (application_id) DO UPDATE
                SET revision = auth.resource_policy_revision.revision + 1,
                    updated_at = now();
                """);
        }

        // The outsider may enter the application but must not inherit entity permissions;
        // this keeps the workflow-task and operation denial tests independent.
        await Database.ExecuteSqlAsync($$"""
            INSERT INTO auth.resource_policy
                (id, application_id, resource_type, resource_id, action, effect,
                 subject_type, subject_id, department_scope, department_id, status)
            VALUES
                (gen_random_uuid(), '{{ApplicationId:D}}', 'application', 'sales_demo', 'access', 'permit',
                 'role', '{{ViewerRole}}', 'global', NULL, 'active')
            ON CONFLICT DO NOTHING;

            INSERT INTO auth.resource_policy_revision (application_id, revision)
            VALUES ('{{ApplicationId:D}}', 1)
            ON CONFLICT (application_id) DO UPDATE
            SET revision = auth.resource_policy_revision.revision + 1,
                updated_at = now();
            """);
    }

    private async Task<Guid> CreateRecordAsync(string entityCode, string dataJson, Guid ownerPrincipalId)
    {
        var factory = _factory ?? throw new InvalidOperationException("The B5 API factory is not initialized.");
        using var scope = factory.Services.CreateScope();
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
            PrincipalId = ownerPrincipalId,
            InitiatorId = ownerPrincipalId,
            CurrentDepartmentId = DepartmentId,
            Source = "b5-integration-fixture",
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

    private Task<Guid> CreateOrderAsync(string orderNo, Guid customerId, Guid ownerPrincipalId) =>
        CreateRecordAsync(
            "sales_order",
            $$"""
            {
              "order_no": "{{orderNo}}",
              "customer_id": "{{customerId:D}}",
              "order_date": "2026-12-28",
              "business_status": "draft",
              "total_amount": { "amount": "100.00", "currency": "CNY" }
            }
            """,
            ownerPrincipalId);

    private async Task RegisterAndPublishOperationAsync(string operationId, JsonObject definition)
    {
        using (var registerResponse = await SendAsync(
                   HttpMethod.Post,
                   "/api/v1/management/operations",
                   $$"""{ "application_code": "{{SalesDemoApplication}}", "definition": {{definition.ToJsonString()}} }""",
                   AdminApiKey))
        {
            Assert.Equal(201, (int)registerResponse.StatusCode);
        }

        using var publishResponse = await SendAsync(
            HttpMethod.Post,
            $"/api/v1/management/operations/{SalesDemoApplication}/{operationId}/publish",
            apiKey: AdminApiKey);
        Assert.Equal(200, (int)publishResponse.StatusCode);
    }

    private async Task RegisterAndPublishBepAsync(string bepId, string definitionJson)
    {
        using (var registerResponse = await SendAsync(
                   HttpMethod.Post,
                   "/api/v1/management/beps",
                   $$"""{ "application_code": "{{SalesDemoApplication}}", "definition": {{definitionJson}} }""",
                   AdminApiKey))
        {
            Assert.Equal(201, (int)registerResponse.StatusCode);
        }

        using var publishResponse = await SendAsync(
            HttpMethod.Post,
            $"/api/v1/management/beps/{SalesDemoApplication}/{bepId}/publish",
            apiKey: AdminApiKey);
        Assert.Equal(200, (int)publishResponse.StatusCode);
    }

    private async Task RegisterAndPublishWorkflowAsync(string workflowId, string definitionJson)
    {
        using (var registerResponse = await SendAsync(
                   HttpMethod.Post,
                   "/api/v1/management/workflows",
                   $$"""{ "application_code": "{{SalesDemoApplication}}", "definition": {{definitionJson}} }""",
                   AdminApiKey))
        {
            Assert.Equal(201, (int)registerResponse.StatusCode);
        }

        using var publishResponse = await SendAsync(
            HttpMethod.Post,
            $"/api/v1/management/workflows/{SalesDemoApplication}/{workflowId}/publish",
            apiKey: AdminApiKey);
        Assert.Equal(200, (int)publishResponse.StatusCode);
    }

    private Task<HttpResponseMessage> ExecuteOperationAsync(
        string operationId,
        string bodyJson,
        string apiKey) =>
        SendAsync(
            HttpMethod.Post,
            $"/api/v1/runtime/applications/{SalesDemoApplication}/operations/{operationId}/execute",
            bodyJson,
            apiKey);

    private Task<HttpResponseMessage> ExecuteBepAsync(string bepId, string bodyJson, string apiKey) =>
        SendAsync(
            HttpMethod.Post,
            $"/api/v1/runtime/applications/{SalesDemoApplication}/beps/{bepId}/execute",
            bodyJson,
            apiKey);

    private Task<HttpResponseMessage> StartWorkflowAsync(Guid targetRecordId, string apiKey) =>
        SendAsync(
            HttpMethod.Post,
            $"/api/v1/runtime/applications/{SalesDemoApplication}/workflows/{WorkflowId}/start",
            $$"""
            {
              "version": 1,
              "business_key": "SO-B5-002",
              "target_entity_id": "sales_order",
              "target_record_id": "{{targetRecordId:D}}",
              "input": { "note": "please approve" },
              "context": { "requested_by": "sales_rep" }
            }
            """,
            apiKey);

    private Task<HttpResponseMessage> SendAsync(
        HttpMethod method,
        string path,
        string? json = null,
        string? apiKey = null)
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

        return _client.SendAsync(request);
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
        var body = await ReadJsonAsync(response);
        Assert.Equal(expectedStatusCode, (int)response.StatusCode);
        Assert.Equal(expectedCode, body.GetProperty("code").GetString());
        Assert.False(string.IsNullOrWhiteSpace(body.GetProperty("message").GetString()));
        Assert.False(string.IsNullOrWhiteSpace(body.GetProperty("correlation_id").GetString()));
        Assert.False(body.TryGetProperty("stackTrace", out _));
        return body;
    }

    private static JsonElement GetPropertyIgnoreCase(JsonElement element, string name)
    {
        if (element.TryGetProperty(name, out var exact))
        {
            return exact;
        }

        foreach (var property in element.EnumerateObject())
        {
            if (string.Equals(property.Name, name, StringComparison.OrdinalIgnoreCase))
            {
                return property.Value;
            }
        }

        throw new InvalidOperationException($"Property '{name}' was not found in JSON response.");
    }

    private static string BuildExecuteBody(
        Guid targetRecordId,
        string idempotencyKey,
        int? expectedVersion,
        string inputJson = """{ "confirm": true }""")
    {
        var node = new JsonObject
        {
            ["input"] = JsonNode.Parse(inputJson),
            ["target_record_id"] = targetRecordId.ToString("D"),
            ["idempotency_key"] = idempotencyKey
        };
        if (expectedVersion is { } expected)
        {
            node["expected_version"] = expected;
        }

        return node.ToJsonString();
    }

    private static string BuildFailingBusinessActionBepDefinition(string bepId) =>
        $"""
        {
          "bep_id": "{{bepId}}",
          "version": 1,
          "name": "Business Action failure",
          "nodes": [
            {
              "node_id": "n_failure",
              "type": "compute",
              "config": {
                "assignments": [
                  {
                    "name": "result",
                    "expression": {
                      "kind": "binary",
                      "op": "div",
                      "left": { "kind": "literal", "value": 1 },
                      "right": { "kind": "literal", "value": 0 }
                    }
                  }
                ]
              }
            },
            { "node_id": "n_end", "type": "end" }
          ],
          "edges": [ { "from": "n_failure", "to": "n_end" } ]
        }
        """;

    private static string BuildSimpleBusinessActionBepDefinition(string bepId) =>
        $$"""
        {
          "bep_id": "{{bepId}}",
          "version": 1,
          "name": "Business Action idempotency",
          "nodes": [
            {
              "node_id": "n_compute",
              "type": "compute",
              "config": {
                "assignments": [
                  { "name": "result", "expression": { "kind": "literal", "value": 7 } }
                ]
              }
            },
            { "node_id": "n_end", "type": "end" }
          ],
          "edges": [ { "from": "n_compute", "to": "n_end" } ]
        }
        """;

    private static JsonObject BuildBusinessActionOperationDefinition(string operationId, string bepId) =>
        new()
        {
            ["operation_id"] = operationId,
            ["operation_kind"] = "business_action",
            ["schema_version"] = "1.0.0",
            ["capabilities"] = new JsonArray("business_action"),
            ["version"] = 1,
            ["name"] = "启动业务动作 BEP",
            ["description"] = "通过 Operation 接受并异步执行固定版本 BEP",
            ["target"] = new JsonObject { ["entity_id"] = "sales_order" },
            ["input_schema"] = new JsonObject
            {
                ["type"] = "object",
                ["additionalProperties"] = false,
                ["properties"] = new JsonObject
                {
                    ["business_key"] = new JsonObject { ["type"] = "string" },
                    ["requested_by"] = new JsonObject { ["type"] = "string" }
                }
            },
            ["output_schema"] = new JsonObject { ["type"] = "object" },
            ["preconditions"] = new JsonArray(),
            ["authorization"] = new JsonObject { ["action"] = "sales_order.submit" },
            ["business_action"] = new JsonObject
            {
                ["action_binding"] = new JsonObject
                {
                    ["type"] = "bep",
                    ["bep_id"] = bepId,
                    ["bep_version"] = 1
                },
                ["failure_policy"] = "fail"
            },
            ["invariants"] = new JsonArray(),
            ["rules"] = new JsonArray(),
            ["state_transitions"] = new JsonArray(),
            ["transaction_policy"] = new JsonObject { ["mode"] = "single_transaction" },
            ["concurrency_policy"] = new JsonObject { ["mode"] = "none" },
            ["idempotency_policy"] = new JsonObject { ["required"] = true, ["retention_seconds"] = 86400 },
            ["effects"] = new JsonArray(),
            ["domain_events"] = new JsonArray(),
            ["audit_policy"] = new JsonObject { ["strong"] = true, ["sensitive_fields"] = new JsonArray() },
            ["failure_policy"] = new JsonObject
            {
                ["business_rejection"] = "Rejected",
                ["technical_failure"] = "Failed",
                ["outcome_unknown"] = "OutcomeUnknown",
                ["retry_on_unknown"] = false
            },
            ["compensation_policy"] = new JsonObject { ["mode"] = "none" }
        };

    private static JsonObject BuildSequenceBusinessActionOperationDefinition(
        string operationId,
        JsonArray? steps = null,
        string failurePolicy = "fail") =>
        new()
        {
            ["operation_id"] = operationId,
            ["operation_kind"] = "business_action",
            ["schema_version"] = "1.0.0",
            ["capabilities"] = new JsonArray("business_action"),
            ["version"] = 1,
            ["name"] = "通过序列提交销售订单",
            ["description"] = "以 Operation Sequence 调用已发布的提交订单 Operation",
            ["target"] = new JsonObject { ["entity_id"] = "sales_order" },
            ["input_schema"] = new JsonObject
            {
                ["type"] = "object",
                ["additionalProperties"] = false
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
            ["preconditions"] = new JsonArray(),
            ["authorization"] = new JsonObject { ["action"] = "sales_order.submit" },
            ["business_action"] = new JsonObject
            {
                ["action_binding"] = new JsonObject
                {
                    ["type"] = "operation_sequence",
                    ["steps"] = steps ?? new JsonArray
                    {
                        new JsonObject
                        {
                            ["step_id"] = "submit",
                            ["operation_id"] = SubmitOperationId,
                            ["version"] = 1,
                            ["input_mapping"] = new JsonArray
                            {
                                new JsonObject
                                {
                                    ["target_pointer"] = "/confirm",
                                    ["source"] = new JsonObject { ["kind"] = "literal", ["value"] = true }
                                }
                            },
                            ["expected_version_mapping"] = new JsonObject { ["kind"] = "literal", ["value"] = 1 },
                            ["output_projection"] = new JsonArray
                            {
                                new JsonObject { ["output_key"] = "record_id", ["source_pointer"] = "/record_id" },
                                new JsonObject { ["output_key"] = "version", ["source_pointer"] = "/version" },
                                new JsonObject { ["output_key"] = "data", ["source_pointer"] = "/data" }
                            }
                        }
                    }
                },
                ["failure_policy"] = failurePolicy
            },
            ["invariants"] = new JsonArray(),
            ["rules"] = new JsonArray(),
            ["state_transitions"] = new JsonArray(),
            ["transaction_policy"] = new JsonObject { ["mode"] = "single_transaction" },
            ["concurrency_policy"] = new JsonObject { ["mode"] = "none" },
            ["idempotency_policy"] = new JsonObject { ["required"] = true, ["retention_seconds"] = 86400 },
            ["effects"] = new JsonArray(),
            ["domain_events"] = new JsonArray(),
            ["audit_policy"] = new JsonObject { ["strong"] = true, ["sensitive_fields"] = new JsonArray() },
            ["failure_policy"] = new JsonObject
            {
                ["business_rejection"] = "Rejected",
                ["technical_failure"] = "Failed",
                ["outcome_unknown"] = "OutcomeUnknown",
                ["retry_on_unknown"] = false
            },
            ["compensation_policy"] = new JsonObject
            {
                ["mode"] = string.Equals(failurePolicy, "compensate", StringComparison.Ordinal)
                    ? "manual_recovery"
                    : "none"
            }
        };

    private static JsonObject BuildSequenceStep(
        string stepId,
        string operationId,
        int operationVersion,
        int expectedVersion,
        string compensationOperationId,
        int compensationExpectedVersion) =>
        new()
        {
            ["step_id"] = stepId,
            ["operation_id"] = operationId,
            ["version"] = operationVersion,
            ["input_mapping"] = new JsonArray
            {
                new JsonObject
                {
                    ["target_pointer"] = "/confirm",
                    ["source"] = new JsonObject { ["kind"] = "literal", ["value"] = true }
                }
            },
            ["expected_version_mapping"] = new JsonObject { ["kind"] = "literal", ["value"] = expectedVersion },
            ["output_projection"] = new JsonArray
            {
                new JsonObject { ["output_key"] = "record_id", ["source_pointer"] = "/record_id" },
                new JsonObject { ["output_key"] = "version", ["source_pointer"] = "/version" },
                new JsonObject { ["output_key"] = "data", ["source_pointer"] = "/data" }
            },
            ["compensation"] = new JsonObject
            {
                ["operation_id"] = compensationOperationId,
                ["version"] = 1,
                ["input_mapping"] = new JsonArray
                {
                    new JsonObject
                    {
                        ["target_pointer"] = "/confirm",
                        ["source"] = new JsonObject { ["kind"] = "literal", ["value"] = true }
                    }
                },
                ["expected_version_mapping"] = new JsonObject { ["kind"] = "literal", ["value"] = compensationExpectedVersion }
            }
        };

    private static JsonObject BuildFailingRestoreSalesOrderDefinition(string operationId)
    {
        var definition = BuildRestoreSalesOrderDefinition(operationId);
        definition["state_transitions"]![0]!["from"] = "cancelled";
        return definition;
    }

    private static JsonObject BuildRestoreSalesOrderDefinition(string operationId)
    {
        var definition = BuildSubmitSalesOrderDefinition();
        definition["operation_id"] = operationId;
        definition["name"] = "恢复销售订单草稿状态";
        definition["description"] = "Sequence compensation: restore the order to draft.";
        definition["state_transitions"]![0]!["from"] = "submitted";
        definition["state_transitions"]![0]!["to"] = "draft";
        definition["effects"]![0]!["value"]!["value"] = "draft";
        definition["invariants"]![0]!["expression"]!["right"]!["value"] = "draft";
        definition["domain_events"]![0]!["event_type"] = "sales_order.restored_to_draft";
        return definition;
    }

    private static JsonObject BuildWorkflowStartOperationDefinition(string operationId, bool requireAllow = false) =>
        new()
        {
            ["operation_id"] = operationId,
            ["operation_kind"] = "workflow_start",
            ["schema_version"] = "1.0.0",
            ["capabilities"] = new JsonArray("workflow_actions"),
            ["version"] = 1,
            ["name"] = "启动销售订单审批",
            ["description"] = "通过 Operation 受理并异步启动固定版本审批流程",
            ["target"] = new JsonObject { ["entity_id"] = "sales_order" },
            ["input_schema"] = new JsonObject
            {
                ["type"] = "object",
                ["additionalProperties"] = false,
                ["properties"] = new JsonObject
                {
                    ["business_key"] = new JsonObject { ["type"] = "string" },
                    ["note"] = new JsonObject { ["type"] = "string" },
                    ["allow"] = new JsonObject { ["type"] = "boolean" }
                }
            },
            ["output_schema"] = new JsonObject { ["type"] = "object" },
            ["preconditions"] = requireAllow
                ? new JsonArray
                {
                    new JsonObject
                    {
                        ["precondition_id"] = "allow_workflow_start",
                        ["expression"] = new JsonObject
                        {
                            ["kind"] = "binary",
                            ["op"] = "eq",
                            ["left"] = new JsonObject { ["kind"] = "input_ref", ["path"] = "allow" },
                            ["right"] = new JsonObject { ["kind"] = "literal", ["value"] = true }
                        },
                        ["message"] = "Workflow start was not allowed by the test rule."
                    }
                }
                : new JsonArray(),
            ["authorization"] = new JsonObject { ["action"] = "sales_order.submit" },
            ["workflow_binding"] = new JsonObject
            {
                ["workflow_id"] = WorkflowId,
                ["workflow_version"] = 1
            },
            ["invariants"] = new JsonArray(),
            ["rules"] = new JsonArray(),
            ["state_transitions"] = new JsonArray(),
            ["transaction_policy"] = new JsonObject { ["mode"] = "single_transaction" },
            ["concurrency_policy"] = new JsonObject { ["mode"] = "none" },
            ["idempotency_policy"] = new JsonObject { ["required"] = true, ["retention_seconds"] = 86400 },
            ["effects"] = new JsonArray(),
            ["domain_events"] = new JsonArray(),
            ["audit_policy"] = new JsonObject { ["strong"] = true, ["sensitive_fields"] = new JsonArray() },
            ["failure_policy"] = new JsonObject
            {
                ["business_rejection"] = "Rejected",
                ["technical_failure"] = "Failed",
                ["outcome_unknown"] = "OutcomeUnknown",
                ["retry_on_unknown"] = false
            },
            ["compensation_policy"] = new JsonObject { ["mode"] = "none" }
        };

    private static JsonObject BuildWorkflowTaskActionOperationDefinition(string operationId, string action) =>
        new()
        {
            ["operation_id"] = operationId,
            ["operation_kind"] = "workflow_task_action",
            ["schema_version"] = "1.0.0",
            ["capabilities"] = new JsonArray("workflow_actions"),
            ["version"] = 1,
            ["name"] = "销售订单审批任务动作",
            ["description"] = "通过 Operation 受理审批任务动作",
            ["target"] = new JsonObject { ["entity_id"] = "sales_order" },
            ["input_schema"] = new JsonObject
            {
                ["type"] = "object",
                ["additionalProperties"] = false,
                ["required"] = new JsonArray("task_id", "expected_version"),
                ["properties"] = new JsonObject
                {
                    ["task_id"] = new JsonObject { ["type"] = "string", ["minLength"] = 1 },
                    ["expected_version"] = new JsonObject { ["type"] = "integer", ["minimum"] = 1 },
                    ["input"] = new JsonObject { ["type"] = "object" },
                    ["reason"] = new JsonObject { ["type"] = "string" },
                    ["to_principal_id"] = new JsonObject { ["type"] = "string" }
                }
            },
            ["output_schema"] = new JsonObject { ["type"] = "object" },
            ["preconditions"] = new JsonArray(),
            ["authorization"] = new JsonObject { ["action"] = "sales_order.approve" },
            ["workflow_binding"] = new JsonObject
            {
                ["workflow_id"] = WorkflowId,
                ["workflow_version"] = 1,
                ["action"] = action
            },
            ["invariants"] = new JsonArray(),
            ["rules"] = new JsonArray(),
            ["state_transitions"] = new JsonArray(),
            ["transaction_policy"] = new JsonObject { ["mode"] = "single_transaction" },
            ["concurrency_policy"] = new JsonObject { ["mode"] = "none" },
            ["idempotency_policy"] = new JsonObject { ["required"] = true, ["retention_seconds"] = 86400 },
            ["effects"] = new JsonArray(),
            ["domain_events"] = new JsonArray(),
            ["audit_policy"] = new JsonObject { ["strong"] = true, ["sensitive_fields"] = new JsonArray() },
            ["failure_policy"] = new JsonObject
            {
                ["business_rejection"] = "Rejected",
                ["technical_failure"] = "Failed",
                ["outcome_unknown"] = "OutcomeUnknown",
                ["retry_on_unknown"] = false
            },
            ["compensation_policy"] = new JsonObject { ["mode"] = "none" }
        };

    private static JsonObject BuildSubmitSalesOrderDefinition() =>
        new()
        {
            ["operation_id"] = SubmitOperationId,
            ["version"] = 1,
            ["name"] = "提交销售订单",
            ["description"] = "将草稿销售订单提交审批",
            ["target"] = new JsonObject
            {
                ["entity_id"] = "sales_order"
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

    private static JsonObject BuildApproveSalesOrderDefinition() =>
        new()
        {
            ["operation_id"] = ApproveOperationId,
            ["version"] = 1,
            ["name"] = "批准销售订单",
            ["description"] = "将已提交销售订单标记为已批准",
            ["target"] = new JsonObject
            {
                ["entity_id"] = "sales_order"
            },
            ["input_schema"] = new JsonObject
            {
                ["type"] = "object",
                ["additionalProperties"] = false,
                ["properties"] = new JsonObject
                {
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
            ["preconditions"] = new JsonArray(),
            ["authorization"] = new JsonObject
            {
                ["action"] = "sales_order.approve"
            },
            ["invariants"] = new JsonArray
            {
                new JsonObject
                {
                    ["invariant_id"] = "status_becomes_approved",
                    ["expression"] = new JsonObject
                    {
                        ["kind"] = "binary",
                        ["op"] = "eq",
                        ["left"] = new JsonObject { ["kind"] = "field_ref", ["field"] = "business_status" },
                        ["right"] = new JsonObject { ["kind"] = "literal", ["value"] = "approved" }
                    },
                    ["message"] = "订单状态必须为 approved"
                }
            },
            ["rules"] = new JsonArray(),
            ["state_transitions"] = new JsonArray
            {
                new JsonObject
                {
                    ["field_id"] = "business_status",
                    ["from"] = "submitted",
                    ["to"] = "approved"
                }
            },
            ["transaction_policy"] = new JsonObject { ["mode"] = "single_transaction" },
            ["concurrency_policy"] = new JsonObject { ["mode"] = "none" },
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
                    ["value"] = new JsonObject { ["kind"] = "literal", ["value"] = "approved" }
                }
            },
            ["domain_events"] = new JsonArray
            {
                new JsonObject
                {
                    ["event_type"] = "sales_order.approved",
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

    private static string BuildSalesOrderBepDefinition() =>
        """
        {
          "bep_id": "bep_sales_order_submit",
          "version": 1,
          "name": "销售订单提交执行计划",
          "description": "读取订单、决策校验、并行检查、提交订单并结束。",
          "nodes": [
            {
              "node_id": "n_read_order",
              "type": "read",
              "name": "读取销售订单",
              "outputs": [ { "name": "order", "type": "object" } ],
              "config": {
                "entity_id": "sales_order",
                "record_id": { "kind": "context_ref", "name": "target_record_id" }
              }
            },
            {
              "node_id": "n_prepare",
              "type": "compute",
              "name": "准备提交标志",
              "config": {
                "assignments": [
                  { "name": "ready", "expression": { "kind": "literal", "value": true } }
                ]
              }
            },
            {
              "node_id": "n_decision",
              "type": "decision",
              "name": "校验是否可提交",
              "config": { "condition": { "kind": "field_ref", "field": "ready" } }
            },
            {
              "node_id": "n_split",
              "type": "parallel",
              "name": "并行检查"
            },
            {
              "node_id": "n_check_amount",
              "type": "compute",
              "name": "金额检查",
              "config": {
                "assignments": [
                  { "name": "amount_ok", "expression": { "kind": "literal", "value": true } }
                ]
              }
            },
            {
              "node_id": "n_check_customer",
              "type": "compute",
              "name": "客户检查",
              "config": {
                "assignments": [
                  { "name": "customer_ok", "expression": { "kind": "literal", "value": true } }
                ]
              }
            },
            {
              "node_id": "n_join",
              "type": "join",
              "name": "汇总检查结果",
              "join_policy": "all"
            },
            {
              "node_id": "n_submit_order",
              "type": "operation",
              "name": "提交订单",
              "config": {
                "operation_id": "submit_sales_order",
                "operation_version": 1,
                "input_mapping": { "confirm": { "kind": "literal", "value": true } }
              }
            },
            {
              "node_id": "n_end",
              "type": "end",
              "name": "结束"
            }
          ],
          "edges": [
            { "from": "n_read_order", "to": "n_prepare" },
            { "from": "n_prepare", "to": "n_decision" },
            {
              "from": "n_decision",
              "to": "n_split",
              "when": { "kind": "literal", "value": true }
            },
            { "from": "n_split", "to": "n_check_amount" },
            { "from": "n_split", "to": "n_check_customer" },
            { "from": "n_check_amount", "to": "n_join" },
            { "from": "n_check_customer", "to": "n_join" },
            { "from": "n_join", "to": "n_submit_order" },
            { "from": "n_submit_order", "to": "n_end" }
          ],
          "output_mapping": {
            "business_status": { "kind": "field_ref", "field": "business_status" }
          }
        }
        """;

    private static string BuildEntityFieldTaskWorkflow(string fieldId)
    {
        var document = JsonNode.Parse(BuildStandaloneTaskWorkflow())!.AsObject();
        var bindings = (JsonArray)document["steps"]![0]!["task"]!["input_property_bindings"]!;
        bindings[0] = new JsonObject
        {
            ["property_name"] = "decision",
            ["kind"] = "entity_field",
            ["entity_id"] = "sales_order",
            ["field_id"] = fieldId,
            ["entity_definition_version"] = 1,
            ["usage"] = "write"
        };
        return document.ToJsonString();
    }

    private static string BuildStandaloneTaskWorkflow() =>
        $$"""
        {
          "workflow_id": "{{WorkflowId}}",
          "version": 1,
          "name": "独立任务完成流程",
          "description": "通过 Operation Task Action 完成任务并结束流程。",
          "steps": [
            {
              "step_id": "manager_approval",
              "type": "human_task",
              "name": "经理审批",
              "task": {
                "title": "销售订单审批",
                "description": "请填写审批结果。",
                "candidate_roles": [ "sales_manager" ],
                "candidate_departments": [],
                "due_seconds": 3600,
                "priority": 100,
                "input_schema": {
                  "type": "object",
                  "additionalProperties": false,
                  "required": [ "decision" ],
                  "properties": {
                    "decision": { "type": "string", "enum": [ "approved", "rejected" ] },
                    "comment": { "type": "string" }
                  }
                },
                "input_property_bindings": [
                  { "property_name": "decision", "kind": "workflow_only" },
                  { "property_name": "comment", "kind": "workflow_only" }
                ]
              },
              "transitions": [ { "to": "done" } ]
            },
            {
              "step_id": "done",
              "type": "end",
              "name": "结束",
              "transitions": []
            }
          ]
        }
        """;

    private static string BuildSalesOrderApprovalWorkflow() =>
        """
        {
          "workflow_id": "sales_order_approval",
          "version": 1,
          "name": "销售订单审批流程",
          "description": "销售经理审批通过后执行批准订单操作。",
          "steps": [
            {
              "step_id": "manager_approval",
              "type": "human_task",
              "name": "经理审批",
              "task": {
                "title": "销售订单审批",
                "description": "请确认订单金额与客户信息。",
                "candidate_roles": [ "sales_manager" ],
                "candidate_departments": [],
                "due_seconds": 3600,
                "priority": 100,
                "input_schema": {
                  "type": "object",
                  "additionalProperties": false,
                  "required": [ "decision" ],
                  "properties": {
                    "decision": { "type": "string", "enum": [ "approved", "rejected" ] },
                    "comment": { "type": "string" }
                  }
                },
                "input_property_bindings": [
                  { "property_name": "decision", "kind": "workflow_only" },
                  { "property_name": "comment", "kind": "workflow_only" }
                ]
              },
              "transitions": [
                { "to": "approve_order" }
              ]
            },
            {
              "step_id": "approve_order",
              "type": "operation",
              "name": "批准订单",
              "operation_id": "approve_sales_order",
              "operation_version": 1,
              "transitions": [
                { "to": "done" }
              ]
            },
            {
              "step_id": "done",
              "type": "end",
              "name": "结束",
              "transitions": []
            }
          ]
        }
        """;

    private async Task AssertBusinessRecordStateAsync(Guid recordId, long expectedVersion, string expectedStatus)
    {
        var record = await Database.GetRecordStateAsync(recordId);
        Assert.NotNull(record);
        Assert.Equal(expectedVersion, record!.Version);
        var data = ParseJson(record.DataJson);
        Assert.Equal(expectedStatus, data.GetProperty("business_status").GetString());
    }

    private async Task AssertExecutionAuditAndOutboxAsync(
        Guid executionId,
        string? expectedEventType,
        bool expectOutbox,
        Guid? expectedAuditId = null,
        string expectedResult = "Succeeded")
    {
        var audits = await Database.ListAuditsAsync();
        var audit = Assert.Single(audits, row => row.ExecutionId == executionId);
        Assert.Equal(expectedResult, audit.Result);
        if (expectedAuditId is { } auditId)
        {
            Assert.Equal(auditId, audit.Id);
        }

        var outbox = (await Database.ListOutboxAsync()).Where(row => row.ExecutionId == executionId).ToList();
        if (!expectOutbox)
        {
            Assert.Empty(outbox);
            return;
        }

        var emitted = Assert.Single(outbox);
        Assert.Equal(expectedEventType, emitted.EventType);
        Assert.Equal("sales_order", emitted.AggregateType);
    }

    private async Task<BepInstanceRow?> GetBepInstanceRowAsync(Guid instanceId)
    {
        await using var connection = await Database.OpenConnectionAsync();
        await using var command = new NpgsqlCommand(
            """
            SELECT id, status, bep_id, bep_version, principal_id, error_code, correlation_id
            FROM operation.bep_instance
            WHERE id = @id
            """,
            connection);
        command.Parameters.AddWithValue("id", instanceId);
        await using var reader = await command.ExecuteReaderAsync();
        if (!await reader.ReadAsync())
        {
            return null;
        }

        return new BepInstanceRow(
            reader.GetGuid(0),
            reader.GetString(1),
            reader.GetString(2),
            reader.GetInt32(3),
            reader.GetGuid(4),
            reader.IsDBNull(5) ? null : reader.GetString(5),
            reader.GetString(6));
    }

    private async Task<IReadOnlyList<BepNodeRow>> ListBepNodeRowsAsync(Guid instanceId)
    {
        var rows = new List<BepNodeRow>();
        await using var connection = await Database.OpenConnectionAsync();
        await using var command = new NpgsqlCommand(
            """
            SELECT node_id, node_type, status, attempt, started_at, completed_at
            FROM operation.bep_node_execution
            WHERE instance_id = @instance_id
            ORDER BY node_id ASC
            """,
            connection);
        command.Parameters.AddWithValue("instance_id", instanceId);
        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            rows.Add(new BepNodeRow(
                reader.GetString(0),
                reader.GetString(1),
                reader.GetString(2),
                reader.GetInt32(3),
                reader.IsDBNull(4) ? null : reader.GetFieldValue<DateTimeOffset>(4),
                reader.IsDBNull(5) ? null : reader.GetFieldValue<DateTimeOffset>(5)));
        }

        return rows;
    }

    private async Task<WorkflowInstanceRow?> GetWorkflowInstanceRowAsync(Guid instanceId)
    {
        await using var connection = await Database.OpenConnectionAsync();
        await using var command = new NpgsqlCommand(
            """
            SELECT id, status, workflow_id, workflow_version, current_step_id, principal_id,
                   target_record_id, context::text
            FROM workflow.instance
            WHERE id = @id
            """,
            connection);
        command.Parameters.AddWithValue("id", instanceId);
        await using var reader = await command.ExecuteReaderAsync();
        if (!await reader.ReadAsync())
        {
            return null;
        }

        return new WorkflowInstanceRow(
            reader.GetGuid(0),
            reader.GetString(1),
            reader.GetString(2),
            reader.GetInt32(3),
            reader.IsDBNull(4) ? null : reader.GetString(4),
            reader.GetGuid(5),
            reader.IsDBNull(6) ? null : reader.GetGuid(6),
            reader.GetString(7));
    }

    private async Task<HumanTaskRow?> GetHumanTaskRowAsync(Guid taskId)
    {
        await using var connection = await Database.OpenConnectionAsync();
        await using var command = new NpgsqlCommand(
            """
            SELECT id, step_id, status, candidate_roles::text, claimed_by, completed_by,
                   due_at, result::text
            FROM workflow.human_task
            WHERE id = @id
            """,
            connection);
        command.Parameters.AddWithValue("id", taskId);
        await using var reader = await command.ExecuteReaderAsync();
        if (!await reader.ReadAsync())
        {
            return null;
        }

        return new HumanTaskRow(
            reader.GetGuid(0),
            reader.GetString(1),
            reader.GetString(2),
            reader.GetString(3),
            reader.IsDBNull(4) ? null : reader.GetGuid(4),
            reader.IsDBNull(5) ? null : reader.GetGuid(5),
            reader.IsDBNull(6) ? null : reader.GetFieldValue<DateTimeOffset>(6),
            reader.IsDBNull(7) ? null : reader.GetString(7));
    }

    private Task<OperationExecutionDetail?> GetExecutionByKeyAsync(string idempotencyKey) =>
        QuerySingleExecutionAsync(
            """
            SELECT id, operation_id, operation_version, status, idempotency_key, principal_id,
                   target_record_id, correlation_id, result_code
            FROM operation.execution
            WHERE idempotency_key = @key
            ORDER BY started_at DESC, id ASC
            LIMIT 1
            """,
            ("key", idempotencyKey));

    private Task<OperationExecutionDetail?> GetExecutionByIdAsync(Guid executionId) =>
        QuerySingleExecutionAsync(
            """
            SELECT id, operation_id, operation_version, status, idempotency_key, principal_id,
                   target_record_id, correlation_id, result_code
            FROM operation.execution
            WHERE id = @id
            """,
            ("id", executionId));

    private async Task<OperationExecutionDetail?> QuerySingleExecutionAsync(
        string sql,
        (string Name, object? Value) parameter)
    {
        await using var connection = await Database.OpenConnectionAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        command.Parameters.AddWithValue(parameter.Name, parameter.Value ?? DBNull.Value);
        await using var reader = await command.ExecuteReaderAsync();
        if (!await reader.ReadAsync())
        {
            return null;
        }

        return new OperationExecutionDetail(
            reader.GetGuid(0),
            reader.GetString(1),
            reader.GetInt32(2),
            reader.GetString(3),
            reader.IsDBNull(4) ? null : reader.GetString(4),
            reader.GetGuid(5),
            reader.IsDBNull(6) ? null : reader.GetGuid(6),
            reader.GetString(7),
            reader.IsDBNull(8) ? null : reader.GetString(8));
    }

    private static JsonElement ParseJson(string json)
    {
        using var document = JsonDocument.Parse(json);
        return document.RootElement.Clone();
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

    private sealed record BepInstanceRow(
        Guid Id,
        string Status,
        string BepId,
        int BepVersion,
        Guid PrincipalId,
        string? ErrorCode,
        string CorrelationId);

    private sealed record BepNodeRow(
        string NodeId,
        string NodeType,
        string Status,
        int Attempt,
        DateTimeOffset? StartedAt,
        DateTimeOffset? CompletedAt);

    private sealed record WorkflowInstanceRow(
        Guid Id,
        string Status,
        string WorkflowId,
        int WorkflowVersion,
        string? CurrentStepId,
        Guid PrincipalId,
        Guid? TargetRecordId,
        string ContextJson);

    private sealed record HumanTaskRow(
        Guid Id,
        string StepId,
        string Status,
        string CandidateRolesJson,
        Guid? ClaimedBy,
        Guid? CompletedBy,
        DateTimeOffset? DueAt,
        string? ResultJson);

    private sealed record OperationExecutionDetail(
        Guid Id,
        string OperationId,
        int OperationVersion,
        string Status,
        string? IdempotencyKey,
        Guid PrincipalId,
        Guid? TargetRecordId,
        string CorrelationId,
        string? ResultCode);
}
