using LowCodePlatform.Authorization.Contracts;
using LowCodePlatform.Query.Application.Abstractions;
using LowCodePlatform.Query.Application.Aggregation;
using LowCodePlatform.Query.Contracts;
using Xunit;

namespace LowCodePlatform.Query.UnitTests.Aggregation;

public sealed class AggregateSqlCompilerTests
{
    private static (CompiledSqlCommand Command, FakeRecordScopeSqlCompiler ScopeCompiler) Compile(ValidatedQueryPlan plan)
    {
        var scopeCompiler = new FakeRecordScopeSqlCompiler();
        var compiler = new AggregateSqlCompiler(scopeCompiler);
        return (compiler.Compile(plan), scopeCompiler);
    }

    private static QueryException ExpectQueryException(ValidatedQueryPlan plan, string code, int status)
    {
        var scopeCompiler = new FakeRecordScopeSqlCompiler();
        var compiler = new AggregateSqlCompiler(scopeCompiler);
        var exception = Assert.Throws<QueryException>(() => compiler.Compile(plan));
        Assert.Equal(code, exception.Code);
        Assert.Equal(status, exception.HttpStatusCode);
        return exception;
    }

    [Fact]
    public void Compile_CountAll_ProducesCountStarAndLimit()
    {
        var plan = AggregateSqlTestData.Plan(
            aggregates: [new AggregateSpec("count", null, "total")]);

        var (command, _) = Compile(plan);

        Assert.Contains("SELECT", command.Sql);
        Assert.Contains("COUNT(*) AS total", command.Sql);
        Assert.Contains("FROM business.business_record r0", command.Sql);
        Assert.Contains("LIMIT @max_groups", command.Sql);
        Assert.DoesNotContain("GROUP BY", command.Sql);
        var limit = Assert.Single(command.Parameters, p => p.Name == "max_groups");
        Assert.Equal(QueryContractConstants.MaxResultRows, limit.Value);
        Assert.Null(command.CountSql);
        Assert.Equal(QueryContractConstants.QueryTimeoutSeconds, command.TimeoutSeconds);
    }

    [Fact]
    public void Compile_CountField_UsesFieldExpression()
    {
        var plan = AggregateSqlTestData.Plan(
            aggregates: [new AggregateSpec("count", "order_no", "order_count")]);

        var (command, _) = Compile(plan);

        Assert.Contains("COUNT((r0.data ->> 'order_no')) AS order_count", command.Sql);
    }

    [Fact]
    public void Compile_SumDecimal_UsesNumericCast()
    {
        var plan = AggregateSqlTestData.Plan(
            aggregates: [new AggregateSpec("sum", "discount", "total_discount")]);

        var (command, _) = Compile(plan);

        Assert.Contains("SUM((r0.data ->> 'discount')::numeric) AS total_discount", command.Sql);
    }

    [Fact]
    public void Compile_SumInteger_UsesNumericCast()
    {
        var plan = AggregateSqlTestData.Plan(
            aggregates: [new AggregateSpec("sum", "stock_qty", "total_stock")]);

        var (command, _) = Compile(plan);

        Assert.Contains("SUM((r0.data ->> 'stock_qty')::numeric) AS total_stock", command.Sql);
    }

    [Fact]
    public void Compile_AvgQuantity_UsesValueExpression()
    {
        var plan = AggregateSqlTestData.Plan(
            aggregates: [new AggregateSpec("avg", "quantity", "avg_quantity")]);

        var (command, _) = Compile(plan);

        Assert.Contains("AVG((r0.data -> 'quantity' ->> 'value')::numeric) AS avg_quantity", command.Sql);
    }

    [Fact]
    public void Compile_MinMax_UsesTypedExpressions()
    {
        var plan = AggregateSqlTestData.Plan(
            aggregates:
            [
                new AggregateSpec("min", "discount", "min_discount"),
                new AggregateSpec("max", "order_no", "max_order_no")
            ]);

        var (command, _) = Compile(plan);

        Assert.Contains("MIN((r0.data ->> 'discount')::numeric) AS min_discount", command.Sql);
        Assert.Contains("MAX((r0.data ->> 'order_no')) AS max_order_no", command.Sql);
    }

