using System.Diagnostics;
using LowCodePlatform.Operation.Contracts;

namespace LowCodePlatform.Operation.Domain.Rules;

/// <summary>Resource budget enforced on every rule evaluation. Exceeding any limit raises
/// OPERATION_RULE_BUDGET_EXCEEDED.</summary>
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
/// Pure interpreter for the restricted rule AST. Uses decimal arithmetic only, Kleene-style
/// three-valued logic for Missing/Null/Unknown, and enforces depth/node/step/timeout budgets.
/// </summary>
public static class RuleEvaluator
{
    public static RuleValue Evaluate(
        RuleExpression expression,
        RuleEvaluationContext? context = null,
        RuleEvaluationBudget? budget = null)
    {
        ArgumentNullException.ThrowIfNull(expression);
        var effectiveBudget = budget ?? RuleEvaluationBudget.Default;
        var nodeCount = CountNodes(expression);
        if (nodeCount > effectiveBudget.MaxNodes)
        {
            throw OperationException.RuleBudgetExceeded(
                $"Expression node count {nodeCount} exceeds budget {effectiveBudget.MaxNodes}.");
        }

        var state = new EvaluationState(effectiveBudget);
        return Eval(expression, context ?? RuleEvaluationContext.Empty, state, 1);
    }

    /// <summary>Evaluates a condition; only a definite boolean true passes. Missing/Null/Unknown is false.</summary>
    public static bool EvaluateCondition(
        RuleExpression expression,
        RuleEvaluationContext? context = null,
        RuleEvaluationBudget? budget = null)
    {
        var value = Evaluate(expression, context, budget);
        return value.Kind == RuleValueKind.Bool && value.BoolValue;
    }

    private static RuleValue Eval(RuleExpression expression, RuleEvaluationContext context, EvaluationState state, int depth)
    {
        if (depth > state.Budget.MaxDepth)
        {
            throw OperationException.RuleBudgetExceeded(
                $"Expression depth {depth} exceeds budget {state.Budget.MaxDepth}.");
        }

        state.Step();

        switch (expression)
        {
            case LiteralExpression literal:
                return RuleValue.FromLiteral(literal.Value);

            case FieldRefExpression fieldRef:
                return context.ResolveField(fieldRef.FieldId);

            case InputRefExpression inputRef:
                return context.ResolveInput(inputRef.Path);

            case ContextRefExpression contextRef:
                return context.ResolveContext(contextRef.Name);

            case UnaryExpression unary:
            {
                var operand = Eval(unary.Operand, context, state, depth + 1);
                return string.Equals(unary.Operator, RuleOperators.Not, StringComparison.Ordinal)
                    ? Not(operand)
                    : RuleValue.Unknown;
            }

            case BinaryExpression binary:
                return EvalBinary(binary, context, state, depth);

            case ConditionalExpression conditional:
            {
                var condition = Eval(conditional.Condition, context, state, depth + 1);
                if (condition.Kind == RuleValueKind.Bool)
                {
                    return condition.BoolValue
                        ? Eval(conditional.Then, context, state, depth + 1)
                        : Eval(conditional.Else, context, state, depth + 1);
                }

                return RuleValue.Unknown;
            }

            case FunctionCallExpression call:
                return EvalCall(call, context, state, depth);

            default:
                return RuleValue.Unknown;
        }
    }

