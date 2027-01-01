using System.Text.Json;
using System.Text.Json.Serialization;
using LowCodePlatform.Authorization.Contracts;
using LowCodePlatform.Operation.Contracts;

namespace LowCodePlatform.Operation.Application.Abstractions;

/// <summary>Stable BEP runtime error codes. Graph validation codes live in <see cref="BepErrorCodes"/>.</summary>
public static class BepRuntimeErrorCodes
{
    public const string DefinitionNotFound = "BEP_DEFINITION_NOT_FOUND";
    public const string NotPublished = "BEP_NOT_PUBLISHED";
    public const string PublishConflict = "BEP_PUBLISH_CONFLICT";
    public const string DefinitionVersionExists = "BEP_DEFINITION_VERSION_EXISTS";
    public const string InstanceNotFound = "BEP_INSTANCE_NOT_FOUND";
    public const string Forbidden = "BEP_FORBIDDEN";
    public const string InputInvalid = "BEP_INPUT_INVALID";
    public const string NodeTimeout = "BEP_NODE_TIMEOUT";
    public const string BudgetExceeded = "BEP_BUDGET_EXCEEDED";
    public const string DecisionFailed = "BEP_DECISION_FAILED";
    public const string DecisionNoMatch = "BEP_DECISION_NO_MATCH";
    public const string JoinFailed = "BEP_JOIN_FAILED";
    public const string LoopLimitExceeded = "BEP_LOOP_LIMIT_EXCEEDED";
    public const string ReadFailed = "BEP_READ_FAILED";
    public const string ComputeFailed = "BEP_COMPUTE_FAILED";
    public const string NodeFailed = "BEP_NODE_FAILED";
    public const string NodeConfigInvalid = "BEP_NODE_CONFIG_INVALID";
    public const string TopologyInvalid = "BEP_TOPOLOGY_INVALID";
}

/// <summary>Server-built command for starting a BEP instance.</summary>
public sealed record BepStartCommand(
    string ApplicationCode,
    string BepId,
    int? BepVersion,
    JsonElement? Input,
    JsonElement? Context,
    PrincipalContext Principal,
    string CorrelationId,
    string? BusinessKey = null,
    int? MaxDurationSeconds = null,
    int? MaxNodes = null,
    Guid? OperationExecutionId = null);

/// <summary>Persistence model for <c>operation.bep_definition</c>.</summary>
public sealed record BepDefinitionRecord(
    Guid Id,
    Guid ApplicationDbId,
    string ApplicationCode,
    string BepId,
    int Version,
    string Status,
    string SchemaVersion,
    string ContentHash,
    BepDefinitionDocument? Document,
    DateTimeOffset CreatedAt,
    Guid? CreatedBy,
    DateTimeOffset? PublishedAt);

/// <summary>Persistence model for <c>operation.bep_instance</c>.</summary>
public sealed record BepInstanceRecord(
    Guid Id,
    Guid ApplicationId,
    string ApplicationCode,
    string BepId,
    int BepVersion,
    Guid PrincipalId,
    Guid? ActiveDepartmentId,
    string Status,
    JsonElement Context,
    JsonElement? Output,
    string? ErrorCode,
    string? ErrorMessage,
    string CorrelationId,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    DateTimeOffset? CompletedAt,
    Guid? OperationExecutionId = null);

/// <summary>Persistence model for <c>operation.bep_node_execution</c>.</summary>
public sealed record BepNodeExecutionRecord(
    Guid Id,
    Guid InstanceId,
    string NodeId,
    string NodeType,
    string Status,
    int Attempt,
    JsonElement? Input,
    JsonElement? Output,
    string? ErrorCode,
    string? ErrorMessage,
    DateTimeOffset? StartedAt,
    DateTimeOffset? CompletedAt);

/// <summary>Public node execution trajectory entry returned by <see cref="IBepRuntime.GetInstanceAsync"/>.</summary>
public sealed record BepNodeExecutionResult
{
    [JsonPropertyName("node_id")]
    public string NodeId { get; init; } = string.Empty;

    [JsonPropertyName("node_type")]
    public string NodeType { get; init; } = string.Empty;

    [JsonPropertyName("status")]
    public string Status { get; init; } = string.Empty;

    [JsonPropertyName("attempt")]
    public int Attempt { get; init; }

    [JsonPropertyName("input")]
    public JsonElement? Input { get; init; }

