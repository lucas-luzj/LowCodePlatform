using System.Text.Json;
using LowCodePlatform.Expressions.Contracts;
using LowCodePlatform.Expressions.Engine.Parsing;

namespace LowCodePlatform.Expressions.Engine.Typing;

/// <summary>
/// Operation 1.0.0 static type checker migrated into the shared Engine. Diagnostics retain the
/// original OPERATION_RULE_INVALID code, paths and text for compatibility.
/// </summary>
public sealed class LegacyOperationV1TypeChecker
{
    public ExpressionTypeCheckResult Check(
        ExpressionNode expression,
        IExpressionTypeEnvironment environment)
    {
        ArgumentNullException.ThrowIfNull(expression);
        ArgumentNullException.ThrowIfNull(environment);
        var diagnostics = new List<ExpressionDiagnostic>();
        var resultType = CheckNode(expression, environment, diagnostics, "$");
        return new ExpressionTypeCheckResult(
            diagnostics.Count == 0,
            new ExpressionTypeDescriptor(resultType),
            diagnostics);
    }

    private static ExpressionValueKind CheckNode(
        ExpressionNode expression,
        IExpressionTypeEnvironment environment,
        List<ExpressionDiagnostic> diagnostics,
        string path)
    {
        switch (expression)
        {
            case LiteralExpressionNode literal:
                return CheckLiteral(literal.Value, diagnostics, path);

            case FieldReferenceExpressionNode field:
                return environment.TryGetFieldType(field.FieldId, out var fieldType)
                    ? fieldType?.Kind ?? ExpressionValueKind.Unknown
                    : ExpressionValueKind.Unknown;

            case FieldPathReferenceExpressionNode fieldPath:
                return environment.TryGetFieldPathType(fieldPath.RelationshipPath, fieldPath.FieldId, out var fieldPathType)
                    ? fieldPathType?.Kind ?? ExpressionValueKind.Unknown
                    : ExpressionValueKind.Unknown;

            case AggregateReferenceExpressionNode aggregate:
                return environment.TryGetAggregateType(
                        aggregate.Function,
                        aggregate.RelationshipId,
                        aggregate.FieldId,
                        out var aggregateType)
                    ? aggregateType?.Kind ?? ExpressionValueKind.Unknown
                    : ExpressionValueKind.Unknown;

            case InputReferenceExpressionNode input:
                return environment.TryGetInputType(input.Path, out var inputType)
                    ? inputType?.Kind ?? ExpressionValueKind.Unknown
                    : ExpressionValueKind.Unknown;

            case LegacyContextReferenceExpressionNode context:
                return environment.TryGetContextType(context.Name, out var contextType)
                    ? contextType?.Kind ?? ExpressionValueKind.Unknown
                    : ExpressionValueKind.Unknown;

            case UnaryExpressionNode unary:
            {
                var operandType = CheckNode(unary.Operand, environment, diagnostics, path + ".operand");
                if (!IsBoolLike(operandType))
                {
                    AddError(diagnostics, path, $"Operator '{unary.Operator}' requires bool operand but got {Format(operandType)}.");
                }

                return ExpressionValueKind.Boolean;
            }

            case BinaryExpressionNode binary:
                return CheckBinary(binary, environment, diagnostics, path);

            case ConditionalExpressionNode conditional:
            {
                var conditionType = CheckNode(conditional.Condition, environment, diagnostics, path + ".condition");
                if (!IsBoolLike(conditionType))
                {
                    AddError(diagnostics, path, $"Conditional condition must be bool but got {Format(conditionType)}.");
                }

                var thenType = CheckNode(conditional.Then, environment, diagnostics, path + ".then");
                var elseType = CheckNode(conditional.Else, environment, diagnostics, path + ".else");
                if (!AreCompatible(thenType, elseType))
                {
                    AddError(diagnostics, path, $"Conditional branches have incompatible types {Format(thenType)} and {Format(elseType)}.");
                }

                return MergeBranchTypes(thenType, elseType);
            }

            case FunctionCallExpressionNode call:
                return CheckCall(call, environment, diagnostics, path);

            default:
                AddError(diagnostics, path, "Unknown expression node.");
                return ExpressionValueKind.Unknown;
        }
    }

