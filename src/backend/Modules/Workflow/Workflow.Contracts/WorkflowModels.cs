using System.Text.Json;
using System.Text.Json.Serialization;

namespace LowCodePlatform.Workflow.Contracts;

public sealed record WorkflowTransition
{
    [JsonPropertyName("to")]
    public string To { get; init; } = string.Empty;

    [JsonPropertyName("when")]
    public JsonElement? When { get; init; }
}

public sealed record WorkflowTaskInputPropertyBinding
{
    [JsonPropertyName("property_name")]
    public string PropertyName { get; init; } = string.Empty;

    [JsonPropertyName("kind")]
    public string Kind { get; init; } = string.Empty;

    [JsonPropertyName("entity_id")]
    public string? EntityId { get; init; }

    [JsonPropertyName("field_id")]
    public string? FieldId { get; init; }

    [JsonPropertyName("entity_definition_version")]
    public int? EntityDefinitionVersion { get; init; }

    [JsonPropertyName("usage")]
    public string? Usage { get; init; }
}

public sealed record WorkflowTaskDefinition
{
    [JsonPropertyName("title")]
    public string Title { get; init; } = string.Empty;

    [JsonPropertyName("description")]
    public string? Description { get; init; }

    [JsonPropertyName("candidate_roles")]
    public IReadOnlyList<string> CandidateRoles { get; init; } = [];

    [JsonPropertyName("candidate_departments")]
    public IReadOnlyList<string> CandidateDepartments { get; init; } = [];

    [JsonPropertyName("due_seconds")]
    public int? DueSeconds { get; init; }

    [JsonPropertyName("priority")]
    public int? Priority { get; init; }

    [JsonPropertyName("input_schema")]
    public JsonElement? InputSchema { get; init; }

    [JsonPropertyName("input_property_bindings")]
    public IReadOnlyList<WorkflowTaskInputPropertyBinding> InputPropertyBindings { get; init; } = [];
}

public sealed record WorkflowWaitDefinition
{
    [JsonPropertyName("duration_seconds")]
    public int? DurationSeconds { get; init; }

    [JsonPropertyName("event_name")]
    public string? EventName { get; init; }

    [JsonPropertyName("timeout_seconds")]
    public int? TimeoutSeconds { get; init; }
}

public sealed record WorkflowStep
{
    [JsonPropertyName("step_id")]
    public string StepId { get; init; } = string.Empty;

    [JsonPropertyName("type")]
    public string Type { get; init; } = string.Empty;

    [JsonPropertyName("name")]
    public string? Name { get; init; }

    [JsonPropertyName("description")]
    public string? Description { get; init; }

    [JsonPropertyName("operation_id")]
    public string? OperationId { get; init; }

    [JsonPropertyName("operation_version")]
    public int? OperationVersion { get; init; }

    /// <summary>Optional compensating operation executed when this operation step fails.</summary>
    [JsonPropertyName("compensation_operation_id")]
    public string? CompensationOperationId { get; init; }

    [JsonPropertyName("input_mapping")]
    public IReadOnlyDictionary<string, JsonElement>? InputMapping { get; init; }

    [JsonPropertyName("task")]
    public WorkflowTaskDefinition? Task { get; init; }

    [JsonPropertyName("wait")]
    public WorkflowWaitDefinition? Wait { get; init; }

    [JsonPropertyName("transitions")]
    public IReadOnlyList<WorkflowTransition> Transitions { get; init; } = [];
}

/// <summary>Language-neutral workflow definition (contract workflow-contract/1.0.0).</summary>
public sealed record WorkflowDefinitionDocument
{
    [JsonPropertyName("workflow_id")]
    public string WorkflowId { get; init; } = string.Empty;

    [JsonPropertyName("version")]
    public int Version { get; init; }

    [JsonPropertyName("name")]
    public string Name { get; init; } = string.Empty;

    [JsonPropertyName("description")]
    public string? Description { get; init; }

    [JsonPropertyName("steps")]
    public IReadOnlyList<WorkflowStep> Steps { get; init; } = [];
}

/// <summary>Persistence record for workflow.definition.</summary>
public sealed record WorkflowDefinitionRecord
{
    [JsonPropertyName("id")]
    public Guid Id { get; init; }

    [JsonPropertyName("application_id")]
    public Guid ApplicationDbId { get; init; }

    [JsonPropertyName("workflow_id")]
    public string WorkflowId { get; init; } = string.Empty;

    [JsonPropertyName("version")]
    public int Version { get; init; }

    [JsonPropertyName("status")]
    public string Status { get; init; } = WorkflowContractConstants.LifecycleDraft;

    [JsonPropertyName("schema_version")]
    public string SchemaVersion { get; init; } = WorkflowContractConstants.SchemaVersion;

    [JsonPropertyName("content_hash")]
    public string ContentHash { get; init; } = string.Empty;

    [JsonPropertyName("document")]
    public WorkflowDefinitionDocument? Document { get; init; }

    [JsonPropertyName("created_at")]
    public DateTimeOffset CreatedAt { get; init; }

    [JsonPropertyName("created_by")]
    public Guid? CreatedBy { get; init; }

