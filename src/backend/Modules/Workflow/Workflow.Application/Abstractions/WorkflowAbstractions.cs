using System.Text.Json;
using LowCodePlatform.Authorization.Contracts;
using LowCodePlatform.Workflow.Contracts;

namespace LowCodePlatform.Workflow.Application.Abstractions;

/// <summary>
/// Repository over <c>workflow.definition</c>. Definitions are versioned independently from
/// running instances; published versions are immutable and instances always pin the exact
/// version they started with.
/// </summary>
public interface IWorkflowDefinitionRepository
{
    Task<WorkflowDefinitionRecord> RegisterDraftAsync(
        string applicationCode,
        WorkflowDefinitionDocument document,
        Guid? createdBy,
        CancellationToken cancellationToken = default);

    Task<WorkflowDefinitionRecord> PublishAsync(
        string applicationCode,
        string workflowId,
        int version,
        Guid? operatorId,
        CancellationToken cancellationToken = default);

    Task<WorkflowDefinitionRecord?> GetPublishedAsync(
        string applicationCode,
        string workflowId,
        int? version,
        CancellationToken cancellationToken = default);

    Task<WorkflowDefinitionRecord?> GetPublishedByApplicationIdAsync(
        Guid applicationId,
        string workflowId,
        int? version,
        CancellationToken cancellationToken = default);

    Task<WorkflowDefinitionRecord?> GetLatestAsync(
        string applicationCode,
        string workflowId,
        CancellationToken cancellationToken = default);
}

/// <summary>Durable receipt and processing record for a workflow event.</summary>
public sealed record WorkflowInboxEventRecord(
    Guid Id,
    Guid InstanceId,
    Guid? WaitId,
    string StepId,
    string Source,
    string EventId,
    JsonElement? Payload,
    string Status,
    int AttemptCount,
    DateTimeOffset NextAttemptAt,
    string? LeaseOwner,
    DateTimeOffset? LeaseUntil,
    string? LastError,
    DateTimeOffset ReceivedAt,
    DateTimeOffset UpdatedAt,
    DateTimeOffset? CompletedAt)
{
    public DateTimeOffset ProcessedAt => CompletedAt ?? ReceivedAt;
}

public sealed record WorkflowEventReceipt(WorkflowInboxEventRecord Event, bool Created);

public enum WorkflowEventFaultPoint
{
    AfterReceipt,
    AfterWaitUpdate,
    DuringAdvancement,
    AfterAdvancement
}

/// <summary>Optional fault hook used by integration tests to emulate process termination.</summary>
public interface IWorkflowEventFaultInjector
{
    Task OnPhaseAsync(
        WorkflowEventFaultPoint phase,
        WorkflowInboxEventRecord eventRecord,
        CancellationToken cancellationToken = default);
}

public sealed class NoopWorkflowEventFaultInjector : IWorkflowEventFaultInjector
{
    public Task OnPhaseAsync(
        WorkflowEventFaultPoint phase,
        WorkflowInboxEventRecord eventRecord,
        CancellationToken cancellationToken = default) =>
        Task.CompletedTask;
}

/// <summary>Durable idempotency receipt for an Operation-triggered Workflow task action.</summary>
public sealed record WorkflowOperationActionReceipt(
    Guid OperationExecutionId,
    Guid ApplicationId,
    Guid TaskId,
    string Action,
    string RequestFingerprint,
    string Status,
    JsonElement? Result,
    string? ErrorCode,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    DateTimeOffset? CompletedAt);