    private static RuleValue EvalBinary(BinaryExpression binary, RuleEvaluationContext context, EvaluationState state, int depth)
    {
        switch (binary.Operator)
        {
            case RuleOperators.And:
            {
                var left = Eval(binary.Left, context, state, depth + 1);
                if (left.Kind == RuleValueKind.Bool && !left.BoolValue)
                {
                    return RuleValue.FromBool(false);
                }

                var right = Eval(binary.Right, context, state, depth + 1);
                if (right.Kind == RuleValueKind.Bool && !right.BoolValue)
                {
                    return RuleValue.FromBool(false);
                }

                if (left.Kind == RuleValueKind.Bool && right.Kind == RuleValueKind.Bool)
                {
                    return RuleValue.FromBool(left.BoolValue && right.BoolValue);
                }

                return RuleValue.Unknown;
            }

            case RuleOperators.Or:
            {
                var left = Eval(binary.Left, context, state, depth + 1);
                if (left.Kind == RuleValueKind.Bool && left.BoolValue)
                {
                    return RuleValue.FromBool(true);
                }

                var right = Eval(binary.Right, context, state, depth + 1);
                if (right.Kind == RuleValueKind.Bool && right.BoolValue)
                {
                    return RuleValue.FromBool(true);
                }

                if (left.Kind == RuleValueKind.Bool && right.Kind == RuleValueKind.Bool)
                {
                    return RuleValue.FromBool(left.BoolValue || right.BoolValue);
                }

                return RuleValue.Unknown;
            }

            case RuleOperators.Coalesce:
            {
                var left = Eval(binary.Left, context, state, depth + 1);
                if (!left.IsMissingOrNullOrUnknown)
                {
                    return left;
                }

                return Eval(binary.Right, context, state, depth + 1);
            }
        }

        var leftValue = Eval(binary.Left, context, state, depth + 1);
        var rightValue = Eval(binary.Right, context, state, depth + 1);

        return binary.Operator switch
        {
            RuleOperators.Eq => Equal(leftValue, rightValue),
            RuleOperators.Ne => Not(Equal(leftValue, rightValue)),
            RuleOperators.Gt => Compare(leftValue, rightValue, comparison => comparison > 0),
            RuleOperators.Gte => Compare(leftValue, rightValue, comparison => comparison >= 0),
            RuleOperators.Lt => Compare(leftValue, rightValue, comparison => comparison < 0),
            RuleOperators.Lte => Compare(leftValue, rightValue, comparison => comparison <= 0),
            RuleOperators.Add => Arithmetic(leftValue, rightValue, (a, b) => a + b),
            RuleOperators.Sub => Arithmetic(leftValue, rightValue, (a, b) => a - b),
            RuleOperators.Mul => Arithmetic(leftValue, rightValue, (a, b) => a * b),
            RuleOperators.Div => Arithmetic(leftValue, rightValue, (a, b) =>
                b == 0m ? throw new DivideByZeroException() : a / b),
            RuleOperators.Mod => Arithmetic(leftValue, rightValue, (a, b) =>
                b == 0m ? throw new DivideByZeroException() : a % b),
            RuleOperators.In => In(leftValue, rightValue),
            RuleOperators.NotIn => Not(In(leftValue, rightValue)),
            _ => RuleValue.Unknown
        };
    }

