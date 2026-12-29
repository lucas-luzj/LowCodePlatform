using LowCodePlatform.Authorization.Contracts;
using LowCodePlatform.Workflow.Contracts;
using LowCodePlatform.Workflow.IntegrationTests.Support;
using Xunit;

namespace LowCodePlatform.Workflow.IntegrationTests.Acceptance;

public sealed class WorkflowReliabilityRecoveryTests : WorkflowIntegrationTestBase
{
    [PostgresFact]
    public async Task TimerCompletedBeforeCrash_IsRecoveredOnceUnderConcurrentWorkers()
    {
        const string operationId = "reliable_timer_op";
        await RegisterAndPublishOperationAsync(operationId, CreateOperationDefinition(operationId));
        await RegisterWorkflowAsync(new WorkflowDefinitionDocument
        {
            WorkflowId = "wf_reliable_timer",
            Version = 1,
            Name = "wf_reliable_timer",
            Steps =
            [
                new WorkflowStep
                {
                    StepId = "timer",
                    Type = WorkflowContractConstants.StepTypeTimer,
                    Wait = new WorkflowWaitDefinition { DurationSeconds = 3600 },
                    Transitions = [new WorkflowTransition { To = "operation" }]
                },
                OperationStep("operation", operationId),
                EndStep("done")
            ]
        });
        var started = await StartWorkflowAsync(
            "wf_reliable_timer",
            input: Json("""{"confirm":true}"""));
        var wait = Assert.Single(started.WaitStates);

        await Database.ExecuteSqlAsync(
            $$"""
            UPDATE workflow.wait_state
            SET status = 'Completed', completed_at = now()
            WHERE id = '{{wait.Id:D}}'
            """);

        var first = WithRuntimeAsync(runtime => runtime.ProcessDueTimersAsync());
        var second = WithRuntimeAsync(runtime => runtime.ProcessDueTimersAsync());
        var results = await Task.WhenAll(first, second);

        Assert.Equal(1, results.Sum());
        var operationExecution = Assert.Single(await Database.ListOperationExecutionsAsync());
        Assert.Equal(OperatorId, operationExecution.PrincipalId);
        var principal = await GetPrincipalAsync(OperatorId);
        var recovered = await WithRuntimeAsync(
            runtime => runtime.GetInstanceAsync(started.Instance.Id, principal));
        Assert.Equal(WorkflowContractConstants.InstanceStatusCompleted, recovered.Instance.Status);
        Assert.Equal("done", recovered.Instance.CurrentStepId);
        Assert.Equal(
            WorkflowContractConstants.WaitStatusCompleted,
            Assert.Single(recovered.WaitStates).Status);
    }

    [PostgresFact]
    public async Task HumanTaskCompletedBeforeCrash_DuplicateRequestsRecoverAndAdvanceOnce()
    {
        const string operationId = "reliable_task_op";
        await RegisterAndPublishOperationAsync(operationId, CreateOperationDefinition(operationId));
        await RegisterWorkflowAsync(new WorkflowDefinitionDocument
        {
            WorkflowId = "wf_reliable_task",
            Version = 1,
            Name = "wf_reliable_task",
            Steps =
            [
                new WorkflowStep
                {
                    StepId = "approval",
                    Type = WorkflowContractConstants.StepTypeHumanTask,
                    Task = new WorkflowTaskDefinition
                    {
                        Title = "Reliable approval",
                        CandidateRoles = [SalesManagerRole],
                        DueSeconds = 3600,
                        Priority = 100
                    },
                    Transitions = [new WorkflowTransition { To = "operation" }]
                },
                OperationStep("operation", operationId),
                EndStep("done")
            ]
        });
        var started = await StartWorkflowAsync(
            "wf_reliable_task",
            input: Json("""{"confirm":true}"""));
        var task = Assert.Single(started.HumanTasks);
        var manager = await GetPrincipalAsync(ManagerId);

        await WithRuntimeAsync(runtime => runtime.ClaimTaskAsync(task.Id, manager));
        await Database.ExecuteSqlAsync(
            $$"""
            UPDATE workflow.human_task
            SET status = 'Completed',
                completed_at = now(),
                completed_by = '{{ManagerId:D}}',
                result = '{"decision":"approved","request_id":"same"}'::jsonb
            WHERE id = '{{task.Id:D}}'
            """);

        var input = Json("""{"decision":"approved","request_id":"same"}""");
        var first = WithRuntimeAsync(
            runtime => runtime.CompleteTaskAsync(task.Id, manager, input));
        var second = WithRuntimeAsync(
            runtime => runtime.CompleteTaskAsync(task.Id, manager, input));
        var recovered = await Task.WhenAll(first, second);

        Assert.All(
            recovered,
            detail => Assert.Equal(
                WorkflowContractConstants.InstanceStatusCompleted,
                detail.Instance.Status));
        var operationExecution = Assert.Single(await Database.ListOperationExecutionsAsync());
        Assert.Equal(ManagerId, operationExecution.PrincipalId);
        var taskRow = await Database.GetWorkflowTaskRowAsync(task.Id);
        Assert.Equal(WorkflowContractConstants.TaskStatusCompleted, taskRow!.Status);
        Assert.Equal(ManagerId, taskRow.CompletedBy);
    }

    [PostgresFact]
    public async Task RunningInstanceWithoutCurrentStep_IsRecoveredFromDefinitionEntry()
    {
        await RegisterWorkflowAsync(new WorkflowDefinitionDocument
        {
            WorkflowId = "wf_recover_blank_step",
            Version = 1,
            Name = "wf_recover_blank_step",
            Steps =
            [
                new WorkflowStep
                {
                    StepId = "timer",
                    Type = WorkflowContractConstants.StepTypeTimer,
                    Wait = new WorkflowWaitDefinition { DurationSeconds = 3600 },
                    Transitions = [new WorkflowTransition { To = "done" }]
                },
                EndStep("done")
            ]
        });
        var started = await StartWorkflowAsync("wf_recover_blank_step");
        var wait = Assert.Single(started.WaitStates);
        await Database.ExecuteSqlAsync(
            $$"""
            DELETE FROM workflow.wait_state WHERE id = '{{wait.Id:D}}';
            UPDATE workflow.instance
            SET status = 'Running', current_step_id = NULL, completed_at = NULL
            WHERE id = '{{started.Instance.Id:D}}';
            """);

        var processed = await WithRuntimeAsync(runtime => runtime.ProcessDueTimersAsync());

        Assert.Equal(1, processed);
        var principal = await GetPrincipalAsync(OperatorId);
        var recovered = await WithRuntimeAsync(
            runtime => runtime.GetInstanceAsync(started.Instance.Id, principal));
        Assert.Equal(WorkflowContractConstants.InstanceStatusWaiting, recovered.Instance.Status);
        Assert.Equal("timer", recovered.Instance.CurrentStepId);
        Assert.Equal(
            WorkflowContractConstants.WaitStatusWaiting,
            Assert.Single(recovered.WaitStates).Status);
    }

    private static WorkflowStep OperationStep(string stepId, string operationId) => new()
    {
        StepId = stepId,
        Type = WorkflowContractConstants.StepTypeOperation,
        OperationId = operationId,
        OperationVersion = 1,
        Transitions = [new WorkflowTransition { To = "done" }]
    };

    private static WorkflowStep EndStep(string stepId) => new()
    {
        StepId = stepId,
        Type = WorkflowContractConstants.StepTypeEnd,
        Transitions = []
    };
}
