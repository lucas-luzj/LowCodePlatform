using System.Text.Json;
using LowCodePlatform.Authorization.Contracts;
using LowCodePlatform.Operation.Application.Abstractions;
using LowCodePlatform.Operation.Application.Validation;
using LowCodePlatform.Operation.Contracts;
using LowCodePlatform.Operation.Domain.Operations;

namespace LowCodePlatform.Operation.Application.Services;

public sealed record OperationSequenceExecutionResult(
    bool Succeeded,
    JsonElement? Output,
    string? ErrorCode,
    string? ErrorMessage);

/// <summary>
/// Durable forward executor for fail-fast operation_sequence actions. Every child Operation is
/// invoked through the ordinary Operation runtime, so A3, record scope, field policy, audit,
/// idempotency and the child's own transaction remain authoritative.
/// </summary>
public sealed class OperationSequenceExecutionService
{
    private static readonly TimeSpan MaximumDuration = TimeSpan.FromSeconds(OperationContractConstants.OperationSequenceMaxDurationSeconds);

    private readonly IOperationRuntime _runtime;
    private readonly IOperationSequenceStepReceiptRepository _receipts;
    private readonly OperationSequenceDefinitionResolver _resolver;
    private readonly OperationDefinitionValidator _validator;
    private readonly TimeProvider _timeProvider;
    private readonly IOperationTransactionRunner? _transactions;

    public OperationSequenceExecutionService(
        IOperationRuntime runtime,
        IOperationSequenceStepReceiptRepository receipts,
        OperationSequenceDefinitionResolver resolver,
        OperationDefinitionValidator validator,
        TimeProvider timeProvider,
        IOperationTransactionRunner? transactions = null)
    {
        _runtime = runtime ?? throw new ArgumentNullException(nameof(runtime));
        _receipts = receipts ?? throw new ArgumentNullException(nameof(receipts));
        _resolver = resolver ?? throw new ArgumentNullException(nameof(resolver));
        _validator = validator ?? throw new ArgumentNullException(nameof(validator));
        _timeProvider = timeProvider ?? throw new ArgumentNullException(nameof(timeProvider));
        _transactions = transactions;
    }

