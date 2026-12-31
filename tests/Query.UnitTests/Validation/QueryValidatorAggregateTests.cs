using System.Text.Json;
using LowCodePlatform.Query.Contracts;
using Xunit;

namespace LowCodePlatform.Query.UnitTests.Validation;

public sealed class QueryValidatorAggregateTests
{
    private static async Task<QueryException> ExpectQueryExceptionAsync(
        QueryValidationFixture fixture,
        QueryRequest request,
        string code,
        int status)
    {
        var exception = await Assert.ThrowsAsync<QueryException>(() =>
            fixture.Validator.ValidateAndAuthorizeAsync(
                QueryValidationTestData.ApplicationCode,
                request,
                QueryValidationTestData.Principal));

        Assert.Equal(code, exception.Code);
        Assert.Equal(status, exception.HttpStatusCode);
        return exception;
    }

    private static QueryRequest MoneySumQuery(
        IReadOnlyList<string>? groupBy = null,
        JsonElement? filter = null,
        IReadOnlyList<QueryRelationshipSpec>? relationships = null) =>
        QueryValidationTestData.Query(
            QueryValidationTestData.SalesOrder,
            relationships: relationships,
            filter: filter,
            groupBy: groupBy,
            aggregates: [new AggregateSpec("sum", "total_amount", "sum_amount")]);

    [Fact]
    public async Task Validate_CountWithoutFieldId_IsAllowed()
    {
        var fixture = new QueryValidationFixture();
        var request = QueryValidationTestData.Query(
            QueryValidationTestData.SalesOrder,
            aggregates: [new AggregateSpec("count", null, "total")]);

        var plan = await fixture.Validator.ValidateAndAuthorizeAsync(
            QueryValidationTestData.ApplicationCode,
            request,
            QueryValidationTestData.Principal);

        Assert.True(plan.IsAggregate);
        var aggregate = Assert.Single(plan.Aggregates);
        Assert.Equal("count", aggregate.Function);
        Assert.Null(aggregate.FieldId);
    }

    [Theory]
    [InlineData("product", "stock_qty")]
    [InlineData("sales_order_item", "discount")]
    [InlineData("sales_order_item", "quantity")]
    public async Task Validate_SumOnNumericField_IsAllowed(string entityCode, string fieldId)
    {
        var fixture = new QueryValidationFixture();
        var request = QueryValidationTestData.Query(
            entityCode,
            aggregates: [new AggregateSpec("sum", fieldId, "total_value")]);

        var plan = await fixture.Validator.ValidateAndAuthorizeAsync(
            QueryValidationTestData.ApplicationCode,
            request,
            QueryValidationTestData.Principal);

        Assert.True(plan.IsAggregate);
        Assert.Single(plan.Aggregates);
    }

    [Fact]
    public async Task Validate_SumOnStringField_ThrowsAggregateInvalid()
    {
        var fixture = new QueryValidationFixture();
        var request = QueryValidationTestData.Query(
            QueryValidationTestData.SalesOrder,
            aggregates: [new AggregateSpec("sum", "order_no", "bad_sum")]);

        await ExpectQueryExceptionAsync(fixture, request, QueryErrorCodes.QueryAggregateInvalid, 422);
    }

    [Fact]
    public async Task Validate_AvgOnStringField_ThrowsAggregateInvalid()
    {
        var fixture = new QueryValidationFixture();
        var request = QueryValidationTestData.Query(
            QueryValidationTestData.SalesOrder,
            aggregates: [new AggregateSpec("avg", "business_status", "bad_avg")]);

        await ExpectQueryExceptionAsync(fixture, request, QueryErrorCodes.QueryAggregateInvalid, 422);
    }

    [Theory]
    [InlineData("sum")]
    [InlineData("avg")]
    [InlineData("min")]
    [InlineData("max")]
    public async Task Validate_AggregateWithoutFieldId_ThrowsAggregateInvalid(string function)
    {
        var fixture = new QueryValidationFixture();
        var request = QueryValidationTestData.Query(
            QueryValidationTestData.SalesOrder,
            aggregates: [new AggregateSpec(function, null, "agg")]);

        await ExpectQueryExceptionAsync(fixture, request, QueryErrorCodes.QueryAggregateInvalid, 422);
    }

