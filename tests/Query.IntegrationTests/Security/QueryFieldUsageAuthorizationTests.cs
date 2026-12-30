using System.Net;
using System.Text.Json;
using LowCodePlatform.Authorization.Contracts;
using LowCodePlatform.Query.Contracts;
using LowCodePlatform.Query.IntegrationTests.Acceptance;
using LowCodePlatform.Query.IntegrationTests.Support;
using Xunit;

namespace LowCodePlatform.Query.IntegrationTests.Security;

/// <summary>
/// PCR-001 field usage authorization acceptance tests. Runs against real PostgreSQL through the
/// full HTTP + authentication + PDP + BQM validator pipeline.
/// </summary>
public sealed class QueryFieldUsageAuthorizationTests : SalesScenarioTestBase
{
    private Task SaveOrderUsagePolicyAsync(params (string Field, FieldPolicyRule Rule)[] rules) =>
        SavePermitPolicyAsync(
            ApplicationId,
            "sales_order",
            SalesRepRole,
            recordScope: RecordScopeAst.OwnedBySelf(),
            fieldPolicies: rules.ToDictionary(
                static item => item.Field,
                static item => item.Rule,
                StringComparer.Ordinal),
            allowAggregate: true);

    [PostgresFact]
    public async Task UsagesReadOnly_AllowsProjection_DeniesFilterSortAggregate_WithUsageError()
    {
        await SaveOrderUsagePolicyAsync(
            ("business_status", new FieldPolicyRule(
                FieldPermissionLevel.Read,
                null,
                [AuthorizationContractConstants.FieldUsageRead])));

        var projectionQuery = $$"""
            {
              "source": { "entity_id": "sales_order" },
              "projection": [ { "field_id": "business_status" } ],
              "filter": { "operator": "eq", "field_id": "id", "value": "{{OrderA1Id:D}}" }
            }
            """;
        using (var response = await QueryAsync(projectionQuery, ApiKeyA))
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var body = await ReadJsonAsync(response);
            var items = body.GetProperty("items");
            Assert.Equal(1, items.GetArrayLength());
            Assert.Equal("approved", items[0].GetProperty("data").GetProperty("business_status").GetString());
        }

        const string filterQuery = """
            {
              "source": { "entity_id": "sales_order" },
              "filter": { "operator": "eq", "field_id": "business_status", "value": "approved" }
            }
            """;
        using (var response = await QueryAsync(filterQuery, ApiKeyA))
        {
            await AssertErrorAsync(response, 403, QueryErrorCodes.QueryFieldUsageForbidden);
        }

        const string sortQuery = """
            {
              "source": { "entity_id": "sales_order" },
              "sort": [ { "field_id": "business_status", "direction": "asc" } ]
            }
            """;
        using (var response = await QueryAsync(sortQuery, ApiKeyA))
        {
            await AssertErrorAsync(response, 403, QueryErrorCodes.QueryFieldUsageForbidden);
        }