    [Fact]
    public void Compile_MinMaxOnSystemField_UsesPhysicalColumn()
    {
        var plan = AggregateSqlTestData.Plan(
            aggregates: [new AggregateSpec("max", "version", "max_version")],
            groupBy: ["owner_department_id"]);

        var (command, _) = Compile(plan);

        Assert.Contains("r0.owner_department_id AS owner_department_id", command.Sql);
        Assert.Contains("MAX(r0.version::numeric) AS max_version", command.Sql);
        Assert.Contains("GROUP BY", command.Sql);
        Assert.Contains("    r0.owner_department_id", command.Sql);
    }

    [Fact]
    public void Compile_MultiDimensionGroupBy_SelectsAndGroupsAllKeys()
    {
        var plan = AggregateSqlTestData.Plan(
            aggregates: [new AggregateSpec("count", null, "row_count")],
            groupBy: ["business_status", "order_date"]);

        var (command, _) = Compile(plan);

        Assert.Contains("(r0.data ->> 'business_status') AS business_status", command.Sql);
        Assert.Contains("(r0.data ->> 'order_date') AS order_date", command.Sql);
        Assert.Contains("COUNT(*) AS row_count", command.Sql);

        var groupByIndex = command.Sql.IndexOf("GROUP BY", StringComparison.Ordinal);
        Assert.True(groupByIndex > 0);
        var groupByClause = command.Sql[groupByIndex..];
        Assert.Contains("(r0.data ->> 'business_status')", groupByClause);
        Assert.Contains("(r0.data ->> 'order_date')", groupByClause);
    }

    [Fact]
    public void Compile_AuthorizationScope_IsInjectedBeforeFilterAndGroupBy()
    {
        var filter = AggregateSqlTestData.Filter(
            """{ "operator": "and", "conditions": [ { "field_id": "business_status", "operator": "eq", "value": "submitted" } ] }""");
        var plan = AggregateSqlTestData.Plan(
            aggregates: [new AggregateSpec("count", null, "row_count")],
            groupBy: ["business_status"],
            filter: filter,
            scope: RecordScopeAst.CreatedBySelf());

        var (command, scopeCompiler) = Compile(plan);

        Assert.Equal(1, scopeCompiler.CallCount);
        Assert.Equal("r0", scopeCompiler.LastTableAlias);
        Assert.Equal(RecordScopeAst.KindCreatedBySelf, scopeCompiler.LastScope?.Kind);
        Assert.Same(AggregateSqlTestData.Principal, scopeCompiler.LastPrincipal);

        Assert.Contains(
            "WHERE r0.application_id = @p2 AND r0.entity_id = @p3 AND r0.deleted_at IS NULL AND (r0.created_by = @p1)",
            command.Sql);

        var scopeIndex = command.Sql.IndexOf("r0.created_by = @p1", StringComparison.Ordinal);
        var filterIndex = command.Sql.IndexOf("AND ((((r0.data ->> 'business_status') = @p4)))", StringComparison.Ordinal);
        var groupByIndex = command.Sql.IndexOf("GROUP BY", StringComparison.Ordinal);
        Assert.True(scopeIndex > 0);
        Assert.True(filterIndex > scopeIndex);
        Assert.True(groupByIndex > filterIndex);

        Assert.Equal(AggregateSqlTestData.Principal.PrincipalId, command.Parameters[0].Value);
        Assert.Equal(AggregateSqlTestData.ApplicationDbId, command.Parameters[1].Value);
        Assert.Equal(AggregateSqlTestData.EntityDbId, command.Parameters[2].Value);
        Assert.Equal("submitted", command.Parameters[3].Value);
    }

    [Fact]
    public void Compile_ScopeNone_EmitsFalseFailClosed()
    {
        var plan = AggregateSqlTestData.Plan(
            aggregates: [new AggregateSpec("count", null, "total")],
            scope: RecordScopeAst.None());

        var (command, _) = Compile(plan);

        Assert.Contains("r0.deleted_at IS NULL AND (FALSE)", command.Sql);
    }

