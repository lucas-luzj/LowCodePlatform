using LowCodePlatform.Authorization.Contracts;
using LowCodePlatform.Query.Contracts;
using Xunit;

namespace LowCodePlatform.Query.UnitTests.Validation;

public sealed class QueryFieldUsageValidatorTests
{
    private static IReadOnlyDictionary<string, FieldPolicyRule> Policies(
        string field,
        FieldPermissionLevel level,
        params string[] usages) =>
        new Dictionary<string, FieldPolicyRule>(StringComparer.Ordinal)
        {
            [field] = new FieldPolicyRule(level, null, usages)
        };

    private static async Task ExpectAsync(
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
    }

    [Fact]
    public async Task Projection_WithReadUsage_IsAllowed()
    {
        var fixture = new QueryValidationFixture();
        fixture.Pdp.Handler = request => FakeAuthorizationPdp.Permit(
            request,
            fieldPolicies: Policies("order_no", FieldPermissionLevel.Read, "read"));
        var request = QueryValidationTestData.Query(
            QueryValidationTestData.SalesOrder,
            projection: [new QueryProjectionItem("order_no")]);

        var plan = await fixture.Validator.ValidateAndAuthorizeAsync(
            QueryValidationTestData.ApplicationCode,
            request,
            QueryValidationTestData.Principal);

        Assert.Single(plan.Projection);
    }

    [Fact]
    public async Task Projection_WithUsageWhitelistMissingRead_ThrowsUsageForbidden()
    {
        var fixture = new QueryValidationFixture();
        fixture.Pdp.Handler = request => FakeAuthorizationPdp.Permit(
            request,
            fieldPolicies: Policies("order_no", FieldPermissionLevel.Read, "filter"));
        var request = QueryValidationTestData.Query(
            QueryValidationTestData.SalesOrder,
            projection: [new QueryProjectionItem("order_no")]);

        await ExpectAsync(fixture, request, QueryErrorCodes.QueryFieldUsageForbidden, 403);
    }

    [Fact]
    public async Task Filter_WithUsageWhitelistMissingFilter_ThrowsUsageForbidden()
    {
        var fixture = new QueryValidationFixture();
        fixture.Pdp.Handler = request => FakeAuthorizationPdp.Permit(
            request,
            fieldPolicies: Policies("business_status", FieldPermissionLevel.Read, "read"));
        var request = QueryValidationTestData.Query(
            QueryValidationTestData.SalesOrder,
            filter: QueryValidationTestData.Json("""
                {
                  "operator": "and",
                  "conditions": [
                    { "field_id": "business_status", "operator": "eq", "value": "submitted" }
                  ]
                }
                """));

        await ExpectAsync(fixture, request, QueryErrorCodes.QueryFieldUsageForbidden, 403);
    }

    [Fact]
    public async Task Sort_WithUsageWhitelistMissingSort_ThrowsUsageForbidden()
    {
        var fixture = new QueryValidationFixture();
        fixture.Pdp.Handler = request => FakeAuthorizationPdp.Permit(
            request,
            fieldPolicies: Policies("order_date", FieldPermissionLevel.Read, "read", "filter"));
        var request = QueryValidationTestData.Query(
            QueryValidationTestData.SalesOrder,
            sort: [new SortSpec("order_date", "desc")]);

        await ExpectAsync(fixture, request, QueryErrorCodes.QueryFieldUsageForbidden, 403);
    }

    [Fact]
    public async Task GroupBy_WithUsageWhitelistMissingRead_ThrowsUsageForbidden()
    {
        var fixture = new QueryValidationFixture();
        fixture.Pdp.Handler = request => FakeAuthorizationPdp.Permit(
            request,
            fieldPolicies: Policies("business_status", FieldPermissionLevel.Read, "filter", "sort"));
        var request = QueryValidationTestData.Query(
            QueryValidationTestData.SalesOrder,
            groupBy: ["business_status"]);

        await ExpectAsync(fixture, request, QueryErrorCodes.QueryFieldUsageForbidden, 403);
    }

    [Fact]
    public async Task Aggregate_WithUsageWhitelistMissingAggregate_ThrowsUsageForbidden()
    {
        var fixture = new QueryValidationFixture();
        fixture.Pdp.Handler = request => FakeAuthorizationPdp.Permit(
            request,
            fieldPolicies: Policies("order_no", FieldPermissionLevel.Read, "read", "filter", "sort"));
        var request = QueryValidationTestData.Query(
            QueryValidationTestData.SalesOrder,
            aggregates: [new AggregateSpec("count", "order_no", "cnt")]);

        await ExpectAsync(fixture, request, QueryErrorCodes.QueryFieldUsageForbidden, 403);
    }

    [Fact]
    public async Task Aggregate_WithAggregateUsage_IsAllowed()
    {
        var fixture = new QueryValidationFixture();
        fixture.Pdp.Handler = request => FakeAuthorizationPdp.Permit(
            request,
            fieldPolicies: Policies("order_no", FieldPermissionLevel.Read, "read", "aggregate"));
        var request = QueryValidationTestData.Query(
            QueryValidationTestData.SalesOrder,
            aggregates: [new AggregateSpec("count", "order_no", "cnt")]);

        var plan = await fixture.Validator.ValidateAndAuthorizeAsync(
            QueryValidationTestData.ApplicationCode,
            request,
            QueryValidationTestData.Principal);

        Assert.True(plan.IsAggregate);
    }

