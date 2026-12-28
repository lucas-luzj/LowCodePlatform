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

/// <summary>Persistence record for a processed workflow event (workflow.processed_event).</summary>
public sealed record ProcessedEventRecord(
    Guid Id,
    Guid InstanceId,
    string StepId,
    string EventId,
    DateTimeOffset ProcessedAt);

/// <summary>
/// Persistence abstraction over <c>workflow.instance</c>, <c>workflow.human_task</c>,
/// <c>workflow.wait_state</c> and <c>workflow.processed_event</c>. PostgreSQL is always the
/// source of truth; no instance state is cached in memory by the runtime.
/// </summary>
public interface IWorkflowStore
{
    Task CreateInstanceAsync(WorkflowInstance instance, CancellationToken cancellationToken = default);

    Task<WorkflowInstance?> GetInstanceAsync(Guid instanceId, CancellationToken cancellationToken = default);

    Task UpdateInstanceAsync(WorkflowInstance instance, CancellationToken cancellationToken = default);

    Task CreateHumanTaskAsync(HumanTask task, CancellationToken cancellationToken = default);

    Task<HumanTask?> GetHumanTaskAsync(Guid taskId, CancellationToken cancellationToken = default);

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

    Task<bool> TryCompleteHumanTaskAsync(
        Guid taskId,
        Guid principalId,
        JsonElement? result,
        DateTimeOffset completedAt,
        CancellationToken cancellationToken = default);

    Task<bool> TryRejectHumanTaskAsync(
        Guid taskId,
        Guid principalId,
        JsonElement? result,
        DateTimeOffset completedAt,
        CancellationToken cancellationToken = default);

    Task<bool> TryTransferHumanTaskAsync(
        Guid taskId,
        Guid toPrincipalId,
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

    Task<bool> TryRecordProcessedEventAsync(
        Guid instanceId,
        string stepId,
        string eventId,
        DateTimeOffset processedAt,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<ProcessedEventRecord>> ListProcessedEventsAsync(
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
    string? CorrelationId);

/// <summary>Workflow instance aggregate with its associated tasks, waits and processed events.</summary>
public sealed record WorkflowInstanceDetail(
    WorkflowInstance Instance,
    IReadOnlyList<HumanTask> HumanTasks,
    IReadOnlyList<WaitState> WaitStates,
    IReadOnlyList<ProcessedEventRecord> ProcessedEvents);

/// <summary>Result of delivering an external event to a waiting workflow step.</summary>
public sealed record WorkflowEventDeliveryResult(
    bool Duplicate,
    bool Advanced,
    WorkflowInstanceDetail Instance);

/// <summary>
/// Workflow runtime: start/pause/resume/cancel, version-locked execution, HumanTask lifecycle
/// and authorization, Timer/Wait/EventWait, timeout processing, event deduplication,
/// compensation/manual recovery and explicit version migration.
/// </summary>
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

    Task<WorkflowInstanceDetail> CompleteTaskAsync(
        Guid taskId,
        PrincipalContext principal,
        JsonElement? input,
        CancellationToken cancellationToken = default);

    Task<WorkflowInstanceDetail> RejectTaskAsync(
        Guid taskId,
        PrincipalContext principal,
        string? reason,
        CancellationToken cancellationToken = default);

    Task<HumanTask> TransferTaskAsync(
        Guid taskId,
        PrincipalContext principal,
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
