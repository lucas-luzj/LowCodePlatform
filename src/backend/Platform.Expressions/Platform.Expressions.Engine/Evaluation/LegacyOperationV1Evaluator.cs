using System.Text.Json;
using System.Diagnostics;
using LowCodePlatform.Expressions.Contracts;
using LowCodePlatform.Expressions.Engine.Parsing;

namespace LowCodePlatform.Expressions.Engine.Evaluation;

/// <summary>
/// Pure Operation 1.0.0 interpreter moved into the shared Engine. Its AST dialect, short-circuit
/// behavior, three-valued logic, function semantics and execution budgets remain V1-compatible.
/// </summary>
public sealed class LegacyOperationV1Evaluator
{
    public ExpressionValue Evaluate(
        ExpressionNode expression,
        ExpressionEvaluationContext context,
        ExpressionEvaluationBudget budget)
    {
        ArgumentNullException.ThrowIfNull(expression);
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(budget);

        var nodeCount = CountNodes(expression);
        if (nodeCount > budget.MaxNodes)
        {
            throw Budget($"Expression node count {nodeCount} exceeds budget {budget.MaxNodes}.");
        }

        var state = new EvaluationState(budget);
        return Eval(expression, context, state, 1);
    }

    public bool EvaluateCondition(
        ExpressionNode expression,
        ExpressionEvaluationContext context,
        ExpressionEvaluationBudget budget) =>
        Evaluate(expression, context, budget) is ExpressionValue.BooleanValue { Value: true };

    private static ExpressionValue Eval(
        ExpressionNode expression,
        ExpressionEvaluationContext context,
        EvaluationState state,
        int depth)
    {
        if (depth > state.Budget.MaxDepth)
        {
            throw Budget($"Expression depth {depth} exceeds budget {state.Budget.MaxDepth}.");
        }

        state.Step();
        switch (expression)
        {
            case LiteralExpressionNode literal:
                return ConvertLiteral(literal.Value);
            case FieldReferenceExpressionNode field:
                return Resolve(context.Fields, field.FieldId);
            case InputReferenceExpressionNode input:
                return Resolve(context.Inputs, input.Path);
            case LegacyContextReferenceExpressionNode contextReference:
                return context.LegacyContext is not null
                    ? Resolve(context.LegacyContext, contextReference.Name)
                    : Missing();
            case UnaryExpressionNode unary:
                return Eval(unary.Operand, context, state, depth + 1) is ExpressionValue.BooleanValue boolean
                    && string.Equals(unary.Operator, LegacyOperationV1Catalog.Not, StringComparison.Ordinal)
                    ? Bool(!boolean.Value)
                    : Unknown();
            case BinaryExpressionNode binary:
                return EvalBinary(binary, context, state, depth);
            case ConditionalExpressionNode conditional:
            {
                var condition = Eval(conditional.Condition, context, state, depth + 1);
                return condition is ExpressionValue.BooleanValue branch
                    ? Eval(branch.Value ? conditional.Then : conditional.Else, context, state, depth + 1)
                    : Unknown();
            }
            case FunctionCallExpressionNode call:
                return EvalCall(call, context, state, depth);
            default:
                return Unknown();
        }
    }

