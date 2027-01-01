using System.Diagnostics;
using LowCodePlatform.Expressions.Contracts;
using LowCodePlatform.Expressions.Engine.Parsing;
using LowCodePlatform.Expressions.Engine.Traversal;

namespace LowCodePlatform.Expressions.Engine.Evaluation;

/// <summary>
/// Pure ComputedFieldV2 interpreter. It consumes only authorized values pre-populated by the
/// caller, never loads definitions or records, and never performs I/O. Aggregate values are
/// supplied by an upstream authorized query/operation port and are keyed by the full aggregate
/// AST (including its filter).
/// </summary>
public sealed class ComputedFieldV2Evaluator : IExpressionEvaluator
{
    public ExpressionValue Evaluate(
        ExpressionNode expression,
        ExpressionEvaluationContext context,
        IExpressionFunctionRegistry functions,
        ExpressionEvaluationBudget budget)
    {
        ArgumentNullException.ThrowIfNull(expression);
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(functions);
        ArgumentNullException.ThrowIfNull(budget);

        if (context.ComputationMode is not (ComputedFieldMode.Display or ComputedFieldMode.Business))
        {
            throw Failed("ComputedFieldV2 evaluation requires an enabled display or business mode.");
        }

        if (functions.RegistryVersion < 1)
        {
            throw Failed("A pinned function registry version is required.");
        }

        if (budget.MaxSteps < 1
            || budget.MaxNodes < 1
            || budget.MaxDepth < 1
            || budget.MaxDuration <= TimeSpan.Zero)
        {
            throw Budget("Expression evaluation budget is invalid.");
        }

        try
        {
            // MaxNodes is a structural AST budget, not a count of nodes reached after
            // short-circuit evaluation. Enforce it before executing any branch.
            ExpressionNodeReferenceVisitor.Visit(
                expression,
                new ExpressionNodeTraversalBudget(budget.MaxDepth, budget.MaxNodes));
        }
        catch (ExpressionParseException exception)
        {
            throw exception.Code == ExpressionParseDiagnosticCodes.BudgetExceeded
                ? Budget("Computed field expression exceeded its structural node/depth budget.")
                : TypeMismatch("Computed field expression contains an invalid AST.");
        }

        var state = new EvaluationState(budget);
        var result = EvaluateNode(expression, context, functions, state, depth: 1);
        state.EnsureWithinDuration();
        return result;
    }

    private static ExpressionValue EvaluateNode(
        ExpressionNode expression,
        ExpressionEvaluationContext context,
        IExpressionFunctionRegistry functions,
        EvaluationState state,
        int depth)
    {
        state.Step(depth);
        switch (expression)
        {
            case LiteralExpressionNode literal:
                return ConvertLiteral(literal.Value);

            case FieldReferenceExpressionNode field:
                return Resolve(context.Fields, field.FieldId);

            case FieldPathReferenceExpressionNode fieldPath:
            {
                // Relationship readers must populate only authorized values using this stable
                // path convention after A3 read+compute approval.
                var key = string.Join(".", fieldPath.RelationshipPath) + "." + fieldPath.FieldId;
                return Resolve(context.Fields, key);
            }

            case AggregateReferenceExpressionNode aggregate:
            {
                var key = ExpressionAggregateReferenceKey.Create(aggregate);
                return context.AggregateValues is not null
                    ? Resolve(context.AggregateValues, key)
                    : Missing();
            }

            case InputReferenceExpressionNode input:
                return Resolve(context.Inputs, input.Path);

            case LegacyContextReferenceExpressionNode:
                throw TypeMismatch("Request-context references are forbidden in ComputedFieldV2.");

            case UnaryExpressionNode unary:
            {
                if (!string.Equals(unary.Operator, "not", StringComparison.Ordinal))
                {
                    throw TypeMismatch("Unary operator is not supported.");
                }

                var operand = EvaluateNode(unary.Operand, context, functions, state, depth + 1);
                return operand is ExpressionValue.BooleanValue boolean
                    ? Bool(!boolean.Value)
                    : Unknown();
            }

            case BinaryExpressionNode binary:
                return EvaluateBinary(binary, context, functions, state, depth);

            case ConditionalExpressionNode conditional:
            {
                var condition = EvaluateNode(conditional.Condition, context, functions, state, depth + 1);
                return condition switch
                {
                    ExpressionValue.BooleanValue { Value: true } =>
                        EvaluateNode(conditional.Then, context, functions, state, depth + 1),
                    ExpressionValue.BooleanValue { Value: false } =>
                        EvaluateNode(conditional.Else, context, functions, state, depth + 1),
                    _ => Unknown()
                };
            }

            case FunctionCallExpressionNode call:
                return EvaluateCall(call, context, functions, state, depth);

            default:
                throw TypeMismatch("Expression contains an unsupported AST node.");
        }
    }

