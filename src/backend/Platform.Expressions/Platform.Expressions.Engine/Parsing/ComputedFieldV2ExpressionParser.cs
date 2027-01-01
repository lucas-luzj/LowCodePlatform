using System.Text.Json;
using System.Text.RegularExpressions;
using LowCodePlatform.Expressions.Contracts;

namespace LowCodePlatform.Expressions.Engine.Parsing;

/// <summary>
/// Strict parser for the R1 ComputationExpressionV2 AST. It deliberately does not parse
/// arbitrary source text, does not accept context_ref, and does not perform I/O or authorization.
/// </summary>
public sealed class ComputedFieldV2ExpressionParser : IExpressionParser
{
    private static readonly Regex FieldIdPattern = new(
        "^[a-z][a-z0-9_]{0,149}$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex RelationshipIdPattern = new(
        "^[A-Za-z][A-Za-z0-9_-]{0,149}$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex InputPathPattern = new(
        "^[A-Za-z_][A-Za-z0-9_]*(\\.[A-Za-z_][A-Za-z0-9_]*)*$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex FunctionNamePattern = new(
        "^[a-z][a-z0-9_]{0,63}$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly HashSet<string> BinaryOperators = new(StringComparer.Ordinal)
    {
        "eq", "ne", "gt", "gte", "lt", "lte", "and", "or",
        "add", "sub", "mul", "div", "mod", "concat", "in", "contains"
    };

    public ExpressionNode Parse(JsonElement json, ExpressionParseOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        ValidateOptions(options);

        if (options.Dialect != ExpressionDialect.ComputedFieldV2)
        {
            throw Invalid(
                ExpressionParseDiagnosticCodes.DialectUnavailable,
                "The requested expression dialect is not implemented by this parser.",
                "$");
        }

        if (options.Mode is null)
        {
            throw Invalid(
                ExpressionParseDiagnosticCodes.InvalidExpression,
                "A computation mode is required.",
                "$");
        }

        if (options.Mode is ComputedFieldMode.Query or ComputedFieldMode.Stored)
        {
            throw Invalid(
                ExpressionParseDiagnosticCodes.UnsupportedMode,
                "The requested computation mode is not enabled in the current release.",
                "$");
        }

        var state = new ParseState(options);
        return ParseNode(json, state, "$", depth: 1);
    }

    private static ExpressionNode ParseNode(JsonElement element, ParseState state, string path, int depth)
    {
        state.Visit(path, depth);
        if (element.ValueKind != JsonValueKind.Object)
        {
            throw Invalid(ExpressionParseDiagnosticCodes.InvalidExpression, "Expression node must be an object.", path);
        }

        EnsureUniqueProperties(element, path);
        var kind = RequiredString(element, "kind", path);
        return kind switch
        {
            "literal" => ParseLiteral(element, state, path),
            "field_ref" => ParseFieldReference(element, path),
            "field_path_ref" => ParseFieldPathReference(element, state, path),
            "aggregate_ref" => ParseAggregateReference(element, state, path, depth),
            "input_ref" => ParseInputReference(element, path),
            "unary" => ParseUnary(element, state, path, depth),
            "binary" => ParseBinary(element, state, path, depth),
            "call" => ParseFunctionCall(element, state, path, depth),
            "conditional" => ParseConditional(element, state, path, depth),
            _ => throw Invalid(
                ExpressionParseDiagnosticCodes.InvalidExpression,
                "Expression node kind is not allowed by ComputedFieldV2.",
                path)
        };
    }

    private static LiteralExpressionNode ParseLiteral(JsonElement element, ParseState state, string path)
    {
        EnsureAllowedProperties(element, path, "kind", "value");
        if (!element.TryGetProperty("value", out var value))
        {
            throw Invalid(ExpressionParseDiagnosticCodes.InvalidExpression, "Literal node requires a value.", path);
        }

        if (value.ValueKind == JsonValueKind.Array)
        {
            var items = value.EnumerateArray().ToArray();
            if (items.Length > state.Options.MaxLiteralListItems)
            {
                throw Invalid(
                    ExpressionParseDiagnosticCodes.BudgetExceeded,
                    "Literal list exceeds the configured item budget.",
                    path);
            }

            if (items.Any(static item => item.ValueKind is JsonValueKind.Object or JsonValueKind.Array))
            {
                throw Invalid(ExpressionParseDiagnosticCodes.InvalidExpression, "Literal lists must contain scalar values.", path);
            }
        }
        else if (value.ValueKind is not (JsonValueKind.Null
                 or JsonValueKind.True
                 or JsonValueKind.False
                 or JsonValueKind.Number
                 or JsonValueKind.String))
        {
            throw Invalid(ExpressionParseDiagnosticCodes.InvalidExpression, "Literal value kind is not supported.", path);
        }

        return new LiteralExpressionNode(value.Clone());
    }

    private static FieldReferenceExpressionNode ParseFieldReference(JsonElement element, string path)
    {
        EnsureAllowedProperties(element, path, "kind", "field");
        var field = RequiredString(element, "field", path);
        if (!FieldIdPattern.IsMatch(field))
        {
            throw Invalid(ExpressionParseDiagnosticCodes.InvalidExpression, "Field identifier is invalid.", path);
        }

        return new FieldReferenceExpressionNode(field);
    }

    private static FieldPathReferenceExpressionNode ParseFieldPathReference(JsonElement element, ParseState state, string path)
    {
        EnsureAllowedProperties(element, path, "kind", "field", "relationship_path");
        var field = RequiredString(element, "field", path);
        if (!FieldIdPattern.IsMatch(field))
        {
            throw Invalid(ExpressionParseDiagnosticCodes.InvalidExpression, "Field identifier is invalid.", path);
        }

        var relationshipPath = new List<string>();
        if (element.TryGetProperty("relationship_path", out var pathElement))
        {
            if (pathElement.ValueKind != JsonValueKind.Array)
            {
                throw Invalid(ExpressionParseDiagnosticCodes.InvalidExpression, "Relationship path must be an array.", path);
            }

            foreach (var item in pathElement.EnumerateArray())
            {
                if (relationshipPath.Count >= state.Options.MaxRelationshipPathLength)
                {
                    throw Invalid(
                        ExpressionParseDiagnosticCodes.BudgetExceeded,
                        "Relationship path exceeds the configured path budget.",
                        path);
                }

                if (item.ValueKind != JsonValueKind.String
                    || !RelationshipIdPattern.IsMatch(item.GetString() ?? string.Empty))
                {
                    throw Invalid(ExpressionParseDiagnosticCodes.InvalidExpression, "Relationship identifier is invalid.", path);
                }

                relationshipPath.Add(item.GetString()!);
            }

            if (relationshipPath.Count == 0)
            {
                throw Invalid(ExpressionParseDiagnosticCodes.InvalidExpression, "Relationship path cannot be empty.", path);
            }
        }

        return new FieldPathReferenceExpressionNode(field, relationshipPath);
    }

    private static AggregateReferenceExpressionNode ParseAggregateReference(
        JsonElement element,
        ParseState state,
        string path,
        int depth)
    {
        EnsureAllowedProperties(element, path, "kind", "function", "relationship_id", "field", "filter");
        if (state.Options.Mode != ComputedFieldMode.Display)
        {
            throw Invalid(
                ExpressionParseDiagnosticCodes.UnsupportedMode,
                "Aggregate references are only available to display computations in this release.",
                path);
        }

        var function = RequiredString(element, "function", path);
        var aggregateFunction = function switch
        {
            "count" => ExpressionAggregateFunction.Count,
            "sum" => ExpressionAggregateFunction.Sum,
            "min" => ExpressionAggregateFunction.Min,
            "max" => ExpressionAggregateFunction.Max,
            "avg" => ExpressionAggregateFunction.Average,
            _ => throw Invalid(ExpressionParseDiagnosticCodes.InvalidExpression, "Aggregate function is not allowed.", path)
        };

        var relationshipId = RequiredString(element, "relationship_id", path);
        if (!RelationshipIdPattern.IsMatch(relationshipId))
        {
            throw Invalid(ExpressionParseDiagnosticCodes.InvalidExpression, "Relationship identifier is invalid.", path);
        }

        string? field = null;
        if (element.TryGetProperty("field", out var fieldElement))
        {
            if (fieldElement.ValueKind != JsonValueKind.String)
            {
                throw Invalid(ExpressionParseDiagnosticCodes.InvalidExpression, "Aggregate field must be a string.", path);
            }

            field = fieldElement.GetString();
            if (!FieldIdPattern.IsMatch(field ?? string.Empty))
            {
                throw Invalid(ExpressionParseDiagnosticCodes.InvalidExpression, "Aggregate field identifier is invalid.", path);
            }
        }

        ExpressionNode? filter = null;
        if (element.TryGetProperty("filter", out var filterElement))
        {
            filter = ParseNode(filterElement, state, path + ".filter", depth + 1);
        }

        return new AggregateReferenceExpressionNode(aggregateFunction, relationshipId, field, filter);
    }

    private static InputReferenceExpressionNode ParseInputReference(JsonElement element, string path)
    {
        EnsureAllowedProperties(element, path, "kind", "path");
        var inputPath = RequiredString(element, "path", path);
        if (!InputPathPattern.IsMatch(inputPath))
        {
            throw Invalid(ExpressionParseDiagnosticCodes.InvalidExpression, "Input path is invalid.", path);
        }

        return new InputReferenceExpressionNode(inputPath);
    }

    private static UnaryExpressionNode ParseUnary(JsonElement element, ParseState state, string path, int depth)
    {
        EnsureAllowedProperties(element, path, "kind", "op", "operand");
        var op = RequiredString(element, "op", path);
        if (!string.Equals(op, "not", StringComparison.Ordinal))
        {
            throw Invalid(ExpressionParseDiagnosticCodes.InvalidExpression, "Unary operator is not allowed.", path);
        }

        var operand = RequiredProperty(element, "operand", path);
        return new UnaryExpressionNode(op, ParseNode(operand, state, path + ".operand", depth + 1));
    }

    private static BinaryExpressionNode ParseBinary(JsonElement element, ParseState state, string path, int depth)
    {
        EnsureAllowedProperties(element, path, "kind", "op", "left", "right");
        var op = RequiredString(element, "op", path);
        if (!BinaryOperators.Contains(op))
        {
            throw Invalid(ExpressionParseDiagnosticCodes.InvalidExpression, "Binary operator is not allowed.", path);
        }

        var left = ParseNode(RequiredProperty(element, "left", path), state, path + ".left", depth + 1);
        var right = ParseNode(RequiredProperty(element, "right", path), state, path + ".right", depth + 1);
        return new BinaryExpressionNode(op, left, right);
    }

    private static FunctionCallExpressionNode ParseFunctionCall(JsonElement element, ParseState state, string path, int depth)
    {
        EnsureAllowedProperties(element, path, "kind", "function", "args");
        var name = RequiredString(element, "function", path);
        if (!FunctionNamePattern.IsMatch(name))
        {
            throw Invalid(ExpressionParseDiagnosticCodes.InvalidExpression, "Function identifier is invalid.", path);
        }

        var argsElement = RequiredProperty(element, "args", path);
        if (argsElement.ValueKind != JsonValueKind.Array)
        {
            throw Invalid(ExpressionParseDiagnosticCodes.InvalidExpression, "Function arguments must be an array.", path);
        }

        var argElements = argsElement.EnumerateArray().ToArray();
        if (argElements.Length is < 1 or > 16)
        {
            throw Invalid(ExpressionParseDiagnosticCodes.InvalidExpression, "Function argument count is outside the allowed range.", path);
        }

        var arguments = new List<ExpressionNode>(argElements.Length);
        for (var i = 0; i < argElements.Length; i++)
        {
            arguments.Add(ParseNode(argElements[i], state, $"{path}.args[{i}]", depth + 1));
        }

        return new FunctionCallExpressionNode(name, arguments);
    }

    private static ConditionalExpressionNode ParseConditional(JsonElement element, ParseState state, string path, int depth)
    {
        EnsureAllowedProperties(element, path, "kind", "condition", "then", "else");
        var condition = ParseNode(RequiredProperty(element, "condition", path), state, path + ".condition", depth + 1);
        var then = ParseNode(RequiredProperty(element, "then", path), state, path + ".then", depth + 1);
        var otherwise = ParseNode(RequiredProperty(element, "else", path), state, path + ".else", depth + 1);
        return new ConditionalExpressionNode(condition, then, otherwise);
    }

    private static JsonElement RequiredProperty(JsonElement element, string name, string path)
    {
        if (!element.TryGetProperty(name, out var property))
        {
            throw Invalid(ExpressionParseDiagnosticCodes.InvalidExpression, "Required expression property is missing.", path);
        }

        return property;
    }

    private static string RequiredString(JsonElement element, string name, string path)
    {
        var property = RequiredProperty(element, name, path);
        if (property.ValueKind != JsonValueKind.String)
        {
            throw Invalid(ExpressionParseDiagnosticCodes.InvalidExpression, "Required expression property must be a string.", path);
        }

        return property.GetString() ?? string.Empty;
    }

    private static void EnsureAllowedProperties(JsonElement element, string path, params string[] allowed)
    {
        EnsureUniqueProperties(element, path);
        var allowedSet = new HashSet<string>(allowed, StringComparer.Ordinal);
        foreach (var property in element.EnumerateObject())
        {
            if (!allowedSet.Contains(property.Name))
            {
                throw Invalid(ExpressionParseDiagnosticCodes.InvalidExpression, "Expression node contains an unknown property.", path);
            }
        }
    }

    private static void EnsureUniqueProperties(JsonElement element, string path)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var property in element.EnumerateObject())
        {
            if (!seen.Add(property.Name))
            {
                throw Invalid(
                    ExpressionParseDiagnosticCodes.InvalidExpression,
                    "Expression node contains a duplicate property.",
                    path);
            }
        }
    }

    private static void ValidateOptions(ExpressionParseOptions options)
    {
        if (options.MaxDepth is < 1 or > 16
            || options.MaxNodes is < 1 or > 128
            || options.MaxRelationshipPathLength is < 1 or > 8
            || options.MaxLiteralListItems is < 0 or > 256)
        {
            throw Invalid(
                ExpressionParseDiagnosticCodes.BudgetExceeded,
                "Parser options exceed the frozen ComputedFieldV2 limits.",
                "$");
        }
    }

    private static ExpressionParseException Invalid(string code, string message, string path) =>
        new(code, message, path);

    private sealed class ParseState(ExpressionParseOptions options)
    {
        public ExpressionParseOptions Options { get; } = options;

        private int _nodesVisited;

        public void Visit(string path, int depth)
        {
            if (depth > Options.MaxDepth)
            {
                throw Invalid(
                    ExpressionParseDiagnosticCodes.BudgetExceeded,
                    "Expression depth exceeds the configured limit.",
                    path);
            }

            _nodesVisited++;
            if (_nodesVisited > Options.MaxNodes)
            {
                throw Invalid(
                    ExpressionParseDiagnosticCodes.BudgetExceeded,
                    "Expression node count exceeds the configured limit.",
                    path);
            }
        }
    }
}
