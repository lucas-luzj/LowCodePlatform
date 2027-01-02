using System.Text.Json;
using System.Text.Json.Nodes;
using LowCodePlatform.Authorization.Contracts;
using LowCodePlatform.Workflow.Application.Abstractions;
using LowCodePlatform.Workflow.Contracts;
using LowCodePlatform.Workflow.IntegrationTests.Support;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace LowCodePlatform.Workflow.IntegrationTests.Acceptance;

public sealed class B4AcceptanceTests : WorkflowIntegrationTestBase
{
    private static WorkflowDefinitionDocument BuildDoc(
        string workflowId,
        int version,
        params WorkflowStep[] steps) => new()
    {
        WorkflowId = workflowId,
        Version = version,
        Name = $"Workflow {workflowId} v{version}",
        Steps = steps
    };

    private static WorkflowStep EndStep(string stepId) => new()
    {
        StepId = stepId,
        Type = WorkflowContractConstants.StepTypeEnd,
        Transitions = []
    };

    private static WorkflowStep OperationStep(
        string stepId,
        string operationId,
        int? operationVersion = 1,
        string? compensationOperationId = null,
        params WorkflowTransition[] transitions) => new()
    {
        StepId = stepId,
        Type = WorkflowContractConstants.StepTypeOperation,
        OperationId = operationId,
        OperationVersion = operationVersion,
        CompensationOperationId = compensationOperationId,
        Transitions = transitions
    };

    private static WorkflowStep HumanTaskStep(
        string stepId,
        string title,
        IReadOnlyList<string>? candidateRoles = null,
        IReadOnlyList<string>? candidateDepartments = null,
        int? dueSeconds = null,
        JsonElement? inputSchema = null,
        params WorkflowTransition[] transitions) => new()
    {
        StepId = stepId,
        Type = WorkflowContractConstants.StepTypeHumanTask,
        Task = new WorkflowTaskDefinition
        {
            Title = title,
            Description = "Workflow integration test task",
            CandidateRoles = candidateRoles ?? [],
            CandidateDepartments = candidateDepartments ?? [],
            DueSeconds = dueSeconds,
            Priority = 100,
            InputSchema = inputSchema,
            InputPropertyBindings = inputSchema is { ValueKind: JsonValueKind.Object } schema
                && schema.TryGetProperty("properties", out var properties)
                && properties.ValueKind == JsonValueKind.Object
                    ? properties.EnumerateObject()
                        .Select(property => new WorkflowTaskInputPropertyBinding
                        {
                            PropertyName = property.Name,
                            Kind = "workflow_only"
                        })
                        .ToArray()
                    : []
        },
        Transitions = transitions
    };

    private static WorkflowStep TimerStep(string stepId, int durationSeconds, params WorkflowTransition[] transitions) => new()
    {
        StepId = stepId,
        Type = WorkflowContractConstants.StepTypeTimer,
        Wait = new WorkflowWaitDefinition { DurationSeconds = durationSeconds },
        Transitions = transitions
    };

    private static WorkflowStep EventWaitStep(
        string stepId,
        string eventName,
        int? timeoutSeconds,
        params WorkflowTransition[] transitions) => new()
    {
        StepId = stepId,
        Type = WorkflowContractConstants.StepTypeEventWait,
        Wait = new WorkflowWaitDefinition
        {
            EventName = eventName,
            TimeoutSeconds = timeoutSeconds
        },
        Transitions = transitions
    };

    private static WorkflowTransition To(string target, JsonElement? when = null) => new()
    {
        To = target,
        When = when
    };

    private static JsonElement ContextJson(WorkflowInstance instance) =>
        instance.Context ?? throw new InvalidOperationException("Instance context is missing.");

    [PostgresFact]
    public async Task B4_01_Start_RecordsAndLocksDefinitionVersion()
    {
        var departmentId = DepartmentId.ToString("D");
        var document = BuildDoc(
            "wf_lock",
            1,
            HumanTaskStep(
                "review",
                "销售订单审批",
                [SalesManagerRole],
                [departmentId],
                dueSeconds: 3600,
                inputSchema: null,
                To("end_done")),
            EndStep("end_done"));
        await RegisterWorkflowAsync(document);

        var definitionRow = await Database.GetWorkflowDefinitionRowAsync(SalesDemoApplication, "wf_lock", 1);
        Assert.NotNull(definitionRow);
        Assert.Equal("published", definitionRow!.Status);
        Assert.StartsWith("sha256:", definitionRow.ContentHash, StringComparison.Ordinal);
        Assert.NotNull(definitionRow.PublishedAt);

        var detail = await StartWorkflowAsync("wf_lock", input: Json("""{"order_no":"SO-001"}"""));

        Assert.Equal(1, detail.Instance.WorkflowVersion);
        Assert.Equal(WorkflowContractConstants.InstanceStatusWaiting, detail.Instance.Status);
        Assert.Equal("review", detail.Instance.CurrentStepId);
        Assert.Equal(OrderId, detail.Instance.TargetRecordId);

        var task = Assert.Single(detail.HumanTasks);
        Assert.Equal(WorkflowContractConstants.TaskStatusPending, task.Status);
        Assert.Equal("销售订单审批", task.Title);
        Assert.NotNull(task.DueAt);
        Assert.NotNull(task.Input);
        Assert.Equal("SO-001", task.Input!.Value.GetProperty("order_no").GetString());

        var instanceRow = await Database.GetWorkflowInstanceRowAsync(detail.Instance.Id);
        Assert.NotNull(instanceRow);
        Assert.Equal(1, instanceRow!.WorkflowVersion);
        Assert.Equal(WorkflowContractConstants.InstanceStatusWaiting, instanceRow.Status);
        Assert.Equal("review", instanceRow.CurrentStepId);
    }