    private static ExpressionValue EvaluateBinary(
        BinaryExpressionNode binary,
        ExpressionEvaluationContext context,
        IExpressionFunctionRegistry functions,
        EvaluationState state,
        int depth)
    {
        if (binary.Operator == "and")
        {
            var left = EvaluateNode(binary.Left, context, functions, state, depth + 1);
            if (left is ExpressionValue.BooleanValue { Value: false })
                return Bool(false);

            var right = EvaluateNode(binary.Right, context, functions, state, depth + 1);
            if (right is ExpressionValue.BooleanValue { Value: false })
                return Bool(false);

            return left is ExpressionValue.BooleanValue leftBoolean
                && right is ExpressionValue.BooleanValue rightBoolean
                ? Bool(leftBoolean.Value && rightBoolean.Value)
                : Unknown();
        }

        if (binary.Operator == "or")
        {
            var left = EvaluateNode(binary.Left, context, functions, state, depth + 1);
            if (left is ExpressionValue.BooleanValue { Value: true })
                return Bool(true);

            var right = EvaluateNode(binary.Right, context, functions, state, depth + 1);
            if (right is ExpressionValue.BooleanValue { Value: true })
                return Bool(true);

            return left is ExpressionValue.BooleanValue leftBoolean
                && right is ExpressionValue.BooleanValue rightBoolean
                ? Bool(leftBoolean.Value || rightBoolean.Value)
                : Unknown();
        }

        var leftValue = EvaluateNode(binary.Left, context, functions, state, depth + 1);
        var rightValue = EvaluateNode(binary.Right, context, functions, state, depth + 1);

        return binary.Operator switch
        {
            "eq" => Equal(leftValue, rightValue),
            "ne" => Not(Equal(leftValue, rightValue)),
            "gt" => Compare(leftValue, rightValue, comparison => comparison > 0),
            "gte" => Compare(leftValue, rightValue, comparison => comparison >= 0),
            "lt" => Compare(leftValue, rightValue, comparison => comparison < 0),
            "lte" => Compare(leftValue, rightValue, comparison => comparison <= 0),
            "add" => Arithmetic("add", leftValue, rightValue),
            "sub" => Arithmetic("sub", leftValue, rightValue),
            "mul" => Arithmetic("mul", leftValue, rightValue),
            "div" => Arithmetic("div", leftValue, rightValue),
            "mod" => Arithmetic("mod", leftValue, rightValue),
            "concat" => Concat(leftValue, rightValue),
            "in" => In(leftValue, rightValue),
            "contains" => Contains(leftValue, rightValue),
            _ => throw TypeMismatch("Binary operator is not supported.")
        };
    }

