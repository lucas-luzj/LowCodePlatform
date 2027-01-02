using LowCodePlatform.Operation.Application.Abstractions;
using LowCodePlatform.Operation.Contracts;
using LowCodePlatform.Operation.Domain.Operations;

namespace LowCodePlatform.Operation.Application.Services;

/// <summary>
/// Resolves every operation_sequence child to the exact immutable published version.
/// This is deliberately a read-only resolver: it never falls back to current/latest and
/// rejects nested sequences before a consumer can execute any child operation.
/// </summary>
public sealed class OperationSequenceDefinitionResolver
{
    private readonly IOperationDefinitionRepository _definitions;

    public OperationSequenceDefinitionResolver(IOperationDefinitionRepository definitions)
    {
        _definitions = definitions ?? throw new ArgumentNullException(nameof(definitions));
    }

    public async Task<IReadOnlyList<OperationSequenceResolvedStep>> ResolveAsync(
        string applicationCode,
        Guid applicationId,
        OperationDefinition parentDefinition,
        OperationBusinessActionBinding binding,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(applicationCode))
            throw new ArgumentException("Application code is required.", nameof(applicationCode));
        if (applicationId == Guid.Empty)
            throw new ArgumentException("Application id is required.", nameof(applicationId));
        ArgumentNullException.ThrowIfNull(parentDefinition);
        if (string.IsNullOrWhiteSpace(parentDefinition.OperationId))
            throw new ArgumentException("Parent Operation id is required.", nameof(parentDefinition));
        if (parentDefinition.Version < 1)
            throw new ArgumentOutOfRangeException(nameof(parentDefinition));
        if (!string.Equals(
                parentDefinition.OperationKind,
                OperationContractConstants.OperationKindBusinessAction,
                StringComparison.Ordinal))
            throw new OperationSequenceDefinitionException(
                "An operation_sequence parent must be a business_action Operation.");
        ArgumentNullException.ThrowIfNull(binding);

        if (!string.Equals(binding.Type, "operation_sequence", StringComparison.Ordinal)
            || binding.Steps is null
            || binding.Steps.Count is < 1 or > OperationContractConstants.OperationSequenceMaxSteps)
            throw new OperationSequenceDefinitionException("The operation_sequence binding is invalid.");

        var resolved = new List<OperationSequenceResolvedStep>(binding.Steps.Count);
        var stepIds = new HashSet<string>(StringComparer.Ordinal);
        for (var index = 0; index < binding.Steps.Count; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var step = binding.Steps[index];
            if (step is null
                || string.IsNullOrWhiteSpace(step.StepId)
                || !stepIds.Add(step.StepId)
                || string.IsNullOrWhiteSpace(step.OperationId)
                || step.Version < 1)
                throw new OperationSequenceDefinitionException("A sequence step has an invalid or duplicate identity.");

            if (string.Equals(step.OperationId, parentDefinition.OperationId, StringComparison.Ordinal))
                throw new OperationSequenceDefinitionException("A sequence cannot directly reference its parent Operation.");

            var record = await _definitions.GetPublishedAsync(
                applicationCode,
                step.OperationId,
                step.Version,
                cancellationToken).ConfigureAwait(false);
            if (record is null || record.Document is null
                || record.ApplicationDbId != applicationId
                || !string.Equals(record.Status, OperationContractConstants.LifecyclePublished, StringComparison.Ordinal)
                || record.Version != step.Version
                || !string.Equals(record.OperationId, step.OperationId, StringComparison.Ordinal))
                throw new OperationSequenceDefinitionException(
                    $"Sequence step '{step.StepId}' does not resolve to its exact published Operation version.");

            var document = OperationDefinitionParser.Parse(record.Document);
            if (!string.Equals(document.OperationId, step.OperationId, StringComparison.Ordinal)
                || document.Version != step.Version)
                throw new OperationSequenceDefinitionException(
                    $"Sequence step '{step.StepId}' document identity does not match its pinned published record.");
            if (!IsSynchronousChildOperationKind(document.OperationKind))
                throw new OperationSequenceDefinitionException(
                    $"Sequence step '{step.StepId}' must resolve to a synchronous Operation kind.");

            OperationDefinitionRecord? compensationRecord = null;
            OperationDefinition? compensationDefinition = null;
            if (step.Compensation is { } compensation)
            {
                if (string.IsNullOrWhiteSpace(compensation.OperationId) || compensation.Version < 1
                    || string.Equals(compensation.OperationId, parentDefinition.OperationId, StringComparison.Ordinal)
                    || string.Equals(compensation.OperationId, step.OperationId, StringComparison.Ordinal))
                    throw new OperationSequenceDefinitionException(
                        $"Sequence step '{step.StepId}' has an invalid compensation binding.");

                compensationRecord = await _definitions.GetPublishedAsync(
                    applicationCode,
                    compensation.OperationId,
                    compensation.Version,
                    cancellationToken).ConfigureAwait(false);
                if (compensationRecord is null || compensationRecord.Document is null
                    || compensationRecord.ApplicationDbId != applicationId
                    || !string.Equals(compensationRecord.Status, OperationContractConstants.LifecyclePublished, StringComparison.Ordinal)
                    || compensationRecord.Version != compensation.Version
                    || !string.Equals(compensationRecord.OperationId, compensation.OperationId, StringComparison.Ordinal))
                    throw new OperationSequenceDefinitionException(
                        $"Sequence step '{step.StepId}' compensation does not resolve to its exact published Operation version.");

                compensationDefinition = OperationDefinitionParser.Parse(compensationRecord.Document);
                if (!string.Equals(compensationDefinition.OperationId, compensation.OperationId, StringComparison.Ordinal)
                    || compensationDefinition.Version != compensation.Version)
                    throw new OperationSequenceDefinitionException(
                        $"Sequence step '{step.StepId}' compensation document identity does not match its pinned published record.");
                if (!IsSynchronousChildOperationKind(compensationDefinition.OperationKind))
                    throw new OperationSequenceDefinitionException(
                        $"Sequence step '{step.StepId}' compensation must resolve to a synchronous Operation kind.");
            }

            resolved.Add(new OperationSequenceResolvedStep(
                step, record, document, index, compensationRecord, compensationDefinition));
        }

        OperationSequenceSchemaCompatibilityValidator.Validate(parentDefinition, resolved);
        return resolved;
    }

    private static bool IsSynchronousChildOperationKind(string operationKind) =>
        string.Equals(operationKind, OperationContractConstants.OperationKindCreate, StringComparison.Ordinal)
        || string.Equals(operationKind, OperationContractConstants.OperationKindUpdate, StringComparison.Ordinal)
        || string.Equals(operationKind, OperationContractConstants.OperationKindDelete, StringComparison.Ordinal)
        || string.Equals(operationKind, OperationContractConstants.OperationKindChildUpdate, StringComparison.Ordinal)
        || string.Equals(operationKind, OperationContractConstants.OperationKindChildDelete, StringComparison.Ordinal)
        || string.Equals(operationKind, OperationContractConstants.OperationKindReplaceChildCollection, StringComparison.Ordinal);
}

public sealed record OperationSequenceResolvedStep(
    OperationBusinessActionStep Binding,
    OperationDefinitionRecord PublishedRecord,
    OperationDefinition Definition,
    int Order,
    OperationDefinitionRecord? CompensationRecord,
    OperationDefinition? CompensationDefinition);

public sealed class OperationSequenceDefinitionException : Exception
{
    public OperationSequenceDefinitionException(string message) : base(message) { }
}
