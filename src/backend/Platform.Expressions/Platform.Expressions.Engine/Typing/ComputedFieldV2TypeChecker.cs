using System.Text.Json;
using LowCodePlatform.Expressions.Contracts;
using LowCodePlatform.Expressions.Engine.Parsing;
using LowCodePlatform.Expressions.Engine.Traversal;

namespace LowCodePlatform.Expressions.Engine.Typing;

/// <summary>
/// Strict static type checker for the frozen ComputedFieldV2 AST. All field, relationship,
/// aggregate and input metadata is supplied by an immutable published-snapshot environment.
/// This class performs no authorization, I/O, implicit conversion or data lookup.
/// </summary>
public sealed class ComputedFieldV2TypeChecker : IExpressionTypeChecker
{
    public ExpressionTypeCheckResult Check(
        ExpressionNode expression,
        IExpressionTypeEnvironment typeEnvironment,
        IExpressionFunctionRegistry functions,
        ExpressionParseOptions options)
    {
        ArgumentNullException.ThrowIfNull(expression);
        ArgumentNullException.ThrowIfNull(typeEnvironment);
        ArgumentNullException.ThrowIfNull(functions);
        ArgumentNullException.ThrowIfNull(options);

        var diagnostics = new List<ExpressionDiagnostic>();
        if (options.Dialect != ExpressionDialect.ComputedFieldV2)
        {
            AddError(diagnostics, ExpressionTypeCheckDiagnosticCodes.UnsupportedMode,
                "The requested expression dialect is not supported by the ComputedFieldV2 type checker.", "$");
            return InvalidResult(diagnostics);
        }

        if (options.Mode is not (ComputedFieldMode.Display or ComputedFieldMode.Business))
        {
            AddError(diagnostics, ExpressionTypeCheckDiagnosticCodes.UnsupportedMode,
                "The requested computation mode is not enabled.", "$");
            return InvalidResult(diagnostics);
        }

        if (options.MaxDepth is < 1 or > 16 || options.MaxNodes is < 1 or > 128
            || options.MaxRelationshipPathLength is < 1 or > 8
            || options.MaxLiteralListItems is < 0 or > 256)
        {
            AddError(diagnostics, ExpressionTypeCheckDiagnosticCodes.BudgetExceeded,
                "Expression type-checking options exceed the frozen ComputedFieldV2 limits.", "$");
            return InvalidResult(diagnostics);
        }

        try
        {
            ExpressionNodeReferenceVisitor.Visit(
                expression,
                new ExpressionNodeTraversalBudget(options.MaxDepth, options.MaxNodes));
        }
        catch (ExpressionParseException exception)
        {
            AddError(
                diagnostics,
                exception.Code == ExpressionParseDiagnosticCodes.BudgetExceeded
                    ? ExpressionTypeCheckDiagnosticCodes.BudgetExceeded
                    : ExpressionTypeCheckDiagnosticCodes.TypeMismatch,
                exception.Message,
                exception.Path);
            return InvalidResult(diagnostics);
        }

        var resultType = CheckNode(expression, typeEnvironment, functions, options, diagnostics, "$");
        return new ExpressionTypeCheckResult(
            diagnostics.Count == 0,
            diagnostics.Count == 0 ? resultType : ExpressionTypeDescriptor.Unknown,
            Array.AsReadOnly(diagnostics.ToArray()));
    }