    private static ExpressionValue EvaluateCall(
        FunctionCallExpressionNode call,
        ExpressionEvaluationContext context,
        IExpressionFunctionRegistry functions,
        EvaluationState state,
        int depth)
    {
        if (!functions.TryGet(call.Function, out var definition)
            || definition is null
            || definition.Version < 1
            || !definition.Deterministic
            || definition.Parameters is null
            || definition.ReturnType is null
            || definition.ModeAllowlist is null
            || !definition.ModeAllowlist.Contains(context.ComputationMode!.Value)
            || !Enum.IsDefined(definition.NullSemantics))
        {
            throw TypeMismatch("Function is not enabled by the pinned deterministic registry.");
        }

        var requiredCount = definition.Parameters.Count(parameter => !parameter.Optional);
        if (call.Arguments.Count < requiredCount
            || call.Arguments.Count > definition.Parameters.Count
            || definition.Parameters.Any(static parameter => parameter is null || parameter.Type is null))
        {
            throw TypeMismatch("Function argument count or registry signature is invalid.");
        }

        var arguments = call.Arguments
            .Select(argument => EvaluateNode(argument, context, functions, state, depth + 1))
            .ToArray();

        if (definition.NullSemantics == ExpressionNullSemantics.Coalesce)
        {
            arguments = arguments
                .Where(argument => !IsMissingNullOrUnknown(argument))
                .ToArray();
            if (arguments.Length == 0)
                return Null();
        }
        else if (definition.NullSemantics == ExpressionNullSemantics.Propagate)
        {
            var propagated = PropagatedValue(arguments);
            if (propagated is not null)
                return propagated;
        }
        else if (definition.NullSemantics == ExpressionNullSemantics.Skip)
        {
            if (arguments.Any(IsUnknown))
                return Unknown();

            arguments = arguments
                .Where(argument => !IsMissing(argument) && !IsNull(argument))
                .ToArray();
            if (arguments.Length == 0)
                return Null();
        }

        return ApplyFunction(call.Function, arguments);
    }

    private static ExpressionValue ApplyFunction(string name, IReadOnlyList<ExpressionValue> arguments)
    {
        try
        {
            switch (name)
            {
                case "coalesce":
                    return arguments.FirstOrDefault(argument => !IsMissingNullOrUnknown(argument)) ?? Null();

                case "round":
                {
                    RequireArity(name, arguments, 1, 2);
                    if (!TryNumber(arguments[0], out var number, out _))
                        throw TypeMismatch("round() requires a numeric value.");
                    var digits = 0;
                    if (arguments.Count == 2)
                    {
                        if (!TryNumber(arguments[1], out var digitValue, out var digitIsInteger)
                            || !digitIsInteger
                            || digitValue < 0m
                            || digitValue > 28m)
                        {
                            throw TypeMismatch("round() digits must be an integer between 0 and 28.");
                        }

                        digits = (int)digitValue;
                    }

                    return new ExpressionValue.DecimalValue(
                        Math.Round(number, digits, MidpointRounding.AwayFromZero));
                }

                case "abs":
                {
                    RequireArity(name, arguments, 1, 1);
                    if (!TryNumber(arguments[0], out var number, out var integer))
                        throw TypeMismatch("abs() requires a numeric value.");
                    var result = Math.Abs(number);
                    return integer && result <= long.MaxValue
                        ? new ExpressionValue.IntegerValue((long)result)
                        : new ExpressionValue.DecimalValue(result);
                }

                case "len":
                {
                    RequireArity(name, arguments, 1, 1);
                    return arguments[0] switch
                    {
                        ExpressionValue.StringValue text => new ExpressionValue.IntegerValue(text.Value.Length),
                        ExpressionValue.ListValue list => new ExpressionValue.IntegerValue(list.Items.Count),
                        _ => throw TypeMismatch("len() requires a string or list.")
                    };
                }

                case "lower":
                case "upper":
                case "trim":
                {
                    RequireArity(name, arguments, 1, 1);
                    if (arguments[0] is not ExpressionValue.StringValue text)
                        throw TypeMismatch($"{name}() requires a string.");
                    var value = name switch
                    {
                        "lower" => text.Value.ToLowerInvariant(),
                        "upper" => text.Value.ToUpperInvariant(),
                        _ => text.Value.Trim()
                    };
                    return new ExpressionValue.StringValue(value);
                }

                case "contains":
                case "starts_with":
                case "ends_with":
                {
                    RequireArity(name, arguments, 2, 2);
                    if (arguments[0] is not ExpressionValue.StringValue text
                        || arguments[1] is not ExpressionValue.StringValue part)
                    {
                        throw TypeMismatch($"{name}() requires string arguments.");
                    }

                    return Bool(name switch
                    {
                        "contains" => text.Value.Contains(part.Value, StringComparison.Ordinal),
                        "starts_with" => text.Value.StartsWith(part.Value, StringComparison.Ordinal),
                        _ => text.Value.EndsWith(part.Value, StringComparison.Ordinal)
                    });
                }

                case "min":
                case "max":
                {
                    // Registry validation already enforces the original call arity (2..16).
                    // NullSemantics.Skip may reduce the effective values to one; that single
                    // remaining value is the correct min/max result.
                    RequireArity(name, arguments, 1, 16);
                    var values = arguments.Select(argument =>
                    {
                        if (!TryNumber(argument, out var value, out _))
                            throw TypeMismatch($"{name}() requires numeric arguments.");
                        return value;
                    }).ToArray();
                    return new ExpressionValue.DecimalValue(
                        name == "min" ? values.Min() : values.Max());
                }

                case "floor":
                case "ceil":
                case "trunc":
                {
                    RequireArity(name, arguments, 1, 1);
                    if (!TryNumber(arguments[0], out var number, out _))
                        throw TypeMismatch($"{name}() requires a numeric value.");
                    var result = name switch
                    {
                        "floor" => decimal.Floor(number),
                        "ceil" => decimal.Ceiling(number),
                        _ => decimal.Truncate(number)
                    };
                    return new ExpressionValue.DecimalValue(result);
                }

                default:
                    throw Failed("Function has no enabled ComputedFieldV2 implementation.");
            }
        }
        catch (OverflowException exception)
        {
            throw Failed("Computed field decimal arithmetic overflow.", exception);
        }
        catch (DivideByZeroException exception)
        {
            throw Failed("Computed field division by zero is not allowed.", exception);
        }
    }

