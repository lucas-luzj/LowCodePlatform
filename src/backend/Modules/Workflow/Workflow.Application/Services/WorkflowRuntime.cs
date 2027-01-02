using System.Text.Json;
using System.Text.Json.Nodes;
using LowCodePlatform.Authorization.Application.Abstractions;
using LowCodePlatform.Authorization.Contracts;
using LowCodePlatform.Definition.Application.Abstractions;
using LowCodePlatform.Operation.Application.Abstractions;
using LowCodePlatform.Operation.Contracts;
using LowCodePlatform.Workflow.Application.Abstractions;
using LowCodePlatform.Workflow.Contracts;
using LowCodePlatform.Workflow.Domain;

namespace LowCodePlatform.Workflow.Application.Services;

/// <summary>
/// Database-backed workflow runtime. Every advancement reloads the instance and the exact
/// locked definition version from persistence, so restarts never lose timer/wait/event state.
/// </summary>
public sealed class WorkflowRuntime : IWorkflowRuntime
{
    private const int MaxStepIterations = 1000;

    private readonly IWorkflowDefinitionRepository _definitions;
    private readonly IApplicationRepository _applications;
    private readonly IWorkflowStore _store;
    private readonly IOperationRuntime _operations;
    private readonly IOperationDefinitionRepository _operationDefinitions;
    private readonly IPrincipalDirectory _principalDirectory;
    private readonly IApplicationAccessEvaluator _applicationAccessEvaluator;
    private readonly TimeProvider _timeProvider;
    private readonly IWorkflowEventFaultInjector _eventFaultInjector;

    public WorkflowRuntime(
        IWorkflowDefinitionRepository definitions,
        IApplicationRepository applications,
        IWorkflowStore store,
        IOperationRuntime operations,
        IOperationDefinitionRepository operationDefinitions,
        IPrincipalDirectory principalDirectory,
        IApplicationAccessEvaluator applicationAccessEvaluator,
        TimeProvider timeProvider,
        IWorkflowEventFaultInjector eventFaultInjector)
    {
        _definitions = definitions ?? throw new ArgumentNullException(nameof(definitions));
        _applications = applications ?? throw new ArgumentNullException(nameof(applications));
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _operations = operations ?? throw new ArgumentNullException(nameof(operations));
        _operationDefinitions = operationDefinitions ?? throw new ArgumentNullException(nameof(operationDefinitions));
        _principalDirectory = principalDirectory ?? throw new ArgumentNullException(nameof(principalDirectory));
        _applicationAccessEvaluator = applicationAccessEvaluator
            ?? throw new ArgumentNullException(nameof(applicationAccessEvaluator));
        _timeProvider = timeProvider ?? throw new ArgumentNullException(nameof(timeProvider));
        _eventFaultInjector = eventFaultInjector ?? throw new ArgumentNullException(nameof(eventFaultInjector));
    }

    public async Task<WorkflowInstanceDetail> StartAsync(
        WorkflowStartCommand command,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        EnsureBusinessPrincipal(command.Principal);

        if (string.IsNullOrWhiteSpace(command.ApplicationCode) || string.IsNullOrWhiteSpace(command.WorkflowId))
        {
            throw new WorkflowException(
                WorkflowErrorCodes.InvalidRequest,
                "application_code and workflow_id are required.",
                400);
        }

        var applicationCode = command.ApplicationCode.Trim();
        var workflowId = command.WorkflowId.Trim();
        await EnsureApplicationRuntimeAccessByCodeAsync(command.Principal, applicationCode, cancellationToken).ConfigureAwait(false);
        var applicationRecord = await _applications.GetByCodeAsync(applicationCode, cancellationToken).ConfigureAwait(false)
            ?? throw new WorkflowException(WorkflowErrorCodes.DefinitionNotFound, "Application was not found.", 404);

        if (command.OperationExecutionId is not null && command.Version is null)
        {
            throw new WorkflowException(
                WorkflowErrorCodes.InvalidRequest,
                "Operation-triggered workflow starts require an exact workflow version.",
                400);
        }

        if (command.OperationExecutionId is { } existingExecutionId)
        {
            var existing = await _store.GetInstanceByOperationExecutionIdAsync(
                existingExecutionId,
                cancellationToken).ConfigureAwait(false);
            if (existing is not null)
            {
                EnsureSameOperationStart(existing, command, applicationRecord.Id, workflowId);
                return await GetInstanceAsync(existing.Id, command.Principal, cancellationToken).ConfigureAwait(false);
            }
        }

        var record = await _definitions
            .GetPublishedAsync(applicationCode, workflowId, command.Version, cancellationToken)
            .ConfigureAwait(false);
        if (record?.Document is null)
        {
            throw new WorkflowException(
                WorkflowErrorCodes.DefinitionNotFound,
                $"Published workflow '{workflowId}' was not found in application '{applicationCode}'.",
                404);
        }

        var definition = record.Document;
        WorkflowDefinitionValidator.EnsureValid(definition);
        var versionLock = WorkflowVersionPolicy.LockOnStart(definition);
        var now = _timeProvider.GetUtcNow();
        var correlationId = string.IsNullOrWhiteSpace(command.CorrelationId)
            ? Guid.NewGuid().ToString("N")
            : command.CorrelationId.Trim();

        var context = new WorkflowContext(command.Context);
        if (command.Input is { } input && input.ValueKind is not (JsonValueKind.Undefined or JsonValueKind.Null))
        {
            context.Set("input", JsonNode.Parse(input.GetRawText()));
        }

        context.SetMetadata("application_code", applicationCode);
        context.SetMetadata("workflow_id", versionLock.WorkflowId);
        context.SetMetadata("workflow_version", versionLock.Version);
        context.SetMetadata("principal_id", command.Principal.PrincipalId.ToString("D"));
        context.SetMetadata(
            "active_department_id",
            command.Principal.ActiveDepartmentId?.ToString("D"));
        context.SetMetadata("correlation_id", correlationId);
        context.SetMetadata("target_entity_id", command.TargetEntityId);
        context.SetMetadata("target_record_id", command.TargetRecordId?.ToString("D"));
        context.SetMetadata("started_at", now.ToString("O"));

        var instance = new WorkflowInstance
        {
            Id = Guid.NewGuid(),
            ApplicationDbId = record.ApplicationDbId,
            WorkflowId = versionLock.WorkflowId,
            WorkflowVersion = versionLock.Version,
            BusinessKey = command.BusinessKey,
            OperationExecutionId = command.OperationExecutionId,
            TargetEntityId = command.TargetEntityId,
            TargetRecordId = command.TargetRecordId,
            Status = WorkflowContractConstants.InstanceStatusRunning,
            CurrentStepId = null,
            Context = context.ToElement(),
            PrincipalId = command.Principal.PrincipalId,
            ActiveDepartmentId = command.Principal.ActiveDepartmentId,
            CorrelationId = correlationId,
            CreatedAt = now,
            UpdatedAt = now,
            CompletedAt = null
        };
        var entryStepId = ResolveEntryStepId(definition);
        return await _store.ExecuteWithInstanceLockAsync(
                instance.Id,
                async token =>
                {
                    if (command.OperationExecutionId is null)
                    {
                        await _store.CreateInstanceAsync(instance, token).ConfigureAwait(false);
                    }
                    else
                    {
                        var created = await _store.TryCreateInstanceAsync(instance, token).ConfigureAwait(false);
                        if (!created)
                        {
                            var existing = await _store.GetInstanceByOperationExecutionIdAsync(
                                command.OperationExecutionId.Value,
                                token).ConfigureAwait(false)
                                ?? throw new WorkflowException(
                                    WorkflowErrorCodes.Failed,
                                    "The idempotent workflow acceptance record could not be loaded.",
                                    500);
                            EnsureSameOperationStart(existing, command, applicationRecord.Id, workflowId);
                            return await GetInstanceAsync(existing.Id, command.Principal, token).ConfigureAwait(false);
                        }
                    }

                    return await ContinueAsync(
                        instance,
                        definition,
                        entryStepId,
                        command.Principal,
                        token).ConfigureAwait(false);
                },
                cancellationToken)
            .ConfigureAwait(false);
    }

    private static void EnsureSameOperationStart(
        WorkflowInstance existing,
        WorkflowStartCommand command,
        Guid applicationId,
        string workflowId)
    {
        if (existing.ApplicationDbId != applicationId
            || !string.Equals(existing.WorkflowId, workflowId, StringComparison.Ordinal)
            || command.Version != existing.WorkflowVersion
            || existing.PrincipalId != command.Principal.PrincipalId
            || !string.Equals(existing.BusinessKey, command.BusinessKey, StringComparison.Ordinal)
            || existing.TargetRecordId != command.TargetRecordId
            || !string.Equals(existing.TargetEntityId, command.TargetEntityId, StringComparison.Ordinal))
        {
            throw new WorkflowException(
                WorkflowErrorCodes.IdempotencyConflict,
                "The operation execution id is already bound to a different workflow start request.",
                409);
        }
    }

    public async Task<WorkflowInstanceDetail> ResumeAsync(
        Guid instanceId,
        PrincipalContext principal,
        CancellationToken cancellationToken = default)
    {
        EnsureBusinessPrincipal(principal);
        var instance = await _store.GetInstanceAsync(instanceId, cancellationToken).ConfigureAwait(false)
            ?? throw InstanceNotFound(instanceId);
        EnsureInstanceAccess(principal, instance);
        await EnsureApplicationRuntimeAccessByIdAsync(principal, instance.ApplicationDbId, cancellationToken).ConfigureAwait(false);
        return await _store.ExecuteWithInstanceLockAsync(
                instanceId,
                token => ResumeCoreAsync(instanceId, principal, token),
                cancellationToken)
            .ConfigureAwait(false);
    }

    private async Task<WorkflowInstanceDetail> ResumeCoreAsync(
        Guid instanceId,
        PrincipalContext principal,
        CancellationToken cancellationToken)
    {
        var instance = await _store.GetInstanceAsync(instanceId, cancellationToken).ConfigureAwait(false)
            ?? throw InstanceNotFound(instanceId);
        EnsureInstanceAccess(principal, instance);

        foreach (var pendingEvent in await _store
                     .ListInboxEventsAsync(instance.Id, cancellationToken)
                     .ConfigureAwait(false))
        {
            if (string.Equals(
                    pendingEvent.Status,
                    WorkflowContractConstants.EventInboxStatusCompleted,
                    StringComparison.Ordinal))
            {
                continue;
            }

            var eventWait = await _store
                .GetWaitStateAsync(instance.Id, pendingEvent.StepId, cancellationToken)
                .ConfigureAwait(false)
                ?? throw new WorkflowException(
                    WorkflowErrorCodes.WaitTransitionInvalid,
                    $"The durable event inbox record '{pendingEvent.Id:D}' has no matching wait state.",
                    409);
            if (pendingEvent.WaitId != eventWait.Id)
            {
                throw new WorkflowException(
                    WorkflowErrorCodes.Failed,
                    $"The durable event inbox record '{pendingEvent.Id:D}' does not match its wait state.",
                    500);
            }

            var recovered = await ProcessEventAsync(
                instance,
                eventWait,
                pendingEvent,
                actingPrincipal: null,
                cancellationToken).ConfigureAwait(false);
            return recovered.Instance;
        }

        if (WorkflowStateMachine.IsTerminalInstanceStatus(instance.Status)
            || string.Equals(instance.Status, WorkflowContractConstants.InstanceStatusFailed, StringComparison.Ordinal))
        {
            throw new WorkflowException(
                WorkflowErrorCodes.InstanceTransitionInvalid,
                $"Workflow instance in status '{instance.Status}' cannot be resumed.",
                409);
        }

        var definition = await LoadLockedDefinitionAsync(instance, cancellationToken).ConfigureAwait(false);
        var entryStepId = ResolveEntryStepId(definition);

        if (string.Equals(instance.Status, WorkflowContractConstants.InstanceStatusWaiting, StringComparison.Ordinal)
            && !string.IsNullOrWhiteSpace(instance.CurrentStepId)
            && definition.Steps.FirstOrDefault(step => step.StepId == instance.CurrentStepId) is { } waitingStep)
        {
            if (string.Equals(waitingStep.Type, WorkflowContractConstants.StepTypeHumanTask, StringComparison.Ordinal))
            {
                var task = await _store
                    .GetHumanTaskByStepAsync(instance.Id, waitingStep.StepId, cancellationToken)
                    .ConfigureAwait(false);
                if (task is null || !WorkflowStateMachine.IsTerminalTaskStatus(task.Status))
                {
                    return await BuildDetailAsync(instance, cancellationToken).ConfigureAwait(false);
                }

                return await AdvanceAfterTaskAsync(instance, definition, task, principal, cancellationToken)
                    .ConfigureAwait(false);
            }

            if (string.Equals(waitingStep.Type, WorkflowContractConstants.StepTypeTimer, StringComparison.Ordinal)
                || string.Equals(waitingStep.Type, WorkflowContractConstants.StepTypeEventWait, StringComparison.Ordinal))
            {
                var wait = await _store
                    .GetWaitStateAsync(instance.Id, waitingStep.StepId, cancellationToken)
                    .ConfigureAwait(false);
                if (wait is null || string.Equals(wait.Status, WorkflowContractConstants.WaitStatusWaiting, StringComparison.Ordinal))
                {
                    return await BuildDetailAsync(instance, cancellationToken).ConfigureAwait(false);
                }

                return await AdvanceAfterWaitAsync(instance, definition, wait, null, null, principal, cancellationToken)
                    .ConfigureAwait(false);
            }
        }

        var startStepId = string.IsNullOrWhiteSpace(instance.CurrentStepId)
            ? entryStepId
            : instance.CurrentStepId;
        return await ContinueAsync(instance, definition, startStepId, principal, cancellationToken)
            .ConfigureAwait(false);
    }

