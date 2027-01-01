using System.Text.Json;
using LowCodePlatform.Authorization.Application.Abstractions;
using LowCodePlatform.Authorization.Contracts;
using LowCodePlatform.Operation.Application.Abstractions;
using LowCodePlatform.Operation.Contracts;
using LowCodePlatform.Operation.Domain.Operations;

namespace LowCodePlatform.Operation.Application.Services;

/// <summary>
/// Consumes Operation-owned Business Action BEP events. The Operation execution id is the
/// idempotency identity passed into BepRuntime; repeated outbox delivery therefore resolves or
/// resumes the same BEP instance rather than creating a second instance.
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

    public BusinessActionOutboxEventHandler(
        IBepRuntime bepRuntime,
        IOperationTransactionRunner operationTransactions,
        IOperationDefinitionRepository operationDefinitions,
        IPrincipalDirectory principalDirectory)
    {
        _bepRuntime = bepRuntime ?? throw new ArgumentNullException(nameof(bepRuntime));
        _operationTransactions = operationTransactions ?? throw new ArgumentNullException(nameof(operationTransactions));
        _operationDefinitions = operationDefinitions ?? throw new ArgumentNullException(nameof(operationDefinitions));
        _principalDirectory = principalDirectory ?? throw new ArgumentNullException(nameof(principalDirectory));
    }

    public IReadOnlySet<string> EventTypes => RegisteredEventTypes;

    public async Task<OutboxDeliveryResult> HandleAsync(
        OutboxEvent evt,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(evt);
        if (!RegisteredEventTypes.Contains(evt.EventType))
            return OutboxDeliveryResult.NonRetryable("Business Action consumer received an unsupported event type.");
        if (evt.ExecutionId is not { } executionId || evt.Payload.ValueKind != JsonValueKind.Object)
            return OutboxDeliveryResult.NonRetryable("Business Action event envelope is invalid.");

        OperationExecutionRecord? acceptedExecution = null;
        try
        {
            var payload = evt.Payload;
            if (!TryGetGuid(payload, "operation_execution_id", out var payloadExecutionId)
                || payloadExecutionId != executionId)
            {
                return OutboxDeliveryResult.NonRetryable("Business Action execution identity does not match its outbox record.");
            }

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
                && string.Equals(execution.ResultCode, OperationContractConstants.BusinessActionStartedResultCode, StringComparison.Ordinal))
            {
                return OutboxDeliveryResult.Success();
            }

            if (string.Equals(execution.Status, OperationContractConstants.ExecutionStatusFailed, StringComparison.Ordinal)
                && string.Equals(execution.ResultCode, OperationContractConstants.BusinessActionFailedResultCode, StringComparison.Ordinal))
            {
                return OutboxDeliveryResult.NonRetryable("Business Action previously completed with a non-retryable failure.");
            }

            if (!string.Equals(execution.Status, OperationContractConstants.ExecutionStatusAccepted, StringComparison.Ordinal)
                || !string.Equals(execution.ResultCode, OperationContractConstants.BusinessActionAcceptedResultCode, StringComparison.Ordinal))
            {
                return OutboxDeliveryResult.NonRetryable("Business Action has no matching accepted Operation execution.");
            }

            acceptedExecution = execution;
            var applicationCode = ReadRequiredString(payload, "application_code");
            var bepId = ReadRequiredString(payload, "bep_id");
            var bepVersion = ReadRequiredInt32(payload, "bep_version");
            if (bepVersion < 1)
                return await RejectAndFinalizeAsync(
                    acceptedExecution,
                    evt,
                    "Business Action requires a pinned positive BEP version.",
                    cancellationToken).ConfigureAwait(false);

            var operationDefinitionRecord = await _operationDefinitions.GetPublishedAsync(
                applicationCode,
                execution.OperationId,
                execution.OperationVersion,
                cancellationToken).ConfigureAwait(false);
            if (operationDefinitionRecord is null
                || operationDefinitionRecord.Document is null
                || operationDefinitionRecord.ApplicationDbId != evt.ApplicationId)
            {
                return await RejectAndFinalizeAsync(
                    acceptedExecution,
                    evt,
                    "The accepted Business Action Operation definition is unavailable.",
                    cancellationToken).ConfigureAwait(false);
            }

            var operationDefinition = OperationDefinitionParser.Parse(operationDefinitionRecord.Document);
            var binding = operationDefinition.BusinessAction?.ActionBinding;
            if (binding is null
                || !string.Equals(binding.Type, "bep", StringComparison.Ordinal)
                || !string.Equals(binding.BepId, bepId, StringComparison.Ordinal)
                || (binding.BepVersion is { } requestedVersion && requestedVersion != bepVersion))
            {
                return await RejectAndFinalizeAsync(
                    acceptedExecution,
                    evt,
                    "Business Action BEP binding does not match its immutable Operation definition.",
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

            var bepInstance = await _bepRuntime.StartAsync(
                new BepStartCommand(
                    applicationCode,
                    bepId,
                    bepVersion,
                    input,
                    context,
                    principal,
                    evt.CorrelationId ?? ReadOptionalString(payload, "correlation_id") ?? execution.CorrelationId,
                    ReadOptionalString(payload, "business_key"),
                    OperationExecutionId: executionId),
                cancellationToken).ConfigureAwait(false);

            var success = OutboxDeliveryResult.Success();
            await FinalizeOperationExecutionAsync(
                acceptedExecution,
                evt,
                success,
                bepInstance,
                cancellationToken).ConfigureAwait(false);

            return success;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (OperationException exception)
        {
            var delivery = exception.HttpStatusCode is >= 400 and < 500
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

    private async Task FinalizeOperationExecutionAsync(
        OperationExecutionRecord acceptedExecution,
        OutboxEvent evt,
        OutboxDeliveryResult delivery,
        BepInstanceResult? bepInstance,
        CancellationToken cancellationToken)
    {
        var succeeded = delivery.IsSuccess;
        var completedAt = DateTimeOffset.UtcNow;
        var status = succeeded
            ? OperationContractConstants.ExecutionStatusSucceeded
            : OperationContractConstants.ExecutionStatusFailed;
        var resultCode = succeeded
            ? OperationContractConstants.BusinessActionStartedResultCode
            : OperationContractConstants.BusinessActionFailedResultCode;
        var resultMessage = succeeded
            ? "Business Action BEP instance started."
            : "Business Action failed and will not be retried.";
        JsonElement? output = bepInstance is null
            ? null
            : JsonSerializer.SerializeToElement(new
            {
                bep_instance_id = bepInstance.InstanceId,
                bep_id = bepInstance.BepId,
                bep_version = bepInstance.BepVersion,
                bep_status = bepInstance.Status
            });
        var auditPayload = JsonSerializer.SerializeToElement(new
        {
            event_type = evt.EventType,
            result_code = resultCode,
            bep_instance_id = bepInstance?.InstanceId,
            bep_id = bepInstance?.BepId,
            bep_version = bepInstance?.BepVersion,
            bep_status = bepInstance?.Status,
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
                        succeeded ? "business_action.bep.started" : "business_action.bep.failed",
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

    private static JsonElement EmptyObject()
    {
        using var document = JsonDocument.Parse("{}");
        return document.RootElement.Clone();
    }
}
