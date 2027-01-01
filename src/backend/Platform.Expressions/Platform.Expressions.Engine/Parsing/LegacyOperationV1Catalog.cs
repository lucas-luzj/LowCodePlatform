namespace LowCodePlatform.Expressions.Engine.Parsing;

/// <summary>
/// Operation expression 1.0.0 compatibility allowlists. This is the single implementation
/// source used by the Engine parser and the Operation.Domain compatibility facade.
/// </summary>
public static class LegacyOperationV1Catalog
{
    public const string And = "and";
    public const string Or = "or";
    public const string Not = "not";
    public const string Eq = "eq";
    public const string Ne = "ne";
    public const string Gt = "gt";
    public const string Gte = "gte";
    public const string Lt = "lt";
    public const string Lte = "lte";
    public const string Add = "add";
    public const string Sub = "sub";
    public const string Mul = "mul";
    public const string Div = "div";
    public const string Mod = "mod";
    public const string In = "in";
    public const string NotIn = "not_in";
    public const string CoalesceOperator = "coalesce";

    public static IReadOnlySet<string> BinaryOperators { get; } = new HashSet<string>(StringComparer.Ordinal)
    {
        And, Or, Eq, Ne, Gt, Gte, Lt, Lte, Add, Sub, Mul, Div, Mod, In, NotIn, CoalesceOperator
    };

    public const string Len = "len";
    public const string Lower = "lower";
    public const string Upper = "upper";
    public const string Trim = "trim";
    public const string Contains = "contains";
    public const string StartsWith = "starts_with";
    public const string EndsWith = "ends_with";
    public const string Abs = "abs";
    public const string Min = "min";
    public const string Max = "max";
    public const string Round = "round";
    public const string Coalesce = "coalesce";

    public static IReadOnlySet<string> Functions { get; } = new HashSet<string>(StringComparer.Ordinal)
    {
        Len, Lower, Upper, Trim, Contains, StartsWith, EndsWith, Abs, Min, Max, Round, Coalesce
    };

    public const string PrincipalId = "principal_id";
    public const string ActiveDepartmentId = "active_department_id";
    public const string CorrelationId = "correlation_id";
    public const string Source = "source";
    public const string TargetRecordId = "target_record_id";
    public const string TargetEntityId = "target_entity_id";
    public const string ExpectedVersion = "expected_version";

    public static IReadOnlySet<string> ContextFields { get; } = new HashSet<string>(StringComparer.Ordinal)
    {
        PrincipalId, ActiveDepartmentId, CorrelationId, Source, TargetRecordId, TargetEntityId, ExpectedVersion
    };
}
