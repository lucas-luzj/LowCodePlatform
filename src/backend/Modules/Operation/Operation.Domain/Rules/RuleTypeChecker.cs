using LowCodePlatform.Operation.Contracts;

namespace LowCodePlatform.Operation.Domain.Rules;

public enum RuleValueType
{
    Unknown,
    Null,
    Bool,
    Number,
    String,
    List
}

/// <summary>Static types supplied for field, input and server context references.</summary>
public sealed class RuleTypeEnvironment
{
    public RuleTypeEnvironment(
        IReadOnlyDictionary<string, RuleValueType>? fields = null,
        IReadOnlyDictionary<string, RuleValueType>? inputs = null,
        IReadOnlyDictionary<string, RuleValueType>? context = null)
    {
        Fields = fields ?? new Dictionary<string, RuleValueType>(StringComparer.Ordinal);
        Inputs = inputs ?? new Dictionary<string, RuleValueType>(StringComparer.Ordinal);
        Context = context ?? new Dictionary<string, RuleValueType>(StringComparer.Ordinal);
    }

    public IReadOnlyDictionary<string, RuleValueType> Fields { get; }

    public IReadOnlyDictionary<string, RuleValueType> Inputs { get; }

    public IReadOnlyDictionary<string, RuleValueType> Context { get; }

    public static RuleTypeEnvironment Default { get; } = new();

    public RuleValueType ResolveContext(string name)
    {
        if (Context.TryGetValue(name, out var type))
        {
            return type;
        }

        return name switch
        {
            RuleContextFields.ExpectedVersion => RuleValueType.Number,
            RuleContextFields.PrincipalId => RuleValueType.String,
            RuleContextFields.ActiveDepartmentId => RuleValueType.String,
            RuleContextFields.CorrelationId => RuleValueType.String,
            RuleContextFields.Source => RuleValueType.String,
            RuleContextFields.TargetRecordId => RuleValueType.String,
            RuleContextFields.TargetEntityId => RuleValueType.String,
            _ => RuleValueType.Unknown
        };
    }
}

public sealed record RuleTypeCheckResult(RuleValueType Type, IReadOnlyList<OperationDiagnostic> Diagnostics)
{
    public bool IsValid => Diagnostics.Count == 0;

    public bool IsBooleanCompatible => Type is RuleValueType.Bool or RuleValueType.Unknown;
}

/// <summary>
/// Static type checker for the restricted rule AST. Type mismatches are reported as diagnostics
/// (and can be thrown as OPERATION_RULE_INVALID) rather than silently converted at runtime.
/// </summary>
public static class RuleTypeChecker
{
    public static RuleTypeCheckResult Check(RuleExpression expression, RuleTypeEnvironment? environment = null)
    {
        var diagnostics = new List<OperationDiagnostic>();
        var type = CheckNode(expression, environment ?? RuleTypeEnvironment.Default, diagnostics, "$");
        return new RuleTypeCheckResult(type, diagnostics);
    }

    public static RuleValueType CheckOrThrow(RuleExpression expression, RuleTypeEnvironment? environment = null)
    {
        var result = Check(expression, environment);
        if (!result.IsValid)
        {
            throw OperationException.WithDiagnostics(
                OperationErrorCodes.RuleInvalid,
                result.Diagnostics[0].Message,
                result.Diagnostics);
        }

        return result.Type;
    }

    public static RuleValueType CheckBooleanOrThrow(RuleExpression expression, RuleTypeEnvironment? environment = null)
    {
        var result = Check(expression, environment);
        if (!result.IsValid)
        {
            throw OperationException.WithDiagnostics(
                OperationErrorCodes.RuleInvalid,
                result.Diagnostics[0].Message,
                result.Diagnostics);
        }

        if (!result.IsBooleanCompatible)
        {
            var message = $"Boolean expression expected but inferred type is {result.Type}.";
            throw OperationException.WithDiagnostics(
                OperationErrorCodes.RuleInvalid,
                message,
                [new OperationDiagnostic(OperationErrorCodes.RuleInvalid, OperationDiagnosticSeverity.Error, "$", message)]);
        }

        return result.Type;
    }