    private static ExpressionTypeDescriptor CheckNode(
        ExpressionNode expression,
        IExpressionTypeEnvironment environment,
        IExpressionFunctionRegistry functions,
        ExpressionParseOptions options,
        List<ExpressionDiagnostic> diagnostics,
        string path)
    {
        switch (expression)
        {
            case LiteralExpressionNode literal:
                return CheckLiteral(literal.Value, options.MaxLiteralListItems, diagnostics, path);

            case FieldReferenceExpressionNode field:
                return ResolveType(
                    environment.TryGetFieldType(field.FieldId, out var fieldType) ? fieldType : null,
                    diagnostics,
                    path,
                    "Field reference");

            case FieldPathReferenceExpressionNode fieldPath:
                return ResolveType(
                    environment.TryGetFieldPathType(fieldPath.RelationshipPath, fieldPath.FieldId, out var pathType)
                        ? pathType
                        : null,
                    diagnostics,
                    path,
                    "Relationship field reference");

            case AggregateReferenceExpressionNode aggregate:
            {
                if (options.Mode != ComputedFieldMode.Display)
                {
                    AddError(diagnostics, ExpressionTypeCheckDiagnosticCodes.UnsupportedMode,
                        "Aggregate references are only available to display computations.", path);
                    return ExpressionTypeDescriptor.Unknown;
                }

                if (!Enum.IsDefined(aggregate.Function))
                {
                    AddError(diagnostics, ExpressionTypeCheckDiagnosticCodes.TypeMismatch,
                        "Aggregate function is not supported.", path);
                    return ExpressionTypeDescriptor.Unknown;
                }

                if (aggregate.Filter is not null)
                {
                    var filterType = CheckNode(
                        aggregate.Filter, environment, functions, options, diagnostics, path + ".filter");
                    RequireBoolean(filterType, diagnostics, path + ".filter", "Aggregate filter");
                }

                var resolved = environment.TryGetAggregateType(
                    aggregate.Function,
                    aggregate.RelationshipId,
                    aggregate.FieldId,
                    out var aggregateType)
                    ? aggregateType
                    : null;
                return ResolveType(resolved, diagnostics, path, "Aggregate reference");
            }

            case InputReferenceExpressionNode input:
                return ResolveType(
                    environment.TryGetInputType(input.Path, out var inputType) ? inputType : null,
                    diagnostics,
                    path,
                    "Input reference");

            case LegacyContextReferenceExpressionNode:
                AddError(diagnostics, ExpressionTypeCheckDiagnosticCodes.TypeMismatch,
                    "Request-context references are forbidden in ComputedFieldV2.", path);
                return ExpressionTypeDescriptor.Unknown;

            case UnaryExpressionNode unary:
            {
                var operand = CheckNode(
                    unary.Operand, environment, functions, options, diagnostics, path + ".operand");
                if (!string.Equals(unary.Operator, "not", StringComparison.Ordinal))
                {
                    AddError(diagnostics, ExpressionTypeCheckDiagnosticCodes.TypeMismatch,
                        "Unary operator is not supported.", path);
                    return ExpressionTypeDescriptor.Unknown;
                }

                RequireBoolean(operand, diagnostics, path + ".operand", "Unary 'not'");
                return ExpressionTypeDescriptor.Boolean;
            }

            case BinaryExpressionNode binary:
            {
                var left = CheckNode(
                    binary.Left, environment, functions, options, diagnostics, path + ".left");
                var right = CheckNode(
                    binary.Right, environment, functions, options, diagnostics, path + ".right");
                return CheckBinary(binary.Operator, left, right, diagnostics, path);
            }

            case ConditionalExpressionNode conditional:
            {
                var condition = CheckNode(
                    conditional.Condition, environment, functions, options, diagnostics, path + ".condition");
                var thenType = CheckNode(
                    conditional.Then, environment, functions, options, diagnostics, path + ".then");
                var elseType = CheckNode(
                    conditional.Else, environment, functions, options, diagnostics, path + ".else");
                RequireBoolean(condition, diagnostics, path + ".condition", "Conditional condition");

                if (!TryMerge(thenType, elseType, out var merged))
                {
                    AddError(diagnostics, ExpressionTypeCheckDiagnosticCodes.TypeMismatch,
                        "Conditional branches have incompatible result types.", path);
                    return ExpressionTypeDescriptor.Unknown;
                }

                return merged;
            }

            case FunctionCallExpressionNode call:
                return CheckFunctionCall(call, environment, functions, options, diagnostics, path);

            default:
                AddError(diagnostics, ExpressionTypeCheckDiagnosticCodes.TypeMismatch,
                    "Expression contains an unsupported AST node.", path);
                return ExpressionTypeDescriptor.Unknown;
        }
    }

