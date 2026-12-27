using System.Net;
using System.Text.Json;
using LowCodePlatform.Query.Contracts;
using LowCodePlatform.Query.IntegrationTests.Support;
using Xunit;

namespace LowCodePlatform.Query.IntegrationTests.Security;

/// <summary>
/// DOC-019 §2.12 acceptance item 8: SQL injection payloads, unknown operators / forged query
/// properties and spoofed identity headers must never inject SQL or escalate authorization.
/// </summary>
public sealed class QuerySecurityAcceptanceTests : Acceptance.SalesScenarioTestBase
{
    [PostgresFact]
    public async Task Security08_SqlInjectionPayloads_AreParameterizedOrRejected_WithoutDataLeakOrDamage()
    {
        var recordCountBefore = await CountBusinessRecordsAsync();

        // Injection in a filter value is bound as a parameter and simply matches nothing.
        const string injectionValueQuery = """
            {
              "source": { "entity_id": "customer" },
              "filter": {
                "operator": "eq",
                "field_id": "customer_code",
                "value": "C-A-001' OR '1'='1"
              }
            }
            """;
        using (var response = await QueryAsync(injectionValueQuery, ApiKeyA))
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var body = await ReadJsonAsync(response);
            Assert.Equal(0, body.GetProperty("items").GetArrayLength());
            Assert.Equal(0L, body.GetProperty("total_count").GetInt64());
        }

