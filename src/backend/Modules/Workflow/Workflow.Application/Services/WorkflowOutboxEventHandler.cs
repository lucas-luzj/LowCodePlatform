using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using LowCodePlatform.Authorization.Application.Abstractions;
using LowCodePlatform.Authorization.Contracts;
using LowCodePlatform.Operation.Application.Abstractions;
using LowCodePlatform.Operation.Application.Services;
using LowCodePlatform.Operation.Contracts;
using LowCodePlatform.Workflow.Application.Abstractions;
using LowCodePlatform.Workflow.Contracts;

namespace LowCodePlatform.Workflow.Application.Services;

/// <summary>
/// Consumes Operation-owned workflow action events. Operation remains the sole outbox lease
/// owner; this handler validates the immutable acceptance envelope and delegates execution to
/// the existing Workflow runtime.
/// </summary>
public sealed class WorkflowOutboxEventHandler : IOutboxEventTypeHandler
{
    private static readonly IReadOnlySet<string> RegisteredEventTypes = new HashSet<string>(StringComparer.Ordinal)
    {
        OperationContractConstants.WorkflowStartRequestedEvent,
        OperationContractConstants.WorkflowTaskActionRequestedEvent
    };

    private readonly IWorkflowRuntime _runtime;
    private readonly IWorkflowActionPort _actionPort;
    private readonly IOperationTransactionRunner _operationTransactions;
    private readonly IOperationDefinitionRepository _operationDefinitions;
    private readonly IPrincipalDirectory _principalDirectory;
    private readonly IWorkflowStore _store;
    private readonly IWorkflowTaskInputAuthorizationPort? _taskInputAuthorizationPort;
    private readonly IWorkflowTaskInputProtector? _taskInputProtector;

    public WorkflowOutboxEventHandler(
        IWorkflowRuntime runtime,
        IWorkflowActionPort actionPort,
        IOperationTransactionRunner operationTransactions,
        IOperationDefinitionRepository operationDefinitions,
        IPrincipalDirectory principalDirectory,
        IWorkflowStore store,
        IWorkflowTaskInputAuthorizationPort? taskInputAuthorizationPort = null,
        IWorkflowTaskInputProtector? taskInputProtector = null)
    {
        _runtime = runtime ?? throw new ArgumentNullException(nameof(runtime));
        _actionPort = actionPort ?? throw new ArgumentNullException(nameof(actionPort));
        _operationTransactions = operationTransactions ?? throw new ArgumentNullException(nameof(operationTransactions));
        _operationDefinitions = operationDefinitions ?? throw new ArgumentNullException(nameof(operationDefinitions));
        _principalDirectory = principalDirectory ?? throw new ArgumentNullException(nameof(principalDirectory));
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _taskInputAuthorizationPort = taskInputAuthorizationPort;
        _taskInputProtector = taskInputProtector;
    }

    public IReadOnlySet<string> EventTypes => RegisteredEventTypes;