    public async Task<OperationSequenceExecutionResult> ExecuteAsync(
        string applicationCode,
        OperationDefinition parentDefinition,
        OperationExecutionRecord parentExecution,
        JsonElement parentInput,
        PrincipalContext principal,
        string correlationId,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(parentDefinition);
        ArgumentNullException.ThrowIfNull(parentExecution);
        ArgumentNullException.ThrowIfNull(principal);
        if (!string.Equals(parentDefinition.OperationId, parentExecution.OperationId, StringComparison.Ordinal)
            || parentDefinition.Version != parentExecution.OperationVersion
            || parentExecution.ApplicationId == Guid.Empty)
            throw new OperationSequenceDefinitionException(
                "The parent Operation definition does not match the accepted execution identity.");

        var binding = parentDefinition.BusinessAction?.ActionBinding;
        if (binding is null || !string.Equals(binding.Type, "operation_sequence", StringComparison.Ordinal))
            throw new OperationSequenceDefinitionException("The parent Operation does not contain an operation_sequence binding.");

        var failurePolicy = parentDefinition.BusinessAction?.FailurePolicy;
        if (!string.Equals(failurePolicy, "fail", StringComparison.Ordinal)
            && !string.Equals(failurePolicy, "reject", StringComparison.Ordinal)
            && !string.Equals(failurePolicy, "compensate", StringComparison.Ordinal))
            throw new OperationException(
                OperationErrorCodes.Unsupported,
                "The operation_sequence failure policy is not supported by the current executor.",
                501);

        var steps = await _resolver.ResolveAsync(
            applicationCode,
            parentExecution.ApplicationId,
            parentDefinition,
            binding,
            cancellationToken).ConfigureAwait(false);

        // reject is a pre-start policy only. It is safe only when every value needed by every
        // step can be resolved from the parent input/literals before the first child executes.
        if (string.Equals(failurePolicy, "reject", StringComparison.Ordinal))
        {
            var preflight = TryPreflight(parentInput, parentExecution.TargetRecordId, steps);
            if (preflight is not null)
                return new OperationSequenceExecutionResult(false, null, preflight.Value.Code, preflight.Value.Message);
        }

        var outputs = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        JsonElement? finalOutput = null;

        async Task<OperationSequenceExecutionResult> HandleFailureAsync(string code, string message)
        {
            if (string.Equals(failurePolicy, "compensate", StringComparison.Ordinal))
            {
                var compensation = await CompensateAsync(
                    applicationCode,
                    parentExecution,
                    parentInput,
                    outputs,
                    steps,
                    principal,
                    correlationId,
                    cancellationToken).ConfigureAwait(false);
                if (!compensation.Succeeded)
                    return Failed(
                        "OPERATION_SEQUENCE_COMPENSATION_FAILED",
                        "The sequence failed and at least one reverse compensation did not complete.");
            }

            return Failed(code, message);
        }

        foreach (var step in steps)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var receipt = await _receipts.GetAsync(parentExecution.Id, step.Binding.StepId, cancellationToken)
                .ConfigureAwait(false);

            if (receipt is { Status: "Succeeded" })
            {
                if (receipt.ErrorCode is not null)
                {
                    if (receipt.ProjectedOutput is { } partialOutput)
                        outputs[step.Binding.StepId] = partialOutput;
                    return await HandleFailureAsync(
                        receipt.ErrorCode,
                        receipt.ErrorMessage ?? "A sequence step completed but its output projection failed.").ConfigureAwait(false);
                }
                if (receipt.ProjectedOutput is not { } savedOutput)
                    return await HandleFailureAsync(
                        "OPERATION_SEQUENCE_RECEIPT_INVALID",
                        "A succeeded sequence step has no projected output.").ConfigureAwait(false);
                outputs[step.Binding.StepId] = savedOutput;
                finalOutput = savedOutput;
                continue;
            }

            if (receipt is { Status: "Failed" })
                return await HandleFailureAsync(
                    receipt.ErrorCode ?? "OPERATION_SEQUENCE_STEP_FAILED",
                    receipt.ErrorMessage ?? "A sequence step previously failed.").ConfigureAwait(false);

            if (_timeProvider.GetUtcNow() - parentExecution.StartedAt >= MaximumDuration)
            {
                if (receipt is { Status: "Running" })
                {
                    var recoveredExecution = await FindChildExecutionAsync(
                        parentExecution,
                        step.Definition.OperationId,
                        step.Definition.Version,
                        receipt.ChildIdempotencyKey,
                        principal.PrincipalId,
                        cancellationToken).ConfigureAwait(false);
                    if (recoveredExecution is { Status: var recoveredStatus }
                        && string.Equals(recoveredStatus, OperationContractConstants.ExecutionStatusSucceeded, StringComparison.Ordinal))
                    {
                        var recoveredOutput = recoveredExecution.Output is { } saved
                            && saved.ValueKind is not (JsonValueKind.Undefined or JsonValueKind.Null)
                                ? saved
                                : EmptyObject();
                        OperationSequenceOutputProjectionResult recoveredProjection;
                        try
                        {
                            recoveredProjection = OperationSequenceMappingEvaluator.ProjectOutputBestEffort(
                                recoveredOutput,
                                step.Binding.OutputProjection);
                        }
                        catch (OperationSequenceMappingException)
                        {
                            _ = await UpdateReceiptAsync(
                                receipt,
                                status: "Succeeded",
                                childExecutionId: recoveredExecution.Id,
                                projectedOutput: EmptyObject(),
                                errorCode: "OPERATION_SEQUENCE_OUTPUT_PROJECTION_FAILED",
                                errorMessage: "A recovered child output could not satisfy its declared projection.",
                                startedAt: receipt.StartedAt ?? _timeProvider.GetUtcNow(),
                                completedAt: _timeProvider.GetUtcNow(),
                                cancellationToken).ConfigureAwait(false);
                            return await HandleFailureAsync(
                                "OPERATION_SEQUENCE_OUTPUT_PROJECTION_FAILED",
                                "A recovered child output could not satisfy its declared projection.").ConfigureAwait(false);
                        }

                        if (!recoveredProjection.IsComplete)
                        {
                            _ = await UpdateReceiptAsync(
                                receipt,
                                status: "Succeeded",
                                childExecutionId: recoveredExecution.Id,
                                projectedOutput: recoveredProjection.Output,
                                errorCode: "OPERATION_SEQUENCE_OUTPUT_PROJECTION_FAILED",
                                errorMessage: "A recovered child output could not satisfy its declared projection.",
                                startedAt: receipt.StartedAt ?? _timeProvider.GetUtcNow(),
                                completedAt: _timeProvider.GetUtcNow(),
                                cancellationToken).ConfigureAwait(false);
                            outputs[step.Binding.StepId] = recoveredProjection.Output;
                            return await HandleFailureAsync(
                                "OPERATION_SEQUENCE_OUTPUT_PROJECTION_FAILED",
                                "A recovered child output could not satisfy its declared projection.").ConfigureAwait(false);
                        }

                        _ = await UpdateReceiptAsync(
                            receipt,
                            status: "Succeeded",
                            childExecutionId: recoveredExecution.Id,
                            projectedOutput: recoveredProjection.Output,
                            errorCode: null,
                            errorMessage: null,
                            startedAt: receipt.StartedAt ?? _timeProvider.GetUtcNow(),
                            completedAt: _timeProvider.GetUtcNow(),
                            cancellationToken).ConfigureAwait(false);
                        outputs[step.Binding.StepId] = recoveredProjection.Output;
                        finalOutput = recoveredProjection.Output;
                        continue;
                    }

                    if (recoveredExecution is null
                        || string.Equals(recoveredExecution.Status, OperationContractConstants.ExecutionStatusFailed, StringComparison.Ordinal)
                        || string.Equals(recoveredExecution.Status, OperationContractConstants.ExecutionStatusRejected, StringComparison.Ordinal))
                    {
                        var recoveredFailureCode = recoveredExecution is null
                            ? "OPERATION_SEQUENCE_TIMEOUT"
                            : recoveredExecution.ResultCode ?? "OPERATION_SEQUENCE_STEP_FAILED";
                        var recoveredFailureMessage = recoveredExecution is null
                            ? "The sequence exceeded its maximum execution duration."
                            : recoveredExecution.ResultMessage ?? "The previously submitted child Operation did not complete successfully.";
                        await MarkFailedAsync(
                            receipt,
                            recoveredFailureCode,
                            recoveredFailureMessage,
                            cancellationToken,
                            recoveredExecution?.Id).ConfigureAwait(false);
                        return await HandleFailureAsync(
                            recoveredFailureCode,
                            recoveredFailureMessage).ConfigureAwait(false);
                    }

                    throw new OperationException(
                        OperationErrorCodes.OutcomeUnknown,
                        "A timed-out sequence step has a non-terminal child execution and cannot be safely finalized.",
                        503);
                }

                if (receipt is not null)
                    await MarkFailedAsync(receipt, "OPERATION_SEQUENCE_TIMEOUT", "The sequence exceeded its maximum execution duration.", cancellationToken)
                        .ConfigureAwait(false);
                return await HandleFailureAsync("OPERATION_SEQUENCE_TIMEOUT", "The sequence exceeded its maximum execution duration.").ConfigureAwait(false);
            }

            JsonElement mappedInput;
            Guid? targetRecordId;
            int? expectedVersion;
            try
            {
                mappedInput = OperationSequenceMappingEvaluator.BuildInput(
                    parentInput,
                    outputs,
                    step.Binding.InputMapping);
                _validator.ValidateInput(step.Definition.InputSchema, mappedInput);
                targetRecordId = ResolveTargetRecordId(
                    step.Binding.TargetMapping,
                    parentInput,
                    outputs,
                    parentExecution.TargetRecordId);
                expectedVersion = ResolveExpectedVersion(
                    step.Binding.ExpectedVersionMapping,
                    parentInput,
                    outputs);
            }
            catch (OperationException exception) when (exception.HttpStatusCode is >= 400 and < 500)
            {
                ThrowIfRunningReceipt(receipt, "A running sequence step could not be safely remapped.");
                await RecordPreExecutionFailureAsync(
                    parentExecution,
                    step,
                    "OPERATION_SEQUENCE_STEP_INPUT_INVALID",
                    "A sequence step input or target mapping is invalid.",
                    cancellationToken).ConfigureAwait(false);
                return await HandleFailureAsync("OPERATION_SEQUENCE_STEP_INPUT_INVALID", "A sequence step input or target mapping is invalid.").ConfigureAwait(false);
            }
            catch (OperationSequenceMappingException)
            {
                ThrowIfRunningReceipt(receipt, "A running sequence step could not be safely remapped.");
                await RecordPreExecutionFailureAsync(
                    parentExecution,
                    step,
                    "OPERATION_SEQUENCE_MAPPING_INVALID",
                    "A sequence step mapping could not be resolved.",
                    cancellationToken).ConfigureAwait(false);
                return await HandleFailureAsync("OPERATION_SEQUENCE_MAPPING_INVALID", "A sequence step mapping could not be resolved.").ConfigureAwait(false);
            }

            var inputHash = OperationInputHasher.ComputeSha256Hex(mappedInput);
            receipt ??= await _receipts.EnsurePendingAsync(
                CreateReceiptRequest(parentExecution, step, inputHash),
                cancellationToken).ConfigureAwait(false);
            if (!string.Equals(receipt.InputHash, inputHash, StringComparison.Ordinal))
                throw new InvalidOperationException("A sequence step receipt input hash does not match the mapped input.");

            if (string.Equals(receipt.Status, "Pending", StringComparison.Ordinal))
            {
                receipt = await UpdateReceiptAsync(
                    receipt,
                    status: "Running",
                    childExecutionId: null,
                    projectedOutput: null,
                    errorCode: null,
                    errorMessage: null,
                    startedAt: _timeProvider.GetUtcNow(),
                    completedAt: null,
                    cancellationToken).ConfigureAwait(false);
            }
            else if (!string.Equals(receipt.Status, "Running", StringComparison.Ordinal))
            {
                return await HandleFailureAsync("OPERATION_SEQUENCE_RECEIPT_STATE_INVALID", "A sequence step receipt has an unsupported state.").ConfigureAwait(false);
            }

            OperationExecutionResult childResult;
            var remainingStepBudget = MaximumDuration - (_timeProvider.GetUtcNow() - parentExecution.StartedAt);
            using var stepBudget = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            stepBudget.CancelAfter(remainingStepBudget > TimeSpan.Zero ? remainingStepBudget : TimeSpan.Zero);
            try
            {
                childResult = await _runtime.ExecuteAsync(
                    new OperationExecuteCommand(
                        applicationCode,
                        new OperationRequest
                        {
                            OperationId = step.Definition.OperationId,
                            OperationVersion = step.Definition.Version,
                            Input = mappedInput,
                            TargetRecordId = targetRecordId,
                            ExpectedVersion = expectedVersion,
                            IdempotencyKey = receipt.ChildIdempotencyKey
                        },
                        principal,
                        correlationId),
                    stepBudget.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                throw new OperationException(
                    OperationErrorCodes.OutcomeUnknown,
                    "A sequence child exceeded the remaining execution budget; retry will reconcile its idempotency record.",
                    503);
            }
            catch (OperationException exception) when (exception.HttpStatusCode is >= 400 and < 500
                || string.Equals(exception.Code, OperationErrorCodes.OutputInvalid, StringComparison.Ordinal))
            {
                await MarkFailedAsync(
                    receipt,
                    exception.Code,
                    "A child Operation rejected the sequence step.",
                    cancellationToken).ConfigureAwait(false);
                return await HandleFailureAsync(exception.Code, "A child Operation rejected the sequence step.").ConfigureAwait(false);
            }

            if (string.Equals(childResult.Status, OperationContractConstants.ExecutionStatusInProgress, StringComparison.Ordinal)
                || string.Equals(childResult.Status, OperationContractConstants.ExecutionStatusAccepted, StringComparison.Ordinal))
            {
                // A concurrent outbox delivery may observe the same child idempotency key while
                // the first delivery is still executing. Keep the receipt Running and retry;
                // never turn an in-progress child into a terminal sequence failure.
                throw new OperationException(
                    OperationErrorCodes.OutcomeUnknown,
                    "A sequence child with the deterministic idempotency key is still in progress.",
                    503);
            }

            if (!string.Equals(childResult.Status, OperationContractConstants.ExecutionStatusSucceeded, StringComparison.Ordinal))
            {
                var errorCode = childResult.Error?.Code ?? "OPERATION_SEQUENCE_STEP_FAILED";
                await MarkFailedAsync(
                    receipt,
                    errorCode,
                    "A child Operation did not complete successfully.",
                    cancellationToken,
                    childResult.ExecutionId).ConfigureAwait(false);
                return await HandleFailureAsync(errorCode, "A child Operation did not complete successfully.").ConfigureAwait(false);
            }

            var childOutput = childResult.Output is { } output
                && output.ValueKind is not (JsonValueKind.Undefined or JsonValueKind.Null)
                    ? output
                    : EmptyObject();
            OperationSequenceOutputProjectionResult projectionResult;
            try
            {
                projectionResult = OperationSequenceMappingEvaluator.ProjectOutputBestEffort(
                    childOutput,
                    step.Binding.OutputProjection);
            }
            catch (OperationSequenceMappingException)
            {
                // The child transaction has already committed. Preserve that fact in the receipt
                // so compensate policy can still invoke its reverse Operation where possible.
                _ = await UpdateReceiptAsync(
                    receipt,
                    status: "Succeeded",
                    childExecutionId: childResult.ExecutionId,
                    projectedOutput: EmptyObject(),
                    errorCode: "OPERATION_SEQUENCE_OUTPUT_PROJECTION_FAILED",
                    errorMessage: "A child Operation output could not satisfy its declared projection.",
                    startedAt: receipt.StartedAt ?? _timeProvider.GetUtcNow(),
                    completedAt: _timeProvider.GetUtcNow(),
                    cancellationToken).ConfigureAwait(false);
                return await HandleFailureAsync(
                    "OPERATION_SEQUENCE_OUTPUT_PROJECTION_FAILED",
                    "A child Operation output could not satisfy its declared projection.").ConfigureAwait(false);
            }

            if (!projectionResult.IsComplete)
            {
                _ = await UpdateReceiptAsync(
                    receipt,
                    status: "Succeeded",
                    childExecutionId: childResult.ExecutionId,
                    projectedOutput: projectionResult.Output,
                    errorCode: "OPERATION_SEQUENCE_OUTPUT_PROJECTION_FAILED",
                    errorMessage: "A child Operation output could not satisfy its declared projection.",
                    startedAt: receipt.StartedAt ?? _timeProvider.GetUtcNow(),
                    completedAt: _timeProvider.GetUtcNow(),
                    cancellationToken).ConfigureAwait(false);
                outputs[step.Binding.StepId] = projectionResult.Output;
                return await HandleFailureAsync(
                    "OPERATION_SEQUENCE_OUTPUT_PROJECTION_FAILED",
                    "A child Operation output could not satisfy its declared projection.").ConfigureAwait(false);
            }

            var projectedOutput = projectionResult.Output;

            receipt = await UpdateReceiptAsync(
                receipt,
                status: "Succeeded",
                childExecutionId: childResult.ExecutionId,
                projectedOutput: projectedOutput,
                errorCode: null,
                errorMessage: null,
                startedAt: receipt.StartedAt ?? _timeProvider.GetUtcNow(),
                completedAt: _timeProvider.GetUtcNow(),
                cancellationToken).ConfigureAwait(false);

            outputs[step.Binding.StepId] = projectedOutput;
            finalOutput = projectedOutput;
        }

        if (_timeProvider.GetUtcNow() - parentExecution.StartedAt >= MaximumDuration)
            return await HandleFailureAsync(
                "OPERATION_SEQUENCE_TIMEOUT",
                "The sequence exceeded its maximum execution duration.").ConfigureAwait(false);

        var resultOutput = finalOutput ?? EmptyObject();
        try
        {
            _validator.ValidateOutput(parentDefinition.OutputSchema, resultOutput);
        }
        catch (OperationException exception) when (exception.HttpStatusCode is >= 400 and < 500
            || string.Equals(exception.Code, OperationErrorCodes.OutputInvalid, StringComparison.Ordinal))
        {
            return await HandleFailureAsync(
                "OPERATION_SEQUENCE_OUTPUT_INVALID",
                "The final projected output does not satisfy the parent Operation OutputSchema.").ConfigureAwait(false);
        }

        if (_timeProvider.GetUtcNow() - parentExecution.StartedAt >= MaximumDuration)
            return await HandleFailureAsync(
                "OPERATION_SEQUENCE_TIMEOUT",
                "The sequence exceeded its maximum execution duration.").ConfigureAwait(false);

        return new OperationSequenceExecutionResult(true, resultOutput, null, null);
    }

