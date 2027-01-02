using System.Text.Json;
using LowCodePlatform.Authorization.Application.Abstractions;
using LowCodePlatform.Authorization.Contracts;
using LowCodePlatform.Operation.Application.Abstractions;
using LowCodePlatform.Operation.Contracts;
using LowCodePlatform.Operation.Domain.Operations;

namespace LowCodePlatform.Operation.Application.Services;

/// <summary>
/// Consumes Operation-owned Business Action events. BEP bindings resume by parent execution
/// identity; sequence bindings use durable per-step receipts and deterministic child idempotency
/// keys so repeated outbox delivery resumes the same sequence without repeating committed steps.
/// </summary>
public sealed class BusinessActionOutboxEventHandler : IOutboxEventTypeHandler
{
    private static readonly IReadOnlySet<string> RegisteredEventTypes = new HashSet<string>(StringComparer.Ordinal)
    {
        OperationContractConstants.BusinessActionExecuteRequestedEvent
    };

    private readonly IBepRuntime _bepRuntime;
    private readonly IOperationTransactionRunner _operationTransactions;
    private readonly IOperationDefinitionRepository _operationDefinitions;
    private readonly IPrincipalDirectory _principalDirectory;
    private readonly OperationSequenceExecutionService _sequenceExecutor;

    public BusinessActionOutboxEventHandler(
        IBepRuntime bepRuntime,
        IOperationTransactionRunner operationTransactions,
        IOperationDefinitionRepository operationDefinitions,
        IPrincipalDirectory principalDirectory,
        OperationSequenceExecutionService sequenceExecutor)
    {
        _bepRuntime = bepRuntime ?? throw new ArgumentNullException(nameof(bepRuntime));
        _operationTransactions = operationTransactions ?? throw new ArgumentNullException(nameof(operationTransactions));
        _operationDefinitions = operationDefinitions ?? throw new ArgumentNullException(nameof(operationDefinitions));
        _principalDirectory = principalDirectory ?? throw new ArgumentNullException(nameof(principalDirectory));
        _sequenceExecutor = sequenceExecutor ?? throw new ArgumentNullException(nameof(sequenceExecutor));
    }

    public IReadOnlySet<string> EventTypes => RegisteredEventTypes;

