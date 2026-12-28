using LowCodePlatform.Workflow.Contracts;

namespace LowCodePlatform.Workflow.Domain;

/// <summary>
/// Workflow runtime state machines: workflow instance, HumanTask and WaitState. Illegal
/// transitions always throw WORKFLOW_*_TRANSITION_INVALID. Instances pin the definition version
/// they started with; version migration must be explicit and approved.
/// </summary>
public static class WorkflowStateMachine
{
    private static readonly IReadOnlyDictionary<string, IReadOnlyList<string>> InstanceTransitions =
        new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal)
        {
            [WorkflowContractConstants.InstanceStatusRunning] =
            [
                WorkflowContractConstants.InstanceStatusWaiting,
                WorkflowContractConstants.InstanceStatusCompleted,
                WorkflowContractConstants.InstanceStatusRejected,
                WorkflowContractConstants.InstanceStatusCancelled,
                WorkflowContractConstants.InstanceStatusFailed
            ],
            [WorkflowContractConstants.InstanceStatusWaiting] =
            [
                WorkflowContractConstants.InstanceStatusRunning,
                WorkflowContractConstants.InstanceStatusCompleted,
                WorkflowContractConstants.InstanceStatusRejected,
                WorkflowContractConstants.InstanceStatusCancelled,
                WorkflowContractConstants.InstanceStatusFailed
            ],
            [WorkflowContractConstants.InstanceStatusFailed] =
            [
                WorkflowContractConstants.InstanceStatusManualRecovery,
                WorkflowContractConstants.InstanceStatusCancelled
            ],
            [WorkflowContractConstants.InstanceStatusManualRecovery] =
            [
                WorkflowContractConstants.InstanceStatusRunning,
                WorkflowContractConstants.InstanceStatusCompleted,
                WorkflowContractConstants.InstanceStatusRejected,
                WorkflowContractConstants.InstanceStatusCancelled,
                WorkflowContractConstants.InstanceStatusFailed
            ],
            [WorkflowContractConstants.InstanceStatusCompleted] = [],
            [WorkflowContractConstants.InstanceStatusRejected] = [],
            [WorkflowContractConstants.InstanceStatusCancelled] = []
        };

    private static readonly IReadOnlyDictionary<string, IReadOnlyList<string>> TaskTransitions =
        new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal)
        {
            [WorkflowContractConstants.TaskStatusPending] =
            [
                WorkflowContractConstants.TaskStatusClaimed,
                WorkflowContractConstants.TaskStatusCompleted,
                WorkflowContractConstants.TaskStatusRejected,
                WorkflowContractConstants.TaskStatusCancelled,
                WorkflowContractConstants.TaskStatusExpired
            ],
            [WorkflowContractConstants.TaskStatusClaimed] =
            [
                WorkflowContractConstants.TaskStatusPending,
                WorkflowContractConstants.TaskStatusCompleted,
                WorkflowContractConstants.TaskStatusRejected,
                WorkflowContractConstants.TaskStatusCancelled,
                WorkflowContractConstants.TaskStatusExpired
            ],
            [WorkflowContractConstants.TaskStatusCompleted] = [],
            [WorkflowContractConstants.TaskStatusRejected] = [],
            [WorkflowContractConstants.TaskStatusCancelled] = [],
            [WorkflowContractConstants.TaskStatusExpired] = []
        };

    private static readonly IReadOnlyDictionary<string, IReadOnlyList<string>> WaitTransitions =
        new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal)
        {
            [WorkflowContractConstants.WaitStatusWaiting] =
            [
                WorkflowContractConstants.WaitStatusCompleted,
                WorkflowContractConstants.WaitStatusExpired,
                WorkflowContractConstants.WaitStatusCancelled
            ],
            [WorkflowContractConstants.WaitStatusCompleted] = [],
            [WorkflowContractConstants.WaitStatusExpired] = [],
            [WorkflowContractConstants.WaitStatusCancelled] = []
        };

    public static bool IsKnownInstanceStatus(string status) => InstanceTransitions.ContainsKey(status);

    public static IReadOnlyList<string> GetAllowedInstanceTransitions(string from) =>
        InstanceTransitions.TryGetValue(from, out var targets) ? targets : [];

    public static bool CanTransitionInstance(string from, string to) =>
        InstanceTransitions.TryGetValue(from, out var targets) && targets.Contains(to, StringComparer.Ordinal);

    public static string EnsureInstanceTransition(string from, string to)
    {
        if (!CanTransitionInstance(from, to))
        {
            throw WorkflowException.TransitionError(
                WorkflowErrorCodes.InstanceTransitionInvalid,
                $"Workflow instance transition '{from}' -> '{to}' is not allowed.");
        }

        return to;
    }

    public static bool IsTerminalInstanceStatus(string status) =>
        status is WorkflowContractConstants.InstanceStatusCompleted
            or WorkflowContractConstants.InstanceStatusRejected
            or WorkflowContractConstants.InstanceStatusCancelled;

    public static bool IsKnownTaskStatus(string status) => TaskTransitions.ContainsKey(status);

    public static IReadOnlyList<string> GetAllowedTaskTransitions(string from) =>
        TaskTransitions.TryGetValue(from, out var targets) ? targets : [];

    public static bool CanTransitionTask(string from, string to) =>
        TaskTransitions.TryGetValue(from, out var targets) && targets.Contains(to, StringComparer.Ordinal);

    public static string EnsureTaskTransition(string from, string to)
    {
        if (!CanTransitionTask(from, to))
        {
            throw WorkflowException.TransitionError(
                WorkflowErrorCodes.TaskTransitionInvalid,
                $"HumanTask transition '{from}' -> '{to}' is not allowed.");
        }

        return to;
    }

    public static bool IsTerminalTaskStatus(string status) =>
        status is WorkflowContractConstants.TaskStatusCompleted
            or WorkflowContractConstants.TaskStatusRejected
            or WorkflowContractConstants.TaskStatusCancelled
            or WorkflowContractConstants.TaskStatusExpired;

    public static IReadOnlyList<string> GetAllowedWaitTransitions(string from) =>
        WaitTransitions.TryGetValue(from, out var targets) ? targets : [];

    public static bool CanTransitionWait(string from, string to) =>
        WaitTransitions.TryGetValue(from, out var targets) && targets.Contains(to, StringComparer.Ordinal);

    public static string EnsureWaitTransition(string from, string to)
    {
        if (!CanTransitionWait(from, to))
        {
            throw WorkflowException.TransitionError(
                WorkflowErrorCodes.WaitTransitionInvalid,
                $"Wait state transition '{from}' -> '{to}' is not allowed.");
        }

        return to;
    }
}