    [JsonPropertyName("published_at")]
    public DateTimeOffset? PublishedAt { get; init; }
}

/// <summary>Workflow runtime instance (workflow.instance). Locks the definition version on start.</summary>
public sealed record WorkflowInstance
{
    [JsonPropertyName("id")]
    public Guid Id { get; init; }

    [JsonPropertyName("application_id")]
    public Guid ApplicationDbId { get; init; }

    [JsonPropertyName("workflow_id")]
    public string WorkflowId { get; init; } = string.Empty;

    [JsonPropertyName("workflow_version")]
    public int WorkflowVersion { get; init; }

    [JsonPropertyName("business_key")]
    public string? BusinessKey { get; init; }

    [JsonPropertyName("operation_execution_id")]
    public Guid? OperationExecutionId { get; init; }

    [JsonPropertyName("target_entity_id")]
    public string? TargetEntityId { get; init; }

    [JsonPropertyName("target_record_id")]
    public Guid? TargetRecordId { get; init; }

    [JsonPropertyName("status")]
    public string Status { get; init; } = WorkflowContractConstants.InstanceStatusRunning;

    [JsonPropertyName("current_step_id")]
    public string? CurrentStepId { get; init; }

    [JsonPropertyName("context")]
    public JsonElement? Context { get; init; }

    [JsonPropertyName("principal_id")]
    public Guid PrincipalId { get; init; }

    [JsonPropertyName("active_department_id")]
    public Guid? ActiveDepartmentId { get; init; }

    [JsonPropertyName("correlation_id")]
    public string CorrelationId { get; init; } = string.Empty;

    [JsonPropertyName("created_at")]
    public DateTimeOffset CreatedAt { get; init; }

    [JsonPropertyName("updated_at")]
    public DateTimeOffset UpdatedAt { get; init; }

    [JsonPropertyName("completed_at")]
    public DateTimeOffset? CompletedAt { get; init; }

}

/// <summary>Human task (workflow.human_task).</summary>
public sealed record HumanTask
{
    [JsonPropertyName("id")]
    public Guid Id { get; init; }

    [JsonPropertyName("instance_id")]
    public Guid InstanceId { get; init; }

    [JsonPropertyName("step_id")]
    public string StepId { get; init; } = string.Empty;

    [JsonPropertyName("title")]
    public string Title { get; init; } = string.Empty;

    [JsonPropertyName("description")]
    public string? Description { get; init; }

    [JsonPropertyName("assignee_principal_id")]
    public Guid? AssigneePrincipalId { get; init; }

    [JsonPropertyName("candidate_roles")]
    public IReadOnlyList<string> CandidateRoles { get; init; } = [];

    [JsonPropertyName("candidate_departments")]
    public IReadOnlyList<string> CandidateDepartments { get; init; } = [];

    [JsonPropertyName("status")]
    public string Status { get; init; } = WorkflowContractConstants.TaskStatusPending;

    [JsonPropertyName("version")]
    public int Version { get; init; } = 1;

    [JsonPropertyName("input_schema")]
    public JsonElement? InputSchema { get; init; }

    [JsonPropertyName("input")]
    public JsonElement? Input { get; init; }

    [JsonPropertyName("result")]
    public JsonElement? Result { get; init; }

    [JsonPropertyName("due_at")]
    public DateTimeOffset? DueAt { get; init; }

    [JsonPropertyName("priority")]
    public int Priority { get; init; } = WorkflowContractConstants.DefaultTaskPriority;

    [JsonPropertyName("created_at")]
    public DateTimeOffset CreatedAt { get; init; }

    [JsonPropertyName("claimed_at")]
    public DateTimeOffset? ClaimedAt { get; init; }

    [JsonPropertyName("claimed_by")]
    public Guid? ClaimedBy { get; init; }

    [JsonPropertyName("completed_at")]
    public DateTimeOffset? CompletedAt { get; init; }

    [JsonPropertyName("completed_by")]
    public Guid? CompletedBy { get; init; }
}

/// <summary>Persistent timer/event wait state (workflow.wait_state).</summary>
public sealed record WaitState
{
    [JsonPropertyName("id")]
    public Guid Id { get; init; }

    [JsonPropertyName("instance_id")]
    public Guid InstanceId { get; init; }

    [JsonPropertyName("step_id")]
    public string StepId { get; init; } = string.Empty;

    [JsonPropertyName("wait_type")]
    public string WaitType { get; init; } = WorkflowContractConstants.WaitTypeTimer;

    [JsonPropertyName("event_name")]
    public string? EventName { get; init; }

    [JsonPropertyName("due_at")]
    public DateTimeOffset? DueAt { get; init; }

    [JsonPropertyName("status")]
    public string Status { get; init; } = WorkflowContractConstants.WaitStatusWaiting;

    [JsonPropertyName("created_at")]
    public DateTimeOffset CreatedAt { get; init; }

    [JsonPropertyName("completed_at")]
    public DateTimeOffset? CompletedAt { get; init; }

    [JsonPropertyName("completed_by_event_id")]
    public Guid? CompletedByEventId { get; init; }
}
