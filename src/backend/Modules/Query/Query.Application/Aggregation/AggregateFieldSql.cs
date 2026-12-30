using System.Text.RegularExpressions;
using LowCodePlatform.Authorization.Contracts;
using LowCodePlatform.Query.Application.Abstractions;
using LowCodePlatform.Query.Contracts;

namespace LowCodePlatform.Query.Application.Aggregation;

/// <summary>
/// A resolved, whitelisted field reference for aggregate SQL. All expressions are built from
/// identifiers that passed <c>^[a-z][a-z0-9_]{0,149}$</c> and never contain user-supplied values.
/// </summary>
internal sealed record AggregateFieldBinding(
    string FieldId,
    QueryFieldMetadata Metadata,
    string Expression,
    string? NumericExpression,
    string TextExpression,
    string? CurrencyExpression,
    bool IsMoney,
    bool IsCurrencyDimension);

/// <summary>
/// Second-line identifier validation and controlled JSONB expression generation for aggregate
/// and filter SQL. Re-validates every identifier even though <c>QueryValidator</c> already did.
/// </summary>
internal static class AggregateFieldSql
{
    public const string TypeInteger = "integer";
    public const string TypeDecimal = "decimal";
    public const string TypeQuantity = "quantity";
    public const string TypeMoney = "money";
    public const string CurrencyDimensionSuffix = "_currency";
    public const string CurrencyFieldId = "currency";

