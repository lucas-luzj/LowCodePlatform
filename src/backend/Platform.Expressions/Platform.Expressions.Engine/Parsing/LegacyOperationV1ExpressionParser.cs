using System.Text.Json;
using System.Text.RegularExpressions;
using LowCodePlatform.Expressions.Contracts;

namespace LowCodePlatform.Expressions.Engine.Parsing;

/// <summary>
/// The Operation expression 1.0.0 parser moved to the shared Engine. It intentionally preserves
/// the original operation dialect (including context_ref, not_in and binary coalesce); ComputedFieldV2
/// remains a separate strict dialect and does not inherit these permissions.
/// </summary>
public sealed class LegacyOperationV1ExpressionParser
{
    private static readonly Regex FieldIdRegex = new(
        "^[a-z][a-z0-9_]{0,149}$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex InputPathRegex = new(
        "^[A-Za-z_][A-Za-z0-9_]*(\\.[A-Za-z_][A-Za-z0-9_]*)*$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    public ExpressionNode Parse(JsonElement element, int maxDepth)
    {
        if (maxDepth < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(maxDepth));
        }

        return ParseNode(element, 1, maxDepth, "$");
    }

    private static ExpressionNode ParseNode(JsonElement element, int depth, int maxDepth, string path)
    {
        if (depth > maxDepth)
        {
            throw Invalid($"Expression nesting exceeds maximum depth {maxDepth}.", path);
        }

        if (element.ValueKind != JsonValueKind.Object)
        {
            throw Invalid("Expression node must be a JSON object.", path);
        }

        var kind = RequireString(element, "kind", path);
        return kind switch
        {
            "literal" => ParseLiteral(element, path),
            "field_ref" => ParseFieldReference(element, path),
            "input_ref" => ParseInputReference(element, path),
            "context_ref" => ParseContextReference(element, path),
            "unary" => ParseUnary(element, depth, maxDepth, path),
            "binary" => ParseBinary(element, depth, maxDepth, path),
            "conditional" => ParseConditional(element, depth, maxDepth, path),
            "call" => ParseCall(element, depth, maxDepth, path),
            _ => throw Invalid($"Unknown expression kind '{kind}'.", path)
        };
    }

    private static LiteralExpressionNode ParseLiteral(JsonElement element, string path)
    {
        EnsureAllowedProperties(element, path, "kind", "value");
        if (!element.TryGetProperty("value", out var value))
        {
            throw Invalid("Literal expression requires 'value'.", path);
        }

        ValidateLiteralValue(value, path);
        return new LiteralExpressionNode(value.Clone());
    }

    private static void ValidateLiteralValue(JsonElement value, string path)
    {
        switch (value.ValueKind)
        {
            case JsonValueKind.Null:
            case JsonValueKind.True:
            case JsonValueKind.False:
            case JsonValueKind.String:
                return;
            case JsonValueKind.Number:
                if (!value.TryGetDecimal(out _))
                {
                    throw Invalid("Numeric literal must be a decimal value.", path);
                }

                return;
            case JsonValueKind.Array:
                foreach (var item in value.EnumerateArray())
                {
                    if (item.ValueKind is JsonValueKind.Object or JsonValueKind.Array)
                    {
                        throw Invalid("Literal list items must be scalar values.", path);
                    }

                    ValidateLiteralValue(item, path);
                }

                return;
            default:
                throw Invalid("Unsupported literal value kind.", path);
        }
    }

    private static FieldReferenceExpressionNode ParseFieldReference(JsonElement element, string path)
    {
        EnsureAllowedProperties(element, path, "kind", "field");
        var fieldId = RequireString(element, "field", path);
        if (!FieldIdRegex.IsMatch(fieldId))
        {
            throw Invalid($"Invalid field reference '{fieldId}'.", path);
        }

        return new FieldReferenceExpressionNode(fieldId);
    }

    private static InputReferenceExpressionNode ParseInputReference(JsonElement element, string path)
    {
        EnsureAllowedProperties(element, path, "kind", "path");
        var inputPath = RequireString(element, "path", path);
        if (!InputPathRegex.IsMatch(inputPath))
        {
            throw Invalid($"Invalid input reference path '{inputPath}'.", path);
        }

        return new InputReferenceExpressionNode(inputPath);
    }