    [Fact]
    public void Compile_ScopeCurrentDepartment_EmitsDepartmentParameter()
    {
        var plan = AggregateSqlTestData.Plan(
            aggregates: [new AggregateSpec("count", null, "total")],
            scope: RecordScopeAst.CurrentDepartment());

        var (command, _) = Compile(plan);

        Assert.Contains("AND (r0.owner_department_id = @p1)", command.Sql);
        Assert.Equal(AggregateSqlTestData.Principal.ActiveDepartmentId, command.Parameters[0].Value);
    }

    [Fact]
    public void Compile_ScopeParametersPrecedeFilterParameters()
    {
        var filter = AggregateSqlTestData.Filter(
            """{ "field_id": "order_no", "operator": "eq", "value": "SO-1" }""");
        var plan = AggregateSqlTestData.Plan(
            aggregates: [new AggregateSpec("count", null, "total")],
            filter: filter,
            scope: RecordScopeAst.CurrentDepartment());

        var (command, _) = Compile(plan);

        Assert.Equal("p1", command.Parameters[0].Name);
        Assert.Equal(AggregateSqlTestData.Principal.ActiveDepartmentId, command.Parameters[0].Value);
        Assert.Equal("p2", command.Parameters[1].Name);
        Assert.Equal(AggregateSqlTestData.ApplicationDbId, command.Parameters[1].Value);
        Assert.Equal("p3", command.Parameters[2].Name);
        Assert.Equal(AggregateSqlTestData.EntityDbId, command.Parameters[2].Value);
        Assert.Equal("p4", command.Parameters[3].Name);
        Assert.Equal("SO-1", command.Parameters[3].Value);
        Assert.Equal("max_groups", command.Parameters[^1].Name);
    }

    [Fact]
    public void Compile_MoneySum_WithoutCurrencyLock_AppendsCurrencyDimension()
    {
        var plan = AggregateSqlTestData.Plan(
            aggregates: [new AggregateSpec("sum", "total_amount", "sum_amount")],
            groupBy: ["business_status"]);

        var (command, _) = Compile(plan);

        Assert.Contains("SUM((r0.data -> 'total_amount' ->> 'amount')::numeric) AS sum_amount", command.Sql);
        Assert.Contains("(r0.data -> 'total_amount' ->> 'currency') AS total_amount_currency", command.Sql);

        var groupByIndex = command.Sql.IndexOf("GROUP BY", StringComparison.Ordinal);
        Assert.True(groupByIndex > 0);
        var groupByClause = command.Sql[groupByIndex..];
        Assert.Contains("(r0.data ->> 'business_status')", groupByClause);
        Assert.Contains("(r0.data -> 'total_amount' ->> 'currency')", groupByClause);
    }

    [Fact]
    public void Compile_MoneySum_WithCurrencyGroupBy_DoesNotDuplicateCurrencyDimension()
    {
        var plan = AggregateSqlTestData.Plan(
            aggregates: [new AggregateSpec("sum", "total_amount", "sum_amount")],
            groupBy: ["total_amount_currency"]);

        var (command, _) = Compile(plan);

        Assert.Contains("(r0.data -> 'total_amount' ->> 'currency') AS total_amount_currency", command.Sql);
        Assert.Equal(1, CountOccurrences(command.Sql, "AS total_amount_currency"));
        // Once in SELECT and once in GROUP BY.
        Assert.Equal(2, CountOccurrences(command.Sql, "->> 'currency')"));
    }

    [Fact]
    public void Compile_MoneySum_WithTopLevelFilterLockingCurrency_DoesNotAppendCurrencyDimension()
    {
        var filter = AggregateSqlTestData.Filter(
            """{ "field_id": "total_amount_currency", "operator": "eq", "value": "CNY" }""");
        var plan = AggregateSqlTestData.Plan(
            aggregates: [new AggregateSpec("sum", "total_amount", "sum_amount")],
            groupBy: ["business_status"],
            filter: filter);

        var (command, _) = Compile(plan);

        Assert.Contains("(r0.data -> 'total_amount' ->> 'currency') = @p3", command.Sql);
        Assert.DoesNotContain("AS total_amount_currency", command.Sql);
        Assert.DoesNotContain("GROUP BY\n    (r0.data -> 'total_amount' ->> 'currency')", command.Sql);
        Assert.Equal("CNY", command.Parameters[2].Value);
    }

