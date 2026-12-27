using System.Globalization;
using System.Text.Json;
using LowCodePlatform.Query.Application.Abstractions;
using LowCodePlatform.Query.Contracts;
using LowCodePlatform.Query.Domain.Filtering;

namespace LowCodePlatform.Query.Application.Compilation;

/// <summary>
/// Field-level binding consumed by <see cref="FilterSqlCompiler"/>. Adapters for list/related
/// queries (Q1/Q2) and aggregate queries (Q3) supply expressions, value conversion and parameter
/// hints; the shared compiler owns traversal, operator dispatch, LIKE escaping, money-aware
/// comparisons and strict SQL three-valued NULL semantics.
/// </summary>
internal sealed record FilterSqlFieldBinding(
    string FieldId,
    string Expression,
    string? TextExpression,
    bool IsMoney,
    string? MoneyAmountExpression,
    string? MoneyCurrencyExpression,
    string? ScalarParameterHint,
    Func<JsonElement, string, object> ConvertScalar);

internal interface IFilterSqlFieldResolver
{
    FilterSqlFieldBinding Resolve(string fieldId);
}

internal interface IFilterSqlParameterSink
{
    string Add(object value, string? dbTypeHint);
}

/// <summary>
/// Single parameterized Filter AST to SQL renderer shared by Q1/Q2 and Q3 compilers.
/// All identifiers come from the adapter after secondary whitelist validation; all user values
/// are bound through <see cref="IFilterSqlParameterSink"/>. SQL three-valued NULL semantics are
/// strict: NULL never matches eq/ne/in/not_in; only is_null/is_not_null match NULL.
/// </summary>
internal static class FilterSqlCompiler
{
    private const string LikeEscape = " ESCAPE '\\'";

    public static string Compile(
        FilterNode node,
        IFilterSqlFieldResolver resolver,
        IFilterSqlParameterSink sink)
    {
        ArgumentNullException.ThrowIfNull(node);
        ArgumentNullException.ThrowIfNull(resolver);
        ArgumentNullException.ThrowIfNull(sink);

        return node switch
        {
            FilterGroupNode group => CompileGroup(group, resolver, sink),
            FilterConditionNode condition => CompileCondition(condition, resolver, sink),
            _ => throw QueryException.BadRequest(
                QueryErrorCodes.QuerySchemaInvalid,
                "Unsupported filter node type.")
        };
    }

    private static string CompileGroup(
        FilterGroupNode group,
        IFilterSqlFieldResolver resolver,
        IFilterSqlParameterSink sink)
    {
        if (group.Conditions is null || group.Conditions.Count == 0)
        {
            throw QueryException.BadRequest(
                QueryErrorCodes.QuerySchemaInvalid,
                "Filter group must contain at least one condition.");
        }

        switch (group.Operator)
        {
            case "and":
            case "or":
            {
                var joiner = string.Equals(group.Operator, "and", StringComparison.Ordinal) ? " AND " : " OR ";
                var children = new List<string>(group.Conditions.Count);
                foreach (var child in group.Conditions)
                {
                    children.Add(Compile(child, resolver, sink));
                }

                return "(" + string.Join(joiner, children) + ")";
            }

            case "not":
            {
                if (group.Conditions.Count != 1)
                {
                    throw QueryException.BadRequest(
                        QueryErrorCodes.QuerySchemaInvalid,
                        "Filter 'not' group must contain exactly one child node.");
                }

                return "(NOT (" + Compile(group.Conditions[0], resolver, sink) + "))";
            }

            default:
                throw QueryException.BadRequest(
                    QueryErrorCodes.QueryOperatorUnsupported,
                    $"Filter group operator '{group.Operator}' is not supported.");
        }
    }