    [Fact]
    public async Task Validate_UnsupportedAggregateFunction_ThrowsAggregateInvalid()
    {
        var fixture = new QueryValidationFixture();
        var request = QueryValidationTestData.Query(
            QueryValidationTestData.SalesOrder,
            aggregates: [new AggregateSpec("median", "total_amount", "med")]);

        await ExpectQueryExceptionAsync(fixture, request, QueryErrorCodes.QueryAggregateInvalid, 422);
    }

    [Fact]
    public async Task Validate_InvalidAggregateAlias_ThrowsSchemaInvalid()
    {
        var fixture = new QueryValidationFixture();
        var request = QueryValidationTestData.Query(
            QueryValidationTestData.SalesOrder,
            aggregates: [new AggregateSpec("count", null, "Total Amount")]);

        await ExpectQueryExceptionAsync(fixture, request, QueryErrorCodes.QuerySchemaInvalid, 400);
    }

    [Fact]
    public async Task Validate_DuplicateAggregateAlias_ThrowsAggregateInvalid()
    {
        var fixture = new QueryValidationFixture();
        var request = QueryValidationTestData.Query(
            QueryValidationTestData.SalesOrder,
            aggregates:
            [
                new AggregateSpec("count", null, "agg"),
                new AggregateSpec("count", null, "agg")
            ]);

        await ExpectQueryExceptionAsync(fixture, request, QueryErrorCodes.QueryAggregateInvalid, 422);
    }

    [Fact]
    public async Task Validate_MoneySumWithoutCurrencyDimensionOrFilter_ThrowsCurrencyMixing()
    {
        var fixture = new QueryValidationFixture();
        var request = MoneySumQuery();

        await ExpectQueryExceptionAsync(
            fixture,
            request,
            QueryErrorCodes.QueryCurrencyMixingForbidden,
            422);
    }

    [Fact]
    public async Task Validate_MoneyAvgWithoutCurrencyDimensionOrFilter_ThrowsCurrencyMixing()
    {
        var fixture = new QueryValidationFixture();
        var request = QueryValidationTestData.Query(
            QueryValidationTestData.SalesOrder,
            aggregates: [new AggregateSpec("avg", "total_amount", "avg_amount")]);

        await ExpectQueryExceptionAsync(
            fixture,
            request,
            QueryErrorCodes.QueryCurrencyMixingForbidden,
            422);
    }

    [Fact]
    public async Task Validate_MoneySumGroupedByCurrencyDimension_IsAllowed()
    {
        var fixture = new QueryValidationFixture();
        var request = MoneySumQuery(groupBy: ["total_amount_currency"]);

        var plan = await fixture.Validator.ValidateAndAuthorizeAsync(
            QueryValidationTestData.ApplicationCode,
            request,
            QueryValidationTestData.Principal);

        Assert.True(plan.IsAggregate);
        Assert.Contains("total_amount_currency", plan.GroupBy);
        Assert.Contains("total_amount_currency", plan.Fields.Keys);
    }

    [Fact]
    public async Task Validate_MoneyAvgGroupedByMoneyField_IsAllowed()
    {
        var fixture = new QueryValidationFixture();
        var request = QueryValidationTestData.Query(
            QueryValidationTestData.SalesOrder,
            groupBy: ["total_amount"],
            aggregates: [new AggregateSpec("avg", "total_amount", "avg_amount")]);

        var plan = await fixture.Validator.ValidateAndAuthorizeAsync(
            QueryValidationTestData.ApplicationCode,
            request,
            QueryValidationTestData.Principal);

        Assert.True(plan.IsAggregate);
    }

    [Fact]
    public async Task Validate_MoneySumGroupedByNonCurrencyField_ThrowsCurrencyMixing()
    {
        var fixture = new QueryValidationFixture();
        var request = MoneySumQuery(groupBy: ["business_status"]);

        await ExpectQueryExceptionAsync(
            fixture,
            request,
            QueryErrorCodes.QueryCurrencyMixingForbidden,
            422);
    }

