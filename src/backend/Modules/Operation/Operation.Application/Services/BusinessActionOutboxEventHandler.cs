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
                || execution.ApplicationId != evt.ApplicationId
                || !string.Equals(execution.Status, OperationContractConstants.ExecutionStatusAccepted, StringComparison.Ordinal)
                || !string.Equals(execution.ResultCode, OperationContractConstants.BusinessActionAcceptedResultCode, StringComparison.Ordinal))
            {
                return OutboxDeliveryResult.NonRetryable("Business Action has no matching accepted Operation execution.");
            }

            var applicationCode = ReadRequiredString(payload, "application_code");
            var bepId = ReadRequiredString(payload, "bep_id");
            var bepVersion = ReadRequiredInt32(payload, "bep_version");
            if (bepVersion < 1)
                return OutboxDeliveryResult.NonRetryable("Business Action requires a pinned positive BEP version.");

            var operationDefinitionRecord = await _operationDefinitions.GetPublishedAsync(
                applicationCode,
                execution.OperationId,
                execution.OperationVersion,
                cancellationToken).ConfigureAwait(false);
            if (operationDefinitionRecord?.Document is not { } operationDocument
                || operationDefinitionRecord.ApplicationDbId != evt.ApplicationId)
            {
                return OutboxDeliveryResult.NonRetryable("The accepted Business Action Operation definition is unavailable.");
            }

            var operationDefinition = OperationDefinitionParser.Parse(operationDocument);
            var binding = operationDefinition.BusinessAction?.ActionBinding;
            if (binding is null
                || !string.Equals(binding.Type, "bep", StringComparison.Ordinal)
                || !string.Equals(binding.BepId, bepId, StringComparison.Ordinal)
                || (binding.BepVersion is { } requestedVersion && requestedVersion != bepVersion))
            {
                return OutboxDeliveryResult.NonRetryable("Business Action BEP binding does not match its immutable Operation definition.");
            }

            var input = ReadOptionalElement(payload, "input") ?? EmptyObject();
            if (!string.Equals(
                    OperationInputHasher.ComputeSha256Hex(input),
                    execution.InputHash,
                    StringComparison.Ordinal))
            {
                return OutboxDeliveryResult.NonRetryable("Business Action input hash does not match its accepted Operation execution.");
            }

            var context = ReadOptionalElement(payload, "context");
            if (context is { } contextElement
                && contextElement.ValueKind == JsonValueKind.Object)
            {
                if (!contextElement.TryGetProperty("target_entity_id", out var contextEntity)
                    || contextEntity.ValueKind != JsonValueKind.String
                    || !string.Equals(contextEntity.GetString(), execution.TargetEntityId, StringComparison.Ordinal))
                {
                    return OutboxDeliveryResult.NonRetryable("Business Action target entity context does not match its accepted execution.");
                }

                if (contextElement.TryGetProperty("target_record_id", out var contextRecord)
                    && (contextRecord.ValueKind != JsonValueKind.String
                        || !Guid.TryParse(contextRecord.GetString(), out _)))
                {
                    return OutboxDeliveryResult.NonRetryable("Business Action target record context is invalid.");
                }

                var contextRecordId = ReadOptionalGuid(contextElement, "target_record_id");
                if (contextRecordId != execution.TargetRecordId
                    || !TryGetGuid(contextElement, "operation_execution_id", out var contextExecutionId)
                    || contextExecutionId != executionId)
                {
                    return OutboxDeliveryResult.NonRetryable("Business Action target record context does not match its accepted execution.");
                }
            }
            else
            {
                return OutboxDeliveryResult.NonRetryable("Business Action runtime context is missing.");
            }

            var principal = await _principalDirectory.GetByIdAsync(
                execution.PrincipalId,
                execution.ActiveDepartmentId,
                cancellationToken).ConfigureAwait(false);
            if (principal is null || !principal.IsActive || principal.IsBootstrapCredential)
                return OutboxDeliveryResult.NonRetryable("Business Action principal is no longer active.");

            await _bepRuntime.StartAsync(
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

            // BepRuntime owns BEP execution status. A failed BEP is a completed delivery of the
            // accepted action; its durable instance is queryable by operation_execution_id.
            return OutboxDeliveryResult.Success();
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (OperationException exception)
        {
            return exception.HttpStatusCode is >= 400 and < 500
                ? OutboxDeliveryResult.NonRetryable($"Business Action rejected ({exception.Code}).")
                : OutboxDeliveryResult.Retryable($"Business Action processing failed ({exception.Code}).");
        }
        catch (AuthorizationException exception)
        {
            return exception.HttpStatusCode is >= 400 and < 500
                ? OutboxDeliveryResult.NonRetryable($"Business Action principal rejected ({exception.Code}).")
                : OutboxDeliveryResult.Retryable($"Business Action authorization unavailable ({exception.Code}).");
        }
        catch (Exception)
        {
            // Avoid persisting exception text that may include input values or SQL details.
            return OutboxDeliveryResult.Retryable("Business Action processing failed.");
        }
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