    private static ExpressionValue EvalBinary(
        BinaryExpressionNode binary,
        ExpressionEvaluationContext context,
        EvaluationState state,
        int depth)
    {
        switch (binary.Operator)
        {
            case LegacyOperationV1Catalog.And:
            {
                var left = Eval(binary.Left, context, state, depth + 1);
                if (left is ExpressionValue.BooleanValue { Value: false }) return Bool(false);
                var right = Eval(binary.Right, context, state, depth + 1);
                if (right is ExpressionValue.BooleanValue { Value: false }) return Bool(false);
                return left is ExpressionValue.BooleanValue leftBool
                    && right is ExpressionValue.BooleanValue rightBool
                    ? Bool(leftBool.Value && rightBool.Value)
                    : Unknown();
            }
            case LegacyOperationV1Catalog.Or:
            {
                var left = Eval(binary.Left, context, state, depth + 1);
                if (left is ExpressionValue.BooleanValue { Value: true }) return Bool(true);
                var right = Eval(binary.Right, context, state, depth + 1);
                if (right is ExpressionValue.BooleanValue { Value: true }) return Bool(true);
                return left is ExpressionValue.BooleanValue leftBool
                    && right is ExpressionValue.BooleanValue rightBool
                    ? Bool(leftBool.Value || rightBool.Value)
                    : Unknown();
            }
            case LegacyOperationV1Catalog.CoalesceOperator:
            {
                var left = Eval(binary.Left, context, state, depth + 1);
                return IsMissingNullOrUnknown(left)
                    ? Eval(binary.Right, context, state, depth + 1)
                    : left;
            }
        }

        var leftValue = Eval(binary.Left, context, state, depth + 1);
        var rightValue = Eval(binary.Right, context, state, depth + 1);
        return binary.Operator switch
        {
            LegacyOperationV1Catalog.Eq => Equal(leftValue, rightValue),
            LegacyOperationV1Catalog.Ne => Not(Equal(leftValue, rightValue)),
            LegacyOperationV1Catalog.Gt => Compare(leftValue, rightValue, result => result > 0),
            LegacyOperationV1Catalog.Gte => Compare(leftValue, rightValue, result => result >= 0),
            LegacyOperationV1Catalog.Lt => Compare(leftValue, rightValue, result => result < 0),
            LegacyOperationV1Catalog.Lte => Compare(leftValue, rightValue, result => result <= 0),
            LegacyOperationV1Catalog.Add => Arithmetic(leftValue, rightValue, (a, b) => a + b),
            LegacyOperationV1Catalog.Sub => Arithmetic(leftValue, rightValue, (a, b) => a - b),
            LegacyOperationV1Catalog.Mul => Arithmetic(leftValue, rightValue, (a, b) => a * b),
            LegacyOperationV1Catalog.Div => Arithmetic(leftValue, rightValue, (a, b) =>
                b == 0m ? throw new DivideByZeroException() : a / b),
            LegacyOperationV1Catalog.Mod => Arithmetic(leftValue, rightValue, (a, b) =>
                b == 0m ? throw new DivideByZeroException() : a % b),
            LegacyOperationV1Catalog.In => In(leftValue, rightValue),
            LegacyOperationV1Catalog.NotIn => Not(In(leftValue, rightValue)),
            _ => Unknown()
        };
    }

    private static ExpressionValue EvalCall(
        FunctionCallExpressionNode call,
        ExpressionEvaluationContext context,
        EvaluationState state,
        int depth)
    {
        if (!LegacyOperationV1Catalog.Functions.Contains(call.Function))
        {
            throw Invalid($"Function '{call.Function}' is not in the whitelist.");
        }

        var arguments = call.Arguments
            .Select(argument => Eval(argument, context, state, depth + 1))
            .ToArray();

        switch (call.Function)
        {
            case LegacyOperationV1Catalog.Len:
            {
                var argument = arguments[0];
                if (IsMissingNullOrUnknown(argument)) return argument;
                return argument switch
                {
                    ExpressionValue.StringValue text => Number(text.Value.Length),
                    ExpressionValue.ListValue list => Number(list.Items.Count),
                    _ => Unknown()
                };
            }
            case LegacyOperationV1Catalog.Lower:
            case LegacyOperationV1Catalog.Upper:
            case LegacyOperationV1Catalog.Trim:
            {
                var argument = arguments[0];
                if (IsMissingNullOrUnknown(argument)) return argument;
                if (argument is not ExpressionValue.StringValue text) return Unknown();
                return new ExpressionValue.StringValue(call.Function switch
                {
                    LegacyOperationV1Catalog.Lower => text.Value.ToLowerInvariant(),
                    LegacyOperationV1Catalog.Upper => text.Value.ToUpperInvariant(),
                    _ => text.Value.Trim()
                });
            }
            case LegacyOperationV1Catalog.Contains:
            case LegacyOperationV1Catalog.StartsWith:
            case LegacyOperationV1Catalog.EndsWith:
            {
                var textValue = arguments[0];
                var partValue = arguments[1];
                if (IsMissingNullOrUnknown(textValue) || IsMissingNullOrUnknown(partValue)) return Unknown();
                if (textValue is not ExpressionValue.StringValue text
                    || partValue is not ExpressionValue.StringValue part) return Unknown();
                return Bool(call.Function switch
                {
                    LegacyOperationV1Catalog.Contains => text.Value.Contains(part.Value, StringComparison.Ordinal),
                    LegacyOperationV1Catalog.StartsWith => text.Value.StartsWith(part.Value, StringComparison.Ordinal),
                    _ => text.Value.EndsWith(part.Value, StringComparison.Ordinal)
                });
            }
            case LegacyOperationV1Catalog.Abs:
            {
                var argument = arguments[0];
                if (IsMissingNullOrUnknown(argument)) return argument;
                if (argument is not ExpressionValue.DecimalValue number) return Unknown();
                try { return Number(Math.Abs(number.Value)); }
                catch (OverflowException exception) { throw Failed("Decimal arithmetic overflow.", exception); }
            }
            case LegacyOperationV1Catalog.Min:
            case LegacyOperationV1Catalog.Max:
            {
                if (arguments.Any(IsUnknown)) return Unknown();
                if (arguments.Any(IsMissing)) return Missing();
                if (arguments.Any(IsNull)) return Null();
                if (arguments.Any(static item => item is not ExpressionValue.DecimalValue)) return Unknown();

                var result = ((ExpressionValue.DecimalValue)arguments[0]).Value;
                foreach (var argument in arguments.Skip(1))
                {
                    var number = ((ExpressionValue.DecimalValue)argument).Value;
                    result = call.Function == LegacyOperationV1Catalog.Min
                        ? Math.Min(result, number)
                        : Math.Max(result, number);
                }

                return Number(result);
            }
            case LegacyOperationV1Catalog.Round:
            {
                var argument = arguments[0];
                if (IsMissingNullOrUnknown(argument)) return argument;
                if (argument is not ExpressionValue.DecimalValue number) return Unknown();
                var digits = 0;
                if (arguments.Length == 2)
                {
                    var digitsArgument = arguments[1];
                    if (IsMissingNullOrUnknown(digitsArgument)) return digitsArgument;
                    if (digitsArgument is not ExpressionValue.DecimalValue digitNumber
                        || digitNumber.Value != decimal.Truncate(digitNumber.Value)
                        || digitNumber.Value < 0m
                        || digitNumber.Value > 28m)
                    {
                        throw Failed("round() digits must be an integer between 0 and 28.");
                    }

                    digits = (int)digitNumber.Value;
                }

                return Number(Math.Round(number.Value, digits, MidpointRounding.AwayFromZero));
            }
            case LegacyOperationV1Catalog.Coalesce:
                return arguments.FirstOrDefault(argument => !IsMissingNullOrUnknown(argument)) ?? Null();
            default:
                throw Invalid($"Function '{call.Function}' is not supported.");
        }
    }

