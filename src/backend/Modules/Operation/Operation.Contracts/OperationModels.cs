using System.Text.Json;
using System.Text.Json.Serialization;

namespace LowCodePlatform.Operation.Contracts;

/// <summary>Target aggregate/entity addressed by an operation and how the record is located.</summary>
public sealed record OperationTarget
{
    [JsonPropertyName("entity_id")]
    public string EntityId { get; init; } = string.Empty;

    [JsonPropertyName("id_field")]
    public string? IdField { get; init; }
}

/// <summary>Declarative authorization requirement; the final decision is always made server-side by A-3.</summary>
public sealed record OperationAuthorizationPolicy
{
    [JsonPropertyName("action")]
    public string Action { get; init; } = string.Empty;

    [JsonPropertyName("roles")]
    public IReadOnlyList<string>? Roles { get; init; }
}

/// <summary>A named boolean precondition expression.</summary>
public sealed record OperationCondition
{
    [JsonPropertyName("precondition_id")]
    public string PreconditionId { get; init; } = string.Empty;

    [JsonPropertyName("expression")]
    public JsonElement? Expression { get; init; }

    [JsonPropertyName("message")]
    public string? Message { get; init; }
}

/// <summary>A named business invariant expression.</summary>
public sealed record OperationInvariant
{
    [JsonPropertyName("invariant_id")]
    public string InvariantId { get; init; } = string.Empty;

    [JsonPropertyName("expression")]
    public JsonElement? Expression { get; init; }

    [JsonPropertyName("message")]
    public string? Message { get; init; }
}

/// <summary>Reference to a published rule version and its evaluation phase.</summary>
public sealed record OperationRuleReference
{
    [JsonPropertyName("rule_id")]
    public string RuleId { get; init; } = string.Empty;

    [JsonPropertyName("version")]
    public int Version { get; init; }

    [JsonPropertyName("phase")]
    public string Phase { get; init; } = string.Empty;

    [JsonPropertyName("expression")]
    public JsonElement? Expression { get; init; }
}

/// <summary>Allowed value transition of a state field.</summary>
public sealed record OperationStateTransition
{
    [JsonPropertyName("field_id")]
    public string FieldId { get; init; } = string.Empty;

    [JsonPropertyName("from")]
    public string From { get; init; } = string.Empty;

    [JsonPropertyName("to")]
    public string To { get; init; } = string.Empty;
}

public sealed record OperationTransactionPolicy
{
    [JsonPropertyName("mode")]
    public string Mode { get; init; } = OperationContractConstants.TransactionModeSingleTransaction;
}

public sealed record OperationConcurrencyPolicy
{
    [JsonPropertyName("mode")]
    public string Mode { get; init; } = OperationContractConstants.ConcurrencyModeNone;

    [JsonPropertyName("field_id")]
    public string? FieldId { get; init; }
}

public sealed record OperationIdempotencyPolicy
{
    [JsonPropertyName("required")]
    public bool Required { get; init; }

    [JsonPropertyName("key_field")]
    public string? KeyField { get; init; }

    [JsonPropertyName("retention_seconds")]
    public int? RetentionSeconds { get; init; }

    /// <summary>Idempotency key scope; only <c>principal</c> is supported (operation-contract/1.0.0 amendment A).</summary>
    [JsonPropertyName("scope")]
    public string Scope { get; init; } = OperationContractConstants.IdempotencyScopePrincipal;
}

/// <summary>Declared domain effect. Only controlled effect types are allowed; no external side effect
/// may be executed before the database transaction commits.</summary>
public sealed record OperationEffect
{
    [JsonPropertyName("type")]
    public string Type { get; init; } = OperationContractConstants.EffectTypeSetField;

    [JsonPropertyName("field_id")]
    public string FieldId { get; init; } = string.Empty;

    [JsonPropertyName("value")]
    public JsonElement? Value { get; init; }
}