    private static readonly Regex IdentifierPattern =
        new(@"\A[a-z][a-z0-9_]{0,149}\z", RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex AliasPattern =
        new(@"\A[a-z][a-z0-9_]{0,63}\z", RegexOptions.Compiled | RegexOptions.CultureInvariant);

    public static void EnsureIdentifier(string? value, string name)
    {
        if (string.IsNullOrEmpty(value) || !IdentifierPattern.IsMatch(value))
        {
            throw QueryException.BadRequest(
                QueryErrorCodes.QuerySchemaInvalid,
                $"'{name}' must match ^[a-z][a-z0-9_]{{0,149}}$.");
        }
    }

    public static void EnsureAlias(string? value, string name)
    {
        if (string.IsNullOrEmpty(value) || !AliasPattern.IsMatch(value))
        {
            throw QueryException.BadRequest(
                QueryErrorCodes.QuerySchemaInvalid,
                $"'{name}' must match ^[a-z][a-z0-9_]{{0,63}}$.");
        }
    }

    public static void EnsureFieldReadable(ValidatedQueryPlan plan, string fieldId, string context)
    {
        if (plan.FieldPolicies.TryGetValue(fieldId, out var rule)
            && rule.Level is FieldPermissionLevel.Hidden or FieldPermissionLevel.WriteOnly)
        {
            throw QueryException.Forbidden(
                QueryErrorCodes.QueryFieldForbidden,
                $"Field '{fieldId}' is not readable ({rule.Level}) in {context}.");
        }
    }

    public static void EnsureFieldUsage(
        ValidatedQueryPlan plan,
        string fieldId,
        string usage,
        string context)
    {
        if (plan.FieldPolicies.TryGetValue(fieldId, out var rule)
            && rule.Usages is not null
            && !rule.Usages.Contains(usage, StringComparer.Ordinal))
        {
            throw QueryException.Forbidden(
                QueryErrorCodes.QueryFieldUsageForbidden,
                $"Field '{fieldId}' is not permitted for usage '{usage}' in {context}.");
        }
    }

    public static string CurrencyExpressionFor(string moneyFieldId)
    {
        EnsureIdentifier(moneyFieldId, "money_field_id");
        return $"(r0.data -> '{moneyFieldId}' ->> 'currency')";
    }

    public static AggregateFieldBinding ResolveField(ValidatedQueryPlan plan, string fieldId, string context)
    {
        EnsureIdentifier(fieldId, context);
        if (!plan.Fields.TryGetValue(fieldId, out var metadata))
        {
            throw QueryException.BadRequest(
                QueryErrorCodes.QueryFieldUnknown,
                $"Field '{fieldId}' is not defined for entity '{plan.EntityCode}' ({context}).");
        }

        if (metadata.IsSystemField)
        {
            var column = $"r0.{fieldId}";
            string? systemNumeric = string.Equals(metadata.LogicalType, TypeInteger, StringComparison.Ordinal)
                ? $"{column}::numeric"
                : null;
            return new AggregateFieldBinding(
                FieldId: fieldId,
                Metadata: metadata,
                Expression: column,
                NumericExpression: systemNumeric,
                TextExpression: $"{column}::text",
                CurrencyExpression: null,
                IsMoney: false,
                IsCurrencyDimension: false);
        }

        if (string.Equals(metadata.LogicalType, TypeMoney, StringComparison.Ordinal))
        {
            var amountText = $"(r0.data -> '{fieldId}' ->> 'amount')";
            var amountNumeric = $"{amountText}::numeric";
            var currency = $"(r0.data -> '{fieldId}' ->> 'currency')";
            return new AggregateFieldBinding(
                FieldId: fieldId,
                Metadata: metadata,
                Expression: amountNumeric,
                NumericExpression: amountNumeric,
                TextExpression: amountText,
                CurrencyExpression: currency,
                IsMoney: true,
                IsCurrencyDimension: false);
        }

        if (TryResolveCurrencyDimension(plan, fieldId, out var moneyFieldId))
        {
            var currency = CurrencyExpressionFor(moneyFieldId);
            return new AggregateFieldBinding(
                FieldId: fieldId,
                Metadata: metadata,
                Expression: currency,
                NumericExpression: null,
                TextExpression: currency,
                CurrencyExpression: currency,
                IsMoney: false,
                IsCurrencyDimension: true);
        }

        if (string.Equals(metadata.LogicalType, TypeQuantity, StringComparison.Ordinal))
        {
            var valueText = $"(r0.data -> '{fieldId}' ->> 'value')";
            var valueNumeric = $"{valueText}::numeric";
            return new AggregateFieldBinding(
                FieldId: fieldId,
                Metadata: metadata,
                Expression: valueNumeric,
                NumericExpression: valueNumeric,
                TextExpression: valueText,
                CurrencyExpression: null,
                IsMoney: false,
                IsCurrencyDimension: false);
        }

        if (string.Equals(metadata.LogicalType, TypeDecimal, StringComparison.Ordinal)
            || string.Equals(metadata.LogicalType, TypeInteger, StringComparison.Ordinal))
        {
            var text = $"(r0.data ->> '{fieldId}')";
            var numeric = $"{text}::numeric";
            return new AggregateFieldBinding(
                FieldId: fieldId,
                Metadata: metadata,
                Expression: numeric,
                NumericExpression: numeric,
                TextExpression: text,
                CurrencyExpression: null,
                IsMoney: false,
                IsCurrencyDimension: false);
        }

        var plain = $"(r0.data ->> '{fieldId}')";
        return new AggregateFieldBinding(
            FieldId: fieldId,
            Metadata: metadata,
            Expression: plain,
            NumericExpression: null,
            TextExpression: plain,
            CurrencyExpression: null,
            IsMoney: false,
            IsCurrencyDimension: false);
    }

    private static bool TryResolveCurrencyDimension(
        ValidatedQueryPlan plan,
        string fieldId,
        out string moneyFieldId)
    {
        moneyFieldId = string.Empty;
        if (!fieldId.EndsWith(CurrencyDimensionSuffix, StringComparison.Ordinal))
        {
            return false;
        }

        var baseFieldId = fieldId[..^CurrencyDimensionSuffix.Length];
        if (baseFieldId.Length == 0 || !plan.Fields.TryGetValue(baseFieldId, out var baseMetadata))
        {
            return false;
        }

        if (baseMetadata.IsSystemField
            || !string.Equals(baseMetadata.LogicalType, TypeMoney, StringComparison.Ordinal))
        {
            return false;
        }

        moneyFieldId = baseFieldId;
        return true;
    }
}