    public async Task<WorkflowInstanceDetail> CancelAsync(
        Guid instanceId,
        PrincipalContext principal,
        CancellationToken cancellationToken = default)
    {
        EnsureBusinessPrincipal(principal);
        var instance = await _store.GetInstanceAsync(instanceId, cancellationToken).ConfigureAwait(false)
            ?? throw InstanceNotFound(instanceId);
        EnsureInstanceAccess(principal, instance);
        await EnsureApplicationRuntimeAccessByIdAsync(principal, instance.ApplicationDbId, cancellationToken).ConfigureAwait(false);
        return await _store.ExecuteWithInstanceLockAsync(
                instanceId,
                token => CancelCoreAsync(instanceId, principal, token),
                cancellationToken)
            .ConfigureAwait(false);
    }

    private async Task<WorkflowInstanceDetail> CancelCoreAsync(
        Guid instanceId,
        PrincipalContext principal,
        CancellationToken cancellationToken)
    {
        var instance = await _store.GetInstanceAsync(instanceId, cancellationToken).ConfigureAwait(false)
            ?? throw InstanceNotFound(instanceId);
        EnsureInstanceAccess(principal, instance);

        if (WorkflowStateMachine.IsTerminalInstanceStatus(instance.Status))
        {
            throw new WorkflowException(
                WorkflowErrorCodes.InstanceTransitionInvalid,
                $"Workflow instance in terminal status '{instance.Status}' cannot be cancelled.",
                409);
        }

        var now = _timeProvider.GetUtcNow();
        foreach (var task in await _store.ListHumanTasksAsync(instance.Id, cancellationToken).ConfigureAwait(false))
        {
            if (task.Status is WorkflowContractConstants.TaskStatusPending or WorkflowContractConstants.TaskStatusClaimed)
            {
                await _store.TryCancelHumanTaskAsync(task.Id, now, cancellationToken).ConfigureAwait(false);
            }
        }

        foreach (var wait in await _store.ListWaitStatesAsync(instance.Id, cancellationToken).ConfigureAwait(false))
        {
            if (string.Equals(wait.Status, WorkflowContractConstants.WaitStatusWaiting, StringComparison.Ordinal))
            {
                await _store.TryCancelWaitStateAsync(wait.Id, now, cancellationToken).ConfigureAwait(false);
            }
        }

        var context = new WorkflowContext(instance.Context);
        context.RecordCancellation(principal.PrincipalId, now);
        var cancelled = await SetInstanceAsync(
            instance with { Context = context.ToElement() },
            WorkflowContractConstants.InstanceStatusCancelled,
            instance.CurrentStepId,
            now,
            context.ToElement(),
            now,
            cancellationToken).ConfigureAwait(false);
        return await BuildDetailAsync(cancelled, cancellationToken).ConfigureAwait(false);
    }

    public async Task<WorkflowInstanceDetail> GetInstanceAsync(
        Guid instanceId,
        PrincipalContext principal,
        CancellationToken cancellationToken = default)
    {
        EnsureBusinessPrincipal(principal);
        var instance = await _store.GetInstanceAsync(instanceId, cancellationToken).ConfigureAwait(false)
            ?? throw InstanceNotFound(instanceId);
        await EnsureApplicationRuntimeAccessByIdAsync(principal, instance.ApplicationDbId, cancellationToken).ConfigureAwait(false);
        await EnsureInstanceReadAccessAsync(principal, instance, cancellationToken).ConfigureAwait(false);
        return await BuildDetailAsync(instance, cancellationToken).ConfigureAwait(false);
    }

    public async Task<WorkflowInstanceDetail> MigrateInstanceAsync(
        Guid instanceId,
        int targetVersion,
        string approvedBy,
        string? approvalNote,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(approvedBy))
        {
            WorkflowVersionPolicy.EnsureMigrationAllowed(explicitlyApproved: false, compatible: true);
        }

        var instance = await _store.GetInstanceAsync(instanceId, cancellationToken).ConfigureAwait(false)
            ?? throw InstanceNotFound(instanceId);

        if (WorkflowStateMachine.IsTerminalInstanceStatus(instance.Status))
        {
            throw new WorkflowException(
                WorkflowErrorCodes.InstanceTransitionInvalid,
                $"Workflow instance in terminal status '{instance.Status}' cannot be migrated.",
                409);
        }

        if (targetVersion == instance.WorkflowVersion)
        {
            return await BuildDetailAsync(instance, cancellationToken).ConfigureAwait(false);
        }

        var compatible = targetVersion > instance.WorkflowVersion;
        string? reason = compatible
            ? null
            : $"Target version {targetVersion} must be newer than the locked version {instance.WorkflowVersion}.";

        WorkflowDefinitionDocument? targetDefinition = null;
        if (compatible)
        {
            var targetRecord = await _definitions
                .GetPublishedByApplicationIdAsync(instance.ApplicationDbId, instance.WorkflowId, targetVersion, cancellationToken)
                .ConfigureAwait(false);
            if (targetRecord?.Document is null)
            {
                compatible = false;
                reason = $"Target workflow version {targetVersion} is not published.";
            }
            else
            {
                targetDefinition = targetRecord.Document;
                try
                {
                    WorkflowDefinitionValidator.EnsureValid(targetDefinition);
                }
                catch (WorkflowException exception)
                {
                    compatible = false;
                    reason = $"Target workflow version {targetVersion} is invalid: {exception.Message}";
                }
            }
        }

        if (compatible && targetDefinition is not null)
        {
            var sourceDefinition = await LoadLockedDefinitionAsync(instance, cancellationToken).ConfigureAwait(false);
            var targetSteps = targetDefinition.Steps.ToDictionary(step => step.StepId, StringComparer.Ordinal);
            var sourceSteps = sourceDefinition.Steps.ToDictionary(step => step.StepId, StringComparer.Ordinal);

            if (!string.IsNullOrWhiteSpace(instance.CurrentStepId))
            {
                if (!targetSteps.TryGetValue(instance.CurrentStepId, out var targetStep))
                {
                    compatible = false;
                    reason = $"Current step '{instance.CurrentStepId}' does not exist in target version {targetVersion}.";
                }
                else if (sourceSteps.TryGetValue(instance.CurrentStepId, out var sourceStep)
                    && !string.Equals(sourceStep.Type, targetStep.Type, StringComparison.Ordinal))
                {
                    compatible = false;
                    reason = $"Step '{instance.CurrentStepId}' changed type from '{sourceStep.Type}' to '{targetStep.Type}'.";
                }
            }

            if (compatible)
            {
                foreach (var task in await _store.ListHumanTasksAsync(instance.Id, cancellationToken).ConfigureAwait(false))
                {
                    if (task.Status is not (WorkflowContractConstants.TaskStatusPending or WorkflowContractConstants.TaskStatusClaimed))
                    {
                        continue;
                    }

                    if (!targetSteps.TryGetValue(task.StepId, out var targetStep)
                        || !string.Equals(targetStep.Type, WorkflowContractConstants.StepTypeHumanTask, StringComparison.Ordinal))
                    {
                        compatible = false;
                        reason = $"Pending task step '{task.StepId}' is not compatible with target version {targetVersion}.";
                        break;
                    }
                }
            }

            if (compatible)
            {
                foreach (var wait in await _store.ListWaitStatesAsync(instance.Id, cancellationToken).ConfigureAwait(false))
                {
                    if (!string.Equals(wait.Status, WorkflowContractConstants.WaitStatusWaiting, StringComparison.Ordinal))
                    {
                        continue;
                    }

                    var expectedType = string.Equals(wait.WaitType, WorkflowContractConstants.WaitTypeTimer, StringComparison.Ordinal)
                        ? WorkflowContractConstants.StepTypeTimer
                        : WorkflowContractConstants.StepTypeEventWait;
                    if (!targetSteps.TryGetValue(wait.StepId, out var targetStep)
                        || !string.Equals(targetStep.Type, expectedType, StringComparison.Ordinal))
                    {
                        compatible = false;
                        reason = $"Waiting step '{wait.StepId}' is not compatible with target version {targetVersion}.";
                        break;
                    }
                }
            }
        }

        WorkflowVersionPolicy.EnsureMigrationAllowed(explicitlyApproved: true, compatible, reason);

        var now = _timeProvider.GetUtcNow();
        var context = new WorkflowContext(instance.Context);
        context.RecordMigration(
            instance.WorkflowVersion,
            targetVersion,
            approvedBy.Trim(),
            approvalNote,
            now);
        var updated = instance with
        {
            WorkflowVersion = targetVersion,
            Context = context.ToElement(),
            UpdatedAt = now
        };
        await _store.UpdateInstanceAsync(updated, cancellationToken).ConfigureAwait(false);
        return await BuildDetailAsync(updated, cancellationToken).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<HumanTask>> ListTasksAsync(
        PrincipalContext principal,
        string? status,
        CancellationToken cancellationToken = default)
    {
        EnsureBusinessPrincipal(principal);
        var visibleTasks = (await _store.ListHumanTasksAsync(status, cancellationToken).ConfigureAwait(false))
            .Where(task => IsTaskVisibleTo(principal, task))
            .ToList();
        foreach (var instanceId in visibleTasks.Select(task => task.InstanceId).Distinct())
        {
            await EnsureApplicationRuntimeAccessForInstanceAsync(principal, instanceId, cancellationToken).ConfigureAwait(false);
        }

        return visibleTasks;
    }

    public async Task<HumanTask> GetTaskAsync(
        Guid taskId,
        PrincipalContext principal,
        CancellationToken cancellationToken = default)
    {
        EnsureBusinessPrincipal(principal);
        var task = await _store.GetHumanTaskAsync(taskId, cancellationToken).ConfigureAwait(false)
            ?? throw TaskNotFound(taskId);
        await EnsureApplicationRuntimeAccessForInstanceAsync(principal, task.InstanceId, cancellationToken).ConfigureAwait(false);
        if (!IsTaskVisibleTo(principal, task))
        {
            throw new WorkflowException(
                WorkflowErrorCodes.Forbidden,
                "The principal is not authorized to access this HumanTask.",
                403);
        }

        return task;
    }

    public async Task<HumanTask> ClaimTaskAsync(
        Guid taskId,
        PrincipalContext principal,
        CancellationToken cancellationToken = default)
    {
        EnsureBusinessPrincipal(principal);
        var task = await _store.GetHumanTaskAsync(taskId, cancellationToken).ConfigureAwait(false)
            ?? throw TaskNotFound(taskId);
        await EnsureApplicationRuntimeAccessForInstanceAsync(principal, task.InstanceId, cancellationToken).ConfigureAwait(false);
        return await _store.ExecuteWithInstanceLockAsync(
                task.InstanceId,
                token => ClaimTaskCoreAsync(taskId, principal, null, token),
                cancellationToken)
            .ConfigureAwait(false);
    }

    public async Task<HumanTask> ClaimTaskAsync(
        Guid taskId,
        PrincipalContext principal,
        int expectedVersion,
        CancellationToken cancellationToken = default)
    {
        EnsureBusinessPrincipal(principal);
        var task = await _store.GetHumanTaskAsync(taskId, cancellationToken).ConfigureAwait(false)
            ?? throw TaskNotFound(taskId);
        await EnsureApplicationRuntimeAccessForInstanceAsync(principal, task.InstanceId, cancellationToken).ConfigureAwait(false);
        return await _store.ExecuteWithInstanceLockAsync(
                task.InstanceId,
                token => ClaimTaskCoreAsync(taskId, principal, expectedVersion, token),
                cancellationToken)
            .ConfigureAwait(false);
    }