    private static ExpressionValue Not(ExpressionValue value) =>
        value is ExpressionValue.BooleanValue boolean ? Bool(!boolean.Value) : Unknown();

    private static ExpressionValue Equal(ExpressionValue left, ExpressionValue right)
    {
        if (IsMissing(left) || IsMissing(right) || IsUnknown(left) || IsUnknown(right)) return Unknown();
        if (IsNull(left) || IsNull(right)) return Bool(IsNull(left) && IsNull(right));
        if (left.GetType() != right.GetType()) return Bool(false);

        switch (left)
        {
            case ExpressionValue.BooleanValue leftBool when right is ExpressionValue.BooleanValue rightBool:
                return Bool(leftBool.Value == rightBool.Value);
            case ExpressionValue.DecimalValue leftNumber when right is ExpressionValue.DecimalValue rightNumber:
                return Bool(leftNumber.Value == rightNumber.Value);
            case ExpressionValue.StringValue leftText when right is ExpressionValue.StringValue rightText:
                return Bool(string.Equals(leftText.Value, rightText.Value, StringComparison.Ordinal));
            case ExpressionValue.ListValue leftList when right is ExpressionValue.ListValue rightList:
            {
                if (leftList.Items.Count != rightList.Items.Count) return Bool(false);
                var sawUnknown = false;
                for (var index = 0; index < leftList.Items.Count; index++)
                {
                    var item = Equal(leftList.Items[index], rightList.Items[index]);
                    if (item is ExpressionValue.BooleanValue { Value: false }) return Bool(false);
                    if (IsUnknown(item)) sawUnknown = true;
                }
                return sawUnknown ? Unknown() : Bool(true);
            }
            default:
                return Unknown();
        }
    }

    private static ExpressionValue Compare(
        ExpressionValue left,
        ExpressionValue right,
        Func<int, bool> predicate)
    {
        if (IsMissingNullOrUnknown(left) || IsMissingNullOrUnknown(right)) return Unknown();
        if (left is ExpressionValue.DecimalValue leftNumber && right is ExpressionValue.DecimalValue rightNumber)
            return Bool(predicate(decimal.Compare(leftNumber.Value, rightNumber.Value)));
        if (left is ExpressionValue.StringValue leftText && right is ExpressionValue.StringValue rightText)
            return Bool(predicate(string.CompareOrdinal(leftText.Value, rightText.Value)));
        return Unknown();
    }

    private static ExpressionValue Arithmetic(
        ExpressionValue left,
        ExpressionValue right,
        Func<decimal, decimal, decimal> operation)
    {
        if (IsUnknown(left) || IsUnknown(right)) return Unknown();
        if (IsMissing(left) || IsMissing(right)) return Missing();
        if (IsNull(left) || IsNull(right)) return Null();
        if (left is not ExpressionValue.DecimalValue leftNumber
            || right is not ExpressionValue.DecimalValue rightNumber) return Unknown();

        try { return Number(operation(leftNumber.Value, rightNumber.Value)); }
        catch (DivideByZeroException exception)
        {
            throw Failed("Decimal division or modulo by zero is not allowed.", exception);
        }
        catch (OverflowException exception)
        {
            throw Failed("Decimal arithmetic overflow.", exception);
        }
    }