    private static ExpressionValueKind CheckLiteral(
        JsonElement literal,
        List<ExpressionDiagnostic> diagnostics,
        string path)
    {
        if (ContainsBinaryFloatingPointMarker(literal))
        {
            AddError(diagnostics, path, "Binary floating-point literals are not allowed; use decimal numbers.");
            return ExpressionValueKind.Unknown;
        }

        return literal.ValueKind switch
        {
            JsonValueKind.Null => ExpressionValueKind.Null,
            JsonValueKind.True or JsonValueKind.False => ExpressionValueKind.Boolean,
            JsonValueKind.Number when literal.TryGetDecimal(out _) => ExpressionValueKind.Number,
            JsonValueKind.String => ExpressionValueKind.String,
            JsonValueKind.Array => ExpressionValueKind.List,
            JsonValueKind.Object => ExpressionValueKind.Unknown,
            _ => ExpressionValueKind.Unknown
        };
    }

    private static bool ContainsBinaryFloatingPointMarker(JsonElement value)
    {
        if (value.ValueKind == JsonValueKind.Object)
        {
            if (value.TryGetProperty("$binaryFloatingPoint", out var marker)
                && marker.ValueKind == JsonValueKind.True)
            {
                return true;
            }

            return value.EnumerateObject().Any(property => ContainsBinaryFloatingPointMarker(property.Value));
        }

        return value.ValueKind == JsonValueKind.Array
            && value.EnumerateArray().Any(ContainsBinaryFloatingPointMarker);
    }

    private static ExpressionValueKind CheckBinary(
        BinaryExpressionNode binary,
        IExpressionTypeEnvironment environment,
        List<ExpressionDiagnostic> diagnostics,
        string path)
    {
        var left = CheckNode(binary.Left, environment, diagnostics, path + ".left");
        var right = CheckNode(binary.Right, environment, diagnostics, path + ".right");

        switch (binary.Operator)
        {
            case LegacyOperationV1Catalog.And:
            case LegacyOperationV1Catalog.Or:
                if (!IsBoolLike(left))
                    AddError(diagnostics, path, $"Operator '{binary.Operator}' requires bool left operand but got {Format(left)}.");
                if (!IsBoolLike(right))
                    AddError(diagnostics, path, $"Operator '{binary.Operator}' requires bool right operand but got {Format(right)}.");
                return ExpressionValueKind.Boolean;

            case LegacyOperationV1Catalog.Eq:
            case LegacyOperationV1Catalog.Ne:
                if (!AreCompatible(left, right))
                    AddError(diagnostics, path, $"Operator '{binary.Operator}' cannot compare {Format(left)} with {Format(right)}.");
                return ExpressionValueKind.Boolean;

            case LegacyOperationV1Catalog.Gt:
            case LegacyOperationV1Catalog.Gte:
            case LegacyOperationV1Catalog.Lt:
            case LegacyOperationV1Catalog.Lte:
                if (!IsOrderComparable(left) || !IsOrderComparable(right))
                {
                    AddError(diagnostics, path, $"Operator '{binary.Operator}' cannot compare {Format(left)} with {Format(right)}.");
                }
                else if (left != ExpressionValueKind.Unknown && right != ExpressionValueKind.Unknown
                    && left != ExpressionValueKind.Null && right != ExpressionValueKind.Null && left != right)
                {
                    AddError(diagnostics, path, $"Operator '{binary.Operator}' cannot compare {Format(left)} with {Format(right)}.");
                }
                return ExpressionValueKind.Boolean;

            case LegacyOperationV1Catalog.Add:
            case LegacyOperationV1Catalog.Sub:
            case LegacyOperationV1Catalog.Mul:
            case LegacyOperationV1Catalog.Div:
            case LegacyOperationV1Catalog.Mod:
                if (!IsNumberLike(left) || !IsNumberLike(right))
                    AddError(diagnostics, path, $"Operator '{binary.Operator}' requires number operands but got {Format(left)} and {Format(right)}.");
                return ExpressionValueKind.Number;

            case LegacyOperationV1Catalog.In:
            case LegacyOperationV1Catalog.NotIn:
                if (right is not (ExpressionValueKind.List or ExpressionValueKind.Unknown or ExpressionValueKind.Null))
                    AddError(diagnostics, path, $"Operator '{binary.Operator}' requires a list right operand but got {Format(right)}.");
                return ExpressionValueKind.Boolean;

            case LegacyOperationV1Catalog.CoalesceOperator:
                if (!AreCompatible(left, right))
                    AddError(diagnostics, path, $"Operator 'coalesce' has incompatible operand types {Format(left)} and {Format(right)}.");
                if (left == ExpressionValueKind.Unknown) return ExpressionValueKind.Unknown;
                return left == ExpressionValueKind.Null ? right : left;

            default:
                AddError(diagnostics, path, $"Unsupported binary operator '{binary.Operator}'.");
                return ExpressionValueKind.Unknown;
        }
    }