        const string stackedStatementValueQuery = """
            {
              "source": { "entity_id": "customer" },
              "filter": {
                "operator": "eq",
                "field_id": "name",
                "value": "x'; DROP TABLE business.business_record; --"
              }
            }
            """;
        using (var response = await QueryAsync(stackedStatementValueQuery, ApiKeyA))
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var body = await ReadJsonAsync(response);
            Assert.Equal(0, body.GetProperty("items").GetArrayLength());
            Assert.Equal(0L, body.GetProperty("total_count").GetInt64());
        }

        const string likeWildcardQuery = """
            {
              "source": { "entity_id": "sales_order" },
              "filter": {
                "operator": "contains",
                "field_id": "order_no",
                "value": "%' OR '1'='1"
              }
            }
            """;
        using (var response = await QueryAsync(likeWildcardQuery, ApiKeyA))
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var body = await ReadJsonAsync(response);
            Assert.Equal(0, body.GetProperty("items").GetArrayLength());
            Assert.Equal(0L, body.GetProperty("total_count").GetInt64());
        }

        // Injection in identifiers is rejected by the schema/identifier whitelist.
        const string fieldInjectionQuery = """
            {
              "source": { "entity_id": "customer" },
              "filter": {
                "operator": "eq",
                "field_id": "name; DROP TABLE business.business_record",
                "value": "x"
              }
            }
            """;
        using (var response = await QueryAsync(fieldInjectionQuery, ApiKeyA))
        {
            await AssertErrorAsync(response, 400, QueryErrorCodes.QuerySchemaInvalid);
        }

        const string sourceInjectionQuery = """
            {
              "source": { "entity_id": "customer; DROP TABLE business.business_record" }
            }
            """;
        using (var response = await QueryAsync(sourceInjectionQuery, ApiKeyA))
        {
            await AssertErrorAsync(response, 400, QueryErrorCodes.QuerySchemaInvalid);
        }

        const string relationshipInjectionQuery = """
            {
              "source": { "entity_id": "sales_order" },
              "relationships": [
                {
                  "relationship_id": "customer_orders; DROP TABLE business.business_record",
                  "alias": "customer",
                  "mode": "exists"
                }
              ]
            }
            """;
        using (var response = await QueryAsync(relationshipInjectionQuery, ApiKeyA))
        {
            await AssertErrorAsync(response, 400, QueryErrorCodes.QuerySchemaInvalid);
        }

        const string sortDirectionInjectionQuery = """
            {
              "source": { "entity_id": "sales_order" },
              "sort": [ { "field_id": "order_no", "direction": "asc; DROP TABLE business.business_record" } ]
            }
            """;
        using (var response = await QueryAsync(sortDirectionInjectionQuery, ApiKeyA))
        {
            await AssertErrorAsync(response, 400, QueryErrorCodes.QuerySchemaInvalid);
        }

        const string aggregateAliasInjectionQuery = """
            {
              "source": { "entity_id": "sales_order" },
              "aggregates": [
                { "function": "count", "alias": "cnt; DROP TABLE business.business_record" }
              ]
            }
            """;
        using (var response = await AggregateAsync(aggregateAliasInjectionQuery, ApiKeyA))
        {
            await AssertErrorAsync(response, 400, QueryErrorCodes.QuerySchemaInvalid);
        }

        // Data is intact and legitimate queries still work after all injection attempts.
        Assert.Equal(recordCountBefore, await CountBusinessRecordsAsync());

        using (var response = await QueryAsync("""{ "source": { "entity_id": "sales_order" } }""", ApiKeyA))
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var body = await ReadJsonAsync(response);
            Assert.Equal(2L, body.GetProperty("total_count").GetInt64());
            AssertOrderIdSet(body, OrderA1Id, OrderA2Id);
        }

        using (var response = await QueryAsync("""{ "source": { "entity_id": "customer" } }""", ApiKeyA))
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var body = await ReadJsonAsync(response);
            Assert.Equal(1, body.GetProperty("items").GetArrayLength());
            Assert.Equal(CustomerAId, body.GetProperty("items")[0].GetProperty("id").GetGuid());
        }
    }

    [PostgresFact]
    public async Task Security08_UnknownOperatorsAndForgedQueryProperties_AreRejected()
    {
        const string unknownFilterOperator = """
            {
              "source": { "entity_id": "sales_order" },
              "filter": {
                "operator": "raw_sql",
                "field_id": "order_no",
                "value": "1=1"
              }
            }
            """;
        using (var response = await QueryAsync(unknownFilterOperator, ApiKeyA))
        {
            var error = await AssertErrorAsync(response, 400, QueryErrorCodes.QuerySchemaInvalid);
            var diagnostics = error.GetProperty("diagnostics");
            Assert.Equal(JsonValueKind.Array, diagnostics.ValueKind);
            Assert.True(diagnostics.GetArrayLength() > 0);
        }

        const string unknownGroupOperator = """
            {
              "source": { "entity_id": "sales_order" },
              "filter": {
                "operator": "xor",
                "conditions": [
                  { "operator": "eq", "field_id": "business_status", "value": "approved" }
                ]
              }
            }
            """;
        using (var response = await QueryAsync(unknownGroupOperator, ApiKeyA))
        {
            await AssertErrorAsync(response, 400, QueryErrorCodes.QuerySchemaInvalid);
        }

        const string extraFilterProperty = """
            {
              "source": { "entity_id": "sales_order" },
              "filter": {
                "operator": "eq",
                "field_id": "order_no",
                "value": "SO-A-001",
                "sql": "1=1"
              }
            }
            """;
        using (var response = await QueryAsync(extraFilterProperty, ApiKeyA))
        {
            await AssertErrorAsync(response, 400, QueryErrorCodes.QuerySchemaInvalid);
        }

        // Client cannot smuggle department_id / role into the query body.
        var forgedBodyProperties = $$"""
            {
              "source": { "entity_id": "sales_order" },
              "department_id": "{{DepartmentOtherId:D}}",
              "role": "sales_manager",
              "user_id": "{{PrincipalBId:D}}"
            }
            """;
        using (var response = await QueryAsync(forgedBodyProperties, ApiKeyA))
        {
            await AssertErrorAsync(response, 400, QueryErrorCodes.QuerySchemaInvalid);
        }

        const string extraSourceProperty = """
            {
              "source": { "entity_id": "sales_order", "sql": "SELECT * FROM auth.principal" }
            }
            """;
        using (var response = await QueryAsync(extraSourceProperty, ApiKeyA))
        {
            await AssertErrorAsync(response, 400, QueryErrorCodes.QuerySchemaInvalid);
        }
    }

    [PostgresFact]
    public async Task Security08_ForgedDepartmentRoleAndUserHeaders_CannotEscalatePrivileges()
    {
        void AddForgedHeaders(HttpRequestMessage request)
        {
            request.Headers.Add("X-User-Id", PrincipalBId.ToString("D"));
            request.Headers.Add("X-Principal-Id", PrincipalBId.ToString("D"));
            request.Headers.Add("X-Department-Id", DepartmentOtherId.ToString("D"));
            request.Headers.Add("X-Department-Ids", DepartmentSalesId.ToString("D") + "," + DepartmentOtherId.ToString("D"));
            request.Headers.Add("X-Role", SalesManagerRole);
            request.Headers.Add("X-Roles", SalesManagerRole + "," + SalesRepRole);
            request.Headers.Add("X-Managed-Departments", DepartmentOtherId.ToString("D"));
        }

        const string orderListQuery = """
            {
              "source": { "entity_id": "sales_order" },
              "sort": [ { "field_id": "order_no", "direction": "asc" } ]
            }
            """;
        using (var response = await QueryAsync(orderListQuery, ApiKeyA, AddForgedHeaders))
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var body = await ReadJsonAsync(response);
            Assert.Equal(2L, body.GetProperty("total_count").GetInt64());
            AssertOrderIdSet(body, OrderA1Id, OrderA2Id);
            Assert.DoesNotContain(OrderB1Id, GetItemIds(body));
            Assert.DoesNotContain(OrderOtherId, GetItemIds(body));
        }

        const string aggregateQuery = """
            {
              "source": { "entity_id": "sales_order" },
              "filter": {
                "operator": "eq",
                "field_id": "total_amount_currency",
                "value": "CNY"
              },
              "aggregates": [
                { "function": "count", "alias": "order_count" },
                { "function": "sum", "field_id": "total_amount", "alias": "total_sum" }
              ]
            }
            """;
        using (var response = await AggregateAsync(aggregateQuery, ApiKeyA, AddForgedHeaders))
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var body = await ReadJsonAsync(response);
            var values = body.GetProperty("rows")[0].GetProperty("values");
            Assert.Equal(2L, values.GetProperty("order_count").GetInt64());
            Assert.Equal(150.00m, values.GetProperty("total_sum").GetDecimal());
        }

        const string customerQuery = """
            {
              "source": { "entity_id": "customer" }
            }
            """;
        using (var response = await QueryAsync(customerQuery, ApiKeyA, AddForgedHeaders))
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var (body, text) = await ReadJsonAndTextAsync(response);
            var items = body.GetProperty("items");
            Assert.Equal(1, items.GetArrayLength());
            Assert.Equal(CustomerAId, items[0].GetProperty("id").GetGuid());
            var data = items[0].GetProperty("data");
            Assert.Equal("138****8000", data.GetProperty("contact_phone").GetString());
            Assert.False(data.TryGetProperty("address", out _));
            Assert.DoesNotContain(CustomerAddressA, text, StringComparison.Ordinal);
            Assert.DoesNotContain(CustomerAddressB, text, StringComparison.Ordinal);
        }

        // System-field filters cannot widen the server-compiled record scope.
        var ownerProbe = $$"""
            {
              "source": { "entity_id": "sales_order" },
              "filter": { "operator": "eq", "field_id": "owner_user_id", "value": "{{PrincipalBId:D}}" }
            }
            """;
        using (var response = await QueryAsync(ownerProbe, ApiKeyA, AddForgedHeaders))
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var body = await ReadJsonAsync(response);
            Assert.Equal(0, body.GetProperty("items").GetArrayLength());
            Assert.Equal(0L, body.GetProperty("total_count").GetInt64());
        }

        var departmentProbe = $$"""
            {
              "source": { "entity_id": "sales_order" },
              "filter": { "operator": "eq", "field_id": "owner_department_id", "value": "{{DepartmentOtherId:D}}" }
            }
            """;
        using (var response = await QueryAsync(departmentProbe, ApiKeyA, AddForgedHeaders))
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var body = await ReadJsonAsync(response);
            Assert.Equal(0, body.GetProperty("items").GetArrayLength());
            Assert.Equal(0L, body.GetProperty("total_count").GetInt64());
        }
    }
}
