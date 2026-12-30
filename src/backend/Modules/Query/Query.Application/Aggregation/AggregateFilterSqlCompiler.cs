using System.Globalization;
using System.Text.Json;
using LowCodePlatform.Authorization.Contracts;
using LowCodePlatform.Query.Application.Abstractions;
using LowCodePlatform.Query.Application.Compilation;
using LowCodePlatform.Query.Contracts;
using LowCodePlatform.Query.Domain.Filtering;

namespace LowCodePlatform.Query.Application.Aggregation;

/// <summary>
/// Adapter that binds aggregate-query fields into the shared <see cref="FilterSqlCompiler"/>.
/// Traversal, operator dispatch, LIKE escaping, money-aware comparisons and SQL three-valued
/// NULL semantics live in the shared compiler so Q1/Q2 and Q3 cannot drift apart.
/// </summary>
internal static class AggregateFilterSqlCompiler
{
    public static string Compile(
        FilterNode node,
        ValidatedQueryPlan plan,
        AggregateSqlParameterBuilder parameters)
    {
        ArgumentNullException.ThrowIfNull(node);
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(parameters);

        return FilterSqlCompiler.Compile(
            node,
            new AggregateFilterFieldResolver(plan),
            new AggregateFilterParameterSink(parameters));
    }

    private sealed class AggregateFilterFieldResolver : IFilterSqlFieldResolver
    {
        private readonly ValidatedQueryPlan _plan;

        public AggregateFilterFieldResolver(ValidatedQueryPlan plan)
        {
            _plan = plan;
        }

        public FilterSqlFieldBinding Resolve(string fieldId)
        {
            var binding = AggregateFieldSql.ResolveField(_plan, fieldId, "filter");
            AggregateFieldSql.EnsureFieldReadable(_plan, fieldId, "filter");
            AggregateFieldSql.EnsureFieldUsage(
                _plan,
                fieldId,
                AuthorizationContractConstants.FieldUsageFilter,
                "filter");

            // Numeric-cast expressions are not text-searchable; LIKE operators are rejected for
            // money/quantity/decimal/integer fields, consistent with the Q1/Q2 compiler.
            var textExpression = binding.NumericExpression is null ? binding.TextExpression : null;
            return new FilterSqlFieldBinding(
                FieldId: binding.FieldId,
                Expression: binding.Expression,
                TextExpression: textExpression,
                IsMoney: binding.IsMoney,
                MoneyAmountExpression: binding.NumericExpression,
                MoneyCurrencyExpression: binding.CurrencyExpression,
                ScalarParameterHint: null,
                ConvertScalar: (value, id) => ConvertScalar(value, binding, id));
        }
    }

    private sealed class AggregateFilterParameterSink : IFilterSqlParameterSink
    {
        private readonly AggregateSqlParameterBuilder _parameters;

        public AggregateFilterParameterSink(AggregateSqlParameterBuilder parameters)
        {
            _parameters = parameters;
        }

        public string Add(object value, string? dbTypeHint) => _parameters.Add(value, dbTypeHint);
    }

    private static object ConvertScalar(JsonElement element, AggregateFieldBinding binding, string fieldId)
    {
        if (binding.NumericExpression is not null)
        {
            if (element.ValueKind == JsonValueKind.Number && element.TryGetDecimal(out var numeric))
            {
                return numeric;
            }

            if (element.ValueKind == JsonValueKind.String
                && decimal.TryParse(
                    element.GetString(),
                    NumberStyles.Number,
                    CultureInfo.InvariantCulture,
                    out var parsed))
            {
                return parsed;
            }

            throw QueryException.BadRequest(
                QueryErrorCodes.QueryValueTypeMismatch,
                $"Filter value for numeric field '{fieldId}' must be a number.");
        }

        if (binding.Metadata.IsSystemField)
        {
            return ConvertSystemValue(element, binding.Metadata.LogicalType, fieldId);
        }

        return element.ValueKind switch
        {
            JsonValueKind.String => element.GetString()!,
            JsonValueKind.Number => element.GetRawText(),
            JsonValueKind.True => "true",
            JsonValueKind.False => "false",
            _ => throw QueryException.BadRequest(
                QueryErrorCodes.QueryValueTypeMismatch,
                $"Filter value for field '{fieldId}' has unsupported JSON kind '{element.ValueKind}'.")
        };
    }

    private static object ConvertSystemValue(JsonElement element, string logicalType, string fieldId)
    {
        if (string.Equals(logicalType, "uuid", StringComparison.Ordinal))
        {
            if (element.ValueKind == JsonValueKind.String && Guid.TryParse(element.GetString(), out var guid))
            {
                return guid;
            }

            throw QueryException.BadRequest(
                QueryErrorCodes.QueryValueTypeMismatch,
                $"Filter value for system field '{fieldId}' must be a UUID string.");
        }

        if (string.Equals(logicalType, "datetime", StringComparison.Ordinal))
        {
            if (element.ValueKind == JsonValueKind.String
                && DateTimeOffset.TryParse(
                    element.GetString(),
                    CultureInfo.InvariantCulture,
                    DateTimeStyles.RoundtripKind,
                    out var timestamp))
            {
                return timestamp;
            }

            throw QueryException.BadRequest(
                QueryErrorCodes.QueryValueTypeMismatch,
                $"Filter value for system field '{fieldId}' must be an ISO-8601 timestamp.");
        }

        if (string.Equals(logicalType, AggregateFieldSql.TypeInteger, StringComparison.Ordinal))
        {
            if (element.ValueKind == JsonValueKind.Number && element.TryGetInt64(out var number))
            {
                return number;
            }

            if (element.ValueKind == JsonValueKind.String
                && long.TryParse(element.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed))
            {
                return parsed;
            }

            throw QueryException.BadRequest(
                QueryErrorCodes.QueryValueTypeMismatch,
                $"Filter value for system field '{fieldId}' must be an integer.");
        }

        return element.ValueKind switch
        {
            JsonValueKind.String => element.GetString()!,
            JsonValueKind.Number => element.GetRawText(),
            JsonValueKind.True => "true",
            JsonValueKind.False => "false",
            _ => throw QueryException.BadRequest(
                QueryErrorCodes.QueryValueTypeMismatch,
                $"Filter value for system field '{fieldId}' has unsupported JSON kind '{element.ValueKind}'.")
        };
    }
}