    private static ExpressionValue Arithmetic(
        string op,
        ExpressionValue left,
        ExpressionValue right)
    {
        var propagated = PropagatedValue([left, right]);
        if (propagated is not null)
            return propagated;

        try
        {
            if (op is "add" or "sub")
            {
                if (left is ExpressionValue.MoneyValue leftMoney
                    && right is ExpressionValue.MoneyValue rightMoney)
                {
                    EnsureSame(leftMoney.Currency, rightMoney.Currency, "Money currencies do not match.");
                    return new ExpressionValue.MoneyValue(
                        op == "add"
                            ? leftMoney.Amount + rightMoney.Amount
                            : leftMoney.Amount - rightMoney.Amount,
                        leftMoney.Currency);
                }

                if (left is ExpressionValue.QuantityValue leftQuantity
                    && right is ExpressionValue.QuantityValue rightQuantity)
                {
                    EnsureSame(leftQuantity.Unit, rightQuantity.Unit, "Quantity units do not match.");
                    return new ExpressionValue.QuantityValue(
                        op == "add"
                            ? leftQuantity.Value + rightQuantity.Value
                            : leftQuantity.Value - rightQuantity.Value,
                        leftQuantity.Unit);
                }
            }

            if (op == "mul")
            {
                if (left is ExpressionValue.QuantityValue quantity
                    && right is ExpressionValue.MoneyValue money)
                    return new ExpressionValue.MoneyValue(quantity.Value * money.Amount, money.Currency);

                if (left is ExpressionValue.MoneyValue moneyValue
                    && right is ExpressionValue.QuantityValue quantityValue)
                    return new ExpressionValue.MoneyValue(moneyValue.Amount * quantityValue.Value, moneyValue.Currency);

                if (left is ExpressionValue.MoneyValue moneyLeft
                    && TryNumber(right, out var moneyFactor, out _))
                    return new ExpressionValue.MoneyValue(moneyLeft.Amount * moneyFactor, moneyLeft.Currency);

                if (right is ExpressionValue.MoneyValue moneyRight
                    && TryNumber(left, out var numberFactor, out _))
                    return new ExpressionValue.MoneyValue(moneyRight.Amount * numberFactor, moneyRight.Currency);

                if (left is ExpressionValue.QuantityValue quantityLeft
                    && TryNumber(right, out var quantityFactor, out _))
                    return new ExpressionValue.QuantityValue(quantityLeft.Value * quantityFactor, quantityLeft.Unit);

                if (right is ExpressionValue.QuantityValue quantityRight
                    && TryNumber(left, out var quantityNumber, out _))
                    return new ExpressionValue.QuantityValue(quantityRight.Value * quantityNumber, quantityRight.Unit);
            }

            if (op == "div")
            {
                if (!TryNumber(right, out var divisor, out _))
                    throw TypeMismatch("Division requires a numeric right operand.");
                if (divisor == 0m)
                    throw Failed("Computed field division by zero is not allowed.");

                if (left is ExpressionValue.MoneyValue money)
                    return new ExpressionValue.MoneyValue(money.Amount / divisor, money.Currency);
                if (left is ExpressionValue.QuantityValue quantity)
                    return new ExpressionValue.QuantityValue(quantity.Value / divisor, quantity.Unit);
            }

            if (TryNumber(left, out var leftNumber, out var leftInteger)
                && TryNumber(right, out var rightNumber, out var rightInteger))
            {
                if (op == "div")
                {
                    if (rightNumber == 0m)
                        throw Failed("Computed field division by zero is not allowed.");
                    return new ExpressionValue.DecimalValue(leftNumber / rightNumber);
                }

                if (op == "mod" && rightNumber == 0m)
                    throw Failed("Computed field modulo by zero is not allowed.");

                if (leftInteger && rightInteger && op is "add" or "sub" or "mul" or "mod")
                {
                    var a = (long)leftNumber;
                    var b = (long)rightNumber;
                    return new ExpressionValue.IntegerValue(op switch
                    {
                        "add" => checked(a + b),
                        "sub" => checked(a - b),
                        "mul" => checked(a * b),
                        "mod" => a % b,
                        _ => throw TypeMismatch("Numeric operator is not supported.")
                    });
                }

                return new ExpressionValue.DecimalValue(op switch
                {
                    "add" => leftNumber + rightNumber,
                    "sub" => leftNumber - rightNumber,
                    "mul" => leftNumber * rightNumber,
                    "mod" => leftNumber % rightNumber,
                    _ => throw TypeMismatch("Numeric operator is not supported.")
                });
            }
        }
        catch (OverflowException exception)
        {
            throw Failed("Computed field decimal arithmetic overflow.", exception);
        }

        throw TypeMismatch("Arithmetic operands have incompatible types.");
    }