    public async Task<OutboxDeliveryResult> HandleAsync(
        OutboxEvent evt,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(evt);
        if (!RegisteredEventTypes.Contains(evt.EventType))
            return OutboxDeliveryResult.NonRetryable("Business Action consumer received an unsupported event type.");
        if (evt.ExecutionId is not { } executionId)
            return OutboxDeliveryResult.NonRetryable("Business Action event has no Operation execution identity.");

        OperationExecutionRecord? acceptedExecution = null;
        try
        {
            var execution = await _operationTransactions.ExecuteAsync(
                (transaction, token) => transaction.GetExecutionAsync(executionId, token),
                cancellationToken).ConfigureAwait(false);
            if (execution is null
                || execution.Id != executionId
                || execution.ApplicationId != evt.ApplicationId)
            {
                return OutboxDeliveryResult.NonRetryable("Business Action has no matching Operation execution.");
            }

            if (string.Equals(execution.Status, OperationContractConstants.ExecutionStatusSucceeded, StringComparison.Ordinal)
                && (string.Equals(execution.ResultCode, OperationContractConstants.BusinessActionStartedResultCode, StringComparison.Ordinal)
                    || string.Equals(execution.ResultCode, OperationContractConstants.BusinessActionSequenceCompletedResultCode, StringComparison.Ordinal)))
            {
                return OutboxDeliveryResult.Success();
            }

            if ((string.Equals(execution.Status, OperationContractConstants.ExecutionStatusFailed, StringComparison.Ordinal)
                    && string.Equals(execution.ResultCode, OperationContractConstants.BusinessActionFailedResultCode, StringComparison.Ordinal))
                || (string.Equals(execution.Status, OperationContractConstants.ExecutionStatusRejected, StringComparison.Ordinal)
                    && string.Equals(execution.ResultCode, OperationContractConstants.BusinessActionRejectedResultCode, StringComparison.Ordinal))
                || (string.Equals(execution.Status, OperationContractConstants.ExecutionStatusOutcomeUnknown, StringComparison.Ordinal)
                    && string.Equals(execution.ResultCode, OperationContractConstants.BusinessActionOutcomeUnknownResultCode, StringComparison.Ordinal)))
            {
                // The terminal result is already durable. A redelivery must acknowledge the
                // event instead of attempting to start or resume the same BEP again.
                return OutboxDeliveryResult.Success();
            }

            if (!string.Equals(execution.Status, OperationContractConstants.ExecutionStatusAccepted, StringComparison.Ordinal)
                || !string.Equals(execution.ResultCode, OperationContractConstants.BusinessActionAcceptedResultCode, StringComparison.Ordinal))
            {
                return OutboxDeliveryResult.NonRetryable("Business Action has no matching accepted Operation execution.");
            }

            acceptedExecution = execution;
            if (evt.Payload.ValueKind != JsonValueKind.Object || HasDuplicateProperties(evt.Payload))
            {
                return await RejectAndFinalizeAsync(
                    acceptedExecution,
                    evt,
                    "Business Action event payload is invalid or contains duplicate JSON properties.",
                    cancellationToken).ConfigureAwait(false);
            }

            var payload = evt.Payload;
            if (!TryGetGuid(payload, "operation_execution_id", out var payloadExecutionId)
                || payloadExecutionId != executionId)
            {
                return await RejectAndFinalizeAsync(
                    acceptedExecution,
                    evt,
                    "Business Action execution identity does not match its outbox record.",
                    cancellationToken).ConfigureAwait(false);
            }

            var payloadCorrelationId = ReadOptionalString(payload, "correlation_id");
            if ((evt.CorrelationId is not null
                    && !string.Equals(evt.CorrelationId, execution.CorrelationId, StringComparison.Ordinal))
                || (payloadCorrelationId is not null
                    && !string.Equals(payloadCorrelationId, execution.CorrelationId, StringComparison.Ordinal)))
            {
                return await RejectAndFinalizeAsync(
                    acceptedExecution,
                    evt,
                    "Business Action correlation identity does not match its accepted Operation execution.",
                    cancellationToken).ConfigureAwait(false);
            }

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
                    acceptedExecution,
                    evt,
                    "The accepted Business Action Operation definition is unavailable.",
                    cancellationToken).ConfigureAwait(false);
            }

            var operationDefinition = OperationDefinitionParser.Parse(operationDefinitionRecord.Document);
            if (!string.Equals(operationDefinition.OperationId, execution.OperationId, StringComparison.Ordinal)
                || operationDefinition.Version != execution.OperationVersion)
            {
                return await RejectAndFinalizeAsync(
                    acceptedExecution,
                    evt,
                    "Published Business Action document identity does not match its accepted execution.",
                    cancellationToken).ConfigureAwait(false);
            }

            var binding = operationDefinition.BusinessAction?.ActionBinding;
            var isBepBinding = string.Equals(binding?.Type, "bep", StringComparison.Ordinal);
            var isSequenceBinding = string.Equals(binding?.Type, "operation_sequence", StringComparison.Ordinal);
            if (!isBepBinding && !isSequenceBinding)
            {
                return await RejectAndFinalizeAsync(
                    acceptedExecution,
                    evt,
                    "Business Action binding type is unsupported.",
                    cancellationToken).ConfigureAwait(false);
            }

            string? bepId = null;
            int? bepVersion = null;
            if (isBepBinding)
            {
                var bepBinding = binding!;
                bepId = ReadRequiredString(payload, "bep_id");
                var parsedBepVersion = ReadRequiredInt32(payload, "bep_version");
                bepVersion = parsedBepVersion;
                if (parsedBepVersion < 1
                    || !string.Equals(bepBinding.BepId, bepId, StringComparison.Ordinal)
                    || (bepBinding.BepVersion is { } requestedVersion && requestedVersion != parsedBepVersion))
                {
                    return await RejectAndFinalizeAsync(
                        acceptedExecution,
                        evt,
                        "Business Action BEP binding does not match its immutable Operation definition.",
                        cancellationToken).ConfigureAwait(false);
                }
            }
            else if (payload.TryGetProperty("bep_id", out _) || payload.TryGetProperty("bep_version", out _))
            {
                return await RejectAndFinalizeAsync(
                    acceptedExecution,
                    evt,
                    "An operation_sequence event must not contain BEP binding fields.",
                    cancellationToken).ConfigureAwait(false);
            }

