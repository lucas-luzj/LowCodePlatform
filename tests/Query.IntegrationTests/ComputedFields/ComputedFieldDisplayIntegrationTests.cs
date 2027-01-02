using System.Net;
using System.Text.Json;
using Npgsql;
using LowCodePlatform.Query.IntegrationTests.Api;
using LowCodePlatform.Query.IntegrationTests.Support;
using Xunit;

namespace LowCodePlatform.Query.IntegrationTests.ComputedFields;

/// <summary>
/// Exercises the published Definition snapshot through the real PostgreSQL + HTTP + A3 + BQM
/// production path. A computed display value must be returned by QueryRuntime without being
/// written into the business record JSONB payload.
/// </summary>
public sealed class ComputedFieldDisplayIntegrationTests : QueryApiTestBase
{
    protected override Task OnInitializedAsync() => SeedSalesDemoAsync();

    [PostgresFact]
    public async Task PublishedDisplayComputedField_IsEvaluatedWithoutPersistingItsValue()
    {
        const string entityCode = "computed_sales_order";
        const string roleCode = "computed_sales_order_reader";
        const string apiKey = "sk-computed-sales-order-reader";

        const string definitionRequest = """
            {
              "application_id": "sales_demo",
              "definition_type": "entity",
              "definition": {
                "definition_id": "computed_sales_order",
                "definition_type": "entity",
                "schema_version": "1.1.0",
                "definition_version": 1,
                "application_id": "sales_demo",
                "name": "Computed Sales Order",
                "content": {
                  "code": "ComputedSalesOrder",
                  "identity": { "strategy": "uuid" },
                  "storage": { "strategy": "hybrid" },
                  "fields": [
                    {
                      "field_id": "order_no",
                      "name": "Order Number",
                      "type": "string",
                      "required": true
                    },
                    {
                      "field_id": "is_priority",
                      "name": "Is Priority",
                      "type": "boolean",
                      "required": false,
                      "readonly": true,
                      "computed": {
                        "schema_version": "1.0.0",
                        "field_id": "is_priority",
                        "mode": "display",
                        "result_type": "boolean",
                        "expression": { "kind": "literal", "value": true },
                        "dependencies": [],
                        "expression_version": 2
                      }
                    }
                  ],
                  "system_fields": {
                    "owner_department_id": true,
                    "owner_user_id": true,
                    "created_by": true,
                    "created_at": true,
                    "modified_by": true,
                    "modified_at": true,
                    "version": true
                  }
                }
              }
            }
            """;

        using (var create = await SendAsync(HttpMethod.Post, "/api/v1/management/definitions", definitionRequest))
        {
            Assert.Equal(HttpStatusCode.Created, create.StatusCode);
        }

        using (var publish = await SendAsync(
                   HttpMethod.Post,
                   $"/api/v1/management/definitions/{SalesDemoApplication}/entity/{entityCode}/publish"))
        {
            Assert.Equal(HttpStatusCode.OK, publish.StatusCode);
        }

        var applicationId = await GetApplicationDbIdAsync();
        await SavePermitPolicyAsync(applicationId, entityCode, roleCode);
        await CreatePrincipalAsync("computed.sales.order.reader", apiKey, roleCode);

        var recordId = await CreateRecordAsync(entityCode, """{ "order_no": "CF-SO-001" }""");

        const string query = """
            {
              "source": { "entity_id": "computed_sales_order" },
              "projection": [ { "field_id": "is_priority" } ]
            }
            """;
        using (var response = await QueryAsync(query, apiKey))
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var body = await ReadJsonAsync(response);
            var items = body.GetProperty("items");
            Assert.Single(items.EnumerateArray());
            var data = items[0].GetProperty("data");
            var computedResult = data.GetProperty("is_priority");
            Assert.Equal("result", computedResult.GetProperty("kind").GetString());
            Assert.Equal("1.1.0", computedResult.GetProperty("protocol_version").GetString());
            Assert.Equal("is_priority", computedResult.GetProperty("field_id").GetString());
            Assert.True(computedResult.GetProperty("computed").GetBoolean());
            Assert.False(computedResult.GetProperty("masked").GetBoolean());
            Assert.Equal(1, computedResult.GetProperty("definition_version").GetInt32());
            Assert.Equal("2.0.0", computedResult.GetProperty("engine_semantic_version").GetString());
            var value = computedResult.GetProperty("value");
            Assert.Equal("boolean", value.GetProperty("value_type").GetString());
            Assert.True(value.GetProperty("value").GetBoolean());
            Assert.Single(data.EnumerateObject());
        }

        // The computed result is a display projection, never a persisted business field.
        await using (var connection = await Database.OpenConnectionAsync())
        await using (var command = new NpgsqlCommand(
            "SELECT data ? 'is_priority' FROM business.business_record WHERE id = @record_id",
            connection))
        {
            command.Parameters.AddWithValue("record_id", recordId);
            Assert.False((bool)(await command.ExecuteScalarAsync())!);
        }

        // Display-only computed fields cannot silently become SQL filter expressions.
        const string filteredQuery = """
            {
              "source": { "entity_id": "computed_sales_order" },
              "filter": {
                "operator": "eq",
                "field_id": "is_priority",
                "value": true
              }
            }
            """;
        using var filteredResponse = await QueryAsync(filteredQuery, apiKey);
        var error = await AssertErrorAsync(
            filteredResponse,
            422,
            "QUERY_DERIVED_FIELD_UNSUPPORTED");
        Assert.False(error.TryGetProperty("items", out _));
    }
}
