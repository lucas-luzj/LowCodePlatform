namespace LowCodePlatform.Operation.Contracts;

/// <summary>
/// Stable operation error codes. Client branching must rely on these codes, never on message text.
/// </summary>
public static class OperationErrorCodes
{
    public const string NotFound = "OPERATION_NOT_FOUND";
    public const string NotPublished = "OPERATION_NOT_PUBLISHED";
    public const string InputInvalid = "OPERATION_INPUT_INVALID";
    public const string OutputInvalid = "OPERATION_OUTPUT_INVALID";
    public const string Forbidden = "OPERATION_FORBIDDEN";
    public const string FieldForbidden = "OPERATION_FIELD_FORBIDDEN";
    public const string PreconditionFailed = "OPERATION_PRECONDITION_FAILED";
    public const string InvariantViolated = "OPERATION_INVARIANT_VIOLATED";
    public const string StateTransitionInvalid = "OPERATION_STATE_TRANSITION_INVALID";
    public const string ConcurrencyConflict = "OPERATION_CONCURRENCY_CONFLICT";
    public const string IdempotencyConflict = "OPERATION_IDEMPOTENCY_CONFLICT";
    public const string IdempotencyInProgress = "OPERATION_IDEMPOTENCY_IN_PROGRESS";
    public const string RuleInvalid = "OPERATION_RULE_INVALID";
    public const string DefinitionInvalid = "OPERATION_DEFINITION_INVALID";
    public const string RuleBudgetExceeded = "OPERATION_RULE_BUDGET_EXCEEDED";
    public const string RuleEvaluationFailed = "OPERATION_RULE_EVALUATION_FAILED";
    public const string AuditFailed = "OPERATION_AUDIT_FAILED";
    public const string OutboxFailed = "OPERATION_OUTBOX_FAILED";
    public const string TargetNotFound = "OPERATION_TARGET_NOT_FOUND";
    public const string ReferenceInvalid = "OPERATION_REFERENCE_INVALID";
    public const string DeleteRestricted = "OPERATION_DELETE_RESTRICTED";
    public const string ChildForbidden = "OPERATION_CHILD_FORBIDDEN";
    public const string ChildFieldForbidden = "OPERATION_CHILD_FIELD_FORBIDDEN";
    public const string ChildNotFound = "OPERATION_CHILD_NOT_FOUND";
    public const string ChildVersionConflict = "OPERATION_CHILD_VERSION_CONFLICT";
    public const string ChildCollectionInvalid = "OPERATION_CHILD_COLLECTION_INVALID";
    public const string WorkflowTaskConflict = "OPERATION_WORKFLOW_TASK_CONFLICT";
    public const string ActionFailed = "OPERATION_ACTION_FAILED";
    public const string Unsupported = "OPERATION_UNSUPPORTED";
    public const string Failed = "OPERATION_FAILED";
    public const string OutcomeUnknown = "OPERATION_OUTCOME_UNKNOWN";

    /// <summary>Stable default HTTP status for each error code. Never throws for unknown codes.</summary>
    public static int GetDefaultHttpStatusCode(string code) => code switch
    {
        NotFound => 404,
        TargetNotFound => 404,
        ReferenceInvalid => 422,
        DeleteRestricted => 409,
        WorkflowTaskConflict => 409,
        ChildNotFound => 404,
        ChildVersionConflict => 409,
        ChildCollectionInvalid => 422,
        ActionFailed => 500,
        Forbidden => 403,
        ChildForbidden => 403,
        ChildFieldForbidden => 403,
        FieldForbidden => 403,
        InputInvalid => 400,
        PreconditionFailed => 409,
        StateTransitionInvalid => 409,
        ConcurrencyConflict => 409,
        IdempotencyConflict => 409,
        IdempotencyInProgress => 409,
        NotPublished => 409,
        InvariantViolated => 422,
        RuleInvalid => 422,
        DefinitionInvalid => 422,
        RuleBudgetExceeded => 422,
        RuleEvaluationFailed => 422,
        OutputInvalid => 500,
        AuditFailed => 500,
        OutboxFailed => 500,
        Failed => 500,
        OutcomeUnknown => 500,
        Unsupported => 501,
        _ => 500
    };
}