/// <summary>Explicit A3 action for a parent or child resource (REM-OP-002).</summary>
public sealed record OperationAuthorizationAction
{
    [JsonPropertyName("action")]
    public string Action { get; init; } = string.Empty;
}

/// <summary>Explicit A3 actions for each child mutation class (REM-OP-002).</summary>
public sealed record OperationChildAuthorization
{
    [JsonPropertyName("create_action")]
    public string CreateAction { get; init; } = string.Empty;

    [JsonPropertyName("update_action")]
    public string UpdateAction { get; init; } = string.Empty;

    [JsonPropertyName("delete_action")]
    public string DeleteAction { get; init; } = string.Empty;
}

/// <summary>Frozen aggregate child mutation declaration (REM-OP-002).</summary>
public sealed record OperationAggregateMutation
{
    [JsonPropertyName("relationship_id")]
    public string RelationshipId { get; init; } = string.Empty;

    [JsonPropertyName("input_field")]
    public string InputField { get; init; } = string.Empty;

    [JsonPropertyName("operation")]
    public string Operation { get; init; } = string.Empty;

    [JsonPropertyName("id_field")]
    public string? IdField { get; init; }

    [JsonPropertyName("expected_version_field")]
    public string? ExpectedVersionField { get; init; }

    [JsonPropertyName("parent_binding")]
    public OperationParentBinding? ParentBinding { get; init; }

    [JsonPropertyName("delete_mode")]
    public string? DeleteMode { get; init; }

    [JsonPropertyName("item_operation_field")]
    public string? ItemOperationField { get; init; }
}

/// <summary>Create-time child collection declaration bound to a relationship definition.</summary>
public sealed record OperationChildCollection
{
    [JsonPropertyName("relationship_id")]
    public string RelationshipId { get; init; } = string.Empty;

    [JsonPropertyName("input_field")]
    public string InputField { get; init; } = string.Empty;
}

/// <summary>Create-time binding of a child record to an existing parent record identified by an input field.</summary>
public sealed record OperationParentBinding
{
    [JsonPropertyName("relationship_id")]
    public string RelationshipId { get; init; } = string.Empty;

    [JsonPropertyName("input_field")]
    public string InputField { get; init; } = string.Empty;
}

public sealed record OperationDomainEventDefinition
{
    [JsonPropertyName("event_type")]
    public string EventType { get; init; } = string.Empty;

    [JsonPropertyName("payload_schema")]
    public JsonElement? PayloadSchema { get; init; }
}

public sealed record OperationAuditPolicy
{
    [JsonPropertyName("strong")]
    public bool Strong { get; init; } = true;

    [JsonPropertyName("sensitive_fields")]
    public IReadOnlyList<string> SensitiveFields { get; init; } = [];
}

/// <summary>
/// Failure semantics. <see cref="RetryOnUnknown"/> is always false: an outcome-unknown execution
/// must never be blindly retried.
/// </summary>
public sealed record OperationFailurePolicy
{
    [JsonPropertyName("business_rejection")]
    public string BusinessRejection { get; init; } = OperationContractConstants.ExecutionStatusRejected;

    [JsonPropertyName("technical_failure")]
    public string TechnicalFailure { get; init; } = OperationContractConstants.ExecutionStatusFailed;

    [JsonPropertyName("outcome_unknown")]
    public string OutcomeUnknown { get; init; } = OperationContractConstants.ExecutionStatusOutcomeUnknown;

    [JsonPropertyName("retry_on_unknown")]
    public bool RetryOnUnknown { get; init; }
}

public sealed record OperationWorkflowBinding
{
    [JsonPropertyName("workflow_id")]
    public string WorkflowId { get; init; } = string.Empty;

    [JsonPropertyName("workflow_version")]
    public int? WorkflowVersion { get; init; }

    [JsonPropertyName("action")]
    public string? Action { get; init; }
}

public sealed record OperationSequenceValueSource
{
    [JsonPropertyName("kind")]
    public string Kind { get; init; } = string.Empty;

    [JsonPropertyName("pointer")]
    public string? Pointer { get; init; }

