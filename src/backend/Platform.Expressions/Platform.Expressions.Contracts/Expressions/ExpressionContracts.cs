using System.Text.Json;

namespace LowCodePlatform.Expressions.Contracts;

/// <summary>
/// Selects the compatibility contract used to parse and evaluate an expression.
/// OperationV1 remains compatible with published Operation/BEP/Workflow definitions;
/// ComputedFieldV2 is the strict, request-context-free REM-001 dialect.
/// </summary>
public enum ExpressionDialect
{
    OperationV1,
    ComputedFieldV2
}

/// <summary>Business computation mode. Query and Stored are represented for explicit rejection.</summary>
public enum ComputedFieldMode
{
    Display,
    Query,
    Business,
    Stored
}

/// <summary>Shared value kinds used by static typing and evaluation.</summary>
public enum ExpressionValueKind
{
    Unknown,
    Missing,
    Null,
    Boolean,
    Integer,
    Decimal,
    Number,
    String,
    Date,
    DateTime,
    Uuid,
    Enum,
    Reference,
    Money,
    Quantity,
    List,
    Any
}

/// <summary>Registry-controlled null behavior for deterministic functions.</summary>
public enum ExpressionNullSemantics
{
    Propagate,
    Skip,
    Coalesce
}

/// <summary>Allowed aggregate operators in the frozen ComputationExpressionV2 contract.</summary>
public enum ExpressionAggregateFunction
{
    Count,
    Sum,
    Min,
    Max,
    Average
}

/// <summary>
/// A value type descriptor. Currency, unit, precision and scale are populated from the
/// published field definition; expression text must never invent these properties.
/// </summary>
public sealed record ExpressionTypeDescriptor(
    ExpressionValueKind Kind,
    string? Currency = null,
    string? Unit = null,
    int? Precision = null,
    int? Scale = null,
    ExpressionTypeDescriptor? ElementType = null)
{
    public static ExpressionTypeDescriptor Unknown { get; } = new(ExpressionValueKind.Unknown);
    public static ExpressionTypeDescriptor Any { get; } = new(ExpressionValueKind.Any);
    public static ExpressionTypeDescriptor Null { get; } = new(ExpressionValueKind.Null);
    public static ExpressionTypeDescriptor Boolean { get; } = new(ExpressionValueKind.Boolean);
    public static ExpressionTypeDescriptor Integer { get; } = new(ExpressionValueKind.Integer);
    public static ExpressionTypeDescriptor Decimal { get; } = new(ExpressionValueKind.Decimal);
    public static ExpressionTypeDescriptor Number { get; } = new(ExpressionValueKind.Number);
    public static ExpressionTypeDescriptor String { get; } = new(ExpressionValueKind.String);
}

/// <summary>Base type for the closed expression AST understood by the shared engine.</summary>
public abstract record ExpressionNode;

/// <summary>JSON scalar or scalar-list literal. Decimal precision is checked by the Engine.</summary>
public sealed record LiteralExpressionNode(JsonElement Value) : ExpressionNode;

/// <summary>Reference to a field on the current record.</summary>
public sealed record FieldReferenceExpressionNode(string FieldId) : ExpressionNode;

/// <summary>Reference to a field through a finite, explicit relationship path.</summary>
public sealed record FieldPathReferenceExpressionNode(
    string FieldId,
    IReadOnlyList<string> RelationshipPath) : ExpressionNode;

/// <summary>Reference to an approved relationship aggregate.</summary>
public sealed record AggregateReferenceExpressionNode(
    ExpressionAggregateFunction Function,
    string RelationshipId,
    string? FieldId = null,
    ExpressionNode? Filter = null) : ExpressionNode;

/// <summary>Reference to a validated input path.</summary>
public sealed record InputReferenceExpressionNode(string Path) : ExpressionNode;

/// <summary>Legacy OperationV1 request-context reference. Forbidden in ComputedFieldV2.</summary>
public sealed record LegacyContextReferenceExpressionNode(string Name) : ExpressionNode;

/// <summary>Unary operation; the frozen V2 contract currently permits only not.</summary>
public sealed record UnaryExpressionNode(string Operator, ExpressionNode Operand) : ExpressionNode;

/// <summary>Binary operation. Operator validity is dialect- and mode-specific.</summary>
public sealed record BinaryExpressionNode(
    string Operator,
    ExpressionNode Left,
    ExpressionNode Right) : ExpressionNode;

