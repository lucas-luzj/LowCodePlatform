using System.Net;
using System.Text.Json;
using LowCodePlatform.Query.Contracts;
using LowCodePlatform.Query.IntegrationTests.Support;
using Xunit;

namespace LowCodePlatform.Query.IntegrationTests.Acceptance;

/// <summary>
/// DOC-019 §2.12 acceptance items 9-10: relationship cycle / depth / fan-out rejection,
/// multi-currency aggregate rejection and pagination / query budget guardrails.
/// </summary>
public sealed class QueryGuardrailsAcceptanceTests : SalesScenarioTestBase
{
    [PostgresFact]
    public async Task Acceptance09_RelationshipCycle_IsRejectedWith422()
    {
        const string cycleQuery = """
            {
              "source": { "entity_id": "sales_order" },
              "relationships": [
                {
                  "relationship_id": "customer_orders",
                  "alias": "customer",
                  "mode": "project",
                  "relationships": [
                    {
                      "relationship_id": "customer_orders",
                      "alias": "orders_again",
                      "mode": "exists"
                    }
                  ]
                }
              ]
            }
            """;

        using var response = await QueryAsync(cycleQuery, ApiKeyManager);
        await AssertErrorAsync(response, 422, QueryErrorCodes.QueryRelationshipCycle);
    }

    [PostgresFact]
    public async Task Acceptance09_RelationshipDepthExceeded_IsRejectedWith422()
    {
        const string tooDeepQuery = """
            {
              "source": { "entity_id": "sales_order" },
              "relationships": [
                {
                  "relationship_id": "order_items",
                  "alias": "items",
                  "mode": "exists",
                  "relationships": [
                    {
                      "relationship_id": "item_product",
                      "alias": "product",
                      "mode": "project",
                      "relationships": [
                        {
                          "relationship_id": "item_product",
                          "alias": "product_again",
                          "mode": "exists"
                        }
                      ]
                    }
                  ]
                }
              ]
            }
            """;

        using var response = await QueryAsync(tooDeepQuery, ApiKeyManager);
        await AssertErrorAsync(response, 422, QueryErrorCodes.QueryRelationshipDepthExceeded);
    }

    [PostgresFact]
    public async Task Acceptance09_ToManyProjection_FanoutRisk_IsRejectedWith422()
    {
        // one_to_many from the source side: customer -> orders.
        const string customerToManyProject = """
            {
              "source": { "entity_id": "customer" },
              "relationships": [
                {
                  "relationship_id": "customer_orders",
                  "alias": "orders",
                  "mode": "project"
                }
              ]
            }
            """;
        using (var response = await QueryAsync(customerToManyProject, ApiKeyManager))
        {
            await AssertErrorAsync(response, 422, QueryErrorCodes.QueryFanoutRisk);
        }

        // one_to_many from the source side: sales_order -> order items.
        const string orderToManyProject = """
            {
              "source": { "entity_id": "sales_order" },
              "relationships": [
                {
                  "relationship_id": "order_items",
                  "alias": "items",
                  "mode": "project"
                }
              ]
            }
            """;
        using (var response = await QueryAsync(orderToManyProject, ApiKeyManager))
        {
            await AssertErrorAsync(response, 422, QueryErrorCodes.QueryFanoutRisk);
        }

        // many_to_many project mode is also rejected with the same fan-out code.
        await CreateManyToManyRelationshipAsync();
        const string manyToManyProject = """
            {
              "source": { "entity_id": "sales_order" },
              "relationships": [
                {
                  "relationship_id": "sales_order_products",
                  "alias": "products",
                  "mode": "project"
                }
              ]
            }
            """;
        using (var response = await QueryAsync(manyToManyProject, ApiKeyManager))
        {
            await AssertErrorAsync(response, 422, QueryErrorCodes.QueryFanoutRisk);
        }
    }

