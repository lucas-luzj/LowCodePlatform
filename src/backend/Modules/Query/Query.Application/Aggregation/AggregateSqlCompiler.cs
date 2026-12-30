using System.Text;
using LowCodePlatform.Authorization.Contracts;
using LowCodePlatform.Query.Application.Abstractions;
using LowCodePlatform.Query.Contracts;

namespace LowCodePlatform.Query.Application.Aggregation;

/// <summary>
/// Compiles a validated Q3 aggregate <see cref="ValidatedQueryPlan"/> into a parameterized
/// PostgreSQL command. The outer <c>WHERE</c> always applies the tenant/entity/deleted filter
/// and the record-level authorization scope <em>before</em> any user filter, grouping or
/// aggregation, so cross-department or cross-employee aggregation leakage is impossible.
/// Money aggregates are guarded against currency mixing: when <c>group_by</c> or the top-level
/// filter does not pin a single currency, the currency dimension is added to both
/// <c>SELECT</c> and <c>GROUP BY</c>. Results are always capped with <c>LIMIT @max_groups</c>.
/// </summary>
public sealed class AggregateSqlCompiler : IAggregateSqlCompiler
{
    private const string RootAlias = "r0";
    private const string RecordTable = "business.business_record";
    private const string MaxGroupsParameterName = "max_groups";

    private const string FunctionCount = "count";
    private const string FunctionSum = "sum";
    private const string FunctionAvg = "avg";
    private const string FunctionMin = "min";
    private const string FunctionMax = "max";

    private readonly IRecordScopeSqlCompiler _recordScopeSqlCompiler;

    public AggregateSqlCompiler(IRecordScopeSqlCompiler recordScopeSqlCompiler)
    {
        _recordScopeSqlCompiler = recordScopeSqlCompiler
            ?? throw new ArgumentNullException(nameof(recordScopeSqlCompiler));
    }