/// <summary>Conditional expression with true/false branches.</summary>
public sealed record ConditionalExpressionNode(
    ExpressionNode Condition,
    ExpressionNode Then,
    ExpressionNode Else) : ExpressionNode;

/// <summary>Call to a function that must exist in the versioned Function Registry.</summary>
public sealed record FunctionCallExpressionNode(
    string Function,
    IReadOnlyList<ExpressionNode> Arguments) : ExpressionNode;

/// <summary>
/// Parse-time limits. ComputedFieldV2 values are the frozen REM-CF-004 budget limits.
/// V1 callers must retain their existing Operation rule budget separately.
/// </summary>
public sealed record ExpressionParseOptions(
    ExpressionDialect Dialect,
    ComputedFieldMode? Mode,
    int MaxDepth,
    int MaxNodes,
    int MaxRelationshipPathLength = 8,
    int MaxLiteralListItems = 256)
{
    public static ExpressionParseOptions ForComputedField(ComputedFieldMode mode) =>
        new(
            ExpressionDialect.ComputedFieldV2,
            mode,
            MaxDepth: 16,
            MaxNodes: 128,
            MaxRelationshipPathLength: 8,
            MaxLiteralListItems: 256);
}

/// <summary>Frozen dependency graph limits from REM-CF-004.</summary>
public sealed record ExpressionDependencyBudget(
    int MaxDependencyDepth,
    int MaxDependencyNodes,
    int MaxFanout,
    int MaxExpressionDepth,
    int MaxExpressionNodes)
{
    public static ExpressionDependencyBudget ComputedFieldV2 { get; } =
        new(8, 64, 32, 16, 128);
}

/// <summary>
/// One published computed-field definition supplied to the pure dependency graph builder.
/// The AST must already have been parsed using the frozen ComputedFieldV2 profile.
/// </summary>
public sealed record ExpressionDependencyDefinition(
    string FieldId,
    ComputedFieldMode Mode,
    ExpressionNode Expression,
    int ExpressionVersion = 2);

/// <summary>One computed node in the immutable dependency graph artifact.</summary>
public sealed record ExpressionDependencyGraphNode(
    string FieldId,
    ComputedFieldMode Mode,
    IReadOnlyList<string> Dependencies,
    int ExpressionVersion);

/// <summary>
/// Published dependency graph artifact. The schema version and budget are explicit so Definition
/// can persist the exact validated graph alongside the expression/engine semantic versions.
/// </summary>
public sealed record ExpressionDependencyGraph(
    string SchemaVersion,
    string RootFieldId,
    IReadOnlyList<ExpressionDependencyGraphNode> Nodes,
    ExpressionDependencyBudget Budget,
    bool Acyclic,
    IReadOnlyList<string> TopologicalOrder,
    string EngineSemanticVersion);

/// <summary>
/// Resolves relationship-scoped references from a published Definition snapshot to canonical
/// field identifiers used by REM-CF-004. Implementations must not query or bypass authorization;
/// the builder invokes this only against the immutable snapshot supplied by its caller.
/// </summary>
public interface IExpressionDependencyReferenceResolver
{
    bool TryResolveFieldPath(
        IReadOnlyList<string> relationshipPath,
        string fieldId,
        out string dependencyFieldId);

    bool TryResolveAggregate(
        ExpressionAggregateFunction function,
        string relationshipId,
        string? fieldId,
        out IReadOnlyList<string> dependencyFieldIds);
}

/// <summary>Versioned signature metadata for a deterministic function.</summary>
public sealed record ExpressionFunctionParameter(
    string Name,
    ExpressionTypeDescriptor Type,
    bool Optional = false);

public sealed record ExpressionFunctionDefinition(
    string Name,
    int Version,
    IReadOnlyList<ExpressionFunctionParameter> Parameters,
    ExpressionTypeDescriptor ReturnType,
    bool Deterministic,
    ExpressionNullSemantics NullSemantics,
    IReadOnlySet<ComputedFieldMode> ModeAllowlist,
    string IntroducedIn,
    string? DeprecatedIn = null,
    string? Description = null);

/// <summary>Read-only view of the single authoritative versioned function registry.</summary>
public interface IExpressionFunctionRegistry
{
    int RegistryVersion { get; }

    bool TryGet(string name, out ExpressionFunctionDefinition? definition);