    [PostgresFact]
    public async Task B4_02_PublishNewVersion_DoesNotChangeRunningInstancePath()
    {
        await RegisterWorkflowAsync(BuildDoc(
            "wf_version_lock",
            1,
            HumanTaskStep("review", "v1 review", [SalesManagerRole], [], 3600, null, To("end_v1")),
            EndStep("end_v1")));

        var started = await StartWorkflowAsync("wf_version_lock");
        var task = Assert.Single(started.HumanTasks);
        Assert.Equal(1, started.Instance.WorkflowVersion);

        await RegisterWorkflowAsync(BuildDoc(
            "wf_version_lock",
            2,
            HumanTaskStep("review", "v2 review", [SalesManagerRole], [], 3600, null, To("end_v2")),
            EndStep("end_v2")));

        var v1Row = await Database.GetWorkflowDefinitionRowAsync(SalesDemoApplication, "wf_version_lock", 1);
        var v2Row = await Database.GetWorkflowDefinitionRowAsync(SalesDemoApplication, "wf_version_lock", 2);
        Assert.Equal("published", v1Row!.Status);
        Assert.Equal("published", v2Row!.Status);

        var manager = await GetPrincipalAsync(ManagerId);
        WorkflowInstanceDetail completed = null!;
        await WithRuntimeAsync(async runtime =>
        {
            await runtime.ClaimTaskAsync(task.Id, manager);
            completed = await runtime.CompleteTaskAsync(task.Id, manager, Json("""{"decision":"approved"}"""));
        });

        Assert.Equal(WorkflowContractConstants.InstanceStatusCompleted, completed.Instance.Status);
        Assert.Equal("end_v1", completed.Instance.CurrentStepId);
        Assert.Equal(1, completed.Instance.WorkflowVersion);
        Assert.Empty(await Database.ListOperationExecutionsAsync());
    }

    [PostgresFact]
    public async Task B4_03_UnauthorizedPrincipal_CannotClaimOrCompleteTask()
    {
        var departmentId = DepartmentId.ToString("D");
        await RegisterWorkflowAsync(BuildDoc(
            "wf_auth",
            1,
            HumanTaskStep("review", "manager review", [SalesManagerRole], [departmentId], 3600, null, To("end_done")),
            EndStep("end_done")));

        var started = await StartWorkflowAsync("wf_auth");
        var taskId = Assert.Single(started.HumanTasks).Id;
        var manager = await GetPrincipalAsync(ManagerId);
        var outsider = await GetPrincipalAsync(OutsiderId);

        await WithRuntimeAsync(async runtime =>
        {
            var claimError = await Assert.ThrowsAsync<WorkflowException>(() => runtime.ClaimTaskAsync(taskId, outsider));
            Assert.Equal(WorkflowErrorCodes.Forbidden, claimError.Code);
            Assert.Equal(403, claimError.HttpStatusCode);

            var viewError = await Assert.ThrowsAsync<WorkflowException>(() => runtime.GetTaskAsync(taskId, outsider));
            Assert.Equal(WorkflowErrorCodes.Forbidden, viewError.Code);

            Assert.Empty(await runtime.ListTasksAsync(outsider, null));
            Assert.Single(await runtime.ListTasksAsync(manager, null));

            var claimed = await runtime.ClaimTaskAsync(taskId, manager);
            Assert.Equal(WorkflowContractConstants.TaskStatusClaimed, claimed.Status);
            Assert.Equal(ManagerId, claimed.ClaimedBy);

            var completeError = await Assert.ThrowsAsync<WorkflowException>(
                () => runtime.CompleteTaskAsync(taskId, outsider, Json("""{"decision":"approved"}""")));
            Assert.Equal(WorkflowErrorCodes.Forbidden, completeError.Code);
            Assert.Equal(403, completeError.HttpStatusCode);
        });

        var row = await Database.GetWorkflowTaskRowAsync(taskId);
        Assert.Equal(WorkflowContractConstants.TaskStatusClaimed, row!.Status);
        Assert.Equal(ManagerId, row.ClaimedBy);
    }

