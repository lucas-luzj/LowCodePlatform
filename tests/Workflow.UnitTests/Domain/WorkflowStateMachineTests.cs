using LowCodePlatform.Workflow.Contracts;
using LowCodePlatform.Workflow.Domain;
using Xunit;

namespace LowCodePlatform.Workflow.UnitTests.Domain;

public sealed class WorkflowStateMachineTests
{
    [Theory]
    [InlineData(WorkflowContractConstants.InstanceStatusRunning, WorkflowContractConstants.InstanceStatusWaiting)]
    [InlineData(WorkflowContractConstants.InstanceStatusRunning, WorkflowContractConstants.InstanceStatusCompleted)]
    [InlineData(WorkflowContractConstants.InstanceStatusRunning, WorkflowContractConstants.InstanceStatusRejected)]
    [InlineData(WorkflowContractConstants.InstanceStatusRunning, WorkflowContractConstants.InstanceStatusCancelled)]
    [InlineData(WorkflowContractConstants.InstanceStatusRunning, WorkflowContractConstants.InstanceStatusFailed)]
    [InlineData(WorkflowContractConstants.InstanceStatusWaiting, WorkflowContractConstants.InstanceStatusRunning)]
    [InlineData(WorkflowContractConstants.InstanceStatusWaiting, WorkflowContractConstants.InstanceStatusCompleted)]
    [InlineData(WorkflowContractConstants.InstanceStatusWaiting, WorkflowContractConstants.InstanceStatusCancelled)]
    [InlineData(WorkflowContractConstants.InstanceStatusFailed, WorkflowContractConstants.InstanceStatusManualRecovery)]
    [InlineData(WorkflowContractConstants.InstanceStatusFailed, WorkflowContractConstants.InstanceStatusCancelled)]
    [InlineData(WorkflowContractConstants.InstanceStatusManualRecovery, WorkflowContractConstants.InstanceStatusRunning)]
    [InlineData(WorkflowContractConstants.InstanceStatusManualRecovery, WorkflowContractConstants.InstanceStatusCompleted)]
    public void Instance_ShouldAllowDeclaredTransitions(string from, string to)
    {
        Assert.True(WorkflowStateMachine.CanTransitionInstance(from, to));
        Assert.Equal(to, WorkflowStateMachine.EnsureInstanceTransition(from, to));
    }

    [Theory]
    [InlineData(WorkflowContractConstants.InstanceStatusCompleted, WorkflowContractConstants.InstanceStatusRunning)]
    [InlineData(WorkflowContractConstants.InstanceStatusRejected, WorkflowContractConstants.InstanceStatusRunning)]
    [InlineData(WorkflowContractConstants.InstanceStatusCancelled, WorkflowContractConstants.InstanceStatusRunning)]
    [InlineData(WorkflowContractConstants.InstanceStatusRunning, WorkflowContractConstants.InstanceStatusManualRecovery)]
    [InlineData(WorkflowContractConstants.InstanceStatusWaiting, WorkflowContractConstants.InstanceStatusManualRecovery)]
    [InlineData(WorkflowContractConstants.InstanceStatusFailed, WorkflowContractConstants.InstanceStatusCompleted)]
    [InlineData(WorkflowContractConstants.InstanceStatusCompleted, WorkflowContractConstants.InstanceStatusCompleted)]
    [InlineData("unknown", WorkflowContractConstants.InstanceStatusRunning)]
    public void Instance_ShouldRejectIllegalTransitions(string from, string to)
    {
        Assert.False(WorkflowStateMachine.CanTransitionInstance(from, to));

        var exception = Assert.Throws<WorkflowException>(() => WorkflowStateMachine.EnsureInstanceTransition(from, to));
        Assert.Equal(WorkflowErrorCodes.InstanceTransitionInvalid, exception.Code);
        Assert.Equal(409, exception.HttpStatusCode);
    }

    [Fact]
    public void Instance_ShouldIdentifyTerminalStatuses()
    {
        Assert.True(WorkflowStateMachine.IsTerminalInstanceStatus(WorkflowContractConstants.InstanceStatusCompleted));
        Assert.True(WorkflowStateMachine.IsTerminalInstanceStatus(WorkflowContractConstants.InstanceStatusRejected));
        Assert.True(WorkflowStateMachine.IsTerminalInstanceStatus(WorkflowContractConstants.InstanceStatusCancelled));
        Assert.False(WorkflowStateMachine.IsTerminalInstanceStatus(WorkflowContractConstants.InstanceStatusRunning));
        Assert.False(WorkflowStateMachine.IsTerminalInstanceStatus(WorkflowContractConstants.InstanceStatusManualRecovery));
    }