    private static RuleValueType CheckNode(
        RuleExpression expression,
        RuleTypeEnvironment environment,
        List<OperationDiagnostic> diagnostics,
        string path)
    {
        switch (expression)
        {
            case LiteralExpression literal:
                return CheckLiteral(literal, diagnostics, path);

            case FieldRefExpression fieldRef:
                return environment.Fields.TryGetValue(fieldRef.FieldId, out var fieldType)
                    ? fieldType
                    : RuleValueType.Unknown;

            case InputRefExpression inputRef:
                return environment.Inputs.TryGetValue(inputRef.Path, out var inputType)
                    ? inputType
                    : RuleValueType.Unknown;

            case ContextRefExpression contextRef:
                return environment.ResolveContext(contextRef.Name);

            case UnaryExpression unary:
            {
                var operandType = CheckNode(unary.Operand, environment, diagnostics, path + ".operand");
                if (!IsBoolLike(operandType))
                {
                    AddError(diagnostics, path, $"Operator '{unary.Operator}' requires bool operand but got {operandType}.");
                }

                return RuleValueType.Bool;
            }

            case BinaryExpression binary:
                return CheckBinary(binary, environment, diagnostics, path);

            case ConditionalExpression conditional:
            {
                var conditionType = CheckNode(conditional.Condition, environment, diagnostics, path + ".condition");
                if (!IsBoolLike(conditionType))
                {
                    AddError(diagnostics, path, $"Conditional condition must be bool but got {conditionType}.");
                }

                var thenType = CheckNode(conditional.Then, environment, diagnostics, path + ".then");
                var elseType = CheckNode(conditional.Else, environment, diagnostics, path + ".else");
                if (!AreCompatible(thenType, elseType))
                {
                    AddError(diagnostics, path, $"Conditional branches have incompatible types {thenType} and {elseType}.");
                }

                return MergeBranchTypes(thenType, elseType);
            }

            case FunctionCallExpression call:
                return CheckCall(call, environment, diagnostics, path);

            default:
                AddError(diagnostics, path, "Unknown expression node.");
                return RuleValueType.Unknown;
        }
    }

    private static RuleValueType CheckLiteral(
        LiteralExpression literal,
        List<OperationDiagnostic> diagnostics,
        string path)
    {
        if (ContainsFloatingPointLiteral(literal.Value))
        {
            AddError(diagnostics, path, "Binary floating-point literals are not allowed; use decimal numbers.");
            return RuleValueType.Unknown;
        }

        return literal.Value switch
        {
            null => RuleValueType.Null,
            bool => RuleValueType.Bool,
            decimal => RuleValueType.Number,
            string => RuleValueType.String,
            IReadOnlyList<object?> => RuleValueType.List,
            _ => RuleValueType.Unknown
        };
    }

    private static bool ContainsFloatingPointLiteral(object? value) => value switch
    {
        double or float => true,
        IReadOnlyList<object?> list => list.Any(ContainsFloatingPointLiteral),
        IEnumerable<object?> sequence => sequence.Any(ContainsFloatingPointLiteral),
        _ => false
    };