    [PostgresFact]
    public async Task B4_04_ConcurrentClaim_OnlyOneSucceeds()
    {
        await RegisterWorkflowAsync(BuildDoc(
            "wf_concurrent_claim",
            1,
            HumanTaskStep("review", "concurrent review", [SalesManagerRole], [], 3600, null, To("end_done")),
            EndStep("end_done")));

        var started = await StartWorkflowAsync("wf_concurrent_claim");
        var taskId = Assert.Single(started.HumanTasks).Id;
        var manager1 = await GetPrincipalAsync(ManagerId);
        var manager2 = await GetPrincipalAsync(Manager2Id);

        async Task<(HumanTask? Task, WorkflowException? Error)> TryClaimAsync(PrincipalContext principal)
        {
            try
            {
                var task = await WithRuntimeAsync(runtime => runtime.ClaimTaskAsync(taskId, principal));
                return (task, null);
            }
            catch (WorkflowException exception)
            {
                return (null, exception);
            }
        }

        var results = await Task.WhenAll(TryClaimAsync(manager1), TryClaimAsync(manager2));

        var winner = Assert.Single(results, result => result.Task is not null);
        var loser = Assert.Single(results, result => result.Error is not null);
        Assert.Equal(409, loser.Error!.HttpStatusCode);
        Assert.Contains(
            loser.Error.Code,
            new[] { WorkflowErrorCodes.ConcurrencyConflict, WorkflowErrorCodes.TaskNotClaimable });

        var row = await Database.GetWorkflowTaskRowAsync(taskId);
        Assert.Equal(WorkflowContractConstants.TaskStatusClaimed, row!.Status);
        Assert.Equal(winner.Task!.ClaimedBy, row.ClaimedBy);
    }

    [PostgresFact]
    public async Task B4_05_CompleteTask_ValidatesInputSchemaAndState()
    {
        var inputSchema = Json("""
            {
              "type": "object",
              "additionalProperties": false,
              "required": ["decision"],
              "properties": { "decision": { "type": "string", "enum": ["approved", "rejected"] } }
            }
            """);
        await RegisterWorkflowAsync(BuildDoc(
            "wf_task_schema",
            1,
            HumanTaskStep(
                "review",
                "schema review",
                [SalesManagerRole],
                [],
                3600,
                inputSchema,
                To("end_approved", Json("""{"kind":"binary","op":"eq","left":{"kind":"field_ref","field":"decision"},"right":{"kind":"literal","value":"approved"}}""")),
                To("end_rejected", Json("""{"kind":"binary","op":"eq","left":{"kind":"field_ref","field":"decision"},"right":{"kind":"literal","value":"rejected"}}"""))),
            EndStep("end_approved"),
            EndStep("end_rejected")));

        var started = await StartWorkflowAsync("wf_task_schema");
        var taskId = Assert.Single(started.HumanTasks).Id;
        var manager = await GetPrincipalAsync(ManagerId);

        await WithRuntimeAsync(async runtime =>
        {
            var stateError = await Assert.ThrowsAsync<WorkflowException>(
                () => runtime.CompleteTaskAsync(taskId, manager, Json("""{"decision":"approved"}""")));
            Assert.Equal(WorkflowErrorCodes.TaskTransitionInvalid, stateError.Code);
            Assert.Equal(409, stateError.HttpStatusCode);

            await runtime.ClaimTaskAsync(taskId, manager);

            var inputError = await Assert.ThrowsAsync<WorkflowException>(
                () => runtime.CompleteTaskAsync(taskId, manager, Json("""{"decision":"maybe"}""")));
            Assert.Equal(WorkflowErrorCodes.TaskInputInvalid, inputError.Code);
            Assert.Equal(422, inputError.HttpStatusCode);

            var row = await Database.GetWorkflowTaskRowAsync(taskId);
            Assert.Equal(WorkflowContractConstants.TaskStatusClaimed, row!.Status);

            var completed = await runtime.CompleteTaskAsync(taskId, manager, Json("""{"decision":"approved"}"""));
            Assert.Equal(WorkflowContractConstants.InstanceStatusCompleted, completed.Instance.Status);
            Assert.Equal("end_approved", completed.Instance.CurrentStepId);
            var task = Assert.Single(completed.HumanTasks);
            Assert.Equal(WorkflowContractConstants.TaskStatusCompleted, task.Status);
            Assert.Equal("approved", task.Result!.Value.GetProperty("decision").GetString());
            Assert.Equal(ManagerId, task.CompletedBy);
        });
    }

