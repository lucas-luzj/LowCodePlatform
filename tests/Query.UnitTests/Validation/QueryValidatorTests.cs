using LowCodePlatform.Authorization.Contracts;
using LowCodePlatform.Definition.Contracts;
using LowCodePlatform.Query.Contracts;
using Xunit;

namespace LowCodePlatform.Query.UnitTests.Validation;

public sealed class QueryValidatorTests
{
    private static IReadOnlyDictionary<string, FieldPolicyRule> Policies(
        params (string Field, FieldPermissionLevel Level)[] rules)
    {
        var policies = new Dictionary<string, FieldPolicyRule>(StringComparer.Ordinal);
        foreach (var (field, level) in rules)
        {
            policies[field] = new FieldPolicyRule(level);
        }

        return policies;
    }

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

    [Fact]
    public async Task Validate_ValidSingleEntityQuery_BuildsAuthorizedPlan()
    {
        var fixture = new QueryValidationFixture();
        var request = QueryValidationTestData.Query(
            QueryValidationTestData.SalesOrder,
            projection:
            [
                new QueryProjectionItem("order_no"),
                new QueryProjectionItem("total_amount", "amount")
            ],
            filter: QueryValidationTestData.Json("""
                {
                  "operator": "and",
                  "conditions": [
                    { "field_id": "business_status", "operator": "eq", "value": "submitted" }
                  ]
                }
                """),
            sort: [new SortSpec("order_date", "desc")],
            pagination: new PaginationSpec("offset", 2, 50, null));

        var plan = await fixture.Validator.ValidateAndAuthorizeAsync(
            QueryValidationTestData.ApplicationCode,
            request,
            QueryValidationTestData.Principal);

        Assert.Equal(QueryValidationTestData.SalesOrder, plan.EntityCode);
        Assert.Equal(QueryValidationTestData.ApplicationDbId, plan.ApplicationDbId);
        Assert.Equal(QueryValidationTestData.ApplicationCode, plan.ApplicationCode);
        Assert.False(plan.IsAggregate);
        Assert.Equal(2, plan.Projection.Count);
        var group = Assert.IsType<FilterGroupNode>(plan.Filter);
        Assert.Equal("and", group.Operator);
        Assert.Single(plan.Sort);
        Assert.Equal("offset", plan.PaginationMode);
        Assert.Equal(2, plan.Page);
        Assert.Equal(50, plan.PageSize);
        Assert.Equal(RecordScopeAst.KindAll, plan.RecordScope.Kind);
        Assert.Same(QueryValidationTestData.Principal, plan.Principal);
        Assert.Contains("order_no", plan.Fields.Keys);
        Assert.Contains("id", plan.Fields.Keys);
        Assert.Contains("total_amount_currency", plan.Fields.Keys);

        var authRequest = Assert.Single(fixture.Pdp.Requests);
        Assert.Equal("read", authRequest.Action);
        Assert.False(authRequest.RequireAggregate);
        Assert.Equal(QueryValidationTestData.SalesOrder, authRequest.EntityCode);
    }

    [Fact]
    public async Task Validate_OmittedPagination_AppliesDefaults()
    {
        var fixture = new QueryValidationFixture();
        var request = QueryValidationTestData.Query(QueryValidationTestData.SalesOrder);

        var plan = await fixture.Validator.ValidateAndAuthorizeAsync(
            QueryValidationTestData.ApplicationCode,
            request,
            QueryValidationTestData.Principal);

        Assert.Equal("offset", plan.PaginationMode);
        Assert.Equal(1, plan.Page);
        Assert.Equal(QueryContractConstants.DefaultPageSize, plan.PageSize);
        Assert.Null(plan.Cursor);
        Assert.Empty(plan.Projection);
        Assert.Empty(plan.Relationships);
        Assert.Empty(plan.Sort);
    }

    [Fact]
    public async Task Validate_UnknownEntity_ThrowsEntityNotFound()
    {
        var fixture = new QueryValidationFixture();
        var request = QueryValidationTestData.Query("missing_entity");

        await ExpectQueryExceptionAsync(
            fixture,
            request,
            QueryErrorCodes.QueryEntityNotFound,
            404);
    }

