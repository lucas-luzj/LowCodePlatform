namespace LowCodePlatform.Workflow.Contracts;

public static class WorkflowContractConstants
{
    public const string ContractRevision = "workflow-contract/1.0.0";
    public const string SchemaVersion = "1.0.0";

    // Workflow definition lifecycle (workflow.definition.status).
    public const string LifecycleDraft = "draft";
    public const string LifecyclePublished = "published";
    public const string LifecycleDeprecated = "deprecated";

    // Workflow instance statuses (workflow.instance.status).
    public const string InstanceStatusRunning = "Running";
    public const string InstanceStatusWaiting = "Waiting";
    public const string InstanceStatusCompleted = "Completed";
    public const string InstanceStatusRejected = "Rejected";
    public const string InstanceStatusCancelled = "Cancelled";
    public const string InstanceStatusFailed = "Failed";
    public const string InstanceStatusManualRecovery = "ManualRecovery";

    // Workflow step types.
    public const string StepTypeOperation = "operation";
    public const string StepTypeHumanTask = "human_task";
    public const string StepTypeTimer = "timer";
    public const string StepTypeEventWait = "event_wait";
    public const string StepTypeEnd = "end";

    // HumanTask statuses (workflow.human_task.status).
    public const string TaskStatusPending = "Pending";
    public const string TaskStatusClaimed = "Claimed";
    public const string TaskStatusCompleted = "Completed";
    public const string TaskStatusRejected = "Rejected";
    public const string TaskStatusCancelled = "Cancelled";
    public const string TaskStatusExpired = "Expired";

    // Wait state types (workflow.wait_state.wait_type).
    public const string WaitTypeTimer = "timer";
    public const string WaitTypeEvent = "event";

    // Wait state statuses (workflow.wait_state.status).
    public const string WaitStatusWaiting = "Waiting";
    public const string WaitStatusCompleted = "Completed";
    public const string WaitStatusExpired = "Expired";
    public const string WaitStatusCancelled = "Cancelled";

    // Durable event inbox statuses (workflow.event_inbox.status).
    public const string EventInboxStatusReceived = "Received";
    public const string EventInboxStatusProcessing = "Processing";
    public const string EventInboxStatusWaitUpdated = "WaitUpdated";
    public const string EventInboxStatusAdvancing = "Advancing";
    public const string EventInboxStatusRetry = "Retry";
    public const string EventInboxStatusCompleted = "Completed";

    public const int DefaultTaskPriority = 100;

    public static readonly IReadOnlyList<string> InstanceStatuses =
    [
        InstanceStatusRunning,
        InstanceStatusWaiting,
        InstanceStatusCompleted,
        InstanceStatusRejected,
        InstanceStatusCancelled,
        InstanceStatusFailed,
        InstanceStatusManualRecovery
    ];

    public static readonly IReadOnlyList<string> StepTypes =
    [
        StepTypeOperation,
        StepTypeHumanTask,
        StepTypeTimer,
        StepTypeEventWait,
        StepTypeEnd
    ];

    public static readonly IReadOnlyList<string> TaskStatuses =
    [
        TaskStatusPending,
        TaskStatusClaimed,
        TaskStatusCompleted,
        TaskStatusRejected,
        TaskStatusCancelled,
        TaskStatusExpired
    ];

    public static readonly IReadOnlyList<string> WaitStatuses =
    [
        WaitStatusWaiting,
        WaitStatusCompleted,
        WaitStatusExpired,
        WaitStatusCancelled
    ];

    public static readonly IReadOnlyList<string> EventInboxStatuses =
    [
        EventInboxStatusReceived,
        EventInboxStatusProcessing,
        EventInboxStatusWaitUpdated,
        EventInboxStatusAdvancing,
        EventInboxStatusRetry,
        EventInboxStatusCompleted
    ];
}