    [PostgresFact]
    public async Task Acceptance09_MultiCurrencyMoneyAggregate_IsRejectedUntilCurrencyIsLocked()
    {
        const string sumWithoutCurrencyLock = """
            {
              "source": { "entity_id": "sales_order" },
              "group_by": [ "business_status" ],
              "aggregates": [ { "function": "sum", "field_id": "total_amount", "alias": "total_sum" } ]
            }
            """;
        using (var response = await AggregateAsync(sumWithoutCurrencyLock, ApiKeyManager))
        {
            await AssertErrorAsync(response, 422, QueryErrorCodes.QueryCurrencyMixingForbidden);
        }

        const string avgWithoutCurrencyLock = """
            {
              "source": { "entity_id": "sales_order" },
              "group_by": [ "business_status" ],
              "aggregates": [ { "function": "avg", "field_id": "total_amount", "alias": "avg_amount" } ]
            }
            """;
        using (var response = await AggregateAsync(avgWithoutCurrencyLock, ApiKeyManager))
        {
            await AssertErrorAsync(response, 422, QueryErrorCodes.QueryCurrencyMixingForbidden);
        }

        // Locking the currency in the top-level filter is accepted and still applies the
        // manager's managed_departments record scope (other department 5000.00 excluded).
        const string sumWithCurrencyFilter = """
            {
              "source": { "entity_id": "sales_order" },
              "filter": {
                "operator": "eq",
                "field_id": "total_amount_currency",
                "value": "CNY"
              },
              "group_by": [ "business_status" ],
              "aggregates": [ { "function": "sum", "field_id": "total_amount", "alias": "total_sum" } ]
            }
            """;
        using (var response = await AggregateAsync(sumWithCurrencyFilter, ApiKeyManager))
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var body = await ReadJsonAsync(response);
            Assert.Equal(2, body.GetProperty("total_groups").GetInt32());
            Assert.Equal(1099.00m, FindGroupValue(body, "business_status", "approved", "total_sum"));
            Assert.Equal(50.00m, FindGroupValue(body, "business_status", "draft", "total_sum"));
        }

        // Grouping by the currency dimension is accepted as well.
        const string sumGroupedByCurrency = """
            {
              "source": { "entity_id": "sales_order" },
              "group_by": [ "total_amount_currency", "business_status" ],
              "aggregates": [ { "function": "sum", "field_id": "total_amount", "alias": "total_sum" } ]
            }
            """;
        using (var response = await AggregateAsync(sumGroupedByCurrency, ApiKeyManager))
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var body = await ReadJsonAsync(response);
            Assert.Equal(2, body.GetProperty("total_groups").GetInt32());
            var rows = body.GetProperty("rows");
            JsonElement? approved = null;
            foreach (var row in rows.EnumerateArray())
            {
                var keys = row.GetProperty("keys");
                if (keys.GetProperty("total_amount_currency").GetString() == "CNY"
                    && keys.GetProperty("business_status").GetString() == "approved")
                {
                    approved = row.Clone();
                }
            }