    private static RuleValueType CheckBinary(
        BinaryExpression binary,
        RuleTypeEnvironment environment,
        List<OperationDiagnostic> diagnostics,
        string path)
    {
        var left = CheckNode(binary.Left, environment, diagnostics, path + ".left");
        var right = CheckNode(binary.Right, environment, diagnostics, path + ".right");

        switch (binary.Operator)
        {
            case RuleOperators.And:
            case RuleOperators.Or:
                if (!IsBoolLike(left))
                {
                    AddError(diagnostics, path, $"Operator '{binary.Operator}' requires bool left operand but got {left}.");
                }

                if (!IsBoolLike(right))
                {
                    AddError(diagnostics, path, $"Operator '{binary.Operator}' requires bool right operand but got {right}.");
                }

                return RuleValueType.Bool;

            case RuleOperators.Eq:
            case RuleOperators.Ne:
                if (!AreCompatible(left, right))
                {
                    AddError(diagnostics, path, $"Operator '{binary.Operator}' cannot compare {left} with {right}.");
                }

                return RuleValueType.Bool;

            case RuleOperators.Gt:
            case RuleOperators.Gte:
            case RuleOperators.Lt:
            case RuleOperators.Lte:
                if (!IsOrderComparable(left) || !IsOrderComparable(right))
                {
                    AddError(diagnostics, path, $"Operator '{binary.Operator}' cannot compare {left} with {right}.");
                }
                else if (left != RuleValueType.Unknown && right != RuleValueType.Unknown
                    && left != RuleValueType.Null && right != RuleValueType.Null && left != right)
                {
                    AddError(diagnostics, path, $"Operator '{binary.Operator}' cannot compare {left} with {right}.");
                }

                return RuleValueType.Bool;

            case RuleOperators.Add:
            case RuleOperators.Sub:
            case RuleOperators.Mul:
            case RuleOperators.Div:
            case RuleOperators.Mod:
                if (!IsNumberLike(left) || !IsNumberLike(right))
                {
                    AddError(diagnostics, path, $"Operator '{binary.Operator}' requires number operands but got {left} and {right}.");
                }

                return RuleValueType.Number;

            case RuleOperators.In:
            case RuleOperators.NotIn:
                if (right is not (RuleValueType.List or RuleValueType.Unknown or RuleValueType.Null))
                {
                    AddError(diagnostics, path, $"Operator '{binary.Operator}' requires a list right operand but got {right}.");
                }

                return RuleValueType.Bool;

            case RuleOperators.Coalesce:
                if (!AreCompatible(left, right))
                {
                    AddError(diagnostics, path, $"Operator 'coalesce' has incompatible operand types {left} and {right}.");
                }

                if (left == RuleValueType.Unknown)
                {
                    return RuleValueType.Unknown;
                }

                return left == RuleValueType.Null ? right : left;

            default:
                AddError(diagnostics, path, $"Unsupported binary operator '{binary.Operator}'.");
                return RuleValueType.Unknown;
        }
    }

    private static RuleValueType CheckCall(
        FunctionCallExpression call,
        RuleTypeEnvironment environment,
        List<OperationDiagnostic> diagnostics,
        string path)
    {
        if (!RuleFunctions.Allowed.Contains(call.Function))
        {
            AddError(diagnostics, path, $"Function '{call.Function}' is not in the whitelist.");
            return RuleValueType.Unknown;
        }

        var argumentTypes = call.Arguments
            .Select((argument, index) => CheckNode(argument, environment, diagnostics, $"{path}.args[{index}]"))
            .ToArray();

        switch (call.Function)
        {
            case RuleFunctions.Len:
                if (!CheckArity(call.Function, argumentTypes.Length, 1, 1, diagnostics, path))
                {
                    return RuleValueType.Number;
                }

                if (argumentTypes[0] is not (RuleValueType.String or RuleValueType.List or RuleValueType.Unknown))
                {
                    AddError(diagnostics, path, $"Function 'len' requires string or list but got {argumentTypes[0]}.");
                }

                return RuleValueType.Number;

            case RuleFunctions.Lower:
            case RuleFunctions.Upper:
            case RuleFunctions.Trim:
                if (!CheckArity(call.Function, argumentTypes.Length, 1, 1, diagnostics, path))
                {
                    return RuleValueType.String;
                }

                if (argumentTypes[0] is not (RuleValueType.String or RuleValueType.Unknown))
                {
                    AddError(diagnostics, path, $"Function '{call.Function}' requires string but got {argumentTypes[0]}.");
                }

                return RuleValueType.String;

            case RuleFunctions.Contains:
            case RuleFunctions.StartsWith:
            case RuleFunctions.EndsWith:
                if (!CheckArity(call.Function, argumentTypes.Length, 2, 2, diagnostics, path))
                {
                    return RuleValueType.Bool;
                }

                RequireStringArgument(call.Function, argumentTypes[0], diagnostics, path, 0);
                RequireStringArgument(call.Function, argumentTypes[1], diagnostics, path, 1);
                return RuleValueType.Bool;

            case RuleFunctions.Abs:
                if (!CheckArity(call.Function, argumentTypes.Length, 1, 1, diagnostics, path))
                {
                    return RuleValueType.Number;
                }

                RequireNumberArgument(call.Function, argumentTypes[0], diagnostics, path, 0);
                return RuleValueType.Number;

            case RuleFunctions.Min:
            case RuleFunctions.Max:
                if (!CheckArity(call.Function, argumentTypes.Length, 2, 16, diagnostics, path))
                {
                    return RuleValueType.Number;
                }

                for (var index = 0; index < argumentTypes.Length; index++)
                {
                    RequireNumberArgument(call.Function, argumentTypes[index], diagnostics, path, index);
                }

                return RuleValueType.Number;

            case RuleFunctions.Round:
                if (!CheckArity(call.Function, argumentTypes.Length, 1, 2, diagnostics, path))
                {
                    return RuleValueType.Number;
                }

                RequireNumberArgument(call.Function, argumentTypes[0], diagnostics, path, 0);
                if (argumentTypes.Length == 2)
                {
                    RequireNumberArgument(call.Function, argumentTypes[1], diagnostics, path, 1);
                }

                return RuleValueType.Number;

            case RuleFunctions.Coalesce:
                if (!CheckArity(call.Function, argumentTypes.Length, 2, 16, diagnostics, path))
                {
                    return RuleValueType.Unknown;
                }

                var merged = RuleValueType.Null;
                foreach (var argumentType in argumentTypes)
                {
                    if (!AreCompatible(merged, argumentType))
                    {
                        AddError(diagnostics, path, $"Function 'coalesce' has incompatible argument type {argumentType}.");
                    }

                    merged = MergeBranchTypes(merged, argumentType);
                }

                return merged;

            default:
                AddError(diagnostics, path, $"Function '{call.Function}' is not supported.");
                return RuleValueType.Unknown;
        }
    }

