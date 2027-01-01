namespace LowCodePlatform.Expressions.Engine.Parsing;

/// <summary>
/// Internal parser diagnostic. API adapters map this to the frozen ComputedField error contract;
/// parser messages never include literal values or resolved field data.
/// </summary>
public sealed class ExpressionParseException : Exception
{
    public ExpressionParseException(string code, string message, string path)
        : base(message)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(code);
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        Code = code;
        Path = path;
    }

    public string Code { get; }

    public string Path { get; }
}

/// <summary>Parser diagnostics that are internal to the Engine, not public API error codes.</summary>
public static class ExpressionParseDiagnosticCodes
{
    public const string InvalidExpression = "EXPRESSION_PARSE_INVALID";
    public const string BudgetExceeded = "COMPUTED_FIELD_BUDGET_EXCEEDED";
    public const string UnsupportedMode = "COMPUTED_FIELD_UNSUPPORTED_MODE";
    public const string DialectUnavailable = "EXPRESSION_DIALECT_UNAVAILABLE";
}