/// <summary>
/// Persistence abstraction over <c>workflow.instance</c>, <c>workflow.human_task</c>,
/// <c>workflow.wait_state</c> and <c>workflow.event_inbox</c>. PostgreSQL is always the
/// source of truth; no instance state is cached in memory by the runtime.
/// </summary>
public interface IWorkflowStore
{
    Task<T> ExecuteWithInstanceLockAsync<T>(
        Guid instanceId,
        Func<CancellationToken, Task<T>> action,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<Guid>> ListRecoverableInstanceIdsAsync(
        DateTimeOffset now,
        CancellationToken cancellationToken = default);

    Task CreateInstanceAsync(WorkflowInstance instance, CancellationToken cancellationToken = default);

    Task<bool> TryCreateInstanceAsync(WorkflowInstance instance, CancellationToken cancellationToken = default);

    Task<WorkflowInstance?> GetInstanceAsync(Guid instanceId, CancellationToken cancellationToken = default);

    Task<WorkflowInstance?> GetInstanceByOperationExecutionIdAsync(
        Guid operationExecutionId,
        CancellationToken cancellationToken = default);

    Task UpdateInstanceAsync(WorkflowInstance instance, CancellationToken cancellationToken = default);

    Task CreateHumanTaskAsync(HumanTask task, CancellationToken cancellationToken = default);

    Task<HumanTask?> GetHumanTaskAsync(Guid taskId, CancellationToken cancellationToken = default);

    Task<WorkflowOperationActionReceipt?> GetOperationActionReceiptAsync(
        Guid operationExecutionId,
        CancellationToken cancellationToken = default);

    Task<bool> TryCreateOperationActionReceiptAsync(
        WorkflowOperationActionReceipt receipt,
        CancellationToken cancellationToken = default);

    Task CompleteOperationActionReceiptAsync(
        Guid operationExecutionId,
        JsonElement? result,
        DateTimeOffset completedAt,
        CancellationToken cancellationToken = default);

    Task<HumanTask?> GetHumanTaskByStepAsync(
        Guid instanceId,
        string stepId,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<HumanTask>> ListHumanTasksAsync(
        Guid instanceId,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<HumanTask>> ListHumanTasksAsync(
        string? status,
        CancellationToken cancellationToken = default);

    Task<bool> TryClaimHumanTaskAsync(
        Guid taskId,
        Guid principalId,
        DateTimeOffset claimedAt,
        CancellationToken cancellationToken = default);

    Task<bool> TryClaimHumanTaskAsync(
        Guid taskId,
        Guid principalId,
        int expectedVersion,
        DateTimeOffset claimedAt,
        CancellationToken cancellationToken = default);

    Task<bool> TryCompleteHumanTaskAsync(
        Guid taskId,
        Guid principalId,
        JsonElement? result,
        DateTimeOffset completedAt,
        CancellationToken cancellationToken = default);

    Task<bool> TryCompleteHumanTaskAsync(
        Guid taskId,
        Guid principalId,
        int expectedVersion,
        JsonElement? result,
        DateTimeOffset completedAt,
        CancellationToken cancellationToken = default);

    Task<bool> TryRejectHumanTaskAsync(
        Guid taskId,
        Guid principalId,
        JsonElement? result,
        DateTimeOffset completedAt,
        CancellationToken cancellationToken = default);

    Task<bool> TryRejectHumanTaskAsync(
        Guid taskId,
        Guid principalId,
        int expectedVersion,
        JsonElement? result,
        DateTimeOffset completedAt,
        CancellationToken cancellationToken = default);

    Task<bool> TryTransferHumanTaskAsync(
        Guid taskId,
        Guid toPrincipalId,
        DateTimeOffset claimedAt,
        CancellationToken cancellationToken = default);

    Task<bool> TryTransferHumanTaskAsync(
        Guid taskId,
        Guid toPrincipalId,
        int expectedVersion,
        DateTimeOffset claimedAt,
        CancellationToken cancellationToken = default);

    Task<bool> TryExpireHumanTaskAsync(
        Guid taskId,
        DateTimeOffset now,
        CancellationToken cancellationToken = default);

    Task<bool> TryCancelHumanTaskAsync(
        Guid taskId,
        DateTimeOffset cancelledAt,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<HumanTask>> ListDueHumanTasksAsync(
        DateTimeOffset now,
        CancellationToken cancellationToken = default);

    Task CreateWaitStateAsync(WaitState waitState, CancellationToken cancellationToken = default);

    Task<WaitState?> GetWaitStateAsync(
        Guid instanceId,
        string stepId,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<WaitState>> ListWaitStatesAsync(
        Guid instanceId,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<WaitState>> ListDueWaitStatesAsync(
        DateTimeOffset now,
        CancellationToken cancellationToken = default);

    Task<bool> TryCompleteWaitStateAsync(
        Guid waitId,
        DateTimeOffset completedAt,
        CancellationToken cancellationToken = default);

    Task<bool> TryExpireWaitStateAsync(
        Guid waitId,
        DateTimeOffset completedAt,
        CancellationToken cancellationToken = default);

    Task<bool> TryCancelWaitStateAsync(
        Guid waitId,
        DateTimeOffset cancelledAt,
        CancellationToken cancellationToken = default);

    Task<WorkflowEventReceipt> ReceiveEventAsync(
        Guid instanceId,
        Guid waitId,
        string stepId,
        string source,
        string eventId,
        JsonElement? payload,
        DateTimeOffset receivedAt,
        CancellationToken cancellationToken = default);

    Task<WorkflowInboxEventRecord?> GetEventAsync(
        Guid eventRecordId,
        CancellationToken cancellationToken = default);

    Task<WorkflowInboxEventRecord?> TryClaimEventAsync(
        Guid eventRecordId,
        string owner,
        DateTimeOffset now,
        DateTimeOffset leaseUntil,
        CancellationToken cancellationToken = default);

    Task<bool> TryCompleteWaitForEventAsync(
        Guid eventRecordId,
        Guid waitId,
        string owner,
        DateTimeOffset completedAt,
        CancellationToken cancellationToken = default);

    Task<bool> TryTransitionEventAsync(
        Guid eventRecordId,
        string owner,
        string fromStatus,
        string toStatus,
        DateTimeOffset updatedAt,
        CancellationToken cancellationToken = default);

    Task<bool> TryCompleteEventAsync(
        Guid eventRecordId,
        string owner,
        DateTimeOffset completedAt,
        CancellationToken cancellationToken = default);

    Task<bool> TryMarkEventForRetryAsync(
        Guid eventRecordId,
        string owner,
        string error,
        DateTimeOffset nextAttemptAt,
        DateTimeOffset updatedAt,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<WorkflowInboxEventRecord>> ListInboxEventsAsync(
        Guid instanceId,
        CancellationToken cancellationToken = default);
}

/// <summary>Server-built command for starting a workflow instance.</summary>
public sealed record WorkflowStartCommand(
    string ApplicationCode,
    string WorkflowId,
    int? Version,
    string? BusinessKey,
    string? TargetEntityId,
    Guid? TargetRecordId,
    JsonElement? Input,
    JsonElement? Context,
    PrincipalContext Principal,
    string? CorrelationId,
    Guid? OperationExecutionId = null);

/// <summary>Workflow instance aggregate with its associated tasks, waits and durable inbox events.</summary>
public sealed record WorkflowInstanceDetail(
    WorkflowInstance Instance,
    IReadOnlyList<HumanTask> HumanTasks,
    IReadOnlyList<WaitState> WaitStates,
    IReadOnlyList<WorkflowInboxEventRecord> ProcessedEvents);

/// <summary>Result of delivering an external event to a waiting workflow step.</summary>
public sealed record WorkflowEventDeliveryResult(
    bool Duplicate,
    bool Advanced,
    string Status,
    WorkflowInstanceDetail Instance);

/// <summary>
/// Workflow runtime: start/pause/resume/cancel, version-locked execution, HumanTask lifecycle
/// and authorization, Timer/Wait/EventWait, timeout processing, event deduplication,
/// compensation/manual recovery and explicit version migration.
/// </summary>
public interface IWorkflowTaskResultProjector
{
    Task<WorkflowInstanceDetail> ProjectInstanceDetailAsync(
        WorkflowInstanceDetail detail,
        PrincipalContext principal,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<HumanTask>> ProjectTasksAsync(
        IReadOnlyList<HumanTask> tasks,
        PrincipalContext principal,
        CancellationToken cancellationToken = default);

    Task<HumanTask> ProjectTaskAsync(
        HumanTask task,
        PrincipalContext principal,
        CancellationToken cancellationToken = default);
}

public interface IWorkflowRuntime
{
    Task<WorkflowInstanceDetail> StartAsync(
        WorkflowStartCommand command,
        CancellationToken cancellationToken = default);

    Task<WorkflowInstanceDetail> ResumeAsync(
        Guid instanceId,
        PrincipalContext principal,
        CancellationToken cancellationToken = default);

    Task<WorkflowInstanceDetail> CancelAsync(
        Guid instanceId,
        PrincipalContext principal,
        CancellationToken cancellationToken = default);

    Task<WorkflowInstanceDetail> GetInstanceAsync(
        Guid instanceId,
        PrincipalContext principal,
        CancellationToken cancellationToken = default);

    Task<WorkflowInstanceDetail> MigrateInstanceAsync(
        Guid instanceId,
        int targetVersion,
        string approvedBy,
        string? approvalNote,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<HumanTask>> ListTasksAsync(
        PrincipalContext principal,
        string? status,
        CancellationToken cancellationToken = default);

    Task<HumanTask> GetTaskAsync(
        Guid taskId,
        PrincipalContext principal,
        CancellationToken cancellationToken = default);

    Task<HumanTask> ClaimTaskAsync(
        Guid taskId,
        PrincipalContext principal,
        CancellationToken cancellationToken = default);

    Task<HumanTask> ClaimTaskAsync(
        Guid taskId,
        PrincipalContext principal,
        int expectedVersion,
        CancellationToken cancellationToken = default);

    Task<WorkflowInstanceDetail> CompleteTaskAsync(
        Guid taskId,
        PrincipalContext principal,
        JsonElement? input,
        CancellationToken cancellationToken = default);

    Task<WorkflowInstanceDetail> CompleteTaskAsync(
        Guid taskId,
        PrincipalContext principal,
        int expectedVersion,
        JsonElement? input,
        CancellationToken cancellationToken = default);

    Task<WorkflowInstanceDetail> RejectTaskAsync(
        Guid taskId,
        PrincipalContext principal,
        string? reason,
        CancellationToken cancellationToken = default);

    Task<WorkflowInstanceDetail> RejectTaskAsync(
        Guid taskId,
        PrincipalContext principal,
        int expectedVersion,
        string? reason,
        CancellationToken cancellationToken = default);

    Task<HumanTask> TransferTaskAsync(
        Guid taskId,
        PrincipalContext principal,
        Guid toPrincipalId,
        CancellationToken cancellationToken = default);

    Task<HumanTask> TransferTaskAsync(
        Guid taskId,
        PrincipalContext principal,
        int expectedVersion,
        Guid toPrincipalId,
        CancellationToken cancellationToken = default);

    Task<int> ProcessDueTimersAsync(
        CancellationToken cancellationToken = default);

    Task<WorkflowEventDeliveryResult> DeliverEventAsync(
        Guid instanceId,
        string stepId,
        string eventId,
        JsonElement? payload,
        CancellationToken cancellationToken = default);
}