    [JsonPropertyName("step_id")]
    public string? StepId { get; init; }

    [JsonPropertyName("value")]
    public JsonElement? Value { get; init; }
}

public sealed record OperationSequenceInputMapping
{
    [JsonPropertyName("target_pointer")]
    public string TargetPointer { get; init; } = string.Empty;

    [JsonPropertyName("source")]
    public OperationSequenceValueSource Source { get; init; } = new();
}

public sealed record OperationSequenceTargetMapping
{
    [JsonPropertyName("entity_id")]
    public string EntityId { get; init; } = string.Empty;

    [JsonPropertyName("record_id")]
    public OperationSequenceValueSource RecordId { get; init; } = new();
}

public sealed record OperationSequenceOutputProjection
{
    [JsonPropertyName("output_key")]
    public string OutputKey { get; init; } = string.Empty;

    [JsonPropertyName("source_pointer")]
    public string SourcePointer { get; init; } = string.Empty;
}

public sealed record OperationSequenceCompensation
{
    [JsonPropertyName("operation_id")]
    public string OperationId { get; init; } = string.Empty;

    [JsonPropertyName("version")]
    public int Version { get; init; }

    [JsonPropertyName("input_mapping")]
    public IReadOnlyList<OperationSequenceInputMapping> InputMapping { get; init; } = [];

    [JsonPropertyName("target_mapping")]
    public OperationSequenceTargetMapping? TargetMapping { get; init; }

    [JsonPropertyName("expected_version_mapping")]
    public OperationSequenceValueSource? ExpectedVersionMapping { get; init; }
}

public sealed record OperationBusinessActionStep
{
    [JsonPropertyName("step_id")]
    public string StepId { get; init; } = string.Empty;

    [JsonPropertyName("operation_id")]
    public string OperationId { get; init; } = string.Empty;

    [JsonPropertyName("version")]
    public int Version { get; init; }

    [JsonPropertyName("input_mapping")]
    public IReadOnlyList<OperationSequenceInputMapping> InputMapping { get; init; } = [];

    [JsonPropertyName("target_mapping")]
    public OperationSequenceTargetMapping? TargetMapping { get; init; }

    [JsonPropertyName("expected_version_mapping")]
    public OperationSequenceValueSource? ExpectedVersionMapping { get; init; }

    [JsonPropertyName("output_projection")]
    public IReadOnlyList<OperationSequenceOutputProjection> OutputProjection { get; init; } = [];

    [JsonPropertyName("compensation")]
    public OperationSequenceCompensation? Compensation { get; init; }
}

public sealed record OperationBusinessActionBinding
{
    [JsonPropertyName("type")]
    public string Type { get; init; } = string.Empty;

    [JsonPropertyName("bep_id")]
    public string? BepId { get; init; }

    [JsonPropertyName("bep_version")]
    public int? BepVersion { get; init; }

    [JsonPropertyName("steps")]
    public IReadOnlyList<OperationBusinessActionStep>? Steps { get; init; }
}

public sealed record OperationBusinessAction
{
    [JsonPropertyName("action_binding")]
    public OperationBusinessActionBinding ActionBinding { get; init; } = new();

    [JsonPropertyName("failure_policy")]
    public string? FailurePolicy { get; init; }
}

public sealed record OperationCompensationPolicy
{
    [JsonPropertyName("mode")]
    public string Mode { get; init; } = OperationContractConstants.CompensationModeNone;

    [JsonPropertyName("compensation_operation_id")]
    public string? CompensationOperationId { get; init; }
}

/// <summary>
/// Language-neutral Operation Definition document (contract operation-contract/1.0.0).
/// Definition documents are immutable once published and are always separated from runtime
/// execution records.
/// </summary>
public sealed record OperationDefinitionDocument
{
    [JsonPropertyName("operation_id")]
    public string OperationId { get; init; } = string.Empty;

    [JsonPropertyName("operation_kind")]
    public string? OperationKind { get; init; }

