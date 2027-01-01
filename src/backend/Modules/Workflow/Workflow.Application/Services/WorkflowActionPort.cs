using LowCodePlatform.Authorization.Contracts;
using LowCodePlatform.Operation.Application.Abstractions;
using LowCodePlatform.Workflow.Application.Abstractions;

namespace LowCodePlatform.Workflow.Application.Services;

/// <summary>
/// Workflow-side implementation of the Operation-owned action port. It resolves published
/// workflow versions and authorizes task visibility through the existing Workflow runtime.
/// </summary>
public sealed class WorkflowActionPort : IWorkflowActionPort
{
    private readonly IWorkflowDefinitionRepository _definitions;
    private readonly IWorkflowRuntime _runtime;

    public WorkflowActionPort(
        IWorkflowDefinitionRepository definitions,
        IWorkflowRuntime runtime)
    {
        _definitions = definitions ?? throw new ArgumentNullException(nameof(definitions));
        _runtime = runtime ?? throw new ArgumentNullException(nameof(runtime));
    }

    public async Task<bool> IsPublishedWorkflowVersionAsync(
        string applicationCode,
        string workflowId,
        int workflowVersion,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(applicationCode)
            || string.IsNullOrWhiteSpace(workflowId)
            || workflowVersion < 1)
        {
            return false;
        }

        var record = await _definitions.GetPublishedAsync(
            applicationCode,
            workflowId,
            workflowVersion,
            cancellationToken).ConfigureAwait(false);
        return record?.Document is not null;
    }

    public async Task<WorkflowTaskAuthorizationTarget?> ResolveTaskTargetAsync(
        Guid applicationId,
        Guid taskId,
        PrincipalContext principal,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(principal);
        var task = await _runtime.GetTaskAsync(taskId, principal, cancellationToken).ConfigureAwait(false);
        var detail = await _runtime.GetInstanceAsync(task.InstanceId, principal, cancellationToken).ConfigureAwait(false);
        var instance = detail.Instance;
        if (instance.ApplicationDbId != applicationId)
        {
            return null;
        }

        return new WorkflowTaskAuthorizationTarget(
            instance.ApplicationDbId,
            instance.Id,
            task.Id,
            instance.WorkflowId,
            instance.WorkflowVersion,
            instance.TargetEntityId,
            instance.TargetRecordId,
            task.Version);
    }
}
