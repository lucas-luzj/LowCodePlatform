using System.Text.Json.Serialization;

namespace LowCodePlatform.Operation.Contracts;

/// <summary>
/// Operation-owned projection of a frozen Workflow Task input-property binding. Workflow
/// contracts map their own DTO into this port type; Operation never depends on Workflow.Contracts.
/// </summary>
public sealed record OperationWorkflowTaskInputPropertyBinding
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