    private (string Code, string Message)? TryPreflight(
        JsonElement parentInput,
        Guid? parentTargetRecordId,
        IReadOnlyList<OperationSequenceResolvedStep> steps)
    {
        var outputs = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        foreach (var step in steps)
        {
            if (ContainsStepOutputReference(step.Binding.InputMapping, step.Binding.TargetMapping, step.Binding.ExpectedVersionMapping))
                return ("OPERATION_SEQUENCE_REJECT_REQUIRES_PARENT_ONLY_MAPPINGS",
                    "failure_policy=reject requires all step mappings to be resolvable before sequence execution.");
        }

        foreach (var step in steps)
        {
            try
            {
                var mappedInput = OperationSequenceMappingEvaluator.BuildInput(parentInput, outputs, step.Binding.InputMapping);
                _validator.ValidateInput(step.Definition.InputSchema, mappedInput);
                var targetRecordId = ResolveTargetRecordId(
                    step.Binding.TargetMapping,
                    parentInput,
                    outputs,
                    parentTargetRecordId);
                var requiresTargetRecord = !string.Equals(
                    step.Definition.OperationKind,
                    OperationContractConstants.OperationKindCreate,
                    StringComparison.Ordinal);
                if (requiresTargetRecord != targetRecordId.HasValue)
                    return ("OPERATION_SEQUENCE_PREFLIGHT_REJECTED", "A mapped child target record does not match the pinned Operation kind.");
                _ = ResolveExpectedVersion(step.Binding.ExpectedVersionMapping, parentInput, outputs);
            }
            catch (OperationSequenceMappingException)
            {
                return ("OPERATION_SEQUENCE_PREFLIGHT_REJECTED", "The sequence could not be validated before execution.");
            }
            catch (OperationException exception) when (exception.HttpStatusCode is >= 400 and < 500
                || string.Equals(exception.Code, OperationErrorCodes.OutputInvalid, StringComparison.Ordinal))
            {
                return ("OPERATION_SEQUENCE_PREFLIGHT_REJECTED", "A mapped step input does not satisfy its published InputSchema.");
            }
        }

        return null;
    }