    [Fact]
    public async Task Validate_UnpublishedEntity_ThrowsEntityNotPublished()
    {
        var fixture = new QueryValidationFixture();
        fixture.Resolver.AddEntity(QueryValidationTestData.Entity(
            "draft_entity",
            """[{ "field_id": "name", "type": "string" }]""",
            DefinitionLifecycleStatus.Draft));
        var request = QueryValidationTestData.Query("draft_entity");

        await ExpectQueryExceptionAsync(
            fixture,
            request,
            QueryErrorCodes.QueryEntityNotPublished,
            422);
    }

    [Fact]
    public async Task Validate_InvalidSourceEntityId_ThrowsSchemaInvalid()
    {
        var fixture = new QueryValidationFixture();
        var request = QueryValidationTestData.Query("sales_order; DROP TABLE x");

        await ExpectQueryExceptionAsync(
            fixture,
            request,
            QueryErrorCodes.QuerySchemaInvalid,
            400);
    }

    [Fact]
    public async Task Validate_AuthorizationDenied_ThrowsForbiddenAuthorizationException()
    {
        var fixture = new QueryValidationFixture();
        fixture.Pdp.Handler = _ => AuthorizationDecision.Deny(AuthorizationErrorCodes.Forbidden);
        var request = QueryValidationTestData.Query(QueryValidationTestData.SalesOrder);

        var exception = await Assert.ThrowsAsync<AuthorizationException>(() =>
            fixture.Validator.ValidateAndAuthorizeAsync(
                QueryValidationTestData.ApplicationCode,
                request,
                QueryValidationTestData.Principal));

        Assert.Equal(AuthorizationErrorCodes.Forbidden, exception.Code);
        Assert.Equal(403, exception.HttpStatusCode);
    }

    [Fact]
    public async Task Validate_AuthorizationIndeterminate_ThrowsIndeterminateException()
    {
        var fixture = new QueryValidationFixture();
        fixture.Pdp.Handler = _ => AuthorizationDecision.Indeterminate("AUTH_POLICY_BROKEN");
        var request = QueryValidationTestData.Query(QueryValidationTestData.SalesOrder);

        var exception = await Assert.ThrowsAsync<AuthorizationException>(() =>
            fixture.Validator.ValidateAndAuthorizeAsync(
                QueryValidationTestData.ApplicationCode,
                request,
                QueryValidationTestData.Principal));

        Assert.Equal(AuthorizationErrorCodes.Indeterminate, exception.Code);
        Assert.Equal(403, exception.HttpStatusCode);
    }