    [Fact]
    public void Compile_MoneySum_WithMoneyObjectFilterLockingCurrency_DoesNotAppendCurrencyDimension()
    {
        var filter = AggregateSqlTestData.Filter(
            """{ "field_id": "total_amount", "operator": "eq", "value": { "amount": 100.50, "currency": "USD" } }""");
        var plan = AggregateSqlTestData.Plan(
            aggregates: [new AggregateSpec("sum", "total_amount", "sum_amount")],
            groupBy: ["business_status"],
            filter: filter);

        var (command, _) = Compile(plan);

        Assert.Contains("(r0.data -> 'total_amount' ->> 'amount')::numeric = @p3", command.Sql);
        Assert.Contains("(r0.data -> 'total_amount' ->> 'currency') = @p4", command.Sql);
        Assert.DoesNotContain("AS total_amount_currency", command.Sql);
        Assert.Equal(100.50m, command.Parameters[2].Value);
        Assert.Equal("USD", command.Parameters[3].Value);
    }

    [Fact]
    public void Compile_MoneyMin_WithoutCurrencyLock_StillAppendsCurrencyDimension()
    {
        var plan = AggregateSqlTestData.Plan(
            aggregates: [new AggregateSpec("min", "total_amount", "min_amount")],
            groupBy: ["business_status"]);

        var (command, _) = Compile(plan);

        Assert.Contains("MIN((r0.data -> 'total_amount' ->> 'amount')::numeric) AS min_amount", command.Sql);
        Assert.Contains("AS total_amount_currency", command.Sql);
    }

    [Fact]
    public void Compile_MoneyMultipleAggregatesOnSameField_AppendCurrencyDimensionOnce()
    {
        var plan = AggregateSqlTestData.Plan(
            aggregates:
            [
                new AggregateSpec("sum", "total_amount", "sum_amount"),
                new AggregateSpec("avg", "total_amount", "avg_amount")
            ],
            groupBy: ["business_status"]);

        var (command, _) = Compile(plan);

        Assert.Equal(1, CountOccurrences(command.Sql, "AS total_amount_currency"));
        Assert.Equal(2, CountOccurrences(command.Sql, "->> 'currency')"));
    }

    [Fact]
    public void Compile_MoneyTwoFields_AppendCurrencyDimensionPerField()
    {
        var plan = AggregateSqlTestData.Plan(
            aggregates:
            [
                new AggregateSpec("sum", "total_amount", "sum_total"),
                new AggregateSpec("sum", "item_amount", "sum_item")
            ],
            groupBy: ["business_status"]);

        var (command, _) = Compile(plan);

        Assert.Contains("AS total_amount_currency", command.Sql);
        Assert.Contains("AS item_amount_currency", command.Sql);
        var groupByClause = command.Sql[command.Sql.IndexOf("GROUP BY", StringComparison.Ordinal)..];
        Assert.Contains("(r0.data -> 'total_amount' ->> 'currency')", groupByClause);
        Assert.Contains("(r0.data -> 'item_amount' ->> 'currency')", groupByClause);
    }

    [Fact]
    public void Compile_SyntheticCurrencyGroupBy_UsesCurrencyExpression()
    {
        var plan = AggregateSqlTestData.Plan(groupBy: ["total_amount_currency"]);

        var (command, _) = Compile(plan);

        Assert.Contains("(r0.data -> 'total_amount' ->> 'currency') AS total_amount_currency", command.Sql);
        Assert.Contains("GROUP BY\n    (r0.data -> 'total_amount' ->> 'currency')", command.Sql);
    }

    [Fact]
    public void Compile_QuantitySum_UsesValueExpression()
    {
        var plan = AggregateSqlTestData.Plan(
            aggregates: [new AggregateSpec("sum", "quantity", "sum_quantity")]);

        var (command, _) = Compile(plan);

        Assert.Contains("SUM((r0.data -> 'quantity' ->> 'value')::numeric) AS sum_quantity", command.Sql);
    }