    private static RuleValue EvalCall(FunctionCallExpression call, RuleEvaluationContext context, EvaluationState state, int depth)
    {
        if (!RuleFunctions.Allowed.Contains(call.Function))
        {
            throw OperationException.RuleInvalid($"Function '{call.Function}' is not in the whitelist.");
        }

        var args = call.Arguments
            .Select(argument => Eval(argument, context, state, depth + 1))
            .ToArray();

        switch (call.Function)
        {
            case RuleFunctions.Len:
            {
                var arg = args[0];
                if (arg.IsMissingOrNullOrUnknown)
                {
                    return arg;
                }

                return arg.Kind switch
                {
                    RuleValueKind.String => RuleValue.FromNumber(arg.StringValue!.Length),
                    RuleValueKind.List => RuleValue.FromNumber(arg.ListValue.Count),
                    _ => RuleValue.Unknown
                };
            }

            case RuleFunctions.Lower:
            case RuleFunctions.Upper:
            case RuleFunctions.Trim:
            {
                var arg = args[0];
                if (arg.IsMissingOrNullOrUnknown)
                {
                    return arg;
                }

                if (arg.Kind != RuleValueKind.String)
                {
                    return RuleValue.Unknown;
                }

                var text = arg.StringValue!;
                return RuleValue.FromString(call.Function switch
                {
                    RuleFunctions.Lower => text.ToLowerInvariant(),
                    RuleFunctions.Upper => text.ToUpperInvariant(),
                    _ => text.Trim()
                });
            }

            case RuleFunctions.Contains:
            case RuleFunctions.StartsWith:
            case RuleFunctions.EndsWith:
            {
                var text = args[0];
                var part = args[1];
                if (text.IsMissingOrNullOrUnknown || part.IsMissingOrNullOrUnknown)
                {
                    return RuleValue.Unknown;
                }

                if (text.Kind != RuleValueKind.String || part.Kind != RuleValueKind.String)
                {
                    return RuleValue.Unknown;
                }

                var comparison = call.Function switch
                {
                    RuleFunctions.Contains => text.StringValue!.Contains(part.StringValue!, StringComparison.Ordinal),
                    RuleFunctions.StartsWith => text.StringValue!.StartsWith(part.StringValue!, StringComparison.Ordinal),
                    _ => text.StringValue!.EndsWith(part.StringValue!, StringComparison.Ordinal)
                };
                return RuleValue.FromBool(comparison);
            }

            case RuleFunctions.Abs:
            {
                var arg = args[0];
                if (arg.IsMissingOrNullOrUnknown)
                {
                    return arg;
                }

                if (arg.Kind != RuleValueKind.Number)
                {
                    return RuleValue.Unknown;
                }

                try
                {
                    return RuleValue.FromNumber(Math.Abs(arg.NumberValue));
                }
                catch (OverflowException exception)
                {
                    throw new OperationException(
                        OperationErrorCodes.RuleEvaluationFailed,
                        "Decimal arithmetic overflow.",
                        innerException: exception);
                }
            }

            case RuleFunctions.Min:
            case RuleFunctions.Max:
            {
                if (args.Any(arg => arg.IsUnknown))
                {
                    return RuleValue.Unknown;
                }

                if (args.Any(arg => arg.IsMissing))
                {
                    return RuleValue.Missing;
                }

                if (args.Any(arg => arg.IsNull))
                {
                    return RuleValue.Null;
                }

                if (args.Any(arg => arg.Kind != RuleValueKind.Number))
                {
                    return RuleValue.Unknown;
                }

                var result = args[0].NumberValue;
                foreach (var arg in args.Skip(1))
                {
                    result = call.Function == RuleFunctions.Min
                        ? Math.Min(result, arg.NumberValue)
                        : Math.Max(result, arg.NumberValue);
                }

                return RuleValue.FromNumber(result);
            }

            case RuleFunctions.Round:
            {
                var value = args[0];
                if (value.IsMissingOrNullOrUnknown)
                {
                    return value;
                }

                if (value.Kind != RuleValueKind.Number)
                {
                    return RuleValue.Unknown;
                }

                var digits = 0;
                if (args.Length == 2)
                {
                    var digitsValue = args[1];
                    if (digitsValue.IsMissingOrNullOrUnknown)
                    {
                        return digitsValue;
                    }

                    if (digitsValue.Kind != RuleValueKind.Number
                        || digitsValue.NumberValue != decimal.Truncate(digitsValue.NumberValue)
                        || digitsValue.NumberValue < 0m
                        || digitsValue.NumberValue > 28m)
                    {
                        throw new OperationException(
                            OperationErrorCodes.RuleEvaluationFailed,
                            "round() digits must be an integer between 0 and 28.");
                    }

                    digits = (int)digitsValue.NumberValue;
                }

                return RuleValue.FromNumber(Math.Round(value.NumberValue, digits, MidpointRounding.AwayFromZero));
            }

            case RuleFunctions.Coalesce:
            {
                foreach (var arg in args)
                {
                    if (!arg.IsMissingOrNullOrUnknown)
                    {
                        return arg;
                    }
                }

                return RuleValue.Null;
            }

            default:
                throw OperationException.RuleInvalid($"Function '{call.Function}' is not supported.");
        }
    }

    private static RuleValue Not(RuleValue value)
    {
        if (value.Kind == RuleValueKind.Bool)
        {
            return RuleValue.FromBool(!value.BoolValue);
        }

        return RuleValue.Unknown;
    }

    private static RuleValue Equal(RuleValue left, RuleValue right)
    {
        if (left.IsMissing || right.IsMissing || left.IsUnknown || right.IsUnknown)
        {
            return RuleValue.Unknown;
        }

        if (left.IsNull || right.IsNull)
        {
            return RuleValue.FromBool(left.IsNull && right.IsNull);
        }

        if (left.Kind != right.Kind)
        {
            return RuleValue.FromBool(false);
        }

        switch (left.Kind)
        {
            case RuleValueKind.Bool:
                return RuleValue.FromBool(left.BoolValue == right.BoolValue);
            case RuleValueKind.Number:
                return RuleValue.FromBool(left.NumberValue == right.NumberValue);
            case RuleValueKind.String:
                return RuleValue.FromBool(string.Equals(left.StringValue, right.StringValue, StringComparison.Ordinal));
            case RuleValueKind.List:
            {
                if (left.ListValue.Count != right.ListValue.Count)
                {
                    return RuleValue.FromBool(false);
                }

                var sawUnknown = false;
                for (var index = 0; index < left.ListValue.Count; index++)
                {
                    var item = Equal(left.ListValue[index], right.ListValue[index]);
                    if (item.Kind == RuleValueKind.Bool && !item.BoolValue)
                    {
                        return RuleValue.FromBool(false);
                    }

                    if (item.IsUnknown)
                    {
                        sawUnknown = true;
                    }
                }

                return sawUnknown ? RuleValue.Unknown : RuleValue.FromBool(true);
            }

            default:
                return RuleValue.Unknown;
        }
    }