            Assert.NotNull(approved);
            Assert.Equal(1099.00m, approved!.Value.GetProperty("values").GetProperty("total_sum").GetDecimal());
        }
    }

    [PostgresFact]
    public async Task Acceptance10_Pagination_PageSizeOver200_IsRejected()
    {
        const string overLimit = """
            {
              "source": { "entity_id": "sales_order" },
              "pagination": { "mode": "offset", "page": 1, "page_size": 201 }
            }
            """;
        using (var response = await QueryAsync(overLimit, ApiKeyA))
        {
            await AssertErrorAsync(response, 400, QueryErrorCodes.QuerySchemaInvalid);
        }

        const string zeroPageSize = """
            {
              "source": { "entity_id": "sales_order" },
              "pagination": { "mode": "offset", "page": 1, "page_size": 0 }
            }
            """;
        using (var response = await QueryAsync(zeroPageSize, ApiKeyA))
        {
            await AssertErrorAsync(response, 400, QueryErrorCodes.QuerySchemaInvalid);
        }

        const string zeroPage = """
            {
              "source": { "entity_id": "sales_order" },
              "pagination": { "mode": "offset", "page": 0, "page_size": 10 }
            }
            """;
        using (var response = await QueryAsync(zeroPage, ApiKeyA))
        {
            await AssertErrorAsync(response, 400, QueryErrorCodes.QuerySchemaInvalid);
        }

        // Boundary control: page_size = 200 is accepted and still scoped to A's own orders.
        const string atLimit = """
            {
              "source": { "entity_id": "sales_order" },
              "pagination": { "mode": "offset", "page": 1, "page_size": 200 }
            }
            """;
        using (var response = await QueryAsync(atLimit, ApiKeyA))
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var body = await ReadJsonAsync(response);
            Assert.Equal(200, body.GetProperty("page_size").GetInt32());
            Assert.Equal(2L, body.GetProperty("total_count").GetInt64());
            AssertOrderIdSet(body, OrderA1Id, OrderA2Id);
        }
    }

    [PostgresFact]
    public async Task Acceptance10_QueryBudgetOverruns_AreRejected()
    {
        // Projection > 50 fields (schema maxItems = 50).
        var oversizedProjection = "{\"source\":{\"entity_id\":\"sales_order\"},\"projection\":[" +
            string.Join(",", Enumerable.Repeat("{\"field_id\":\"order_no\"}", 51)) + "]}";
        await AssertQueryErrorAsync(oversizedProjection, 400, QueryErrorCodes.QuerySchemaInvalid);

        // Sort > 5 fields.
        var oversizedSort = "{\"source\":{\"entity_id\":\"sales_order\"},\"sort\":[" +
            string.Join(",", Enumerable.Repeat("{\"field_id\":\"order_no\",\"direction\":\"asc\"}", 6)) + "]}";
        await AssertQueryErrorAsync(oversizedSort, 400, QueryErrorCodes.QuerySchemaInvalid);

        // Group by > 5 fields.
        const string oversizedGroupBy = """
            {
              "source": { "entity_id": "sales_order" },
              "group_by": [
                "business_status",
                "order_date",
                "order_no",
                "customer_id",
                "total_amount_currency",
                "created_at"
              ],
              "aggregates": [ { "function": "count", "alias": "order_count" } ]
            }
            """;
        await AssertAggregateErrorAsync(oversizedGroupBy, 400, QueryErrorCodes.QuerySchemaInvalid);

        // Aggregates > 10 entries.
        var oversizedAggregates = "{\"source\":{\"entity_id\":\"sales_order\"},\"aggregates\":[" +
            string.Join(",", Enumerable.Range(1, 11).Select(i => $"{{\"function\":\"count\",\"alias\":\"c{i}\"}}")) + "]}";
        await AssertAggregateErrorAsync(oversizedAggregates, 400, QueryErrorCodes.QuerySchemaInvalid);

        // IN list > 200 values.
        var oversizedInList = "{\"source\":{\"entity_id\":\"sales_order\"},\"filter\":{\"operator\":\"in\"," +
            "\"field_id\":\"order_no\",\"values\":[" +
            string.Join(",", Enumerable.Range(0, 201).Select(i => $"\"SO-{i}\"")) + "]}}";
        await AssertQueryErrorAsync(oversizedInList, 400, QueryErrorCodes.QuerySchemaInvalid);

        // Relationships per level > 10 entries.
        var oversizedRelationships = "{\"source\":{\"entity_id\":\"sales_order\"},\"relationships\":[" +
            string.Join(
                ",",
                Enumerable.Range(1, 11).Select(i =>
                    $"{{\"relationship_id\":\"customer_orders\",\"alias\":\"r{i}\",\"mode\":\"exists\"}}")) +
            "]}";
        await AssertQueryErrorAsync(oversizedRelationships, 400, QueryErrorCodes.QuerySchemaInvalid);

        // Filter nesting depth 6 exceeds MaxFilterDepth = 5 (parser budget check).
        var tooDeepFilter = "{\"source\":{\"entity_id\":\"sales_order\"},\"filter\":" +
            BuildNestedAndFilterGroups(6) + "}";
        await AssertQueryErrorAsync(tooDeepFilter, 400, QueryErrorCodes.QueryBudgetExceeded);

        // Control: nesting depth 5 is within budget.
        var maxDepthFilter = "{\"source\":{\"entity_id\":\"sales_order\"},\"filter\":" +
            BuildNestedAndFilterGroups(5) + "}";
        using (var response = await QueryAsync(maxDepthFilter, ApiKeyManager))
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var body = await ReadJsonAsync(response);
            // Manager's managed department has two approved orders (A1, B1); A2 is draft.
            Assert.Equal(2L, body.GetProperty("total_count").GetInt64());
        }

        // Filter condition count 52 exceeds MaxFilterConditions = 50 (parser budget check).
        var condition = "{\"operator\":\"eq\",\"field_id\":\"business_status\",\"value\":\"approved\"}";
        var groupOf26 = "{\"operator\":\"or\",\"conditions\":[" + string.Join(",", Enumerable.Repeat(condition, 26)) + "]}";
        var tooManyConditions = "{\"source\":{\"entity_id\":\"sales_order\"},\"filter\":{\"operator\":\"and\"," +
            "\"conditions\":[" + groupOf26 + "," + groupOf26 + "]}}";
        await AssertQueryErrorAsync(tooManyConditions, 400, QueryErrorCodes.QueryBudgetExceeded);
    }

    private async Task AssertQueryErrorAsync(string json, int statusCode, string errorCode)
    {
        using var response = await QueryAsync(json, ApiKeyManager);
        await AssertErrorAsync(response, statusCode, errorCode);
    }

    private async Task AssertAggregateErrorAsync(string json, int statusCode, string errorCode)
    {
        using var response = await AggregateAsync(json, ApiKeyManager);
        await AssertErrorAsync(response, statusCode, errorCode);
    }

    private static string BuildNestedAndFilterGroups(int depth)
    {
        var node = "{\"operator\":\"eq\",\"field_id\":\"business_status\",\"value\":\"approved\"}";
        for (var i = 0; i < depth; i++)
        {
            node = "{\"operator\":\"and\",\"conditions\":[" + node + "]}";
        }

        return node;
    }

    private static decimal FindGroupValue(JsonElement body, string keyField, string keyValue, string valueField)
    {
        foreach (var row in body.GetProperty("rows").EnumerateArray())
        {
            if (row.GetProperty("keys").GetProperty(keyField).GetString() == keyValue)
            {
                return row.GetProperty("values").GetProperty(valueField).GetDecimal();
            }
        }

        throw new Xunit.Sdk.XunitException($"Group '{keyField}={keyValue}' was not found.");
    }

    private async Task CreateManyToManyRelationshipAsync()
    {
        using (var junctionEntityResponse = await SendAsync(
                   HttpMethod.Post,
                   "/api/v1/management/definitions",
                   """
                   {
                     "application_id": "sales_demo",
                     "definition_type": "entity",
                     "definition": {
                       "definition_id": "sales_order_product",
                       "definition_type": "entity",
                       "schema_version": "1.0.0",
                       "definition_version": 1,
                       "application_id": "sales_demo",
                       "name": "订单商品关联",
                       "content": {
                         "code": "SalesOrderProduct",
                         "identity": { "strategy": "uuid" },
                         "fields": [
                           {
                             "field_id": "sales_order_id",
                             "name": "订单",
                             "type": "reference",
                             "required": true,
                             "type_config": { "target_entity_id": "sales_order" }
                           },
                           {
                             "field_id": "product_id",
                             "name": "商品",
                             "type": "reference",
                             "required": true,
                             "type_config": { "target_entity_id": "product" }
                           }
                         ]
                       }
                     }
                   }
                   """))
        {
            Assert.Equal(201, (int)junctionEntityResponse.StatusCode);
        }

        await PublishDefinitionAsync("entity", "sales_order_product");

        using var relationshipResponse = await SendAsync(
            HttpMethod.Post,
            "/api/v1/management/definitions",
            """
            {
              "application_id": "sales_demo",
              "definition_type": "relationship",
              "definition": {
                "definition_id": "sales_order_products",
                "definition_type": "relationship",
                "schema_version": "1.0.0",
                "definition_version": 1,
                "application_id": "sales_demo",
                "name": "订单商品多对多",
                "content": {
                  "relationship_type": "many_to_many",
                  "source": { "entity_id": "sales_order" },
                  "target": { "entity_id": "product" },
                  "mapping": {
                    "junction_entity_id": "sales_order_product",
                    "source_field_id": "sales_order_id",
                    "target_field_id": "product_id"
                  },
                  "ownership": "independent",
                  "lifecycle": { "delete_policy": "restrict" }
                }
              }
            }
            """);
        Assert.Equal(201, (int)relationshipResponse.StatusCode);
        await PublishDefinitionAsync("relationship", "sales_order_products");
    }
}