    [PostgresFact]
    public async Task B4_06_CompletedTask_SameRequestIsIdempotentButCancelledTaskCannotComplete()
    {
        await RegisterWorkflowAsync(BuildDoc(
            "wf_terminal_task",
            1,
            HumanTaskStep("review", "terminal review", [SalesManagerRole], [], 3600, null, To("end_done")),
            EndStep("end_done")));

        var manager = await GetPrincipalAsync(ManagerId);
        var operatorPrincipal = await GetPrincipalAsync(OperatorId);

        var first = await StartWorkflowAsync("wf_terminal_task");
        var firstTaskId = Assert.Single(first.HumanTasks).Id;
        await WithRuntimeAsync(async runtime =>
        {
            await runtime.ClaimTaskAsync(firstTaskId, manager);
            await runtime.CompleteTaskAsync(firstTaskId, manager, Json("""{"decision":"approved"}"""));

            var again = await runtime.CompleteTaskAsync(
                firstTaskId,
                manager,
                Json("""{"decision":"approved"}"""));
            Assert.Equal(WorkflowContractConstants.InstanceStatusCompleted, again.Instance.Status);
            Assert.Equal(WorkflowContractConstants.TaskStatusCompleted, Assert.Single(again.HumanTasks).Status);

            var conflicting = await Assert.ThrowsAsync<WorkflowException>(
                () => runtime.CompleteTaskAsync(
                    firstTaskId,
                    manager,
                    Json("""{"decision":"rejected"}""")));
            Assert.Equal(WorkflowErrorCodes.TaskTransitionInvalid, conflicting.Code);
        });

        var second = await StartWorkflowAsync("wf_terminal_task");
        var secondTaskId = Assert.Single(second.HumanTasks).Id;
        await WithRuntimeAsync(async runtime =>
        {
            await runtime.ClaimTaskAsync(secondTaskId, manager);
            var cancelled = await runtime.CancelAsync(second.Instance.Id, operatorPrincipal);
            Assert.Equal(WorkflowContractConstants.InstanceStatusCancelled, cancelled.Instance.Status);
            var cancelledTask = Assert.Single(cancelled.HumanTasks);
            Assert.Equal(WorkflowContractConstants.TaskStatusCancelled, cancelledTask.Status);

            var afterCancel = await Assert.ThrowsAsync<WorkflowException>(
                () => runtime.CompleteTaskAsync(secondTaskId, manager, Json("""{"decision":"approved"}""")));
            Assert.Equal(WorkflowErrorCodes.TaskTransitionInvalid, afterCancel.Code);
            Assert.Equal(409, afterCancel.HttpStatusCode);
        });
    }

    [PostgresFact]
    public async Task B4_07_DueTaskExpiresAndTriggersTimeoutPath()
    {
        await RegisterWorkflowAsync(BuildDoc(
            "wf_due_task",
            1,
            HumanTaskStep(
                "review",
                "due review",
                [SalesManagerRole],
                [],
                1,
                null,
                To("timeout_end", Json("""{"kind":"binary","op":"eq","left":{"kind":"field_ref","field":"task_status"},"right":{"kind":"literal","value":"Expired"}}"""))),
            EndStep("timeout_end")));

        await RegisterWorkflowAsync(BuildDoc(
            "wf_due_task_fail",
            1,
            HumanTaskStep("review", "due review fail", [SalesManagerRole], [], 1, null, To("end_done")),
            EndStep("end_done")));

        var clock = new MutableTimeProvider(DateTimeOffset.UtcNow);
        var factory = CreateFactory(services => services.AddSingleton<TimeProvider>(clock));
        var operatorPrincipal = await GetPrincipalAsync(OperatorId, factory);
        var withTimeoutPath = await StartWorkflowAsync("wf_due_task", factory: factory);
        var failPath = await StartWorkflowAsync("wf_due_task_fail", factory: factory);

        clock.Advance(TimeSpan.FromSeconds(60));
        var processed = await WithRuntimeAsync(runtime => runtime.ProcessDueTimersAsync(), factory);
        Assert.True(processed >= 2);

        var timeoutRow = await Database.GetWorkflowTaskRowAsync(Assert.Single(withTimeoutPath.HumanTasks).Id);
        Assert.Equal(WorkflowContractConstants.TaskStatusExpired, timeoutRow!.Status);
        var timeoutDetail = await WithRuntimeAsync(runtime => runtime.GetInstanceAsync(withTimeoutPath.Instance.Id, operatorPrincipal), factory);
        Assert.Equal(WorkflowContractConstants.InstanceStatusCompleted, timeoutDetail.Instance.Status);
        Assert.Equal("timeout_end", timeoutDetail.Instance.CurrentStepId);

        var failRow = await Database.GetWorkflowTaskRowAsync(Assert.Single(failPath.HumanTasks).Id);
        Assert.Equal(WorkflowContractConstants.TaskStatusExpired, failRow!.Status);
        var failDetail = await WithRuntimeAsync(runtime => runtime.GetInstanceAsync(failPath.Instance.Id, operatorPrincipal), factory);
        Assert.Equal(WorkflowContractConstants.InstanceStatusFailed, failDetail.Instance.Status);
    }