    [Fact]
    public void Compile_Filter_ContainsEscapesLikeWildcards()
    {
        var filter = AggregateSqlTestData.Filter(
            """{ "field_id": "order_no", "operator": "contains", "value": "50%_\\x" }""");
        var plan = AggregateSqlTestData.Plan(
            aggregates: [new AggregateSpec("count", null, "total")],
            filter: filter);

        var (command, _) = Compile(plan);

        Assert.Contains("(r0.data ->> 'order_no') LIKE @p3 ESCAPE '\\'", command.Sql);
        Assert.Equal("%50\\%\\_\\\\x%", command.Parameters[2].Value);
    }

    [Fact]
    public void Compile_Filter_StartsWithAppendsWildcardAndEscapes()
    {
        var filter = AggregateSqlTestData.Filter(
            """{ "field_id": "order_no", "operator": "starts_with", "value": "SO_10%" }""");
        var plan = AggregateSqlTestData.Plan(
            aggregates: [new AggregateSpec("count", null, "total")],
            filter: filter);

        var (command, _) = Compile(plan);

        Assert.Contains("LIKE @p3 ESCAPE '\\'", command.Sql);
        Assert.Equal("SO\\_10\\%%", command.Parameters[2].Value);
    }

    [Fact]
    public void Compile_Filter_NeverInlinesUserValues()
    {
        const string payload = "SO-1' OR 1=1 --";
        var filter = AggregateSqlTestData.Filter(
            $$"""{ "field_id": "order_no", "operator": "eq", "value": "{{payload}}" }""");
        var plan = AggregateSqlTestData.Plan(
            aggregates: [new AggregateSpec("count", null, "total")],
            filter: filter);

        var (command, _) = Compile(plan);

        Assert.DoesNotContain(payload, command.Sql);
        Assert.DoesNotContain("OR 1=1", command.Sql);
        Assert.Contains(command.Parameters, p => Equals(p.Value, payload));
        Assert.Contains("= @p3", command.Sql);
    }

    [Fact]
    public void Compile_Filter_InBetweenIsNullAndNe_AreParameterized()
    {
        var filter = AggregateSqlTestData.Filter(
            """
            {
              "operator": "and",
              "conditions": [
                { "field_id": "order_no", "operator": "in", "values": ["SO-1", "SO-2"] },
                { "field_id": "discount", "operator": "between", "values": [1.5, 9.5] },
                { "field_id": "order_date", "operator": "is_null" },
                { "field_id": "business_status", "operator": "ne", "value": "cancelled" }
              ]
            }
            """);
        var plan = AggregateSqlTestData.Plan(
            aggregates: [new AggregateSpec("count", null, "total")],
            filter: filter);

        var (command, _) = Compile(plan);

        Assert.Contains("(r0.data ->> 'order_no') IN (@p3, @p4)", command.Sql);
        Assert.Contains("((r0.data ->> 'discount')::numeric BETWEEN @p5 AND @p6)", command.Sql);
        Assert.Contains("(r0.data ->> 'order_date') IS NULL", command.Sql);
        Assert.Contains(
            "((r0.data ->> 'business_status') IS NOT NULL AND (r0.data ->> 'business_status') <> @p7)",
            command.Sql);
        Assert.DoesNotContain("SO-1", command.Sql);
        Assert.DoesNotContain("cancelled", command.Sql);
        Assert.Equal("SO-1", command.Parameters[2].Value);
        Assert.Equal("SO-2", command.Parameters[3].Value);
        Assert.Equal(1.5m, command.Parameters[4].Value);
        Assert.Equal(9.5m, command.Parameters[5].Value);
        Assert.Equal("cancelled", command.Parameters[6].Value);
    }

    [Fact]
    public void Compile_Filter_OrAndNotGroups_AreWrapped()
    {
        var filter = AggregateSqlTestData.Filter(
            """
            {
              "operator": "and",
              "conditions": [
                {
                  "operator": "or",
                  "conditions": [
                    { "field_id": "order_no", "operator": "eq", "value": "A" },
                    { "field_id": "order_no", "operator": "eq", "value": "B" }
                  ]
                },
                {
                  "operator": "not",
                  "conditions": [
                    { "field_id": "business_status", "operator": "eq", "value": "cancelled" }
                  ]
                }
              ]
            }
            """);
        var plan = AggregateSqlTestData.Plan(
            aggregates: [new AggregateSpec("count", null, "total")],
            filter: filter);

        var (command, _) = Compile(plan);

        Assert.Contains("(((r0.data ->> 'order_no') = @p3) OR ((r0.data ->> 'order_no') = @p4))", command.Sql);
        Assert.Contains("(NOT (((r0.data ->> 'business_status') = @p5)))", command.Sql);
    }