    private static LegacyContextReferenceExpressionNode ParseContextReference(JsonElement element, string path)
    {
        EnsureAllowedProperties(element, path, "kind", "name");
        var name = RequireString(element, "name", path);
        if (!LegacyOperationV1Catalog.ContextFields.Contains(name))
        {
            throw Invalid($"Context reference '{name}' is not allowed.", path);
        }

        return new LegacyContextReferenceExpressionNode(name);
    }

    private static UnaryExpressionNode ParseUnary(JsonElement element, int depth, int maxDepth, string path)
    {
        EnsureAllowedProperties(element, path, "kind", "op", "operand");
        var op = RequireString(element, "op", path);
        if (!string.Equals(op, LegacyOperationV1Catalog.Not, StringComparison.Ordinal))
        {
            throw Invalid($"Unsupported unary operator '{op}'.", path);
        }

        if (!element.TryGetProperty("operand", out var operand))
        {
            throw Invalid("Unary expression requires 'operand'.", path);
        }

        return new UnaryExpressionNode(op, ParseNode(operand, depth + 1, maxDepth, path + ".operand"));
    }

    private static BinaryExpressionNode ParseBinary(JsonElement element, int depth, int maxDepth, string path)
    {
        EnsureAllowedProperties(element, path, "kind", "op", "left", "right");
        var op = RequireString(element, "op", path);
        if (!LegacyOperationV1Catalog.BinaryOperators.Contains(op))
        {
            throw Invalid($"Unsupported binary operator '{op}'.", path);
        }

        if (!element.TryGetProperty("left", out var left) || !element.TryGetProperty("right", out var right))
        {
            throw Invalid("Binary expression requires 'left' and 'right'.", path);
        }

        return new BinaryExpressionNode(
            op,
            ParseNode(left, depth + 1, maxDepth, path + ".left"),
            ParseNode(right, depth + 1, maxDepth, path + ".right"));
    }

    private static ConditionalExpressionNode ParseConditional(JsonElement element, int depth, int maxDepth, string path)
    {
        EnsureAllowedProperties(element, path, "kind", "condition", "then", "else");
        if (!element.TryGetProperty("condition", out var condition)
            || !element.TryGetProperty("then", out var then)
            || !element.TryGetProperty("else", out var otherwise))
        {
            throw Invalid("Conditional expression requires 'condition', 'then' and 'else'.", path);
        }

        return new ConditionalExpressionNode(
            ParseNode(condition, depth + 1, maxDepth, path + ".condition"),
            ParseNode(then, depth + 1, maxDepth, path + ".then"),
            ParseNode(otherwise, depth + 1, maxDepth, path + ".else"));
    }

    private static FunctionCallExpressionNode ParseCall(JsonElement element, int depth, int maxDepth, string path)
    {
        EnsureAllowedProperties(element, path, "kind", "function", "args");
        var function = RequireString(element, "function", path);
        if (!LegacyOperationV1Catalog.Functions.Contains(function))
        {
            throw Invalid($"Function '{function}' is not in the whitelist.", path);
        }

        if (!element.TryGetProperty("args", out var argsElement) || argsElement.ValueKind != JsonValueKind.Array)
        {
            throw Invalid("Function call requires an 'args' array.", path);
        }

        var arguments = new List<ExpressionNode>();
        var index = 0;
        foreach (var argument in argsElement.EnumerateArray())
        {
            arguments.Add(ParseNode(argument, depth + 1, maxDepth, $"{path}.args[{index}]"));
            index++;
        }

        if (arguments.Count == 0)
        {
            throw Invalid("Function call requires at least one argument.", path);
        }

        return new FunctionCallExpressionNode(function, arguments);
    }

    private static string RequireString(JsonElement element, string propertyName, string path)
    {
        if (!element.TryGetProperty(propertyName, out var property) || property.ValueKind != JsonValueKind.String)
        {
            throw Invalid($"Expression property '{propertyName}' must be a string.", path);
        }

        var value = property.GetString();
        if (string.IsNullOrWhiteSpace(value))
        {
            throw Invalid($"Expression property '{propertyName}' must not be empty.", path);
        }

        return value;
    }

    private static void EnsureAllowedProperties(JsonElement element, string path, params string[] allowed)
    {
        foreach (var property in element.EnumerateObject())
        {
            if (!allowed.Contains(property.Name, StringComparer.Ordinal))
            {
                throw Invalid($"Unknown expression property '{property.Name}'.", path);
            }
        }
    }

    private static ExpressionParseException Invalid(string message, string path) =>
        new(ExpressionParseDiagnosticCodes.InvalidExpression, message, path);
}