/// <summary>Version lock captured by a workflow instance when it starts.</summary>
public sealed record WorkflowVersionLock(string WorkflowId, int Version)
{
    public static WorkflowVersionLock FromDefinition(WorkflowDefinitionDocument definition)
    {
        ArgumentNullException.ThrowIfNull(definition);
        if (string.IsNullOrWhiteSpace(definition.WorkflowId) || definition.Version < 1)
        {
            throw new WorkflowException(
                WorkflowErrorCodes.DefinitionInvalid,
                "Workflow definition must have a workflow_id and version >= 1.");
        }

        return new WorkflowVersionLock(definition.WorkflowId, definition.Version);
    }
}

/// <summary>
/// Version locking semantics: running instances keep executing the exact definition version they
/// started with; publishing a new version never changes behavior automatically, and migration is
/// only allowed when explicitly approved and verified compatible.
/// </summary>
public static class WorkflowVersionPolicy
{
    public static WorkflowVersionLock LockOnStart(WorkflowDefinitionDocument definition) =>
        WorkflowVersionLock.FromDefinition(definition);

    public static void EnsureDefinitionMatchesInstance(WorkflowInstance instance, WorkflowDefinitionDocument definition)
    {
        ArgumentNullException.ThrowIfNull(instance);
        ArgumentNullException.ThrowIfNull(definition);

        if (!string.Equals(instance.WorkflowId, definition.WorkflowId, StringComparison.Ordinal)
            || instance.WorkflowVersion != definition.Version)
        {
            throw new WorkflowException(
                WorkflowErrorCodes.VersionMismatch,
                $"Instance locks workflow '{instance.WorkflowId}' version {instance.WorkflowVersion}, but definition is '{definition.WorkflowId}' version {definition.Version}.");
        }
    }

    public static void EnsureMigrationAllowed(bool explicitlyApproved, bool compatible, string? reason = null)
    {
        if (!explicitlyApproved)
        {
            throw new WorkflowException(
                WorkflowErrorCodes.MigrationNotApproved,
                "Workflow definition version migration requires explicit approval.");
        }

        if (!compatible)
        {
            throw new WorkflowException(
                WorkflowErrorCodes.MigrationIncompatible,
                string.IsNullOrWhiteSpace(reason)
                    ? "Workflow definition version migration is not compatible with the running instance."
                    : reason);
        }
    }
}