    private static string CompileCondition(
        FilterConditionNode condition,
        IFilterSqlFieldResolver resolver,
        IFilterSqlParameterSink sink)
    {
        var field = resolver.Resolve(condition.FieldId);
        var op = condition.Operator;
        switch (op)
        {
            case "is_null":
                return $"({field.Expression} IS NULL)";

            case "is_not_null":
                return $"({field.Expression} IS NOT NULL)";

            case "eq":
            case "ne":
            case "gt":
            case "gte":
            case "lt":
            case "lte":
                return CompileComparison(condition, field, sink);

            case "contains":
            case "starts_with":
            {
                if (field.TextExpression is null)
                {
                    throw QueryException.BadRequest(
                        QueryErrorCodes.QueryOperatorUnsupported,
                        $"Operator '{op}' is not supported for field '{condition.FieldId}'.");
                }

                if (condition.Value is null || condition.Value.Value.ValueKind != JsonValueKind.String)
                {
                    throw TypeMismatch(condition.FieldId, "string");
                }

                var raw = condition.Value.Value.GetString()!;
                var escaped = SqlLikeEscaper.Escape(raw);
                var pattern = string.Equals(op, "contains", StringComparison.Ordinal)
                    ? "%" + escaped + "%"
                    : escaped + "%";
                var parameter = sink.Add(pattern, SqlParameterHints.Text);
                return $"({field.TextExpression} LIKE {parameter}{LikeEscape})";
            }

            case "in":
            case "not_in":
                return CompileIn(condition, field, sink, negated: string.Equals(op, "not_in", StringComparison.Ordinal));

            case "between":
                return CompileBetween(condition, field, sink);

            default:
                throw QueryException.BadRequest(
                    QueryErrorCodes.QueryOperatorUnsupported,
                    $"Filter operator '{op}' is not supported.");
        }
    }

    private static string CompileComparison(
        FilterConditionNode condition,
        FilterSqlFieldBinding field,
        IFilterSqlParameterSink sink)
    {
        if (condition.Value is null || condition.Value.Value.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null)
        {
            throw QueryException.BadRequest(
                QueryErrorCodes.QueryValueTypeMismatch,
                $"Filter on field '{condition.FieldId}' requires a non-null value; use 'is_null' or 'is_not_null'.");
        }

        var value = condition.Value.Value;
        if (field.IsMoney && value.ValueKind == JsonValueKind.Object)
        {
            if (!TryReadMoneyObject(value, out var amount, out var currency))
            {
                throw QueryException.BadRequest(
                    QueryErrorCodes.QueryValueTypeMismatch,
                    $"Money filter value for field '{field.FieldId}' must declare numeric 'amount' and string 'currency'.");
            }

            var amountExpression = field.MoneyAmountExpression!;
            var currencyExpression = field.MoneyCurrencyExpression!;
            var amountParameter = sink.Add(amount, SqlParameterHints.Numeric);
            var currencyParameter = sink.Add(currency, SqlParameterHints.Text);
            return condition.Operator switch
            {
                "eq" => $"({amountExpression} = {amountParameter} AND {currencyExpression} = {currencyParameter})",
                "ne" => $"({amountExpression} IS NOT NULL AND {currencyExpression} IS NOT NULL " +
                        $"AND ({amountExpression} <> {amountParameter} OR {currencyExpression} <> {currencyParameter}))",
                "gt" => $"({amountExpression} > {amountParameter} AND {currencyExpression} = {currencyParameter})",
                "gte" => $"({amountExpression} >= {amountParameter} AND {currencyExpression} = {currencyParameter})",
                "lt" => $"({amountExpression} < {amountParameter} AND {currencyExpression} = {currencyParameter})",
                _ => $"({amountExpression} <= {amountParameter} AND {currencyExpression} = {currencyParameter})"
            };
        }

        var converted = field.ConvertScalar(value, condition.FieldId);
        var parameter = sink.Add(converted, field.ScalarParameterHint);
        return condition.Operator switch
        {
            "eq" => $"({field.Expression} = {parameter})",
            // Explicit IS NOT NULL guard keeps NULL rows from matching 'ne'.
            "ne" => $"({field.Expression} IS NOT NULL AND {field.Expression} <> {parameter})",
            "gt" => $"({field.Expression} > {parameter})",
            "gte" => $"({field.Expression} >= {parameter})",
            "lt" => $"({field.Expression} < {parameter})",
            _ => $"({field.Expression} <= {parameter})"
        };
    }