    [JsonPropertyName("schema_version")]
    public string? SchemaVersion { get; init; }

    [JsonPropertyName("capabilities")]
    public IReadOnlyList<string>? Capabilities { get; init; }

    [JsonPropertyName("business_action")]
    public OperationBusinessAction? BusinessAction { get; init; }

    [JsonPropertyName("workflow_binding")]
    public OperationWorkflowBinding? WorkflowBinding { get; init; }

    [JsonPropertyName("child_collections")]
    public IReadOnlyList<OperationChildCollection>? ChildCollections { get; init; }

    [JsonPropertyName("aggregate_mutations")]
    public IReadOnlyList<OperationAggregateMutation>? AggregateMutations { get; init; }

    [JsonPropertyName("parent_authorization")]
    public OperationAuthorizationAction? ParentAuthorization { get; init; }

    [JsonPropertyName("child_authorization")]
    public OperationChildAuthorization? ChildAuthorization { get; init; }

    [JsonPropertyName("relationship_authorization")]
    public OperationAuthorizationAction? RelationshipAuthorization { get; init; }

    [JsonPropertyName("parent_binding")]
    public OperationParentBinding? ParentBinding { get; init; }

    [JsonPropertyName("version")]
    public int Version { get; init; }

    [JsonPropertyName("name")]
    public string Name { get; init; } = string.Empty;

    [JsonPropertyName("description")]
    public string? Description { get; init; }

    [JsonPropertyName("target")]
    public OperationTarget? Target { get; init; }

    [JsonPropertyName("input_schema")]
    public JsonElement? InputSchema { get; init; }

    [JsonPropertyName("output_schema")]
    public JsonElement? OutputSchema { get; init; }

    [JsonPropertyName("preconditions")]
    public IReadOnlyList<OperationCondition> Preconditions { get; init; } = [];

    [JsonPropertyName("authorization")]
    public OperationAuthorizationPolicy? Authorization { get; init; }

    [JsonPropertyName("invariants")]
    public IReadOnlyList<OperationInvariant> Invariants { get; init; } = [];

    [JsonPropertyName("rules")]
    public IReadOnlyList<OperationRuleReference> Rules { get; init; } = [];

    [JsonPropertyName("state_transitions")]
    public IReadOnlyList<OperationStateTransition> StateTransitions { get; init; } = [];

    [JsonPropertyName("transaction_policy")]
    public OperationTransactionPolicy? TransactionPolicy { get; init; }

    [JsonPropertyName("concurrency_policy")]
    public OperationConcurrencyPolicy? ConcurrencyPolicy { get; init; }

    [JsonPropertyName("idempotency_policy")]
    public OperationIdempotencyPolicy? IdempotencyPolicy { get; init; }

    [JsonPropertyName("effects")]
    public IReadOnlyList<OperationEffect> Effects { get; init; } = [];

    [JsonPropertyName("domain_events")]
    public IReadOnlyList<OperationDomainEventDefinition> DomainEvents { get; init; } = [];

    [JsonPropertyName("audit_policy")]
    public OperationAuditPolicy? AuditPolicy { get; init; }

    [JsonPropertyName("failure_policy")]
    public OperationFailurePolicy? FailurePolicy { get; init; }

    [JsonPropertyName("compensation_policy")]
    public OperationCompensationPolicy? CompensationPolicy { get; init; }
}

/// <summary>
/// Server-built execution context. Client-supplied principal/department/role claims are never
/// trusted; the application layer constructs this from the authenticated server context.
/// </summary>
public sealed record OperationExecutionContext
{
    [JsonPropertyName("principal_id")]
    public Guid PrincipalId { get; init; }

    [JsonPropertyName("active_department_id")]
    public Guid? ActiveDepartmentId { get; init; }

    [JsonPropertyName("correlation_id")]
    public string CorrelationId { get; init; } = string.Empty;

    [JsonPropertyName("source")]
    public string Source { get; init; } = string.Empty;
}