    private static ExpressionTypeDescriptor CheckLiteral(
        JsonElement value,
        int maxLiteralListItems,
        List<ExpressionDiagnostic> diagnostics,
        string path)
    {
        switch (value.ValueKind)
        {
            case JsonValueKind.Null:
                return ExpressionTypeDescriptor.Null;
            case JsonValueKind.True:
            case JsonValueKind.False:
                return ExpressionTypeDescriptor.Boolean;
            case JsonValueKind.String:
                return ExpressionTypeDescriptor.String;
            case JsonValueKind.Number:
                if (!value.TryGetDecimal(out _))
                {
                    AddError(diagnostics, ExpressionTypeCheckDiagnosticCodes.TypeMismatch,
                        "Numeric literal is outside the supported decimal range.", path);
                    return ExpressionTypeDescriptor.Unknown;
                }

                return value.TryGetInt64(out _)
                    ? ExpressionTypeDescriptor.Integer
                    : ExpressionTypeDescriptor.Decimal;
            case JsonValueKind.Array:
            {
                var items = value.EnumerateArray().ToArray();
                if (items.Length > maxLiteralListItems)
                {
                    AddError(diagnostics, ExpressionTypeCheckDiagnosticCodes.BudgetExceeded,
                        "Literal list exceeds the configured item budget.", path);
                    return ExpressionTypeDescriptor.Unknown;
                }

                ExpressionTypeDescriptor? elementType = null;
                for (var index = 0; index < items.Length; index++)
                {
                    var itemType = CheckLiteral(items[index], maxLiteralListItems, diagnostics, $"{path}[{index}]");
                    if (elementType is null)
                    {
                        elementType = itemType;
                    }
                    else if (!TryMerge(elementType, itemType, out var merged))
                    {
                        AddError(diagnostics, ExpressionTypeCheckDiagnosticCodes.TypeMismatch,
                            "Literal list contains incompatible element types.", $"{path}[{index}]");
                    }
                    else
                    {
                        elementType = merged;
                    }
                }

                return new ExpressionTypeDescriptor(
                    ExpressionValueKind.List,
                    ElementType: elementType ?? ExpressionTypeDescriptor.Any);
            }
            default:
                AddError(diagnostics, ExpressionTypeCheckDiagnosticCodes.TypeMismatch,
                    "Literal value kind is not supported.", path);
                return ExpressionTypeDescriptor.Unknown;
        }
    }

    private static ExpressionTypeDescriptor ResolveType(
        ExpressionTypeDescriptor? descriptor,
        List<ExpressionDiagnostic> diagnostics,
        string path,
        string source)
    {
        if (!IsValidFieldType(descriptor))
        {
            AddError(diagnostics, ExpressionTypeCheckDiagnosticCodes.TypeMismatch,
                $"{source} has no valid published type metadata.", path);
            return ExpressionTypeDescriptor.Unknown;
        }

        return descriptor!;
    }

    private static bool IsValidFieldType(ExpressionTypeDescriptor? type)
    {
        if (type is null || type.Kind is ExpressionValueKind.Unknown
            or ExpressionValueKind.Missing or ExpressionValueKind.Null
            or ExpressionValueKind.Any)
        {
            return false;
        }

        if (type.Precision is < 1
            || type.Scale is < 0
            || (type.Precision is { } precision && type.Scale is { } scale && scale > precision)
            || (type.Scale is not null && type.Precision is null))
        {
            return false;
        }

        if (type.Kind == ExpressionValueKind.Money && string.IsNullOrWhiteSpace(type.Currency))
        {
            return false;
        }

        if (type.Kind == ExpressionValueKind.Quantity && string.IsNullOrWhiteSpace(type.Unit))
        {
            return false;
        }

        if (type.Kind == ExpressionValueKind.List && type.ElementType is null)
        {
            return false;
        }

        return type.Kind is ExpressionValueKind.Boolean
            or ExpressionValueKind.Integer
            or ExpressionValueKind.Decimal
            or ExpressionValueKind.Number
            or ExpressionValueKind.String
            or ExpressionValueKind.Date
            or ExpressionValueKind.DateTime
            or ExpressionValueKind.Uuid
            or ExpressionValueKind.Enum
            or ExpressionValueKind.Reference
            or ExpressionValueKind.Money
            or ExpressionValueKind.Quantity
            or ExpressionValueKind.List;
    }