    [Fact]
    public async Task Validate_MoneySumWithFilterLockingCurrencyObject_IsAllowed()
    {
        var fixture = new QueryValidationFixture();
        var request = MoneySumQuery(filter: QueryValidationTestData.Json("""
            {
              "operator": "and",
              "conditions": [
                { "field_id": "total_amount", "operator": "eq", "value": { "amount": "100.00", "currency": "CNY" } }
              ]
            }
            """));

        var plan = await fixture.Validator.ValidateAndAuthorizeAsync(
            QueryValidationTestData.ApplicationCode,
            request,
            QueryValidationTestData.Principal);

        Assert.True(plan.IsAggregate);
    }

    [Fact]
    public async Task Validate_MoneySumWithCurrencyDimensionEqFilter_IsAllowed()
    {
        var fixture = new QueryValidationFixture();
        var request = MoneySumQuery(filter: QueryValidationTestData.Json("""
            {
              "operator": "and",
              "conditions": [
                { "field_id": "total_amount_currency", "operator": "eq", "value": "CNY" }
              ]
            }
            """));

        var plan = await fixture.Validator.ValidateAndAuthorizeAsync(
            QueryValidationTestData.ApplicationCode,
            request,
            QueryValidationTestData.Principal);

        Assert.True(plan.IsAggregate);
    }

    [Fact]
    public async Task Validate_MoneySumWithCurrencyDimensionInSingleFilter_IsAllowed()
    {
        var fixture = new QueryValidationFixture();
        var request = MoneySumQuery(filter: QueryValidationTestData.Json("""
            {
              "operator": "and",
              "conditions": [
                { "field_id": "total_amount_currency", "operator": "in", "values": ["CNY", "CNY"] }
              ]
            }
            """));

        var plan = await fixture.Validator.ValidateAndAuthorizeAsync(
            QueryValidationTestData.ApplicationCode,
            request,
            QueryValidationTestData.Principal);

        Assert.True(plan.IsAggregate);
    }

    [Fact]
    public async Task Validate_MoneySumWithCurrencyDimensionInMultipleCurrencies_ThrowsCurrencyMixing()
    {
        var fixture = new QueryValidationFixture();
        var request = MoneySumQuery(filter: QueryValidationTestData.Json("""
            {
              "operator": "and",
              "conditions": [
                { "field_id": "total_amount_currency", "operator": "in", "values": ["CNY", "USD"] }
              ]
            }
            """));

        await ExpectQueryExceptionAsync(
            fixture,
            request,
            QueryErrorCodes.QueryCurrencyMixingForbidden,
            422);
    }

    [Fact]
    public async Task Validate_MoneySumWithAndFilterLockingCurrency_IsAllowed()
    {
        var fixture = new QueryValidationFixture();
        var request = MoneySumQuery(filter: QueryValidationTestData.Json("""
            {
              "operator": "and",
              "conditions": [
                { "field_id": "business_status", "operator": "eq", "value": "submitted" },
                { "field_id": "total_amount_currency", "operator": "eq", "value": "CNY" }
              ]
            }
            """));

        var plan = await fixture.Validator.ValidateAndAuthorizeAsync(
            QueryValidationTestData.ApplicationCode,
            request,
            QueryValidationTestData.Principal);

        Assert.True(plan.IsAggregate);
    }

    [Fact]
    public async Task Validate_MoneySumWithOrFilterSameCurrency_IsAllowed()
    {
        var fixture = new QueryValidationFixture();
        var request = MoneySumQuery(filter: QueryValidationTestData.Json("""
            {
              "operator": "or",
              "conditions": [
                {
                  "operator": "and",
                  "conditions": [
                    { "field_id": "total_amount_currency", "operator": "eq", "value": "CNY" }
                  ]
                },
                {
                  "operator": "and",
                  "conditions": [
                    { "field_id": "total_amount", "operator": "eq", "value": { "amount": "1.00", "currency": "CNY" } }
                  ]
                }
              ]
            }
            """));

        var plan = await fixture.Validator.ValidateAndAuthorizeAsync(
            QueryValidationTestData.ApplicationCode,
            request,
            QueryValidationTestData.Principal);

        Assert.True(plan.IsAggregate);
    }