    private static bool ContainsStepOutputReference(
        IReadOnlyList<OperationSequenceInputMapping> inputMappings,
        OperationSequenceTargetMapping? targetMapping,
        OperationSequenceValueSource? expectedVersionMapping) =>
        inputMappings.Any(mapping => string.Equals(mapping.Source.Kind, "step_output_ref", StringComparison.Ordinal))
        || (targetMapping is not null && string.Equals(targetMapping.RecordId.Kind, "step_output_ref", StringComparison.Ordinal))
        || (expectedVersionMapping is not null && string.Equals(expectedVersionMapping.Kind, "step_output_ref", StringComparison.Ordinal));

    private Task<OperationExecutionRecord?> FindChildExecutionAsync(
        OperationExecutionRecord parentExecution,
        string operationId,
        int operationVersion,
        string idempotencyKey,
        Guid principalId,
        CancellationToken cancellationToken)
    {
        if (_transactions is null)
        {
            throw new OperationException(
                OperationErrorCodes.OutcomeUnknown,
                "A child Operation outcome cannot be reconciled because the transaction lookup capability is unavailable.",
                503);
        }

        return _transactions.ExecuteAsync(
            async (transaction, token) =>
            {
                var idempotency = await transaction.FindIdempotencyByKeyAsync(
                    parentExecution.ApplicationId,
                    operationId,
                    operationVersion,
                    principalId,
                    idempotencyKey,
                    token).ConfigureAwait(false);
                return idempotency is null
                    ? null
                    : await transaction.GetExecutionAsync(idempotency.ExecutionId, token).ConfigureAwait(false);
            },
            cancellationToken);
    }