    private static ExpressionValue Equal(ExpressionValue left, ExpressionValue right)
    {
        if (IsMissingNullOrUnknown(left) || IsMissingNullOrUnknown(right))
            return Unknown();

        if (TryNumber(left, out var leftNumber, out _)
            && TryNumber(right, out var rightNumber, out _))
            return Bool(leftNumber == rightNumber);

        if (left.GetType() != right.GetType())
            return Bool(false);

        return (left, right) switch
        {
            (ExpressionValue.BooleanValue a, ExpressionValue.BooleanValue b) => Bool(a.Value == b.Value),
            (ExpressionValue.StringValue a, ExpressionValue.StringValue b) => Bool(string.Equals(a.Value, b.Value, StringComparison.Ordinal)),
            (ExpressionValue.DateValue a, ExpressionValue.DateValue b) => Bool(a.Value == b.Value),
            (ExpressionValue.DateTimeValue a, ExpressionValue.DateTimeValue b) => Bool(a.Value.Equals(b.Value)),
            (ExpressionValue.UuidValue a, ExpressionValue.UuidValue b) => Bool(a.Value == b.Value),
            (ExpressionValue.EnumValue a, ExpressionValue.EnumValue b) => Bool(string.Equals(a.Value, b.Value, StringComparison.Ordinal)),
            (ExpressionValue.ReferenceValue a, ExpressionValue.ReferenceValue b) => Bool(a.Value == b.Value),
            (ExpressionValue.MoneyValue a, ExpressionValue.MoneyValue b) =>
                string.Equals(a.Currency, b.Currency, StringComparison.Ordinal)
                    ? Bool(a.Amount == b.Amount)
                    : throw TypeMismatch("Money currencies do not match."),
            (ExpressionValue.QuantityValue a, ExpressionValue.QuantityValue b) =>
                string.Equals(a.Unit, b.Unit, StringComparison.Ordinal)
                    ? Bool(a.Value == b.Value)
                    : throw TypeMismatch("Quantity units do not match."),
            (ExpressionValue.ListValue a, ExpressionValue.ListValue b) => EqualLists(a, b),
            _ => Unknown()
        };
    }

