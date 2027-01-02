using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using LowCodePlatform.Operation.Contracts;
using LowCodePlatform.Operation.Domain.Rules;

namespace LowCodePlatform.Operation.Domain.Operations;

/// <summary>
/// Parses an Operation Definition document into the validated domain model and enforces base
/// semantic rules (identifier formats, required fields, version, rule phases, effect/transition
/// field references and policy constraints).
/// </summary>
public static class OperationDefinitionParser
{
    public const string OperationIdPattern = "^[a-z][a-z0-9_]{0,149}$";
    public const string FieldIdPattern = "^[a-z][a-z0-9_]{0,149}$";
    public const string EntityIdPattern = "^[A-Za-z][A-Za-z0-9_]{0,149}$";
    public const string RelationshipIdPattern = "^[A-Za-z][A-Za-z0-9_-]{0,149}$";
    public const string EventTypePattern = "^[a-z][a-z0-9_.]{0,199}$";
    public const string SequenceStepIdPattern = "^[a-z][a-z0-9_]{0,63}$";

    private static readonly Regex OperationIdRegex = new(OperationIdPattern, RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex FieldIdRegex = new(FieldIdPattern, RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex EntityIdRegex = new(EntityIdPattern, RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex RelationshipIdRegex = new(RelationshipIdPattern, RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex EventTypeRegex = new(EventTypePattern, RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex SequenceStepIdRegex = new(SequenceStepIdPattern, RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        PropertyNameCaseInsensitive = false
    };

    public static OperationDefinition Parse(string json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            throw Invalid("Operation definition JSON must not be empty.", "$");
        }

        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(json);
        }
        catch (JsonException exception)
        {
            throw new OperationException(
                OperationErrorCodes.DefinitionInvalid,
                $"Operation definition is not valid JSON: {exception.Message}",
                innerException: exception);
        }

        using (document)
        {
            return Parse(document.RootElement);
        }
    }

    public static OperationDefinition Parse(JsonElement element)
    {
        if (element.ValueKind != JsonValueKind.Object)
        {
            throw Invalid("Operation definition must be a JSON object.", "$");
        }

        OperationDefinitionDocument? document;
        try
        {
            document = element.Deserialize<OperationDefinitionDocument>(JsonOptions);
        }
        catch (JsonException exception)
        {
            throw new OperationException(
                OperationErrorCodes.DefinitionInvalid,
                $"Operation definition does not match the contract: {exception.Message}",
                innerException: exception);
        }

        if (document is null)
        {
            throw Invalid("Operation definition must not be null.", "$");
        }

        return Parse(document);
    }

    public static OperationDefinition Parse(OperationDefinitionDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);

        var diagnostics = new List<OperationDiagnostic>();

        if (string.IsNullOrEmpty(document.OperationId) || !OperationIdRegex.IsMatch(document.OperationId))
        {
            AddError(diagnostics, "$.operation_id", $"operation_id must match {OperationIdPattern}.");
        }

        if (document.Version < 1)
        {
            AddError(diagnostics, "$.version", "version must be >= 1.");
        }

        if (string.IsNullOrWhiteSpace(document.Name) || document.Name.Length > 200)
        {
            AddError(diagnostics, "$.name", "name is required and must be at most 200 characters.");
        }

        var operationKind = string.IsNullOrWhiteSpace(document.OperationKind)
            ? OperationContractConstants.OperationKindUpdate
            : document.OperationKind;
        if (!OperationContractConstants.OperationKinds.Contains(operationKind, StringComparer.Ordinal))
        {
            AddError(diagnostics, "$.operation_kind", "operation_kind is not supported by the frozen Operation contract.");
        }

        var isWorkflowAction = IsOneOf(
            operationKind,
            OperationContractConstants.OperationKindWorkflowStart,
            OperationContractConstants.OperationKindWorkflowTaskAction);
        var isBusinessAction = string.Equals(
            operationKind,
            OperationContractConstants.OperationKindBusinessAction,
            StringComparison.Ordinal);
        if (document.SchemaVersion is not null
            && !string.Equals(document.SchemaVersion, OperationContractConstants.SchemaVersion, StringComparison.Ordinal))
        {
            AddError(diagnostics, "$.schema_version", $"schema_version must be '{OperationContractConstants.SchemaVersion}'.");
        }
        if ((isWorkflowAction || isBusinessAction)
            && !string.Equals(document.SchemaVersion, OperationContractConstants.SchemaVersion, StringComparison.Ordinal))
        {
            AddError(diagnostics, "$.schema_version", "Action operation kinds require schema_version 1.0.0.");
        }

        var capabilities = document.Capabilities ?? [];
        if (capabilities.Distinct(StringComparer.Ordinal).Count() != capabilities.Count)
        {
            AddError(diagnostics, "$.capabilities", "capabilities must not contain duplicates.");
        }
        if (isWorkflowAction && !capabilities.Contains("workflow_actions", StringComparer.Ordinal))
        {
            AddError(diagnostics, "$.capabilities", "Workflow operation kinds require the workflow_actions capability.");
        }
        if (isBusinessAction && !capabilities.Contains("business_action", StringComparer.Ordinal))
        {
            AddError(diagnostics, "$.capabilities", "business_action requires the business_action capability.");
        }
        if (isWorkflowAction)
        {
            ValidateWorkflowBinding(document.WorkflowBinding, operationKind, diagnostics);
            if (document.BusinessAction is not null)
            {
                AddError(diagnostics, "$.business_action", "Workflow operation kinds must not declare business_action.");
            }
        }
        else if (isBusinessAction)
        {
            ValidateBusinessAction(document.BusinessAction, document.OperationId, diagnostics);
            if (document.WorkflowBinding is not null)
            {
                AddError(diagnostics, "$.workflow_binding", "business_action must not declare workflow_binding.");
            }
        }
        else if (document.WorkflowBinding is not null || document.BusinessAction is not null)
        {
            AddError(diagnostics, "$", "Action bindings are only valid for their matching operation_kind.");
        }

        if (document.Description is { Length: > 2000 })
        {
            AddError(diagnostics, "$.description", "description must be at most 2000 characters.");
        }

        if (document.Target is null)
        {
            AddError(diagnostics, "$.target", "target is required.");
        }
        else
        {
            if (string.IsNullOrEmpty(document.Target.EntityId) || !EntityIdRegex.IsMatch(document.Target.EntityId))
            {
                AddError(diagnostics, "$.target.entity_id", $"target.entity_id must match {EntityIdPattern}.");
            }

            if (document.Target.IdField is { } idField && !FieldIdRegex.IsMatch(idField))
            {
                AddError(diagnostics, "$.target.id_field", $"target.id_field must match {FieldIdPattern}.");
            }
        }

        if (document.InputSchema is not { ValueKind: JsonValueKind.Object })
        {
            AddError(diagnostics, "$.input_schema", "input_schema must be a JSON Schema object.");
        }

        if (document.OutputSchema is not { ValueKind: JsonValueKind.Object })
        {
            AddError(diagnostics, "$.output_schema", "output_schema must be a JSON Schema object.");
        }

        if (document.Authorization is null || string.IsNullOrWhiteSpace(document.Authorization.Action))
        {
            AddError(diagnostics, "$.authorization.action", "authorization.action is required.");
        }

        if (document.TransactionPolicy is null)
        {
            AddError(diagnostics, "$.transaction_policy", "transaction_policy is required.");
        }
        else if (!string.Equals(document.TransactionPolicy.Mode, OperationContractConstants.TransactionModeSingleTransaction, StringComparison.Ordinal))
        {
            AddError(diagnostics, "$.transaction_policy.mode", $"transaction_policy.mode must be '{OperationContractConstants.TransactionModeSingleTransaction}'.");
        }

        if (document.ConcurrencyPolicy is null)
        {
            AddError(diagnostics, "$.concurrency_policy", "concurrency_policy is required.");
        }
        else
        {
            if (!IsOneOf(document.ConcurrencyPolicy.Mode, OperationContractConstants.ConcurrencyModeNone, OperationContractConstants.ConcurrencyModeVersion, OperationContractConstants.ConcurrencyModeEtag))
            {
                AddError(diagnostics, "$.concurrency_policy.mode", "concurrency_policy.mode must be one of none, version, etag.");
            }

            if (document.ConcurrencyPolicy.FieldId is { } concurrencyField && !FieldIdRegex.IsMatch(concurrencyField))
            {
                AddError(diagnostics, "$.concurrency_policy.field_id", $"concurrency_policy.field_id must match {FieldIdPattern}.");
            }
        }

        if (document.IdempotencyPolicy is null)
        {
            AddError(diagnostics, "$.idempotency_policy", "idempotency_policy is required.");
        }
        else
        {
            if (document.IdempotencyPolicy.KeyField is { } keyField && !FieldIdRegex.IsMatch(keyField))
            {
                AddError(diagnostics, "$.idempotency_policy.key_field", $"idempotency_policy.key_field must match {FieldIdPattern}.");
            }

            if (document.IdempotencyPolicy.RetentionSeconds is <= 0)
            {
                AddError(diagnostics, "$.idempotency_policy.retention_seconds", "idempotency_policy.retention_seconds must be >= 1.");
            }

            if ((operationKind is OperationContractConstants.OperationKindCreate
                or OperationContractConstants.OperationKindDelete
                or OperationContractConstants.OperationKindChildUpdate
                or OperationContractConstants.OperationKindChildDelete
                or OperationContractConstants.OperationKindReplaceChildCollection
                or OperationContractConstants.OperationKindBusinessAction
                or OperationContractConstants.OperationKindWorkflowStart
                or OperationContractConstants.OperationKindWorkflowTaskAction)
                && !document.IdempotencyPolicy.Required)
            {
                AddError(
                    diagnostics,
                    "$.idempotency_policy.required",
                    "High-risk create, delete, aggregate child and action operations must require an idempotency key.");
            }

            if (!string.Equals(document.IdempotencyPolicy.Scope, OperationContractConstants.IdempotencyScopePrincipal, StringComparison.Ordinal))
            {
                AddError(diagnostics, "$.idempotency_policy.scope", $"idempotency_policy.scope must be '{OperationContractConstants.IdempotencyScopePrincipal}'.");
            }
        }

        if (document.AuditPolicy is null)
        {
            AddError(diagnostics, "$.audit_policy", "audit_policy is required.");
        }
        else
        {
            foreach (var sensitiveField in document.AuditPolicy.SensitiveFields ?? [])
            {
                if (!FieldIdRegex.IsMatch(sensitiveField))
                {
                    AddError(diagnostics, "$.audit_policy.sensitive_fields", $"Sensitive field '{sensitiveField}' must match {FieldIdPattern}.");
                }
            }
        }

        if (document.FailurePolicy is null)
        {
            AddError(diagnostics, "$.failure_policy", "failure_policy is required.");
        }
        else
        {
            if (!string.Equals(document.FailurePolicy.BusinessRejection, OperationContractConstants.ExecutionStatusRejected, StringComparison.Ordinal))
            {
                AddError(diagnostics, "$.failure_policy.business_rejection", "failure_policy.business_rejection must be 'Rejected'.");
            }

            if (!string.Equals(document.FailurePolicy.TechnicalFailure, OperationContractConstants.ExecutionStatusFailed, StringComparison.Ordinal))
            {
                AddError(diagnostics, "$.failure_policy.technical_failure", "failure_policy.technical_failure must be 'Failed'.");
            }

            if (!string.Equals(document.FailurePolicy.OutcomeUnknown, OperationContractConstants.ExecutionStatusOutcomeUnknown, StringComparison.Ordinal))
            {
                AddError(diagnostics, "$.failure_policy.outcome_unknown", "failure_policy.outcome_unknown must be 'OutcomeUnknown'.");
            }

            if (document.FailurePolicy.RetryOnUnknown)
            {
                AddError(diagnostics, "$.failure_policy.retry_on_unknown", "failure_policy.retry_on_unknown must be false.");
            }
        }

        if (document.CompensationPolicy is null)
        {
            AddError(diagnostics, "$.compensation_policy", "compensation_policy is required.");
        }
        else
        {
            var mode = document.CompensationPolicy.Mode;
            if (!IsOneOf(
                    mode,
                    OperationContractConstants.CompensationModeNone,
                    OperationContractConstants.CompensationModeReversible,
                    OperationContractConstants.CompensationModeCompensatingOperation,
                    OperationContractConstants.CompensationModeManualRecovery))
            {
                AddError(diagnostics, "$.compensation_policy.mode", "compensation_policy.mode is not supported.");
            }

            if (string.Equals(mode, OperationContractConstants.CompensationModeCompensatingOperation, StringComparison.Ordinal)
                && string.IsNullOrWhiteSpace(document.CompensationPolicy.CompensationOperationId))
            {
                AddError(diagnostics, "$.compensation_policy.compensation_operation_id", "compensating_operation requires compensation_operation_id.");
            }

            if (document.CompensationPolicy.CompensationOperationId is { } compensationOperationId
                && !OperationIdRegex.IsMatch(compensationOperationId))
            {
                AddError(diagnostics, "$.compensation_policy.compensation_operation_id", $"compensation_operation_id must match {OperationIdPattern}.");
            }
        }

        var preconditions = ParseConditions(document.Preconditions, diagnostics);
        var invariants = ParseInvariants(document.Invariants, diagnostics);
        var rules = ParseRules(document.Rules, diagnostics);
        var stateTransitions = ValidateStateTransitions(document.StateTransitions, diagnostics);
        var effects = ParseEffects(document.Effects, diagnostics);
        var domainEvents = ValidateDomainEvents(document.DomainEvents, diagnostics);
        var childCollections = ParseChildCollections(document.ChildCollections, diagnostics);
        var parentBinding = ParseParentBinding(document.ParentBinding, diagnostics);
        var aggregateMutations = ParseAggregateMutations(document.AggregateMutations, operationKind, diagnostics);
        ValidateAggregateInputSchema(document.InputSchema, aggregateMutations, diagnostics);
        var parentAuthorization = ParseAuthorizationAction(document.ParentAuthorization, "$.parent_authorization", diagnostics);
        var childAuthorization = ParseChildAuthorization(document.ChildAuthorization, diagnostics);
        var relationshipAuthorization = ParseAuthorizationAction(document.RelationshipAuthorization, "$.relationship_authorization", diagnostics);

        if (aggregateMutations.Count > 0 && (parentAuthorization is null || childAuthorization is null))
        {
            AddError(diagnostics, "$.parent_authorization", "Aggregate child mutations require explicit parent_authorization and child_authorization actions.");
        }

        var aggregateKind = IsOneOf(
            operationKind,
            OperationContractConstants.OperationKindChildUpdate,
            OperationContractConstants.OperationKindChildDelete,
            OperationContractConstants.OperationKindReplaceChildCollection);
        if (aggregateKind
            && !string.Equals(document.SchemaVersion, OperationContractConstants.SchemaVersion, StringComparison.Ordinal))
        {
            AddError(diagnostics, "$.schema_version", "Aggregate child operation kinds require schema_version 1.0.0.");
        }
        if (aggregateKind && !capabilities.Contains("aggregate_mutations", StringComparer.Ordinal))
        {
            AddError(diagnostics, "$.capabilities", "Aggregate child operations require the aggregate_mutations capability.");
        }
        if (aggregateKind && aggregateMutations.Count == 0)
        {
            AddError(diagnostics, "$.aggregate_mutations", "Aggregate child operations require at least one aggregate_mutation.");
        }
        if (!aggregateKind && document.AggregateMutations is not null)
        {
            AddError(diagnostics, "$.aggregate_mutations", "aggregate_mutations is only supported for child_update, child_delete and replace_child_collection.");
        }
        if (!aggregateKind && capabilities.Contains("aggregate_mutations", StringComparer.Ordinal))
        {
            AddError(diagnostics, "$.capabilities", "The aggregate_mutations capability is only supported for child_update, child_delete and replace_child_collection.");
        }
        if (!aggregateKind && document.ParentAuthorization is not null)
        {
            AddError(diagnostics, "$.parent_authorization", "parent_authorization is only supported for aggregate child operations.");
        }
        if (!aggregateKind && document.ChildAuthorization is not null)
        {
            AddError(diagnostics, "$.child_authorization", "child_authorization is only supported for aggregate child operations.");
        }
        if (document.RelationshipAuthorization is not null)
        {
            AddError(diagnostics, "$.relationship_authorization", "relationship_authorization is not enabled by the current Operation runtime contract.");
        }


        if (string.Equals(operationKind, OperationContractConstants.OperationKindCreate, StringComparison.Ordinal))
        {
            if (document.ConcurrencyPolicy is not null
                && !string.Equals(document.ConcurrencyPolicy.Mode, OperationContractConstants.ConcurrencyModeNone, StringComparison.Ordinal))
            {
                AddError(diagnostics, "$.concurrency_policy.mode", "create operations require concurrency_policy.mode = 'none'.");
            }

            if (effects.Count == 0)
            {
                AddError(diagnostics, "$.effects", "create operations require at least one effect.");
            }
        }
        else
        {
            if (childCollections.Count > 0)
            {
                AddError(diagnostics, "$.child_collections", "child_collections is only supported for create operations.");
            }

            if (parentBinding is not null)
            {
                AddError(diagnostics, "$.parent_binding", "parent_binding is only supported for create operations.");
            }

            if (string.Equals(operationKind, OperationContractConstants.OperationKindDelete, StringComparison.Ordinal)
                && effects.Count > 0)
            {
                AddError(diagnostics, "$.effects", "delete operations must not declare effects.");
            }
        }

        if (isWorkflowAction || isBusinessAction)
        {
            if (effects.Count > 0)
            {
                AddError(diagnostics, "$.effects", "Action operation kinds must not declare direct business-record effects.");
            }

            if (stateTransitions.Count > 0)
            {
                AddError(diagnostics, "$.state_transitions", "Action operation kinds must not declare direct business-record state transitions.");
            }
        }

        if (isBusinessAction
            && string.Equals(document.BusinessAction?.FailurePolicy, "compensate", StringComparison.Ordinal)
            && string.Equals(document.CompensationPolicy?.Mode, OperationContractConstants.CompensationModeNone, StringComparison.Ordinal))
        {
            AddError(diagnostics, "$.compensation_policy.mode", "A compensating Business Action failure policy requires a non-none compensation policy.");
        }

        if (diagnostics.Count > 0)
        {
            throw OperationException.WithDiagnostics(
                OperationErrorCodes.DefinitionInvalid,
                $"Operation definition '{document.OperationId}' is invalid: {diagnostics[0].Message}",
                diagnostics);
        }

        return new OperationDefinition
        {
            OperationId = document.OperationId,
            OperationKind = operationKind,
            SchemaVersion = document.SchemaVersion,
            Capabilities = document.Capabilities ?? [],
            BusinessAction = document.BusinessAction,
            WorkflowBinding = document.WorkflowBinding,
            ChildCollections = childCollections,
            AggregateMutations = aggregateMutations,
            ParentAuthorization = parentAuthorization,
            ChildAuthorization = childAuthorization,
            RelationshipAuthorization = relationshipAuthorization,
            ParentBinding = parentBinding,
            Version = document.Version,
            Name = document.Name,
            Description = document.Description,
            Target = document.Target!,
            InputSchema = document.InputSchema!.Value,
            OutputSchema = document.OutputSchema!.Value,
            Preconditions = preconditions,
            Authorization = document.Authorization!,
            Invariants = invariants,
            Rules = rules,
            StateTransitions = stateTransitions,
            TransactionPolicy = document.TransactionPolicy!,
            ConcurrencyPolicy = document.ConcurrencyPolicy!,
            IdempotencyPolicy = document.IdempotencyPolicy!,
            Effects = effects,
            DomainEvents = domainEvents,
            AuditPolicy = document.AuditPolicy!,
            FailurePolicy = document.FailurePolicy!,
            CompensationPolicy = document.CompensationPolicy!
        };
    }

    private static void ValidateWorkflowBinding(
        OperationWorkflowBinding? binding,
        string operationKind,
        List<OperationDiagnostic> diagnostics)
    {
        if (binding is null)
        {
            AddError(diagnostics, "$.workflow_binding", "workflow_binding is required for Workflow action kinds.");
            return;
        }

        if (string.IsNullOrEmpty(binding.WorkflowId) || !OperationIdRegex.IsMatch(binding.WorkflowId))
        {
            AddError(diagnostics, "$.workflow_binding.workflow_id", $"workflow_id must match {OperationIdPattern}.");
        }
        if (binding.WorkflowVersion is <= 0)
        {
            AddError(diagnostics, "$.workflow_binding.workflow_version", "workflow_version must be >= 1 when supplied.");
        }

        var isStart = string.Equals(operationKind, OperationContractConstants.OperationKindWorkflowStart, StringComparison.Ordinal);
        if (isStart && binding.Action is not null)
        {
            AddError(diagnostics, "$.workflow_binding.action", "workflow_start must not declare a task action.");
        }
        if (!isStart && !IsOneOf(binding.Action, "claim", "complete", "reject", "transfer"))
        {
            AddError(diagnostics, "$.workflow_binding.action", "workflow_task_action requires claim, complete, reject or transfer.");
        }
    }

    private static void ValidateBusinessAction(
        OperationBusinessAction? action,
        string currentOperationId,
        List<OperationDiagnostic> diagnostics)
    {
        if (action?.ActionBinding is null)
        {
            AddError(diagnostics, "$.business_action.action_binding", "business_action requires an action_binding.");
            return;
        }

        if (action.FailurePolicy is not null && !IsOneOf(action.FailurePolicy, "reject", "fail", "compensate"))
        {
            AddError(diagnostics, "$.business_action.failure_policy", "failure_policy must be reject, fail or compensate.");
        }

        var binding = action.ActionBinding;
        if (string.Equals(binding.Type, "bep", StringComparison.Ordinal))
        {
            if (string.IsNullOrEmpty(binding.BepId) || !OperationIdRegex.IsMatch(binding.BepId))
            {
                AddError(diagnostics, "$.business_action.action_binding.bep_id", $"bep_id must match {OperationIdPattern}.");
            }
            if (binding.BepVersion is <= 0)
            {
                AddError(diagnostics, "$.business_action.action_binding.bep_version", "bep_version must be >= 1 when supplied.");
            }
            if (binding.Steps is { Count: > 0 })
            {
                AddError(diagnostics, "$.business_action.action_binding.steps", "BEP binding must not declare operation_sequence steps.");
            }
        }
        else if (string.Equals(binding.Type, "operation_sequence", StringComparison.Ordinal))
        {
            if (action.FailurePolicy is null)
                AddError(diagnostics, "$.business_action.failure_policy", "operation_sequence requires an explicit failure_policy.");

            if (binding.Steps is not { Count: > 0 })
            {
                AddError(diagnostics, "$.business_action.action_binding.steps", "operation_sequence requires at least one fixed-version step.");
                return;
            }
            if (binding.Steps.Count > OperationContractConstants.OperationSequenceMaxSteps)
                AddError(diagnostics, "$.business_action.action_binding.steps", $"operation_sequence cannot exceed {OperationContractConstants.OperationSequenceMaxSteps} steps.");

            var priorStepOutputKeys = new Dictionary<string, IReadOnlySet<string>>(StringComparer.Ordinal);
            for (var index = 0; index < binding.Steps.Count; index++)
            {
                var step = binding.Steps[index];
                var path = $"$.business_action.action_binding.steps[{index}]";
                if (step is null)
                {
                    AddError(diagnostics, path, "Sequence step must be an object.");
                    continue;
                }
                if (string.IsNullOrEmpty(step.StepId) || !SequenceStepIdRegex.IsMatch(step.StepId))
                    AddError(diagnostics, path + ".step_id", $"step_id must match {SequenceStepIdPattern}.");
                else if (priorStepOutputKeys.ContainsKey(step.StepId))
                    AddError(diagnostics, path + ".step_id", $"Duplicate step_id '{step.StepId}'.");

                if (string.IsNullOrEmpty(step.OperationId) || !OperationIdRegex.IsMatch(step.OperationId))
                    AddError(diagnostics, path + ".operation_id", $"operation_id must match {OperationIdPattern}.");
                if (step.Version < 1)
                    AddError(diagnostics, path + ".version", "version must be >= 1.");
                if (string.Equals(step.OperationId, currentOperationId, StringComparison.Ordinal))
                    AddError(diagnostics, path + ".operation_id", "An operation_sequence cannot reference itself as a step.");

                ValidateSequenceInputMappings(step.InputMapping, path + ".input_mapping", priorStepOutputKeys, diagnostics, allowCurrentStepOutput: false, currentStepId: step.StepId, currentStepOutputKeys: null);
                ValidateSequenceTargetMapping(step.TargetMapping, path + ".target_mapping", priorStepOutputKeys, diagnostics, allowCurrentStepOutput: false, currentStepId: step.StepId, currentStepOutputKeys: null);
                ValidateSequenceValueSource(step.ExpectedVersionMapping, path + ".expected_version_mapping", priorStepOutputKeys, diagnostics, allowCurrentStepOutput: false, currentStepId: step.StepId, currentStepOutputKeys: null, required: false);

                if (step.OutputProjection is null)
                    AddError(diagnostics, path + ".output_projection", "output_projection must be an array.");
                var projectionKeys = new HashSet<string>(StringComparer.Ordinal);
                for (var projectionIndex = 0; step.OutputProjection is not null && projectionIndex < step.OutputProjection.Count; projectionIndex++)
                {
                    var projection = step.OutputProjection[projectionIndex];
                    var projectionPath = path + $".output_projection[{projectionIndex}]";
                    if (projection is null)
                    {
                        AddError(diagnostics, projectionPath, "Output projection entry must be an object.");
                        continue;
                    }
                    if (string.IsNullOrWhiteSpace(projection.OutputKey) || !FieldIdRegex.IsMatch(projection.OutputKey))
                        AddError(diagnostics, projectionPath + ".output_key", $"output_key must match {FieldIdPattern}.");
                    else if (!projectionKeys.Add(projection.OutputKey))
                        AddError(diagnostics, projectionPath + ".output_key", $"Duplicate output_key '{projection.OutputKey}'.");
                    if (!IsValidJsonPointer(projection.SourcePointer))
                        AddError(diagnostics, projectionPath + ".source_pointer", "source_pointer must be a valid RFC 6901 JSON Pointer.");
                }

                if (step.Compensation is not null)
                {
                    var compensation = step.Compensation;
                    var compensationPath = path + ".compensation";
                    if (string.IsNullOrEmpty(compensation.OperationId) || !OperationIdRegex.IsMatch(compensation.OperationId))
                        AddError(diagnostics, compensationPath + ".operation_id", $"operation_id must match {OperationIdPattern}.");
                    if (compensation.Version < 1)
                        AddError(diagnostics, compensationPath + ".version", "version must be >= 1.");
                    if (string.Equals(compensation.OperationId, currentOperationId, StringComparison.Ordinal))
                        AddError(diagnostics, compensationPath + ".operation_id", "An operation_sequence cannot bind itself as a compensation Operation.");
                    ValidateSequenceInputMappings(compensation.InputMapping, compensationPath + ".input_mapping", priorStepOutputKeys, diagnostics, allowCurrentStepOutput: true, currentStepId: step.StepId, currentStepOutputKeys: step.OutputProjection?.Where(item => item is not null).Select(item => item.OutputKey).Where(key => !string.IsNullOrWhiteSpace(key)).ToHashSet(StringComparer.Ordinal));
                    ValidateSequenceTargetMapping(compensation.TargetMapping, compensationPath + ".target_mapping", priorStepOutputKeys, diagnostics, allowCurrentStepOutput: true, currentStepId: step.StepId, currentStepOutputKeys: step.OutputProjection?.Where(item => item is not null).Select(item => item.OutputKey).Where(key => !string.IsNullOrWhiteSpace(key)).ToHashSet(StringComparer.Ordinal));
                    ValidateSequenceValueSource(compensation.ExpectedVersionMapping, compensationPath + ".expected_version_mapping", priorStepOutputKeys, diagnostics, allowCurrentStepOutput: true, currentStepId: step.StepId, currentStepOutputKeys: step.OutputProjection?.Where(item => item is not null).Select(item => item.OutputKey).Where(key => !string.IsNullOrWhiteSpace(key)).ToHashSet(StringComparer.Ordinal), required: false);
                }

                if (string.Equals(action.FailurePolicy, "compensate", StringComparison.Ordinal) && step.Compensation is null)
                    AddError(diagnostics, path + ".compensation", "Every operation_sequence step requires an exact compensation binding when failure_policy is compensate.");
                if (!string.Equals(action.FailurePolicy, "compensate", StringComparison.Ordinal) && step.Compensation is not null)
                    AddError(diagnostics, path + ".compensation", "Compensation bindings are only valid when failure_policy is compensate.");

                // Only completed prior steps are visible to ordinary step mappings.
                if (!string.IsNullOrEmpty(step.StepId)
                    && SequenceStepIdRegex.IsMatch(step.StepId)
                    && !priorStepOutputKeys.ContainsKey(step.StepId))
                {
                    var outputKeys = step.OutputProjection?
                        .Where(projection => projection is not null && !string.IsNullOrWhiteSpace(projection.OutputKey))
                        .Select(projection => projection.OutputKey)
                        .ToHashSet(StringComparer.Ordinal)
                        ?? new HashSet<string>(StringComparer.Ordinal);
                    priorStepOutputKeys[step.StepId] = outputKeys;
                }
            }
            if (binding.BepId is not null || binding.BepVersion is not null)
                AddError(diagnostics, "$.business_action.action_binding", "operation_sequence must not declare BEP fields.");
        }
        else
        {
            AddError(diagnostics, "$.business_action.action_binding.type", "action_binding.type must be bep or operation_sequence.");
        }
    }

    private static void ValidateSequenceInputMappings(
        IReadOnlyList<OperationSequenceInputMapping>? mappings,
        string path,
        IReadOnlyDictionary<string, IReadOnlySet<string>> availableStepOutputKeys,
        List<OperationDiagnostic> diagnostics,
        bool allowCurrentStepOutput,
        string currentStepId,
        IReadOnlySet<string>? currentStepOutputKeys)
    {
        if (mappings is null)
        {
            AddError(diagnostics, path, "input_mapping must be an array.");
            return;
        }

        var targets = new HashSet<string>(StringComparer.Ordinal);
        for (var index = 0; index < mappings.Count; index++)
        {
            var mapping = mappings[index];
            var mappingPath = path + $"[{index}]";
            if (mapping is null)
            {
                AddError(diagnostics, mappingPath, "Mapping entry must be an object.");
                continue;
            }
            if (!IsValidJsonPointer(mapping.TargetPointer) || mapping.TargetPointer.Length == 0)
                AddError(diagnostics, mappingPath + ".target_pointer", "target_pointer must be a non-root RFC 6901 JSON Pointer.");
            else if (!targets.Add(mapping.TargetPointer))
                AddError(diagnostics, mappingPath + ".target_pointer", "Duplicate target_pointer in input_mapping.");
            ValidateSequenceValueSource(mapping.Source, mappingPath + ".source", availableStepOutputKeys, diagnostics, allowCurrentStepOutput, currentStepId, currentStepOutputKeys, required: true);
        }
    }

    private static void ValidateSequenceTargetMapping(
        OperationSequenceTargetMapping? mapping,
        string path,
        IReadOnlyDictionary<string, IReadOnlySet<string>> availableStepOutputKeys,
        List<OperationDiagnostic> diagnostics,
        bool allowCurrentStepOutput,
        string currentStepId,
        IReadOnlySet<string>? currentStepOutputKeys)
    {
        if (mapping is null)
            return;
        if (string.IsNullOrWhiteSpace(mapping.EntityId) || !EntityIdRegex.IsMatch(mapping.EntityId))
            AddError(diagnostics, path + ".entity_id", $"entity_id must match {EntityIdPattern}.");
        ValidateSequenceValueSource(mapping.RecordId, path + ".record_id", availableStepOutputKeys, diagnostics, allowCurrentStepOutput, currentStepId, currentStepOutputKeys, required: true);
    }

    private static void ValidateSequenceValueSource(
        OperationSequenceValueSource? source,
        string path,
        IReadOnlyDictionary<string, IReadOnlySet<string>> availableStepOutputKeys,
        List<OperationDiagnostic> diagnostics,
        bool allowCurrentStepOutput,
        string currentStepId,
        IReadOnlySet<string>? currentStepOutputKeys,
        bool required)
    {
        if (source is null)
        {
            if (required)
                AddError(diagnostics, path, "A mapping source is required.");
            return;
        }

        if (string.Equals(source.Kind, "input_ref", StringComparison.Ordinal))
        {
            if (!IsValidJsonPointer(source.Pointer))
                AddError(diagnostics, path + ".pointer", "input_ref requires a valid JSON Pointer.");
            if (source.StepId is not null || source.Value is not null)
                AddError(diagnostics, path, "input_ref must not contain step_id or value.");
            return;
        }

        if (string.Equals(source.Kind, "step_output_ref", StringComparison.Ordinal))
        {
            if (!IsValidJsonPointer(source.Pointer))
                AddError(diagnostics, path + ".pointer", "step_output_ref requires a valid JSON Pointer.");
            IReadOnlySet<string>? referencedOutputKeys = null;
            if (string.Equals(source.StepId, currentStepId, StringComparison.Ordinal) && allowCurrentStepOutput)
                referencedOutputKeys = currentStepOutputKeys;
            else if (source.StepId is not null)
                availableStepOutputKeys.TryGetValue(source.StepId, out referencedOutputKeys);

            if (string.IsNullOrWhiteSpace(source.StepId)
                || !SequenceStepIdRegex.IsMatch(source.StepId)
                || referencedOutputKeys is null)
                AddError(diagnostics, path + ".step_id", "step_output_ref must reference an allowed completed step.");
            else if (IsValidJsonPointer(source.Pointer)
                && !referencedOutputKeys.Contains(GetFirstJsonPointerToken(source.Pointer!)))
                AddError(diagnostics, path + ".pointer", "step_output_ref must reference a key in that step's declared output_projection.");
            if (source.Value is not null)
                AddError(diagnostics, path, "step_output_ref must not contain literal value.");
            return;
        }

        if (string.Equals(source.Kind, "literal", StringComparison.Ordinal))
        {
            if (source.Value is null)
                AddError(diagnostics, path + ".value", "literal source requires an explicit value property.");
            if (source.Pointer is not null || source.StepId is not null)
                AddError(diagnostics, path, "literal source must not contain pointer or step_id.");
            return;
        }

        AddError(diagnostics, path + ".kind", "Mapping source kind must be input_ref, step_output_ref or literal.");
    }

    private static string GetFirstJsonPointerToken(string pointer)
    {
        if (pointer.Length == 0 || pointer[0] != '/')
            return string.Empty;
        var nextSeparator = pointer.IndexOf('/', 1);
        var token = nextSeparator < 0 ? pointer[1..] : pointer[1..nextSeparator];
        return token.Replace("~1", "/", StringComparison.Ordinal).Replace("~0", "~", StringComparison.Ordinal);
    }

    private static bool IsValidJsonPointer(string? pointer)
    {
        if (pointer is null)
            return false;
        if (pointer.Length == 0)
            return true;
        if (pointer[0] != '/')
            return false;
        for (var index = 0; index < pointer.Length; index++)
        {
            if (pointer[index] != '~')
                continue;
            if (index + 1 >= pointer.Length || (pointer[index + 1] != '0' && pointer[index + 1] != '1'))
                return false;
            index++;
        }
        return true;
    }

    private static List<OperationConditionDefinition> ParseConditions(
        IReadOnlyList<OperationCondition>? conditions,
        List<OperationDiagnostic> diagnostics)
    {
        var result = new List<OperationConditionDefinition>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var index = 0;
        foreach (var condition in conditions ?? [])
        {
            var path = $"$.preconditions[{index}]";
            if (string.IsNullOrEmpty(condition.PreconditionId) || !OperationIdRegex.IsMatch(condition.PreconditionId))
            {
                AddError(diagnostics, path + ".precondition_id", $"precondition_id must match {OperationIdPattern}.");
            }
            else if (!seen.Add(condition.PreconditionId))
            {
                AddError(diagnostics, path + ".precondition_id", $"Duplicate precondition_id '{condition.PreconditionId}'.");
            }

            var expression = ParseExpression(condition.Expression, path + ".expression");
            result.Add(new OperationConditionDefinition(condition.PreconditionId, expression, condition.Message));
            index++;
        }

        return result;
    }

    private static List<OperationInvariantDefinition> ParseInvariants(
        IReadOnlyList<OperationInvariant>? invariants,
        List<OperationDiagnostic> diagnostics)
    {
        var result = new List<OperationInvariantDefinition>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var index = 0;
        foreach (var invariant in invariants ?? [])
        {
            var path = $"$.invariants[{index}]";
            if (string.IsNullOrEmpty(invariant.InvariantId) || !OperationIdRegex.IsMatch(invariant.InvariantId))
            {
                AddError(diagnostics, path + ".invariant_id", $"invariant_id must match {OperationIdPattern}.");
            }
            else if (!seen.Add(invariant.InvariantId))
            {
                AddError(diagnostics, path + ".invariant_id", $"Duplicate invariant_id '{invariant.InvariantId}'.");
            }

            var expression = ParseExpression(invariant.Expression, path + ".expression");
            result.Add(new OperationInvariantDefinition(invariant.InvariantId, expression, invariant.Message));
            index++;
        }

        return result;
    }

    private static List<OperationRuleDefinition> ParseRules(
        IReadOnlyList<OperationRuleReference>? rules,
        List<OperationDiagnostic> diagnostics)
    {
        var result = new List<OperationRuleDefinition>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var index = 0;
        foreach (var rule in rules ?? [])
        {
            var path = $"$.rules[{index}]";
            if (string.IsNullOrEmpty(rule.RuleId) || !OperationIdRegex.IsMatch(rule.RuleId))
            {
                AddError(diagnostics, path + ".rule_id", $"rule_id must match {OperationIdPattern}.");
            }

            if (rule.Version < 1)
            {
                AddError(diagnostics, path + ".version", "rule version must be >= 1.");
            }

            if (!OperationContractConstants.RulePhases.Contains(rule.Phase))
            {
                AddError(diagnostics, path + ".phase", $"Rule phase '{rule.Phase}' is not supported.");
            }

            var key = $"{rule.RuleId}@{rule.Version}#{rule.Phase}";
            if (!seen.Add(key))
            {
                AddError(diagnostics, path, $"Duplicate rule reference '{key}'.");
            }

            var expression = ParseExpression(rule.Expression, path + ".expression");
            result.Add(new OperationRuleDefinition(rule.RuleId, rule.Version, rule.Phase, expression));
            index++;
        }

        return result;
    }

    private static List<OperationStateTransition> ValidateStateTransitions(
        IReadOnlyList<OperationStateTransition>? transitions,
        List<OperationDiagnostic> diagnostics)
    {
        var result = new List<OperationStateTransition>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var index = 0;
        foreach (var transition in transitions ?? [])
        {
            var path = $"$.state_transitions[{index}]";
            if (!FieldIdRegex.IsMatch(transition.FieldId ?? string.Empty))
            {
                AddError(diagnostics, path + ".field_id", $"field_id must match {FieldIdPattern}.");
            }

            if (string.IsNullOrWhiteSpace(transition.From))
            {
                AddError(diagnostics, path + ".from", "state transition 'from' is required.");
            }

            if (string.IsNullOrWhiteSpace(transition.To))
            {
                AddError(diagnostics, path + ".to", "state transition 'to' is required.");
            }

            var key = $"{transition.FieldId}:{transition.From}->{transition.To}";
            if (!seen.Add(key))
            {
                AddError(diagnostics, path, $"Duplicate state transition '{key}'.");
            }

            result.Add(transition);
            index++;
        }

        return result;
    }

    private static List<OperationEffectDefinition> ParseEffects(
        IReadOnlyList<OperationEffect>? effects,
        List<OperationDiagnostic> diagnostics)
    {
        var result = new List<OperationEffectDefinition>();
        var index = 0;
        foreach (var effect in effects ?? [])
        {
            var path = $"$.effects[{index}]";
            if (!string.Equals(effect.Type, OperationContractConstants.EffectTypeSetField, StringComparison.Ordinal))
            {
                AddError(diagnostics, path + ".type", $"Effect type '{effect.Type}' is not supported.");
            }

            if (string.IsNullOrEmpty(effect.FieldId) || !FieldIdRegex.IsMatch(effect.FieldId))
            {
                AddError(diagnostics, path + ".field_id", $"field_id must match {FieldIdPattern}.");
            }

            var value = ParseExpression(effect.Value, path + ".value");
            result.Add(new OperationEffectDefinition(effect.Type, effect.FieldId, value));
            index++;
        }

        return result;
    }

    private static OperationAuthorizationActionDefinition? ParseAuthorizationAction(
        OperationAuthorizationAction? authorization,
        string path,
        List<OperationDiagnostic> diagnostics)
    {
        if (authorization is null)
        {
            return null;
        }

        if (string.IsNullOrWhiteSpace(authorization.Action) || authorization.Action.Length > 150)
        {
            AddError(diagnostics, path + ".action", "action must contain 1 to 150 non-whitespace characters.");
        }

        return new OperationAuthorizationActionDefinition(authorization.Action);
    }

    private static OperationChildAuthorizationDefinition? ParseChildAuthorization(
        OperationChildAuthorization? authorization,
        List<OperationDiagnostic> diagnostics)
    {
        if (authorization is null)
        {
            return null;
        }

        ValidateAuthorizationAction(authorization.CreateAction, "$.child_authorization.create_action", diagnostics);
        ValidateAuthorizationAction(authorization.UpdateAction, "$.child_authorization.update_action", diagnostics);
        ValidateAuthorizationAction(authorization.DeleteAction, "$.child_authorization.delete_action", diagnostics);

        return new OperationChildAuthorizationDefinition(
            authorization.CreateAction,
            authorization.UpdateAction,
            authorization.DeleteAction);
    }

    private static void ValidateAuthorizationAction(
        string action,
        string path,
        List<OperationDiagnostic> diagnostics)
    {
        if (string.IsNullOrWhiteSpace(action) || action.Length > 150)
        {
            AddError(diagnostics, path, "action must contain 1 to 150 non-whitespace characters.");
        }
    }

    private static void ValidateAggregateInputSchema(
        JsonElement? inputSchema,
        IReadOnlyList<OperationAggregateMutationDefinition> mutations,
        List<OperationDiagnostic> diagnostics)
    {
        if (mutations.Count == 0)
        {
            return;
        }

        if (inputSchema is not { } schema
            || schema.ValueKind != JsonValueKind.Object
            || !schema.TryGetProperty("properties", out var inputProperties)
            || inputProperties.ValueKind != JsonValueKind.Object)
        {
            AddError(diagnostics, "$.input_schema.properties", "Aggregate mutations require an object input_schema with properties.");
            return;
        }

        foreach (var mutation in mutations)
        {
            var fieldPath = "$.input_schema.properties." + mutation.InputField;
            if (!inputProperties.TryGetProperty(mutation.InputField, out var collectionSchema)
                || collectionSchema.ValueKind != JsonValueKind.Object)
            {
                AddError(diagnostics, fieldPath, $"Aggregate input field '{mutation.InputField}' must be declared in input_schema.properties.");
                continue;
            }

            var isReplaceCollection = string.Equals(mutation.Operation, "replace", StringComparison.Ordinal);
            if (!isReplaceCollection && !HasRequiredInputField(schema, mutation.InputField))
            {
                AddError(diagnostics, "$.input_schema.required", $"Aggregate input field '{mutation.InputField}' must be required.");
            }

            if (!HasSchemaType(collectionSchema, "array")
                || !collectionSchema.TryGetProperty("items", out var itemSchema)
                || itemSchema.ValueKind != JsonValueKind.Object
                || !HasSchemaType(itemSchema, "object"))
            {
                AddError(diagnostics, fieldPath, $"Aggregate input field '{mutation.InputField}' must be an array of objects.");
                continue;
            }

            if (isReplaceCollection)
            {
                if (mutation.ItemOperationField is not null)
                    ValidateAggregateItemOperationField(itemSchema, mutation.ItemOperationField, mutation.InputField, diagnostics);
            }
            if (mutation.IdField is not null)
            {
                ValidateAggregateItemField(itemSchema, mutation.IdField, "string", mutation.InputField, diagnostics, required: !isReplaceCollection);
            }
            if (mutation.ExpectedVersionField is not null)
            {
                ValidateAggregateItemField(itemSchema, mutation.ExpectedVersionField, "integer", mutation.InputField, diagnostics, required: !isReplaceCollection);
            }
            if (isReplaceCollection)
            {
                var itemRequired = itemSchema.TryGetProperty("required", out var itemRequiredFields)
                    && itemRequiredFields.ValueKind == JsonValueKind.Array
                    ? itemRequiredFields.EnumerateArray()
                        .Where(value => value.ValueKind == JsonValueKind.String)
                        .Select(value => value.GetString()!)
                        .ToHashSet(StringComparer.Ordinal)
                    : new HashSet<string>(StringComparer.Ordinal);
                if (mutation.IdField is not null && itemRequired.Contains(mutation.IdField))
                    AddError(diagnostics, "$.input_schema.properties." + mutation.InputField + ".items.required", "replace id_field must be optional because create items do not carry an existing child identity.");
                if (mutation.ExpectedVersionField is not null && itemRequired.Contains(mutation.ExpectedVersionField))
                    AddError(diagnostics, "$.input_schema.properties." + mutation.InputField + ".items.required", "replace expected_version_field must be optional because create items do not carry an existing child version.");
            }

            if (mutation.IdField is not null
                && mutation.ExpectedVersionField is not null
                && string.Equals(mutation.IdField, mutation.ExpectedVersionField, StringComparison.Ordinal))
            {
                AddError(diagnostics, fieldPath, "id_field and expected_version_field must be different fields.");
            }
            if (isReplaceCollection
                && (string.Equals(mutation.ItemOperationField, mutation.IdField, StringComparison.Ordinal)
                    || string.Equals(mutation.ItemOperationField, mutation.ExpectedVersionField, StringComparison.Ordinal)))
            {
                AddError(diagnostics, fieldPath, "item_operation_field, id_field and expected_version_field must be distinct fields.");
            }

            if (mutation.ParentBinding is { } binding)
            {
                var parentPath = "$.input_schema.properties." + binding.InputField;
                if (!inputProperties.TryGetProperty(binding.InputField, out var parentSchema)
                    || parentSchema.ValueKind != JsonValueKind.Object
                    || !HasSchemaType(parentSchema, "string")
                    || !HasRequiredInputField(inputSchema, binding.InputField))
                {
                    AddError(diagnostics, parentPath, "Aggregate parent_binding.input_field must reference a required string property in input_schema.");
                }
            }
        }
    }

    private static void ValidateAggregateItemOperationField(
        JsonElement itemSchema,
        string fieldId,
        string inputField,
        List<OperationDiagnostic> diagnostics)
    {
        var path = "$.input_schema.properties." + inputField + ".items.properties." + fieldId;
        if (!itemSchema.TryGetProperty("properties", out var properties)
            || properties.ValueKind != JsonValueKind.Object
            || !properties.TryGetProperty(fieldId, out var fieldSchema)
            || fieldSchema.ValueKind != JsonValueKind.Object
            || !HasSchemaType(fieldSchema, "string")
            || !fieldSchema.TryGetProperty("enum", out var enumValues)
            || enumValues.ValueKind != JsonValueKind.Array)
        {
            AddError(diagnostics, path, "The replace item operation field must be a required string enum containing create and update.");
            return;
        }

        var values = enumValues.EnumerateArray()
            .Where(value => value.ValueKind == JsonValueKind.String)
            .Select(value => value.GetString())
            .ToArray();
        if (values.Length != 2
            || !values.Contains("create", StringComparer.Ordinal)
            || !values.Contains("update", StringComparer.Ordinal))
        {
            AddError(diagnostics, path, "The replace item operation enum must contain exactly create and update.");
        }

        if (!itemSchema.TryGetProperty("required", out var required)
            || required.ValueKind != JsonValueKind.Array
            || !required.EnumerateArray().Any(item =>
                item.ValueKind == JsonValueKind.String
                && string.Equals(item.GetString(), fieldId, StringComparison.Ordinal)))
        {
            AddError(diagnostics, "$.input_schema.properties." + inputField + ".items.required", "The replace item operation field must be required.");
        }
    }

    private static bool HasSchemaType(JsonElement schema, string expectedType) =>
        schema.TryGetProperty("type", out var type)
        && type.ValueKind == JsonValueKind.String
        && string.Equals(type.GetString(), expectedType, StringComparison.Ordinal);

    private static bool HasRequiredInputField(JsonElement inputSchema, string fieldId) =>
        inputSchema.TryGetProperty("required", out var required)
        && required.ValueKind == JsonValueKind.Array
        && required.EnumerateArray().Any(item =>
            item.ValueKind == JsonValueKind.String
            && string.Equals(item.GetString(), fieldId, StringComparison.Ordinal));

    private static void ValidateAggregateItemField(
        JsonElement itemSchema,
        string fieldId,
        string expectedType,
        string inputField,
        List<OperationDiagnostic> diagnostics,
        bool required = true)
    {
        var path = "$.input_schema.properties." + inputField + ".items.properties." + fieldId;
        if (!itemSchema.TryGetProperty("properties", out var properties)
            || properties.ValueKind != JsonValueKind.Object
            || !properties.TryGetProperty(fieldId, out var fieldSchema)
            || fieldSchema.ValueKind != JsonValueKind.Object
            || !HasSchemaType(fieldSchema, expectedType))
        {
            AddError(diagnostics, path, $"Aggregate item field '{fieldId}' must be declared as type '{expectedType}'.");
            return;
        }

        if (required
            && (!itemSchema.TryGetProperty("required", out var requiredFields)
                || requiredFields.ValueKind != JsonValueKind.Array
                || !requiredFields.EnumerateArray().Any(item =>
                    item.ValueKind == JsonValueKind.String
                    && string.Equals(item.GetString(), fieldId, StringComparison.Ordinal))))
        {
            AddError(diagnostics, "$.input_schema.properties." + inputField + ".items.required", $"Aggregate item field '{fieldId}' must be required.");
        }
        if (string.Equals(expectedType, "string", StringComparison.Ordinal)
            && (!fieldSchema.TryGetProperty("minLength", out var minLength)
                || !minLength.TryGetInt32(out var minimumLength)
                || minimumLength < 1))
        {
            AddError(diagnostics, path, $"Aggregate item identifier '{fieldId}' must reject empty strings (minLength >= 1).");
        }
        if (string.Equals(expectedType, "integer", StringComparison.Ordinal)
            && (!fieldSchema.TryGetProperty("minimum", out var minimum)
                || !minimum.TryGetInt32(out var minimumValue)
                || minimumValue < 1))
        {
            AddError(diagnostics, path, $"Aggregate item version '{fieldId}' must be a positive integer (minimum >= 1).");
        }
    }

    private static List<OperationAggregateMutationDefinition> ParseAggregateMutations(
        IReadOnlyList<OperationAggregateMutation>? mutations,
        string operationKind,
        List<OperationDiagnostic> diagnostics)
    {
        var result = new List<OperationAggregateMutationDefinition>();
        var seenRelationships = new HashSet<string>(StringComparer.Ordinal);
        var index = 0;
        foreach (var mutation in mutations ?? [])
        {
            var path = $"$.aggregate_mutations[{index}]";
            if (string.IsNullOrEmpty(mutation.RelationshipId) || !RelationshipIdRegex.IsMatch(mutation.RelationshipId))
            {
                AddError(diagnostics, path + ".relationship_id", $"relationship_id must match {RelationshipIdPattern}.");
            }
            else if (!seenRelationships.Add(mutation.RelationshipId))
            {
                AddError(diagnostics, path + ".relationship_id", $"Duplicate aggregate relationship_id '{mutation.RelationshipId}'.");
            }

            if (string.IsNullOrEmpty(mutation.InputField) || !FieldIdRegex.IsMatch(mutation.InputField))
                AddError(diagnostics, path + ".input_field", $"input_field must match {FieldIdPattern}.");

            if (!IsOneOf(mutation.Operation, "create", "update", "delete", "replace"))
                AddError(diagnostics, path + ".operation", "operation must be create, update, delete or replace.");
            var isReplaceCollection = string.Equals(mutation.Operation, "replace", StringComparison.Ordinal);
            if (isReplaceCollection
                && !string.Equals(operationKind, OperationContractConstants.OperationKindReplaceChildCollection, StringComparison.Ordinal))
            {
                AddError(diagnostics, path + ".operation", "replace mutations are only valid for replace_child_collection operations.");
            }
            if (string.Equals(operationKind, OperationContractConstants.OperationKindReplaceChildCollection, StringComparison.Ordinal)
                && !isReplaceCollection)
            {
                AddError(diagnostics, path + ".operation", "replace_child_collection requires operation = replace.");
            }
            if (string.Equals(operationKind, OperationContractConstants.OperationKindChildUpdate, StringComparison.Ordinal)
                && !string.Equals(mutation.Operation, "update", StringComparison.Ordinal))
            {
                AddError(diagnostics, path + ".operation", "child_update only permits update mutations.");
            }
            if (string.Equals(operationKind, OperationContractConstants.OperationKindChildDelete, StringComparison.Ordinal)
                && !string.Equals(mutation.Operation, "delete", StringComparison.Ordinal))
            {
                AddError(diagnostics, path + ".operation", "child_delete only permits delete mutations.");
            }

            if (mutation.IdField is { } idField && !FieldIdRegex.IsMatch(idField))
                AddError(diagnostics, path + ".id_field", $"id_field must match {FieldIdPattern}.");

            if (mutation.ExpectedVersionField is { } versionField && !FieldIdRegex.IsMatch(versionField))
                AddError(diagnostics, path + ".expected_version_field", $"expected_version_field must match {FieldIdPattern}.");
            if (isReplaceCollection)
            {
                if (string.IsNullOrWhiteSpace(mutation.ItemOperationField)
                    || !FieldIdRegex.IsMatch(mutation.ItemOperationField))
                    AddError(diagnostics, path + ".item_operation_field", "replace mutations require a valid item_operation_field.");
                if (string.IsNullOrWhiteSpace(mutation.IdField))
                    AddError(diagnostics, path + ".id_field", "replace mutations require id_field for update items.");
                if (string.IsNullOrWhiteSpace(mutation.ExpectedVersionField))
                    AddError(diagnostics, path + ".expected_version_field", "replace mutations require expected_version_field for update items.");
                if (mutation.DeleteMode is not null)
                    AddError(diagnostics, path + ".delete_mode", "replace mutations must use the published relationship delete policy and must not declare delete_mode.");
            }
            else if (mutation.ItemOperationField is not null)
            {
                AddError(diagnostics, path + ".item_operation_field", "item_operation_field is only valid for replace mutations.");
            }

            var requiresExistingChildIdentity = string.Equals(mutation.Operation, "update", StringComparison.Ordinal)
                || string.Equals(mutation.Operation, "delete", StringComparison.Ordinal);
            if (requiresExistingChildIdentity && string.IsNullOrWhiteSpace(mutation.IdField))
            {
                AddError(diagnostics, path + ".id_field", "update and delete mutations require id_field.");
            }
            if (requiresExistingChildIdentity && string.IsNullOrWhiteSpace(mutation.ExpectedVersionField))
            {
                AddError(diagnostics, path + ".expected_version_field", "update and delete mutations require expected_version_field.");
            }
            if (string.Equals(mutation.Operation, "create", StringComparison.Ordinal)
                && (mutation.IdField is not null || mutation.ExpectedVersionField is not null))
            {
                AddError(diagnostics, path, "create mutations must not declare id_field or expected_version_field.");
            }

            if (mutation.DeleteMode is { } deleteMode
                && !IsOneOf(deleteMode, "soft_delete", "restrict", "cascade"))
                AddError(diagnostics, path + ".delete_mode", "delete_mode must be soft_delete, restrict or cascade.");

            if (mutation.DeleteMode is not null && !string.Equals(mutation.Operation, "delete", StringComparison.Ordinal))
                AddError(diagnostics, path + ".delete_mode", "delete_mode is only valid for delete mutations.");

            var parentBinding = mutation.ParentBinding is null
                ? null
                : ParseParentBinding(mutation.ParentBinding, diagnostics, path + ".parent_binding");
            if (parentBinding is not null
                && !string.Equals(parentBinding.RelationshipId, mutation.RelationshipId, StringComparison.Ordinal))
            {
                AddError(diagnostics, path + ".parent_binding.relationship_id", "parent_binding.relationship_id must match the aggregate mutation relationship_id.");
            }
            result.Add(new OperationAggregateMutationDefinition(
                mutation.RelationshipId,
                mutation.InputField,
                mutation.Operation,
                mutation.IdField,
                mutation.ExpectedVersionField,
                parentBinding,
                mutation.DeleteMode,
                mutation.ItemOperationField));
            index++;
        }

        return result;
    }

    private static List<OperationChildCollectionDefinition> ParseChildCollections(
        IReadOnlyList<OperationChildCollection>? collections,
        List<OperationDiagnostic> diagnostics)
    {
        var result = new List<OperationChildCollectionDefinition>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var index = 0;
        foreach (var collection in collections ?? [])
        {
            var path = $"$.child_collections[{index}]";
            if (string.IsNullOrEmpty(collection.RelationshipId) || !RelationshipIdRegex.IsMatch(collection.RelationshipId))
            {
                AddError(diagnostics, path + ".relationship_id", $"relationship_id must match {RelationshipIdPattern}.");
            }
            else if (!seen.Add(collection.RelationshipId))
            {
                AddError(diagnostics, path + ".relationship_id", $"Duplicate relationship_id '{collection.RelationshipId}'.");
            }

            if (string.IsNullOrEmpty(collection.InputField) || !FieldIdRegex.IsMatch(collection.InputField))
            {
                AddError(diagnostics, path + ".input_field", $"input_field must match {FieldIdPattern}.");
            }

            result.Add(new OperationChildCollectionDefinition(collection.RelationshipId, collection.InputField));
            index++;
        }

        return result;
    }

    private static OperationParentBindingDefinition? ParseParentBinding(
        OperationParentBinding? binding,
        List<OperationDiagnostic> diagnostics,
        string path = "$.parent_binding")
    {
        if (binding is null)
        {
            return null;
        }

        if (string.IsNullOrEmpty(binding.RelationshipId) || !RelationshipIdRegex.IsMatch(binding.RelationshipId))
        {
            AddError(diagnostics, path + ".relationship_id", $"relationship_id must match {RelationshipIdPattern}.");
        }

        if (string.IsNullOrEmpty(binding.InputField) || !FieldIdRegex.IsMatch(binding.InputField))
        {
            AddError(diagnostics, path + ".input_field", $"input_field must match {FieldIdPattern}.");
        }

        return new OperationParentBindingDefinition(binding.RelationshipId, binding.InputField);
    }

    private static List<OperationDomainEventDefinition> ValidateDomainEvents(
        IReadOnlyList<OperationDomainEventDefinition>? domainEvents,
        List<OperationDiagnostic> diagnostics)
    {
        var result = new List<OperationDomainEventDefinition>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var index = 0;
        foreach (var domainEvent in domainEvents ?? [])
        {
            var path = $"$.domain_events[{index}]";
            if (string.IsNullOrEmpty(domainEvent.EventType) || !EventTypeRegex.IsMatch(domainEvent.EventType))
            {
                AddError(diagnostics, path + ".event_type", $"event_type must match {EventTypePattern}.");
            }
            else if (!seen.Add(domainEvent.EventType))
            {
                AddError(diagnostics, path + ".event_type", $"Duplicate domain event type '{domainEvent.EventType}'.");
            }

            if (domainEvent.PayloadSchema is { } schema && schema.ValueKind != JsonValueKind.Object)
            {
                AddError(diagnostics, path + ".payload_schema", "payload_schema must be a JSON Schema object.");
            }

            result.Add(domainEvent);
            index++;
        }

        return result;
    }

    private static RuleExpression ParseExpression(JsonElement? element, string path)
    {
        if (element is not { } expression)
        {
            throw OperationException.RuleInvalid($"Expression is required at {path}.", path);
        }

        try
        {
            return RuleExpressionParser.Parse(expression);
        }
        catch (OperationException exception) when (exception.Code == OperationErrorCodes.RuleInvalid)
        {
            var message = $"{path}: {exception.Message}";
            throw OperationException.WithDiagnostics(
                OperationErrorCodes.RuleInvalid,
                message,
                [new OperationDiagnostic(OperationErrorCodes.RuleInvalid, OperationDiagnosticSeverity.Error, path, message)],
                innerException: exception);
        }
    }

    private static bool IsOneOf(string? value, params string[] allowed) =>
        value is not null && allowed.Contains(value, StringComparer.Ordinal);

    private static void AddError(List<OperationDiagnostic> diagnostics, string path, string message) =>
        diagnostics.Add(new OperationDiagnostic(OperationErrorCodes.DefinitionInvalid, OperationDiagnosticSeverity.Error, path, message));

    private static OperationException Invalid(string message, string path) =>
        OperationException.WithDiagnostics(
            OperationErrorCodes.DefinitionInvalid,
            message,
            [new OperationDiagnostic(OperationErrorCodes.DefinitionInvalid, OperationDiagnosticSeverity.Error, path, message)]);
}