    private static ExpressionTypeDescriptor CheckBinary(
        string op,
        ExpressionTypeDescriptor left,
        ExpressionTypeDescriptor right,
        List<ExpressionDiagnostic> diagnostics,
        string path)
    {
        switch (op)
        {
            case "and":
            case "or":
                RequireBoolean(left, diagnostics, path + ".left", $"Operator '{op}'");
                RequireBoolean(right, diagnostics, path + ".right", $"Operator '{op}'");
                return ExpressionTypeDescriptor.Boolean;

            case "eq":
            case "ne":
                if (!AreComparable(left, right))
                {
                    AddError(diagnostics, ExpressionTypeCheckDiagnosticCodes.TypeMismatch,
                        $"Operator '{op}' cannot compare the supplied types.", path);
                }
                return ExpressionTypeDescriptor.Boolean;

            case "gt":
            case "gte":
            case "lt":
            case "lte":
                if (!AreOrderComparable(left, right))
                {
                    AddError(diagnostics, ExpressionTypeCheckDiagnosticCodes.TypeMismatch,
                        $"Operator '{op}' requires compatible ordered scalar types.", path);
                }
                return ExpressionTypeDescriptor.Boolean;

            case "add":
            case "sub":
                if (TryNumericResult(left, right, out var numeric))
                {
                    return numeric;
                }
                if (left.Kind == ExpressionValueKind.Null
                    && right.Kind is ExpressionValueKind.Money or ExpressionValueKind.Quantity)
                    return right;
                if (right.Kind == ExpressionValueKind.Null
                    && left.Kind is ExpressionValueKind.Money or ExpressionValueKind.Quantity)
                    return left;
                if (left.Kind == ExpressionValueKind.Money
                    && right.Kind == ExpressionValueKind.Money
                    && SameNonEmpty(left.Currency, right.Currency))
                {
                    return MergeMoney(left, right);
                }
                if (left.Kind == ExpressionValueKind.Quantity
                    && right.Kind == ExpressionValueKind.Quantity
                    && SameNonEmpty(left.Unit, right.Unit))
                {
                    return MergeQuantity(left, right);
                }
                AddError(diagnostics, ExpressionTypeCheckDiagnosticCodes.TypeMismatch,
                    $"Operator '{op}' requires compatible numeric, same-currency money or same-unit quantity operands.", path);
                return ExpressionTypeDescriptor.Unknown;

            case "mul":
                if (TryNumericResult(left, right, out numeric))
                {
                    return numeric;
                }
                if (left.Kind == ExpressionValueKind.Null
                    && right.Kind is ExpressionValueKind.Money or ExpressionValueKind.Quantity)
                    return right;
                if (right.Kind == ExpressionValueKind.Null
                    && left.Kind is ExpressionValueKind.Money or ExpressionValueKind.Quantity)
                    return left;
                if (left.Kind == ExpressionValueKind.Money && IsNumeric(right))
                    return left;
                if (right.Kind == ExpressionValueKind.Money && IsNumeric(left))
                    return right;
                if (left.Kind == ExpressionValueKind.Quantity && IsNumeric(right))
                    return left;
                if (right.Kind == ExpressionValueKind.Quantity && IsNumeric(left))
                    return right;
                // Frozen REM-CF-001 valid_display_field vector: quantity * unit_price -> money.
                if (left.Kind == ExpressionValueKind.Quantity && right.Kind == ExpressionValueKind.Money)
                    return right;
                if (left.Kind == ExpressionValueKind.Money && right.Kind == ExpressionValueKind.Quantity)
                    return left;
                AddError(diagnostics, ExpressionTypeCheckDiagnosticCodes.TypeMismatch,
                    "Operator 'mul' requires numeric operands, a single typed operand, or quantity × money.", path);
                return ExpressionTypeDescriptor.Unknown;

            case "div":
                if (left.Kind == ExpressionValueKind.Null && right.Kind == ExpressionValueKind.Null)
                    return ExpressionTypeDescriptor.Null;
                if ((left.Kind == ExpressionValueKind.Null && IsNumeric(right))
                    || (right.Kind == ExpressionValueKind.Null && IsNumeric(left))
                    || (IsNumeric(left) && IsNumeric(right)))
                    return ExpressionTypeDescriptor.Decimal;
                if (right.Kind == ExpressionValueKind.Null
                    && left.Kind is ExpressionValueKind.Money or ExpressionValueKind.Quantity)
                    return left;
                if (left.Kind == ExpressionValueKind.Money && IsNumeric(right))
                    return left;
                if (left.Kind == ExpressionValueKind.Quantity && IsNumeric(right))
                    return left;
                AddError(diagnostics, ExpressionTypeCheckDiagnosticCodes.TypeMismatch,
                    "Operator 'div' requires numeric operands or money/quantity divided by a number.", path);
                return ExpressionTypeDescriptor.Unknown;

            case "mod":
                if (IsNumeric(left) && IsNumeric(right))
                    return left.Kind == ExpressionValueKind.Integer && right.Kind == ExpressionValueKind.Integer
                        ? ExpressionTypeDescriptor.Integer
                        : ExpressionTypeDescriptor.Decimal;
                AddError(diagnostics, ExpressionTypeCheckDiagnosticCodes.TypeMismatch,
                    "Operator 'mod' requires numeric operands.", path);
                return ExpressionTypeDescriptor.Unknown;

            case "concat":
                if (left.Kind == ExpressionValueKind.Null && right.Kind == ExpressionValueKind.Null)
                    return ExpressionTypeDescriptor.Null;
                if ((left.Kind == ExpressionValueKind.Null && right.Kind == ExpressionValueKind.String)
                    || (right.Kind == ExpressionValueKind.Null && left.Kind == ExpressionValueKind.String)
                    || (left.Kind == ExpressionValueKind.String && right.Kind == ExpressionValueKind.String))
                    return ExpressionTypeDescriptor.String;
                AddError(diagnostics, ExpressionTypeCheckDiagnosticCodes.TypeMismatch,
                    "Operator 'concat' requires string operands.", path);
                return ExpressionTypeDescriptor.Unknown;

            case "in":
                if (left.Kind == ExpressionValueKind.Null || right.Kind == ExpressionValueKind.Null)
                    return ExpressionTypeDescriptor.Boolean;
                if (right.Kind == ExpressionValueKind.List
                    && right.ElementType is not null
                    && IsAssignable(right.ElementType, left))
                    return ExpressionTypeDescriptor.Boolean;
                AddError(diagnostics, ExpressionTypeCheckDiagnosticCodes.TypeMismatch,
                    "Operator 'in' requires a value compatible with the right-hand list.", path);
                return ExpressionTypeDescriptor.Boolean;

            case "contains":
                if (left.Kind == ExpressionValueKind.Null || right.Kind == ExpressionValueKind.Null)
                    return ExpressionTypeDescriptor.Boolean;
                if (left.Kind == ExpressionValueKind.List
                    && left.ElementType is not null
                    && IsAssignable(left.ElementType, right))
                    return ExpressionTypeDescriptor.Boolean;
                AddError(diagnostics, ExpressionTypeCheckDiagnosticCodes.TypeMismatch,
                    "Operator 'contains' requires a list compatible with the right-hand value.", path);
                return ExpressionTypeDescriptor.Boolean;

            default:
                AddError(diagnostics, ExpressionTypeCheckDiagnosticCodes.TypeMismatch,
                    "Binary operator is not supported.", path);
                return ExpressionTypeDescriptor.Unknown;
        }
    }