    private async Task<HumanTask> ClaimTaskCoreAsync(
        Guid taskId,
        PrincipalContext principal,
        int? expectedVersion,
        CancellationToken cancellationToken)
    {
        var task = await _store.GetHumanTaskAsync(taskId, cancellationToken).ConfigureAwait(false)
            ?? throw TaskNotFound(taskId);
        if (string.Equals(task.Status, WorkflowContractConstants.TaskStatusClaimed, StringComparison.Ordinal)
            && task.AssigneePrincipalId == principal.PrincipalId)
        {
            return task;
        }

        if (expectedVersion is { } claimVersion && task.Version != claimVersion)
        {
            throw new WorkflowException(WorkflowErrorCodes.ConcurrencyConflict, "HumanTask version does not match expected_version.", 409);
        }

        if (!string.Equals(task.Status, WorkflowContractConstants.TaskStatusPending, StringComparison.Ordinal))
        {
            throw new WorkflowException(
                WorkflowErrorCodes.TaskNotClaimable,
                $"HumanTask in status '{task.Status}' cannot be claimed.",
                409);
        }

        if (!IsCandidateAuthorized(principal, task))
        {
            throw new WorkflowException(
                WorkflowErrorCodes.Forbidden,
                "The principal is not a candidate for this HumanTask.",
                403);
        }

        var now = _timeProvider.GetUtcNow();
        var claimed = expectedVersion is { } claimExpectedVersion
            ? await _store.TryClaimHumanTaskAsync(task.Id, principal.PrincipalId, claimExpectedVersion, now, cancellationToken).ConfigureAwait(false)
            : await _store.TryClaimHumanTaskAsync(task.Id, principal.PrincipalId, now, cancellationToken).ConfigureAwait(false);
        if (!claimed)
        {
            throw new WorkflowException(
                WorkflowErrorCodes.ConcurrencyConflict,
                "The HumanTask was claimed concurrently by another principal.",
                409);
        }

        return await _store.GetHumanTaskAsync(task.Id, cancellationToken).ConfigureAwait(false)
            ?? throw TaskNotFound(taskId);
    }

    public async Task<WorkflowInstanceDetail> CompleteTaskAsync(
        Guid taskId,
        PrincipalContext principal,
        JsonElement? input,
        CancellationToken cancellationToken = default)
    {
        EnsureBusinessPrincipal(principal);
        var task = await _store.GetHumanTaskAsync(taskId, cancellationToken).ConfigureAwait(false)
            ?? throw TaskNotFound(taskId);
        await EnsureApplicationRuntimeAccessForInstanceAsync(principal, task.InstanceId, cancellationToken).ConfigureAwait(false);
        return await _store.ExecuteWithInstanceLockAsync(
                task.InstanceId,
                token => CompleteTaskCoreAsync(taskId, principal, null, input, token),
                cancellationToken)
            .ConfigureAwait(false);
    }

    public async Task<WorkflowInstanceDetail> CompleteTaskAsync(
        Guid taskId,
        PrincipalContext principal,
        int expectedVersion,
        JsonElement? input,
        CancellationToken cancellationToken = default)
    {
        EnsureBusinessPrincipal(principal);
        var task = await _store.GetHumanTaskAsync(taskId, cancellationToken).ConfigureAwait(false)
            ?? throw TaskNotFound(taskId);
        await EnsureApplicationRuntimeAccessForInstanceAsync(principal, task.InstanceId, cancellationToken).ConfigureAwait(false);
        return await _store.ExecuteWithInstanceLockAsync(
                task.InstanceId,
                token => CompleteTaskCoreAsync(taskId, principal, expectedVersion, input, token),
                cancellationToken)
            .ConfigureAwait(false);
    }

    private async Task<WorkflowInstanceDetail> CompleteTaskCoreAsync(
        Guid taskId,
        PrincipalContext principal,
        int? expectedVersion,
        JsonElement? input,
        CancellationToken cancellationToken)
    {
        var task = await _store.GetHumanTaskAsync(taskId, cancellationToken).ConfigureAwait(false)
            ?? throw TaskNotFound(taskId);
        if (string.Equals(task.Status, WorkflowContractConstants.TaskStatusCompleted, StringComparison.Ordinal)
            && task.CompletedBy == principal.PrincipalId
            && JsonElementsEqual(task.Result, input))
        {
            return await RecoverTerminalTaskAsync(task, principal, cancellationToken).ConfigureAwait(false);
        }

        if (expectedVersion is { } completeVersion && task.Version != completeVersion)
        {
            throw new WorkflowException(WorkflowErrorCodes.ConcurrencyConflict, "HumanTask version does not match expected_version.", 409);
        }

        if (WorkflowStateMachine.IsTerminalTaskStatus(task.Status))
        {
            throw new WorkflowException(
                WorkflowErrorCodes.TaskTransitionInvalid,
                $"HumanTask in terminal status '{task.Status}' cannot be completed.",
                409);
        }

        if (!string.Equals(task.Status, WorkflowContractConstants.TaskStatusClaimed, StringComparison.Ordinal))
        {
            throw new WorkflowException(
                WorkflowErrorCodes.TaskTransitionInvalid,
                $"HumanTask in status '{task.Status}' must be claimed before completion.",
                409);
        }

        EnsureCanHandleTask(principal, task);
        WorkflowTaskInputValidator.Validate(task.InputSchema, input);

        var now = _timeProvider.GetUtcNow();
        JsonElement? result = input is { } value && value.ValueKind is not (JsonValueKind.Undefined or JsonValueKind.Null)
            ? value.Clone()
            : null;
        var completed = expectedVersion is { } completeExpectedVersion
            ? await _store.TryCompleteHumanTaskAsync(task.Id, principal.PrincipalId, completeExpectedVersion, result, now, cancellationToken).ConfigureAwait(false)
            : await _store.TryCompleteHumanTaskAsync(task.Id, principal.PrincipalId, result, now, cancellationToken).ConfigureAwait(false);
        if (!completed)
        {
            throw new WorkflowException(
                WorkflowErrorCodes.ConcurrencyConflict,
                "The HumanTask was modified concurrently and could not be completed.",
                409);
        }

        var updatedTask = task with
        {
            Status = WorkflowContractConstants.TaskStatusCompleted,
            Result = result,
            CompletedAt = now,
            CompletedBy = principal.PrincipalId
        };

        var instance = await _store.GetInstanceAsync(task.InstanceId, cancellationToken).ConfigureAwait(false)
            ?? throw InstanceNotFound(task.InstanceId);
        var definition = await LoadLockedDefinitionAsync(instance, cancellationToken).ConfigureAwait(false);
        return await AdvanceAfterTaskAsync(instance, definition, updatedTask, principal, cancellationToken)
            .ConfigureAwait(false);
    }

    public async Task<WorkflowInstanceDetail> RejectTaskAsync(
        Guid taskId,
        PrincipalContext principal,
        string? reason,
        CancellationToken cancellationToken = default)
    {
        EnsureBusinessPrincipal(principal);
        var task = await _store.GetHumanTaskAsync(taskId, cancellationToken).ConfigureAwait(false)
            ?? throw TaskNotFound(taskId);
        await EnsureApplicationRuntimeAccessForInstanceAsync(principal, task.InstanceId, cancellationToken).ConfigureAwait(false);
        return await _store.ExecuteWithInstanceLockAsync(
                task.InstanceId,
                token => RejectTaskCoreAsync(taskId, principal, null, reason, token),
                cancellationToken)
            .ConfigureAwait(false);
    }

    public async Task<WorkflowInstanceDetail> RejectTaskAsync(
        Guid taskId,
        PrincipalContext principal,
        int expectedVersion,
        string? reason,
        CancellationToken cancellationToken = default)
    {
        EnsureBusinessPrincipal(principal);
        var task = await _store.GetHumanTaskAsync(taskId, cancellationToken).ConfigureAwait(false)
            ?? throw TaskNotFound(taskId);
        await EnsureApplicationRuntimeAccessForInstanceAsync(principal, task.InstanceId, cancellationToken).ConfigureAwait(false);
        return await _store.ExecuteWithInstanceLockAsync(
                task.InstanceId,
                token => RejectTaskCoreAsync(taskId, principal, expectedVersion, reason, token),
                cancellationToken)
            .ConfigureAwait(false);
    }

    private async Task<WorkflowInstanceDetail> RejectTaskCoreAsync(
        Guid taskId,
        PrincipalContext principal,
        int? expectedVersion,
        string? reason,
        CancellationToken cancellationToken)
    {
        var task = await _store.GetHumanTaskAsync(taskId, cancellationToken).ConfigureAwait(false)
            ?? throw TaskNotFound(taskId);
        if (task.Result is { } existingResult
            && string.Equals(
                task.Status,
                WorkflowContractConstants.TaskStatusRejected,
                StringComparison.Ordinal)
            && task.CompletedBy == principal.PrincipalId
            && string.Equals(ReadStringProperty(existingResult, "reason"), reason, StringComparison.Ordinal))
        {
            return await RecoverTerminalTaskAsync(task, principal, cancellationToken).ConfigureAwait(false);
        }

        if (expectedVersion is { } rejectVersion && task.Version != rejectVersion)
        {
            throw new WorkflowException(WorkflowErrorCodes.ConcurrencyConflict, "HumanTask version does not match expected_version.", 409);
        }

        if (WorkflowStateMachine.IsTerminalTaskStatus(task.Status))
        {
            throw new WorkflowException(
                WorkflowErrorCodes.TaskTransitionInvalid,
                $"HumanTask in terminal status '{task.Status}' cannot be rejected.",
                409);
        }

        if (task.Status is not (WorkflowContractConstants.TaskStatusPending or WorkflowContractConstants.TaskStatusClaimed))
        {
            throw new WorkflowException(
                WorkflowErrorCodes.TaskTransitionInvalid,
                $"HumanTask in status '{task.Status}' cannot be rejected.",
                409);
        }

        EnsureCanHandleTask(principal, task);

        var now = _timeProvider.GetUtcNow();
        var resultObject = new JsonObject
        {
            ["decision"] = "rejected",
            ["reason"] = reason
        };
        using (var document = JsonDocument.Parse(resultObject.ToJsonString()))
        {
            var result = document.RootElement.Clone();
            var rejected = expectedVersion is { } rejectExpectedVersion
                ? await _store.TryRejectHumanTaskAsync(task.Id, principal.PrincipalId, rejectExpectedVersion, result, now, cancellationToken).ConfigureAwait(false)
                : await _store.TryRejectHumanTaskAsync(task.Id, principal.PrincipalId, result, now, cancellationToken).ConfigureAwait(false);
            if (!rejected)
            {
                throw new WorkflowException(
                    WorkflowErrorCodes.ConcurrencyConflict,
                    "The HumanTask was modified concurrently and could not be rejected.",
                    409);
            }

            var updatedTask = task with
            {
                Status = WorkflowContractConstants.TaskStatusRejected,
                Result = result,
                CompletedAt = now,
                CompletedBy = principal.PrincipalId
            };
            var instance = await _store.GetInstanceAsync(task.InstanceId, cancellationToken).ConfigureAwait(false)
                ?? throw InstanceNotFound(task.InstanceId);
            var definition = await LoadLockedDefinitionAsync(instance, cancellationToken).ConfigureAwait(false);
            return await AdvanceAfterTaskAsync(instance, definition, updatedTask, principal, cancellationToken)
                .ConfigureAwait(false);
        }
    }

    public async Task<HumanTask> TransferTaskAsync(
        Guid taskId,
        PrincipalContext principal,
        Guid toPrincipalId,
        CancellationToken cancellationToken = default)
    {
        EnsureBusinessPrincipal(principal);
        var task = await _store.GetHumanTaskAsync(taskId, cancellationToken).ConfigureAwait(false)
            ?? throw TaskNotFound(taskId);
        await EnsureApplicationRuntimeAccessForInstanceAsync(principal, task.InstanceId, cancellationToken).ConfigureAwait(false);
        return await _store.ExecuteWithInstanceLockAsync(
                task.InstanceId,
                token => TransferTaskCoreAsync(taskId, principal, null, toPrincipalId, token),
                cancellationToken)
            .ConfigureAwait(false);
    }

    public async Task<HumanTask> TransferTaskAsync(
        Guid taskId,
        PrincipalContext principal,
        int expectedVersion,
        Guid toPrincipalId,
        CancellationToken cancellationToken = default)
    {
        EnsureBusinessPrincipal(principal);
        var task = await _store.GetHumanTaskAsync(taskId, cancellationToken).ConfigureAwait(false)
            ?? throw TaskNotFound(taskId);
        await EnsureApplicationRuntimeAccessForInstanceAsync(principal, task.InstanceId, cancellationToken).ConfigureAwait(false);
        return await _store.ExecuteWithInstanceLockAsync(
                task.InstanceId,
                token => TransferTaskCoreAsync(taskId, principal, expectedVersion, toPrincipalId, token),
                cancellationToken)
            .ConfigureAwait(false);
    }

