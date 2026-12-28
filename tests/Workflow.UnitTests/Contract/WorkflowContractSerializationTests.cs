using System.Text.Json;
using LowCodePlatform.Workflow.Contracts;
using LowCodePlatform.Workflow.UnitTests.TestSupport;
using Xunit;

namespace LowCodePlatform.Workflow.UnitTests.Contract;

public sealed class WorkflowContractSerializationTests
{
    [Fact]
    public void ContractRevision_And_StatusConstants_ShouldBeStable()
    {
        Assert.Equal("workflow-contract/1.0.0", WorkflowContractConstants.ContractRevision);
        Assert.Equal("1.0.0", WorkflowContractConstants.SchemaVersion);
        Assert.Equal(
            new[]
            {
                "Running", "Waiting", "Completed", "Rejected", "Cancelled", "Failed", "ManualRecovery"
            },
            WorkflowContractConstants.InstanceStatuses);
        Assert.Equal(
            new[]
            {
                "Pending", "Claimed", "Completed", "Rejected", "Cancelled", "Expired"
            },
            WorkflowContractConstants.TaskStatuses);
        Assert.Equal(new[] { "operation", "human_task", "timer", "event_wait", "end" }, WorkflowContractConstants.StepTypes);
    }

    [Fact]
    public void WorkflowDefinitionDocument_ShouldDeserializeFromSample()
    {
        var json = SchemaTestHelper.ReadRepoText("definitions/schemas/workflow/samples/valid-order-approval.json");
        var document = JsonSerializer.Deserialize<WorkflowDefinitionDocument>(json)!;

        Assert.Equal("sales_order_approval", document.WorkflowId);
        Assert.Equal(1, document.Version);
        Assert.Equal(7, document.Steps.Count);

        var submit = document.Steps.Single(step => step.StepId == "submit_order");
        Assert.Equal(WorkflowContractConstants.StepTypeOperation, submit.Type);
        Assert.Equal("submit_sales_order", submit.OperationId);
        Assert.Equal(1, submit.OperationVersion);
        Assert.Single(submit.Transitions);

        var approval = document.Steps.Single(step => step.StepId == "manager_approval");
        Assert.Equal(WorkflowContractConstants.StepTypeHumanTask, approval.Type);
        Assert.NotNull(approval.Task);
        Assert.Equal("销售订单审批", approval.Task.Title);
        Assert.Equal(new[] { "sales_manager" }, approval.Task.CandidateRoles);
        Assert.Equal(new[] { "sales" }, approval.Task.CandidateDepartments);
        Assert.Equal(86400, approval.Task.DueSeconds);
        Assert.Equal(2, approval.Transitions.Count);
        Assert.NotNull(approval.Transitions[0].When);

        var timer = document.Steps.Single(step => step.StepId == "settlement_timer");
        Assert.Equal(3600, timer.Wait!.DurationSeconds);

        var eventWait = document.Steps.Single(step => step.StepId == "payment_event");
        Assert.Equal("payment.confirmed", eventWait.Wait!.EventName);
        Assert.Equal(86400, eventWait.Wait.TimeoutSeconds);

        var end = document.Steps.Single(step => step.StepId == "done");
        Assert.Equal(WorkflowContractConstants.StepTypeEnd, end.Type);
        Assert.Empty(end.Transitions);
    }

    [Fact]
    public void WorkflowInstance_ShouldSerializeWithSnakeCaseAndRoundTrip()
    {
        var instance = new WorkflowInstance
        {
            Id = Guid.Parse("11111111-1111-1111-1111-111111111111"),
            ApplicationDbId = Guid.Parse("22222222-2222-2222-2222-222222222222"),
            WorkflowId = "sales_order_approval",
            WorkflowVersion = 1,
            BusinessKey = "SO-2026-0001",
            TargetEntityId = "SalesOrder",
            TargetRecordId = Guid.Parse("33333333-3333-3333-3333-333333333333"),
            Status = WorkflowContractConstants.InstanceStatusWaiting,
            CurrentStepId = "manager_approval",
            Context = JsonSerializer.SerializeToElement(new { order_id = "SO-2026-0001" }),
            PrincipalId = Guid.Parse("44444444-4444-4444-4444-444444444444"),
            ActiveDepartmentId = Guid.Parse("55555555-5555-5555-5555-555555555555"),
            CorrelationId = "corr-wf",
            CreatedAt = DateTimeOffset.Parse("2026-01-01T00:00:00+00:00"),
            UpdatedAt = DateTimeOffset.Parse("2026-01-01T00:01:00+00:00")
        };

        var json = JsonSerializer.Serialize(instance);
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;

        Assert.Equal("sales_order_approval", root.GetProperty("workflow_id").GetString());
        Assert.Equal(1, root.GetProperty("workflow_version").GetInt32());
        Assert.Equal("Waiting", root.GetProperty("status").GetString());
        Assert.Equal("manager_approval", root.GetProperty("current_step_id").GetString());
        Assert.True(root.TryGetProperty("application_id", out _));
        Assert.True(root.TryGetProperty("principal_id", out _));

        var roundTrip = JsonSerializer.Deserialize<WorkflowInstance>(json)!;
        Assert.Equal(instance.Id, roundTrip.Id);
        Assert.Equal(instance.WorkflowVersion, roundTrip.WorkflowVersion);
        Assert.Equal(instance.BusinessKey, roundTrip.BusinessKey);
        Assert.Equal(instance.CurrentStepId, roundTrip.CurrentStepId);
    }