/// <summary>Incoming operation execution request (HTTP/API boundary).</summary>
public sealed record OperationRequest
{
    [JsonPropertyName("operation_id")]
    public string OperationId { get; init; } = string.Empty;

    [JsonPropertyName("operation_version")]
    public int? OperationVersion { get; init; }

    [JsonPropertyName("input")]
    public JsonElement? Input { get; init; }

    [JsonPropertyName("target_record_id")]
    public Guid? TargetRecordId { get; init; }

    [JsonPropertyName("idempotency_key")]
    public string? IdempotencyKey { get; init; }

    [JsonPropertyName("expected_version")]
    public int? ExpectedVersion { get; init; }
}

public sealed record OperationExecutionError
{
    [JsonPropertyName("code")]
    public string Code { get; init; } = string.Empty;

    [JsonPropertyName("message")]
    public string Message { get; init; } = string.Empty;

    [JsonPropertyName("details")]
    public JsonElement? Details { get; init; }
}

/// <summary>An event emitted by an operation execution (mirrors the outbox record).</summary>
public sealed record OperationEmittedEvent
{
    [JsonPropertyName("event_type")]
    public string EventType { get; init; } = string.Empty;

    [JsonPropertyName("payload")]
    public JsonElement? Payload { get; init; }
}

/// <summary>Structured result returned to callers; never exposes server stack traces.</summary>
public sealed record OperationExecutionResult
{
    [JsonPropertyName("execution_id")]
    public Guid ExecutionId { get; init; }

    [JsonPropertyName("status")]
    public string Status { get; init; } = OperationContractConstants.ExecutionStatusFailed;

    [JsonPropertyName("operation_id")]
    public string OperationId { get; init; } = string.Empty;

    [JsonPropertyName("operation_version")]
    public int OperationVersion { get; init; }

    [JsonPropertyName("output")]
    public JsonElement? Output { get; init; }

    [JsonPropertyName("error")]
    public OperationExecutionError? Error { get; init; }

    [JsonPropertyName("idempotency_replayed")]
    public bool IdempotencyReplayed { get; init; }

    [JsonPropertyName("correlation_id")]
    public string CorrelationId { get; init; } = string.Empty;

    [JsonPropertyName("audit_id")]
    public Guid? AuditId { get; init; }

    [JsonPropertyName("events")]
    public IReadOnlyList<OperationEmittedEvent> Events { get; init; } = [];

    [JsonPropertyName("completed_at")]
    public DateTimeOffset? CompletedAt { get; init; }
}

/// <summary>
/// Persistence record for operation.definition_version (joined with operation.definition).
/// Keeps the immutable definition document separate from runtime execution records.
/// </summary>
public sealed record OperationDefinitionRecord
{
    [JsonPropertyName("id")]
    public Guid Id { get; init; }

    [JsonPropertyName("definition_id")]
    public Guid DefinitionId { get; init; }

    [JsonPropertyName("application_id")]
    public Guid ApplicationDbId { get; init; }

    [JsonPropertyName("operation_id")]
    public string OperationId { get; init; } = string.Empty;

    [JsonPropertyName("version")]
    public int Version { get; init; }

    [JsonPropertyName("status")]
    public string Status { get; init; } = OperationContractConstants.LifecycleDraft;

    [JsonPropertyName("schema_version")]
    public string SchemaVersion { get; init; } = OperationContractConstants.SchemaVersion;

    [JsonPropertyName("content_hash")]
    public string ContentHash { get; init; } = string.Empty;

    [JsonPropertyName("document")]
    public OperationDefinitionDocument? Document { get; init; }

    [JsonPropertyName("created_at")]
    public DateTimeOffset CreatedAt { get; init; }

    [JsonPropertyName("created_by")]
    public Guid? CreatedBy { get; init; }

    [JsonPropertyName("validated_at")]
    public DateTimeOffset? ValidatedAt { get; init; }

    [JsonPropertyName("published_at")]
    public DateTimeOffset? PublishedAt { get; init; }
}
