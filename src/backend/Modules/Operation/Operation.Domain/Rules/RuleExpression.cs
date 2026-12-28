using System.Text.Json;
using System.Text.RegularExpressions;
using LowCodePlatform.Operation.Contracts;

namespace LowCodePlatform.Operation.Domain.Rules;

/// <summary>Allowed binary/unary operators of the restricted rule expression language.</summary>
public static class RuleOperators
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
    public const string Coalesce = "coalesce";

    public static readonly IReadOnlySet<string> BinaryOperators = new HashSet<string>(StringComparer.Ordinal)
    {
        And, Or, Eq, Ne, Gt, Gte, Lt, Lte, Add, Sub, Mul, Div, Mod, In, NotIn, Coalesce
    };
}

/// <summary>Whitelisted pure functions. No IO, network, reflection or dynamic code is ever allowed.</summary>
public static class RuleFunctions
{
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

    public static readonly IReadOnlySet<string> Allowed = new HashSet<string>(StringComparer.Ordinal)
    {
        Len, Lower, Upper, Trim, Contains, StartsWith, EndsWith, Abs, Min, Max, Round, Coalesce
    };
}

/// <summary>Allowed server context references. Client input can never inject these names.</summary>
public static class RuleContextFields
{
    public const string PrincipalId = "principal_id";
    public const string ActiveDepartmentId = "active_department_id";
    public const string CorrelationId = "correlation_id";
    public const string Source = "source";
    public const string TargetRecordId = "target_record_id";
    public const string TargetEntityId = "target_entity_id";
    public const string ExpectedVersion = "expected_version";

    public static readonly IReadOnlySet<string> Allowed = new HashSet<string>(StringComparer.Ordinal)
    {
        PrincipalId, ActiveDepartmentId, CorrelationId, Source, TargetRecordId, TargetEntityId, ExpectedVersion
    };
}

/// <summary>Restricted typed expression AST node.</summary>
public abstract record RuleExpression;

/// <summary>Literal value: null, bool, decimal, string or a list of those scalar values.</summary>
public sealed record LiteralExpression(object? Value) : RuleExpression;

public sealed record FieldRefExpression(string FieldId) : RuleExpression;

public sealed record InputRefExpression(string Path) : RuleExpression;

public sealed record ContextRefExpression(string Name) : RuleExpression;

public sealed record UnaryExpression(string Operator, RuleExpression Operand) : RuleExpression;

public sealed record BinaryExpression(string Operator, RuleExpression Left, RuleExpression Right) : RuleExpression;

public sealed record ConditionalExpression(RuleExpression Condition, RuleExpression Then, RuleExpression Else) : RuleExpression;

public sealed record FunctionCallExpression(string Function, IReadOnlyList<RuleExpression> Arguments) : RuleExpression;

/// <summary>
/// Strict JSON AST parser. Only the restricted JSON AST is accepted; arbitrary expression strings
/// are never parsed or compiled.
/// </summary>
public static class RuleExpressionParser
{
    private static readonly Regex FieldIdRegex = new("^[a-z][a-z0-9_]{0,149}$", RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex InputPathRegex = new(@"^[A-Za-z_][A-Za-z0-9_]*(\.[A-Za-z_][A-Za-z0-9_]*)*$", RegexOptions.Compiled | RegexOptions.CultureInvariant);

    public static RuleExpression Parse(JsonElement element) => ParseInternal(element, 1, "$");

    public static RuleExpression Parse(string json)
    {
        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(json);
        }
        catch (JsonException exception)
        {
            throw new OperationException(
                OperationErrorCodes.RuleInvalid,
                $"Expression is not valid JSON: {exception.Message}",
                innerException: exception);
        }

        using (document)
        {
            return Parse(document.RootElement);
        }
    }

    private static RuleExpression ParseInternal(JsonElement element, int depth, string path)
    {
        if (depth > OperationContractConstants.MaxExpressionDepth)
        {
            throw OperationException.RuleInvalid($"Expression nesting exceeds maximum depth {OperationContractConstants.MaxExpressionDepth}.", path);
        }

        if (element.ValueKind != JsonValueKind.Object)
        {
            throw OperationException.RuleInvalid("Expression node must be a JSON object.", path);
        }

        var kind = RequireString(element, "kind", path);
        return kind switch
        {
            "literal" => ParseLiteral(element, path),
            "field_ref" => ParseFieldRef(element, path),
            "input_ref" => ParseInputRef(element, path),
            "context_ref" => ParseContextRef(element, path),
            "unary" => ParseUnary(element, depth, path),
            "binary" => ParseBinary(element, depth, path),
            "conditional" => ParseConditional(element, depth, path),
            "call" => ParseCall(element, depth, path),
            _ => throw OperationException.RuleInvalid($"Unknown expression kind '{kind}'.", path)
        };
    }

    private static LiteralExpression ParseLiteral(JsonElement element, string path)
    {
        EnsureAllowedProperties(element, path, "kind", "value");
        if (!element.TryGetProperty("value", out var value))
        {
            throw OperationException.RuleInvalid("Literal expression requires 'value'.", path);
        }

        return new LiteralExpression(ParseLiteralValue(value, path));
    }