            var input = ReadOptionalElement(payload, "input") ?? EmptyObject();
            if (!string.Equals(
                    OperationInputHasher.ComputeSha256Hex(input),
                    execution.InputHash,
                    StringComparison.Ordinal))
            {
                return await RejectAndFinalizeAsync(
                    acceptedExecution,
                    evt,
                    "Business Action input hash does not match its accepted Operation execution.",
                    cancellationToken).ConfigureAwait(false);
            }

            var inputBusinessKey = input.ValueKind == JsonValueKind.Object
                && input.TryGetProperty("business_key", out var businessKeyElement)
                && businessKeyElement.ValueKind == JsonValueKind.String
                    ? businessKeyElement.GetString()
                    : null;
            var payloadBusinessKey = ReadOptionalString(payload, "business_key");
            if (!string.Equals(inputBusinessKey, payloadBusinessKey, StringComparison.Ordinal))
            {
                return await RejectAndFinalizeAsync(
                    acceptedExecution,
                    evt,
                    "Business Action business key does not match its accepted input.",
                    cancellationToken).ConfigureAwait(false);
            }

            var context = ReadOptionalElement(payload, "context");
            if (context is null)
            {
                return await RejectAndFinalizeAsync(
                    acceptedExecution,
                    evt,
                    "Business Action runtime context is missing.",
                    cancellationToken).ConfigureAwait(false);
            }

            var contextElement = context.Value;
            if (contextElement.ValueKind != JsonValueKind.Object)
            {
                return await RejectAndFinalizeAsync(
                    acceptedExecution,
                    evt,
                    "Business Action runtime context is missing.",
                    cancellationToken).ConfigureAwait(false);
            }

            if (contextElement.EnumerateObject().Any(property =>
                    !string.Equals(property.Name, "target_entity_id", StringComparison.Ordinal)
                    && !string.Equals(property.Name, "target_record_id", StringComparison.Ordinal)
                    && !string.Equals(property.Name, "operation_execution_id", StringComparison.Ordinal)))
            {
                return await RejectAndFinalizeAsync(
                    acceptedExecution,
                    evt,
                    "Business Action runtime context contains an unsupported field.",
                    cancellationToken).ConfigureAwait(false);
            }

            if (!contextElement.TryGetProperty("target_entity_id", out var contextEntity)
                || contextEntity.ValueKind != JsonValueKind.String
                || !string.Equals(contextEntity.GetString(), execution.TargetEntityId, StringComparison.Ordinal))
            {
                return await RejectAndFinalizeAsync(
                    acceptedExecution,
                    evt,
                    "Business Action target entity context does not match its accepted execution.",
                    cancellationToken).ConfigureAwait(false);
            }

            if (contextElement.TryGetProperty("target_record_id", out var contextRecord)
                && (contextRecord.ValueKind != JsonValueKind.String
                    || !Guid.TryParse(contextRecord.GetString(), out _)))
            {
                return await RejectAndFinalizeAsync(
                    acceptedExecution,
                    evt,
                    "Business Action target record context is invalid.",
                    cancellationToken).ConfigureAwait(false);
            }

            var contextRecordId = ReadOptionalGuid(contextElement, "target_record_id");
            if (contextRecordId != execution.TargetRecordId
                || !TryGetGuid(contextElement, "operation_execution_id", out var contextExecutionId)
                || contextExecutionId != executionId)
            {
                return await RejectAndFinalizeAsync(
                    acceptedExecution,
                    evt,
                    "Business Action target record context does not match its accepted execution.",
                    cancellationToken).ConfigureAwait(false);
            }

            var principal = await _principalDirectory.GetByIdAsync(
                execution.PrincipalId,
                execution.ActiveDepartmentId,
                cancellationToken).ConfigureAwait(false);
            if (principal is null || !principal.IsActive || principal.IsBootstrapCredential)
            {
                return await RejectAndFinalizeAsync(
                    acceptedExecution,
                    evt,
                    "Business Action principal is no longer active.",
                    cancellationToken).ConfigureAwait(false);
            }

            var effectiveCorrelationId = evt.CorrelationId
                ?? ReadOptionalString(payload, "correlation_id")
                ?? execution.CorrelationId;