    [JsonPropertyName("output")]
    public JsonElement? Output { get; init; }

    [JsonPropertyName("error_code")]
    public string? ErrorCode { get; init; }

    [JsonPropertyName("error_message")]
    public string? ErrorMessage { get; init; }

    [JsonPropertyName("started_at")]
    public DateTimeOffset? StartedAt { get; init; }

    [JsonPropertyName("completed_at")]
    public DateTimeOffset? CompletedAt { get; init; }
}

/// <summary>Structured result of a BEP instance (start, resume or query).</summary>
public sealed record BepInstanceResult
{
    [JsonPropertyName("instance_id")]
    public Guid InstanceId { get; init; }

    [JsonPropertyName("application_code")]
    public string ApplicationCode { get; init; } = string.Empty;

    [JsonPropertyName("bep_id")]
    public string BepId { get; init; } = string.Empty;

    [JsonPropertyName("bep_version")]
    public int BepVersion { get; init; }

    [JsonPropertyName("status")]
    public string Status { get; init; } = OperationContractConstants.BepStatusRunning;

    [JsonPropertyName("principal_id")]
    public Guid PrincipalId { get; init; }

    [JsonPropertyName("active_department_id")]
    public Guid? ActiveDepartmentId { get; init; }

    [JsonPropertyName("business_key")]
    public string? BusinessKey { get; init; }

    [JsonPropertyName("context")]
    public JsonElement Context { get; init; }

    [JsonPropertyName("output")]
    public JsonElement? Output { get; init; }

    [JsonPropertyName("error")]
    public OperationExecutionError? Error { get; init; }

    [JsonPropertyName("correlation_id")]
    public string CorrelationId { get; init; } = string.Empty;

    [JsonPropertyName("created_at")]
    public DateTimeOffset CreatedAt { get; init; }

    [JsonPropertyName("updated_at")]
    public DateTimeOffset UpdatedAt { get; init; }

    [JsonPropertyName("completed_at")]
    public DateTimeOffset? CompletedAt { get; init; }

    [JsonPropertyName("nodes")]
    public IReadOnlyList<BepNodeExecutionResult> Nodes { get; init; } = [];
}

/// <summary>Persistence of immutable BEP definition versions.</summary>
public interface IBepDefinitionRepository
{
    Task<BepDefinitionRecord> RegisterDraftAsync(
        string applicationCode,
        BepDefinitionDocument document,
        Guid? createdBy,
        CancellationToken cancellationToken = default);

    Task<BepDefinitionRecord> PublishAsync(
        string applicationCode,
        string bepId,
        int version,
        Guid? operatorId,
        CancellationToken cancellationToken = default);

    Task<BepDefinitionRecord?> GetPublishedAsync(
        string applicationCode,
        string bepId,
        int? version,
        CancellationToken cancellationToken = default);
}

/// <summary>Persistence of BEP instances and per-node checkpoints.</summary>
public interface IBepExecutionStore
{
    Task<BepInstanceRecord> CreateInstanceAsync(
        BepInstanceRecord record,
        CancellationToken cancellationToken = default);

    Task UpdateInstanceAsync(
        Guid instanceId,
        string status,
        JsonElement context,
        JsonElement? output,
        string? errorCode,
        string? errorMessage,
        DateTimeOffset updatedAt,
        DateTimeOffset? completedAt,
        CancellationToken cancellationToken = default);

    Task UpsertNodeExecutionAsync(
        BepNodeExecutionRecord record,
        CancellationToken cancellationToken = default);

    Task<BepInstanceRecord?> GetInstanceAsync(
        Guid instanceId,
        CancellationToken cancellationToken = default);

    Task<BepInstanceRecord?> GetInstanceByOperationExecutionIdAsync(
        Guid operationExecutionId,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<BepNodeExecutionRecord>> ListNodeExecutionsAsync(
        Guid instanceId,
        CancellationToken cancellationToken = default);
}

/// <summary>Constrained BEP execution graph runtime.</summary>
public interface IBepRuntime
{
    Task<BepInstanceResult> StartAsync(
        BepStartCommand command,
        CancellationToken cancellationToken = default);

    Task<BepInstanceResult> ResumeAsync(
        Guid instanceId,
        PrincipalContext principal,
        CancellationToken cancellationToken = default);

    Task<BepInstanceResult?> GetInstanceAsync(
        Guid instanceId,
        PrincipalContext principal,
        CancellationToken cancellationToken = default);
}
