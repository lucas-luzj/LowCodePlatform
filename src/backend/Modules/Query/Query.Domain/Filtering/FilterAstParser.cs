using System.Text.Json;
using System.Text.RegularExpressions;
using LowCodePlatform.Query.Contracts;

namespace LowCodePlatform.Query.Domain.Filtering;

/// <summary>
/// Parses a BQM filter JSON node into a typed <see cref="FilterNode"/> AST.
/// Structural, depth, size, NULL-literal and operator-whitelist checks are enforced
/// here so that downstream SQL compilation never receives untrusted filter shapes.
/// </summary>
public sealed class FilterAstParser
{
    private const int RootDepth = 0;

    private static readonly Regex FieldIdPattern =
        new(@"^[a-z][a-z0-9_]{0,149}$", RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly HashSet<string> NullOperators =
        new(StringComparer.Ordinal) { "is_null", "is_not_null" };

    private static readonly HashSet<string> ListOperators =
        new(StringComparer.Ordinal) { "in", "not_in" };

    /// <summary>
    /// Parses an optional filter element. Null or undefined elements produce <c>null</c>.
    /// </summary>
    public FilterNode? Parse(JsonElement? filter)
    {
        if (filter is null)
        {
            return null;
        }

        var element = filter.Value;
        if (element.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null)
        {
            return null;
        }

        var state = new ParseState();
        return ParseNode(element, RootDepth, state);
    }

    /// <summary>
    /// Parses a required filter element and rejects null/undefined input.
    /// </summary>
    public FilterNode Parse(JsonElement filter)
    {
        if (filter.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null)
        {
            throw QueryException.BadRequest(
                QueryErrorCodes.QuerySchemaInvalid,
                "Filter must be a JSON object.");
        }

        return ParseNode(filter, RootDepth, new ParseState());
    }

    private static FilterNode ParseNode(JsonElement element, int depth, ParseState state)
    {
        if (element.ValueKind != JsonValueKind.Object)
        {
            throw QueryException.BadRequest(
                QueryErrorCodes.QuerySchemaInvalid,
                "Filter node must be a JSON object.");
        }

        if (!element.TryGetProperty("operator", out var operatorElement)
            || operatorElement.ValueKind != JsonValueKind.String)
        {
            throw QueryException.BadRequest(
                QueryErrorCodes.QuerySchemaInvalid,
                "Filter node must declare a string 'operator'.");
        }

        var op = operatorElement.GetString()!;
        if (QueryContractConstants.AllowedGroupOperators.Contains(op))
        {
            return ParseGroup(element, op, depth, state);
        }

        if (QueryContractConstants.AllowedFilterOperators.Contains(op))
        {
            return ParseCondition(element, op, state);
        }

        throw QueryException.BadRequest(
            QueryErrorCodes.QueryOperatorUnsupported,
            $"Filter operator '{op}' is not supported.");
    }

    private static FilterGroupNode ParseGroup(JsonElement element, string op, int depth, ParseState state)
    {
        var newDepth = depth + 1;
        if (newDepth > QueryContractConstants.MaxFilterDepth)
        {
            throw QueryException.BadRequest(
                QueryErrorCodes.QueryBudgetExceeded,
                $"Filter nesting depth exceeds the maximum of {QueryContractConstants.MaxFilterDepth}.");
        }

        EnsureOnlyProperties(element, "operator", "conditions");

        if (!element.TryGetProperty("conditions", out var conditionsElement)
            || conditionsElement.ValueKind != JsonValueKind.Array)
        {
            throw QueryException.BadRequest(
                QueryErrorCodes.QuerySchemaInvalid,
                "Filter group must declare a 'conditions' array.");
        }

        var count = conditionsElement.GetArrayLength();
        if (count == 0)
        {
            throw QueryException.BadRequest(
                QueryErrorCodes.QuerySchemaInvalid,
                "Filter group must contain at least one condition.");
        }

        if (string.Equals(op, "not", StringComparison.Ordinal) && count != 1)
        {
            throw QueryException.BadRequest(
                QueryErrorCodes.QuerySchemaInvalid,
                "Filter 'not' group must contain exactly one child node.");
        }

        var children = new List<FilterNode>(count);
        foreach (var child in conditionsElement.EnumerateArray())
        {
            children.Add(ParseNode(child, newDepth, state));
        }

        return new FilterGroupNode(op, children);
    }

    private static FilterConditionNode ParseCondition(JsonElement element, string op, ParseState state)
    {
        state.ConditionCount++;
        if (state.ConditionCount > QueryContractConstants.MaxFilterConditions)
        {
            throw QueryException.BadRequest(
                QueryErrorCodes.QueryBudgetExceeded,
                $"Filter condition count exceeds the maximum of {QueryContractConstants.MaxFilterConditions}.");
        }

        EnsureOnlyProperties(element, "field_id", "operator", "value", "values");

        if (!element.TryGetProperty("field_id", out var fieldElement)
            || fieldElement.ValueKind != JsonValueKind.String)
        {
            throw QueryException.BadRequest(
                QueryErrorCodes.QuerySchemaInvalid,
                "Filter condition must declare a string 'field_id'.");
        }

        var fieldId = fieldElement.GetString()!;
        if (!FieldIdPattern.IsMatch(fieldId))
        {
            throw QueryException.BadRequest(
                QueryErrorCodes.QuerySchemaInvalid,
                $"Filter field_id '{fieldId}' is not a valid identifier.");
        }

        var hasValue = element.TryGetProperty("value", out var valueElement)
            && valueElement.ValueKind != JsonValueKind.Undefined;
        var hasValues = element.TryGetProperty("values", out var valuesElement)
            && valuesElement.ValueKind != JsonValueKind.Undefined;

        if (NullOperators.Contains(op))
        {
            if (hasValue || hasValues)
            {
                throw QueryException.BadRequest(
                    QueryErrorCodes.QuerySchemaInvalid,
                    $"Operator '{op}' does not accept 'value' or 'values'.");
            }

            return new FilterConditionNode(fieldId, op, Value: null, Values: null);
        }

        if (ListOperators.Contains(op))
        {
            if (hasValue)
            {
                throw QueryException.BadRequest(
                    QueryErrorCodes.QuerySchemaInvalid,
                    $"Operator '{op}' must use 'values' instead of 'value'.");
            }

            if (!hasValues || valuesElement.ValueKind != JsonValueKind.Array)
            {
                throw QueryException.BadRequest(
                    QueryErrorCodes.QuerySchemaInvalid,
                    $"Operator '{op}' must declare a 'values' array.");
            }

            if (valuesElement.GetArrayLength() > QueryContractConstants.MaxInListItems)
            {
                throw QueryException.BadRequest(
                    QueryErrorCodes.QueryBudgetExceeded,
                    $"Filter operator '{op}' exceeds the maximum of {QueryContractConstants.MaxInListItems} values.");
            }

            return new FilterConditionNode(fieldId, op, Value: null, Values: ReadValues(valuesElement, op));
        }

        if (string.Equals(op, "between", StringComparison.Ordinal))
        {
            if (hasValue)
            {
                throw QueryException.BadRequest(
                    QueryErrorCodes.QuerySchemaInvalid,
                    "Operator 'between' must use 'values' instead of 'value'.");
            }

            if (!hasValues || valuesElement.ValueKind != JsonValueKind.Array)
            {
                throw QueryException.BadRequest(
                    QueryErrorCodes.QuerySchemaInvalid,
                    "Operator 'between' must declare a 'values' array.");
            }

            var items = ReadValues(valuesElement, op);
            if (items.Count != 2)
            {
                throw QueryException.BadRequest(
                    QueryErrorCodes.QuerySchemaInvalid,
                    "Operator 'between' requires exactly 2 values.");
            }

            return new FilterConditionNode(fieldId, op, Value: null, Values: items);
        }

        if (hasValues)
        {
            throw QueryException.BadRequest(
                QueryErrorCodes.QuerySchemaInvalid,
                $"Operator '{op}' must use 'value' instead of 'values'.");
        }

        if (!hasValue)
        {
            throw QueryException.BadRequest(
                QueryErrorCodes.QuerySchemaInvalid,
                $"Operator '{op}' requires a 'value'.");
        }

        if (valueElement.ValueKind == JsonValueKind.Null)
        {
            throw QueryException.BadRequest(
                QueryErrorCodes.QueryValueTypeMismatch,
                $"Operator '{op}' does not accept a null value; use 'is_null' or 'is_not_null'.");
        }

        return new FilterConditionNode(fieldId, op, valueElement.Clone(), Values: null);
    }

    private static IReadOnlyList<JsonElement> ReadValues(JsonElement array, string op)
    {
        var result = new List<JsonElement>(array.GetArrayLength());
        foreach (var item in array.EnumerateArray())
        {
            if (item.ValueKind == JsonValueKind.Null)
            {
                throw QueryException.BadRequest(
                    QueryErrorCodes.QueryValueTypeMismatch,
                    $"Operator '{op}' does not accept null list values; use 'is_null' or 'is_not_null'.");
            }

            result.Add(item.Clone());
        }

        return result;
    }

    private static void EnsureOnlyProperties(JsonElement element, params string[] allowed)
    {
        foreach (var property in element.EnumerateObject())
        {
            if (!allowed.Contains(property.Name, StringComparer.Ordinal))
            {
                throw QueryException.BadRequest(
                    QueryErrorCodes.QuerySchemaInvalid,
                    $"Unknown filter property '{property.Name}' is not allowed.");
            }
        }
    }

    private sealed class ParseState
    {
        public int ConditionCount { get; set; }
    }
}