    IReadOnlyCollection<ExpressionFunctionDefinition> GetAll();
}

/// <summary>Diagnostic produced by parser/type-checker/evaluator; never includes field values.</summary>
public sealed record ExpressionDiagnostic(
    string Code,
    string Message,
    string Path);

/// <summary>Typed result of static expression validation.</summary>
public sealed record ExpressionTypeCheckResult(
    bool IsValid,
    ExpressionTypeDescriptor ResultType,
    IReadOnlyList<ExpressionDiagnostic> Diagnostics);

/// <summary>Runtime value contract for the shared evaluator.</summary>
public abstract record ExpressionValue
{
    private ExpressionValue()
    {
    }

    public sealed record MissingValue : ExpressionValue;
    public sealed record NullValue : ExpressionValue;
    public sealed record BooleanValue(bool Value) : ExpressionValue;
    public sealed record IntegerValue(long Value) : ExpressionValue;
    public sealed record DecimalValue(decimal Value) : ExpressionValue;
    public sealed record StringValue(string Value) : ExpressionValue;
    public sealed record DateValue(DateOnly Value) : ExpressionValue;
    public sealed record DateTimeValue(DateTimeOffset Value) : ExpressionValue;
    public sealed record UuidValue(Guid Value) : ExpressionValue;
    public sealed record EnumValue(string Value) : ExpressionValue;
    public sealed record ReferenceValue(Guid Value) : ExpressionValue;
    public sealed record MoneyValue(decimal Amount, string Currency) : ExpressionValue;
    public sealed record QuantityValue(decimal Value, string Unit) : ExpressionValue;
    public sealed record ListValue(IReadOnlyList<ExpressionValue> Items) : ExpressionValue;
    public sealed record UnknownValue : ExpressionValue;
}

/// <summary>
/// Runtime input is created by a trusted module after authorization. Engine has no dependency
/// on A3, storage, HTTP, clock or other infrastructure and cannot fetch additional field values.
/// </summary>
public sealed record ExpressionEvaluationContext(
    IReadOnlyDictionary<string, ExpressionValue> Fields,
    IReadOnlyDictionary<string, ExpressionValue> Inputs,
    string? ExplicitTimeZoneId = null,
    IReadOnlyDictionary<string, ExpressionValue>? LegacyContext = null,
    ComputedFieldMode? ComputationMode = null,
    IReadOnlyDictionary<string, ExpressionValue>? AggregateValues = null);

/// <summary>Common parser contract shared by Operation legacy adapters and ComputedFieldV2 consumers.</summary>
public interface IExpressionParser
{
    ExpressionNode Parse(JsonElement json, ExpressionParseOptions options);
}

/// <summary>
/// Published, version-pinned type metadata needed by the Engine. Implementations are read-only
/// snapshots; the Engine never loads definitions, relationship metadata or policies itself.
/// </summary>
public interface IExpressionTypeEnvironment
{
    bool TryGetFieldType(string fieldId, out ExpressionTypeDescriptor? type);

    bool TryGetFieldPathType(
        IReadOnlyList<string> relationshipPath,
        string fieldId,
        out ExpressionTypeDescriptor? type);

    bool TryGetAggregateType(
        ExpressionAggregateFunction function,
        string relationshipId,
        string? fieldId,
        out ExpressionTypeDescriptor? type);

    bool TryGetInputType(string path, out ExpressionTypeDescriptor? type);

    bool TryGetContextType(string name, out ExpressionTypeDescriptor? type);
}

/// <summary>Common static type-checking contract. Metadata comes from a published definition snapshot.</summary>
public interface IExpressionTypeChecker
{
    ExpressionTypeCheckResult Check(
        ExpressionNode expression,
        IExpressionTypeEnvironment typeEnvironment,
        IExpressionFunctionRegistry functions,
        ExpressionParseOptions options);
}

/// <summary>Common evaluator contract. All external data and authorization are supplied by the caller.</summary>
public interface IExpressionEvaluator
{
    ExpressionValue Evaluate(
        ExpressionNode expression,
        ExpressionEvaluationContext context,
        IExpressionFunctionRegistry functions,
        ExpressionEvaluationBudget budget);
}

/// <summary>Runtime execution budgets; caller must select the policy for the dialect and mode.</summary>
public sealed record ExpressionEvaluationBudget(
    int MaxSteps,
    TimeSpan MaxDuration,
    int MaxDepth,
    int MaxNodes);