    private static string CompileIn(
        FilterConditionNode condition,
        FilterSqlFieldBinding field,
        IFilterSqlParameterSink sink,
        bool negated)
    {
        var values = condition.Values;
        if (values is null)
        {
            throw QueryException.BadRequest(
                QueryErrorCodes.QuerySchemaInvalid,
                $"Filter operator '{condition.Operator}' requires a 'values' array.");
        }

        if (values.Count == 0)
        {
            // Empty IN matches nothing; empty NOT IN matches every non-null value
            // (NULL still never matches because only is_null/is_not_null match NULL).
            return negated ? $"({field.Expression} IS NOT NULL)" : "FALSE";
        }

        if (field.IsMoney && values.All(item => item.ValueKind == JsonValueKind.Object))
        {
            var equalityClauses = new List<string>(values.Count);
            foreach (var item in values)
            {
                if (!TryReadMoneyObject(item, out var amount, out var currency))
                {
                    throw QueryException.BadRequest(
                        QueryErrorCodes.QueryValueTypeMismatch,
                        $"Money filter value for field '{field.FieldId}' must declare numeric 'amount' and string 'currency'.");
                }

                var amountParameter = sink.Add(amount, SqlParameterHints.Numeric);
                var currencyParameter = sink.Add(currency, SqlParameterHints.Text);
                equalityClauses.Add(
                    $"({field.MoneyAmountExpression!} = {amountParameter} AND {field.MoneyCurrencyExpression!} = {currencyParameter})");
            }

            var anyMatch = "(" + string.Join(" OR ", equalityClauses) + ")";
            return negated
                ? $"({field.Expression} IS NOT NULL AND {field.MoneyCurrencyExpression!} IS NOT NULL AND NOT {anyMatch})"
                : anyMatch;
        }

        var parameterNames = new List<string>(values.Count);
        foreach (var item in values)
        {
            parameterNames.Add(sink.Add(field.ConvertScalar(item, condition.FieldId), field.ScalarParameterHint));
        }

        var list = string.Join(", ", parameterNames);
        return negated
            ? $"({field.Expression} IS NOT NULL AND {field.Expression} NOT IN ({list}))"
            : $"({field.Expression} IN ({list}))";
    }

    private static string CompileBetween(
        FilterConditionNode condition,
        FilterSqlFieldBinding field,
        IFilterSqlParameterSink sink)
    {
        var values = condition.Values;
        if (values is null || values.Count != 2)
        {
            throw QueryException.BadRequest(
                QueryErrorCodes.QuerySchemaInvalid,
                "Filter operator 'between' requires exactly 2 values.");
        }

        if (field.IsMoney
            && values[0].ValueKind == JsonValueKind.Object
            && values[1].ValueKind == JsonValueKind.Object)
        {
            if (!TryReadMoneyObject(values[0], out var lowerAmount, out var lowerCurrency)
                || !TryReadMoneyObject(values[1], out var upperAmount, out var upperCurrency))
            {
                throw QueryException.BadRequest(
                    QueryErrorCodes.QueryValueTypeMismatch,
                    $"Money filter value for field '{field.FieldId}' must declare numeric 'amount' and string 'currency'.");
            }

            var lowerAmountParameter = sink.Add(lowerAmount, SqlParameterHints.Numeric);
            var upperAmountParameter = sink.Add(upperAmount, SqlParameterHints.Numeric);
            var lowerCurrencyParameter = sink.Add(lowerCurrency, SqlParameterHints.Text);
            var upperCurrencyParameter = sink.Add(upperCurrency, SqlParameterHints.Text);
            return $"({field.MoneyAmountExpression!} BETWEEN {lowerAmountParameter} AND {upperAmountParameter} " +
                   $"AND {field.MoneyCurrencyExpression!} = {lowerCurrencyParameter} " +
                   $"AND {field.MoneyCurrencyExpression!} = {upperCurrencyParameter})";
        }

        var lower = sink.Add(field.ConvertScalar(values[0], condition.FieldId), field.ScalarParameterHint);
        var upper = sink.Add(field.ConvertScalar(values[1], condition.FieldId), field.ScalarParameterHint);
        return $"({field.Expression} BETWEEN {lower} AND {upper})";
    }

    private static bool TryReadMoneyObject(JsonElement element, out decimal amount, out string currency)
    {
        amount = 0m;
        currency = string.Empty;
        if (element.ValueKind != JsonValueKind.Object)
        {
            return false;
        }

        if (!element.TryGetProperty("amount", out var amountElement))
        {
            return false;
        }

        if (amountElement.ValueKind == JsonValueKind.Number)
        {
            if (!amountElement.TryGetDecimal(out amount))
            {
                return false;
            }
        }
        else if (amountElement.ValueKind == JsonValueKind.String)
        {
            if (!decimal.TryParse(
                    amountElement.GetString(),
                    NumberStyles.Number,
                    CultureInfo.InvariantCulture,
                    out amount))
            {
                return false;
            }
        }
        else
        {
            return false;
        }

        if (!element.TryGetProperty("currency", out var currencyElement)
            || currencyElement.ValueKind != JsonValueKind.String)
        {
            return false;
        }

        var code = currencyElement.GetString();
        if (string.IsNullOrWhiteSpace(code))
        {
            return false;
        }

        currency = code;
        return true;
    }

    private static QueryException TypeMismatch(string fieldId, string expected) =>
        QueryException.BadRequest(
            QueryErrorCodes.QueryValueTypeMismatch,
            $"Filter value for field '{fieldId}' must be a valid {expected} value.");
}