    [Fact]
    public void HumanTask_ShouldSerializeWithSnakeCaseAndRoundTrip()
    {
        var task = new HumanTask
        {
            Id = Guid.Parse("66666666-6666-6666-6666-666666666666"),
            InstanceId = Guid.Parse("11111111-1111-1111-1111-111111111111"),
            StepId = "manager_approval",
            Title = "销售订单审批",
            Description = "请审批",
            CandidateRoles = ["sales_manager"],
            CandidateDepartments = ["sales"],
            Status = WorkflowContractConstants.TaskStatusClaimed,
            InputSchema = JsonSerializer.SerializeToElement(new { type = "object" }),
            DueAt = DateTimeOffset.Parse("2026-01-02T00:00:00+00:00"),
            Priority = 50,
            CreatedAt = DateTimeOffset.Parse("2026-01-01T00:00:00+00:00"),
            ClaimedAt = DateTimeOffset.Parse("2026-01-01T00:05:00+00:00"),
            ClaimedBy = Guid.Parse("77777777-7777-7777-7777-777777777777")
        };

        var json = JsonSerializer.Serialize(task);
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;

        Assert.Equal("manager_approval", root.GetProperty("step_id").GetString());
        Assert.Equal("Claimed", root.GetProperty("status").GetString());
        Assert.Equal(50, root.GetProperty("priority").GetInt32());
        Assert.Equal("77777777-7777-7777-7777-777777777777", root.GetProperty("claimed_by").GetString());
        Assert.True(root.TryGetProperty("candidate_roles", out _));
        Assert.True(root.TryGetProperty("due_at", out _));

        var roundTrip = JsonSerializer.Deserialize<HumanTask>(json)!;
        Assert.Equal(task.Id, roundTrip.Id);
        Assert.Equal(task.Status, roundTrip.Status);
        Assert.Equal(task.Priority, roundTrip.Priority);
        Assert.Equal(task.ClaimedBy, roundTrip.ClaimedBy);
        Assert.Equal(new[] { "sales_manager" }, roundTrip.CandidateRoles);
    }

    [Fact]
    public void WaitState_ShouldSerializeWithSnakeCaseAndRoundTrip()
    {
        var wait = new WaitState
        {
            Id = Guid.Parse("88888888-8888-8888-8888-888888888888"),
            InstanceId = Guid.Parse("11111111-1111-1111-1111-111111111111"),
            StepId = "payment_event",
            WaitType = WorkflowContractConstants.WaitTypeEvent,
            EventName = "payment.confirmed",
            DueAt = DateTimeOffset.Parse("2026-01-03T00:00:00+00:00"),
            Status = WorkflowContractConstants.WaitStatusWaiting,
            CreatedAt = DateTimeOffset.Parse("2026-01-01T00:00:00+00:00")
        };

        var json = JsonSerializer.Serialize(wait);
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;

        Assert.Equal("event", root.GetProperty("wait_type").GetString());
        Assert.Equal("payment.confirmed", root.GetProperty("event_name").GetString());
        Assert.Equal("Waiting", root.GetProperty("status").GetString());

        var roundTrip = JsonSerializer.Deserialize<WaitState>(json)!;
        Assert.Equal(wait.Id, roundTrip.Id);
        Assert.Equal(wait.WaitType, roundTrip.WaitType);
        Assert.Equal(wait.EventName, roundTrip.EventName);
    }
}
