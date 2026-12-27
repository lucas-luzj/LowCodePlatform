using System.Text.Json;
using LowCodePlatform.Query.Application.Abstractions;
using LowCodePlatform.Query.Contracts;

namespace LowCodePlatform.Query.Application.Aggregation;

/// <summary>
/// Mirrors the currency-safety rules enforced by <c>QueryValidator</c> so the aggregate
/// compiler can decide whether a money aggregate is already pinned to a single currency by
/// <c>group_by</c> or by the top-level filter. When it is not pinned, the compiler adds the
/// currency dimension to both <c>SELECT</c> and <c>GROUP BY</c> so amounts in different
/// currencies are never summed together.
/// </summary>
internal static class AggregateCurrencyLock
{
    public static bool IsLocked(ValidatedQueryPlan plan, string moneyFieldId)
    {
        var currencyDimensionFieldId = moneyFieldId + AggregateFieldSql.CurrencyDimensionSuffix;
        foreach (var fieldId in plan.GroupBy)
        {
            if (string.Equals(fieldId, moneyFieldId, StringComparison.Ordinal)
                || string.Equals(fieldId, currencyDimensionFieldId, StringComparison.Ordinal)
                || string.Equals(fieldId, AggregateFieldSql.CurrencyFieldId, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return plan.Filter is not null && TryResolveLockedCurrency(plan.Filter, moneyFieldId, out _);
    }

    private static bool TryResolveLockedCurrency(FilterNode node, string moneyFieldId, out string? currency)
    {
        currency = null;
        switch (node)
        {
            case FilterConditionNode condition:
                return TryResolveConditionCurrency(condition, moneyFieldId, out currency);

            case FilterGroupNode { Operator: "and" } group:
                foreach (var child in group.Conditions)
                {
                    if (TryResolveLockedCurrency(child, moneyFieldId, out var childCurrency))
                    {
                        currency = childCurrency;
                        return true;
                    }
                }

                return false;

            case FilterGroupNode { Operator: "or" } group:
                string? shared = null;
                foreach (var child in group.Conditions)
                {
                    if (!TryResolveLockedCurrency(child, moneyFieldId, out var childCurrency)
                        || childCurrency is null)
                    {
                        return false;
                    }

                    if (shared is null)
                    {
                        shared = childCurrency;
                    }
                    else if (!string.Equals(shared, childCurrency, StringComparison.Ordinal))
                    {
                        return false;
                    }
                }

                if (shared is null)
                {
                    return false;
                }

                currency = shared;
                return true;

            default:
                return false;
        }
    }

    private static bool TryResolveConditionCurrency(
        FilterConditionNode condition,
        string moneyFieldId,
        out string? currency)
    {
        currency = null;
        var currencyFieldId = moneyFieldId + AggregateFieldSql.CurrencyDimensionSuffix;
        var isCurrencyDimension = string.Equals(condition.FieldId, currencyFieldId, StringComparison.Ordinal)
            || string.Equals(condition.FieldId, AggregateFieldSql.CurrencyFieldId, StringComparison.Ordinal);

        if (isCurrencyDimension)
        {
            if (string.Equals(condition.Operator, "eq", StringComparison.Ordinal))
            {
                return TryReadCurrencyCode(condition.Value, out currency);
            }

            if (string.Equals(condition.Operator, "in", StringComparison.Ordinal))
            {
                return TryReadSingleCurrencyFromValues(condition.Values, out currency);
            }

            return false;
        }

        if (!string.Equals(condition.FieldId, moneyFieldId, StringComparison.Ordinal))
        {
            return false;
        }

        if (string.Equals(condition.Operator, "eq", StringComparison.Ordinal))
        {
            return TryReadCurrencyFromMoneyObject(condition.Value, out currency);
        }

        if (string.Equals(condition.Operator, "in", StringComparison.Ordinal)
            || string.Equals(condition.Operator, "between", StringComparison.Ordinal))
        {
            if (condition.Values is null || condition.Values.Count == 0)
            {
                return false;
            }

            string? shared = null;
            foreach (var value in condition.Values)
            {
                if (!TryReadCurrencyFromMoneyObject(value, out var childCurrency) || childCurrency is null)
                {
                    return false;
                }

                if (shared is null)
                {
                    shared = childCurrency;
                }
                else if (!string.Equals(shared, childCurrency, StringComparison.Ordinal))
                {
                    return false;
                }
            }

            if (shared is null)
            {
                return false;
            }

            currency = shared;
            return true;
        }

        return false;
    }

    private static bool TryReadCurrencyCode(JsonElement? value, out string? currency)
    {
        currency = null;
        if (value is null)
        {
            return false;
        }

        var element = value.Value;
        if (element.ValueKind != JsonValueKind.String)
        {
            return false;
        }

        var code = element.GetString();
        if (string.IsNullOrWhiteSpace(code))
        {
            return false;
        }

        currency = code;
        return true;
    }

    private static bool TryReadSingleCurrencyFromValues(IReadOnlyList<JsonElement>? values, out string? currency)
    {
        currency = null;
        if (values is null || values.Count == 0)
        {
            return false;
        }

        string? shared = null;
        foreach (var value in values)
        {
            if (!TryReadCurrencyCode(value, out var code) || code is null)
            {
                return false;
            }

            if (shared is null)
            {
                shared = code;
            }
            else if (!string.Equals(shared, code, StringComparison.Ordinal))
            {
                return false;
            }
        }

        if (shared is null)
        {
            return false;
        }

        currency = shared;
        return true;
    }

    private static bool TryReadCurrencyFromMoneyObject(JsonElement? value, out string? currency)
    {
        currency = null;
        if (value is null)
        {
            return false;
        }

        var element = value.Value;
        if (element.ValueKind != JsonValueKind.Object
            || !element.TryGetProperty("currency", out var currencyElement)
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
}