    private static ExpressionValueKind CheckCall(
        FunctionCallExpressionNode call,
        IExpressionTypeEnvironment environment,
        List<ExpressionDiagnostic> diagnostics,
        string path)
    {
        if (!LegacyOperationV1Catalog.Functions.Contains(call.Function))
        {
            AddError(diagnostics, path, $"Function '{call.Function}' is not in the whitelist.");
            return ExpressionValueKind.Unknown;
        }

        var argumentTypes = call.Arguments
            .Select((argument, index) => CheckNode(argument, environment, diagnostics, $"{path}.args[{index}]"))
            .ToArray();

        switch (call.Function)
        {
            case LegacyOperationV1Catalog.Len:
                if (!CheckArity(call.Function, argumentTypes.Length, 1, 1, diagnostics, path))
                    return ExpressionValueKind.Number;
                if (argumentTypes[0] is not (ExpressionValueKind.String or ExpressionValueKind.List or ExpressionValueKind.Unknown))
                    AddError(diagnostics, path, $"Function 'len' requires string or list but got {Format(argumentTypes[0])}.");
                return ExpressionValueKind.Number;

            case LegacyOperationV1Catalog.Lower:
            case LegacyOperationV1Catalog.Upper:
            case LegacyOperationV1Catalog.Trim:
                if (!CheckArity(call.Function, argumentTypes.Length, 1, 1, diagnostics, path))
                    return ExpressionValueKind.String;
                if (argumentTypes[0] is not (ExpressionValueKind.String or ExpressionValueKind.Unknown))
                    AddError(diagnostics, path, $"Function '{call.Function}' requires string but got {Format(argumentTypes[0])}.");
                return ExpressionValueKind.String;

            case LegacyOperationV1Catalog.Contains:
            case LegacyOperationV1Catalog.StartsWith:
            case LegacyOperationV1Catalog.EndsWith:
                if (!CheckArity(call.Function, argumentTypes.Length, 2, 2, diagnostics, path))
                    return ExpressionValueKind.Boolean;
                RequireStringArgument(call.Function, argumentTypes[0], diagnostics, path, 0);
                RequireStringArgument(call.Function, argumentTypes[1], diagnostics, path, 1);
                return ExpressionValueKind.Boolean;

            case LegacyOperationV1Catalog.Abs:
                if (!CheckArity(call.Function, argumentTypes.Length, 1, 1, diagnostics, path))
                    return ExpressionValueKind.Number;
                RequireNumberArgument(call.Function, argumentTypes[0], diagnostics, path, 0);
                return ExpressionValueKind.Number;

            case LegacyOperationV1Catalog.Min:
            case LegacyOperationV1Catalog.Max:
                if (!CheckArity(call.Function, argumentTypes.Length, 2, 16, diagnostics, path))
                    return ExpressionValueKind.Number;
                for (var index = 0; index < argumentTypes.Length; index++)
                    RequireNumberArgument(call.Function, argumentTypes[index], diagnostics, path, index);
                return ExpressionValueKind.Number;

            case LegacyOperationV1Catalog.Round:
                if (!CheckArity(call.Function, argumentTypes.Length, 1, 2, diagnostics, path))
                    return ExpressionValueKind.Number;
                RequireNumberArgument(call.Function, argumentTypes[0], diagnostics, path, 0);
                if (argumentTypes.Length == 2)
                    RequireNumberArgument(call.Function, argumentTypes[1], diagnostics, path, 1);
                return ExpressionValueKind.Number;

            case LegacyOperationV1Catalog.Coalesce:
                if (!CheckArity(call.Function, argumentTypes.Length, 2, 16, diagnostics, path))
                    return ExpressionValueKind.Unknown;
                var merged = ExpressionValueKind.Null;
                foreach (var argumentType in argumentTypes)
                {
                    if (!AreCompatible(merged, argumentType))
                        AddError(diagnostics, path, $"Function 'coalesce' has incompatible argument type {Format(argumentType)}.");
                    merged = MergeBranchTypes(merged, argumentType);
                }
                return merged;

            default:
                AddError(diagnostics, path, $"Function '{call.Function}' is not supported.");
                return ExpressionValueKind.Unknown;
        }
    }