    private static RuleValue Compare(RuleValue left, RuleValue right, Func<int, bool> predicate)
    {
        if (left.IsMissingOrNullOrUnknown || right.IsMissingOrNullOrUnknown)
        {
            return RuleValue.Unknown;
        }

        if (left.Kind == RuleValueKind.Number && right.Kind == RuleValueKind.Number)
        {
            return RuleValue.FromBool(predicate(decimal.Compare(left.NumberValue, right.NumberValue)));
        }

        if (left.Kind == RuleValueKind.String && right.Kind == RuleValueKind.String)
        {
            return RuleValue.FromBool(predicate(string.CompareOrdinal(left.StringValue, right.StringValue)));
        }

        return RuleValue.Unknown;
    }

    private static RuleValue Arithmetic(RuleValue left, RuleValue right, Func<decimal, decimal, decimal> operation)
    {
        if (left.IsUnknown || right.IsUnknown)
        {
            return RuleValue.Unknown;
        }

        if (left.IsMissing || right.IsMissing)
        {
            return RuleValue.Missing;
        }

        if (left.IsNull || right.IsNull)
        {
            return RuleValue.Null;
        }

        if (left.Kind != RuleValueKind.Number || right.Kind != RuleValueKind.Number)
        {
            return RuleValue.Unknown;
        }

        try
        {
            return RuleValue.FromNumber(operation(left.NumberValue, right.NumberValue));
        }
        catch (DivideByZeroException exception)
        {
            throw new OperationException(
                OperationErrorCodes.RuleEvaluationFailed,
                "Decimal division or modulo by zero is not allowed.",
                innerException: exception);
        }
        catch (OverflowException exception)
        {
            throw new OperationException(
                OperationErrorCodes.RuleEvaluationFailed,
                "Decimal arithmetic overflow.",
                innerException: exception);
        }
    }

    private static RuleValue In(RuleValue left, RuleValue right)
    {
        if (left.IsMissing || left.IsUnknown || right.IsMissing || right.IsUnknown)
        {
            return RuleValue.Unknown;
        }

        if (right.Kind != RuleValueKind.List)
        {
            return RuleValue.Unknown;
        }

        var sawUnknown = false;
        foreach (var item in right.ListValue)
        {
            if (item.IsMissing || item.IsUnknown)
            {
                sawUnknown = true;
                continue;
            }

            var equality = Equal(left, item);
            if (equality.Kind == RuleValueKind.Bool && equality.BoolValue)
            {
                return RuleValue.FromBool(true);
            }

            if (equality.IsUnknown)
            {
                sawUnknown = true;
            }
        }

        return sawUnknown ? RuleValue.Unknown : RuleValue.FromBool(false);
    }

    private static int CountNodes(RuleExpression expression)
    {
        var count = 0;
        var stack = new Stack<RuleExpression>();
        stack.Push(expression);
        while (stack.Count > 0)
        {
            var current = stack.Pop();
            count++;
            switch (current)
            {
                case UnaryExpression unary:
                    stack.Push(unary.Operand);
                    break;
                case BinaryExpression binary:
                    stack.Push(binary.Left);
                    stack.Push(binary.Right);
                    break;
                case ConditionalExpression conditional:
                    stack.Push(conditional.Condition);
                    stack.Push(conditional.Then);
                    stack.Push(conditional.Else);
                    break;
                case FunctionCallExpression call:
                    foreach (var argument in call.Arguments)
                    {
                        stack.Push(argument);
                    }

                    break;
            }
        }

        return count;
    }

    private sealed class EvaluationState
    {
        private readonly Stopwatch _stopwatch = Stopwatch.StartNew();
        private int _steps;

        public EvaluationState(RuleEvaluationBudget budget)
        {
            Budget = budget;
        }

        public RuleEvaluationBudget Budget { get; }

        public void Step()
        {
            _steps++;
            if (_steps > Budget.MaxSteps)
            {
                throw OperationException.RuleBudgetExceeded(
                    $"Expression evaluation steps exceed budget {Budget.MaxSteps}.");
            }

            if (_stopwatch.Elapsed > Budget.Timeout)
            {
                throw OperationException.RuleBudgetExceeded(
                    $"Expression evaluation exceeded timeout of {Budget.Timeout.TotalMilliseconds} ms.");
            }
        }
    }
}