    private async Task<HumanTask> TransferTaskCoreAsync(
        Guid taskId,
        PrincipalContext principal,
        int? expectedVersion,
        Guid toPrincipalId,
        CancellationToken cancellationToken)
    {
        var task = await _store.GetHumanTaskAsync(taskId, cancellationToken).ConfigureAwait(false)
            ?? throw TaskNotFound(taskId);
        if (WorkflowStateMachine.IsTerminalTaskStatus(task.Status))
        {
            throw new WorkflowException(
                WorkflowErrorCodes.TaskTransitionInvalid,
                $"HumanTask in terminal status '{task.Status}' cannot be transferred.",
                409);
        }

        var isAssignee = task.AssigneePrincipalId == principal.PrincipalId;
        if (!isAssignee && !IsCandidateAuthorized(principal, task))
        {
            throw new WorkflowException(
                WorkflowErrorCodes.Forbidden,
                "Only the current assignee or an authorized candidate can transfer this HumanTask.",
                403);
        }

        if (task.AssigneePrincipalId == toPrincipalId
            && string.Equals(task.Status, WorkflowContractConstants.TaskStatusClaimed, StringComparison.Ordinal))
        {
            return task;
        }

        if (expectedVersion is { } transferVersion && task.Version != transferVersion)
        {
            throw new WorkflowException(WorkflowErrorCodes.ConcurrencyConflict, "HumanTask version does not match expected_version.", 409);
        }

        var targetPrincipal = await _principalDirectory
            .GetByIdAsync(toPrincipalId, null, cancellationToken)
            .ConfigureAwait(false);
        if (targetPrincipal is null || !targetPrincipal.IsActive || targetPrincipal.IsBootstrapCredential)
        {
            throw new WorkflowException(
                WorkflowErrorCodes.Forbidden,
                "The transfer target must be an active business principal.",
                403);
        }

        if (!IsCandidateAuthorized(targetPrincipal, task))
        {
            throw new WorkflowException(
                WorkflowErrorCodes.Forbidden,
                "The transfer target is not authorized by the task candidate roles/departments.",
                403);
        }

        var now = _timeProvider.GetUtcNow();
        var transferred = expectedVersion is { } transferExpectedVersion
            ? await _store.TryTransferHumanTaskAsync(task.Id, toPrincipalId, transferExpectedVersion, now, cancellationToken).ConfigureAwait(false)
            : await _store.TryTransferHumanTaskAsync(task.Id, toPrincipalId, now, cancellationToken).ConfigureAwait(false);
        if (!transferred)
        {
            throw new WorkflowException(
                WorkflowErrorCodes.ConcurrencyConflict,
                "The HumanTask was modified concurrently and could not be transferred.",
                409);
        }

        return await _store.GetHumanTaskAsync(task.Id, cancellationToken).ConfigureAwait(false)
            ?? throw TaskNotFound(taskId);
    }

    public async Task<int> ProcessDueTimersAsync(
        CancellationToken cancellationToken = default)
    {
        var now = _timeProvider.GetUtcNow();
        var processed = 0;
        var instanceIds = await _store
            .ListRecoverableInstanceIdsAsync(now, cancellationToken)
            .ConfigureAwait(false);
        foreach (var instanceId in instanceIds)
        {
            var recovered = await _store.ExecuteWithInstanceLockAsync(
                    instanceId,
                    token => RecoverInstanceAsync(instanceId, now, token),
                    cancellationToken)
                .ConfigureAwait(false);
            if (recovered)
            {
                processed++;
            }
        }

        return processed;
    }

    private async Task<bool> RecoverInstanceAsync(
        Guid instanceId,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        var instance = await _store.GetInstanceAsync(instanceId, cancellationToken).ConfigureAwait(false);
        if (instance is null)
        {
            return false;
        }

        foreach (var eventRecord in await _store
                     .ListInboxEventsAsync(instance.Id, cancellationToken)
                     .ConfigureAwait(false))
        {
            if (string.Equals(
                    eventRecord.Status,
                    WorkflowContractConstants.EventInboxStatusCompleted,
                    StringComparison.Ordinal))
            {
                continue;
            }

            if (eventRecord.NextAttemptAt > now
                || eventRecord.LeaseUntil is { } leaseUntil && leaseUntil > now)
            {
                return false;
            }

            var eventWait = await _store
                .GetWaitStateAsync(instance.Id, eventRecord.StepId, cancellationToken)
                .ConfigureAwait(false);
            if (eventWait is null || eventRecord.WaitId != eventWait.Id)
            {
                throw new WorkflowException(
                    WorkflowErrorCodes.Failed,
                    $"The durable event inbox record '{eventRecord.Id:D}' has no matching wait state.",
                    500);
            }

            await ProcessEventAsync(
                instance,
                eventWait,
                eventRecord,
                actingPrincipal: null,
                cancellationToken).ConfigureAwait(false);
            return true;
        }

        if (WorkflowStateMachine.IsTerminalInstanceStatus(instance.Status)
            || string.Equals(instance.Status, WorkflowContractConstants.InstanceStatusFailed, StringComparison.Ordinal)
            || string.Equals(instance.Status, WorkflowContractConstants.InstanceStatusManualRecovery, StringComparison.Ordinal))
        {
            return false;
        }

        var definition = await LoadLockedDefinitionAsync(instance, cancellationToken).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(instance.CurrentStepId))
        {
            await ContinueAsync(
                    instance,
                    definition,
                    ResolveEntryStepId(definition),
                    null,
                    cancellationToken)
                .ConfigureAwait(false);
            return true;
        }

        var step = definition.Steps.FirstOrDefault(
            candidate => string.Equals(candidate.StepId, instance.CurrentStepId, StringComparison.Ordinal));
        if (step is null)
        {
            throw new WorkflowException(
                WorkflowErrorCodes.StepNotFound,
                $"Workflow instance current step '{instance.CurrentStepId}' was not found.",
                404);
        }

        if (string.Equals(step.Type, WorkflowContractConstants.StepTypeHumanTask, StringComparison.Ordinal))
        {
            var task = await _store
                .GetHumanTaskByStepAsync(instance.Id, step.StepId, cancellationToken)
                .ConfigureAwait(false);
            if (task is null)
            {
                return false;
            }

            if (!WorkflowStateMachine.IsTerminalTaskStatus(task.Status))
            {
                if (task.DueAt is null
                    || task.DueAt > now
                    || !await _store.TryExpireHumanTaskAsync(task.Id, now, cancellationToken)
                        .ConfigureAwait(false))
                {
                    return false;
                }

                task = task with
                {
                    Status = WorkflowContractConstants.TaskStatusExpired,
                    CompletedAt = now
                };
            }

            var actor = await ResolveTaskActorAsync(instance, task, cancellationToken).ConfigureAwait(false);
            await AdvanceAfterTaskAsync(instance, definition, task, actor, cancellationToken)
                .ConfigureAwait(false);
            return true;
        }

        if (step.Type is WorkflowContractConstants.StepTypeTimer or WorkflowContractConstants.StepTypeEventWait)
        {
            var wait = await _store
                .GetWaitStateAsync(instance.Id, step.StepId, cancellationToken)
                .ConfigureAwait(false);
            if (wait is null)
            {
                return false;
            }

            if (string.Equals(wait.Status, WorkflowContractConstants.WaitStatusWaiting, StringComparison.Ordinal))
            {
                if (wait.DueAt is null || wait.DueAt > now)
                {
                    return false;
                }

                var timer = string.Equals(
                    wait.WaitType,
                    WorkflowContractConstants.WaitTypeTimer,
                    StringComparison.Ordinal);
                var updated = timer
                    ? await _store.TryCompleteWaitStateAsync(wait.Id, now, cancellationToken).ConfigureAwait(false)
                    : await _store.TryExpireWaitStateAsync(wait.Id, now, cancellationToken).ConfigureAwait(false);
                if (!updated)
                {
                    return false;
                }

                wait = wait with
                {
                    Status = timer
                        ? WorkflowContractConstants.WaitStatusCompleted
                        : WorkflowContractConstants.WaitStatusExpired,
                    CompletedAt = now
                };
            }

            if (string.Equals(wait.WaitType, WorkflowContractConstants.WaitTypeEvent, StringComparison.Ordinal)
                && string.Equals(wait.Status, WorkflowContractConstants.WaitStatusCompleted, StringComparison.Ordinal)
                && wait.CompletedByEventId is { } completedByEventId)
            {
                var completedEvent = await _store
                    .GetEventAsync(completedByEventId, cancellationToken)
                    .ConfigureAwait(false);
                if (completedEvent is not null)
                {
                    await ProcessEventAsync(
                        instance,
                        wait,
                        completedEvent,
                        actingPrincipal: null,
                        cancellationToken).ConfigureAwait(false);
                    return true;
                }
            }

            await AdvanceAfterWaitAsync(instance, definition, wait, null, null, null, cancellationToken)
                .ConfigureAwait(false);
            return true;
        }

        if (string.Equals(instance.Status, WorkflowContractConstants.InstanceStatusRunning, StringComparison.Ordinal))
        {
            var recoveryPrincipal = await ResolveRecoveryPrincipalAsync(instance, cancellationToken)
                .ConfigureAwait(false);
            await ContinueAsync(
                    instance,
                    definition,
                    step.StepId,
                    recoveryPrincipal,
                    cancellationToken)
                .ConfigureAwait(false);
            return true;
        }

