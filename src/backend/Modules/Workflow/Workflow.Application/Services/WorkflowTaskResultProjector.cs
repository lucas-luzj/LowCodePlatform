using LowCodePlatform.Authorization.Contracts;
using LowCodePlatform.Definition.Application.Abstractions;
using LowCodePlatform.Operation.Application.Abstractions;
using LowCodePlatform.Workflow.Application.Abstractions;
using LowCodePlatform.Workflow.Contracts;

namespace LowCodePlatform.Workflow.Application.Services;

/// <summary>
/// Projects completed task input values through the current A3 read policy before returning
/// workflow details to API callers. Workflow-only values remain workflow data; entity-field
/// values are resolved by their pinned entity version and field policy.
/// </summary>
public sealed class WorkflowTaskResultProjector : IWorkflowTaskResultProjector
{
    private readonly IApplicationRepository _applications;
    private readonly IWorkflowStore _store;
    private readonly IWorkflowActionPort _workflowActionPort;
    private readonly IWorkflowTaskInputAuthorizationPort _taskInputAuthorizationPort;

    public WorkflowTaskResultProjector(
        IApplicationRepository applications,
        IWorkflowStore store,
        IWorkflowActionPort workflowActionPort,
        IWorkflowTaskInputAuthorizationPort taskInputAuthorizationPort)
    {
        _applications = applications ?? throw new ArgumentNullException(nameof(applications));
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _workflowActionPort = workflowActionPort ?? throw new ArgumentNullException(nameof(workflowActionPort));
        _taskInputAuthorizationPort = taskInputAuthorizationPort
            ?? throw new ArgumentNullException(nameof(taskInputAuthorizationPort));
    }

    public async Task<WorkflowInstanceDetail> ProjectInstanceDetailAsync(
        WorkflowInstanceDetail detail,
        PrincipalContext principal,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(detail);
        var tasks = await ProjectTasksAsync(detail.HumanTasks, detail.Instance.ApplicationDbId, principal, cancellationToken)
            .ConfigureAwait(false);
        return detail with { HumanTasks = tasks };
    }

    public async Task<IReadOnlyList<HumanTask>> ProjectTasksAsync(
        IReadOnlyList<HumanTask> tasks,
        PrincipalContext principal,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(tasks);
        ArgumentNullException.ThrowIfNull(principal);
        var projected = new List<HumanTask>(tasks.Count);
        foreach (var task in tasks)
        {
            projected.Add(await ProjectTaskAsync(task, principal, cancellationToken).ConfigureAwait(false));
        }

        return projected;
    }

    public async Task<HumanTask> ProjectTaskAsync(
        HumanTask task,
        PrincipalContext principal,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(task);
        ArgumentNullException.ThrowIfNull(principal);
        if (task.Result is null || task.Result.Value.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined)
            return task;

        var instanceApplicationId = await GetApplicationIdForTaskAsync(task, cancellationToken).ConfigureAwait(false);
        if (instanceApplicationId is not { } applicationId)
            return task with { Result = null };

        var target = await _workflowActionPort.ResolveTaskTargetAsync(
            applicationId,
            task.Id,
            principal,
            cancellationToken).ConfigureAwait(false);
        if (target is null)
            return task with { Result = null };

        if (!(target.InputPropertyBindings ?? []).Any(binding =>
            string.Equals(binding.Kind, "entity_field", StringComparison.Ordinal)))
            return task;

        var application = await _applications.GetByIdAsync(applicationId, cancellationToken).ConfigureAwait(false);
        if (application is null)
            return task with { Result = null };

        var projectedResult = await _taskInputAuthorizationPort.ProjectResultForReadAsync(
            application.ApplicationCode,
            applicationId,
            target,
            task.Result,
            principal,
            cancellationToken).ConfigureAwait(false);
        return task with { Result = projectedResult };
    }

    private async Task<Guid?> GetApplicationIdForTaskAsync(
        HumanTask task,
        CancellationToken cancellationToken)
    {
        var instance = await _store.GetInstanceAsync(task.InstanceId, cancellationToken).ConfigureAwait(false);
        return instance?.ApplicationDbId;
    }
}