    [Fact]
    public async Task LegacyPolicyWithoutUsages_AllowsProjectionFilterSortAndAggregate()
    {
        var fixture = new QueryValidationFixture();
        fixture.Pdp.Handler = request => FakeAuthorizationPdp.Permit(
            request,
            fieldPolicies: new Dictionary<string, FieldPolicyRule>(StringComparer.Ordinal)
            {
                ["business_status"] = new(FieldPermissionLevel.Read)
            });
        var request = QueryValidationTestData.Query(
            QueryValidationTestData.SalesOrder,
            projection: [new QueryProjectionItem("business_status")],
            filter: QueryValidationTestData.Json("""
                {
                  "operator": "and",
                  "conditions": [
                    { "field_id": "business_status", "operator": "eq", "value": "submitted" }
                  ]
                }
                """),
            groupBy: ["business_status"],
            aggregates: [new AggregateSpec("count", "business_status", "cnt")],
            sort: [new SortSpec("business_status", "asc")]);

        var plan = await fixture.Validator.ValidateAndAuthorizeAsync(
            QueryValidationTestData.ApplicationCode,
            request,
            QueryValidationTestData.Principal);

        Assert.True(plan.IsAggregate);
    }

    [Fact]
    public async Task HiddenFieldWithAllUsages_StillThrowsReadFieldForbidden()
    {
        var fixture = new QueryValidationFixture();
        fixture.Pdp.Handler = request => FakeAuthorizationPdp.Permit(
            request,
            fieldPolicies: new Dictionary<string, FieldPolicyRule>(StringComparer.Ordinal)
            {
                ["business_status"] = new(
                    FieldPermissionLevel.Hidden,
                    null,
                    ["read", "filter", "sort", "aggregate"])
            });
        var request = QueryValidationTestData.Query(
            QueryValidationTestData.SalesOrder,
            filter: QueryValidationTestData.Json("""
                {
                  "operator": "and",
                  "conditions": [
                    { "field_id": "business_status", "operator": "eq", "value": "submitted" }
                  ]
                }
                """));

        await ExpectAsync(fixture, request, QueryErrorCodes.QueryFieldForbidden, 403);
    }

    [Fact]
    public async Task RelationshipFilter_WithUsageWhitelistMissingFilter_ThrowsUsageForbidden()
    {
        var fixture = new QueryValidationFixture();
        var customerPolicies = Policies("name", FieldPermissionLevel.Read, "read");
        fixture.Pdp.Handler = request => request.EntityCode == QueryValidationTestData.Customer
            ? FakeAuthorizationPdp.Permit(request, fieldPolicies: customerPolicies)
            : FakeAuthorizationPdp.Permit(request);
        var request = QueryValidationTestData.Query(
            QueryValidationTestData.SalesOrder,
            relationships:
            [
                new QueryRelationshipSpec(
                    "order_customer",
                    "customer",
                    "project",
                    Filter: QueryValidationTestData.Json("""
                        { "operator": "eq", "field_id": "name", "value": "客户一" }
                        """))
            ]);

        await ExpectAsync(fixture, request, QueryErrorCodes.QueryFieldUsageForbidden, 403);
    }

    [Fact]
    public async Task RelationshipProjection_WithUsageWhitelistMissingRead_ThrowsUsageForbidden()
    {
        var fixture = new QueryValidationFixture();
        var customerPolicies = Policies("name", FieldPermissionLevel.Read, "filter");
        fixture.Pdp.Handler = request => request.EntityCode == QueryValidationTestData.Customer
            ? FakeAuthorizationPdp.Permit(request, fieldPolicies: customerPolicies)
            : FakeAuthorizationPdp.Permit(request);
        var request = QueryValidationTestData.Query(
            QueryValidationTestData.SalesOrder,
            relationships:
            [
                new QueryRelationshipSpec(
                    "order_customer",
                    "customer",
                    "project",
                    [new QueryProjectionItem("name")])
            ]);

        await ExpectAsync(fixture, request, QueryErrorCodes.QueryFieldUsageForbidden, 403);
    }

    [Fact]
    public async Task Aggregate_WithRelationships_IsRejectedExplicitly()
    {
        var fixture = new QueryValidationFixture();
        var request = QueryValidationTestData.Query(
            QueryValidationTestData.SalesOrder,
            relationships:
            [
                new QueryRelationshipSpec("order_customer", "customer", "project")
            ],
            aggregates: [new AggregateSpec("count", null, "cnt")]);

        await ExpectAsync(fixture, request, QueryErrorCodes.QueryAggregateInvalid, 422);
    }

    [Fact]
    public async Task Projection_OnDerivedField_IsAllowedForDisplayRuntime()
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
            projection: [new QueryProjectionItem("profit")]);

        var plan = await fixture.Validator.ValidateAndAuthorizeAsync(
            QueryValidationTestData.ApplicationCode,
            request,
            QueryValidationTestData.Principal);

        Assert.Equal("profit", Assert.Single(plan.Projection).FieldId);
        Assert.True(plan.Fields["profit"].IsDerived);
    }

    [Theory]
    [InlineData("filter")]
    [InlineData("sort")]
    [InlineData("group_by")]
    public async Task DerivedField_IsRejectedOutsideDisplayProjection(string usage)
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
        var request = usage switch
        {
            "filter" => QueryValidationTestData.Query(
                "order_with_profit",
                filter: QueryValidationTestData.Json("""{ "operator": "and", "conditions": [{ "field_id": "profit", "operator": "eq", "value": 1 }] }""")),
            "sort" => QueryValidationTestData.Query(
                "order_with_profit",
                sort: [new SortSpec("profit", "asc")]),
            _ => QueryValidationTestData.Query(
                "order_with_profit",
                groupBy: ["profit"])
        };

        await ExpectAsync(fixture, request, QueryErrorCodes.QueryDerivedFieldUnsupported, 422);
    }
}