    private static ExpressionValue EqualLists(ExpressionValue.ListValue left, ExpressionValue.ListValue right)
    {
        if (left.Items.Count != right.Items.Count)
            return Bool(false);

        var sawUnknown = false;
        for (var index = 0; index < left.Items.Count; index++)
        {
            var item = Equal(left.Items[index], right.Items[index]);
            if (item is ExpressionValue.BooleanValue { Value: false })
                return Bool(false);
            if (item is not ExpressionValue.BooleanValue)
                sawUnknown = true;
        }

        return sawUnknown ? Unknown() : Bool(true);
    }

    private static ExpressionValue Compare(
        ExpressionValue left,
        ExpressionValue right,
        Func<int, bool> predicate)
    {
        if (IsMissingNullOrUnknown(left) || IsMissingNullOrUnknown(right))
            return Unknown();

        if (TryNumber(left, out var leftNumber, out _)
            && TryNumber(right, out var rightNumber, out _))
            return Bool(predicate(decimal.Compare(leftNumber, rightNumber)));

        if (left is ExpressionValue.StringValue leftText && right is ExpressionValue.StringValue rightText)
            return Bool(predicate(string.CompareOrdinal(leftText.Value, rightText.Value)));

        if (left is ExpressionValue.DateValue leftDate && right is ExpressionValue.DateValue rightDate)
            return Bool(predicate(leftDate.Value.CompareTo(rightDate.Value)));

        if (left is ExpressionValue.DateTimeValue leftDateTime && right is ExpressionValue.DateTimeValue rightDateTime)
            return Bool(predicate(leftDateTime.Value.CompareTo(rightDateTime.Value)));

        if (left is ExpressionValue.MoneyValue leftMoney && right is ExpressionValue.MoneyValue rightMoney)
        {
            EnsureSame(leftMoney.Currency, rightMoney.Currency, "Money currencies do not match.");
            return Bool(predicate(leftMoney.Amount.CompareTo(rightMoney.Amount)));
        }

        if (left is ExpressionValue.QuantityValue leftQuantity && right is ExpressionValue.QuantityValue rightQuantity)
        {
            EnsureSame(leftQuantity.Unit, rightQuantity.Unit, "Quantity units do not match.");
            return Bool(predicate(leftQuantity.Value.CompareTo(rightQuantity.Value)));
        }

        throw TypeMismatch("Comparison operands have incompatible types.");
    }

    private static ExpressionValue Concat(ExpressionValue left, ExpressionValue right)
    {
        var propagated = PropagatedValue([left, right]);
        if (propagated is not null)
            return propagated;
        if (left is not ExpressionValue.StringValue leftText
            || right is not ExpressionValue.StringValue rightText)
            throw TypeMismatch("concat requires string operands.");
        return new ExpressionValue.StringValue(leftText.Value + rightText.Value);
    }

    private static ExpressionValue In(ExpressionValue left, ExpressionValue right)
    {
        if (IsMissingNullOrUnknown(left) || IsMissingNullOrUnknown(right))
            return Unknown();

        if (right is not ExpressionValue.ListValue list)
            throw TypeMismatch("'in' requires a list right operand.");

        var sawUnknown = false;
        foreach (var item in list.Items)
        {
            var result = Equal(left, item);
            if (result is ExpressionValue.BooleanValue { Value: true })
                return Bool(true);
            if (result is not ExpressionValue.BooleanValue)
                sawUnknown = true;
        }

        return sawUnknown ? Unknown() : Bool(false);
    }

    private static ExpressionValue Contains(ExpressionValue left, ExpressionValue right)
    {
        if (left is ExpressionValue.ListValue list)
            return In(right, list);

        if (IsMissingNullOrUnknown(left) || IsMissingNullOrUnknown(right))
            return Unknown();

        throw TypeMismatch("'contains' currently requires a list left operand.");
    }