    [PostgresFact]
    public async Task B4_07b_TimerAndEventWaitTimeouts_AreProcessed()
    {
        await RegisterWorkflowAsync(BuildDoc(
            "wf_timer",
            1,
            TimerStep("wait_timer", 1, To("end_done")),
            EndStep("end_done")));

        await RegisterWorkflowAsync(BuildDoc(
            "wf_event_timeout",
            1,
            EventWaitStep(
                "payment_event",
                "payment.confirmed",
                1,
                To("timeout_end", Json("""{"kind":"binary","op":"eq","left":{"kind":"field_ref","field":"wait_status"},"right":{"kind":"literal","value":"Expired"}}"""))),
            EndStep("timeout_end")));

        var clock = new MutableTimeProvider(DateTimeOffset.UtcNow);
        var factory = CreateFactory(services => services.AddSingleton<TimeProvider>(clock));
        var operatorPrincipal = await GetPrincipalAsync(OperatorId, factory);
        var timerStarted = await StartWorkflowAsync("wf_timer", factory: factory);
        var eventStarted = await StartWorkflowAsync("wf_event_timeout", factory: factory);

        clock.Advance(TimeSpan.FromSeconds(60));
        var processed = await WithRuntimeAsync(runtime => runtime.ProcessDueTimersAsync(), factory);
        Assert.True(processed >= 2);

        var timerDetail = await WithRuntimeAsync(runtime => runtime.GetInstanceAsync(timerStarted.Instance.Id, operatorPrincipal), factory);
        Assert.Equal(WorkflowContractConstants.InstanceStatusCompleted, timerDetail.Instance.Status);
        Assert.Equal("end_done", timerDetail.Instance.CurrentStepId);
        Assert.Equal(WorkflowContractConstants.WaitStatusCompleted, Assert.Single(timerDetail.WaitStates).Status);

        var eventDetail = await WithRuntimeAsync(runtime => runtime.GetInstanceAsync(eventStarted.Instance.Id, operatorPrincipal), factory);
        Assert.Equal(WorkflowContractConstants.InstanceStatusCompleted, eventDetail.Instance.Status);
        Assert.Equal("timeout_end", eventDetail.Instance.CurrentStepId);
        Assert.Equal(WorkflowContractConstants.WaitStatusExpired, Assert.Single(eventDetail.WaitStates).Status);
    }

    [PostgresFact]
    public async Task B4_08_ServiceRestart_PreservesWaitStateAndResumes()
    {
        await RegisterWorkflowAsync(BuildDoc(
            "wf_restart",
            1,
            TimerStep("wait_timer", 1, To("payment_event")),
            EventWaitStep("payment_event", "payment.confirmed", 3600, To("end_done")),
            EndStep("end_done")));

        var clock = new MutableTimeProvider(DateTimeOffset.UtcNow);
        var operatorPrincipal = await GetPrincipalAsync(OperatorId);
        var started = await StartWorkflowAsync("wf_restart", factory: CreateFactory(services => services.AddSingleton<TimeProvider>(clock)));
        Assert.Equal(WorkflowContractConstants.InstanceStatusWaiting, started.Instance.Status);
        Assert.Equal("wait_timer", started.Instance.CurrentStepId);
        var timerWait = Assert.Single(started.WaitStates);
        Assert.Equal(WorkflowContractConstants.WaitTypeTimer, timerWait.WaitType);
        Assert.Equal(WorkflowContractConstants.WaitStatusWaiting, timerWait.Status);

        // Simulate a service restart with a brand-new DI container over the same database.
        var restarted1 = CreateFactory(services => services.AddSingleton<TimeProvider>(clock));
        var afterRestart = await WithRuntimeAsync(runtime => runtime.GetInstanceAsync(started.Instance.Id, operatorPrincipal), restarted1);
        Assert.Equal(WorkflowContractConstants.InstanceStatusWaiting, afterRestart.Instance.Status);
        Assert.Equal(timerWait.Id, Assert.Single(afterRestart.WaitStates).Id);

        clock.Advance(TimeSpan.FromSeconds(120));
        var processed = await WithRuntimeAsync(runtime => runtime.ProcessDueTimersAsync(), restarted1);
        Assert.Equal(1, processed);

        var afterTimer = await WithRuntimeAsync(runtime => runtime.GetInstanceAsync(started.Instance.Id, operatorPrincipal), restarted1);
        Assert.Equal(WorkflowContractConstants.InstanceStatusWaiting, afterTimer.Instance.Status);
        Assert.Equal("payment_event", afterTimer.Instance.CurrentStepId);
        Assert.Equal(2, afterTimer.WaitStates.Count);
        Assert.Contains(afterTimer.WaitStates, wait => wait.WaitType == WorkflowContractConstants.WaitTypeTimer && wait.Status == WorkflowContractConstants.WaitStatusCompleted);
        Assert.Contains(afterTimer.WaitStates, wait => wait.WaitType == WorkflowContractConstants.WaitTypeEvent && wait.Status == WorkflowContractConstants.WaitStatusWaiting);

        var resumed = await WithRuntimeAsync(runtime => runtime.ResumeAsync(started.Instance.Id, operatorPrincipal), restarted1);
        Assert.Equal(WorkflowContractConstants.InstanceStatusWaiting, resumed.Instance.Status);
        Assert.Equal(2, resumed.WaitStates.Count);

        var restarted2 = CreateFactory(services => services.AddSingleton<TimeProvider>(clock));
        var delivery = await WithRuntimeAsync(
            runtime => runtime.DeliverEventAsync(
                started.Instance.Id,
                "payment_event",
                "evt-restart",
                Json("""{"paid":true}""")),
            restarted2);
        Assert.False(delivery.Duplicate);
        Assert.True(delivery.Advanced);
        Assert.Equal(WorkflowContractConstants.InstanceStatusCompleted, delivery.Instance.Instance.Status);
        Assert.Equal("end_done", delivery.Instance.Instance.CurrentStepId);
    }

