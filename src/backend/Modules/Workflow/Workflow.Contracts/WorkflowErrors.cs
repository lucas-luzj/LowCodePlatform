using System.Text.Json.Serialization;

namespace LowCodePlatform.Workflow.Contracts;

public static class WorkflowErrorCodes
{
    public const string DefinitionNotFound = "WORKFLOW_NOT_FOUND";
    public const string DefinitionInvalid = "WORKFLOW_DEFINITION_INVALID";
    public const string InstanceNotFound = "WORKFLOW_INSTANCE_NOT_FOUND";
    public const string StepNotFound = "WORKFLOW_STEP_NOT_FOUND";
    public const string StepIdDuplicate = "WORKFLOW_STEP_DUPLICATE";
    public const string EndStepMissing = "WORKFLOW_END_STEP_MISSING";
    public const string TransitionTargetNotFound = "WORKFLOW_TRANSITION_TARGET_NOT_FOUND";
    public const string StepConfigInvalid = "WORKFLOW_STEP_CONFIG_INVALID";
    public const string TransitionInvalid = "WORKFLOW_TRANSITION_INVALID";
    public const string ExpressionInvalid = "WORKFLOW_EXPRESSION_INVALID";
    public const string InstanceTransitionInvalid = "WORKFLOW_STATE_TRANSITION_INVALID";
    public const string TaskTransitionInvalid = "WORKFLOW_TASK_TRANSITION_INVALID";
    public const string WaitTransitionInvalid = "WORKFLOW_WAIT_TRANSITION_INVALID";
    public const string VersionMismatch = "WORKFLOW_VERSION_MISMATCH";
    public const string MigrationNotApproved = "WORKFLOW_MIGRATION_NOT_APPROVED";
    public const string MigrationIncompatible = "WORKFLOW_MIGRATION_INCOMPATIBLE";
    public const string Forbidden = "WORKFLOW_FORBIDDEN";
    public const string ConcurrencyConflict = "WORKFLOW_CONCURRENCY_CONFLICT";
    public const string IdempotencyConflict = "WORKFLOW_IDEMPOTENCY_CONFLICT";
    public const string TaskNotClaimable = "WORKFLOW_TASK_NOT_CLAIMABLE";
    public const string TaskNotFound = "WORKFLOW_TASK_NOT_FOUND";
    public const string TaskInputInvalid = "WORKFLOW_TASK_INPUT_INVALID";
    public const string InvalidRequest = "WORKFLOW_INVALID_REQUEST";
    public const string Failed = "WORKFLOW_FAILED";

    public static int GetDefaultHttpStatusCode(string code) => code switch
    {
        DefinitionNotFound => 404,
        InstanceNotFound => 404,
        StepNotFound => 404,
        StepIdDuplicate => 422,
        EndStepMissing => 422,
        TransitionTargetNotFound => 422,
        StepConfigInvalid => 422,
        TransitionInvalid => 422,
        ExpressionInvalid => 422,
        Forbidden => 403,
        DefinitionInvalid => 422,
        VersionMismatch => 409,
        MigrationNotApproved => 409,
        MigrationIncompatible => 409,
        InstanceTransitionInvalid => 409,
        TaskTransitionInvalid => 409,
        WaitTransitionInvalid => 409,
        TaskNotClaimable => 409,
        TaskNotFound => 404,
        TaskInputInvalid => 422,
        InvalidRequest => 400,
        ConcurrencyConflict => 409,
        IdempotencyConflict => 409,
        Failed => 500,
        _ => 500
    };
}

[JsonConverter(typeof(JsonStringEnumConverter<WorkflowDiagnosticSeverity>))]
public enum WorkflowDiagnosticSeverity
{
    [JsonStringEnumMemberName("error")]
    Error,

    [JsonStringEnumMemberName("warning")]
    Warning,

    [JsonStringEnumMemberName("info")]
    Info
}

public sealed record WorkflowDiagnostic(
    [property: JsonPropertyName("code")] string Code,
    [property: JsonPropertyName("severity")] WorkflowDiagnosticSeverity Severity,
    [property: JsonPropertyName("path")] string? Path,
    [property: JsonPropertyName("message")] string Message);

public sealed class WorkflowException : Exception
{
    public WorkflowException(
        string code,
        string message,
        int? httpStatusCode = null,
        IReadOnlyList<WorkflowDiagnostic>? diagnostics = null,
        Exception? innerException = null)
        : base(message, innerException)
    {
        if (string.IsNullOrWhiteSpace(code))
        {
            throw new ArgumentException("Error code must not be empty.", nameof(code));
        }

        Code = code;
        HttpStatusCode = httpStatusCode ?? WorkflowErrorCodes.GetDefaultHttpStatusCode(code);
        Diagnostics = diagnostics ?? [];
    }

    public string Code { get; }

    public int HttpStatusCode { get; }

    public IReadOnlyList<WorkflowDiagnostic> Diagnostics { get; }

    public static WorkflowException WithDiagnostics(
        string code,
        string message,
        IReadOnlyList<WorkflowDiagnostic> diagnostics,
        int? httpStatusCode = null,
        Exception? innerException = null) =>
        new(code, message, httpStatusCode, diagnostics, innerException);

    public static WorkflowException TransitionError(string code, string message) =>
        new(code, message, diagnostics: [new WorkflowDiagnostic(code, WorkflowDiagnosticSeverity.Error, "$.status", message)]);
}