    public async Task<OutboxDeliveryResult> HandleAsync(
        OutboxEvent evt,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(evt);
        if (!RegisteredEventTypes.Contains(evt.EventType))
            return OutboxDeliveryResult.NonRetryable("Workflow consumer received an unsupported event type.");
        if (evt.ExecutionId is not { } executionId)
            return OutboxDeliveryResult.NonRetryable("Workflow action event has no execution identity.");

        OperationExecutionRecord? acceptedExecution = null;
        try
        {
            if (evt.Payload.ValueKind != JsonValueKind.Object)
                return await RejectEnvelopeAndFinalizeAsync(
                    evt,
                    executionId,
                    "Workflow action event payload is not an object.",
                    cancellationToken).ConfigureAwait(false);

            var payload = evt.Payload;
            if (!TryGetGuid(payload, "operation_execution_id", out var payloadExecutionId)
                || payloadExecutionId != executionId)
            {
                return await RejectEnvelopeAndFinalizeAsync(
                    evt,
                    executionId,
                    "Workflow action execution identity does not match its outbox record.",
                    cancellationToken).ConfigureAwait(false);
            }

            // The outbox payload is not an authority for identity or roles. Re-read the
            // Operation acceptance row and rebuild the principal from the server directory.
            var execution = await _operationTransactions.ExecuteAsync(
                (transaction, token) => transaction.GetExecutionAsync(executionId, token),
                cancellationToken).ConfigureAwait(false);
            if (execution is null
                || execution.Id != executionId
                || execution.ApplicationId != evt.ApplicationId)
            {
                return OutboxDeliveryResult.NonRetryable("Workflow action has no matching accepted Operation execution.");
            }

            if (string.Equals(execution.Status, OperationContractConstants.ExecutionStatusSucceeded, StringComparison.Ordinal)
                && string.Equals(execution.ResultCode, OperationContractConstants.WorkflowActionSucceededResultCode, StringComparison.Ordinal))
            {
                return OutboxDeliveryResult.Success();
            }

            if (string.Equals(execution.Status, OperationContractConstants.ExecutionStatusFailed, StringComparison.Ordinal)
                && string.Equals(execution.ResultCode, OperationContractConstants.WorkflowActionFailedResultCode, StringComparison.Ordinal))
            {
                return OutboxDeliveryResult.NonRetryable("Workflow action previously completed with a non-retryable failure.");
            }

            var accepted = string.Equals(execution.Status, OperationContractConstants.ExecutionStatusAccepted, StringComparison.Ordinal)
                && string.Equals(execution.ResultCode, OperationContractConstants.WorkflowAcceptedResultCode, StringComparison.Ordinal);
            var inProgress = string.Equals(execution.Status, OperationContractConstants.ExecutionStatusInProgress, StringComparison.Ordinal)
                && string.Equals(execution.ResultCode, OperationContractConstants.WorkflowAcceptedResultCode, StringComparison.Ordinal);
            if (!accepted && !inProgress)
            {
                return OutboxDeliveryResult.NonRetryable("Workflow action has no matching accepted Operation execution.");
            }

            acceptedExecution = execution;
            var applicationCode = ReadRequiredString(payload, "application_code");
            var operationDefinitionRecord = await _operationDefinitions.GetPublishedAsync(
                applicationCode,
                execution.OperationId,
                execution.OperationVersion,
                cancellationToken).ConfigureAwait(false);
            if (operationDefinitionRecord is null
                || operationDefinitionRecord.Document is null
                || operationDefinitionRecord.ApplicationDbId != evt.ApplicationId
                || !string.Equals(operationDefinitionRecord.Status, OperationContractConstants.LifecyclePublished, StringComparison.Ordinal)
                || !string.Equals(operationDefinitionRecord.OperationId, execution.OperationId, StringComparison.Ordinal)
                || operationDefinitionRecord.Version != execution.OperationVersion)
            {
                return await RejectAndFinalizeAsync(
                    execution,
                    evt,
                    "Workflow action parent Operation identity is unavailable or mismatched.",
                    cancellationToken).ConfigureAwait(false);
            }

            var operationDocument = operationDefinitionRecord.Document;
            var workflowBinding = operationDocument.WorkflowBinding;
            var expectedOperationKind = string.Equals(
                evt.EventType,
                OperationContractConstants.WorkflowStartRequestedEvent,
                StringComparison.Ordinal)
                    ? OperationContractConstants.OperationKindWorkflowStart
                    : OperationContractConstants.OperationKindWorkflowTaskAction;
            var payloadWorkflowId = ReadRequiredString(payload, "workflow_id");
            if (!string.Equals(operationDocument.OperationKind, expectedOperationKind, StringComparison.Ordinal)
                || operationDocument.Authorization is null
                || string.IsNullOrWhiteSpace(operationDocument.Authorization.Action)
                || workflowBinding is null
                || !string.Equals(workflowBinding.WorkflowId, payloadWorkflowId, StringComparison.Ordinal))
            {
                return await RejectAndFinalizeAsync(
                    execution,
                    evt,
                    "Workflow action payload does not match its published parent Operation binding.",
                    cancellationToken).ConfigureAwait(false);
            }

            if (string.Equals(evt.EventType, OperationContractConstants.WorkflowStartRequestedEvent, StringComparison.Ordinal))
            {
                var payloadWorkflowVersion = ReadRequiredInt32(payload, "workflow_version");
                if (workflowBinding.WorkflowVersion != payloadWorkflowVersion
                    || !string.Equals(
                        ReadRequiredString(payload, "target_entity_id"),
                        operationDocument.Target?.EntityId,
                        StringComparison.Ordinal)
                    || ReadOptionalGuid(payload, "target_record_id") != execution.TargetRecordId
                    || !payload.TryGetProperty("input", out var startInput)
                    || !string.Equals(
                        OperationInputHasher.ComputeSha256Hex(startInput),
                        execution.InputHash,
                        StringComparison.Ordinal)
                    || !string.Equals(
                        ReadOptionalString(payload, "idempotency_key"),
                        execution.IdempotencyKey,
                        StringComparison.Ordinal)
                    || !string.Equals(
                        ReadOptionalString(payload, "correlation_id"),
                        execution.CorrelationId,
                        StringComparison.Ordinal))
                {
                    return await RejectAndFinalizeAsync(
                        execution,
                        evt,
                        "Workflow start payload does not match its published parent Operation target/version.",
                        cancellationToken).ConfigureAwait(false);
                }
            }
            else if (!string.Equals(
                         workflowBinding.Action,
                         ReadRequiredString(payload, "action"),
                         StringComparison.Ordinal)
                     || !string.Equals(
                         ReadRequiredString(payload, "input_hash"),
                         execution.InputHash,
                         StringComparison.Ordinal)
                     || !string.Equals(
                         ReadOptionalString(payload, "correlation_id"),
                         execution.CorrelationId,
                         StringComparison.Ordinal))
            {
                return await RejectAndFinalizeAsync(
                    execution,
                    evt,
                    "Workflow task action does not match its published parent Operation binding.",
                    cancellationToken).ConfigureAwait(false);
            }

            var principal = await _principalDirectory.GetByIdAsync(
                execution.PrincipalId,
                execution.ActiveDepartmentId,
                cancellationToken).ConfigureAwait(false);
            if (principal is null || !principal.IsActive || principal.IsBootstrapCredential)
            {
                var rejected = OutboxDeliveryResult.NonRetryable("Workflow action principal is no longer active.");
                await FinalizeOperationExecutionAsync(acceptedExecution, evt, rejected, cancellationToken).ConfigureAwait(false);
                return rejected;
            }

            var delivery = string.Equals(
                evt.EventType,
                OperationContractConstants.WorkflowStartRequestedEvent,
                StringComparison.Ordinal)
                ? await HandleStartAsync(evt, payload, executionId, principal, cancellationToken).ConfigureAwait(false)
                : await HandleTaskActionAsync(
                    evt,
                    payload,
                    executionId,
                    execution.TargetRecordId,
                    operationDocument.Authorization.Action,
                    principal,
                    cancellationToken).ConfigureAwait(false);

            if (delivery.Outcome != OutboxDeliveryOutcome.RetryableFailure)
            {
                await FinalizeOperationExecutionAsync(acceptedExecution, evt, delivery, cancellationToken).ConfigureAwait(false);
            }

            return delivery;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (WorkflowException exception)
        {
            var delivery = exception.HttpStatusCode is >= 400 and < 500
                ? OutboxDeliveryResult.NonRetryable($"Workflow action rejected ({exception.Code}).")
                : OutboxDeliveryResult.Retryable($"Workflow action processing failed ({exception.Code}).");
            if (acceptedExecution is not null && delivery.Outcome != OutboxDeliveryOutcome.RetryableFailure)
                await FinalizeOperationExecutionAsync(acceptedExecution, evt, delivery, cancellationToken).ConfigureAwait(false);
            return delivery;
        }
        catch (AuthorizationException exception)
        {
            var delivery = exception.HttpStatusCode is >= 400 and < 500
                ? OutboxDeliveryResult.NonRetryable($"Workflow action principal rejected ({exception.Code}).")
                : OutboxDeliveryResult.Retryable($"Workflow action authorization unavailable ({exception.Code}).");
            if (acceptedExecution is not null && delivery.Outcome != OutboxDeliveryOutcome.RetryableFailure)
                await FinalizeOperationExecutionAsync(acceptedExecution, evt, delivery, cancellationToken).ConfigureAwait(false);
            return delivery;
        }
        catch (Exception)
        {
            // Do not persist raw exception messages: they may contain submitted values or SQL details.
            return OutboxDeliveryResult.Retryable("Workflow action processing failed.");
        }
    }

    private async Task<OutboxDeliveryResult> RejectEnvelopeAndFinalizeAsync(
        OutboxEvent evt,
        Guid executionId,
        string message,
        CancellationToken cancellationToken)
    {
        var acceptedExecution = await _operationTransactions.ExecuteAsync(
            (transaction, token) => transaction.GetExecutionAsync(executionId, token),
            cancellationToken).ConfigureAwait(false);
        if (acceptedExecution is not null
            && acceptedExecution.ApplicationId == evt.ApplicationId
            && (string.Equals(acceptedExecution.Status, OperationContractConstants.ExecutionStatusAccepted, StringComparison.Ordinal)
                || string.Equals(acceptedExecution.Status, OperationContractConstants.ExecutionStatusInProgress, StringComparison.Ordinal)))
        {
            return await RejectAndFinalizeAsync(
                acceptedExecution,
                evt,
                message,
                cancellationToken).ConfigureAwait(false);
        }

        return OutboxDeliveryResult.NonRetryable(message);
    }

    private async Task<OutboxDeliveryResult> RejectAndFinalizeAsync(
        OperationExecutionRecord acceptedExecution,
        OutboxEvent evt,
        string message,
        CancellationToken cancellationToken)
    {
        var delivery = OutboxDeliveryResult.NonRetryable(message);
        await FinalizeOperationExecutionAsync(acceptedExecution, evt, delivery, cancellationToken).ConfigureAwait(false);
        return delivery;
    }

    private async Task FinalizeOperationExecutionAsync(
        OperationExecutionRecord acceptedExecution,
        OutboxEvent evt,
        OutboxDeliveryResult delivery,
        CancellationToken cancellationToken)
    {
        var succeeded = delivery.IsSuccess;
        var completedAt = DateTimeOffset.UtcNow;
        var status = succeeded
            ? OperationContractConstants.ExecutionStatusSucceeded
            : OperationContractConstants.ExecutionStatusFailed;
        var resultCode = succeeded
            ? OperationContractConstants.WorkflowActionSucceededResultCode
            : OperationContractConstants.WorkflowActionFailedResultCode;
        var resultMessage = succeeded
            ? "Workflow action completed."
            : "Workflow action failed and will not be retried.";
        var output = JsonSerializer.SerializeToElement(new
        {
            event_type = evt.EventType,
            operation_execution_id = acceptedExecution.Id,
            delivery_status = succeeded ? "succeeded" : "non_retryable_failure"
        });
        var auditPayload = JsonSerializer.SerializeToElement(new
        {
            event_type = evt.EventType,
            result_code = resultCode,
            delivery_status = succeeded ? "succeeded" : "non_retryable_failure"
        });

        await _operationTransactions.ExecuteAsync(
            async (transaction, token) =>
            {
                var current = await transaction.GetExecutionAsync(acceptedExecution.Id, token).ConfigureAwait(false);
                if (current is null
                    || current.ApplicationId != evt.ApplicationId
                    || current.PrincipalId != acceptedExecution.PrincipalId)
                {
                    return true;
                }

                if (string.Equals(current.Status, OperationContractConstants.ExecutionStatusSucceeded, StringComparison.Ordinal)
                    || string.Equals(current.Status, OperationContractConstants.ExecutionStatusFailed, StringComparison.Ordinal))
                {
                    return true;
                }

                if (!(string.Equals(current.Status, OperationContractConstants.ExecutionStatusAccepted, StringComparison.Ordinal)
                    || (string.Equals(current.Status, OperationContractConstants.ExecutionStatusInProgress, StringComparison.Ordinal)
                        && string.Equals(current.ResultCode, OperationContractConstants.WorkflowAcceptedResultCode, StringComparison.Ordinal))))
                {
                    return true;
                }

                await transaction.UpdateExecutionAsync(
                    current.Id,
                    status,
                    resultCode,
                    resultMessage,
                    output,
                    completedAt,
                    token).ConfigureAwait(false);
                await transaction.InsertAuditAsync(
                    new OperationAuditRecord(
                        Guid.NewGuid(),
                        completedAt,
                        current.Id,
                        current.ApplicationId,
                        current.OperationId,
                        current.OperationVersion,
                        current.PrincipalId,
                        current.ActiveDepartmentId,
                        current.TargetEntityId,
                        current.TargetRecordId,
                        succeeded ? "workflow.action.completed" : "workflow.action.failed",
                        status,
                        current.CorrelationId,
                        current.InputHash,
                        current.RuleVersions,
                        auditPayload),
                    token).ConfigureAwait(false);
                return true;
            },
            cancellationToken).ConfigureAwait(false);
    }

    private async Task<OutboxDeliveryResult> HandleStartAsync(
        OutboxEvent evt,
        JsonElement payload,
        Guid executionId,
        PrincipalContext principal,
        CancellationToken cancellationToken)
    {
        var applicationCode = ReadRequiredString(payload, "application_code");
        var workflowId = ReadRequiredString(payload, "workflow_id");
        var workflowVersion = ReadRequiredInt32(payload, "workflow_version");
        if (workflowVersion < 1)
            return OutboxDeliveryResult.NonRetryable("Workflow start requires a pinned positive workflow_version.");

        var resolvedVersion = await _actionPort.ResolvePublishedWorkflowVersionAsync(
            evt.ApplicationId,
            applicationCode,
            workflowId,
            workflowVersion,
            cancellationToken).ConfigureAwait(false);
        if (resolvedVersion != workflowVersion)
            return OutboxDeliveryResult.NonRetryable("The pinned published workflow version is unavailable.");

        var command = new WorkflowStartCommand(
            applicationCode,
            workflowId,
            workflowVersion,
            ReadOptionalString(payload, "business_key"),
            ReadOptionalString(payload, "target_entity_id"),
            ReadOptionalGuid(payload, "target_record_id"),
            ReadOptionalElement(payload, "input"),
            ReadOptionalElement(payload, "context"),
            principal,
            evt.CorrelationId ?? ReadOptionalString(payload, "correlation_id"),
            executionId);

        await _runtime.StartAsync(command, cancellationToken).ConfigureAwait(false);
        return OutboxDeliveryResult.Success();
    }

    private async Task<OutboxDeliveryResult> HandleTaskActionAsync(
        OutboxEvent evt,
        JsonElement payload,
        Guid executionId,
        Guid? acceptedTargetRecordId,
        string authorizationAction,
        PrincipalContext principal,
        CancellationToken cancellationToken)
    {
        var taskId = ReadRequiredGuid(payload, "task_id");
        var expectedVersion = ReadRequiredInt32(payload, "expected_version");
        if (expectedVersion < 1)
            return OutboxDeliveryResult.NonRetryable("Workflow task action requires a positive expected_version.");
        var action = ReadRequiredString(payload, "action");
        JsonElement? taskInput = null;
        if (action is not ("claim" or "complete" or "reject" or "transfer"))
            return OutboxDeliveryResult.NonRetryable("Workflow task action is not supported.");

        // The task row supplies only a lock locator. It is not an authorization decision.
        var taskSnapshot = await _store.GetHumanTaskAsync(taskId, cancellationToken).ConfigureAwait(false);
        if (taskSnapshot is null)
            return OutboxDeliveryResult.NonRetryable("Workflow task action target is unavailable or not authorized.");

        var fingerprint = Convert.ToHexString(
            SHA256.HashData(Encoding.UTF8.GetBytes(payload.GetRawText()))).ToLowerInvariant();

        return await _store.ExecuteWithInstanceLockAsync(
            taskSnapshot.InstanceId,
            async token =>
            {
                // Check the durable receipt before checking the current task version/assignee:
                // a completed action necessarily changed one or both, and redelivery must replay
                // the stored success rather than being misclassified as a fresh conflict.
                var existing = await _store.GetOperationActionReceiptAsync(executionId, token).ConfigureAwait(false);
                if (existing is not null)
                {
                    if (existing.ApplicationId != evt.ApplicationId
                        || existing.TaskId != taskId
                        || !string.Equals(existing.Action, action, StringComparison.Ordinal)
                        || !string.Equals(existing.RequestFingerprint, fingerprint, StringComparison.Ordinal))
                    {
                        return OutboxDeliveryResult.NonRetryable("Workflow Operation action receipt conflicts with the request.");
                    }

                    return string.Equals(existing.Status, "Completed", StringComparison.Ordinal)
                        ? OutboxDeliveryResult.Success()
                        : OutboxDeliveryResult.Retryable("Workflow Operation action receipt is not in a completed state.");
                }

                // Resolve the target again under the instance lock. The initial task read above
                // only selected the lock key; all authorization and version checks happen here.
                var target = await _actionPort.ResolveTaskTargetAsync(
                    evt.ApplicationId,
                    taskId,
                    principal,
                    token).ConfigureAwait(false);
                if (target is null
                    || target.InstanceId != taskSnapshot.InstanceId
                    || target.TaskId != taskId
                    || target.TaskVersion != expectedVersion)
                {
                    return OutboxDeliveryResult.NonRetryable("Workflow task action target changed or is no longer authorized.");
                }

                // Both fields are part of the server-built acceptance envelope. Treating a
                // missing or malformed value as "not supplied" would let a corrupted Outbox
                // payload bypass the pinned workflow identity check.
                var workflowId = ReadRequiredString(payload, "workflow_id");
                var workflowVersion = ReadRequiredInt32(payload, "workflow_version");
                if (target.TargetRecordId != acceptedTargetRecordId)
                    return OutboxDeliveryResult.NonRetryable(
                        "Workflow task action target record does not match the accepted Operation execution.");

                if (workflowVersion < 1
                    || !string.Equals(workflowId, target.WorkflowId, StringComparison.Ordinal)
                    || workflowVersion != target.WorkflowVersion)
                {
                    return OutboxDeliveryResult.NonRetryable("Workflow task action target does not match the pinned workflow binding.");
                }

                var applicationCode = ReadRequiredString(payload, "application_code");
                var resolvedVersion = await _actionPort.ResolvePublishedWorkflowVersionAsync(
                    evt.ApplicationId,
                    applicationCode,
                    workflowId,
                    workflowVersion,
                    token).ConfigureAwait(false);
                if (resolvedVersion != workflowVersion)
                    return OutboxDeliveryResult.NonRetryable("Workflow task action application identity does not match its accepted Operation execution.");

                if (string.Equals(action, "complete", StringComparison.Ordinal))
                {
                    if (_taskInputProtector is null)
                        throw AuthorizationException.ServiceUnavailable(
                            "Workflow task input decryption is not configured.");
                    taskInput = _taskInputProtector.Unprotect(
                        ReadRequiredString(payload, "input_protected"),
                        evt.ApplicationId,
                        executionId);
                    if (_taskInputAuthorizationPort is not null)
                    {
                        await _taskInputAuthorizationPort.ValidateAsync(
                            ReadRequiredString(payload, "application_code"),
                            authorizationAction,
                            evt.ApplicationId,
                            target,
                            taskInput.Value,
                            principal,
                            existingDecision: null,
                            token).ConfigureAwait(false);
                    }
                    else if ((target.InputPropertyBindings ?? []).Any(binding =>
                        string.Equals(binding.Kind, "entity_field", StringComparison.Ordinal)))
                    {
                        throw AuthorizationException.Forbidden(
                            AuthorizationErrorCodes.Forbidden,
                            "Workflow task entity-field authorization is unavailable.");
                    }
                }

                var now = DateTimeOffset.UtcNow;
                var created = await _store.TryCreateOperationActionReceiptAsync(
                    new WorkflowOperationActionReceipt(
                        executionId,
                        evt.ApplicationId,
                        taskId,
                        action,
                        fingerprint,
                        "Pending",
                        null,
                        null,
                        now,
                        now,
                        null),
                    token).ConfigureAwait(false);
                if (!created)
                {
                    // A duplicate execution may be racing from a different instance lock.
                    // The unique execution key is authoritative; re-read and validate its intent.
                    var raced = await _store.GetOperationActionReceiptAsync(executionId, token).ConfigureAwait(false);
                    if (raced is null)
                        return OutboxDeliveryResult.Retryable("Workflow Operation action receipt could not be read after a concurrent claim.");
                    if (raced.ApplicationId != evt.ApplicationId
                        || raced.TaskId != taskId
                        || !string.Equals(raced.Action, action, StringComparison.Ordinal)
                        || !string.Equals(raced.RequestFingerprint, fingerprint, StringComparison.Ordinal))
                        return OutboxDeliveryResult.NonRetryable("Workflow Operation action receipt conflicts with the request.");
                    return string.Equals(raced.Status, "Completed", StringComparison.Ordinal)
                        ? OutboxDeliveryResult.Success()
                        : OutboxDeliveryResult.Retryable("Workflow Operation action receipt is not in a completed state.");
                }

                switch (action)
                {
                    case "claim":
                        await _runtime.ClaimTaskAsync(taskId, principal, expectedVersion, token).ConfigureAwait(false);
                        break;
                    case "complete":
                        await _runtime.CompleteTaskAsync(
                            taskId,
                            principal,
                            expectedVersion,
                            taskInput,
                            token).ConfigureAwait(false);
                        break;
                    case "reject":
                        await _runtime.RejectTaskAsync(
                            taskId,
                            principal,
                            expectedVersion,
                            ReadOptionalString(payload, "reason"),
                            token).ConfigureAwait(false);
                        break;
                    case "transfer":
                        await _runtime.TransferTaskAsync(
                            taskId,
                            principal,
                            expectedVersion,
                            ReadRequiredGuid(payload, "to_principal_id"),
                            token).ConfigureAwait(false);
                        break;
                }

                await _store.CompleteOperationActionReceiptAsync(
                    executionId,
                    null,
                    DateTimeOffset.UtcNow,
                    token).ConfigureAwait(false);
                return OutboxDeliveryResult.Success();
            },
            cancellationToken).ConfigureAwait(false);
    }

    private static string ReadRequiredString(JsonElement payload, string name) =>
        (ReadOptionalString(payload, name) is { Length: > 0 } value ? value : null)
        ?? throw new WorkflowException(WorkflowErrorCodes.InvalidRequest, $"Workflow action field '{name}' is required.", 422);

    private static string? ReadOptionalString(JsonElement payload, string name)
    {
        if (!payload.TryGetProperty(name, out var value) || value.ValueKind == JsonValueKind.Null)
            return null;
        return value.ValueKind == JsonValueKind.String ? value.GetString() : null;
    }

    private static int ReadRequiredInt32(JsonElement payload, string name) =>
        ReadOptionalInt32(payload, name)
        ?? throw new WorkflowException(WorkflowErrorCodes.InvalidRequest, $"Workflow action field '{name}' is required.", 422);

    private static int? ReadOptionalInt32(JsonElement payload, string name) =>
        payload.TryGetProperty(name, out var value) && value.TryGetInt32(out var parsed)
            ? parsed
            : null;

    private static Guid ReadRequiredGuid(JsonElement payload, string name) =>
        ReadOptionalGuid(payload, name)
        ?? throw new WorkflowException(WorkflowErrorCodes.InvalidRequest, $"Workflow action field '{name}' is required.", 422);

    private static Guid? ReadOptionalGuid(JsonElement payload, string name) =>
        payload.TryGetProperty(name, out var value)
        && value.ValueKind == JsonValueKind.String
        && value.TryGetGuid(out var parsed)
            ? parsed
            : null;

    private static bool TryGetGuid(JsonElement payload, string name, out Guid value)
    {
        value = Guid.Empty;
        return payload.TryGetProperty(name, out var element)
            && element.ValueKind == JsonValueKind.String
            && element.TryGetGuid(out value);
    }

    private static JsonElement? ReadOptionalElement(JsonElement payload, string name) =>
        payload.TryGetProperty(name, out var value) && value.ValueKind != JsonValueKind.Null
            ? value.Clone()
            : null;
}
