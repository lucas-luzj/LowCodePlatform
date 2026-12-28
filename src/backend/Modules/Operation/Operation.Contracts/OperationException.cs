using System.Text.Json.Serialization;

namespace LowCodePlatform.Operation.Contracts;

[JsonConverter(typeof(JsonStringEnumConverter<OperationDiagnosticSeverity>))]
public enum OperationDiagnosticSeverity
{
    [JsonStringEnumMemberName("error")]
    Error,

    [JsonStringEnumMemberName("warning")]
    Warning,

    [JsonStringEnumMemberName("info")]
    Info
}

/// <summary>
/// Structured diagnostic emitted by operation definition parsing, rule type checking, BEP graph
/// validation and schema mapping. Module-local to Operation.Contracts so the module does not need
/// to reference Definition.Contracts.
/// </summary>
public sealed record OperationDiagnostic(
    [property: JsonPropertyName("code")] string Code,
    [property: JsonPropertyName("severity")] OperationDiagnosticSeverity Severity,
    [property: JsonPropertyName("path")] string? Path,
    [property: JsonPropertyName("message")] string Message);

/// <summary>
/// Stable domain/contract exception carrying a machine-readable code, HTTP status and diagnostics.
/// </summary>
public sealed class OperationException : Exception
{
    public OperationException(
        string code,
        string message,
        int? httpStatusCode = null,
        IReadOnlyList<OperationDiagnostic>? diagnostics = null,
        Exception? innerException = null)
        : base(message, innerException)
    {
        if (string.IsNullOrWhiteSpace(code))
        {
            throw new ArgumentException("Error code must not be empty.", nameof(code));
        }

        Code = code;
        HttpStatusCode = httpStatusCode ?? OperationErrorCodes.GetDefaultHttpStatusCode(code);
        Diagnostics = diagnostics ?? [];
    }

    public string Code { get; }

    public int HttpStatusCode { get; }

    public IReadOnlyList<OperationDiagnostic> Diagnostics { get; }

    public static OperationException WithDiagnostics(
        string code,
        string message,
        IReadOnlyList<OperationDiagnostic> diagnostics,
        int? httpStatusCode = null,
        Exception? innerException = null) =>
        new(code, message, httpStatusCode, diagnostics, innerException);

    public static OperationException RuleInvalid(string message, string? path = null) =>
        new(
            OperationErrorCodes.RuleInvalid,
            message,
            diagnostics: [new OperationDiagnostic(OperationErrorCodes.RuleInvalid, OperationDiagnosticSeverity.Error, path, message)]);

    public static OperationException RuleBudgetExceeded(string message) =>
        new(
            OperationErrorCodes.RuleBudgetExceeded,
            message,
            diagnostics: [new OperationDiagnostic(OperationErrorCodes.RuleBudgetExceeded, OperationDiagnosticSeverity.Error, null, message)]);
}
