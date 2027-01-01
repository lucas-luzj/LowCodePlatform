namespace LowCodePlatform.Expressions.Engine.Evaluation;

/// <summary>
/// Internal execution error for the legacy OperationV1 adapter. Error codes intentionally keep
/// the Operation 1.0.0 wire values; the Engine itself does not reference Operation.Contracts.
/// </summary>
public sealed class ExpressionEvaluationException : Exception
{
    public ExpressionEvaluationException(string code, string message, Exception? innerException = null)
        : base(message, innerException)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(code);
        Code = code;
    }

    public string Code { get; }
}

public static class ExpressionEvaluationErrorCodes
{
    public const string RuleInvalid = "OPERATION_RULE_INVALID";
    public const string BudgetExceeded = "OPERATION_RULE_BUDGET_EXCEEDED";
    public const string EvaluationFailed = "OPERATION_RULE_EVALUATION_FAILED";

    public const string ComputedFieldTypeMismatch = "COMPUTED_FIELD_TYPE_MISMATCH";
    public const string ComputedFieldBudgetExceeded = "COMPUTED_FIELD_BUDGET_EXCEEDED";
    public const string ComputedFieldEvaluationFailed = "COMPUTED_FIELD_EVALUATION_FAILED";
}