    private static Guid? ResolveTargetRecordId(
        OperationSequenceTargetMapping? targetMapping,
        JsonElement parentInput,
        IReadOnlyDictionary<string, JsonElement> outputs,
        Guid? inheritedTargetRecordId)
    {
        if (targetMapping is null)
            return inheritedTargetRecordId;

        var value = OperationSequenceMappingEvaluator.ResolveValueSource(parentInput, outputs, targetMapping.RecordId);
        if (value.ValueKind == JsonValueKind.Null)
            return null;
        if (value.ValueKind != JsonValueKind.String
            || !Guid.TryParse(value.GetString(), out var recordId)
            || recordId == Guid.Empty)
            throw new OperationSequenceMappingException("The mapped target record id must be a UUID string or null.");
        return recordId;
    }

    private static int? ResolveExpectedVersion(
        OperationSequenceValueSource? source,
        JsonElement parentInput,
        IReadOnlyDictionary<string, JsonElement> outputs)
    {
        if (source is null)
            return null;
        var value = OperationSequenceMappingEvaluator.ResolveValueSource(parentInput, outputs, source);
        if (value.ValueKind == JsonValueKind.Null)
            return null;
        if (value.ValueKind != JsonValueKind.Number
            || !value.TryGetInt32(out var version)
            || version < 1)
            throw new OperationSequenceMappingException("The mapped expected_version must be a positive integer or null.");
        return version;
    }

