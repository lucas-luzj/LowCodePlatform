using LowCodePlatform.Operation.Contracts;
using LowCodePlatform.Expressions.Contracts;
using LowCodePlatform.Expressions.Engine.Typing;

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
        if (Context.TryGetValue(name, out var type)) return type;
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

/// <summary>Operation 1.0.0 compatibility facade; all rule type checking is implemented in the shared Engine.</summary>
public static class RuleTypeChecker
{
    private static readonly LegacyOperationV1TypeChecker Checker = new();

    public static RuleTypeCheckResult Check(RuleExpression expression, RuleTypeEnvironment? environment = null)
    {
        ArgumentNullException.ThrowIfNull(expression);
        var effectiveEnvironment = environment ?? RuleTypeEnvironment.Default;
        var engineExpression = RuleExpressionParser.ToExpressionNodeForTypeCheck(expression);
        var result = Checker.Check(engineExpression, new TypeEnvironmentAdapter(effectiveEnvironment));
        return new RuleTypeCheckResult(
            ToRuleValueType(result.ResultType.Kind),
            result.Diagnostics.Select(diagnostic => new OperationDiagnostic(
                OperationErrorCodes.RuleInvalid,
                OperationDiagnosticSeverity.Error,
                diagnostic.Path,
                diagnostic.Message)).ToArray());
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

    private static RuleValueType ToRuleValueType(ExpressionValueKind kind) => kind switch
    {
        ExpressionValueKind.Null => RuleValueType.Null,
        ExpressionValueKind.Boolean => RuleValueType.Bool,
        ExpressionValueKind.Number => RuleValueType.Number,
        ExpressionValueKind.String => RuleValueType.String,
        ExpressionValueKind.List => RuleValueType.List,
        _ => RuleValueType.Unknown
    };

    private static ExpressionTypeDescriptor ToExpressionType(RuleValueType type) =>
        new(type switch
        {
            RuleValueType.Null => ExpressionValueKind.Null,
            RuleValueType.Bool => ExpressionValueKind.Boolean,
            RuleValueType.Number => ExpressionValueKind.Number,
            RuleValueType.String => ExpressionValueKind.String,
            RuleValueType.List => ExpressionValueKind.List,
            _ => ExpressionValueKind.Unknown
        });

    private sealed class TypeEnvironmentAdapter(RuleTypeEnvironment inner) : IExpressionTypeEnvironment
    {
        public bool TryGetFieldType(string fieldId, out ExpressionTypeDescriptor? type) =>
            TryResolve(inner.Fields, fieldId, out type);

        public bool TryGetFieldPathType(
            IReadOnlyList<string> relationshipPath,
            string fieldId,
            out ExpressionTypeDescriptor? type)
        {
            type = null;
            return false;
        }

        public bool TryGetAggregateType(
            ExpressionAggregateFunction function,
            string relationshipId,
            string? fieldId,
            out ExpressionTypeDescriptor? type)
        {
            type = null;
            return false;
        }

        public bool TryGetInputType(string path, out ExpressionTypeDescriptor? type) =>
            TryResolve(inner.Inputs, path, out type);

        public bool TryGetContextType(string name, out ExpressionTypeDescriptor? type)
        {
            type = ToExpressionType(inner.ResolveContext(name));
            return true;
        }

        private static bool TryResolve(
            IReadOnlyDictionary<string, RuleValueType> values,
            string key,
            out ExpressionTypeDescriptor? type)
        {
            if (values.TryGetValue(key, out var value))
            {
                type = ToExpressionType(value);
                return true;
            }

            type = null;
            return false;
        }
    }
}