        const string aggregateQuery = """
            {
              "source": { "entity_id": "sales_order" },
              "aggregates": [
                { "function": "count", "field_id": "business_status", "alias": "cnt" }
              ]
            }
            """;
        using (var response = await AggregateAsync(aggregateQuery, ApiKeyA))
        {
            await AssertErrorAsync(response, 403, QueryErrorCodes.QueryFieldUsageForbidden);
        }
    }

    [PostgresFact]
    public async Task UsagesReadFilterSort_AllowsFilterAndSort_DeniesAggregate()
    {
        await SaveOrderUsagePolicyAsync(
            ("business_status", new FieldPolicyRule(
                FieldPermissionLevel.Read,
                null,
                [
                    AuthorizationContractConstants.FieldUsageRead,
                    AuthorizationContractConstants.FieldUsageFilter,
                    AuthorizationContractConstants.FieldUsageSort
                ])));

        const string query = """
            {
              "source": { "entity_id": "sales_order" },
              "projection": [ { "field_id": "business_status" } ],
              "filter": { "operator": "eq", "field_id": "business_status", "value": "approved" },
              "sort": [ { "field_id": "business_status", "direction": "asc" } ]
            }
            """;
        using (var response = await QueryAsync(query, ApiKeyA))
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var body = await ReadJsonAsync(response);
            var items = body.GetProperty("items");
            Assert.Equal(1, items.GetArrayLength());
            Assert.Equal(OrderA1Id, items[0].GetProperty("id").GetGuid());
        }

        const string aggregateQuery = """
            {
              "source": { "entity_id": "sales_order" },
              "aggregates": [
                { "function": "count", "field_id": "business_status", "alias": "cnt" }
              ]
            }
            """;
        using (var response = await AggregateAsync(aggregateQuery, ApiKeyA))
        {
            await AssertErrorAsync(response, 403, QueryErrorCodes.QueryFieldUsageForbidden);
        }
    }

    [PostgresFact]
    public async Task RelationshipFilter_WithUsageWhitelistMissingFilter_DeniedWithUsageError()
    {
        await SaveOrderUsagePolicyAsync(
            ("business_status", new FieldPolicyRule(
                FieldPermissionLevel.Read,
                null,
                [AuthorizationContractConstants.FieldUsageRead])));
        await SavePermitPolicyAsync(
            ApplicationId,
            "customer",
            SalesRepRole,
            recordScope: RecordScopeAst.OwnedBySelf(),
            fieldPolicies: new Dictionary<string, FieldPolicyRule>(StringComparer.Ordinal)
            {
                ["name"] = new(
                    FieldPermissionLevel.Read,
                    null,
                    [AuthorizationContractConstants.FieldUsageRead])
            },
            allowAggregate: true);

        const string query = """
            {
              "source": { "entity_id": "sales_order" },
              "relationships": [
                {
                  "relationship_id": "customer_orders",
                  "alias": "customer",
                  "mode": "project",
                  "filter": {
                    "operator": "eq",
                    "field_id": "name",
                    "value": "客户甲"
                  }
                }
              ]
            }
            """;
        using (var response = await QueryAsync(query, ApiKeyA))
        {
            await AssertErrorAsync(response, 403, QueryErrorCodes.QueryFieldUsageForbidden);
        }
    }

    [PostgresFact]
    public async Task LegacyPolicyWithoutUsages_BehaviorIsUnchanged()
    {
        await SaveOrderUsagePolicyAsync(
            ("business_status", new FieldPolicyRule(FieldPermissionLevel.Read)));

        const string query = """
            {
              "source": { "entity_id": "sales_order" },
              "projection": [ { "field_id": "business_status" } ],
              "filter": { "operator": "eq", "field_id": "business_status", "value": "approved" },
              "sort": [ { "field_id": "business_status", "direction": "asc" } ]
            }
            """;
        using (var response = await QueryAsync(query, ApiKeyA))
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var body = await ReadJsonAsync(response);
            Assert.Equal(1, body.GetProperty("items").GetArrayLength());
        }

        const string aggregateQuery = """
            {
              "source": { "entity_id": "sales_order" },
              "aggregates": [
                { "function": "count", "field_id": "business_status", "alias": "cnt" }
              ]
            }
            """;
        using (var response = await AggregateAsync(aggregateQuery, ApiKeyA))
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var body = await ReadJsonAsync(response);
            Assert.Equal(2L, body.GetProperty("rows")[0].GetProperty("values").GetProperty("cnt").GetInt64());
        }
    }

    [PostgresFact]
    public async Task HiddenAndMaskedFields_BehaviorUnchangedWhenUsagesAreSet()
    {
        await SavePermitPolicyAsync(
            ApplicationId,
            "customer",
            SalesRepRole,
            recordScope: RecordScopeAst.OwnedBySelf(),
            fieldPolicies: new Dictionary<string, FieldPolicyRule>(StringComparer.Ordinal)
            {
                ["contact_phone"] = new(
                    FieldPermissionLevel.Masked,
                    "phone",
                    [AuthorizationContractConstants.FieldUsageRead]),
                ["address"] = new(
                    FieldPermissionLevel.Hidden,
                    null,
                    [
                        AuthorizationContractConstants.FieldUsageRead,
                        AuthorizationContractConstants.FieldUsageFilter,
                        AuthorizationContractConstants.FieldUsageSort,
                        AuthorizationContractConstants.FieldUsageAggregate
                    ]),
                ["name"] = new(
                    FieldPermissionLevel.Read,
                    null,
                    [AuthorizationContractConstants.FieldUsageRead])
            },
            allowAggregate: true);

        const string maskedProjection = """
            {
              "source": { "entity_id": "customer" },
              "projection": [ { "field_id": "contact_phone" }, { "field_id": "name" } ]
            }
            """;
        using (var response = await QueryAsync(maskedProjection, ApiKeyA))
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var body = await ReadJsonAsync(response);
            var data = body.GetProperty("items")[0].GetProperty("data");
            Assert.Equal("138****8000", data.GetProperty("contact_phone").GetString());
            Assert.Equal("客户甲", data.GetProperty("name").GetString());
        }

        const string hiddenProjection = """
            {
              "source": { "entity_id": "customer" },
              "projection": [ { "field_id": "address" } ]
            }
            """;
        using (var response = await QueryAsync(hiddenProjection, ApiKeyA))
        {
            await AssertErrorAsync(response, 403, QueryErrorCodes.QueryFieldForbidden);
        }

        const string hiddenFilter = """
            {
              "source": { "entity_id": "customer" },
              "filter": { "operator": "eq", "field_id": "address", "value": "甲客户秘密地址" }
            }
            """;
        using (var response = await QueryAsync(hiddenFilter, ApiKeyA))
        {
            await AssertErrorAsync(response, 403, QueryErrorCodes.QueryFieldForbidden);
        }
    }
}