    [Fact]
    public void Compile_Filter_SystemFieldUsesColumnAndTypedParameter()
    {
        var createdBy = "11111111-1111-1111-1111-111111111111";
        var filter = AggregateSqlTestData.Filter(
            $$"""{ "field_id": "created_by", "operator": "eq", "value": "{{createdBy}}" }""");
        var plan = AggregateSqlTestData.Plan(
            aggregates: [new AggregateSpec("count", null, "total")],
            filter: filter);

        var (command, _) = Compile(plan);

        Assert.Contains("r0.created_by = @p3", command.Sql);
        Assert.Equal(Guid.Parse(createdBy), command.Parameters[2].Value);
        Assert.Equal("uuid", command.Parameters[2].DbTypeHint);
    }

    [Fact]
    public void Compile_Filter_IsNullOnNumericUsesNumericCast()
    {
        var filter = AggregateSqlTestData.Filter(
            """{ "field_id": "discount", "operator": "is_null" }""");
        var plan = AggregateSqlTestData.Plan(
            aggregates: [new AggregateSpec("count", null, "total")],
            filter: filter);

        var (command, _) = Compile(plan);

        Assert.Contains("((r0.data ->> 'discount')::numeric IS NULL)", command.Sql);
    }

    [Fact]
    public void Compile_Filter_MoneyInList_ComparesAmountAndCurrency()
    {
        var filter = AggregateSqlTestData.Filter(
            """
            {
              "field_id": "total_amount",
              "operator": "in",
              "values": [
                { "amount": 10, "currency": "CNY" },
                { "amount": 20, "currency": "USD" }
              ]
            }
            """);
        var plan = AggregateSqlTestData.Plan(
            aggregates: [new AggregateSpec("count", null, "total")],
            filter: filter);

        var (command, _) = Compile(plan);

        Assert.Contains("((r0.data -> 'total_amount' ->> 'amount')::numeric = @p3", command.Sql);
        Assert.Contains("(r0.data -> 'total_amount' ->> 'currency') = @p4", command.Sql);
        Assert.Contains("OR", command.Sql);
        Assert.Contains(command.Parameters, p => Equals(p.Value, "CNY"));
        Assert.Contains(command.Parameters, p => Equals(p.Value, "USD"));
    }

    [Fact]
    public void Compile_RejectsInvalidGroupByFieldIdentifier()
    {
        var plan = AggregateSqlTestData.Plan(
            aggregates: [new AggregateSpec("count", null, "total")],
            groupBy: ["order_no; DROP TABLE business.business_record"]);

        ExpectQueryException(plan, QueryErrorCodes.QuerySchemaInvalid, 400);
    }

    [Fact]
    public void Compile_RejectsInvalidAggregateFieldIdentifier()
    {
        var plan = AggregateSqlTestData.Plan(
            aggregates: [new AggregateSpec("sum", "discount)::numeric; --", "bad")]);

        ExpectQueryException(plan, QueryErrorCodes.QuerySchemaInvalid, 400);
    }

    [Fact]
    public void Compile_RejectsInvalidAggregateAlias()
    {
        var plan = AggregateSqlTestData.Plan(
            aggregates: [new AggregateSpec("count", null, "Bad-Alias")]);

        ExpectQueryException(plan, QueryErrorCodes.QuerySchemaInvalid, 400);
    }

    [Fact]
    public void Compile_RejectsUnknownField()
    {
        var plan = AggregateSqlTestData.Plan(
            aggregates: [new AggregateSpec("sum", "missing_field", "total")]);

        ExpectQueryException(plan, QueryErrorCodes.QueryFieldUnknown, 400);
    }