    [PostgresFact]
    public async Task B4_09_DuplicateEvent_DoesNotAdvanceTwice()
    {
        await RegisterAndPublishOperationAsync(
            "after_event_op",
            CreateOperationDefinition("after_event_op"));
        await RegisterWorkflowAsync(BuildDoc(
            "wf_event_dedup",
            1,
            EventWaitStep("payment_event", "payment.confirmed", 3600, To("after_event")),
            OperationStep("after_event", "after_event_op", 1, null, To("end_done")),
            EndStep("end_done")));

        var started = await StartWorkflowAsync("wf_event_dedup", input: Json("""{"confirm":true}"""));
        var instanceId = started.Instance.Id;

        var first = await WithRuntimeAsync(runtime =>
            runtime.DeliverEventAsync(instanceId, "payment_event", "evt-dup", Json("""{"paid":true}""")));
        Assert.False(first.Duplicate);
        Assert.True(first.Advanced);
        Assert.Equal(WorkflowContractConstants.InstanceStatusCompleted, first.Instance.Instance.Status);
        Assert.Single(await Database.ListOperationExecutionsAsync());

        var second = await WithRuntimeAsync(runtime =>
            runtime.DeliverEventAsync(instanceId, "payment_event", "evt-dup", Json("""{"paid":true}""")));
        Assert.True(second.Duplicate);
        Assert.False(second.Advanced);
        Assert.Equal(WorkflowContractConstants.InstanceStatusCompleted, second.Instance.Instance.Status);
        Assert.Single(await Database.ListOperationExecutionsAsync());
        Assert.Equal(1, await Database.CountProcessedEventsAsync(instanceId));
    }

    [PostgresFact]
    public async Task B4_10_CompensationFailure_EntersManualRecoveryWithDiagnostics()
    {
        var failingInputSchema = Json("""
            {
              "type": "object",
              "additionalProperties": false,
              "required": ["must_exist"],
              "properties": { "must_exist": { "type": "boolean" } }
            }
            """).Deserialize<JsonObject>()!;
        await RegisterAndPublishOperationAsync(
            "failing_op",
            CreateOperationDefinition("failing_op", inputSchema: failingInputSchema));
        await RegisterAndPublishOperationAsync(
            "compensate_ok",
            CreateOperationDefinition("compensate_ok"));

        await RegisterWorkflowAsync(BuildDoc(
            "wf_comp_ok",
            1,
            OperationStep("fail_step", "failing_op", 1, "compensate_ok", To("end_done")),
            EndStep("end_done")));
        await RegisterWorkflowAsync(BuildDoc(
            "wf_comp_fail",
            1,
            OperationStep("fail_step", "failing_op", 1, "missing_compensation", To("end_done")),
            EndStep("end_done")));

        var compensationSucceeded = await StartWorkflowAsync("wf_comp_ok", input: Json("{}"));
        Assert.Equal(WorkflowContractConstants.InstanceStatusFailed, compensationSucceeded.Instance.Status);
        var okContext = ContextJson(compensationSucceeded.Instance);
        var okCompensation = okContext.GetProperty("_workflow").GetProperty("compensations").GetProperty("fail_step");
        Assert.Equal("compensate_ok", okCompensation.GetProperty("operation_id").GetString());
        Assert.Equal("Succeeded", okCompensation.GetProperty("status").GetString());
        var okOriginal = okContext.GetProperty("_workflow").GetProperty("original_failures").GetProperty("fail_step");
        Assert.Equal("failing_op", okOriginal.GetProperty("operation_id").GetString());
        Assert.Equal("OPERATION_INPUT_INVALID", okOriginal.GetProperty("error_code").GetString());

        var manual = await StartWorkflowAsync("wf_comp_fail", input: Json("{}"));
        Assert.Equal(WorkflowContractConstants.InstanceStatusManualRecovery, manual.Instance.Status);
        var context = ContextJson(manual.Instance);
        var original = context.GetProperty("_workflow").GetProperty("original_failures").GetProperty("fail_step");
        Assert.Equal("failing_op", original.GetProperty("operation_id").GetString());
        Assert.Equal("Failed", original.GetProperty("status").GetString());
        Assert.Equal("OPERATION_INPUT_INVALID", original.GetProperty("error_code").GetString());
        var compensation = context.GetProperty("_workflow").GetProperty("compensations").GetProperty("fail_step");
        Assert.Equal("missing_compensation", compensation.GetProperty("operation_id").GetString());
        Assert.Equal("Failed", compensation.GetProperty("status").GetString());
        Assert.Equal("OPERATION_NOT_FOUND", compensation.GetProperty("error_code").GetString());
        Assert.False(string.IsNullOrWhiteSpace(compensation.GetProperty("error_message").GetString()));
    }