    private static object? ParseLiteralValue(JsonElement value, string path)
    {
        switch (value.ValueKind)
        {
            case JsonValueKind.Null:
                return null;
            case JsonValueKind.True:
                return true;
            case JsonValueKind.False:
                return false;
            case JsonValueKind.String:
                return value.GetString();
            case JsonValueKind.Number:
                if (!value.TryGetDecimal(out var decimalValue))
                {
                    throw OperationException.RuleInvalid("Numeric literal must be a decimal value.", path);
                }

                return decimalValue;
            case JsonValueKind.Array:
                var items = new List<object?>();
                foreach (var item in value.EnumerateArray())
                {
                    if (item.ValueKind is JsonValueKind.Object or JsonValueKind.Array)
                    {
                        throw OperationException.RuleInvalid("Literal list items must be scalar values.", path);
                    }

                    items.Add(ParseLiteralValue(item, path));
                }

                return items;
            default:
                throw OperationException.RuleInvalid("Unsupported literal value kind.", path);
        }
    }

    private static FieldRefExpression ParseFieldRef(JsonElement element, string path)
    {
        EnsureAllowedProperties(element, path, "kind", "field");
        var field = RequireString(element, "field", path);
        if (!FieldIdRegex.IsMatch(field))
        {
            throw OperationException.RuleInvalid($"Invalid field reference '{field}'.", path);
        }

        return new FieldRefExpression(field);
    }

    private static InputRefExpression ParseInputRef(JsonElement element, string path)
    {
        EnsureAllowedProperties(element, path, "kind", "path");
        var inputPath = RequireString(element, "path", path);
        if (!InputPathRegex.IsMatch(inputPath))
        {
            throw OperationException.RuleInvalid($"Invalid input reference path '{inputPath}'.", path);
        }

        return new InputRefExpression(inputPath);
    }

    private static ContextRefExpression ParseContextRef(JsonElement element, string path)
    {
        EnsureAllowedProperties(element, path, "kind", "name");
        var name = RequireString(element, "name", path);
        if (!RuleContextFields.Allowed.Contains(name))
        {
            throw OperationException.RuleInvalid($"Context reference '{name}' is not allowed.", path);
        }

        return new ContextRefExpression(name);
    }

    private static UnaryExpression ParseUnary(JsonElement element, int depth, string path)
    {
        EnsureAllowedProperties(element, path, "kind", "op", "operand");
        var op = RequireString(element, "op", path);
        if (!string.Equals(op, RuleOperators.Not, StringComparison.Ordinal))
        {
            throw OperationException.RuleInvalid($"Unsupported unary operator '{op}'.", path);
        }

        if (!element.TryGetProperty("operand", out var operand))
        {
            throw OperationException.RuleInvalid("Unary expression requires 'operand'.", path);
        }

        return new UnaryExpression(op, ParseInternal(operand, depth + 1, path + ".operand"));
    }

    private static BinaryExpression ParseBinary(JsonElement element, int depth, string path)
    {
        EnsureAllowedProperties(element, path, "kind", "op", "left", "right");
        var op = RequireString(element, "op", path);
        if (!RuleOperators.BinaryOperators.Contains(op))
        {
            throw OperationException.RuleInvalid($"Unsupported binary operator '{op}'.", path);
        }

        if (!element.TryGetProperty("left", out var left) || !element.TryGetProperty("right", out var right))
        {
            throw OperationException.RuleInvalid("Binary expression requires 'left' and 'right'.", path);
        }

        return new BinaryExpression(
            op,
            ParseInternal(left, depth + 1, path + ".left"),
            ParseInternal(right, depth + 1, path + ".right"));
    }

    private static ConditionalExpression ParseConditional(JsonElement element, int depth, string path)
    {
        EnsureAllowedProperties(element, path, "kind", "condition", "then", "else");
        if (!element.TryGetProperty("condition", out var condition)
            || !element.TryGetProperty("then", out var then)
            || !element.TryGetProperty("else", out var otherwise))
        {
            throw OperationException.RuleInvalid("Conditional expression requires 'condition', 'then' and 'else'.", path);
        }

        return new ConditionalExpression(
            ParseInternal(condition, depth + 1, path + ".condition"),
            ParseInternal(then, depth + 1, path + ".then"),
            ParseInternal(otherwise, depth + 1, path + ".else"));
    }

    private static FunctionCallExpression ParseCall(JsonElement element, int depth, string path)
    {
        EnsureAllowedProperties(element, path, "kind", "function", "args");
        var function = RequireString(element, "function", path);
        if (!RuleFunctions.Allowed.Contains(function))
        {
            throw OperationException.RuleInvalid($"Function '{function}' is not in the whitelist.", path);
        }

        if (!element.TryGetProperty("args", out var argsElement) || argsElement.ValueKind != JsonValueKind.Array)
        {
            throw OperationException.RuleInvalid("Function call requires an 'args' array.", path);
        }

        var args = new List<RuleExpression>();
        var index = 0;
        foreach (var arg in argsElement.EnumerateArray())
        {
            args.Add(ParseInternal(arg, depth + 1, $"{path}.args[{index}]"));
            index++;
        }

        if (args.Count == 0)
        {
            throw OperationException.RuleInvalid("Function call requires at least one argument.", path);
        }

        return new FunctionCallExpression(function, args);
    }

    private static string RequireString(JsonElement element, string propertyName, string path)
    {
        if (!element.TryGetProperty(propertyName, out var property) || property.ValueKind != JsonValueKind.String)
        {
            throw OperationException.RuleInvalid($"Expression property '{propertyName}' must be a string.", path);
        }

        var value = property.GetString();
        if (string.IsNullOrWhiteSpace(value))
        {
            throw OperationException.RuleInvalid($"Expression property '{propertyName}' must not be empty.", path);
        }

        return value;
    }

    private static void EnsureAllowedProperties(JsonElement element, string path, params string[] allowed)
    {
        foreach (var property in element.EnumerateObject())
        {
            if (!allowed.Contains(property.Name, StringComparer.Ordinal))
            {
                throw OperationException.RuleInvalid($"Unknown expression property '{property.Name}'.", path);
            }
        }
    }
}