    private static bool CheckArity(
        string function,
        int actual,
        int min,
        int max,
        List<OperationDiagnostic> diagnostics,
        string path)
    {
        if (actual < min || actual > max)
        {
            AddError(diagnostics, path, $"Function '{function}' expects between {min} and {max} arguments but got {actual}.");
            return false;
        }

        return true;
    }

    private static void RequireStringArgument(
        string function,
        RuleValueType type,
        List<OperationDiagnostic> diagnostics,
        string path,
        int index)
    {
        if (type is not (RuleValueType.String or RuleValueType.Unknown))
        {
            AddError(diagnostics, path, $"Function '{function}' argument {index} requires string but got {type}.");
        }
    }

    private static void RequireNumberArgument(
        string function,
        RuleValueType type,
        List<OperationDiagnostic> diagnostics,
        string path,
        int index)
    {
        if (type is not (RuleValueType.Number or RuleValueType.Unknown))
        {
            AddError(diagnostics, path, $"Function '{function}' argument {index} requires number but got {type}.");
        }
    }

    private static bool IsBoolLike(RuleValueType type) => type is RuleValueType.Bool or RuleValueType.Unknown;

    private static bool IsNumberLike(RuleValueType type) => type is RuleValueType.Number or RuleValueType.Unknown;

    private static bool IsOrderComparable(RuleValueType type) =>
        type is RuleValueType.Number or RuleValueType.String or RuleValueType.Null or RuleValueType.Unknown;

    private static bool AreCompatible(RuleValueType left, RuleValueType right)
    {
        if (left == RuleValueType.Unknown || right == RuleValueType.Unknown)
        {
            return true;
        }

        if (left == RuleValueType.Null || right == RuleValueType.Null)
        {
            return true;
        }

        return left == right;
    }

    private static RuleValueType MergeBranchTypes(RuleValueType left, RuleValueType right)
    {
        if (left == right)
        {
            return left;
        }

        if (left is RuleValueType.Unknown or RuleValueType.Null)
        {
            return right;
        }

        if (right is RuleValueType.Unknown or RuleValueType.Null)
        {
            return left;
        }

        return RuleValueType.Unknown;
    }

    private static void AddError(List<OperationDiagnostic> diagnostics, string path, string message) =>
        diagnostics.Add(new OperationDiagnostic(OperationErrorCodes.RuleInvalid, OperationDiagnosticSeverity.Error, path, message));
}