    private async Task<CompensationResult> CompensateAsync(
        string applicationCode,
        OperationExecutionRecord parentExecution,
        JsonElement parentInput,
        IReadOnlyDictionary<string, JsonElement> completedOutputs,
        IReadOnlyList<OperationSequenceResolvedStep> steps,
        PrincipalContext principal,
        string correlationId,
        CancellationToken cancellationToken)
    {
        foreach (var step in steps.Reverse())
        {
            cancellationToken.ThrowIfCancellationRequested();
            var receipt = await _receipts.GetAsync(parentExecution.Id, step.Binding.StepId, cancellationToken)
                .ConfigureAwait(false);
            if (receipt is null || !string.Equals(receipt.Status, "Succeeded", StringComparison.Ordinal))
                continue;

            if (string.Equals(receipt.CompensationStatus, "Compensated", StringComparison.Ordinal))
                continue;
            if (string.Equals(receipt.CompensationStatus, "CompensationFailed", StringComparison.Ordinal))
                return new CompensationResult(false);
            if (step.Binding.Compensation is not { } compensation
                || step.CompensationDefinition is null
                || string.IsNullOrWhiteSpace(receipt.CompensationIdempotencyKey))
                return new CompensationResult(false);

            if (_timeProvider.GetUtcNow() - parentExecution.StartedAt >= MaximumDuration)
            {
                OperationExecutionRecord? recoveredCompensation = null;
                if (string.Equals(receipt.CompensationStatus, "Running", StringComparison.Ordinal))
                {
                    recoveredCompensation = await FindChildExecutionAsync(
                        parentExecution,
                        step.CompensationDefinition!.OperationId,
                        step.CompensationDefinition.Version,
                        receipt.CompensationIdempotencyKey!,
                        principal.PrincipalId,
                        cancellationToken).ConfigureAwait(false);
                    if (recoveredCompensation is not null
                        && string.Equals(recoveredCompensation.Status, OperationContractConstants.ExecutionStatusSucceeded, StringComparison.Ordinal))
                    {
                        _ = await UpdateCompensationReceiptAsync(
                            receipt,
                            "Compensated",
                            recoveredCompensation.Id,
                            null,
                            null,
                            receipt.CompensationStartedAt ?? _timeProvider.GetUtcNow(),
                            _timeProvider.GetUtcNow(),
                            cancellationToken).ConfigureAwait(false);
                        continue;
                    }

                    if (recoveredCompensation is not null
                        && !string.Equals(recoveredCompensation.Status, OperationContractConstants.ExecutionStatusFailed, StringComparison.Ordinal)
                        && !string.Equals(recoveredCompensation.Status, OperationContractConstants.ExecutionStatusRejected, StringComparison.Ordinal))
                    {
                        throw new OperationException(
                            OperationErrorCodes.OutcomeUnknown,
                            "A timed-out compensation has a non-terminal child execution and cannot be safely finalized.",
                            503);
                    }
                }

                await SetCompensationFailedAsync(
                    receipt,
                    recoveredCompensation is null
                        ? "OPERATION_SEQUENCE_TIMEOUT"
                        : recoveredCompensation.ResultCode ?? "OPERATION_SEQUENCE_COMPENSATION_FAILED",
                    recoveredCompensation is null
                        ? "The sequence exceeded its maximum execution duration before compensation completed."
                        : recoveredCompensation.ResultMessage ?? "The previously submitted compensation Operation did not complete successfully.",
                    cancellationToken).ConfigureAwait(false);
                return new CompensationResult(false);
            }

            var compensationWasAlreadyRunning =
                string.Equals(receipt.CompensationStatus, "Running", StringComparison.Ordinal);
            try
            {
                var compensationInput = OperationSequenceMappingEvaluator.BuildInput(
                    parentInput,
                    completedOutputs,
                    compensation.InputMapping);
                _validator.ValidateInput(step.CompensationDefinition.InputSchema, compensationInput);
                var targetRecordId = ResolveTargetRecordId(
                    compensation.TargetMapping,
                    parentInput,
                    completedOutputs,
                    parentExecution.TargetRecordId);
                var expectedVersion = ResolveExpectedVersion(
                    compensation.ExpectedVersionMapping,
                    parentInput,
                    completedOutputs);

                if (receipt.CompensationStatus is null)
                {
                    receipt = await UpdateCompensationReceiptAsync(
                        receipt,
                        "Pending",
                        null,
                        null,
                        null,
                        null,
                        null,
                        cancellationToken).ConfigureAwait(false);
                }

                if (string.Equals(receipt.CompensationStatus, "Pending", StringComparison.Ordinal))
                {
                    receipt = await UpdateCompensationReceiptAsync(
                        receipt,
                        "Running",
                        null,
                        null,
                        null,
                        _timeProvider.GetUtcNow(),
                        null,
                        cancellationToken).ConfigureAwait(false);
                }
                else if (!string.Equals(receipt.CompensationStatus, "Running", StringComparison.Ordinal))
                {
                    return new CompensationResult(false);
                }

                var remainingCompensationBudget = MaximumDuration - (_timeProvider.GetUtcNow() - parentExecution.StartedAt);
                using var compensationBudget = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                compensationBudget.CancelAfter(remainingCompensationBudget > TimeSpan.Zero ? remainingCompensationBudget : TimeSpan.Zero);
                OperationExecutionResult result;
                try
                {
                    result = await _runtime.ExecuteAsync(
                        new OperationExecuteCommand(
                            applicationCode,
                            new OperationRequest
                            {
                                OperationId = step.CompensationDefinition.OperationId,
                                OperationVersion = step.CompensationDefinition.Version,
                                Input = compensationInput,
                                TargetRecordId = targetRecordId,
                                ExpectedVersion = expectedVersion,
                                IdempotencyKey = receipt.CompensationIdempotencyKey
                            },
                            principal,
                            correlationId),
                        compensationBudget.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
                {
                    throw new OperationException(
                        OperationErrorCodes.OutcomeUnknown,
                        "A compensation Operation exceeded the remaining sequence execution budget.",
                        503);
                }

                if (string.Equals(result.Status, OperationContractConstants.ExecutionStatusInProgress, StringComparison.Ordinal)
                    || string.Equals(result.Status, OperationContractConstants.ExecutionStatusAccepted, StringComparison.Ordinal))
                {
                    // Keep the compensation receipt Running so a retry can replay the same
                    // idempotency key and observe the child's eventual terminal result.
                    throw new OperationException(
                        OperationErrorCodes.OutcomeUnknown,
                        "A compensation Operation with the deterministic idempotency key is still in progress.",
                        503);
                }

                if (!string.Equals(result.Status, OperationContractConstants.ExecutionStatusSucceeded, StringComparison.Ordinal))
                {
                    await SetCompensationFailedAsync(
                        receipt,
                        result.Error?.Code ?? "OPERATION_SEQUENCE_COMPENSATION_FAILED",
                        "A compensation Operation did not complete successfully.",
                        cancellationToken).ConfigureAwait(false);
                    return new CompensationResult(false);
                }

                receipt = await UpdateCompensationReceiptAsync(
                    receipt,
                    "Compensated",
                    result.ExecutionId,
                    null,
                    null,
                    receipt.CompensationStartedAt ?? _timeProvider.GetUtcNow(),
                    _timeProvider.GetUtcNow(),
                    cancellationToken).ConfigureAwait(false);
            }
            catch (OperationException exception) when (exception.HttpStatusCode is >= 400 and < 500
                || string.Equals(exception.Code, OperationErrorCodes.OutputInvalid, StringComparison.Ordinal))
            {
                if (compensationWasAlreadyRunning)
                {
                    throw new OperationException(
                        OperationErrorCodes.OutcomeUnknown,
                        "A running compensation could not be safely remapped; retry will reconcile its idempotency record.",
                        503);
                }

                await SetCompensationFailedAsync(
                    receipt,
                    exception.Code,
                    "A compensation Operation rejected its mapped input or target.",
                    cancellationToken).ConfigureAwait(false);
                return new CompensationResult(false);
            }
            catch (OperationSequenceMappingException)
            {
                if (compensationWasAlreadyRunning)
                {
                    throw new OperationException(
                        OperationErrorCodes.OutcomeUnknown,
                        "A running compensation mapping could not be safely reconstructed; retry will reconcile its idempotency record.",
                        503);
                }

                await SetCompensationFailedAsync(
                    receipt,
                    "OPERATION_SEQUENCE_COMPENSATION_MAPPING_INVALID",
                    "A compensation mapping could not be resolved.",
                    cancellationToken).ConfigureAwait(false);
                return new CompensationResult(false);
            }
        }

        return new CompensationResult(true);
    }

    private async Task SetCompensationFailedAsync(
        OperationSequenceStepReceiptRecord receipt,
        string errorCode,
        string errorMessage,
        CancellationToken cancellationToken)
    {
        if (receipt.CompensationStatus is null)
        {
            receipt = await UpdateCompensationReceiptAsync(
                receipt,
                "Pending",
                null,
                null,
                null,
                null,
                null,
                cancellationToken).ConfigureAwait(false);
        }

        if (string.Equals(receipt.CompensationStatus, "Pending", StringComparison.Ordinal))
        {
            receipt = await UpdateCompensationReceiptAsync(
                receipt,
                "Running",
                null,
                null,
                null,
                _timeProvider.GetUtcNow(),
                null,
                cancellationToken).ConfigureAwait(false);
        }

        if (!string.Equals(receipt.CompensationStatus, "Running", StringComparison.Ordinal))
            throw new InvalidOperationException("Only a pending or running compensation receipt can fail.");

        _ = await UpdateCompensationReceiptAsync(
            receipt,
            "CompensationFailed",
            receipt.CompensationExecutionId,
            errorCode,
            errorMessage,
            receipt.CompensationStartedAt ?? _timeProvider.GetUtcNow(),
            _timeProvider.GetUtcNow(),
            cancellationToken).ConfigureAwait(false);
    }

    private async Task<OperationSequenceStepReceiptRecord> UpdateCompensationReceiptAsync(
        OperationSequenceStepReceiptRecord receipt,
        string compensationStatus,
        Guid? compensationExecutionId,
        string? compensationErrorCode,
        string? compensationErrorMessage,
        DateTimeOffset? compensationStartedAt,
        DateTimeOffset? compensationCompletedAt,
        CancellationToken cancellationToken)
    {
        var update = new OperationSequenceStepReceiptUpdate(
            receipt.Status,
            receipt.ChildExecutionId,
            receipt.ProjectedOutput,
            receipt.ErrorCode,
            receipt.ErrorMessage,
            compensationStatus,
            compensationExecutionId,
            compensationErrorCode,
            compensationErrorMessage,
            receipt.StartedAt,
            receipt.CompletedAt,
            compensationStartedAt,
            compensationCompletedAt);

        if (await _receipts.TryUpdateAsync(receipt.Id, receipt.Revision, update, cancellationToken).ConfigureAwait(false))
            return (await _receipts.GetAsync(receipt.ParentExecutionId, receipt.StepId, cancellationToken).ConfigureAwait(false))
                ?? throw new InvalidOperationException("Updated compensation receipt could not be reloaded.");

        var current = await _receipts.GetAsync(receipt.ParentExecutionId, receipt.StepId, cancellationToken).ConfigureAwait(false)
            ?? throw new InvalidOperationException("Sequence receipt disappeared during compensation compare-and-swap.");
        if (string.Equals(current.CompensationStatus, compensationStatus, StringComparison.Ordinal)
            && current.CompensationExecutionId == compensationExecutionId
            && string.Equals(current.CompensationErrorCode, compensationErrorCode, StringComparison.Ordinal))
            return current;

        throw new InvalidOperationException("Compensation receipt changed concurrently; retry delivery to resume.");
    }

    private sealed record CompensationResult(bool Succeeded);

    private static void ThrowIfRunningReceipt(
        OperationSequenceStepReceiptRecord? receipt,
        string message)
    {
        if (receipt is { Status: "Running" })
        {
            throw new OperationException(
                OperationErrorCodes.OutcomeUnknown,
                message,
                503);
        }
    }

    private async Task RecordPreExecutionFailureAsync(
        OperationExecutionRecord parentExecution,
        OperationSequenceResolvedStep step,
        string errorCode,
        string errorMessage,
        CancellationToken cancellationToken)
    {
        var receipt = await _receipts.EnsurePendingAsync(
            CreateReceiptRequest(parentExecution, step, OperationInputHasher.ComputeSha256Hex(EmptyObject())),
            cancellationToken).ConfigureAwait(false);
        await MarkFailedAsync(receipt, errorCode, errorMessage, cancellationToken).ConfigureAwait(false);
    }

    private static OperationSequenceStepReceiptCreateRequest CreateReceiptRequest(
        OperationExecutionRecord parentExecution,
        OperationSequenceResolvedStep step,
        string inputHash) =>
        new(
            Guid.NewGuid(),
            parentExecution.ApplicationId,
            parentExecution.Id,
            step.Binding.StepId,
            step.Order,
            step.Definition.OperationId,
            step.Definition.Version,
            OperationSequenceIdempotencyKey.ForStep(parentExecution.Id, step.Binding.StepId),
            inputHash,
            step.Binding.Compensation?.OperationId,
            step.Binding.Compensation?.Version,
            step.Binding.Compensation is null
                ? null
                : OperationSequenceIdempotencyKey.ForCompensation(parentExecution.Id, step.Binding.StepId));

    private async Task MarkFailedAsync(
        OperationSequenceStepReceiptRecord receipt,
        string errorCode,
        string errorMessage,
        CancellationToken cancellationToken,
        Guid? childExecutionId = null)
    {
        if (string.Equals(receipt.Status, "Pending", StringComparison.Ordinal))
        {
            receipt = await UpdateReceiptAsync(
                receipt,
                status: "Running",
                childExecutionId: null,
                projectedOutput: null,
                errorCode: null,
                errorMessage: null,
                startedAt: _timeProvider.GetUtcNow(),
                completedAt: null,
                cancellationToken).ConfigureAwait(false);
        }

        if (!string.Equals(receipt.Status, "Running", StringComparison.Ordinal))
            throw new InvalidOperationException("Only a pending or running sequence receipt can be failed.");

        _ = await UpdateReceiptAsync(
            receipt,
            status: "Failed",
            childExecutionId: childExecutionId ?? receipt.ChildExecutionId,
            projectedOutput: receipt.ProjectedOutput,
            errorCode: errorCode,
            errorMessage: errorMessage,
            startedAt: receipt.StartedAt ?? _timeProvider.GetUtcNow(),
            completedAt: _timeProvider.GetUtcNow(),
            cancellationToken).ConfigureAwait(false);
    }

    private async Task<OperationSequenceStepReceiptRecord> UpdateReceiptAsync(
        OperationSequenceStepReceiptRecord receipt,
        string status,
        Guid? childExecutionId,
        JsonElement? projectedOutput,
        string? errorCode,
        string? errorMessage,
        DateTimeOffset? startedAt,
        DateTimeOffset? completedAt,
        CancellationToken cancellationToken)
    {
        var update = new OperationSequenceStepReceiptUpdate(
            status,
            childExecutionId,
            projectedOutput,
            errorCode,
            errorMessage,
            receipt.CompensationStatus,
            receipt.CompensationExecutionId,
            receipt.CompensationErrorCode,
            receipt.CompensationErrorMessage,
            startedAt,
            completedAt,
            receipt.CompensationStartedAt,
            receipt.CompensationCompletedAt);

        if (await _receipts.TryUpdateAsync(receipt.Id, receipt.Revision, update, cancellationToken).ConfigureAwait(false))
            return (await _receipts.GetAsync(receipt.ParentExecutionId, receipt.StepId, cancellationToken).ConfigureAwait(false))
                ?? throw new InvalidOperationException("Updated sequence step receipt could not be reloaded.");

        var current = await _receipts.GetAsync(receipt.ParentExecutionId, receipt.StepId, cancellationToken).ConfigureAwait(false)
            ?? throw new InvalidOperationException("Sequence step receipt disappeared during a compare-and-swap update.");
        if (string.Equals(current.Status, status, StringComparison.Ordinal)
            && current.ChildExecutionId == childExecutionId
            && string.Equals(current.ErrorCode, errorCode, StringComparison.Ordinal))
            return current;

        throw new InvalidOperationException("Sequence step receipt changed concurrently; retry delivery to resume from durable state.");
    }

    private static OperationSequenceExecutionResult Failed(string code, string message) =>
        new(false, null, code, message);

    private static JsonElement EmptyObject()
    {
        using var document = JsonDocument.Parse("{}");
        return document.RootElement.Clone();
    }
}