    private static ExpressionValue In(ExpressionValue left, ExpressionValue right)
    {
        if (IsMissing(left) || IsUnknown(left) || IsMissing(right) || IsUnknown(right)) return Unknown();
        if (right is not ExpressionValue.ListValue list) return Unknown();

        var sawUnknown = false;
        foreach (var item in list.Items)
        {
            if (IsMissing(item) || IsUnknown(item))
            {
                sawUnknown = true;
                continue;
            }

            var equality = Equal(left, item);
            if (equality is ExpressionValue.BooleanValue { Value: true }) return Bool(true);
            if (IsUnknown(equality)) sawUnknown = true;
        }
        return sawUnknown ? Unknown() : Bool(false);
    }

    private static ExpressionValue ConvertLiteral(JsonElement value) =>
        value.ValueKind switch
        {
            JsonValueKind.Null => Null(),
            JsonValueKind.True => Bool(true),
            JsonValueKind.False => Bool(false),
            JsonValueKind.String => new ExpressionValue.StringValue(value.GetString() ?? string.Empty),
            JsonValueKind.Number when value.TryGetDecimal(out var number) => Number(number),
            JsonValueKind.Array => new ExpressionValue.ListValue(value.EnumerateArray().Select(ConvertLiteral).ToArray()),
            JsonValueKind.Undefined => Missing(),
            _ => Unknown()
        };

    private static ExpressionValue Resolve(IReadOnlyDictionary<string, ExpressionValue> values, string key) =>
        values.TryGetValue(key, out var value) ? value : Missing();

    private static int CountNodes(ExpressionNode expression)
    {
        var count = 0;
        var stack = new Stack<ExpressionNode>();
        stack.Push(expression);
        while (stack.Count > 0)
        {
            var current = stack.Pop();
            count++;
            switch (current)
            {
                case UnaryExpressionNode unary: stack.Push(unary.Operand); break;
                case BinaryExpressionNode binary:
                    stack.Push(binary.Left);
                    stack.Push(binary.Right);
                    break;
                case ConditionalExpressionNode conditional:
                    stack.Push(conditional.Condition);
                    stack.Push(conditional.Then);
                    stack.Push(conditional.Else);
                    break;
                case FunctionCallExpressionNode call:
                    foreach (var argument in call.Arguments) stack.Push(argument);
                    break;
            }
        }
        return count;
    }

    private static bool IsMissing(ExpressionValue value) => value is ExpressionValue.MissingValue;
    private static bool IsNull(ExpressionValue value) => value is ExpressionValue.NullValue;
    private static bool IsUnknown(ExpressionValue value) => value is ExpressionValue.UnknownValue;
    private static bool IsMissingNullOrUnknown(ExpressionValue value) =>
        IsMissing(value) || IsNull(value) || IsUnknown(value);

    private static ExpressionValue Missing() => new ExpressionValue.MissingValue();
    private static ExpressionValue Null() => new ExpressionValue.NullValue();
    private static ExpressionValue Unknown() => new ExpressionValue.UnknownValue();
    private static ExpressionValue Bool(bool value) => new ExpressionValue.BooleanValue(value);
    private static ExpressionValue Number(decimal value) => new ExpressionValue.DecimalValue(value);

    private static ExpressionEvaluationException Invalid(string message) =>
        new(ExpressionEvaluationErrorCodes.RuleInvalid, message);
    private static ExpressionEvaluationException Budget(string message) =>
        new(ExpressionEvaluationErrorCodes.BudgetExceeded, message);
    private static ExpressionEvaluationException Failed(string message, Exception? inner = null) =>
        new(ExpressionEvaluationErrorCodes.EvaluationFailed, message, inner);

    private sealed class EvaluationState(ExpressionEvaluationBudget budget)
    {
        private readonly Stopwatch _stopwatch = Stopwatch.StartNew();
        private int _steps;

        public ExpressionEvaluationBudget Budget { get; } = budget;

        public void Step()
        {
            _steps++;
            if (_steps > Budget.MaxSteps)
                throw BudgetException($"Expression evaluation steps exceed budget {Budget.MaxSteps}.");
            if (_stopwatch.Elapsed > Budget.MaxDuration)
                throw BudgetException($"Expression evaluation exceeded timeout of {Budget.MaxDuration.TotalMilliseconds} ms.");
        }

        private static ExpressionEvaluationException BudgetException(string message) =>
            new(ExpressionEvaluationErrorCodes.BudgetExceeded, message);
    }
}