    public CompiledSqlCommand Compile(ValidatedQueryPlan plan)
    {
        ArgumentNullException.ThrowIfNull(plan);

        var groupBy = plan.GroupBy;
        var aggregates = plan.Aggregates;
        if (groupBy.Count == 0 && aggregates.Count == 0)
        {
            throw QueryException.BadRequest(
                QueryErrorCodes.QuerySchemaInvalid,
                "Aggregate query requires at least one aggregate or group_by field.");
        }

        if (groupBy.Count > QueryContractConstants.MaxGroupByFields)
        {
            throw QueryException.BadRequest(
                QueryErrorCodes.QueryBudgetExceeded,
                $"Group_by exceeds the maximum of {QueryContractConstants.MaxGroupByFields} fields.");
        }

        if (aggregates.Count > QueryContractConstants.MaxAggregates)
        {
            throw QueryException.BadRequest(
                QueryErrorCodes.QueryBudgetExceeded,
                $"Aggregates exceed the maximum of {QueryContractConstants.MaxAggregates} entries.");
        }

        // Authorization scope is compiled first and always placed at the head of the WHERE
        // clause, before any user filter, grouping or aggregation.
        var parameterIndex = 0;
        var scopeFragment = _recordScopeSqlCompiler.Compile(
            RootAlias,
            plan.RecordScope,
            plan.Principal,
            ref parameterIndex);
        if (scopeFragment is null || string.IsNullOrWhiteSpace(scopeFragment.Sql))
        {
            throw new InvalidOperationException("Record scope SQL compiler returned an empty fragment.");
        }

        var parameters = new AggregateSqlParameterBuilder(parameterIndex, scopeFragment.Parameters);
        var applicationIdParameter = parameters.Add(plan.ApplicationDbId, "uuid");
        var entityIdParameter = parameters.Add(plan.EntityDbId, "uuid");

        var groupKeys = new List<SelectColumn>();
        var groupExpressions = new List<string>();
        var outputAliases = new HashSet<string>(StringComparer.Ordinal);
        foreach (var fieldId in groupBy)
        {
            var binding = AggregateFieldSql.ResolveField(plan, fieldId, "group_by");
            AggregateFieldSql.EnsureFieldReadable(plan, fieldId, "group_by");
            AggregateFieldSql.EnsureFieldUsage(
                plan,
                fieldId,
                AuthorizationContractConstants.FieldUsageRead,
                "group_by");
            if (!outputAliases.Add(fieldId))
            {
                throw QueryException.BadRequest(
                    QueryErrorCodes.QuerySchemaInvalid,
                    $"Duplicate group_by field '{fieldId}'.");
            }

            groupKeys.Add(new SelectColumn(binding.Expression, fieldId));
            groupExpressions.Add(binding.Expression);
        }

        var aggregateColumns = new List<SelectColumn>();
        var aggregateAliases = new HashSet<string>(StringComparer.Ordinal);
        var autoCurrencyMoneyFields = new List<string>();
        foreach (var aggregate in aggregates)
        {
            if (aggregate is null)
            {
                throw QueryException.BadRequest(
                    QueryErrorCodes.QuerySchemaInvalid,
                    "Aggregate entry must not be null.");
            }

            var alias = aggregate.Alias;
            AggregateFieldSql.EnsureAlias(alias, "aggregates.alias");
            if (!aggregateAliases.Add(alias))
            {
                throw QueryException.Unprocessable(
                    QueryErrorCodes.QueryAggregateInvalid,
                    $"Duplicate aggregate alias '{alias}'.");
            }

            if (string.IsNullOrEmpty(aggregate.Function)
                || !QueryContractConstants.AllowedAggregateFunctions.Contains(aggregate.Function))
            {
                throw QueryException.Unprocessable(
                    QueryErrorCodes.QueryAggregateInvalid,
                    $"Aggregate function '{aggregate.Function}' is not supported.");
            }

            var function = aggregate.Function;
            if (aggregate.FieldId is null)
            {
                if (!string.Equals(function, FunctionCount, StringComparison.Ordinal))
                {
                    throw QueryException.Unprocessable(
                        QueryErrorCodes.QueryAggregateInvalid,
                        $"Aggregate function '{function}' requires a field_id.");
                }

                aggregateColumns.Add(new SelectColumn("COUNT(*)", alias));
                continue;
            }

            var binding = AggregateFieldSql.ResolveField(plan, aggregate.FieldId, "aggregates");
            AggregateFieldSql.EnsureFieldReadable(plan, aggregate.FieldId, "aggregates");
            AggregateFieldSql.EnsureFieldUsage(
                plan,
                aggregate.FieldId,
                AuthorizationContractConstants.FieldUsageAggregate,
                "aggregates");

            string aggregateExpression;
            switch (function)
            {
                case FunctionCount:
                    aggregateExpression = $"COUNT({binding.TextExpression})";
                    break;

                case FunctionSum:
                case FunctionAvg:
                    if (binding.NumericExpression is null)
                    {
                        throw QueryException.Unprocessable(
                            QueryErrorCodes.QueryAggregateInvalid,
                            $"Aggregate function '{function}' requires a numeric field, but '{aggregate.FieldId}' is '{binding.Metadata.LogicalType}'.");
                    }

                    aggregateExpression = string.Equals(function, FunctionSum, StringComparison.Ordinal)
                        ? $"SUM({binding.NumericExpression})"
                        : $"AVG({binding.NumericExpression})";
                    break;

                case FunctionMin:
                    aggregateExpression = $"MIN({binding.NumericExpression ?? binding.Expression})";
                    break;

                case FunctionMax:
                    aggregateExpression = $"MAX({binding.NumericExpression ?? binding.Expression})";
                    break;

                default:
                    throw QueryException.Unprocessable(
                        QueryErrorCodes.QueryAggregateInvalid,
                        $"Aggregate function '{function}' is not supported.");
            }

            aggregateColumns.Add(new SelectColumn(aggregateExpression, alias));

            if (binding.IsMoney && !AggregateCurrencyLock.IsLocked(plan, binding.FieldId))
            {
                if (!autoCurrencyMoneyFields.Contains(binding.FieldId, StringComparer.Ordinal))
                {
                    autoCurrencyMoneyFields.Add(binding.FieldId);
                }
            }
        }

        // Anti-currency-mixing guard: append the currency dimension to SELECT and GROUP BY for
        // every money aggregate whose currency is not already pinned.
        foreach (var moneyFieldId in autoCurrencyMoneyFields)
        {
            var currencyAlias = moneyFieldId + AggregateFieldSql.CurrencyDimensionSuffix;
            if (!outputAliases.Add(currencyAlias))
            {
                throw QueryException.Unprocessable(
                    QueryErrorCodes.QueryAggregateInvalid,
                    $"Auto currency dimension '{currencyAlias}' collides with another output column.");
            }

            var currencyExpression = AggregateFieldSql.CurrencyExpressionFor(moneyFieldId);
            groupKeys.Add(new SelectColumn(currencyExpression, currencyAlias));
            groupExpressions.Add(currencyExpression);
        }

        foreach (var alias in aggregateAliases)
        {
            if (!outputAliases.Add(alias))
            {
                throw QueryException.Unprocessable(
                    QueryErrorCodes.QueryAggregateInvalid,
                    $"Aggregate alias '{alias}' collides with another output column.");
            }
        }

        var filterSql = plan.Filter is null
            ? null
            : AggregateFilterSqlCompiler.Compile(plan.Filter, plan, parameters);

        var selectColumns = new List<SelectColumn>(groupKeys.Count + aggregateColumns.Count);
        selectColumns.AddRange(groupKeys);
        selectColumns.AddRange(aggregateColumns);

        var sql = new StringBuilder();
        sql.Append("SELECT\n");
        sql.Append("    " + string.Join(",\n    ", selectColumns.Select(column => $"{column.Expression} AS {column.Alias}")) + "\n");
        sql.Append($"FROM {RecordTable} {RootAlias}\n");
        sql.Append(
            $"WHERE {RootAlias}.application_id = {applicationIdParameter} " +
            $"AND {RootAlias}.entity_id = {entityIdParameter} " +
            $"AND {RootAlias}.deleted_at IS NULL AND ({scopeFragment.Sql})\n");
        if (filterSql is not null)
        {
            sql.Append($"  AND ({filterSql})\n");
        }

        if (groupExpressions.Count > 0)
        {
            sql.Append("GROUP BY\n");
            sql.Append("    " + string.Join(",\n    ", groupExpressions) + "\n");
        }

        sql.Append($"LIMIT @{MaxGroupsParameterName}");

        parameters.AddNamed(MaxGroupsParameterName, QueryContractConstants.MaxResultRows, "integer");

        return new CompiledSqlCommand(
            Sql: sql.ToString(),
            Parameters: parameters.Parameters,
            CountSql: null,
            TimeoutSeconds: QueryContractConstants.QueryTimeoutSeconds);
    }

    private sealed record SelectColumn(string Expression, string Alias);
}