    [PostgresFact]
    public async Task B4_11_Migration_RequiresExplicitApprovalAndCompatibility()
    {
        await RegisterWorkflowAsync(BuildDoc(
            "wf_migrate",
            1,
            HumanTaskStep("review", "v1 review", [SalesManagerRole], [], 3600, null, To("end_v1")),
            EndStep("end_v1")));
        var started = await StartWorkflowAsync("wf_migrate");
        var operatorPrincipal = await GetPrincipalAsync(OperatorId);

        await RegisterWorkflowAsync(BuildDoc(
            "wf_migrate",
            2,
            HumanTaskStep("review", "v2 review", [SalesManagerRole], [], 3600, null, To("end_v2")),
            EndStep("end_v2")));
        await RegisterWorkflowAsync(BuildDoc(
            "wf_migrate",
            3,
            HumanTaskStep("other_task", "v3 review", [SalesManagerRole], [], 3600, null, To("end_v3")),
            EndStep("end_v3")));

        await WithRuntimeAsync(async runtime =>
        {
            var notApproved = await Assert.ThrowsAsync<WorkflowException>(() =>
                runtime.MigrateInstanceAsync(started.Instance.Id, 2, "   ", "no approval"));
            Assert.Equal(WorkflowErrorCodes.MigrationNotApproved, notApproved.Code);
            Assert.Equal(409, notApproved.HttpStatusCode);

            var incompatible = await Assert.ThrowsAsync<WorkflowException>(() =>
                runtime.MigrateInstanceAsync(started.Instance.Id, 3, "sales.manager", "try v3"));
            Assert.Equal(WorkflowErrorCodes.MigrationIncompatible, incompatible.Code);
            Assert.Equal(409, incompatible.HttpStatusCode);

            var stillLocked = await runtime.GetInstanceAsync(started.Instance.Id, operatorPrincipal);
            Assert.Equal(1, stillLocked.Instance.WorkflowVersion);

            var migrated = await runtime.MigrateInstanceAsync(started.Instance.Id, 2, "sales.manager", "approved upgrade");
            Assert.Equal(2, migrated.Instance.WorkflowVersion);
            var migrations = ContextJson(migrated.Instance).GetProperty("_workflow").GetProperty("migrations");
            Assert.Equal(1, migrations.GetArrayLength());
            Assert.Equal("sales.manager", migrations[0].GetProperty("approved_by").GetString());
            Assert.Equal("approved upgrade", migrations[0].GetProperty("approval_note").GetString());
        });

        var manager = await GetPrincipalAsync(ManagerId);
        var taskId = Assert.Single(started.HumanTasks).Id;
        WorkflowInstanceDetail completed = null!;
        await WithRuntimeAsync(async runtime =>
        {
            await runtime.ClaimTaskAsync(taskId, manager);
            completed = await runtime.CompleteTaskAsync(taskId, manager, Json("""{"decision":"approved"}"""));
        });
        Assert.Equal(WorkflowContractConstants.InstanceStatusCompleted, completed.Instance.Status);
        Assert.Equal("end_v2", completed.Instance.CurrentStepId);
        Assert.Equal(2, completed.Instance.WorkflowVersion);
    }

    [PostgresFact]
    public async Task B4_12_Trace_ToOperationExecutionAuditAndEvents()
    {
        await RegisterAndPublishOperationAsync(
            "trace_op",
            CreateOperationDefinition(
                "trace_op",
                domainEvents: new JsonArray
                {
                    new JsonObject
                    {
                        ["event_type"] = "sales_order.workflow_traced",
                        ["payload_schema"] = new JsonObject { ["type"] = "object" }
                    }
                }));
        await RegisterWorkflowAsync(BuildDoc(
            "wf_trace",
            1,
            OperationStep("trace_step", "trace_op", 1, null, To("end_done")),
            EndStep("end_done")));

        var detail = await StartWorkflowAsync("wf_trace", input: Json("""{"confirm":true}"""));
        Assert.Equal(WorkflowContractConstants.InstanceStatusCompleted, detail.Instance.Status);

        var context = ContextJson(detail.Instance);
        var executionEntry = context
            .GetProperty("_workflow")
            .GetProperty("operation_executions")
            .GetProperty("trace_step");
        var executionId = executionEntry.GetProperty("execution_id").GetGuid();
        var auditId = executionEntry.GetProperty("audit_id").GetGuid();
        Assert.NotEqual(Guid.Empty, executionId);
        Assert.NotEqual(Guid.Empty, auditId);
        Assert.Equal("Succeeded", executionEntry.GetProperty("status").GetString());
        Assert.Equal("sales_order.workflow_traced", executionEntry.GetProperty("events")[0].GetProperty("event_type").GetString());

        var execution = await Database.GetOperationExecutionAsync(executionId);
        Assert.NotNull(execution);
        Assert.Equal("trace_op", execution!.OperationId);
        Assert.Equal("Succeeded", execution.Status);
        Assert.Equal($"workflow:{detail.Instance.Id:D}:trace_step", execution.IdempotencyKey);
        Assert.Equal(OrderId, execution.TargetRecordId);

        var audits = await Database.ListAuditsForExecutionAsync(executionId);
        var audit = Assert.Single(audits);
        Assert.Equal(auditId, audit.Id);
        Assert.Equal("Succeeded", audit.Result);

        var outbox = await Database.ListOutboxForExecutionAsync(executionId);
        var emitted = Assert.Single(outbox);
        Assert.Equal("sales_order.workflow_traced", emitted.EventType);
    }

