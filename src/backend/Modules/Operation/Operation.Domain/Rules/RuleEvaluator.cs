using LowCodePlatform.Operation.Contracts;
using LowCodePlatform.Expressions.Contracts;
using LowCodePlatform.Expressions.Engine.Evaluation;

namespace LowCodePlatform.Operation.Domain.Rules;

/// <summary>Operation 1.0.0 resource budget retained as a compatibility contract.</summary>
public sealed record RuleEvaluationBudget
{
    public int MaxDepth { get; init; } = OperationContractConstants.MaxExpressionDepth;
    public int MaxNodes { get; init; } = OperationContractConstants.MaxExpressionNodes;
    public int MaxSteps { get; init; } = OperationContractConstants.MaxExpressionSteps;
    public TimeSpan Timeout { get; init; } =
        TimeSpan.FromMilliseconds(OperationContractConstants.DefaultExpressionTimeoutMilliseconds);

    public static RuleEvaluationBudget Default { get; } = new();
}

/// <summary>
/// Operation 1.0.0 evaluation facade. The interpreter, three-valued logic, function semantics and
/// execution budget enforcement are implemented only in Platform.Expressions.Engine.
/// </summary>
public static class RuleEvaluator
{
    private static readonly LegacyOperationV1Evaluator Evaluator = new();

    public static RuleValue Evaluate(
        RuleExpression expression,
        RuleEvaluationContext? context = null,
        RuleEvaluationBudget? budget = null)
    {
        ArgumentNullException.ThrowIfNull(expression);
        var effectiveBudget = budget ?? RuleEvaluationBudget.Default;
        var engineBudget = new ExpressionEvaluationBudget(
            effectiveBudget.MaxSteps,
            effectiveBudget.Timeout,
            effectiveBudget.MaxDepth,
            effectiveBudget.MaxNodes);

        try
        {
            var engineExpression = RuleExpressionParser.ToExpressionNode(expression);
            var engineContext = (context ?? RuleEvaluationContext.Empty).ToExpressionEvaluationContext();
            var engineValue = Evaluator.Evaluate(engineExpression, engineContext, engineBudget);
            return RuleValue.FromExpressionValue(engineValue);
        }
        catch (ExpressionEvaluationException exception)
        {
            throw exception.Code switch
            {
                ExpressionEvaluationErrorCodes.BudgetExceeded =>
                    OperationException.RuleBudgetExceeded(exception.Message),
                ExpressionEvaluationErrorCodes.RuleInvalid =>
                    OperationException.RuleInvalid(exception.Message),
                ExpressionEvaluationErrorCodes.EvaluationFailed =>
                    new OperationException(
                        OperationErrorCodes.RuleEvaluationFailed,
                        exception.Message,
                        innerException: exception.InnerException),
                _ => new OperationException(
                    OperationErrorCodes.RuleEvaluationFailed,
                    "Expression evaluation failed.",
                    innerException: exception)
            };
        }
    }

    /// <summary>Evaluates a condition; only a definite boolean true passes.</summary>
    public static bool EvaluateCondition(
        RuleExpression expression,
        RuleEvaluationContext? context = null,
        RuleEvaluationBudget? budget = null)
    {
        var value = Evaluate(expression, context, budget);
        return value.Kind == RuleValueKind.Bool && value.BoolValue;
    }
}
