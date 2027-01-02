using System.Text.Json;
using LowCodePlatform.Authorization.Contracts;
using LowCodePlatform.Operation.Contracts;
using LowCodePlatform.Operation.Application.Abstractions;
using LowCodePlatform.Definition.Application.Abstractions;
using LowCodePlatform.Workflow.Application.Abstractions;
using LowCodePlatform.Workflow.Contracts;

namespace LowCodePlatform.Workflow.Application.Services;

/// <summary>
/// Workflow-side implementation of the Operation-owned action port. It resolves published
/// workflow versions and resolves task authorization targets from the Workflow store without
/// depending on IWorkflowRuntime (which itself depends on OperationRuntime). Task actions use
/// the same task-candidate visibility rule as WorkflowRuntime; instance-owner/manager access is
/// not an additional prerequisite for a candidate authorized to act on the task.
/// </summary>
public sealed class WorkflowActionPort : IWorkflowActionPort
{
    private readonly IWorkflowDefinitionRepository _definitions;
    private readonly IWorkflowStore _store;
    private readonly IApplicationRepository _applications;

    public WorkflowActionPort(
        IWorkflowDefinitionRepository definitions,
        IWorkflowStore store,
        IApplicationRepository applications)
    {
        _definitions = definitions ?? throw new ArgumentNullException(nameof(definitions));
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _applications = applications ?? throw new ArgumentNullException(nameof(applications));
    }

    public async Task<int?> ResolvePublishedWorkflowVersionAsync(
        Guid applicationId,
        string applicationCode,
        string workflowId,
        int? requestedVersion,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(applicationCode)
            || string.IsNullOrWhiteSpace(workflowId)
            || requestedVersion is < 1)
        {
            return null;
        }

        var application = await _applications.GetByIdAsync(applicationId, cancellationToken).ConfigureAwait(false);
        if (application is null
            || !string.Equals(application.ApplicationCode, applicationCode, StringComparison.Ordinal))
            return null;

        var record = await _definitions.GetPublishedByApplicationIdAsync(
            applicationId,
            workflowId,
            requestedVersion,
            cancellationToken).ConfigureAwait(false);
        return record?.Document is null || record.ApplicationDbId != applicationId
            ? null
            : record.Version;
    }

    public async Task<WorkflowTaskAuthorizationTarget?> ResolveTaskTargetAsync(
        Guid applicationId,
        Guid taskId,
        PrincipalContext principal,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(principal);
        var task = await _store.GetHumanTaskAsync(taskId, cancellationToken).ConfigureAwait(false);
        if (task is null || !WorkflowRuntime.IsTaskVisibleTo(principal, task))
            return null;

        var instance = await _store.GetInstanceAsync(task.InstanceId, cancellationToken).ConfigureAwait(false);
        if (instance is null || instance.ApplicationDbId != applicationId)
            return null;

        var definitionRecord = await _definitions.GetPublishedByApplicationIdAsync(
            applicationId,
            instance.WorkflowId,
            instance.WorkflowVersion,
            cancellationToken).ConfigureAwait(false);
        if (definitionRecord?.Document is null)
            return null;

        var taskStep = definitionRecord.Document.Steps?
            .SingleOrDefault(step => string.Equals(step.StepId, task.StepId, StringComparison.Ordinal));
        if (taskStep is null
            || !string.Equals(taskStep.Type, WorkflowContractConstants.StepTypeHumanTask, StringComparison.Ordinal)
            || taskStep.Task is null
            || !SchemasEqual(task.InputSchema, taskStep.Task.InputSchema))
        {
            return null;
        }

        var inputBindings = (taskStep.Task.InputPropertyBindings ?? [])
            .Select(binding => new OperationWorkflowTaskInputPropertyBinding
            {
                PropertyName = binding.PropertyName,
                Kind = binding.Kind,
                EntityId = binding.EntityId,
                FieldId = binding.FieldId,
                EntityDefinitionVersion = binding.EntityDefinitionVersion,
                Usage = binding.Usage
            })
            .ToArray();

        return new WorkflowTaskAuthorizationTarget(
            instance.ApplicationDbId,
            instance.Id,
            task.Id,
            instance.WorkflowId,
            instance.WorkflowVersion,
            instance.TargetEntityId,
            instance.TargetRecordId,
            task.Version,
            task.InputSchema,
            inputBindings);
    }

    private static bool SchemasEqual(JsonElement? left, JsonElement? right)
    {
        if (left is null || right is null)
            return left is null && right is null;
        return JsonElement.DeepEquals(left.Value, right.Value);
    }
}