    [Theory]
    [InlineData(WorkflowContractConstants.TaskStatusPending, WorkflowContractConstants.TaskStatusClaimed)]
    [InlineData(WorkflowContractConstants.TaskStatusPending, WorkflowContractConstants.TaskStatusCompleted)]
    [InlineData(WorkflowContractConstants.TaskStatusPending, WorkflowContractConstants.TaskStatusRejected)]
    [InlineData(WorkflowContractConstants.TaskStatusPending, WorkflowContractConstants.TaskStatusCancelled)]
    [InlineData(WorkflowContractConstants.TaskStatusPending, WorkflowContractConstants.TaskStatusExpired)]
    [InlineData(WorkflowContractConstants.TaskStatusClaimed, WorkflowContractConstants.TaskStatusPending)]
    [InlineData(WorkflowContractConstants.TaskStatusClaimed, WorkflowContractConstants.TaskStatusCompleted)]
    [InlineData(WorkflowContractConstants.TaskStatusClaimed, WorkflowContractConstants.TaskStatusRejected)]
    [InlineData(WorkflowContractConstants.TaskStatusClaimed, WorkflowContractConstants.TaskStatusCancelled)]
    [InlineData(WorkflowContractConstants.TaskStatusClaimed, WorkflowContractConstants.TaskStatusExpired)]
    public void HumanTask_ShouldAllowDeclaredTransitions(string from, string to)
    {
        Assert.True(WorkflowStateMachine.CanTransitionTask(from, to));
        Assert.Equal(to, WorkflowStateMachine.EnsureTaskTransition(from, to));
    }

    [Theory]
    [InlineData(WorkflowContractConstants.TaskStatusCompleted, WorkflowContractConstants.TaskStatusClaimed)]
    [InlineData(WorkflowContractConstants.TaskStatusCompleted, WorkflowContractConstants.TaskStatusCompleted)]
    [InlineData(WorkflowContractConstants.TaskStatusCompleted, WorkflowContractConstants.TaskStatusRejected)]
    [InlineData(WorkflowContractConstants.TaskStatusRejected, WorkflowContractConstants.TaskStatusCompleted)]
    [InlineData(WorkflowContractConstants.TaskStatusRejected, WorkflowContractConstants.TaskStatusClaimed)]
    [InlineData(WorkflowContractConstants.TaskStatusCancelled, WorkflowContractConstants.TaskStatusClaimed)]
    [InlineData(WorkflowContractConstants.TaskStatusCancelled, WorkflowContractConstants.TaskStatusCompleted)]
    [InlineData(WorkflowContractConstants.TaskStatusExpired, WorkflowContractConstants.TaskStatusCompleted)]
    [InlineData(WorkflowContractConstants.TaskStatusExpired, WorkflowContractConstants.TaskStatusClaimed)]
    [InlineData(WorkflowContractConstants.TaskStatusPending, WorkflowContractConstants.TaskStatusPending)]
    [InlineData(WorkflowContractConstants.TaskStatusClaimed, WorkflowContractConstants.TaskStatusClaimed)]
    [InlineData("unknown", WorkflowContractConstants.TaskStatusClaimed)]
    public void HumanTask_ShouldRejectIllegalTransitions(string from, string to)
    {
        Assert.False(WorkflowStateMachine.CanTransitionTask(from, to));

        var exception = Assert.Throws<WorkflowException>(() => WorkflowStateMachine.EnsureTaskTransition(from, to));
        Assert.Equal(WorkflowErrorCodes.TaskTransitionInvalid, exception.Code);
        Assert.Equal(409, exception.HttpStatusCode);
    }

    [Fact]
    public void HumanTask_ShouldIdentifyTerminalStatuses()
    {
        Assert.True(WorkflowStateMachine.IsTerminalTaskStatus(WorkflowContractConstants.TaskStatusCompleted));
        Assert.True(WorkflowStateMachine.IsTerminalTaskStatus(WorkflowContractConstants.TaskStatusRejected));
        Assert.True(WorkflowStateMachine.IsTerminalTaskStatus(WorkflowContractConstants.TaskStatusCancelled));
        Assert.True(WorkflowStateMachine.IsTerminalTaskStatus(WorkflowContractConstants.TaskStatusExpired));
        Assert.False(WorkflowStateMachine.IsTerminalTaskStatus(WorkflowContractConstants.TaskStatusPending));
        Assert.False(WorkflowStateMachine.IsTerminalTaskStatus(WorkflowContractConstants.TaskStatusClaimed));
    }

