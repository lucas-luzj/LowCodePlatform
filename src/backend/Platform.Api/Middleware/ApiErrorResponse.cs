using System.Text.Json.Serialization;
using LowCodePlatform.Definition.Contracts;

namespace LowCodePlatform.Api.Middleware;

public sealed record ApiErrorResponse(
    [property: JsonPropertyName("code")] string Code,
    [property: JsonPropertyName("message")] string Message,
    [property: JsonPropertyName("correlation_id")] string CorrelationId,
    [property: JsonPropertyName("diagnostics")]
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    IReadOnlyList<Diagnostic>? Diagnostics = null);