    [Fact]
    public async Task Validate_MoneySumWithOrFilterDifferentCurrencies_ThrowsCurrencyMixing()
    {
        var fixture = new QueryValidationFixture();
        var request = MoneySumQuery(filter: QueryValidationTestData.Json("""
            {
              "operator": "or",
              "conditions": [
                { "field_id": "total_amount_currency", "operator": "eq", "value": "CNY" },
                { "field_id": "total_amount_currency", "operator": "eq", "value": "USD" }
              ]
            }
            """));

        await ExpectQueryExceptionAsync(
            fixture,
            request,
            QueryErrorCodes.QueryCurrencyMixingForbidden,
            422);
    }

    [Fact]
    public async Task Validate_MoneySumWithUnrelatedFilter_ThrowsCurrencyMixing()
    {
        var fixture = new QueryValidationFixture();
        var request = MoneySumQuery(filter: QueryValidationTestData.Json("""
            {
              "operator": "and",
              "conditions": [
                { "field_id": "business_status", "operator": "eq", "value": "submitted" }
              ]
            }
            """));

        await ExpectQueryExceptionAsync(
            fixture,
            request,
            QueryErrorCodes.QueryCurrencyMixingForbidden,
            422);
    }

    [Fact]
    public async Task Validate_AggregateWithRelationship_IsRejectedExplicitly()
    {
        // Previously relationship filters were validated but silently ignored by the aggregate
        // compiler; PCR-004 requires explicit rejection instead of ignoring scope/filter semantics.
        var fixture = new QueryValidationFixture();
        var request = MoneySumQuery(relationships:
        [
            new QueryRelationshipSpec(
                "order_customer",
                "customer",
                "project",
                [new QueryProjectionItem("name")],
                Filter: QueryValidationTestData.Json("""
                    {
                      "operator": "and",
                      "conditions": [
                        { "field_id": "name", "operator": "eq", "value": "示例客户" }
                      ]
                    }
                    """))
        ]);

        await ExpectQueryExceptionAsync(
            fixture,
            request,
            QueryErrorCodes.QueryAggregateInvalid,
            422);
    }

    [Fact]
    public async Task Validate_AggregateOnDerivedField_IsRejectedExplicitly()
    {
        var fixture = new QueryValidationFixture();
        fixture.Resolver.AddEntity(QueryValidationTestData.Entity(
            "order_with_profit",
            """
            [
              { "field_id": "revenue", "type": "money" },
              { "field_id": "profit", "type": "money", "extensions": { "is_computed": true } }
            ]
            """));
        var request = QueryValidationTestData.Query(
            "order_with_profit",
            aggregates: [new AggregateSpec("sum", "profit", "profit_sum")]);

        await ExpectQueryExceptionAsync(
            fixture,
            request,
            QueryErrorCodes.QueryDerivedFieldUnsupported,
            422);
    }

    [Theory]
    [InlineData("min")]
    [InlineData("max")]
    public async Task Validate_MoneyMinMax_DoNotRequireCurrencyDimension(string function)
    {
        var fixture = new QueryValidationFixture();
        var request = QueryValidationTestData.Query(
            QueryValidationTestData.SalesOrder,
            aggregates: [new AggregateSpec(function, "total_amount", "amount_extreme")]);

        var plan = await fixture.Validator.ValidateAndAuthorizeAsync(
            QueryValidationTestData.ApplicationCode,
            request,
            QueryValidationTestData.Principal);

        Assert.True(plan.IsAggregate);
    }

    [Fact]
    public async Task Validate_GroupByCurrencyDimensionAlone_IsAllowed()
    {
        var fixture = new QueryValidationFixture();
        var request = QueryValidationTestData.Query(
            QueryValidationTestData.SalesOrder,
            groupBy: ["total_amount_currency"]);

        var plan = await fixture.Validator.ValidateAndAuthorizeAsync(
            QueryValidationTestData.ApplicationCode,
            request,
            QueryValidationTestData.Principal);

        Assert.True(plan.IsAggregate);
        Assert.Equal("total_amount_currency", Assert.Single(plan.GroupBy));
    }
}