    [Theory]
    [InlineData(WorkflowContractConstants.WaitStatusWaiting, WorkflowContractConstants.WaitStatusCompleted)]
    [InlineData(WorkflowContractConstants.WaitStatusWaiting, WorkflowContractConstants.WaitStatusExpired)]
    [InlineData(WorkflowContractConstants.WaitStatusWaiting, WorkflowContractConstants.WaitStatusCancelled)]
    public void WaitState_ShouldAllowDeclaredTransitions(string from, string to)
    {
        Assert.True(WorkflowStateMachine.CanTransitionWait(from, to));
        Assert.Equal(to, WorkflowStateMachine.EnsureWaitTransition(from, to));
    }

    [Theory]
    [InlineData(WorkflowContractConstants.WaitStatusCompleted, WorkflowContractConstants.WaitStatusWaiting)]
    [InlineData(WorkflowContractConstants.WaitStatusExpired, WorkflowContractConstants.WaitStatusCompleted)]
    [InlineData(WorkflowContractConstants.WaitStatusCancelled, WorkflowContractConstants.WaitStatusExpired)]
    [InlineData(WorkflowContractConstants.WaitStatusWaiting, WorkflowContractConstants.WaitStatusWaiting)]
    public void WaitState_ShouldRejectIllegalTransitions(string from, string to)
    {
        Assert.False(WorkflowStateMachine.CanTransitionWait(from, to));

        var exception = Assert.Throws<WorkflowException>(() => WorkflowStateMachine.EnsureWaitTransition(from, to));
        Assert.Equal(WorkflowErrorCodes.WaitTransitionInvalid, exception.Code);
    }

    [Fact]
    public void VersionPolicy_ShouldLockDefinitionVersionOnStart()
    {
        var definition = new WorkflowDefinitionDocument
        {
            WorkflowId = "sales_order_approval",
            Version = 3,
            Name = "approval",
            Steps =
            [
                new WorkflowStep
                {
                    StepId = "done",
                    Type = WorkflowContractConstants.StepTypeEnd
                }
            ]
        };

        var versionLock = WorkflowVersionPolicy.LockOnStart(definition);
        Assert.Equal("sales_order_approval", versionLock.WorkflowId);
        Assert.Equal(3, versionLock.Version);

        var instance = new WorkflowInstance
        {
            Id = Guid.NewGuid(),
            WorkflowId = "sales_order_approval",
            WorkflowVersion = 3,
            Status = WorkflowContractConstants.InstanceStatusRunning,
            PrincipalId = Guid.NewGuid(),
            CorrelationId = "corr"
        };

        WorkflowVersionPolicy.EnsureDefinitionMatchesInstance(instance, definition);

        var newerDefinition = definition with { Version = 4 };
        var mismatch = Assert.Throws<WorkflowException>(() =>
            WorkflowVersionPolicy.EnsureDefinitionMatchesInstance(instance, newerDefinition));
        Assert.Equal(WorkflowErrorCodes.VersionMismatch, mismatch.Code);
        Assert.Equal(409, mismatch.HttpStatusCode);

        var differentWorkflow = definition with { WorkflowId = "other_workflow" };
        var workflowMismatch = Assert.Throws<WorkflowException>(() =>
            WorkflowVersionPolicy.EnsureDefinitionMatchesInstance(instance, differentWorkflow));
        Assert.Equal(WorkflowErrorCodes.VersionMismatch, workflowMismatch.Code);
    }

    [Fact]
    public void VersionPolicy_ShouldRequireExplicitApprovalAndCompatibilityForMigration()
    {
        WorkflowVersionPolicy.EnsureMigrationAllowed(explicitlyApproved: true, compatible: true);

        var notApproved = Assert.Throws<WorkflowException>(() =>
            WorkflowVersionPolicy.EnsureMigrationAllowed(explicitlyApproved: false, compatible: true));
        Assert.Equal(WorkflowErrorCodes.MigrationNotApproved, notApproved.Code);

        var incompatible = Assert.Throws<WorkflowException>(() =>
            WorkflowVersionPolicy.EnsureMigrationAllowed(explicitlyApproved: true, compatible: false, reason: "step removed"));
        Assert.Equal(WorkflowErrorCodes.MigrationIncompatible, incompatible.Code);
        Assert.Contains("step removed", incompatible.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void VersionLock_ShouldRejectInvalidDefinition()
    {
        var invalid = new WorkflowDefinitionDocument { WorkflowId = "", Version = 0, Name = "bad" };

        var exception = Assert.Throws<WorkflowException>(() => WorkflowVersionLock.FromDefinition(invalid));
        Assert.Equal(WorkflowErrorCodes.DefinitionInvalid, exception.Code);
    }
}
