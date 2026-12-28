using System.Text.Json;
using System.Text.Json.Serialization;

namespace LowCodePlatform.Operation.Contracts;

/// <summary>Typed input or output port of a BEP node.</summary>
public sealed record BepPort
{
    [JsonPropertyName("name")]
    public string Name { get; init; } = string.Empty;

    [JsonPropertyName("type")]
    public string Type { get; init; } = OperationContractConstants.BepPortTypeAny;
}

public sealed record BepAssignment
{
    [JsonPropertyName("name")]
    public string Name { get; init; } = string.Empty;

    [JsonPropertyName("expression")]
    public JsonElement? Expression { get; init; }
}

/// <summary>
/// Type-specific node configuration. Only the fields belonging to the node type are meaningful;
/// the validator rejects missing or mismatched configuration per node type.
/// </summary>
public sealed record BepNodeConfig
{
    // read
    [JsonPropertyName("entity_id")]
    public string? EntityId { get; init; }

    [JsonPropertyName("record_id")]
    public JsonElement? RecordId { get; init; }

    // compute
    [JsonPropertyName("assignments")]
    public IReadOnlyList<BepAssignment>? Assignments { get; init; }

    // operation
    [JsonPropertyName("operation_id")]
    public string? OperationId { get; init; }

    [JsonPropertyName("operation_version")]
    public int? OperationVersion { get; init; }

    [JsonPropertyName("input_mapping")]
    public IReadOnlyDictionary<string, JsonElement>? InputMapping { get; init; }

    // decision
    [JsonPropertyName("condition")]
    public JsonElement? Condition { get; init; }
}

public sealed record BepRetryPolicy
{
    [JsonPropertyName("max_attempts")]
    public int MaxAttempts { get; init; } = 1;

    [JsonPropertyName("backoff_seconds")]
    public int? BackoffSeconds { get; init; }
}

/// <summary>Explicit loop declaration. Any graph cycle must be declared with both a bounded
/// iteration count and an exit condition.</summary>
public sealed record BepLoopDeclaration
{
    [JsonPropertyName("max_iterations")]
    public int MaxIterations { get; init; }

    [JsonPropertyName("exit_condition")]
    public JsonElement? ExitCondition { get; init; }
}

public sealed record BepNode
{
    [JsonPropertyName("node_id")]
    public string NodeId { get; init; } = string.Empty;

    [JsonPropertyName("type")]
    public string Type { get; init; } = string.Empty;

    [JsonPropertyName("name")]
    public string? Name { get; init; }

    [JsonPropertyName("inputs")]
    public IReadOnlyList<BepPort> Inputs { get; init; } = [];

    [JsonPropertyName("outputs")]
    public IReadOnlyList<BepPort> Outputs { get; init; } = [];

    [JsonPropertyName("config")]
    public BepNodeConfig? Config { get; init; }

    [JsonPropertyName("join_policy")]
    public string? JoinPolicy { get; init; }

    [JsonPropertyName("retry")]
    public BepRetryPolicy? Retry { get; init; }

    [JsonPropertyName("timeout_seconds")]
    public int? TimeoutSeconds { get; init; }

    [JsonPropertyName("loop")]
    public BepLoopDeclaration? Loop { get; init; }
}

public sealed record BepEdge
{
    [JsonPropertyName("from")]
    public string From { get; init; } = string.Empty;

    [JsonPropertyName("to")]
    public string To { get; init; } = string.Empty;

    [JsonPropertyName("from_port")]
    public string? FromPort { get; init; }

    [JsonPropertyName("to_port")]
    public string? ToPort { get; init; }

    [JsonPropertyName("when")]
    public JsonElement? When { get; init; }
}

/// <summary>
/// BEP (Business Execution Plan) definition document. A BEP is a controlled DAG of typed nodes,
/// never an arbitrary script.
/// </summary>
public sealed record BepDefinitionDocument
{
    [JsonPropertyName("bep_id")]
    public string BepId { get; init; } = string.Empty;

    [JsonPropertyName("version")]
    public int Version { get; init; }

    [JsonPropertyName("name")]
    public string Name { get; init; } = string.Empty;

    [JsonPropertyName("description")]
    public string? Description { get; init; }

    [JsonPropertyName("nodes")]
    public IReadOnlyList<BepNode> Nodes { get; init; } = [];

    [JsonPropertyName("edges")]
    public IReadOnlyList<BepEdge> Edges { get; init; } = [];

    [JsonPropertyName("output_mapping")]
    public IReadOnlyDictionary<string, JsonElement>? OutputMapping { get; init; }

    [JsonPropertyName("failure_policy")]
    public OperationFailurePolicy? FailurePolicy { get; init; }

    [JsonPropertyName("compensation_policy")]
    public OperationCompensationPolicy? CompensationPolicy { get; init; }
}