    [Fact]
    public void Compile_RejectsFilterOnUnknownField()
    {
        var filter = AggregateSqlTestData.Filter(
            """{ "field_id": "missing_field", "operator": "eq", "value": "x" }""");
        var plan = AggregateSqlTestData.Plan(
            aggregates: [new AggregateSpec("count", null, "total")],
            filter: filter);

        ExpectQueryException(plan, QueryErrorCodes.QueryFieldUnknown, 400);
    }

    [Fact]
    public void Compile_RejectsAggregateAliasCollidingWithGroupByKey()
    {
        var plan = AggregateSqlTestData.Plan(
            aggregates: [new AggregateSpec("count", null, "business_status")],
            groupBy: ["business_status"]);

        ExpectQueryException(plan, QueryErrorCodes.QueryAggregateInvalid, 422);
    }

    [Fact]
    public void Compile_RejectsAggregateAliasCollidingWithAutoCurrencyDimension()
    {
        var plan = AggregateSqlTestData.Plan(
            aggregates: [new AggregateSpec("sum", "total_amount", "total_amount_currency")],
            groupBy: ["business_status"]);

        ExpectQueryException(plan, QueryErrorCodes.QueryAggregateInvalid, 422);
    }

    [Fact]
    public void Compile_RejectsUnsupportedAggregateFunction()
    {
        var plan = AggregateSqlTestData.Plan(
            aggregates: [new AggregateSpec("median", "discount", "med")]);

        ExpectQueryException(plan, QueryErrorCodes.QueryAggregateInvalid, 422);
    }

    [Fact]
    public void Compile_RejectsSumOnStringField()
    {
        var plan = AggregateSqlTestData.Plan(
            aggregates: [new AggregateSpec("sum", "order_no", "bad_sum")]);

        ExpectQueryException(plan, QueryErrorCodes.QueryAggregateInvalid, 422);
    }

    [Fact]
    public void Compile_RejectsNonAggregatePlan()
    {
        var plan = AggregateSqlTestData.Plan();

        ExpectQueryException(plan, QueryErrorCodes.QuerySchemaInvalid, 400);
    }

    [Fact]
    public void Compile_RejectsHiddenFieldInAggregate()
    {
        var policies = new Dictionary<string, FieldPolicyRule>(StringComparer.Ordinal)
        {
            ["total_amount"] = new(FieldPermissionLevel.Hidden)
        };
        var plan = AggregateSqlTestData.Plan(
            aggregates: [new AggregateSpec("sum", "total_amount", "sum_amount")],
            groupBy: ["total_amount_currency"],
            policies: policies);

        ExpectQueryException(plan, QueryErrorCodes.QueryFieldForbidden, 403);
    }

    [Fact]
    public void Compile_GroupLimit_UsesMaxResultRowsAndIsLastParameter()
    {
        var plan = AggregateSqlTestData.Plan(
            aggregates: [new AggregateSpec("count", null, "total")],
            groupBy: ["business_status"]);

        var (command, _) = Compile(plan);

        Assert.Contains("LIMIT @max_groups", command.Sql);
        var last = command.Parameters[^1];
        Assert.Equal("max_groups", last.Name);
        Assert.Equal(QueryContractConstants.MaxResultRows, last.Value);
        Assert.Equal("integer", last.DbTypeHint);
        Assert.True((int)last.Value! <= QueryContractConstants.MaxResultRows);
    }

    [Fact]
    public void Compile_RecordsScopeCompilerInvocation_WithRootAliasAndPlanPrincipal()
    {
        var plan = AggregateSqlTestData.Plan(
            aggregates: [new AggregateSpec("count", null, "total")],
            scope: RecordScopeAst.CreatedBySelf());

        var (_, scopeCompiler) = Compile(plan);

        Assert.Equal(1, scopeCompiler.CallCount);
        Assert.Equal("r0", scopeCompiler.LastTableAlias);
        Assert.Same(plan.RecordScope, scopeCompiler.LastScope);
        Assert.Same(plan.Principal, scopeCompiler.LastPrincipal);
    }

    private static int CountOccurrences(string text, string value)
    {
        var count = 0;
        var index = 0;
        while ((index = text.IndexOf(value, index, StringComparison.Ordinal)) >= 0)
        {
            count++;
            index += value.Length;
        }

        return count;
    }
}