    private static ExpressionValue ConvertLiteral(System.Text.Json.JsonElement value) =>
        value.ValueKind switch
        {
            System.Text.Json.JsonValueKind.Null => Null(),
            System.Text.Json.JsonValueKind.True => Bool(true),
            System.Text.Json.JsonValueKind.False => Bool(false),
            System.Text.Json.JsonValueKind.String => new ExpressionValue.StringValue(value.GetString() ?? string.Empty),
            System.Text.Json.JsonValueKind.Number when value.TryGetInt64(out var integer) =>
                new ExpressionValue.IntegerValue(integer),
            System.Text.Json.JsonValueKind.Number when value.TryGetDecimal(out var number) =>
                new ExpressionValue.DecimalValue(number),
            System.Text.Json.JsonValueKind.Array => new ExpressionValue.ListValue(
                value.EnumerateArray().Select(ConvertLiteral).ToArray()),
            System.Text.Json.JsonValueKind.Undefined => Missing(),
            _ => throw TypeMismatch("Literal kind is not supported by ComputedFieldV2.")
        };

    private static ExpressionValue Resolve(
        IReadOnlyDictionary<string, ExpressionValue> values,
        string key) =>
        values.TryGetValue(key, out var value) ? value : Missing();

    private static ExpressionValue? PropagatedValue(IEnumerable<ExpressionValue> values)
    {
        var items = values.ToArray();
        if (items.Any(IsUnknown)) return Unknown();
        if (items.Any(IsMissing)) return Missing();
        if (items.Any(IsNull)) return Null();
        return null;
    }

    private static bool TryNumber(ExpressionValue value, out decimal number, out bool integer)
    {
        switch (value)
        {
            case ExpressionValue.IntegerValue integerValue:
                number = integerValue.Value;
                integer = true;
                return true;
            case ExpressionValue.DecimalValue decimalValue:
                number = decimalValue.Value;
                integer = false;
                return true;
            default:
                number = 0m;
                integer = false;
                return false;
        }
    }

    private static void RequireArity(string function, IReadOnlyCollection<ExpressionValue> arguments, int min, int max)
    {
        if (arguments.Count < min || arguments.Count > max)
            throw TypeMismatch($"{function}() argument count is invalid.");
    }

    private static void EnsureSame(string? left, string? right, string message)
    {
        if (string.IsNullOrWhiteSpace(left)
            || !string.Equals(left, right, StringComparison.Ordinal))
            throw TypeMismatch(message);
    }

    private static bool IsMissing(ExpressionValue value) => value is ExpressionValue.MissingValue;
    private static bool IsNull(ExpressionValue value) => value is ExpressionValue.NullValue;
    private static bool IsUnknown(ExpressionValue value) => value is ExpressionValue.UnknownValue;
    private static bool IsMissingNullOrUnknown(ExpressionValue value) =>
        IsMissing(value) || IsNull(value) || IsUnknown(value);

    private static ExpressionValue Not(ExpressionValue value) =>
        value is ExpressionValue.BooleanValue boolean
            ? Bool(!boolean.Value)
            : Unknown();

    private static ExpressionValue Missing() => new ExpressionValue.MissingValue();
    private static ExpressionValue Null() => new ExpressionValue.NullValue();
    private static ExpressionValue Unknown() => new ExpressionValue.UnknownValue();
    private static ExpressionValue Bool(bool value) => new ExpressionValue.BooleanValue(value);

    private static ExpressionEvaluationException TypeMismatch(string message) =>
        new(ExpressionEvaluationErrorCodes.ComputedFieldTypeMismatch, message);

    private static ExpressionEvaluationException Failed(string message, Exception? inner = null) =>
        new(ExpressionEvaluationErrorCodes.ComputedFieldEvaluationFailed, message, inner);

    private static ExpressionEvaluationException Budget(string message) =>
        new(ExpressionEvaluationErrorCodes.ComputedFieldBudgetExceeded, message);

    private sealed class EvaluationState(ExpressionEvaluationBudget budget)
    {
        private readonly Stopwatch _stopwatch = Stopwatch.StartNew();
        private int _steps;

        public void Step(int depth)
        {
            _steps++;
            if (depth > budget.MaxDepth || _steps > budget.MaxSteps)
            {
                throw Budget("Computed field expression exceeded its execution budget.");
            }

            if (_stopwatch.Elapsed > budget.MaxDuration)
            {
                throw Budget("Computed field expression exceeded its execution time budget.");
            }
        }

        public void EnsureWithinDuration()
        {
            if (_stopwatch.Elapsed > budget.MaxDuration)
            {
                throw Budget("Computed field expression exceeded its execution time budget.");
            }
        }
    }
}
