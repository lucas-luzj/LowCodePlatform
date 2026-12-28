using System.Text;
using LowCodePlatform.Authorization.Contracts;
using LowCodePlatform.Query.Application.Abstractions;
using LowCodePlatform.Query.Application.Compilation;
using LowCodePlatform.Query.Contracts;
using LowCodePlatform.Query.UnitTests.Validation;
using Xunit;

namespace LowCodePlatform.Query.UnitTests.Compilation;

public sealed class QuerySqlCompilerTests
{
    private static readonly byte[] CursorKey =
        Encoding.UTF8.GetBytes("query-unit-test-cursor-signing-key-0123456789");

    private readonly HmacQueryCursorProtector _cursorProtector = new(CursorKey);
    private readonly QuerySqlCompiler _compiler;

    public QuerySqlCompilerTests()
    {
        _compiler = new QuerySqlCompiler(new RecordScopeSqlCompiler(), _cursorProtector);
    }

    private static string[] Lines(string sql) => sql.Split('\n');

    [Fact]
    public void Compile_DefaultOffsetQuery_IncludesBasePredicateAndDeterministicOrder()
    {
        var command = _compiler.Compile(CompilationTestData.Plan());

        Assert.Contains(
            "FROM business.business_record r0\nWHERE r0.application_id = @p0 AND r0.entity_id = @p1 AND r0.deleted_at IS NULL AND (TRUE)",
            command.Sql);
        Assert.Contains("ORDER BY r0.modified_at DESC NULLS LAST, r0.id ASC NULLS LAST", command.Sql);
        Assert.Contains("LIMIT @p2 OFFSET @p3", command.Sql);
        Assert.Equal(QueryContractConstants.QueryTimeoutSeconds, command.TimeoutSeconds);

        Assert.Equal(CompilationTestData.ApplicationDbId, CompilationTestData.Parameter(command, "@p0").Value);
        Assert.Equal(CompilationTestData.OrderEntityId, CompilationTestData.Parameter(command, "@p1").Value);
        Assert.Equal(20, CompilationTestData.Parameter(command, "@p2").Value);
        Assert.Equal(0L, CompilationTestData.Parameter(command, "@p3").Value);
        Assert.Equal("integer", CompilationTestData.Parameter(command, "@p2").DbTypeHint);
        Assert.Equal("bigint", CompilationTestData.Parameter(command, "@p3").DbTypeHint);

        Assert.DoesNotContain(CompilationTestData.ApplicationDbId.ToString("D"), command.Sql, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(CompilationTestData.OrderEntityId.ToString("D"), command.Sql, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Compile_OwnedBySelfScope_InjectsParameterizedScopePredicate()
    {
        var plan = CompilationTestData.Plan(recordScope: RecordScopeAst.OwnedBySelf());

        var command = _compiler.Compile(plan);

        Assert.Contains("AND (r0.owner_user_id = @p2)", command.Sql);
        var parameter = CompilationTestData.Parameter(command, "@p2");
        Assert.Equal(CompilationTestData.Principal.PrincipalId, parameter.Value);
        Assert.Equal("uuid", parameter.DbTypeHint);
        Assert.DoesNotContain(
            CompilationTestData.Principal.PrincipalId.ToString("D"),
            command.Sql,
            StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Compile_NoneScope_FailsClosedWithFalsePredicate()
    {
        var plan = CompilationTestData.Plan(recordScope: RecordScopeAst.None());

        var command = _compiler.Compile(plan);

        Assert.Contains("r0.deleted_at IS NULL AND (FALSE)", command.Sql);
    }

    [Fact]
    public void Compile_FilterValues_AreParameterizedNeverInlined()
    {
        var filter = CompilationTestData.ParseFilter(
            """{"operator":"eq","field_id":"order_no","value":"SO-1; DROP TABLE business.business_record"}""");
        var plan = CompilationTestData.Plan(filter: filter);

        var command = _compiler.Compile(plan);

        Assert.Contains("((r0.data ->> 'order_no') = @p2)", command.Sql);
        Assert.DoesNotContain("SO-1", command.Sql, StringComparison.Ordinal);
        Assert.DoesNotContain("DROP TABLE", command.Sql, StringComparison.OrdinalIgnoreCase);
        var parameter = CompilationTestData.Parameter(command, "@p2");
        Assert.Equal("SO-1; DROP TABLE business.business_record", parameter.Value);
        Assert.Equal("text", parameter.DbTypeHint);
    }

    [Fact]
    public void Compile_ContainsAndStartsWith_EscapeLikeWildcardsAndUseEscapeClause()
    {
        var contains = CompilationTestData.ParseFilter(
            """{"operator":"contains","field_id":"order_no","value":"50%_\\x"}""");
        var startsWith = CompilationTestData.ParseFilter(
            """{"operator":"starts_with","field_id":"order_no","value":"100%"}""");

        var containsCommand = _compiler.Compile(CompilationTestData.Plan(filter: contains));
        var startsWithCommand = _compiler.Compile(CompilationTestData.Plan(filter: startsWith));

        Assert.Contains(@"((r0.data ->> 'order_no') LIKE @p2 ESCAPE '\')", containsCommand.Sql);
        Assert.Equal(@"%50\%\_\\x%", CompilationTestData.Parameter(containsCommand, "@p2").Value);
        Assert.Equal("text", CompilationTestData.Parameter(containsCommand, "@p2").DbTypeHint);

        Assert.Contains(@"((r0.data ->> 'order_no') LIKE @p2 ESCAPE '\')", startsWithCommand.Sql);
        Assert.Equal(@"100\%%", CompilationTestData.Parameter(startsWithCommand, "@p2").Value);
    }

    [Fact]
    public void Compile_LikeOperatorsOnNonTextField_AreRejected()
    {
        var filter = CompilationTestData.ParseFilter(
            """{"operator":"contains","field_id":"total_amount","value":"10"}""");
        var plan = CompilationTestData.Plan(filter: filter);

        var exception = Assert.Throws<QueryException>(() => _compiler.Compile(plan));

        Assert.Equal(QueryErrorCodes.QueryOperatorUnsupported, exception.Code);
        Assert.Equal(400, exception.HttpStatusCode);
    }

    [Fact]
    public void Compile_NullSemantics_OnlyIsNullOperatorsMatchNull()
    {
        var eq = CompilationTestData.ParseFilter("""{"operator":"eq","field_id":"order_no","value":"SO-1"}""");
        var ne = CompilationTestData.ParseFilter("""{"operator":"ne","field_id":"order_no","value":"SO-1"}""");
        var isNull = CompilationTestData.ParseFilter("""{"operator":"is_null","field_id":"order_no"}""");
        var isNotNull = CompilationTestData.ParseFilter("""{"operator":"is_not_null","field_id":"order_no"}""");

        var eqSql = _compiler.Compile(CompilationTestData.Plan(filter: eq)).Sql;
        var neSql = _compiler.Compile(CompilationTestData.Plan(filter: ne)).Sql;
        var isNullSql = _compiler.Compile(CompilationTestData.Plan(filter: isNull)).Sql;
        var isNotNullSql = _compiler.Compile(CompilationTestData.Plan(filter: isNotNull)).Sql;

        // eq/ne never match NULL: eq relies on SQL three-valued UNKNOWN, ne adds an explicit guard.
        Assert.Contains("((r0.data ->> 'order_no') = @p2)", eqSql);
        Assert.DoesNotContain("IS NOT NULL", eqSql);
        Assert.Contains("((r0.data ->> 'order_no') IS NOT NULL AND (r0.data ->> 'order_no') <> @p2)", neSql);
        Assert.Contains("((r0.data ->> 'order_no') IS NULL)", isNullSql);
        Assert.Contains("((r0.data ->> 'order_no') IS NOT NULL)", isNotNullSql);
        Assert.DoesNotContain("SO-1", isNullSql, StringComparison.Ordinal);
        Assert.DoesNotContain("SO-1", isNotNullSql, StringComparison.Ordinal);
    }

    [Fact]
    public void Compile_InAndNotIn_HandleEmptyListsAndNulls()
    {
        var inList = CompilationTestData.ParseFilter(
            """{"operator":"in","field_id":"business_status","values":["draft","submitted"]}""");
        var notInList = CompilationTestData.ParseFilter(
            """{"operator":"not_in","field_id":"business_status","values":["cancelled"]}""");
        var emptyIn = CompilationTestData.ParseFilter(
            """{"operator":"in","field_id":"business_status","values":[]}""");
        var emptyNotIn = CompilationTestData.ParseFilter(
            """{"operator":"not_in","field_id":"business_status","values":[]}""");

        var inCommand = _compiler.Compile(CompilationTestData.Plan(filter: inList));
        var notInCommand = _compiler.Compile(CompilationTestData.Plan(filter: notInList));
        var emptyInCommand = _compiler.Compile(CompilationTestData.Plan(filter: emptyIn));
        var emptyNotInCommand = _compiler.Compile(CompilationTestData.Plan(filter: emptyNotIn));

        Assert.Contains("((r0.data ->> 'business_status') IN (@p2, @p3))", inCommand.Sql);
        Assert.Equal("draft", CompilationTestData.Parameter(inCommand, "@p2").Value);
        Assert.Equal("submitted", CompilationTestData.Parameter(inCommand, "@p3").Value);
        Assert.Contains(
            "((r0.data ->> 'business_status') IS NOT NULL AND (r0.data ->> 'business_status') NOT IN (@p2))",
            notInCommand.Sql);
        Assert.Equal("cancelled", CompilationTestData.Parameter(notInCommand, "@p2").Value);
        Assert.Contains("AND (FALSE)", emptyInCommand.Sql);
        Assert.Contains("((r0.data ->> 'business_status') IS NOT NULL)", emptyNotInCommand.Sql);
    }

    [Fact]
    public void Compile_NumericMoneyQuantity_UsesControlledCasts()
    {
        var integer = CompilationTestData.ParseFilter("""{"operator":"gt","field_id":"stock_qty","value":5}""");
        var decimalFilter = CompilationTestData.ParseFilter("""{"operator":"gte","field_id":"discount","value":"1.50"}""");
        var money = CompilationTestData.ParseFilter(
            """{"operator":"between","field_id":"total_amount","values":[{"amount":"10.00","currency":"CNY"},{"amount":"20.50","currency":"CNY"}]}""");
        var quantity = CompilationTestData.ParseFilter(
            """{"operator":"lte","field_id":"quantity","value":{"value":"3.25","unit":"pcs"}}""");
        var boolean = CompilationTestData.ParseFilter("""{"operator":"eq","field_id":"is_vip","value":true}""");
        var datetime = CompilationTestData.ParseFilter(
            """{"operator":"gte","field_id":"confirmed_at","value":"2026-01-01T00:00:00+00:00"}""");

        var integerCommand = _compiler.Compile(CompilationTestData.Plan(filter: integer));
        var decimalCommand = _compiler.Compile(CompilationTestData.Plan(filter: decimalFilter));
        var moneyCommand = _compiler.Compile(CompilationTestData.Plan(filter: money));
        var quantityCommand = _compiler.Compile(CompilationTestData.Plan(filter: quantity));
        var booleanCommand = _compiler.Compile(CompilationTestData.Plan(filter: boolean));
        var datetimeCommand = _compiler.Compile(CompilationTestData.Plan(filter: datetime));

        Assert.Contains("((r0.data ->> 'stock_qty')::numeric > @p2)", integerCommand.Sql);
        Assert.Equal(5m, CompilationTestData.Parameter(integerCommand, "@p2").Value);
        Assert.Equal("numeric", CompilationTestData.Parameter(integerCommand, "@p2").DbTypeHint);

        Assert.Contains("((r0.data ->> 'discount')::numeric >= @p2)", decimalCommand.Sql);
        Assert.Equal(1.50m, CompilationTestData.Parameter(decimalCommand, "@p2").Value);

        // Money comparisons are currency-aware: the amount range AND the shared currency must match.
        Assert.Contains(
            "((r0.data -> 'total_amount' ->> 'amount')::numeric BETWEEN @p2 AND @p3 " +
            "AND (r0.data -> 'total_amount' ->> 'currency') = @p4 " +
            "AND (r0.data -> 'total_amount' ->> 'currency') = @p5)",
            moneyCommand.Sql);
        Assert.Equal(10.00m, CompilationTestData.Parameter(moneyCommand, "@p2").Value);
        Assert.Equal(20.50m, CompilationTestData.Parameter(moneyCommand, "@p3").Value);
        Assert.Equal("CNY", CompilationTestData.Parameter(moneyCommand, "@p4").Value);
        Assert.Equal("CNY", CompilationTestData.Parameter(moneyCommand, "@p5").Value);

        Assert.Contains("((r0.data -> 'quantity' ->> 'value')::numeric <= @p2)", quantityCommand.Sql);
        Assert.Equal(3.25m, CompilationTestData.Parameter(quantityCommand, "@p2").Value);

        Assert.Contains("((r0.data ->> 'is_vip')::boolean = @p2)", booleanCommand.Sql);
        Assert.Equal(true, CompilationTestData.Parameter(booleanCommand, "@p2").Value);
        Assert.Equal("boolean", CompilationTestData.Parameter(booleanCommand, "@p2").DbTypeHint);

        Assert.Contains("((r0.data ->> 'confirmed_at')::timestamptz >= @p2)", datetimeCommand.Sql);
        Assert.IsType<DateTimeOffset>(CompilationTestData.Parameter(datetimeCommand, "@p2").Value);
        Assert.Equal("timestamptz", CompilationTestData.Parameter(datetimeCommand, "@p2").DbTypeHint);
    }

    [Fact]
    public void Compile_MoneyCurrencyDimension_MapsToCurrencyMember()
    {
        var filter = CompilationTestData.ParseFilter(
            """{"operator":"eq","field_id":"total_amount_currency","value":"CNY"}""");

        var command = _compiler.Compile(CompilationTestData.Plan(filter: filter));

        Assert.Contains("((r0.data -> 'total_amount' ->> 'currency') = @p2)", command.Sql);
        Assert.Equal("CNY", CompilationTestData.Parameter(command, "@p2").Value);
    }

    [Fact]
    public void Compile_MoneyFilter_ComparesAmountAndCurrency()
    {
        var filter = CompilationTestData.ParseFilter(
            """{"operator":"eq","field_id":"total_amount","value":{"amount":"10.00","currency":"USD"}}""");

        var command = _compiler.Compile(CompilationTestData.Plan(filter: filter));

        Assert.Contains(
            "((r0.data -> 'total_amount' ->> 'amount')::numeric = @p2 AND (r0.data -> 'total_amount' ->> 'currency') = @p3)",
            command.Sql);
        Assert.Equal(10.00m, CompilationTestData.Parameter(command, "@p2").Value);
        Assert.Equal("USD", CompilationTestData.Parameter(command, "@p3").Value);
    }

    [Fact]
    public void Compile_SystemFields_UseColumnsAndTypedParameters()
    {
        var filter = CompilationTestData.ParseFilter(
            """
            {
              "operator": "and",
              "conditions": [
                { "field_id": "id", "operator": "eq", "value": "0f0f0f0f-0000-0000-0000-000000000001" },
                { "field_id": "version", "operator": "gte", "value": 3 },
                { "field_id": "created_at", "operator": "lt", "value": "2026-01-02T03:04:05+00:00" }
              ]
            }
            """);

        var command = _compiler.Compile(CompilationTestData.Plan(filter: filter));

        Assert.Contains("r0.id = @p2", command.Sql);
        Assert.Contains("r0.version >= @p3", command.Sql);
        Assert.Contains("r0.created_at < @p4", command.Sql);
        Assert.Equal(Guid.Parse("0f0f0f0f-0000-0000-0000-000000000001"), CompilationTestData.Parameter(command, "@p2").Value);
        Assert.Equal(3L, CompilationTestData.Parameter(command, "@p3").Value);
        Assert.Equal("bigint", CompilationTestData.Parameter(command, "@p3").DbTypeHint);
        Assert.IsType<DateTimeOffset>(CompilationTestData.Parameter(command, "@p4").Value);
    }

    [Fact]
    public void Compile_NotGroup_WrapsChildInNot()
    {
        var filter = CompilationTestData.ParseFilter(
            """
            {
              "operator": "not",
              "conditions": [
                { "field_id": "business_status", "operator": "eq", "value": "cancelled" }
              ]
            }
            """);

        var command = _compiler.Compile(CompilationTestData.Plan(filter: filter));

        Assert.Contains("(NOT (((r0.data ->> 'business_status') = @p2)))", command.Sql);
    }

    [Fact]
    public void Compile_ProjectRelationship_PutsJoinAndTargetScopeInOnClause()
    {
        var relationship = CompilationTestData.CustomerProjection(
            scope: RecordScopeAst.OwnedBySelf(),
            projection: [new QueryProjectionItem("name")]);
        var plan = CompilationTestData.Plan(relationships: [relationship]);

        var command = _compiler.Compile(plan);

        var lines = Lines(command.Sql);
        var joinLine = lines.Single(line => line.StartsWith("LEFT JOIN business.business_record r1 ON ", StringComparison.Ordinal));
        Assert.Contains("r1.id = (r0.data ->> 'customer_id')::uuid", joinLine);
        Assert.Contains("r1.application_id = @p0", joinLine);
        Assert.Contains("r1.entity_id = @p2", joinLine);
        Assert.Contains("r1.deleted_at IS NULL", joinLine);
        Assert.Contains("(r1.owner_user_id = @p3)", joinLine);

        var whereLine = lines.Single(line => line.StartsWith("WHERE ", StringComparison.Ordinal));
        Assert.DoesNotContain("r1.owner_user_id", whereLine, StringComparison.Ordinal);

        Assert.Contains("r0.id AS r0_id, r0.version AS r0_version, r0.data AS r0_data, r1.id AS r1_id, r1.version AS r1_version, r1.data AS r1_data", command.Sql);
        Assert.Equal(CompilationTestData.CustomerEntityId, CompilationTestData.Parameter(command, "@p2").Value);
        Assert.Equal(CompilationTestData.Principal.PrincipalId, CompilationTestData.Parameter(command, "@p3").Value);
        Assert.Contains(joinLine, command.CountSql!);
    }

    [Fact]
    public void Compile_ProjectRelationship_AppliesFilterInOnClauseParameterized()
    {
        var relationship = CompilationTestData.CustomerProjection(
            filter: CompilationTestData.ParseFilter("""{"operator":"eq","field_id":"name","value":"ACME"}"""));
        var plan = CompilationTestData.Plan(relationships: [relationship]);

        var command = _compiler.Compile(plan);

        var joinLine = Lines(command.Sql).Single(line => line.StartsWith("LEFT JOIN business.business_record r1 ON ", StringComparison.Ordinal));
        Assert.Contains("((r1.data ->> 'name') = @p3)", joinLine);
        Assert.Equal("ACME", CompilationTestData.Parameter(command, "@p3").Value);
        Assert.DoesNotContain("ACME", command.Sql, StringComparison.Ordinal);
        var whereLine = Lines(command.Sql).Single(line => line.StartsWith("WHERE ", StringComparison.Ordinal));
        Assert.DoesNotContain("r1.data", whereLine, StringComparison.Ordinal);
    }

    [Fact]
    public void Compile_ExistsRelationship_UsesExistsSubqueryWithoutRowFanout()
    {
        var relationship = CompilationTestData.ItemsExists(
            scope: RecordScopeAst.OwnedBySelf(),
            filter: CompilationTestData.ParseFilter("""{"operator":"gt","field_id":"quantity","value":1}"""),
            projection: [new QueryProjectionItem("quantity")]);
        var plan = CompilationTestData.Plan(relationships: [relationship]);

        var command = _compiler.Compile(plan);

        Assert.DoesNotContain("LEFT JOIN", command.Sql, StringComparison.Ordinal);
        Assert.Contains("EXISTS (SELECT 1 FROM business.business_record r1 WHERE ", command.Sql);
        Assert.Contains("(r1.data ->> 'sales_order_id')::uuid = r0.id", command.Sql);
        Assert.Contains("r1.application_id = @p0", command.Sql);
        Assert.Contains("r1.entity_id = @p2", command.Sql);
        Assert.Contains("r1.deleted_at IS NULL", command.Sql);
        Assert.Contains("(r1.owner_user_id = @p3)", command.Sql);
        Assert.Contains("((r1.data -> 'quantity' ->> 'value')::numeric > @p4)", command.Sql);
        Assert.Equal(CompilationTestData.ItemEntityId, CompilationTestData.Parameter(command, "@p2").Value);
        Assert.Equal(CompilationTestData.Principal.PrincipalId, CompilationTestData.Parameter(command, "@p3").Value);
        Assert.Equal(1m, CompilationTestData.Parameter(command, "@p4").Value);
        // EXISTS-mode relations never project related columns.
        Assert.DoesNotContain("r1_id", command.Sql, StringComparison.Ordinal);
        Assert.DoesNotContain("r1_data", command.Sql, StringComparison.Ordinal);
    }

    [Fact]
    public void Compile_ManyToManyExists_UsesJunctionTableAndRelationshipParameter()
    {
        var relationship = CompilationTestData.ProductTagsExists(
            scope: RecordScopeAst.OwnedBySelf(),
            filter: CompilationTestData.ParseFilter("""{"operator":"eq","field_id":"tag_name","value":"vip"}"""));
        var plan = CompilationTestData.Plan(
            relationships: [relationship],
            fields: CompilationTestData.ProductFields());

        var command = _compiler.Compile(plan);

        Assert.Contains(
            "EXISTS (SELECT 1 FROM business.record_relation r1 INNER JOIN business.business_record r2 ON r2.id = r1.target_record_id WHERE ",
            command.Sql);
        Assert.Contains("r1.application_id = @p0", command.Sql);
        Assert.Contains("r1.relationship_id = @p2", command.Sql);
        Assert.Contains("r1.source_record_id = r0.id", command.Sql);
        Assert.Contains("r2.application_id = @p0", command.Sql);
        Assert.Contains("r2.entity_id = @p3", command.Sql);
        Assert.Contains("r2.deleted_at IS NULL", command.Sql);
        Assert.Contains("(r2.owner_user_id = @p4)", command.Sql);
        Assert.Contains("((r2.data ->> 'tag_name') = @p5)", command.Sql);
        Assert.Equal(CompilationTestData.RelationshipDbId, CompilationTestData.Parameter(command, "@p2").Value);
        Assert.Equal(CompilationTestData.TagEntityId, CompilationTestData.Parameter(command, "@p3").Value);
        Assert.Equal(CompilationTestData.Principal.PrincipalId, CompilationTestData.Parameter(command, "@p4").Value);
        Assert.Equal("vip", CompilationTestData.Parameter(command, "@p5").Value);
        Assert.DoesNotContain("LEFT JOIN", command.Sql, StringComparison.Ordinal);
    }

    [Fact]
    public void Compile_NestedProjectRelationships_AssignSequentialAliasesAndColumns()
    {
        var child = CompilationTestData.ProductExistsForItem(
            scope: RecordScopeAst.OwnedBySelf(),
            projection: [new QueryProjectionItem("name")]);
        var parent = CompilationTestData.CustomerProjection(children: [child]);
        var plan = CompilationTestData.Plan(relationships: [parent]);

        var command = _compiler.Compile(plan);

        var lines = Lines(command.Sql);
        var firstJoin = lines.Single(line => line.StartsWith("LEFT JOIN business.business_record r1 ON ", StringComparison.Ordinal));
        Assert.Contains("r1.id = (r0.data ->> 'customer_id')::uuid", firstJoin);
        var secondJoin = lines.Single(line => line.StartsWith("LEFT JOIN business.business_record r2 ON ", StringComparison.Ordinal));
        Assert.Contains("r2.id = (r1.data ->> 'product_id')::uuid", secondJoin);
        Assert.Contains("r2.deleted_at IS NULL", secondJoin);
        Assert.Contains("(r2.owner_user_id = @p4)", secondJoin);
        Assert.Contains("r2.id AS r2_id, r2.version AS r2_version, r2.data AS r2_data", command.Sql);

        var map = QuerySqlCompiler.GetRelationshipAliasMap(plan);
        Assert.Equal("r1", map["customer"]);
        Assert.Equal("r2", map["customer.product"]);
    }

    [Fact]
    public void Compile_NestedProjectInsideExists_JoinsInsideSubqueryWithoutOuterColumns()
    {
        var child = CompilationTestData.ProductExistsForItem(
            scope: RecordScopeAst.OwnedBySelf(),
            filter: CompilationTestData.ParseFilter("""{"operator":"eq","field_id":"name","value":"Widget"}"""),
            projection: [new QueryProjectionItem("name")]);
        var parent = CompilationTestData.ItemsExists(children: [child]);
        var plan = CompilationTestData.Plan(relationships: [parent]);

        var command = _compiler.Compile(plan);

        Assert.Contains("EXISTS (SELECT 1 FROM business.business_record r1\nLEFT JOIN business.business_record r2 ON ", command.Sql);
        Assert.Contains("r2.id = (r1.data ->> 'product_id')::uuid", command.Sql);
        Assert.Contains("((r2.data ->> 'name') = @p5)", command.Sql);
        Assert.Equal("Widget", CompilationTestData.Parameter(command, "@p5").Value);
        Assert.DoesNotContain("r2_id", command.Sql, StringComparison.Ordinal);
        Assert.DoesNotContain("r2_data", command.Sql, StringComparison.Ordinal);
    }

    [Fact]
    public void Compile_OffsetPagination_EmitsLimitOffsetAndSharedCountSql()
    {
        var plan = CompilationTestData.Plan(
            filter: CompilationTestData.ParseFilter("""{"operator":"eq","field_id":"order_no","value":"SO-1"}"""),
            recordScope: RecordScopeAst.OwnedBySelf(),
            page: 3,
            pageSize: 25);

        var command = _compiler.Compile(plan);

        Assert.Contains("LIMIT @p4 OFFSET @p5", command.Sql);
        Assert.Equal(25, CompilationTestData.Parameter(command, "@p4").Value);
        Assert.Equal(50L, CompilationTestData.Parameter(command, "@p5").Value);

        Assert.NotNull(command.CountSql);
        Assert.StartsWith("SELECT COUNT(*) AS total_count FROM business.business_record r0\nWHERE ", command.CountSql);
        Assert.Contains("r0.application_id = @p0", command.CountSql);
        Assert.Contains("r0.entity_id = @p1", command.CountSql);
        Assert.Contains("r0.deleted_at IS NULL", command.CountSql);
        Assert.Contains("(r0.owner_user_id = @p2)", command.CountSql);
        Assert.Contains("((r0.data ->> 'order_no') = @p3)", command.CountSql);
        Assert.DoesNotContain("ORDER BY", command.CountSql, StringComparison.Ordinal);
        Assert.DoesNotContain("LIMIT", command.CountSql, StringComparison.Ordinal);
        Assert.DoesNotContain("OFFSET", command.CountSql, StringComparison.Ordinal);
    }

    [Fact]
    public void Compile_ExplicitSort_AddsDeterministicIdTieBreaker()
    {
        var plan = CompilationTestData.Plan(
            sort:
            [
                new SortSpec("order_date", "desc"),
                new SortSpec("order_no", "asc")
            ]);

        var command = _compiler.Compile(plan);

        Assert.Contains(
            "ORDER BY (r0.data ->> 'order_date') DESC NULLS LAST, (r0.data ->> 'order_no') ASC NULLS LAST, r0.id ASC NULLS LAST",
            command.Sql);
    }

    [Fact]
    public void Compile_CursorPagination_EmitsKeysetPredicateAndLookaheadLimit()
    {
        var sort = new[] { new SortSpec("order_no", "asc") };
        var orderId = Guid.Parse("12345678-1234-1234-1234-123456789012");
        var basePlan = CompilationTestData.Plan(sort: sort, paginationMode: "cursor", pageSize: 10);
        var cursor = _cursorProtector.Encode(new QueryCursorPayload(
            ["order_no:asc", "id:asc"],
            ["SO-1", orderId.ToString("D")],
            QueryCursorBinding.Compute(basePlan)));
        var plan = basePlan with { Cursor = cursor };

        var command = _compiler.Compile(plan);

        Assert.Null(command.CountSql);
        Assert.Contains("ORDER BY (r0.data ->> 'order_no') ASC NULLS LAST, r0.id ASC NULLS LAST", command.Sql);
        Assert.Contains("(r0.data ->> 'order_no') > @p2", command.Sql);
        Assert.Contains("(r0.data ->> 'order_no') IS NULL", command.Sql);
        Assert.Contains("((r0.data ->> 'order_no') = @p2) AND (r0.id > @p3", command.Sql);
        Assert.Contains("LIMIT @p4", command.Sql);
        Assert.DoesNotContain("OFFSET", command.Sql, StringComparison.Ordinal);
        Assert.Equal("SO-1", CompilationTestData.Parameter(command, "@p2").Value);
        Assert.Equal(orderId, CompilationTestData.Parameter(command, "@p3").Value);
        Assert.Equal(11, CompilationTestData.Parameter(command, "@p4").Value);
    }

    [Fact]
    public void Compile_CursorPagination_DescendingSortUsesLessThan()
    {
        var sort = new[] { new SortSpec("order_no", "desc") };
        var orderId = Guid.Parse("12345678-1234-1234-1234-123456789012");
        var basePlan = CompilationTestData.Plan(sort: sort, paginationMode: "cursor", pageSize: 5);
        var cursor = _cursorProtector.Encode(new QueryCursorPayload(
            ["order_no:desc", "id:asc"],
            ["SO-9", orderId.ToString("D")],
            QueryCursorBinding.Compute(basePlan)));
        var plan = basePlan with { Cursor = cursor };

        var command = _compiler.Compile(plan);

        Assert.Contains("ORDER BY (r0.data ->> 'order_no') DESC NULLS LAST, r0.id ASC NULLS LAST", command.Sql);
        Assert.Contains("(r0.data ->> 'order_no') < @p2 OR (r0.data ->> 'order_no') IS NULL", command.Sql);
        Assert.Equal("SO-9", CompilationTestData.Parameter(command, "@p2").Value);
        Assert.Equal(6, CompilationTestData.Parameter(command, "@p4").Value);
    }

    [Fact]
    public void Compile_CursorPagination_NullCursorValueUsesIsNullEqualityPrefix()
    {
        var sort = new[] { new SortSpec("order_no", "asc") };
        var orderId = Guid.Parse("12345678-1234-1234-1234-123456789012");
        var basePlan = CompilationTestData.Plan(sort: sort, paginationMode: "cursor", pageSize: 10);
        var cursor = _cursorProtector.Encode(new QueryCursorPayload(
            ["order_no:asc", "id:asc"],
            [null, orderId.ToString("D")],
            QueryCursorBinding.Compute(basePlan)));
        var plan = basePlan with { Cursor = cursor };

        var command = _compiler.Compile(plan);

        Assert.Contains("((r0.data ->> 'order_no') IS NULL) AND (r0.id > @p2", command.Sql);
        Assert.Equal(orderId, CompilationTestData.Parameter(command, "@p2").Value);
        Assert.Equal(11, CompilationTestData.Parameter(command, "@p3").Value);
    }

    [Fact]
    public void Compile_CursorPagination_InvalidCursorOrSortMismatch_IsRejected()
    {
        var invalid = CompilationTestData.Plan(
            sort: [new SortSpec("order_no", "asc")],
            paginationMode: "cursor",
            cursor: "not-a-valid-cursor");
        var invalidException = Assert.Throws<QueryException>(() => _compiler.Compile(invalid));
        Assert.Equal(QueryErrorCodes.QueryPaginationInvalid, invalidException.Code);
        Assert.Equal(400, invalidException.HttpStatusCode);

        var ascPlan = CompilationTestData.Plan(
            sort: [new SortSpec("order_no", "asc")],
            paginationMode: "cursor");
        var descPlan = ascPlan with { Sort = [new SortSpec("order_no", "desc")] };
        var mismatchedCursor = _cursorProtector.Encode(new QueryCursorPayload(
            ["order_no:desc", "id:asc"],
            ["SO-1", Guid.NewGuid().ToString("D")],
            QueryCursorBinding.Compute(descPlan)));
        var mismatched = ascPlan with { Cursor = mismatchedCursor };
        var mismatchException = Assert.Throws<QueryException>(() => _compiler.Compile(mismatched));
        Assert.Equal(QueryErrorCodes.QueryPaginationInvalid, mismatchException.Code);
        Assert.Equal(400, mismatchException.HttpStatusCode);
    }

    [Fact]
    public void Compile_CursorPagination_TamperedToken_IsRejected()
    {
        var basePlan = CompilationTestData.Plan(
            sort: [new SortSpec("order_no", "asc")],
            paginationMode: "cursor");
        var cursor = _cursorProtector.Encode(new QueryCursorPayload(
            ["order_no:asc", "id:asc"],
            ["SO-1", Guid.NewGuid().ToString("D")],
            QueryCursorBinding.Compute(basePlan)));

        // Flip one character in the payload segment and one in the signature segment.
        var separator = cursor.IndexOf('.');
        var tamperedPayload = (cursor[0] == 'A' ? 'B' : 'A') + cursor[1..];
        var tamperedSignature = cursor[..(separator + 1)]
            + (cursor[separator + 1] == 'A' ? 'B' : 'A')
            + cursor[(separator + 2)..];

        foreach (var tampered in new[] { tamperedPayload, tamperedSignature })
        {
            var exception = Assert.Throws<QueryException>(
                () => _compiler.Compile(basePlan with { Cursor = tampered }));
            Assert.Equal(QueryErrorCodes.QueryPaginationInvalid, exception.Code);
            Assert.Equal(400, exception.HttpStatusCode);
        }
    }

    [Fact]
    public void Compile_CursorPagination_BoundContextChanges_AreRejected()
    {
        var sort = new[] { new SortSpec("order_no", "asc") };
        var basePlan = CompilationTestData.Plan(sort: sort, paginationMode: "cursor");
        var cursor = _cursorProtector.Encode(new QueryCursorPayload(
            ["order_no:asc", "id:asc"],
            ["SO-1", Guid.NewGuid().ToString("D")],
            QueryCursorBinding.Compute(basePlan)));

        var differentFilter = basePlan with
        {
            Cursor = cursor,
            Filter = CompilationTestData.ParseFilter("""{"operator":"eq","field_id":"order_no","value":"SO-1"}""")
        };
        var differentPrincipal = basePlan with
        {
            Cursor = cursor,
            Principal = basePlan.Principal with { PrincipalId = Guid.NewGuid() }
        };
        var differentDepartment = basePlan with
        {
            Cursor = cursor,
            Principal = basePlan.Principal with { ActiveDepartmentId = Guid.NewGuid() }
        };
        var differentDefinitionVersion = basePlan with { Cursor = cursor, EntityDefinitionVersion = 2 };
        var differentEntity = basePlan with { Cursor = cursor, EntityCode = "customer" };

        foreach (var plan in new[]
                 {
                     differentFilter,
                     differentPrincipal,
                     differentDepartment,
                     differentDefinitionVersion,
                     differentEntity
                 })
        {
            var exception = Assert.Throws<QueryException>(() => _compiler.Compile(plan));
            Assert.Equal(QueryErrorCodes.QueryPaginationInvalid, exception.Code);
        }
    }

    [Fact]
    public void Compile_CursorPagination_ExpiredCursor_IsRejected()
    {
        var time = new MutableTimeProvider(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));
        var protector = new HmacQueryCursorProtector(CursorKey, TimeSpan.FromMinutes(1), time);
        var compiler = new QuerySqlCompiler(new RecordScopeSqlCompiler(), protector);
        var basePlan = CompilationTestData.Plan(
            sort: [new SortSpec("order_no", "asc")],
            paginationMode: "cursor");
        var cursor = protector.Encode(new QueryCursorPayload(
            ["order_no:asc", "id:asc"],
            ["SO-1", Guid.NewGuid().ToString("D")],
            QueryCursorBinding.Compute(basePlan)));

        time.Advance(TimeSpan.FromMinutes(2));

        var exception = Assert.Throws<QueryException>(() => compiler.Compile(basePlan with { Cursor = cursor }));
        Assert.Equal(QueryErrorCodes.QueryPaginationInvalid, exception.Code);
        Assert.Equal(400, exception.HttpStatusCode);
    }

    [Fact]
    public void Compile_DefaultCursorPagination_UsesModifiedAtAndIdKeyset()
    {
        var orderId = Guid.Parse("12345678-1234-1234-1234-123456789012");
        var basePlan = CompilationTestData.Plan(paginationMode: "cursor", pageSize: 20);
        var cursor = _cursorProtector.Encode(new QueryCursorPayload(
            ["modified_at:desc", "id:asc"],
            ["2026-01-01T00:00:00.0000000+00:00", orderId.ToString("D")],
            QueryCursorBinding.Compute(basePlan)));
        var plan = basePlan with { Cursor = cursor };

        var command = _compiler.Compile(plan);

        Assert.Contains("ORDER BY r0.modified_at DESC NULLS LAST, r0.id ASC NULLS LAST", command.Sql);
        Assert.Contains("r0.modified_at < @p2 OR r0.modified_at IS NULL", command.Sql);
        Assert.Contains("r0.id > @p3", command.Sql);
        Assert.IsType<DateTimeOffset>(CompilationTestData.Parameter(command, "@p2").Value);
        Assert.Equal(orderId, CompilationTestData.Parameter(command, "@p3").Value);
        Assert.Equal(21, CompilationTestData.Parameter(command, "@p4").Value);
    }

    [Fact]
    public void Compile_AggregatePlan_IsRejectedByListCompiler()
    {
        var plan = CompilationTestData.Plan(isAggregate: true);

        var exception = Assert.Throws<QueryException>(() => _compiler.Compile(plan));

        Assert.Equal(QueryErrorCodes.QuerySchemaInvalid, exception.Code);
        Assert.Equal(422, exception.HttpStatusCode);
    }

    [Fact]
    public void Compile_ProjectModeOnToManyRelationship_IsRejectedAsFanoutRisk()
    {
        var toMany = CompilationTestData.ItemsExists(mode: "project");
        var toManyPlan = CompilationTestData.Plan(relationships: [toMany]);
        var toManyException = Assert.Throws<QueryException>(() => _compiler.Compile(toManyPlan));
        Assert.Equal(QueryErrorCodes.QueryFanoutRisk, toManyException.Code);
        Assert.Equal(422, toManyException.HttpStatusCode);

        var manyToMany = CompilationTestData.ProductTagsExists(mode: "project");
        var manyToManyPlan = CompilationTestData.Plan(
            relationships: [manyToMany],
            fields: CompilationTestData.ProductFields());
        var manyToManyException = Assert.Throws<QueryException>(() => _compiler.Compile(manyToManyPlan));
        Assert.Equal(QueryErrorCodes.QueryFanoutRisk, manyToManyException.Code);
    }

    [Fact]
    public void Compile_InvalidFieldIdentifiersAndUnknownFields_AreRejected()
    {
        var invalidProjection = CompilationTestData.Plan(projection: [new QueryProjectionItem("bad-id")]);
        var invalidProjectionException = Assert.Throws<QueryException>(() => _compiler.Compile(invalidProjection));
        Assert.Equal(QueryErrorCodes.QuerySchemaInvalid, invalidProjectionException.Code);

        var invalidFilter = CompilationTestData.Plan(
            filter: new FilterConditionNode("bad id", "eq", CompilationTestData.Json("\"x\""), null));
        var invalidFilterException = Assert.Throws<QueryException>(() => _compiler.Compile(invalidFilter));
        Assert.Equal(QueryErrorCodes.QuerySchemaInvalid, invalidFilterException.Code);

        var unknownField = CompilationTestData.Plan(
            filter: new FilterConditionNode("missing_field", "eq", CompilationTestData.Json("\"x\""), null));
        var unknownFieldException = Assert.Throws<QueryException>(() => _compiler.Compile(unknownField));
        Assert.Equal(QueryErrorCodes.QueryFieldUnknown, unknownFieldException.Code);

        var invalidSort = CompilationTestData.Plan(sort: [new SortSpec("order_no", "sideways")]);
        var invalidSortException = Assert.Throws<QueryException>(() => _compiler.Compile(invalidSort));
        Assert.Equal(QueryErrorCodes.QuerySortInvalid, invalidSortException.Code);
    }

    [Fact]
    public void Compile_InvalidFilterValueType_IsRejected()
    {
        var plan = CompilationTestData.Plan(
            filter: new FilterConditionNode("stock_qty", "eq", CompilationTestData.Json("\"not-a-number\""), null));

        var exception = Assert.Throws<QueryException>(() => _compiler.Compile(plan));

        Assert.Equal(QueryErrorCodes.QueryValueTypeMismatch, exception.Code);
        Assert.Equal(400, exception.HttpStatusCode);
    }

    [Fact]
    public void Compile_RelationshipAliasMap_AccountsForJunctionAlias()
    {
        var plan = CompilationTestData.Plan(
            relationships: [CompilationTestData.ProductTagsExists()],
            fields: CompilationTestData.ProductFields());

        var map = QuerySqlCompiler.GetRelationshipAliasMap(plan);

        Assert.Equal("r2", map["tags"]);
        var command = _compiler.Compile(plan);
        Assert.Contains("business.record_relation r1 INNER JOIN business.business_record r2", command.Sql);
    }

    [Fact]
    public async Task Compile_ValidatedOrderQuery_ProducesAuthorizedSql()
    {
        var fixture = new QueryValidationFixture();
        fixture.Pdp.Handler = request => request.EntityCode == QueryValidationTestData.SalesOrder
            ? FakeAuthorizationPdp.Permit(request, RecordScopeAst.OwnedBySelf())
            : FakeAuthorizationPdp.Permit(request);
        var request = QueryValidationTestData.Query(
            QueryValidationTestData.SalesOrder,
            projection:
            [
                new QueryProjectionItem("order_no"),
                new QueryProjectionItem("total_amount")
            ],
            filter: QueryValidationTestData.Json(
                """{"operator":"and","conditions":[{"field_id":"business_status","operator":"eq","value":"submitted"}]}"""),
            sort: [new SortSpec("order_date", "desc")],
            pagination: new PaginationSpec("offset", 2, 50, null));

        var plan = await fixture.Validator.ValidateAndAuthorizeAsync(
            QueryValidationTestData.ApplicationCode,
            request,
            QueryValidationTestData.Principal);
        var command = _compiler.Compile(plan);

        Assert.Contains("r0.application_id = @p0", command.Sql);
        Assert.Contains("r0.entity_id = @p1", command.Sql);
        Assert.Contains("(r0.owner_user_id = @p2)", command.Sql);
        Assert.Contains("((r0.data ->> 'business_status') = @p3)", command.Sql);
        Assert.Contains("ORDER BY (r0.data ->> 'order_date') DESC NULLS LAST, r0.id ASC NULLS LAST", command.Sql);
        Assert.Contains("LIMIT @p4 OFFSET @p5", command.Sql);
        Assert.Equal(QueryValidationTestData.ApplicationDbId, CompilationTestData.Parameter(command, "@p0").Value);
        Assert.Equal(QueryValidationTestData.Principal.PrincipalId, CompilationTestData.Parameter(command, "@p2").Value);
        Assert.Equal("submitted", CompilationTestData.Parameter(command, "@p3").Value);
        Assert.Equal(50, CompilationTestData.Parameter(command, "@p4").Value);
        Assert.Equal(50L, CompilationTestData.Parameter(command, "@p5").Value);
        Assert.NotNull(command.CountSql);
        Assert.Contains("(r0.owner_user_id = @p2)", command.CountSql);
    }

    [Fact]
    public async Task Compile_ValidatedProjectRelationship_PutsTargetScopeInOnClause()
    {
        var fixture = new QueryValidationFixture();
        fixture.Pdp.Handler = request => request.EntityCode == QueryValidationTestData.Customer
            ? FakeAuthorizationPdp.Permit(request, RecordScopeAst.OwnedBySelf())
            : FakeAuthorizationPdp.Permit(request);
        var request = QueryValidationTestData.Query(
            QueryValidationTestData.SalesOrder,
            relationships:
            [
                new QueryRelationshipSpec(
                    "customer_orders",
                    "customer",
                    "project",
                    [new QueryProjectionItem("name")])
            ]);

        var plan = await fixture.Validator.ValidateAndAuthorizeAsync(
            QueryValidationTestData.ApplicationCode,
            request,
            QueryValidationTestData.Principal);
        var command = _compiler.Compile(plan);

        var lines = Lines(command.Sql);
        var joinLine = lines.Single(line => line.StartsWith("LEFT JOIN business.business_record r1 ON ", StringComparison.Ordinal));
        Assert.Contains("r1.id = (r0.data ->> 'customer_id')::uuid", joinLine);
        Assert.Contains("r1.deleted_at IS NULL", joinLine);
        Assert.Contains("(r1.owner_user_id = @p3)", joinLine);
        Assert.Equal(QueryValidationTestData.Principal.PrincipalId, CompilationTestData.Parameter(command, "@p3").Value);
        var whereLine = lines.Single(line => line.StartsWith("WHERE ", StringComparison.Ordinal));
        Assert.DoesNotContain("r1.owner_user_id", whereLine, StringComparison.Ordinal);
        Assert.Contains("r1.id AS r1_id", command.Sql);
    }

    [Fact]
    public async Task Compile_ValidatedExistsRelationship_UsesExistsWithTargetScope()
    {
        var fixture = new QueryValidationFixture();
        fixture.Pdp.Handler = request => request.EntityCode == QueryValidationTestData.SalesOrderItem
            ? FakeAuthorizationPdp.Permit(request, RecordScopeAst.OwnedBySelf())
            : FakeAuthorizationPdp.Permit(request);
        var request = QueryValidationTestData.Query(
            QueryValidationTestData.SalesOrder,
            relationships:
            [
                new QueryRelationshipSpec(
                    "order_items",
                    "items",
                    "exists",
                    [new QueryProjectionItem("quantity")],
                    Filter: QueryValidationTestData.Json("""{"operator":"gt","field_id":"quantity","value":1}"""))
            ]);

        var plan = await fixture.Validator.ValidateAndAuthorizeAsync(
            QueryValidationTestData.ApplicationCode,
            request,
            QueryValidationTestData.Principal);
        var command = _compiler.Compile(plan);

        Assert.Contains("EXISTS (SELECT 1 FROM business.business_record r1 WHERE ", command.Sql);
        Assert.Contains("(r1.data ->> 'sales_order_id')::uuid = r0.id", command.Sql);
        Assert.Contains("(r1.owner_user_id = @p3)", command.Sql);
        Assert.Contains("((r1.data -> 'quantity' ->> 'value')::numeric > @p4)", command.Sql);
        Assert.DoesNotContain("LEFT JOIN", command.Sql, StringComparison.Ordinal);
        Assert.Equal(QueryValidationTestData.Principal.PrincipalId, CompilationTestData.Parameter(command, "@p3").Value);
        Assert.Equal(1m, CompilationTestData.Parameter(command, "@p4").Value);
    }

    [Fact]
    public async Task Compile_ValidatedManyToManyExists_UsesJunctionTable()
    {
        var fixture = new QueryValidationFixture();
        var request = QueryValidationTestData.Query(
            QueryValidationTestData.Product,
            relationships:
            [
                new QueryRelationshipSpec(
                    "product_tags",
                    "tags",
                    "exists",
                    [new QueryProjectionItem("tag_name")])
            ]);

        var plan = await fixture.Validator.ValidateAndAuthorizeAsync(
            QueryValidationTestData.ApplicationCode,
            request,
            QueryValidationTestData.Principal);
        var relation = Assert.Single(plan.Relationships);
        var command = _compiler.Compile(plan);

        Assert.Contains(
            "EXISTS (SELECT 1 FROM business.record_relation r1 INNER JOIN business.business_record r2 ON r2.id = r1.target_record_id WHERE ",
            command.Sql);
        Assert.Contains("r1.relationship_id = @p2", command.Sql);
        Assert.Equal(relation.RelationshipDbId, CompilationTestData.Parameter(command, "@p2").Value);
        Assert.Equal(relation.TargetEntityDbId, CompilationTestData.Parameter(command, "@p3").Value);
    }

    [Fact]
    public async Task Compile_ValidatedNestedProjectInsideExists_CompilesInsideSubquery()
    {
        var fixture = new QueryValidationFixture();
        fixture.Resolver.AddRelationship(QueryValidationTestData.Relationship(
            "item_product_v2",
            "one_to_many",
            QueryValidationTestData.Product,
            QueryValidationTestData.SalesOrderItem,
            "product_id"));
        var request = QueryValidationTestData.Query(
            QueryValidationTestData.SalesOrder,
            relationships:
            [
                new QueryRelationshipSpec(
                    "order_items",
                    "items",
                    "exists",
                    [new QueryProjectionItem("quantity")],
                    Relationships:
                    [
                        new QueryRelationshipSpec(
                            "item_product_v2",
                            "product",
                            "project",
                            [new QueryProjectionItem("name")])
                    ])
            ]);

        var plan = await fixture.Validator.ValidateAndAuthorizeAsync(
            QueryValidationTestData.ApplicationCode,
            request,
            QueryValidationTestData.Principal);
        var command = _compiler.Compile(plan);

        Assert.Contains("EXISTS (SELECT 1 FROM business.business_record r1\nLEFT JOIN business.business_record r2 ON ", command.Sql);
        Assert.Contains("r2.id = (r1.data ->> 'product_id')::uuid", command.Sql);
        Assert.DoesNotContain("r2_id", command.Sql, StringComparison.Ordinal);
        Assert.DoesNotContain("r2_data", command.Sql, StringComparison.Ordinal);
    }
}

internal sealed class MutableTimeProvider : TimeProvider
{
    private DateTimeOffset _utcNow;

    public MutableTimeProvider(DateTimeOffset start)
    {
        _utcNow = start;
    }

    public override DateTimeOffset GetUtcNow() => _utcNow;

    public void Advance(TimeSpan delta) => _utcNow = _utcNow.Add(delta);
}