        return false;
    }

    public async Task<WorkflowEventDeliveryResult> DeliverEventAsync(
        Guid instanceId,
        string stepId,
        string eventId,
        JsonElement? payload,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(stepId) || string.IsNullOrWhiteSpace(eventId))
        {
            throw new WorkflowException(
                WorkflowErrorCodes.InvalidRequest,
                "step_id and event_id are required.",
                400);
        }

        var instance = await _store.GetInstanceAsync(instanceId, cancellationToken).ConfigureAwait(false)
            ?? throw InstanceNotFound(instanceId);
        var wait = await _store.GetWaitStateAsync(instanceId, stepId, cancellationToken).ConfigureAwait(false);
        if (wait is null || !string.Equals(wait.WaitType, WorkflowContractConstants.WaitTypeEvent, StringComparison.Ordinal))
        {
            throw new WorkflowException(
                WorkflowErrorCodes.WaitTransitionInvalid,
                $"No event wait state exists for step '{stepId}' on instance '{instanceId:D}'.",
                409);
        }

        var now = _timeProvider.GetUtcNow();
        var receipt = await _store
            .ReceiveEventAsync(
                instanceId,
                wait.Id,
                stepId,
                "integration.endpoint",
                eventId,
                payload,
                now,
                cancellationToken)
            .ConfigureAwait(false);
        if (receipt.Created)
        {
            await _eventFaultInjector
                .OnPhaseAsync(WorkflowEventFaultPoint.AfterReceipt, receipt.Event, cancellationToken)
                .ConfigureAwait(false);
        }

        if (string.Equals(receipt.Event.Status, WorkflowContractConstants.EventInboxStatusCompleted, StringComparison.Ordinal))
        {
            var detail = await BuildDetailAsync(instance, cancellationToken).ConfigureAwait(false);
            return new WorkflowEventDeliveryResult(
                Duplicate: true,
                Advanced: false,
                receipt.Event.Status,
                detail);
        }

        var currentInstance = await _store.GetInstanceAsync(instanceId, cancellationToken).ConfigureAwait(false)
            ?? throw InstanceNotFound(instanceId);
        var currentWait = await _store.GetWaitStateAsync(instanceId, stepId, cancellationToken).ConfigureAwait(false)
            ?? wait;
        var currentEvent = await _store.GetEventAsync(receipt.Event.Id, cancellationToken).ConfigureAwait(false)
            ?? receipt.Event;
        return await ProcessEventAsync(
                currentInstance,
                currentWait,
                currentEvent,
                actingPrincipal: null,
                cancellationToken)
            .ConfigureAwait(false);
    }

    private async Task<WorkflowEventDeliveryResult> ProcessEventAsync(
        WorkflowInstance instance,
        WaitState wait,
        WorkflowInboxEventRecord eventRecord,
        PrincipalContext? actingPrincipal,
        CancellationToken cancellationToken)
    {
        if (string.Equals(eventRecord.Status, WorkflowContractConstants.EventInboxStatusCompleted, StringComparison.Ordinal))
        {
            var completedDetail = await BuildDetailAsync(instance, cancellationToken).ConfigureAwait(false);
            return new WorkflowEventDeliveryResult(
                Duplicate: true,
                Advanced: false,
                eventRecord.Status,
                completedDetail);
        }

        var owner = $"{Environment.MachineName}:{Guid.NewGuid():N}";
        var now = _timeProvider.GetUtcNow();
        var claimed = await _store
            .TryClaimEventAsync(eventRecord.Id, owner, now, now.AddMinutes(1), cancellationToken)
            .ConfigureAwait(false);
        if (claimed is null)
        {
            var current = await _store.GetEventAsync(eventRecord.Id, cancellationToken).ConfigureAwait(false)
                ?? eventRecord;
            var currentInstance = await _store.GetInstanceAsync(instance.Id, cancellationToken).ConfigureAwait(false)
                ?? instance;
            var detail = await BuildDetailAsync(currentInstance, cancellationToken).ConfigureAwait(false);
            return new WorkflowEventDeliveryResult(
                Duplicate: string.Equals(
                    current.Status,
                    WorkflowContractConstants.EventInboxStatusCompleted,
                    StringComparison.Ordinal),
                Advanced: false,
                current.Status,
                detail);
        }

        if (string.Equals(claimed.Status, WorkflowContractConstants.EventInboxStatusProcessing, StringComparison.Ordinal))
        {
            var waitUpdated = await _store
                .TryCompleteWaitForEventAsync(eventRecord.Id, wait.Id, owner, now, cancellationToken)
                .ConfigureAwait(false);
            if (!waitUpdated)
            {
                var currentWait = await _store
                    .GetWaitStateAsync(instance.Id, wait.StepId, cancellationToken)
                    .ConfigureAwait(false);
                var currentInstance = await _store
                    .GetInstanceAsync(instance.Id, cancellationToken)
                    .ConfigureAwait(false)
                    ?? instance;
                var superseded = currentWait is null
                    || !string.Equals(
                        currentWait.Status,
                        WorkflowContractConstants.WaitStatusWaiting,
                        StringComparison.Ordinal)
                    || !string.Equals(currentInstance.CurrentStepId, wait.StepId, StringComparison.Ordinal)
                    || WorkflowStateMachine.IsTerminalInstanceStatus(currentInstance.Status);
                if (superseded
                    && await _store.TryCompleteEventAsync(
                        eventRecord.Id,
                        owner,
                        _timeProvider.GetUtcNow(),
                        cancellationToken).ConfigureAwait(false))
                {
                    return new WorkflowEventDeliveryResult(
                        Duplicate: true,
                        Advanced: false,
                        WorkflowContractConstants.EventInboxStatusCompleted,
                        await BuildDetailAsync(currentInstance, cancellationToken).ConfigureAwait(false));
                }

                await _store.TryMarkEventForRetryAsync(
                    eventRecord.Id,
                    owner,
                    "The event wait was completed by another event or no longer exists.",
                    now.AddSeconds(5),
                    now,
                    cancellationToken).ConfigureAwait(false);
                throw new WorkflowException(
                    WorkflowErrorCodes.ConcurrencyConflict,
                    "The event wait state was completed concurrently.",
                    409);
            }

            claimed = claimed with
            {
                Status = WorkflowContractConstants.EventInboxStatusWaitUpdated
            };
            await _eventFaultInjector
                .OnPhaseAsync(WorkflowEventFaultPoint.AfterWaitUpdate, claimed, cancellationToken)
                .ConfigureAwait(false);
        }

        if (string.Equals(claimed.Status, WorkflowContractConstants.EventInboxStatusWaitUpdated, StringComparison.Ordinal))
        {
            now = _timeProvider.GetUtcNow();
            if (!await _store.TryTransitionEventAsync(
                    eventRecord.Id,
                    owner,
                    WorkflowContractConstants.EventInboxStatusWaitUpdated,
                    WorkflowContractConstants.EventInboxStatusAdvancing,
                    now,
                    cancellationToken).ConfigureAwait(false))
            {
                throw new WorkflowException(
                    WorkflowErrorCodes.ConcurrencyConflict,
                    "The event inbox transition was lost concurrently.",
                    409);
            }

            claimed = claimed with
            {
                Status = WorkflowContractConstants.EventInboxStatusAdvancing
            };
        }

        await _eventFaultInjector
            .OnPhaseAsync(WorkflowEventFaultPoint.DuringAdvancement, claimed, cancellationToken)
            .ConfigureAwait(false);

        WorkflowInstanceDetail advanced;
        try
        {
            advanced = await AdvanceEventAsync(
                instance,
                wait,
                claimed,
                actingPrincipal,
                cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            var retryAt = _timeProvider.GetUtcNow();
            await _store.TryMarkEventForRetryAsync(
                eventRecord.Id,
                owner,
                exception.Message,
                retryAt.AddSeconds(5),
                retryAt,
                cancellationToken).ConfigureAwait(false);
            throw;
        }

        await _eventFaultInjector
            .OnPhaseAsync(WorkflowEventFaultPoint.AfterAdvancement, claimed, cancellationToken)
            .ConfigureAwait(false);

        var completedAt = _timeProvider.GetUtcNow();
        if (!await _store.TryCompleteEventAsync(eventRecord.Id, owner, completedAt, cancellationToken).ConfigureAwait(false))
        {
            throw new WorkflowException(
                WorkflowErrorCodes.ConcurrencyConflict,
                "The event inbox completion lease was lost concurrently.",
                409);
        }

        var finalDetail = await BuildDetailAsync(advanced.Instance, cancellationToken).ConfigureAwait(false);
        return new WorkflowEventDeliveryResult(
            Duplicate: false,
            Advanced: true,
            WorkflowContractConstants.EventInboxStatusCompleted,
            finalDetail);
    }

    private async Task<WorkflowInstanceDetail> AdvanceEventAsync(
        WorkflowInstance instance,
        WaitState wait,
        WorkflowInboxEventRecord eventRecord,
        PrincipalContext? actingPrincipal,
        CancellationToken cancellationToken)
    {
        var current = await _store.GetInstanceAsync(instance.Id, cancellationToken).ConfigureAwait(false)
            ?? throw InstanceNotFound(instance.Id);
        var definition = await LoadLockedDefinitionAsync(current, cancellationToken).ConfigureAwait(false);

        var completedWait = wait with
        {
            Status = WorkflowContractConstants.WaitStatusCompleted,
            CompletedAt = wait.CompletedAt ?? eventRecord.ReceivedAt,
            CompletedByEventId = eventRecord.Id
        };

        if (!string.Equals(current.CurrentStepId, wait.StepId, StringComparison.Ordinal)
            || !string.Equals(current.Status, WorkflowContractConstants.InstanceStatusWaiting, StringComparison.Ordinal))
        {
            if (string.Equals(current.Status, WorkflowContractConstants.InstanceStatusRunning, StringComparison.Ordinal)
                && !string.IsNullOrWhiteSpace(current.CurrentStepId))
            {
                return await ContinueAsync(
                    current,
                    definition,
                    current.CurrentStepId,
                    actingPrincipal,
                    cancellationToken).ConfigureAwait(false);
            }

            return await BuildDetailAsync(current, cancellationToken).ConfigureAwait(false);
        }

        return await AdvanceAfterWaitAsync(
            current,
            definition,
            completedWait,
            eventRecord.Payload,
            eventRecord.EventId,
            actingPrincipal,
            cancellationToken).ConfigureAwait(false);
    }

    private async Task<WorkflowInstanceDetail> ContinueAsync(
        WorkflowInstance instance,
        WorkflowDefinitionDocument definition,
        string startStepId,
        PrincipalContext? actingPrincipal,
        CancellationToken cancellationToken)
    {
        var steps = definition.Steps.ToDictionary(step => step.StepId, StringComparer.Ordinal);
        var currentStepId = startStepId;

        for (var iteration = 0; iteration < MaxStepIterations; iteration++)
        {
            if (!steps.TryGetValue(currentStepId, out var step))
            {
                throw new WorkflowException(
                    WorkflowErrorCodes.StepNotFound,
                    $"Workflow step '{currentStepId}' was not found in definition '{definition.WorkflowId}' version {definition.Version}.",
                    404);
            }

            var now = _timeProvider.GetUtcNow();
            var stepContext = new WorkflowContext(instance.Context);
            stepContext.SetMetadata(
                "step_principal_id",
                (actingPrincipal?.PrincipalId ?? instance.PrincipalId).ToString("D"));
            instance = await SetInstanceAsync(
                instance,
                WorkflowContractConstants.InstanceStatusRunning,
                step.StepId,
                now,
                stepContext.ToElement(),
                null,
                cancellationToken).ConfigureAwait(false);

            switch (step.Type)
            {
                case WorkflowContractConstants.StepTypeOperation:
                {
                    var outcome = await ExecuteOperationStepAsync(instance, step, actingPrincipal, cancellationToken)
                        .ConfigureAwait(false);
                    if (outcome.Terminal)
                    {
                        return await BuildDetailAsync(outcome.Instance, cancellationToken).ConfigureAwait(false);
                    }

                    instance = outcome.Instance;
                    currentStepId = outcome.NextStepId!;
                    continue;
                }

                case WorkflowContractConstants.StepTypeHumanTask:
                {
                    var task = await _store
                        .GetHumanTaskByStepAsync(instance.Id, step.StepId, cancellationToken)
                        .ConfigureAwait(false);
                    if (task is null)
                    {
                        var created = CreateHumanTask(instance, step, now);
                        await _store.CreateHumanTaskAsync(created, cancellationToken).ConfigureAwait(false);
                        var waiting = await SetInstanceAsync(
                            instance,
                            WorkflowContractConstants.InstanceStatusWaiting,
                            step.StepId,
                            now,
                            instance.Context,
                            null,
                            cancellationToken).ConfigureAwait(false);
                        return await BuildDetailAsync(waiting, cancellationToken).ConfigureAwait(false);
                    }

                    if (!WorkflowStateMachine.IsTerminalTaskStatus(task.Status))
                    {
                        var waiting = await SetInstanceAsync(
                            instance,
                            WorkflowContractConstants.InstanceStatusWaiting,
                            step.StepId,
                            now,
                            instance.Context,
                            null,
                            cancellationToken).ConfigureAwait(false);
                        return await BuildDetailAsync(waiting, cancellationToken).ConfigureAwait(false);
                    }

                    return await AdvanceAfterTaskAsync(instance, definition, task, actingPrincipal, cancellationToken)
                        .ConfigureAwait(false);
                }

                case WorkflowContractConstants.StepTypeTimer:
                {
                    var wait = await _store
                        .GetWaitStateAsync(instance.Id, step.StepId, cancellationToken)
                        .ConfigureAwait(false);
                    if (wait is null)
                    {
                        var duration = step.Wait?.DurationSeconds
                            ?? throw new WorkflowException(
                                WorkflowErrorCodes.StepConfigInvalid,
                                $"Timer step '{step.StepId}' requires wait.duration_seconds.",
                                422);
                        var created = new WaitState
                        {
                            Id = Guid.NewGuid(),
                            InstanceId = instance.Id,
                            StepId = step.StepId,
                            WaitType = WorkflowContractConstants.WaitTypeTimer,
                            EventName = null,
                            DueAt = now.AddSeconds(duration),
                            Status = WorkflowContractConstants.WaitStatusWaiting,
                            CreatedAt = now,
                            CompletedAt = null
                        };
                        await _store.CreateWaitStateAsync(created, cancellationToken).ConfigureAwait(false);
                        var waiting = await SetInstanceAsync(
                            instance,
                            WorkflowContractConstants.InstanceStatusWaiting,
                            step.StepId,
                            now,
                            instance.Context,
                            null,
                            cancellationToken).ConfigureAwait(false);
                        return await BuildDetailAsync(waiting, cancellationToken).ConfigureAwait(false);
                    }

                    if (string.Equals(wait.Status, WorkflowContractConstants.WaitStatusWaiting, StringComparison.Ordinal))
                    {
                        var waiting = await SetInstanceAsync(
                            instance,
                            WorkflowContractConstants.InstanceStatusWaiting,
                            step.StepId,
                            now,
                            instance.Context,
                            null,
                            cancellationToken).ConfigureAwait(false);
                        return await BuildDetailAsync(waiting, cancellationToken).ConfigureAwait(false);
                    }

                    return await AdvanceAfterWaitAsync(instance, definition, wait, null, null, actingPrincipal, cancellationToken)
                        .ConfigureAwait(false);
                }

                case WorkflowContractConstants.StepTypeEventWait:
                {
                    var wait = await _store
                        .GetWaitStateAsync(instance.Id, step.StepId, cancellationToken)
                        .ConfigureAwait(false);
                    if (wait is null)
                    {
                        var eventName = step.Wait?.EventName;
                        if (string.IsNullOrWhiteSpace(eventName))
                        {
                            throw new WorkflowException(
                                WorkflowErrorCodes.StepConfigInvalid,
                                $"Event wait step '{step.StepId}' requires wait.event_name.",
                                422);
                        }

                        DateTimeOffset? dueAt = step.Wait?.TimeoutSeconds is { } timeoutSeconds
                            ? now.AddSeconds(timeoutSeconds)
                            : null;
                        var created = new WaitState
                        {
                            Id = Guid.NewGuid(),
                            InstanceId = instance.Id,
                            StepId = step.StepId,
                            WaitType = WorkflowContractConstants.WaitTypeEvent,
                            EventName = eventName,
                            DueAt = dueAt,
                            Status = WorkflowContractConstants.WaitStatusWaiting,
                            CreatedAt = now,
                            CompletedAt = null
                        };
                        await _store.CreateWaitStateAsync(created, cancellationToken).ConfigureAwait(false);
                        var waiting = await SetInstanceAsync(
                            instance,
                            WorkflowContractConstants.InstanceStatusWaiting,
                            step.StepId,
                            now,
                            instance.Context,
                            null,
                            cancellationToken).ConfigureAwait(false);
                        return await BuildDetailAsync(waiting, cancellationToken).ConfigureAwait(false);
                    }

                    if (string.Equals(wait.Status, WorkflowContractConstants.WaitStatusWaiting, StringComparison.Ordinal))
                    {
                        var waiting = await SetInstanceAsync(
                            instance,
                            WorkflowContractConstants.InstanceStatusWaiting,
                            step.StepId,
                            now,
                            instance.Context,
                            null,
                            cancellationToken).ConfigureAwait(false);
                        return await BuildDetailAsync(waiting, cancellationToken).ConfigureAwait(false);
                    }

                    return await AdvanceAfterWaitAsync(instance, definition, wait, null, null, actingPrincipal, cancellationToken)
                        .ConfigureAwait(false);
                }

                case WorkflowContractConstants.StepTypeEnd:
                {
                    var completed = await SetInstanceAsync(
                        instance,
                        WorkflowContractConstants.InstanceStatusCompleted,
                        step.StepId,
                        now,
                        instance.Context,
                        now,
                        cancellationToken).ConfigureAwait(false);
                    return await BuildDetailAsync(completed, cancellationToken).ConfigureAwait(false);
                }

                default:
                    throw new WorkflowException(
                        WorkflowErrorCodes.StepConfigInvalid,
                        $"Step type '{step.Type}' is not supported.",
                        422);
            }
        }

        var context = new WorkflowContext(instance.Context);
        context.SetMetadata("error", new JsonObject
        {
            ["code"] = WorkflowErrorCodes.Failed,
            ["message"] = $"Workflow exceeded the maximum of {MaxStepIterations} step executions."
        });
        var failed = await SetInstanceAsync(
            instance,
            WorkflowContractConstants.InstanceStatusFailed,
            instance.CurrentStepId,
            _timeProvider.GetUtcNow(),
            context.ToElement(),
            _timeProvider.GetUtcNow(),
            cancellationToken).ConfigureAwait(false);
        return await BuildDetailAsync(failed, cancellationToken).ConfigureAwait(false);
    }

    private async Task<StepOutcome> ExecuteOperationStepAsync(
        WorkflowInstance instance,
        WorkflowStep step,
        PrincipalContext? actingPrincipal,
        CancellationToken cancellationToken)
    {
        var context = new WorkflowContext(instance.Context);
        var principal = actingPrincipal ?? await ResolvePrincipalAsync(instance, cancellationToken).ConfigureAwait(false);
        var applicationCode = context.ApplicationCode
            ?? throw new WorkflowException(
                WorkflowErrorCodes.Failed,
                "Workflow instance context is missing the application code.",
                500);
        if (string.IsNullOrWhiteSpace(step.OperationId))
        {
            throw new WorkflowException(
                WorkflowErrorCodes.StepConfigInvalid,
                $"Operation step '{step.StepId}' requires operation_id.",
                422);
        }

        var fallbackInput = context.GetInputElement();
        var input = WorkflowExpressionEvaluator.BuildOperationInput(step, context.ToElement(), fallbackInput);
        var request = new OperationRequest
        {
            OperationId = step.OperationId,
            OperationVersion = step.OperationVersion,
            Input = input,
            TargetRecordId = instance.TargetRecordId ?? context.TargetRecordId,
            IdempotencyKey = $"workflow:{instance.Id:D}:{step.StepId}"
        };

        OperationExecutionResult result;
        try
        {
            result = await _operations.ExecuteAsync(
                new OperationExecuteCommand(applicationCode, request, principal, instance.CorrelationId),
                cancellationToken).ConfigureAwait(false);
        }
        catch (OperationException exception)
        {
            result = new OperationExecutionResult
            {
                ExecutionId = Guid.Empty,
                Status = OperationContractConstants.ExecutionStatusFailed,
                OperationId = step.OperationId,
                OperationVersion = step.OperationVersion ?? 0,
                Error = new OperationExecutionError
                {
                    Code = exception.Code,
                    Message = exception.Message
                },
                CorrelationId = instance.CorrelationId,
                CompletedAt = _timeProvider.GetUtcNow()
            };
        }

        var now = _timeProvider.GetUtcNow();
        context.RecordOperationExecution(step.StepId, result);

        switch (result.Status)
        {
            case OperationContractConstants.ExecutionStatusSucceeded:
            {
                context.MergeObject(result.Output);
                context.Set("operation_status", OperationContractConstants.ExecutionStatusSucceeded);
                var transition = WorkflowExpressionEvaluator.SelectTransition(
                    step,
                    context.ToElement(),
                    result.Output,
                    conditionalOnly: false);
                if (transition is null)
                {
                    var failed = await FailInstanceAsync(
                        instance,
                        step.StepId,
                        context,
                        WorkflowErrorCodes.TransitionInvalid,
                        $"No transition matched after operation step '{step.StepId}' succeeded.",
                        now,
                        cancellationToken).ConfigureAwait(false);
                    return new StepOutcome(true, failed.Instance);
                }

                return new StepOutcome(false, instance with { Context = context.ToElement() }, transition.To);
            }

            case OperationContractConstants.ExecutionStatusRejected:
            {
                context.Set("operation_status", OperationContractConstants.ExecutionStatusRejected);
                context.SetMetadata("error", new JsonObject
                {
                    ["code"] = result.Error?.Code,
                    ["message"] = result.Error?.Message
                });
                var transition = WorkflowExpressionEvaluator.SelectTransition(
                    step,
                    context.ToElement(),
                    null,
                    conditionalOnly: true);
                if (transition is not null)
                {
                    return new StepOutcome(false, instance with { Context = context.ToElement() }, transition.To);
                }

                var rejected = await SetInstanceAsync(
                    instance with { Context = context.ToElement() },
                    WorkflowContractConstants.InstanceStatusRejected,
                    step.StepId,
                    now,
                    context.ToElement(),
                    now,
                    cancellationToken).ConfigureAwait(false);
                return new StepOutcome(true, rejected);
            }

            case OperationContractConstants.ExecutionStatusOutcomeUnknown:
            case OperationContractConstants.ExecutionStatusInProgress:
            {
                context.RecordOriginalFailure(step.StepId, result, now);
                context.SetMetadata("error", new JsonObject
                {
                    ["code"] = result.Error?.Code ?? WorkflowErrorCodes.Failed,
                    ["message"] = result.Status == OperationContractConstants.ExecutionStatusOutcomeUnknown
                        ? "Operation outcome is unknown; the step is not retried automatically."
                        : "Operation is still in progress; manual recovery is required."
                });
                var manual = await SetInstanceAsync(
                    instance with { Context = context.ToElement() },
                    WorkflowContractConstants.InstanceStatusManualRecovery,
                    step.StepId,
                    now,
                    context.ToElement(),
                    null,
                    cancellationToken).ConfigureAwait(false);
                return new StepOutcome(true, manual);
            }

            default:
                return await HandleOperationFailureAsync(
                    instance,
                    step,
                    context,
                    result,
                    principal,
                    applicationCode,
                    now,
                    cancellationToken).ConfigureAwait(false);
        }
    }

    private async Task<StepOutcome> HandleOperationFailureAsync(
        WorkflowInstance instance,
        WorkflowStep step,
        WorkflowContext context,
        OperationExecutionResult originalResult,
        PrincipalContext principal,
        string applicationCode,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        context.RecordOriginalFailure(step.StepId, originalResult, now);

        var compensationOperationId = step.CompensationOperationId;
        if (string.IsNullOrWhiteSpace(compensationOperationId))
        {
            compensationOperationId = await TryGetCompensationOperationIdAsync(applicationCode, step, cancellationToken)
                .ConfigureAwait(false);
        }

        if (string.IsNullOrWhiteSpace(compensationOperationId))
        {
            context.SetMetadata("error", new JsonObject
            {
                ["code"] = originalResult.Error?.Code ?? WorkflowErrorCodes.Failed,
                ["message"] = originalResult.Error?.Message ?? "Operation step failed."
            });
            var failed = await SetInstanceAsync(
                instance with { Context = context.ToElement() },
                WorkflowContractConstants.InstanceStatusFailed,
                step.StepId,
                now,
                context.ToElement(),
                now,
                cancellationToken).ConfigureAwait(false);
            return new StepOutcome(true, failed);
        }

        OperationExecutionResult compensationResult;
        try
        {
            var compensationInput = WorkflowExpressionEvaluator.BuildOperationInput(
                step,
                context.ToElement(),
                context.GetInputElement());
            var compensationRequest = new OperationRequest
            {
                OperationId = compensationOperationId,
                OperationVersion = null,
                Input = compensationInput,
                TargetRecordId = instance.TargetRecordId ?? context.TargetRecordId,
                IdempotencyKey = $"workflow:{instance.Id:D}:{step.StepId}:compensation"
            };
            compensationResult = await _operations.ExecuteAsync(
                new OperationExecuteCommand(applicationCode, compensationRequest, principal, instance.CorrelationId),
                cancellationToken).ConfigureAwait(false);
        }
        catch (OperationException exception)
        {
            compensationResult = new OperationExecutionResult
            {
                ExecutionId = Guid.Empty,
                Status = OperationContractConstants.ExecutionStatusFailed,
                OperationId = compensationOperationId,
                OperationVersion = 0,
                Error = new OperationExecutionError
                {
                    Code = exception.Code,
                    Message = exception.Message
                },
                CorrelationId = instance.CorrelationId,
                CompletedAt = _timeProvider.GetUtcNow()
            };
        }

        context.RecordCompensation(step.StepId, compensationOperationId, compensationResult, now);

        if (string.Equals(compensationResult.Status, OperationContractConstants.ExecutionStatusSucceeded, StringComparison.Ordinal))
        {
            context.SetMetadata("error", new JsonObject
            {
                ["code"] = WorkflowErrorCodes.Failed,
                ["message"] = "Operation step failed; compensation operation succeeded.",
                ["original_error_code"] = originalResult.Error?.Code,
                ["compensation_operation_id"] = compensationOperationId
            });
            var failed = await SetInstanceAsync(
                instance with { Context = context.ToElement() },
                WorkflowContractConstants.InstanceStatusFailed,
                step.StepId,
                now,
                context.ToElement(),
                now,
                cancellationToken).ConfigureAwait(false);
            return new StepOutcome(true, failed);
        }

        context.SetMetadata("error", new JsonObject
        {
            ["code"] = WorkflowErrorCodes.Failed,
            ["message"] = "Operation step failed and compensation did not succeed; manual recovery is required.",
            ["original_error_code"] = originalResult.Error?.Code,
            ["compensation_operation_id"] = compensationOperationId,
            ["compensation_status"] = compensationResult.Status,
            ["compensation_error_code"] = compensationResult.Error?.Code,
            ["compensation_error_message"] = compensationResult.Error?.Message
        });
        var manual = await SetInstanceAsync(
            instance with { Context = context.ToElement() },
            WorkflowContractConstants.InstanceStatusManualRecovery,
            step.StepId,
            now,
            context.ToElement(),
            null,
            cancellationToken).ConfigureAwait(false);
        return new StepOutcome(true, manual);
    }

    private async Task<string?> TryGetCompensationOperationIdAsync(
        string applicationCode,
        WorkflowStep step,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(step.OperationId))
        {
            return null;
        }

        try
        {
            var record = await _operationDefinitions
                .GetPublishedAsync(applicationCode, step.OperationId, step.OperationVersion, cancellationToken)
                .ConfigureAwait(false);
            return record?.Document?.CompensationPolicy?.CompensationOperationId;
        }
        catch (OperationException)
        {
            return null;
        }
    }

    private async Task<WorkflowInstanceDetail> AdvanceAfterTaskAsync(
        WorkflowInstance instance,
        WorkflowDefinitionDocument definition,
        HumanTask task,
        PrincipalContext? actingPrincipal,
        CancellationToken cancellationToken)
    {
        var now = _timeProvider.GetUtcNow();
        var context = new WorkflowContext(instance.Context);
        if (task.Result is { } resultElement && resultElement.ValueKind == JsonValueKind.Object)
        {
            context.MergeObject(resultElement);
        }

        context.Set("task_status", task.Status);
        context.SetMetadata("last_task_step_id", task.StepId);
        context.RecordTaskResult(task.StepId, task.Result);

        var step = definition.Steps.FirstOrDefault(candidate => candidate.StepId == task.StepId)
            ?? throw new WorkflowException(
                WorkflowErrorCodes.StepNotFound,
                $"Workflow step '{task.StepId}' was not found in the locked definition version.",
                404);

        if (string.Equals(task.Status, WorkflowContractConstants.TaskStatusCancelled, StringComparison.Ordinal))
        {
            var cancelled = await SetInstanceAsync(
                instance with { Context = context.ToElement() },
                WorkflowContractConstants.InstanceStatusCancelled,
                task.StepId,
                now,
                context.ToElement(),
                now,
                cancellationToken).ConfigureAwait(false);
            return await BuildDetailAsync(cancelled, cancellationToken).ConfigureAwait(false);
        }

        if (string.Equals(task.Status, WorkflowContractConstants.TaskStatusCompleted, StringComparison.Ordinal))
        {
            context.Set("task_decision", ReadStringProperty(task.Result, "decision") ?? "completed");
            var transition = WorkflowExpressionEvaluator.SelectTransition(
                step,
                context.ToElement(),
                task.Result,
                conditionalOnly: false);
            if (transition is null)
            {
                return await FailInstanceAsync(
                    instance,
                    step.StepId,
                    context,
                    WorkflowErrorCodes.TransitionInvalid,
                    $"No transition matched after HumanTask '{step.StepId}' completed.",
                    now,
                    cancellationToken).ConfigureAwait(false);
            }

            return await ContinueAsync(
                instance with { Context = context.ToElement() },
                definition,
                transition.To,
                actingPrincipal,
                cancellationToken).ConfigureAwait(false);
        }

        if (string.Equals(task.Status, WorkflowContractConstants.TaskStatusRejected, StringComparison.Ordinal))
        {
            context.Set("task_decision", ReadStringProperty(task.Result, "decision") ?? "rejected");
            var transition = WorkflowExpressionEvaluator.SelectTransition(
                step,
                context.ToElement(),
                task.Result,
                conditionalOnly: true);
            if (transition is null)
            {
                var rejected = await SetInstanceAsync(
                    instance with { Context = context.ToElement() },
                    WorkflowContractConstants.InstanceStatusRejected,
                    step.StepId,
                    now,
                    context.ToElement(),
                    now,
                    cancellationToken).ConfigureAwait(false);
                return await BuildDetailAsync(rejected, cancellationToken).ConfigureAwait(false);
            }

            return await ContinueAsync(
                instance with { Context = context.ToElement() },
                definition,
                transition.To,
                actingPrincipal,
                cancellationToken).ConfigureAwait(false);
        }

        if (string.Equals(task.Status, WorkflowContractConstants.TaskStatusExpired, StringComparison.Ordinal))
        {
            context.Set("task_decision", "expired");
            var transition = WorkflowExpressionEvaluator.SelectTransition(
                step,
                context.ToElement(),
                null,
                conditionalOnly: true);
            if (transition is null)
            {
                return await FailInstanceAsync(
                    instance,
                    step.StepId,
                    context,
                    WorkflowErrorCodes.Failed,
                    $"HumanTask '{step.StepId}' expired and no timeout transition matched.",
                    now,
                    cancellationToken).ConfigureAwait(false);
            }

            return await ContinueAsync(
                instance with { Context = context.ToElement() },
                definition,
                transition.To,
                actingPrincipal,
                cancellationToken).ConfigureAwait(false);
        }

        return await FailInstanceAsync(
            instance,
            step.StepId,
            context,
            WorkflowErrorCodes.TaskTransitionInvalid,
            $"HumanTask '{step.StepId}' ended in unsupported status '{task.Status}'.",
            now,
            cancellationToken).ConfigureAwait(false);
    }

    private async Task<WorkflowInstanceDetail> AdvanceAfterWaitAsync(
        WorkflowInstance instance,
        WorkflowDefinitionDocument definition,
        WaitState wait,
        JsonElement? payload,
        string? eventId,
        PrincipalContext? actingPrincipal,
        CancellationToken cancellationToken)
    {
        var now = _timeProvider.GetUtcNow();
        var context = new WorkflowContext(instance.Context);
        context.Set("wait_status", wait.Status);
        if (payload is { } payloadElement && payloadElement.ValueKind == JsonValueKind.Object)
        {
            context.MergeObject(payloadElement);
        }

        if (string.Equals(wait.WaitType, WorkflowContractConstants.WaitTypeEvent, StringComparison.Ordinal)
            && payload is { } eventPayload)
        {
            context.RecordEvent(wait.StepId, eventId ?? "delivered", eventPayload, now);
        }

        var step = definition.Steps.FirstOrDefault(candidate => candidate.StepId == wait.StepId)
            ?? throw new WorkflowException(
                WorkflowErrorCodes.StepNotFound,
                $"Workflow step '{wait.StepId}' was not found in the locked definition version.",
                404);

        if (string.Equals(wait.Status, WorkflowContractConstants.WaitStatusCancelled, StringComparison.Ordinal))
        {
            var cancelled = await SetInstanceAsync(
                instance with { Context = context.ToElement() },
                WorkflowContractConstants.InstanceStatusCancelled,
                wait.StepId,
                now,
                context.ToElement(),
                now,
                cancellationToken).ConfigureAwait(false);
            return await BuildDetailAsync(cancelled, cancellationToken).ConfigureAwait(false);
        }

        WorkflowTransition? transition;
        if (string.Equals(wait.WaitType, WorkflowContractConstants.WaitTypeTimer, StringComparison.Ordinal)
            && string.Equals(wait.Status, WorkflowContractConstants.WaitStatusCompleted, StringComparison.Ordinal))
        {
            transition = WorkflowExpressionEvaluator.SelectTransition(
                step,
                context.ToElement(),
                null,
                conditionalOnly: false);
        }
        else if (string.Equals(wait.Status, WorkflowContractConstants.WaitStatusExpired, StringComparison.Ordinal))
        {
            context.Set("event_status", "timeout");
            transition = WorkflowExpressionEvaluator.SelectTransition(
                step,
                context.ToElement(),
                null,
                conditionalOnly: true);
        }
        else
        {
            context.Set("event_status", "received");
            transition = WorkflowExpressionEvaluator.SelectTransition(
                step,
                context.ToElement(),
                payload,
                conditionalOnly: false);
        }

        if (transition is null)
        {
            return await FailInstanceAsync(
                instance,
                step.StepId,
                context,
                WorkflowErrorCodes.WaitTransitionInvalid,
                $"No transition matched for wait step '{step.StepId}' in status '{wait.Status}'.",
                now,
                cancellationToken).ConfigureAwait(false);
        }

        return await ContinueAsync(
            instance with { Context = context.ToElement() },
            definition,
            transition.To,
            actingPrincipal,
            cancellationToken).ConfigureAwait(false);
    }

    private async Task<WorkflowInstanceDetail> FailInstanceAsync(
        WorkflowInstance instance,
        string stepId,
        WorkflowContext context,
        string errorCode,
        string message,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        context.SetMetadata("error", new JsonObject
        {
            ["code"] = errorCode,
            ["message"] = message
        });
        var failed = await SetInstanceAsync(
            instance with { Context = context.ToElement() },
            WorkflowContractConstants.InstanceStatusFailed,
            stepId,
            now,
            context.ToElement(),
            now,
            cancellationToken).ConfigureAwait(false);
        return await BuildDetailAsync(failed, cancellationToken).ConfigureAwait(false);
    }

    private async Task<WorkflowInstance> SetInstanceAsync(
        WorkflowInstance instance,
        string status,
        string? currentStepId,
        DateTimeOffset now,
        JsonElement? context,
        DateTimeOffset? completedAt,
        CancellationToken cancellationToken)
    {
        EnsureInstanceStatusTransition(instance.Status, status);
        var updated = instance with
        {
            Status = status,
            CurrentStepId = currentStepId,
            Context = context ?? instance.Context,
            UpdatedAt = now,
            CompletedAt = completedAt ?? instance.CompletedAt
        };
        await _store.UpdateInstanceAsync(updated, cancellationToken).ConfigureAwait(false);
        return updated;
    }

    private async Task<WorkflowDefinitionDocument> LoadLockedDefinitionAsync(
        WorkflowInstance instance,
        CancellationToken cancellationToken)
    {
        var record = await _definitions
            .GetPublishedByApplicationIdAsync(
                instance.ApplicationDbId,
                instance.WorkflowId,
                instance.WorkflowVersion,
                cancellationToken)
            .ConfigureAwait(false);
        if (record?.Document is null)
        {
            throw new WorkflowException(
                WorkflowErrorCodes.VersionMismatch,
                $"Locked workflow definition '{instance.WorkflowId}' version {instance.WorkflowVersion} is not available.",
                409);
        }

        WorkflowVersionPolicy.EnsureDefinitionMatchesInstance(instance, record.Document);
        return record.Document;
    }

    private async Task<PrincipalContext> ResolvePrincipalAsync(
        WorkflowInstance instance,
        CancellationToken cancellationToken) =>
        await ResolvePrincipalAsync(
            instance.PrincipalId,
            instance.ActiveDepartmentId,
            cancellationToken).ConfigureAwait(false);

    private async Task<PrincipalContext> ResolvePrincipalAsync(
        Guid principalId,
        Guid? activeDepartmentId,
        CancellationToken cancellationToken)
    {
        try
        {
            var principal = await _principalDirectory
                .GetByIdAsync(principalId, activeDepartmentId, cancellationToken)
                .ConfigureAwait(false);
            if (principal is not null)
            {
                return principal;
            }
        }
        catch (AuthorizationException)
        {
            // Fall through to a minimal server-built context below.
        }

        return new PrincipalContext(
            principalId,
            "workflow",
            "workflow",
            activeDepartmentId,
            [],
            [],
            IsActive: true);
    }

    private async Task<PrincipalContext> ResolveTaskActorAsync(
        WorkflowInstance instance,
        HumanTask task,
        CancellationToken cancellationToken) =>
        task.CompletedBy is { } completedBy
            ? await ResolvePrincipalAsync(
                    completedBy,
                    instance.ActiveDepartmentId,
                    cancellationToken)
                .ConfigureAwait(false)
            : await ResolvePrincipalAsync(instance, cancellationToken).ConfigureAwait(false);

    private async Task<PrincipalContext> ResolveRecoveryPrincipalAsync(
        WorkflowInstance instance,
        CancellationToken cancellationToken)
    {
        if (Guid.TryParse(new WorkflowContext(instance.Context).StepPrincipalId, out var stepPrincipalId))
        {
            return await ResolvePrincipalAsync(
                    stepPrincipalId,
                    instance.ActiveDepartmentId,
                    cancellationToken)
                .ConfigureAwait(false);
        }

        var actorId = (await _store
                .ListHumanTasksAsync(instance.Id, cancellationToken)
                .ConfigureAwait(false))
            .Where(task => task.CompletedBy is not null)
            .OrderByDescending(task => task.CompletedAt ?? task.CreatedAt)
            .Select(task => task.CompletedBy)
            .FirstOrDefault();
        return actorId is { } principalId
            ? await ResolvePrincipalAsync(
                    principalId,
                    instance.ActiveDepartmentId,
                    cancellationToken)
                .ConfigureAwait(false)
            : await ResolvePrincipalAsync(instance, cancellationToken).ConfigureAwait(false);
    }

    private async Task<WorkflowInstanceDetail> RecoverTerminalTaskAsync(
        HumanTask task,
        PrincipalContext actingPrincipal,
        CancellationToken cancellationToken)
    {
        var instance = await _store.GetInstanceAsync(task.InstanceId, cancellationToken).ConfigureAwait(false)
            ?? throw InstanceNotFound(task.InstanceId);
        if (!string.Equals(instance.CurrentStepId, task.StepId, StringComparison.Ordinal))
        {
            if (string.Equals(instance.Status, WorkflowContractConstants.InstanceStatusRunning, StringComparison.Ordinal)
                && !string.IsNullOrWhiteSpace(instance.CurrentStepId))
            {
                var definition = await LoadLockedDefinitionAsync(instance, cancellationToken).ConfigureAwait(false);
                await ContinueAsync(
                    instance,
                    definition,
                    instance.CurrentStepId,
                    actingPrincipal,
                    cancellationToken).ConfigureAwait(false);
                return await BuildDetailAsync(
                        await _store.GetInstanceAsync(instance.Id, cancellationToken).ConfigureAwait(false)
                        ?? instance,
                        cancellationToken)
                    .ConfigureAwait(false);
            }

            return await BuildDetailAsync(instance, cancellationToken).ConfigureAwait(false);
        }

        var lockedDefinition = await LoadLockedDefinitionAsync(instance, cancellationToken).ConfigureAwait(false);
        return await AdvanceAfterTaskAsync(
            instance,
            lockedDefinition,
            task,
            actingPrincipal,
            cancellationToken).ConfigureAwait(false);
    }

    private async Task<WorkflowInstanceDetail> BuildDetailAsync(
        WorkflowInstance instance,
        CancellationToken cancellationToken)
    {
        var tasks = await _store.ListHumanTasksAsync(instance.Id, cancellationToken).ConfigureAwait(false);
        var waits = await _store.ListWaitStatesAsync(instance.Id, cancellationToken).ConfigureAwait(false);
        var events = await _store.ListInboxEventsAsync(instance.Id, cancellationToken).ConfigureAwait(false);
        return new WorkflowInstanceDetail(instance, tasks, waits, events);
    }

    private static HumanTask CreateHumanTask(
        WorkflowInstance instance,
        WorkflowStep step,
        DateTimeOffset now)
    {
        var taskDefinition = step.Task
            ?? throw new WorkflowException(
                WorkflowErrorCodes.StepConfigInvalid,
                $"HumanTask step '{step.StepId}' requires task configuration.",
                422);
        var context = new WorkflowContext(instance.Context);
        var input = context.GetInputElement();
        return new HumanTask
        {
            Id = Guid.NewGuid(),
            InstanceId = instance.Id,
            StepId = step.StepId,
            Title = taskDefinition.Title,
            Description = taskDefinition.Description,
            AssigneePrincipalId = null,
            CandidateRoles = taskDefinition.CandidateRoles ?? [],
            CandidateDepartments = taskDefinition.CandidateDepartments ?? [],
            Status = WorkflowContractConstants.TaskStatusPending,
            InputSchema = taskDefinition.InputSchema is { } schema ? schema.Clone() : null,
            Input = input,
            Result = null,
            DueAt = taskDefinition.DueSeconds is { } dueSeconds ? now.AddSeconds(dueSeconds) : null,
            Priority = taskDefinition.Priority ?? WorkflowContractConstants.DefaultTaskPriority,
            CreatedAt = now,
            ClaimedAt = null,
            ClaimedBy = null,
            CompletedAt = null,
            CompletedBy = null
        };
    }

    private static string ResolveEntryStepId(WorkflowDefinitionDocument definition)
    {
        var targets = new HashSet<string>(StringComparer.Ordinal);
        foreach (var step in definition.Steps)
        {
            foreach (var transition in step.Transitions ?? [])
            {
                if (!string.IsNullOrWhiteSpace(transition.To))
                {
                    targets.Add(transition.To);
                }
            }
        }

        var entry = definition.Steps.FirstOrDefault(step => !targets.Contains(step.StepId));
        return entry?.StepId
            ?? throw new WorkflowException(
                WorkflowErrorCodes.DefinitionInvalid,
                "Workflow definition has no entry step.",
                422);
    }

    private static bool CanAdvanceFromStep(WorkflowInstance? instance, string stepId)
    {
        if (instance is null
            || WorkflowStateMachine.IsTerminalInstanceStatus(instance.Status)
            || !string.Equals(instance.CurrentStepId, stepId, StringComparison.Ordinal))
        {
            return false;
        }

        return string.Equals(instance.Status, WorkflowContractConstants.InstanceStatusWaiting, StringComparison.Ordinal)
            || string.Equals(instance.Status, WorkflowContractConstants.InstanceStatusRunning, StringComparison.Ordinal);
    }

    private static void EnsureInstanceStatusTransition(string from, string to)
    {
        if (string.Equals(from, to, StringComparison.Ordinal))
        {
            return;
        }

        if (WorkflowStateMachine.CanTransitionInstance(from, to))
        {
            return;
        }

        if (string.Equals(to, WorkflowContractConstants.InstanceStatusManualRecovery, StringComparison.Ordinal)
            && WorkflowStateMachine.CanTransitionInstance(from, WorkflowContractConstants.InstanceStatusFailed)
            && WorkflowStateMachine.CanTransitionInstance(
                WorkflowContractConstants.InstanceStatusFailed,
                WorkflowContractConstants.InstanceStatusManualRecovery))
        {
            return;
        }

        WorkflowStateMachine.EnsureInstanceTransition(from, to);
    }

    private async Task EnsureApplicationRuntimeAccessByCodeAsync(
        PrincipalContext principal,
        string applicationCode,
        CancellationToken cancellationToken)
    {
        var application = await _applications.GetByCodeAsync(applicationCode, cancellationToken).ConfigureAwait(false);
        if (application is null || !string.Equals(application.Status, "active", StringComparison.Ordinal))
        {
            throw new WorkflowException(WorkflowErrorCodes.DefinitionNotFound, "The application is unavailable.", 404);
        }

        await EnsureApplicationAccessAsync(principal, application.Id, application.ApplicationCode, cancellationToken)
            .ConfigureAwait(false);
    }

    private async Task EnsureApplicationRuntimeAccessByIdAsync(
        PrincipalContext principal,
        Guid applicationId,
        CancellationToken cancellationToken)
    {
        var application = await _applications.GetByIdAsync(applicationId, cancellationToken).ConfigureAwait(false);
        if (application is null || !string.Equals(application.Status, "active", StringComparison.Ordinal))
        {
            throw new WorkflowException(WorkflowErrorCodes.DefinitionNotFound, "The application is unavailable.", 404);
        }

        await EnsureApplicationAccessAsync(principal, application.Id, application.ApplicationCode, cancellationToken)
            .ConfigureAwait(false);
    }

    private async Task EnsureApplicationRuntimeAccessForInstanceAsync(
        PrincipalContext principal,
        Guid instanceId,
        CancellationToken cancellationToken)
    {
        var instance = await _store.GetInstanceAsync(instanceId, cancellationToken).ConfigureAwait(false)
            ?? throw InstanceNotFound(instanceId);
        await EnsureApplicationRuntimeAccessByIdAsync(principal, instance.ApplicationDbId, cancellationToken)
            .ConfigureAwait(false);
    }

    private async Task EnsureApplicationAccessAsync(
        PrincipalContext principal,
        Guid applicationId,
        string applicationCode,
        CancellationToken cancellationToken)
    {
        var decision = await _applicationAccessEvaluator.EvaluateAsync(
            principal,
            applicationId,
            applicationCode,
            cancellationToken).ConfigureAwait(false);
        if (decision.Allowed)
        {
            return;
        }

        var unavailable = string.Equals(
            decision.ReasonCode,
            AuthorizationErrorCodes.ServiceUnavailable,
            StringComparison.Ordinal);
        throw new WorkflowException(
            unavailable ? AuthorizationErrorCodes.ServiceUnavailable : AuthorizationErrorCodes.ApplicationAccessDenied,
            unavailable
                ? "Authorization service is temporarily unavailable."
                : "The principal is not authorized to access this application.",
            unavailable ? 503 : 403);
    }

    private static void EnsureBusinessPrincipal(PrincipalContext? principal)
    {
        if (principal is null)
        {
            throw new WorkflowException(
                WorkflowErrorCodes.Forbidden,
                "A business principal is required for workflow runtime operations.",
                403);
        }

        if (!principal.IsActive || principal.IsBootstrapCredential)
        {
            throw new WorkflowException(
                WorkflowErrorCodes.Forbidden,
                "An active non-bootstrap business principal is required for workflow runtime operations.",
                403);
        }
    }

    internal static bool HasInstanceAccess(PrincipalContext principal, WorkflowInstance instance)
    {
        if (principal.PrincipalId == instance.PrincipalId)
        {
            return true;
        }

        if (instance.ActiveDepartmentId is { } departmentId
            && principal.ManagedDepartmentIds.Contains(departmentId))
        {
            return true;
        }

        var roleCodes = principal.RoleCodes ?? [];
        if (roleCodes.Contains("workflow_admin", StringComparer.Ordinal)
            || roleCodes.Contains("platform_admin", StringComparer.Ordinal))
        {
            return true;
        }

        return false;
    }

    private static void EnsureInstanceAccess(PrincipalContext principal, WorkflowInstance instance)
    {
        if (HasInstanceAccess(principal, instance))
        {
            return;
        }

        throw new WorkflowException(
            WorkflowErrorCodes.Forbidden,
            "The principal is not authorized to access this workflow instance.",
            403);
    }

    private async Task EnsureInstanceReadAccessAsync(
        PrincipalContext principal,
        WorkflowInstance instance,
        CancellationToken cancellationToken)
    {
        if (HasInstanceAccess(principal, instance))
        {
            return;
        }

        var isCurrentParticipant = (await _store
                .ListHumanTasksAsync(instance.Id, cancellationToken)
                .ConfigureAwait(false))
            .Any(task =>
                task.Status is WorkflowContractConstants.TaskStatusPending
                    or WorkflowContractConstants.TaskStatusClaimed
                && IsTaskVisibleTo(principal, task));
        if (isCurrentParticipant)
        {
            return;
        }

        throw new WorkflowException(
            WorkflowErrorCodes.Forbidden,
            "The principal is not authorized to access this workflow instance.",
            403);
    }

    private static void EnsureCanHandleTask(PrincipalContext principal, HumanTask task)
    {
        if (task.AssigneePrincipalId == principal.PrincipalId)
        {
            return;
        }

        if (!IsCandidateAuthorized(principal, task))
        {
            throw new WorkflowException(
                WorkflowErrorCodes.Forbidden,
                "The principal is not authorized to handle this HumanTask.",
                403);
        }
    }

    internal static bool IsTaskVisibleTo(PrincipalContext principal, HumanTask task)
    {
        if (!principal.IsActive || principal.IsBootstrapCredential)
        {
            return false;
        }

        return task.AssigneePrincipalId == principal.PrincipalId || IsCandidateAuthorized(principal, task);
    }

    private static bool IsCandidateAuthorized(PrincipalContext principal, HumanTask task)
    {
        if (!principal.IsActive || principal.IsBootstrapCredential)
        {
            return false;
        }

        var candidateRoles = task.CandidateRoles ?? [];
        if (candidateRoles.Count > 0)
        {
            var roleCodes = principal.RoleCodes ?? [];
            if (!candidateRoles.Any(role => roleCodes.Contains(role, StringComparer.Ordinal)))
            {
                return false;
            }
        }

        var candidateDepartments = task.CandidateDepartments ?? [];
        if (candidateDepartments.Count > 0)
        {
            var departmentIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (principal.ActiveDepartmentId is { } activeDepartmentId)
            {
                departmentIds.Add(activeDepartmentId.ToString("D"));
                departmentIds.Add(activeDepartmentId.ToString("N"));
            }

            foreach (var membership in principal.DepartmentMemberships)
            {
                departmentIds.Add(membership.DepartmentId.ToString("D"));
                departmentIds.Add(membership.DepartmentId.ToString("N"));
            }

            if (!candidateDepartments.Any(candidate =>
                    !string.IsNullOrWhiteSpace(candidate) && departmentIds.Contains(candidate.Trim())))
            {
                return false;
            }
        }

        return true;
    }

    private static bool JsonElementsEqual(JsonElement? left, JsonElement? right)
    {
        if (left is null && right is null)
        {
            return true;
        }

        if (left is null || right is null)
        {
            return false;
        }

        return JsonNode.DeepEquals(
            JsonNode.Parse(left.Value.GetRawText()),
            JsonNode.Parse(right.Value.GetRawText()));
    }

    private static string? ReadStringProperty(JsonElement? element, string propertyName)
    {
        if (element is { ValueKind: JsonValueKind.Object } value
            && value.TryGetProperty(propertyName, out var property)
            && property.ValueKind == JsonValueKind.String)
        {
            return property.GetString();
        }

        return null;
    }

    private static WorkflowException InstanceNotFound(Guid instanceId) =>
        new(
            WorkflowErrorCodes.InstanceNotFound,
            $"Workflow instance '{instanceId:D}' was not found.",
            404);

    private static WorkflowException TaskNotFound(Guid taskId) =>
        new(
            WorkflowErrorCodes.TaskNotFound,
            $"HumanTask '{taskId:D}' was not found.",
            404);

    private sealed record StepOutcome(bool Terminal, WorkflowInstance Instance, string? NextStepId = null);
}