    [PostgresFact]
    public async Task B4_Extra_RejectTask_FollowsTransitionOrRejectsInstance()
    {
        await RegisterWorkflowAsync(BuildDoc(
            "wf_reject_branch",
            1,
            HumanTaskStep(
                "review",
                "reject branch review",
                [SalesManagerRole],
                [],
                3600,
                null,
                To("end_rejected", Json("""{"kind":"binary","op":"eq","left":{"kind":"field_ref","field":"task_status"},"right":{"kind":"literal","value":"Rejected"}}"""))),
            EndStep("end_rejected")));
        await RegisterWorkflowAsync(BuildDoc(
            "wf_reject_terminal",
            1,
            HumanTaskStep("review", "reject terminal review", [SalesManagerRole], [], 3600, null, To("end_done")),
            EndStep("end_done")));

        var manager = await GetPrincipalAsync(ManagerId);
        var branch = await StartWorkflowAsync("wf_reject_branch");
        var branchTaskId = Assert.Single(branch.HumanTasks).Id;
        WorkflowInstanceDetail branchResult = null!;
        await WithRuntimeAsync(async runtime =>
        {
            await runtime.ClaimTaskAsync(branchTaskId, manager);
            branchResult = await runtime.RejectTaskAsync(branchTaskId, manager, "not acceptable");
        });
        Assert.Equal(WorkflowContractConstants.InstanceStatusCompleted, branchResult.Instance.Status);
        Assert.Equal("end_rejected", branchResult.Instance.CurrentStepId);
        Assert.Equal("Rejected", Assert.Single(branchResult.HumanTasks).Status);

        var terminal = await StartWorkflowAsync("wf_reject_terminal");
        var terminalTaskId = Assert.Single(terminal.HumanTasks).Id;
        WorkflowInstanceDetail terminalResult = null!;
        await WithRuntimeAsync(async runtime =>
        {
            await runtime.ClaimTaskAsync(terminalTaskId, manager);
            terminalResult = await runtime.RejectTaskAsync(terminalTaskId, manager, "rejected");
        });
        Assert.Equal(WorkflowContractConstants.InstanceStatusRejected, terminalResult.Instance.Status);
        Assert.Equal("Rejected", Assert.Single(terminalResult.HumanTasks).Status);
    }

    [PostgresFact]
    public async Task B4_Extra_TransferTask_UpdatesAssigneeAndValidatesTarget()
    {
        await RegisterWorkflowAsync(BuildDoc(
            "wf_transfer",
            1,
            HumanTaskStep("review", "transfer review", [SalesManagerRole], [], 3600, null, To("end_done")),
            EndStep("end_done")));

        var started = await StartWorkflowAsync("wf_transfer");
        var taskId = Assert.Single(started.HumanTasks).Id;
        var manager = await GetPrincipalAsync(ManagerId);
        var manager2 = await GetPrincipalAsync(Manager2Id);
        var outsider = await GetPrincipalAsync(OutsiderId);

        await WithRuntimeAsync(async runtime =>
        {
            await runtime.ClaimTaskAsync(taskId, manager);

            var forbidden = await Assert.ThrowsAsync<WorkflowException>(
                () => runtime.TransferTaskAsync(taskId, manager, OutsiderId));
            Assert.Equal(WorkflowErrorCodes.Forbidden, forbidden.Code);
            Assert.Equal(403, forbidden.HttpStatusCode);

            var transferred = await runtime.TransferTaskAsync(taskId, manager, Manager2Id);
            Assert.Equal(WorkflowContractConstants.TaskStatusClaimed, transferred.Status);
            Assert.Equal(Manager2Id, transferred.AssigneePrincipalId);
            Assert.Equal(Manager2Id, transferred.ClaimedBy);

            var completed = await runtime.CompleteTaskAsync(taskId, manager2, Json("""{"decision":"approved"}"""));
            Assert.Equal(WorkflowContractConstants.InstanceStatusCompleted, completed.Instance.Status);
        });
    }
}