            if (isSequenceBinding)
            {
                var sequenceResult = await _sequenceExecutor.ExecuteAsync(
                    applicationCode,
                    operationDefinition,
                    execution,
                    input,
                    principal,
                    effectiveCorrelationId,
                    cancellationToken).ConfigureAwait(false);

                if (!sequenceResult.Succeeded)
                {
                    // The consumer processed the event and durably recorded the failed sequence
                    // outcome (including any compensation result); the outbox event itself is
                    // delivered successfully and must not be dead-lettered.
                    var failure = OutboxDeliveryResult.NonRetryable("Business Action sequence failed.");
                    await FinalizeActionExecutionAsync(
                        acceptedExecution,
                        evt,
                        failure,
                        null,
                        OperationContractConstants.BusinessActionFailedResultCode,
                        "Business Action sequence failed and will not be retried.",
                        "business_action.sequence.failed",
                        cancellationToken,
                        markFailed: true).ConfigureAwait(false);
                    return OutboxDeliveryResult.Success();
                }

                var sequenceSuccess = OutboxDeliveryResult.Success();
                await FinalizeActionExecutionAsync(
                    acceptedExecution,
                    evt,
                    sequenceSuccess,
                    sequenceResult.Output,
                    OperationContractConstants.BusinessActionSequenceCompletedResultCode,
                    "Business Action sequence completed.",
                    "business_action.sequence.completed",
                    cancellationToken).ConfigureAwait(false);
                return sequenceSuccess;
            }

            var bepInstance = await _bepRuntime.StartAsync(
                new BepStartCommand(
                    applicationCode,
                    bepId!,
                    bepVersion!.Value,
                    input,
                    context,
                    principal,
                    effectiveCorrelationId,
                    inputBusinessKey,
                    OperationExecutionId: executionId),
                cancellationToken).ConfigureAwait(false);

            var bepOutput = JsonSerializer.SerializeToElement(new
            {
                bep_instance_id = bepInstance.InstanceId,
                bep_id = bepInstance.BepId,
                bep_version = bepInstance.BepVersion,
                bep_status = bepInstance.Status,
                error_code = bepInstance.Error?.Code
            });

            if (string.Equals(bepInstance.Status, OperationContractConstants.BepStatusRunning, StringComparison.Ordinal))
            {
                return OutboxDeliveryResult.Retryable("Business Action BEP execution is still running.");
            }

            if (string.Equals(bepInstance.Status, OperationContractConstants.BepStatusSucceeded, StringComparison.Ordinal))
            {
                var success = OutboxDeliveryResult.Success();
                await FinalizeActionExecutionAsync(
                    acceptedExecution,
                    evt,
                    success,
                    bepOutput,
                    OperationContractConstants.BusinessActionStartedResultCode,
                    "Business Action BEP execution completed successfully.",
                    "business_action.bep.completed",
                    cancellationToken).ConfigureAwait(false);
                return success;
            }

            if (string.Equals(bepInstance.Status, OperationContractConstants.BepStatusRejected, StringComparison.Ordinal))
            {
                var rejected = OutboxDeliveryResult.NonRetryable("Business Action BEP execution was rejected.");
                await FinalizeActionExecutionAsync(
                    acceptedExecution,
                    evt,
                    rejected,
                    bepOutput,
                    OperationContractConstants.BusinessActionRejectedResultCode,
                    "Business Action BEP execution was rejected.",
                    "business_action.bep.rejected",
                    cancellationToken,
                    executionStatusOverride: OperationContractConstants.ExecutionStatusRejected).ConfigureAwait(false);
                return OutboxDeliveryResult.Success();
            }

            if (string.Equals(bepInstance.Status, OperationContractConstants.BepStatusOutcomeUnknown, StringComparison.Ordinal))
            {
                var unknown = OutboxDeliveryResult.NonRetryable("Business Action BEP outcome is unknown and requires recovery.");
                await FinalizeActionExecutionAsync(
                    acceptedExecution,
                    evt,
                    unknown,
                    bepOutput,
                    OperationContractConstants.BusinessActionOutcomeUnknownResultCode,
                    "Business Action BEP outcome is unknown and requires recovery.",
                    "business_action.bep.outcome_unknown",
                    cancellationToken,
                    executionStatusOverride: OperationContractConstants.ExecutionStatusOutcomeUnknown).ConfigureAwait(false);
                return OutboxDeliveryResult.Success();
            }