    private static ExpressionTypeDescriptor CheckFunctionCall(
        FunctionCallExpressionNode call,
        IExpressionTypeEnvironment environment,
        IExpressionFunctionRegistry functions,
        ExpressionParseOptions options,
        List<ExpressionDiagnostic> diagnostics,
        string path)
    {
        var arguments = call.Arguments
            .Select((argument, index) => CheckNode(
                argument, environment, functions, options, diagnostics, $"{path}.args[{index}]"))
            .ToArray();

        if (functions.RegistryVersion < 1
            || !functions.TryGet(call.Function, out var definition)
            || definition is null
            || definition.Version < 1
            || definition.Parameters is null
            || definition.Parameters.Count > 16
            || definition.Parameters.Any(static parameter => parameter is null || parameter.Type is null)
            || definition.ReturnType is null)
        {
            AddError(diagnostics, ExpressionTypeCheckDiagnosticCodes.TypeMismatch,
                "Function is not present as a valid entry in the pinned function registry.", path);
            return ExpressionTypeDescriptor.Unknown;
        }

        if (!definition.Deterministic
            || !Enum.IsDefined(definition.NullSemantics)
            || definition.ModeAllowlist is null
            || !definition.ModeAllowlist.Contains(options.Mode!.Value))
        {
            AddError(diagnostics, ExpressionTypeCheckDiagnosticCodes.UnsupportedMode,
                "Function is not enabled for the requested computation mode.", path);
            return ExpressionTypeDescriptor.Unknown;
        }

        var requiredCount = definition.Parameters.Count(parameter => !parameter.Optional);
        if (arguments.Length < requiredCount || arguments.Length > definition.Parameters.Count)
        {
            AddError(diagnostics, ExpressionTypeCheckDiagnosticCodes.TypeMismatch,
                "Function argument count does not match the pinned registry signature.", path);
            return ExpressionTypeDescriptor.Unknown;
        }

        for (var index = 0; index < arguments.Length; index++)
        {
            if (!IsAssignable(definition.Parameters[index].Type, arguments[index]))
            {
                AddError(diagnostics, ExpressionTypeCheckDiagnosticCodes.TypeMismatch,
                    $"Function argument {index} has an incompatible type.", $"{path}.args[{index}]");
            }
        }

        if (definition.ReturnType.Kind == ExpressionValueKind.Any
            && definition.NullSemantics == ExpressionNullSemantics.Coalesce)
        {
            ExpressionTypeDescriptor? inferred = null;
            foreach (var argument in arguments)
            {
                if (argument.Kind is ExpressionValueKind.Null or ExpressionValueKind.Missing)
                    continue;

                if (inferred is null)
                {
                    inferred = argument;
                    continue;
                }

                if (!TryMerge(inferred, argument, out var merged))
                {
                    AddError(diagnostics, ExpressionTypeCheckDiagnosticCodes.TypeMismatch,
                        "Coalesced function arguments have incompatible result types.", path);
                    return ExpressionTypeDescriptor.Unknown;
                }

                inferred = merged;
            }

            return inferred ?? ExpressionTypeDescriptor.Null;
        }

        return definition.ReturnType;
    }