    private static bool CheckArity(
        string function,
        int actual,
        int min,
        int max,
        List<ExpressionDiagnostic> diagnostics,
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
        ExpressionValueKind type,
        List<ExpressionDiagnostic> diagnostics,
        string path,
        int index)
    {
        if (type is not (ExpressionValueKind.String or ExpressionValueKind.Unknown))
            AddError(diagnostics, path, $"Function '{function}' argument {index} requires string but got {Format(type)}.");
    }

    private static void RequireNumberArgument(
        string function,
        ExpressionValueKind type,
        List<ExpressionDiagnostic> diagnostics,
        string path,
        int index)
    {
        if (type is not (ExpressionValueKind.Number or ExpressionValueKind.Unknown))
            AddError(diagnostics, path, $"Function '{function}' argument {index} requires number but got {Format(type)}.");
    }

    private static bool IsBoolLike(ExpressionValueKind type) =>
        type is ExpressionValueKind.Boolean or ExpressionValueKind.Unknown;

    private static bool IsNumberLike(ExpressionValueKind type) =>
        type is ExpressionValueKind.Number or ExpressionValueKind.Unknown;

    private static bool IsOrderComparable(ExpressionValueKind type) =>
        type is ExpressionValueKind.Number or ExpressionValueKind.String or ExpressionValueKind.Null or ExpressionValueKind.Unknown;

    private static bool AreCompatible(ExpressionValueKind left, ExpressionValueKind right)
    {
        if (left == ExpressionValueKind.Unknown || right == ExpressionValueKind.Unknown) return true;
        if (left == ExpressionValueKind.Null || right == ExpressionValueKind.Null) return true;
        return left == right;
    }

    private static ExpressionValueKind MergeBranchTypes(ExpressionValueKind left, ExpressionValueKind right)
    {
        if (left == right) return left;
        if (left is ExpressionValueKind.Unknown or ExpressionValueKind.Null) return right;
        if (right is ExpressionValueKind.Unknown or ExpressionValueKind.Null) return left;
        return ExpressionValueKind.Unknown;
    }

    private static string Format(ExpressionValueKind type) => type switch
    {
        ExpressionValueKind.Boolean => "Bool",
        ExpressionValueKind.Number => "Number",
        ExpressionValueKind.String => "String",
        ExpressionValueKind.Null => "Null",
        ExpressionValueKind.List => "List",
        _ => "Unknown"
    };

    private static void AddError(
        List<ExpressionDiagnostic> diagnostics,
        string path,
        string message) =>
        diagnostics.Add(new ExpressionDiagnostic(
            "OPERATION_RULE_INVALID",
            message,
            path));
}