            var bepFailure = OutboxDeliveryResult.NonRetryable("Business Action BEP execution failed.");
            await FinalizeActionExecutionAsync(
                acceptedExecution,
                evt,
                bepFailure,
                bepOutput,
                OperationContractConstants.BusinessActionFailedResultCode,
                "Business Action BEP execution failed.",
                "business_action.bep.failed",
                cancellationToken,
                markFailed: true).ConfigureAwait(false);
            return OutboxDeliveryResult.Success();
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (OperationSequenceDefinitionException)
        {
            if (acceptedExecution is null)
                return OutboxDeliveryResult.NonRetryable("Business Action sequence definition is invalid.");

            return await RejectAndFinalizeAsync(
                acceptedExecution,
                evt,
                "Business Action sequence definition is invalid.",
                cancellationToken).ConfigureAwait(false);
        }
        catch (OperationException exception)
        {
            var delivery = exception.HttpStatusCode is >= 400 and < 500
                || string.Equals(exception.Code, OperationErrorCodes.Unsupported, StringComparison.Ordinal)
                ? OutboxDeliveryResult.NonRetryable($"Business Action rejected ({exception.Code}).")
                : OutboxDeliveryResult.Retryable($"Business Action processing failed ({exception.Code}).");
            if (acceptedExecution is not null && delivery.Outcome != OutboxDeliveryOutcome.RetryableFailure)
            {
                await FinalizeOperationExecutionAsync(
                    acceptedExecution,
                    evt,
                    delivery,
                    null,
                    cancellationToken).ConfigureAwait(false);
            }

            return delivery;
        }
        catch (AuthorizationException exception)
        {
            var delivery = exception.HttpStatusCode is >= 400 and < 500
                ? OutboxDeliveryResult.NonRetryable($"Business Action principal rejected ({exception.Code}).")
                : OutboxDeliveryResult.Retryable($"Business Action authorization unavailable ({exception.Code}).");
            if (acceptedExecution is not null && delivery.Outcome != OutboxDeliveryOutcome.RetryableFailure)
            {
                await FinalizeOperationExecutionAsync(
                    acceptedExecution,
                    evt,
                    delivery,
                    null,
                    cancellationToken).ConfigureAwait(false);
            }

            return delivery;
        }
        catch (Exception)
        {
            // Avoid persisting exception text that may include input values or SQL details.
            return OutboxDeliveryResult.Retryable("Business Action processing failed.");
        }
    }

    private async Task<OutboxDeliveryResult> RejectAndFinalizeAsync(
        OperationExecutionRecord acceptedExecution,
        OutboxEvent evt,
        string safeMessage,
        CancellationToken cancellationToken)
    {
        var delivery = OutboxDeliveryResult.NonRetryable(safeMessage);
        await FinalizeOperationExecutionAsync(
            acceptedExecution,
            evt,
            delivery,
            null,
            cancellationToken).ConfigureAwait(false);
        return delivery;
    }

    private Task FinalizeOperationExecutionAsync(
        OperationExecutionRecord acceptedExecution,
        OutboxEvent evt,
        OutboxDeliveryResult delivery,
        BepInstanceResult? bepInstance,
        CancellationToken cancellationToken)
    {
        JsonElement? output = bepInstance is null
            ? null
            : JsonSerializer.SerializeToElement(new
            {
                bep_instance_id = bepInstance.InstanceId,
                bep_id = bepInstance.BepId,
                bep_version = bepInstance.BepVersion,
                bep_status = bepInstance.Status
            });
        return FinalizeActionExecutionAsync(
            acceptedExecution,
            evt,
            delivery,
            output,
            delivery.IsSuccess
                ? OperationContractConstants.BusinessActionStartedResultCode
                : OperationContractConstants.BusinessActionFailedResultCode,
            delivery.IsSuccess ? "Business Action BEP instance started." : "Business Action failed and will not be retried.",
            delivery.IsSuccess ? "business_action.bep.started" : "business_action.failed",
            cancellationToken);
    }

    private async Task FinalizeActionExecutionAsync(
        OperationExecutionRecord acceptedExecution,
        OutboxEvent evt,
        OutboxDeliveryResult delivery,
        JsonElement? output,
        string resultCode,
        string resultMessage,
        string auditAction,
        CancellationToken cancellationToken,
        bool markFailed = false,
        string? executionStatusOverride = null)
    {
        var succeeded = delivery.IsSuccess && !markFailed;
        var completedAt = DateTimeOffset.UtcNow;
        var status = executionStatusOverride ?? (succeeded
            ? OperationContractConstants.ExecutionStatusSucceeded
            : OperationContractConstants.ExecutionStatusFailed);
        var auditPayload = JsonSerializer.SerializeToElement(new
        {
            event_type = evt.EventType,
            result_code = resultCode,
            delivery_status = status == OperationContractConstants.ExecutionStatusOutcomeUnknown
                ? "outcome_unknown"
                : succeeded ? "succeeded" : "non_retryable_failure"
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
                    || string.Equals(current.Status, OperationContractConstants.ExecutionStatusFailed, StringComparison.Ordinal)
                    || string.Equals(current.Status, OperationContractConstants.ExecutionStatusRejected, StringComparison.Ordinal)
                    || string.Equals(current.Status, OperationContractConstants.ExecutionStatusOutcomeUnknown, StringComparison.Ordinal))
                {
                    return true;
                }

                if (!string.Equals(current.Status, OperationContractConstants.ExecutionStatusAccepted, StringComparison.Ordinal)
                    || !string.Equals(current.ResultCode, OperationContractConstants.BusinessActionAcceptedResultCode, StringComparison.Ordinal))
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
                        auditAction,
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

    private static bool TryGetGuid(JsonElement element, string propertyName, out Guid value)
    {
        value = Guid.Empty;
        return element.ValueKind == JsonValueKind.Object
            && element.TryGetProperty(propertyName, out var property)
            && property.ValueKind == JsonValueKind.String
            && Guid.TryParse(property.GetString(), out value);
    }

    private static string ReadRequiredString(JsonElement element, string propertyName)
    {
        if (element.ValueKind == JsonValueKind.Object
            && element.TryGetProperty(propertyName, out var property)
            && property.ValueKind == JsonValueKind.String
            && !string.IsNullOrWhiteSpace(property.GetString()))
        {
            return property.GetString()!;
        }

        throw new OperationException(
            OperationErrorCodes.InputInvalid,
            $"Business Action event requires '{propertyName}'.",
            400);
    }

    private static int ReadRequiredInt32(JsonElement element, string propertyName)
    {
        if (element.ValueKind == JsonValueKind.Object
            && element.TryGetProperty(propertyName, out var property)
            && property.ValueKind == JsonValueKind.Number
            && property.TryGetInt32(out var value))
        {
            return value;
        }

        throw new OperationException(
            OperationErrorCodes.InputInvalid,
            $"Business Action event requires integer '{propertyName}'.",
            400);
    }

    private static string? ReadOptionalString(JsonElement element, string propertyName) =>
        element.ValueKind == JsonValueKind.Object
        && element.TryGetProperty(propertyName, out var property)
        && property.ValueKind == JsonValueKind.String
            ? property.GetString()
            : null;

    private static Guid? ReadOptionalGuid(JsonElement element, string propertyName) =>
        TryGetGuid(element, propertyName, out var value) ? value : null;

    private static JsonElement? ReadOptionalElement(JsonElement element, string propertyName) =>
        element.ValueKind == JsonValueKind.Object
        && element.TryGetProperty(propertyName, out var property)
        && property.ValueKind is not (JsonValueKind.Null or JsonValueKind.Undefined)
            ? property.Clone()
            : null;

    private static bool HasDuplicateProperties(JsonElement element)
    {
        if (element.ValueKind == JsonValueKind.Object)
        {
            var names = new HashSet<string>(StringComparer.Ordinal);
            foreach (var property in element.EnumerateObject())
            {
                if (!names.Add(property.Name) || HasDuplicateProperties(property.Value))
                    return true;
            }
        }
        else if (element.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in element.EnumerateArray())
            {
                if (HasDuplicateProperties(item))
                    return true;
            }
        }

        return false;
    }

    private static JsonElement EmptyObject()
    {
        using var document = JsonDocument.Parse("{}");
        return document.RootElement.Clone();
    }
}