    private static bool IsAssignable(ExpressionTypeDescriptor expected, ExpressionTypeDescriptor actual)
    {
        if (expected.Kind == ExpressionValueKind.Any)
            return actual.Kind is not (ExpressionValueKind.Unknown or ExpressionValueKind.Missing);
        if (actual.Kind == ExpressionValueKind.Null)
            return true;
        if (expected.Kind == ExpressionValueKind.Number)
            return IsNumeric(actual);
        if (expected.Kind != actual.Kind)
            return false;

        return expected.Kind switch
        {
            ExpressionValueKind.Money => expected.Currency is null
                || string.Equals(expected.Currency, actual.Currency, StringComparison.Ordinal),
            ExpressionValueKind.Quantity => expected.Unit is null
                || string.Equals(expected.Unit, actual.Unit, StringComparison.Ordinal),
            ExpressionValueKind.List => expected.ElementType is not null
                && actual.ElementType is not null
                && IsAssignable(expected.ElementType, actual.ElementType),
            _ => true
        };
    }

    private static bool TryNumericResult(
        ExpressionTypeDescriptor left,
        ExpressionTypeDescriptor right,
        out ExpressionTypeDescriptor result)
    {
        if (left.Kind == ExpressionValueKind.Null && right.Kind == ExpressionValueKind.Null)
        {
            result = ExpressionTypeDescriptor.Null;
            return true;
        }
        if (left.Kind == ExpressionValueKind.Null && IsNumeric(right))
        {
            result = right;
            return true;
        }
        if (right.Kind == ExpressionValueKind.Null && IsNumeric(left))
        {
            result = left;
            return true;
        }
        if (!IsNumeric(left) || !IsNumeric(right))
        {
            result = ExpressionTypeDescriptor.Unknown;
            return false;
        }

        result = left.Kind == ExpressionValueKind.Integer && right.Kind == ExpressionValueKind.Integer
            ? ExpressionTypeDescriptor.Integer
            : ExpressionTypeDescriptor.Decimal;
        return true;
    }

    private static bool AreComparable(ExpressionTypeDescriptor left, ExpressionTypeDescriptor right)
    {
        if (left.Kind == ExpressionValueKind.Null || right.Kind == ExpressionValueKind.Null)
            return true;
        if (left.Kind == ExpressionValueKind.Any || right.Kind == ExpressionValueKind.Any)
            return true;
        if (IsNumeric(left) && IsNumeric(right))
            return true;
        if (left.Kind != right.Kind)
            return false;

        return left.Kind switch
        {
            ExpressionValueKind.Money => SameNonEmpty(left.Currency, right.Currency),
            ExpressionValueKind.Quantity => SameNonEmpty(left.Unit, right.Unit),
            ExpressionValueKind.List => left.ElementType is not null
                && right.ElementType is not null
                && AreComparable(left.ElementType, right.ElementType),
            _ => left.Kind is not (ExpressionValueKind.Unknown or ExpressionValueKind.Missing)
        };
    }