    [Fact]
    public async Task Validate_AggregateQuery_RequestsAggregateAuthorization()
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
        var authRequest = Assert.Single(fixture.Pdp.Requests);
        Assert.True(authRequest.RequireAggregate);
    }

    [Fact]
    public async Task Validate_GroupByWithoutAggregates_IsTreatedAsAggregateQuery()
    {
        var fixture = new QueryValidationFixture();
        var request = QueryValidationTestData.Query(
            QueryValidationTestData.SalesOrder,
            groupBy: ["business_status"]);

        var plan = await fixture.Validator.ValidateAndAuthorizeAsync(
            QueryValidationTestData.ApplicationCode,
            request,
            QueryValidationTestData.Principal);

        Assert.True(plan.IsAggregate);
        Assert.True(Assert.Single(fixture.Pdp.Requests).RequireAggregate);
    }

    [Fact]
    public async Task Validate_AggregateDenied_ThrowsAggregateForbidden()
    {
        var fixture = new QueryValidationFixture();
        fixture.Pdp.Handler = request => request.RequireAggregate
            ? AuthorizationDecision.Deny(AuthorizationErrorCodes.AggregateForbidden)
            : FakeAuthorizationPdp.Permit(request);
        var request = QueryValidationTestData.Query(
            QueryValidationTestData.SalesOrder,
            aggregates: [new AggregateSpec("count", null, "total")]);

        var exception = await Assert.ThrowsAsync<AuthorizationException>(() =>
            fixture.Validator.ValidateAndAuthorizeAsync(
                QueryValidationTestData.ApplicationCode,
                request,
                QueryValidationTestData.Principal));

        Assert.Equal(AuthorizationErrorCodes.AggregateForbidden, exception.Code);
        Assert.Equal(403, exception.HttpStatusCode);
    }

    [Fact]
    public async Task Validate_PermitWithoutAggregatePermission_IsRejectedForAggregateQuery()
    {
        var fixture = new QueryValidationFixture();
        fixture.Pdp.Handler = request => FakeAuthorizationPdp.Permit(request, allowAggregate: false);
        var request = QueryValidationTestData.Query(
            QueryValidationTestData.SalesOrder,
            aggregates: [new AggregateSpec("count", null, "total")]);

        var exception = await Assert.ThrowsAsync<AuthorizationException>(() =>
            fixture.Validator.ValidateAndAuthorizeAsync(
                QueryValidationTestData.ApplicationCode,
                request,
                QueryValidationTestData.Principal));

        Assert.Equal(AuthorizationErrorCodes.AggregateForbidden, exception.Code);
    }

    [Fact]
    public async Task Validate_UnknownProjectionField_ThrowsFieldUnknown()
    {
        var fixture = new QueryValidationFixture();
        var request = QueryValidationTestData.Query(
            QueryValidationTestData.SalesOrder,
            projection: [new QueryProjectionItem("no_such_field")]);

        await ExpectQueryExceptionAsync(fixture, request, QueryErrorCodes.QueryFieldUnknown, 400);
    }

    [Fact]
    public async Task Validate_NonWhitelistedSystemField_ThrowsFieldUnknown()
    {
        var fixture = new QueryValidationFixture();
        var request = QueryValidationTestData.Query(
            QueryValidationTestData.SalesOrder,
            projection: [new QueryProjectionItem("deleted_at")]);

        await ExpectQueryExceptionAsync(fixture, request, QueryErrorCodes.QueryFieldUnknown, 400);
    }

    [Fact]
    public async Task Validate_AllowedSystemFields_AreAccepted()
    {
        var fixture = new QueryValidationFixture();
        var request = QueryValidationTestData.Query(
            QueryValidationTestData.SalesOrder,
            projection:
            [
                new QueryProjectionItem("id"),
                new QueryProjectionItem("created_at"),
                new QueryProjectionItem("version"),
                new QueryProjectionItem("owner_department_id")
            ]);

        var plan = await fixture.Validator.ValidateAndAuthorizeAsync(
            QueryValidationTestData.ApplicationCode,
            request,
            QueryValidationTestData.Principal);

        Assert.Equal(4, plan.Projection.Count);
        Assert.True(plan.Fields["id"].IsSystemField);
        Assert.Equal("integer", plan.Fields["version"].LogicalType);
    }

    [Fact]
    public async Task Validate_SqlInjectionInProjectionFieldId_ThrowsSchemaInvalid()
    {
        var fixture = new QueryValidationFixture();
        var request = QueryValidationTestData.Query(
            QueryValidationTestData.SalesOrder,
            projection: [new QueryProjectionItem("order_no; DROP TABLE business.business_record")]);

        await ExpectQueryExceptionAsync(fixture, request, QueryErrorCodes.QuerySchemaInvalid, 400);
    }

    [Fact]
    public async Task Validate_UnknownFilterField_ThrowsFieldUnknown()
    {
        var fixture = new QueryValidationFixture();
        var request = QueryValidationTestData.Query(
            QueryValidationTestData.SalesOrder,
            filter: QueryValidationTestData.Json("""
                {
                  "operator": "and",
                  "conditions": [
                    { "field_id": "missing_field", "operator": "eq", "value": "x" }
                  ]
                }
                """));

        await ExpectQueryExceptionAsync(fixture, request, QueryErrorCodes.QueryFieldUnknown, 400);
    }

    [Fact]
    public async Task Validate_HiddenFieldInProjection_ThrowsFieldForbidden()
    {
        var fixture = new QueryValidationFixture();
        fixture.Pdp.Handler = request => FakeAuthorizationPdp.Permit(
            request,
            fieldPolicies: Policies(("total_amount", FieldPermissionLevel.Hidden)));
        var request = QueryValidationTestData.Query(
            QueryValidationTestData.SalesOrder,
            projection: [new QueryProjectionItem("total_amount")]);

        await ExpectQueryExceptionAsync(fixture, request, QueryErrorCodes.QueryFieldForbidden, 403);
    }

    [Fact]
    public async Task Validate_WriteOnlyFieldInProjection_ThrowsFieldForbidden()
    {
        var fixture = new QueryValidationFixture();
        fixture.Pdp.Handler = request => FakeAuthorizationPdp.Permit(
            request,
            fieldPolicies: Policies(("order_no", FieldPermissionLevel.WriteOnly)));
        var request = QueryValidationTestData.Query(
            QueryValidationTestData.SalesOrder,
            projection: [new QueryProjectionItem("order_no")]);

        await ExpectQueryExceptionAsync(fixture, request, QueryErrorCodes.QueryFieldForbidden, 403);
    }

    [Fact]
    public async Task Validate_HiddenFieldInFilter_ThrowsFieldForbidden()
    {
        var fixture = new QueryValidationFixture();
        fixture.Pdp.Handler = request => FakeAuthorizationPdp.Permit(
            request,
            fieldPolicies: Policies(("business_status", FieldPermissionLevel.Hidden)));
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

        await ExpectQueryExceptionAsync(fixture, request, QueryErrorCodes.QueryFieldForbidden, 403);
    }

    [Fact]
    public async Task Validate_WriteOnlyFieldInSort_ThrowsFieldForbidden()
    {
        var fixture = new QueryValidationFixture();
        fixture.Pdp.Handler = request => FakeAuthorizationPdp.Permit(
            request,
            fieldPolicies: Policies(("order_date", FieldPermissionLevel.WriteOnly)));
        var request = QueryValidationTestData.Query(
            QueryValidationTestData.SalesOrder,
            sort: [new SortSpec("order_date", "desc")]);

        await ExpectQueryExceptionAsync(fixture, request, QueryErrorCodes.QueryFieldForbidden, 403);
    }

    [Fact]
    public async Task Validate_HiddenFieldInGroupBy_ThrowsFieldForbidden()
    {
        var fixture = new QueryValidationFixture();
        fixture.Pdp.Handler = request => FakeAuthorizationPdp.Permit(
            request,
            fieldPolicies: Policies(("business_status", FieldPermissionLevel.Hidden)));
        var request = QueryValidationTestData.Query(
            QueryValidationTestData.SalesOrder,
            groupBy: ["business_status"]);

        await ExpectQueryExceptionAsync(fixture, request, QueryErrorCodes.QueryFieldForbidden, 403);
    }

    [Fact]
    public async Task Validate_HiddenFieldInAggregate_ThrowsFieldForbidden()
    {
        var fixture = new QueryValidationFixture();
        fixture.Pdp.Handler = request => FakeAuthorizationPdp.Permit(
            request,
            fieldPolicies: Policies(("order_no", FieldPermissionLevel.Hidden)));
        var request = QueryValidationTestData.Query(
            QueryValidationTestData.SalesOrder,
            aggregates: [new AggregateSpec("count", "order_no", "cnt")]);

        await ExpectQueryExceptionAsync(fixture, request, QueryErrorCodes.QueryFieldForbidden, 403);
    }

    [Fact]
    public async Task Validate_MaskedField_IsAllowedInProjection()
    {
        var fixture = new QueryValidationFixture();
        fixture.Pdp.Handler = request => FakeAuthorizationPdp.Permit(
            request,
            fieldPolicies: Policies(("order_no", FieldPermissionLevel.Masked)));
        var request = QueryValidationTestData.Query(
            QueryValidationTestData.SalesOrder,
            projection: [new QueryProjectionItem("order_no")]);

        var plan = await fixture.Validator.ValidateAndAuthorizeAsync(
            QueryValidationTestData.ApplicationCode,
            request,
            QueryValidationTestData.Principal);

        Assert.Single(plan.Projection);
        Assert.Equal(FieldPermissionLevel.Masked, plan.FieldPolicies["order_no"].Level);
    }

    [Fact]
    public async Task Validate_ProjectionOverBudget_ThrowsBudgetExceeded()
    {
        var fixture = new QueryValidationFixture();
        var request = QueryValidationTestData.Query(
            QueryValidationTestData.SalesOrder,
            projection: Enumerable
                .Range(0, QueryContractConstants.MaxProjectionFields + 1)
                .Select(_ => new QueryProjectionItem("order_no"))
                .ToArray());

        await ExpectQueryExceptionAsync(fixture, request, QueryErrorCodes.QueryBudgetExceeded, 400);
    }

    [Fact]
    public async Task Validate_SortOverBudget_ThrowsBudgetExceeded()
    {
        var fixture = new QueryValidationFixture();
        var request = QueryValidationTestData.Query(
            QueryValidationTestData.SalesOrder,
            sort: Enumerable
                .Range(0, QueryContractConstants.MaxSortFields + 1)
                .Select(_ => new SortSpec("order_date", "asc"))
                .ToArray());

        await ExpectQueryExceptionAsync(fixture, request, QueryErrorCodes.QueryBudgetExceeded, 400);
    }

    [Fact]
    public async Task Validate_GroupByOverBudget_ThrowsBudgetExceeded()
    {
        var fixture = new QueryValidationFixture();
        var request = QueryValidationTestData.Query(
            QueryValidationTestData.SalesOrder,
            groupBy: ["order_no", "business_status", "order_date", "customer_id", "total_amount", "id"]);

        await ExpectQueryExceptionAsync(fixture, request, QueryErrorCodes.QueryBudgetExceeded, 400);
    }

    [Fact]
    public async Task Validate_AggregatesOverBudget_ThrowsBudgetExceeded()
    {
        var fixture = new QueryValidationFixture();
        var aggregates = Enumerable
            .Range(0, QueryContractConstants.MaxAggregates + 1)
            .Select(i => new AggregateSpec("count", null, $"c{i}"))
            .ToArray();
        var request = QueryValidationTestData.Query(
            QueryValidationTestData.SalesOrder,
            aggregates: aggregates);

        await ExpectQueryExceptionAsync(fixture, request, QueryErrorCodes.QueryBudgetExceeded, 400);
    }

    [Fact]
    public async Task Validate_FilterConditionOverBudget_ThrowsBudgetExceeded()
    {
        var fixture = new QueryValidationFixture();
        var request = QueryValidationTestData.Query(
            QueryValidationTestData.SalesOrder,
            filter: QueryValidationTestData.Json(
                QueryValidationTestData.AndConditions(QueryContractConstants.MaxFilterConditions + 1)));

        await ExpectQueryExceptionAsync(fixture, request, QueryErrorCodes.QueryBudgetExceeded, 400);
    }

    [Fact]
    public async Task Validate_FilterDepthOverBudget_ThrowsBudgetExceeded()
    {
        var fixture = new QueryValidationFixture();
        var leaf = """{ "field_id": "order_no", "operator": "eq", "value": "SO-1" }""";
        var request = QueryValidationTestData.Query(
            QueryValidationTestData.SalesOrder,
            filter: QueryValidationTestData.Json(
                QueryValidationTestData.NestedGroups(QueryContractConstants.MaxFilterDepth + 1, leaf)));

        await ExpectQueryExceptionAsync(fixture, request, QueryErrorCodes.QueryBudgetExceeded, 400);
    }

    [Fact]
    public async Task Validate_InvalidSortDirection_ThrowsSortInvalid()
    {
        var fixture = new QueryValidationFixture();
        var request = QueryValidationTestData.Query(
            QueryValidationTestData.SalesOrder,
            sort: [new SortSpec("order_date", "sideways")]);

        await ExpectQueryExceptionAsync(fixture, request, QueryErrorCodes.QuerySortInvalid, 400);
    }

    [Theory]
    [InlineData(201)]
    [InlineData(0)]
    public async Task Validate_PageSizeOutOfRange_ThrowsPaginationInvalid(int pageSize)
    {
        var fixture = new QueryValidationFixture();
        var request = QueryValidationTestData.Query(
            QueryValidationTestData.SalesOrder,
            pagination: new PaginationSpec("offset", 1, pageSize, null));

        await ExpectQueryExceptionAsync(fixture, request, QueryErrorCodes.QueryPaginationInvalid, 400);
    }

    [Fact]
    public async Task Validate_PageZero_ThrowsPaginationInvalid()
    {
        var fixture = new QueryValidationFixture();
        var request = QueryValidationTestData.Query(
            QueryValidationTestData.SalesOrder,
            pagination: new PaginationSpec("offset", 0, 20, null));

        await ExpectQueryExceptionAsync(fixture, request, QueryErrorCodes.QueryPaginationInvalid, 400);
    }

    [Fact]
    public async Task Validate_InvalidPaginationMode_ThrowsPaginationInvalid()
    {
        var fixture = new QueryValidationFixture();
        var request = QueryValidationTestData.Query(
            QueryValidationTestData.SalesOrder,
            pagination: new PaginationSpec("keyset", 1, 20, null));

        await ExpectQueryExceptionAsync(fixture, request, QueryErrorCodes.QueryPaginationInvalid, 400);
    }

    [Fact]
    public async Task Validate_CursorTooLong_ThrowsPaginationInvalid()
    {
        var fixture = new QueryValidationFixture();
        var request = QueryValidationTestData.Query(
            QueryValidationTestData.SalesOrder,
            pagination: new PaginationSpec("cursor", 1, 20, new string('a', 2049)));

        await ExpectQueryExceptionAsync(fixture, request, QueryErrorCodes.QueryPaginationInvalid, 400);
    }

    [Fact]
    public async Task Validate_CursorPagination_IsAccepted()
    {
        var fixture = new QueryValidationFixture();
        var request = QueryValidationTestData.Query(
            QueryValidationTestData.SalesOrder,
            pagination: new PaginationSpec("cursor", 1, 20, "cursor-token"));

        var plan = await fixture.Validator.ValidateAndAuthorizeAsync(
            QueryValidationTestData.ApplicationCode,
            request,
            QueryValidationTestData.Principal);

        Assert.Equal("cursor", plan.PaginationMode);
        Assert.Equal("cursor-token", plan.Cursor);
    }

    [Fact]
    public async Task Validate_ManyToOneProjection_IsAllowedAndAuthorized()
    {
        var fixture = new QueryValidationFixture();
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

        var plan = await fixture.Validator.ValidateAndAuthorizeAsync(
            QueryValidationTestData.ApplicationCode,
            request,
            QueryValidationTestData.Principal);

        var relation = Assert.Single(plan.Relationships);
        Assert.Equal("customer", relation.Alias);
        Assert.Equal("order_customer", relation.RelationshipCode);
        Assert.Equal("project", relation.Mode);
        Assert.Equal("many_to_one", relation.RelationshipType);
        Assert.Equal(QueryValidationTestData.SalesOrder, relation.SourceEntityCode);
        Assert.Equal(QueryValidationTestData.Customer, relation.TargetEntityCode);
        Assert.True(relation.JoinFromParentAsSource);
        Assert.Equal(RecordScopeAst.KindAll, relation.AuthorizedScope.Kind);
        Assert.Single(relation.Projection);
        Assert.Contains("name", relation.TargetFields.Keys);
        Assert.Equal(2, fixture.Pdp.Requests.Count);
        Assert.Contains(fixture.Pdp.Requests, r => r.EntityCode == QueryValidationTestData.Customer);
    }

    [Fact]
    public async Task Validate_OneToManyProject_IsRejectedWithFanoutRisk()
    {
        var fixture = new QueryValidationFixture();
        var request = QueryValidationTestData.Query(
            QueryValidationTestData.SalesOrder,
            relationships:
            [
                new QueryRelationshipSpec(
                    "order_items",
                    "items",
                    "project",
                    [new QueryProjectionItem("quantity")])
            ]);

        await ExpectQueryExceptionAsync(fixture, request, QueryErrorCodes.QueryFanoutRisk, 422);
    }

    [Fact]
    public async Task Validate_OneToManyDefaultMode_IsRejectedWithFanoutRisk()
    {
        var fixture = new QueryValidationFixture();
        var request = QueryValidationTestData.Query(
            QueryValidationTestData.SalesOrder,
            relationships: [new QueryRelationshipSpec("order_items", "items")]);

        await ExpectQueryExceptionAsync(fixture, request, QueryErrorCodes.QueryFanoutRisk, 422);
    }

    [Fact]
    public async Task Validate_OneToManyExists_IsAllowed()
    {
        var fixture = new QueryValidationFixture();
        var request = QueryValidationTestData.Query(
            QueryValidationTestData.SalesOrder,
            relationships:
            [
                new QueryRelationshipSpec(
                    "order_items",
                    "items",
                    "exists",
                    [new QueryProjectionItem("quantity")])
            ]);

        var plan = await fixture.Validator.ValidateAndAuthorizeAsync(
            QueryValidationTestData.ApplicationCode,
            request,
            QueryValidationTestData.Principal);

        var relation = Assert.Single(plan.Relationships);
        Assert.Equal("exists", relation.Mode);
        Assert.Equal(QueryValidationTestData.SalesOrderItem, relation.TargetEntityCode);
    }

    [Fact]
    public async Task Validate_ManyToManyProject_IsRejectedWithFanoutRisk()
    {
        var fixture = new QueryValidationFixture();
        var request = QueryValidationTestData.Query(
            QueryValidationTestData.Product,
            relationships:
            [
                new QueryRelationshipSpec(
                    "product_tags",
                    "tags",
                    "project",
                    [new QueryProjectionItem("tag_name")])
            ]);

        await ExpectQueryExceptionAsync(fixture, request, QueryErrorCodes.QueryFanoutRisk, 422);
    }

    [Fact]
    public async Task Validate_ManyToManyExists_IsAllowed()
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
        Assert.Equal("exists", relation.Mode);
        Assert.Equal(QueryValidationTestData.Tag, relation.TargetEntityCode);
    }

    [Fact]
    public async Task Validate_ReversedManyToOneProject_IsRejectedWithFanoutRisk()
    {
        var fixture = new QueryValidationFixture();
        var request = QueryValidationTestData.Query(
            QueryValidationTestData.Customer,
            relationships:
            [
                new QueryRelationshipSpec(
                    "order_customer",
                    "orders",
                    "project",
                    [new QueryProjectionItem("order_no")])
            ]);

        await ExpectQueryExceptionAsync(fixture, request, QueryErrorCodes.QueryFanoutRisk, 422);
    }

    [Fact]
    public async Task Validate_RelationshipCycle_IsRejected()
    {
        var fixture = new QueryValidationFixture();
        var request = QueryValidationTestData.Query(
            QueryValidationTestData.SalesOrder,
            relationships:
            [
                new QueryRelationshipSpec(
                    "order_customer",
                    "customer",
                    "project",
                    [new QueryProjectionItem("name")],
                    Relationships:
                    [
                        new QueryRelationshipSpec(
                            "customer_orders",
                            "orders",
                            "exists",
                            [new QueryProjectionItem("order_no")])
                    ])
            ]);

        await ExpectQueryExceptionAsync(fixture, request, QueryErrorCodes.QueryRelationshipCycle, 422);
    }

    [Fact]
    public async Task Validate_RelationshipDepthExceeded_IsRejected()
    {
        var fixture = new QueryValidationFixture();
        var request = QueryValidationTestData.Query(
            "node_a",
            relationships:
            [
                new QueryRelationshipSpec(
                    "a_b",
                    "b",
                    "project",
                    Relationships:
                    [
                        new QueryRelationshipSpec(
                            "b_c",
                            "c",
                            "project",
                            Relationships:
                            [
                                new QueryRelationshipSpec("c_d", "d", "project")
                            ])
                    ])
            ]);

        await ExpectQueryExceptionAsync(fixture, request, QueryErrorCodes.QueryRelationshipDepthExceeded, 422);
    }

    [Fact]
    public async Task Validate_RelationshipDepthWithinLimit_IsAllowed()
    {
        var fixture = new QueryValidationFixture();
        var request = QueryValidationTestData.Query(
            "node_a",
            relationships:
            [
                new QueryRelationshipSpec(
                    "a_b",
                    "b",
                    "project",
                    Relationships:
                    [
                        new QueryRelationshipSpec(
                            "b_c",
                            "c",
                            "project",
                            [new QueryProjectionItem("label")])
                    ])
            ]);

        var plan = await fixture.Validator.ValidateAndAuthorizeAsync(
            QueryValidationTestData.ApplicationCode,
            request,
            QueryValidationTestData.Principal);

        var first = Assert.Single(plan.Relationships);
        var second = Assert.Single(first.Children);
        Assert.Equal("c", second.Alias);
        Assert.Equal(3, fixture.Pdp.Requests.Count);
    }

    [Fact]
    public async Task Validate_RelationshipTargetAuthorizationDenied_ThrowsAuthorizationException()
    {
        var fixture = new QueryValidationFixture();
        fixture.Pdp.Handler = request => request.EntityCode == QueryValidationTestData.Customer
            ? AuthorizationDecision.Deny(AuthorizationErrorCodes.Forbidden)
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

        var exception = await Assert.ThrowsAsync<AuthorizationException>(() =>
            fixture.Validator.ValidateAndAuthorizeAsync(
                QueryValidationTestData.ApplicationCode,
                request,
                QueryValidationTestData.Principal));

        Assert.Equal(AuthorizationErrorCodes.Forbidden, exception.Code);
        Assert.Equal(403, exception.HttpStatusCode);
    }

    [Fact]
    public async Task Validate_RelationshipTargetHiddenField_ThrowsFieldForbidden()
    {
        var fixture = new QueryValidationFixture();
        fixture.Pdp.Handler = request => request.EntityCode == QueryValidationTestData.Customer
            ? FakeAuthorizationPdp.Permit(
                request,
                fieldPolicies: Policies(("name", FieldPermissionLevel.Hidden)))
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

        await ExpectQueryExceptionAsync(fixture, request, QueryErrorCodes.QueryFieldForbidden, 403);
    }

    [Fact]
    public async Task Validate_RelationshipTargetUnknownFilterField_ThrowsFieldUnknown()
    {
        var fixture = new QueryValidationFixture();
        var request = QueryValidationTestData.Query(
            QueryValidationTestData.SalesOrder,
            relationships:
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
                            { "field_id": "missing_field", "operator": "eq", "value": "x" }
                          ]
                        }
                        """))
            ]);

        await ExpectQueryExceptionAsync(fixture, request, QueryErrorCodes.QueryFieldUnknown, 400);
    }

    [Fact]
    public async Task Validate_UnknownRelationship_ThrowsRelationshipNotFound()
    {
        var fixture = new QueryValidationFixture();
        var request = QueryValidationTestData.Query(
            QueryValidationTestData.SalesOrder,
            relationships: [new QueryRelationshipSpec("missing_rel", "rel", "exists")]);

        await ExpectQueryExceptionAsync(fixture, request, QueryErrorCodes.QueryRelationshipNotFound, 404);
    }

    [Fact]
    public async Task Validate_RelationshipNotConnectingEntity_ThrowsRelationshipNotFound()
    {
        var fixture = new QueryValidationFixture();
        var request = QueryValidationTestData.Query(
            QueryValidationTestData.SalesOrder,
            relationships: [new QueryRelationshipSpec("product_tags", "tags", "exists")]);

        await ExpectQueryExceptionAsync(fixture, request, QueryErrorCodes.QueryRelationshipNotFound, 400);
    }

    [Fact]
    public async Task Validate_UnpublishedRelationship_ThrowsNotPublished()
    {
        var fixture = new QueryValidationFixture();
        fixture.Resolver.AddRelationship(QueryValidationTestData.Relationship(
            "draft_rel",
            "one_to_one",
            "node_a",
            "node_b",
            status: DefinitionLifecycleStatus.Draft));
        var request = QueryValidationTestData.Query(
            "node_a",
            relationships: [new QueryRelationshipSpec("draft_rel", "draft", "project")]);

        await ExpectQueryExceptionAsync(fixture, request, QueryErrorCodes.QueryEntityNotPublished, 422);
    }

    [Fact]
    public async Task Validate_DuplicateRelationshipAlias_ThrowsSchemaInvalid()
    {
        var fixture = new QueryValidationFixture();
        var request = QueryValidationTestData.Query(
            QueryValidationTestData.SalesOrder,
            relationships:
            [
                new QueryRelationshipSpec("order_customer", "customer", "project"),
                new QueryRelationshipSpec("order_customer", "customer", "project")
            ]);

        await ExpectQueryExceptionAsync(fixture, request, QueryErrorCodes.QuerySchemaInvalid, 400);
    }

    [Fact]
    public async Task Validate_InvalidRelationshipAlias_ThrowsSchemaInvalid()
    {
        var fixture = new QueryValidationFixture();
        var request = QueryValidationTestData.Query(
            QueryValidationTestData.SalesOrder,
            relationships: [new QueryRelationshipSpec("order_customer", "Customer Alias", "project")]);

        await ExpectQueryExceptionAsync(fixture, request, QueryErrorCodes.QuerySchemaInvalid, 400);
    }

    [Fact]
    public async Task Validate_RelationshipModeInvalid_ThrowsSchemaInvalid()
    {
        var fixture = new QueryValidationFixture();
        var request = QueryValidationTestData.Query(
            QueryValidationTestData.SalesOrder,
            relationships: [new QueryRelationshipSpec("order_customer", "customer", "join")]);

        await ExpectQueryExceptionAsync(fixture, request, QueryErrorCodes.QuerySchemaInvalid, 400);
    }
}