    private static bool AreOrderComparable(ExpressionTypeDescriptor left, ExpressionTypeDescriptor right)
    {
        // Null comparisons are valid and evaluate to Unknown at runtime (three-valued semantics).
        if (left.Kind == ExpressionValueKind.Null || right.Kind == ExpressionValueKind.Null)
            return true;
        if (IsNumeric(left) && IsNumeric(right))
            return true;
        if (left.Kind != right.Kind)
            return false;

        return left.Kind switch
        {
            ExpressionValueKind.String or ExpressionValueKind.Date or ExpressionValueKind.DateTime => true,
            ExpressionValueKind.Money => SameNonEmpty(left.Currency, right.Currency),
            ExpressionValueKind.Quantity => SameNonEmpty(left.Unit, right.Unit),
            _ => false
        };
    }

    private static bool TryMerge(
        ExpressionTypeDescriptor left,
        ExpressionTypeDescriptor right,
        out ExpressionTypeDescriptor merged)
    {
        if (left.Kind == ExpressionValueKind.Null)
        {
            merged = right;
            return true;
        }
        if (right.Kind == ExpressionValueKind.Null)
        {
            merged = left;
            return true;
        }
        if (left.Kind == ExpressionValueKind.Any || right.Kind == ExpressionValueKind.Any)
        {
            merged = ExpressionTypeDescriptor.Any;
            return true;
        }
        if (IsNumeric(left) && IsNumeric(right))
        {
            merged = left.Kind == ExpressionValueKind.Integer && right.Kind == ExpressionValueKind.Integer
                ? ExpressionTypeDescriptor.Integer
                : ExpressionTypeDescriptor.Decimal;
            return true;
        }
        if (left.Kind == right.Kind && AreComparable(left, right))
        {
            merged = left.Kind switch
            {
                ExpressionValueKind.Money => MergeMoney(left, right),
                ExpressionValueKind.Quantity => MergeQuantity(left, right),
                _ => left
            };
            return true;
        }

        merged = ExpressionTypeDescriptor.Unknown;
        return false;
    }

    private static ExpressionTypeDescriptor MergeMoney(
        ExpressionTypeDescriptor left,
        ExpressionTypeDescriptor right) =>
        new(
            ExpressionValueKind.Money,
            Currency: left.Currency,
            Precision: Max(left.Precision, right.Precision),
            Scale: Max(left.Scale, right.Scale));

    private static ExpressionTypeDescriptor MergeQuantity(
        ExpressionTypeDescriptor left,
        ExpressionTypeDescriptor right) =>
        new(
            ExpressionValueKind.Quantity,
            Unit: left.Unit,
            Precision: Max(left.Precision, right.Precision),
            Scale: Max(left.Scale, right.Scale));

    private static int? Max(int? left, int? right) =>
        left.HasValue && right.HasValue ? Math.Max(left.Value, right.Value) : left ?? right;

    private static bool SameNonEmpty(string? left, string? right) =>
        !string.IsNullOrWhiteSpace(left)
        && string.Equals(left, right, StringComparison.Ordinal);

    private static bool IsNumeric(ExpressionTypeDescriptor type) =>
        type.Kind is ExpressionValueKind.Integer or ExpressionValueKind.Decimal or ExpressionValueKind.Number;

    private static void RequireBoolean(
        ExpressionTypeDescriptor type,
        List<ExpressionDiagnostic> diagnostics,
        string path,
        string source)
    {
        if (type.Kind is not (ExpressionValueKind.Boolean or ExpressionValueKind.Any or ExpressionValueKind.Null))
        {
            AddError(diagnostics, ExpressionTypeCheckDiagnosticCodes.TypeMismatch,
                $"{source} requires a boolean expression.", path);
        }
    }

    private static ExpressionTypeCheckResult InvalidResult(List<ExpressionDiagnostic> diagnostics) =>
        new(false, ExpressionTypeDescriptor.Unknown, Array.AsReadOnly(diagnostics.ToArray()));

    private static void AddError(
        List<ExpressionDiagnostic> diagnostics,
        string code,
        string message,
        string path) =>
        diagnostics.Add(new ExpressionDiagnostic(code, message, path));
}

/// <summary>Stable diagnostic codes emitted by ComputedFieldV2 static validation.</summary>
public static class ExpressionTypeCheckDiagnosticCodes
{
    public const string TypeMismatch = "COMPUTED_FIELD_TYPE_MISMATCH";
    public const string UnsupportedMode = "COMPUTED_FIELD_UNSUPPORTED_MODE";
    public const string BudgetExceeded = "COMPUTED_FIELD_BUDGET_EXCEEDED";
}
