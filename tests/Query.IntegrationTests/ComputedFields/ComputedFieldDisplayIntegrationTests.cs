using System.Net;
using System.Text.Json;
using Npgsql;
using LowCodePlatform.Authorization.Contracts;
using LowCodePlatform.Query.Contracts;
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
        const string deniedRoleCode = "computed_sales_order_reader_without_compute";
        const string deniedApiKey = "sk-computed-sales-order-reader-denied";
        const string allowedRoleCode = "computed_sales_order_reader_with_compute";
        const string allowedApiKey = "sk-computed-sales-order-reader-allowed";
        const string maskedRoleCode = "computed_sales_order_reader_masked";
        const string maskedApiKey = "sk-computed-sales-order-reader-masked";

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
                      "field_id": "amount",
                      "name": "Amount",
                      "type": "integer",
                      "required": true
                    },
                    {
                      "field_id": "internal_code",
                      "name": "Internal Code",
                      "type": "string",
                      "required": false
                    },
                    {
                      "field_id": "private_note",
                      "name": "Private Note",
                      "type": "string",
                      "required": false
                    },
                    {
                      "field_id": "amount_copy",
                      "name": "Amount Copy",
                      "type": "integer",
                      "required": false,
                      "readonly": true,
                      "computed": {
                        "schema_version": "1.0.0",
                        "field_id": "amount_copy",
                        "mode": "display",
                        "result_type": "integer",
                        "expression": { "kind": "field_ref", "field": "amount" },
                        "dependencies": ["amount"],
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
        var deniedFieldPolicies = new Dictionary<string, FieldPolicyRule>(StringComparer.Ordinal)
        {
            ["amount"] = new(
                FieldPermissionLevel.Read,
                null,
                [AuthorizationContractConstants.FieldUsageRead])
        };
        var allowedFieldPolicies = new Dictionary<string, FieldPolicyRule>(StringComparer.Ordinal)
        {
            ["internal_code"] = new(FieldPermissionLevel.Hidden),
            ["private_note"] = new(
                FieldPermissionLevel.WriteOnly,
                null,
                [AuthorizationContractConstants.FieldUsageWrite]),
            ["amount_copy"] = new(
                FieldPermissionLevel.Read,
                null,
                [
                    AuthorizationContractConstants.FieldUsageRead,
                    AuthorizationContractConstants.FieldUsageAggregate
                ]),
            ["amount"] = new(
                FieldPermissionLevel.Read,
                null,
                [
                    AuthorizationContractConstants.FieldUsageRead,
                    AuthorizationContractConstants.FieldUsageCompute
                ])
        };
        var maskedFieldPolicies = new Dictionary<string, FieldPolicyRule>(StringComparer.Ordinal)
        {
            ["amount_copy"] = new(FieldPermissionLevel.Masked),
            ["amount"] = new(
                FieldPermissionLevel.Read,
                null,
                [
                    AuthorizationContractConstants.FieldUsageRead,
                    AuthorizationContractConstants.FieldUsageCompute
                ])
        };
        await SavePermitPolicyAsync(applicationId, entityCode, deniedRoleCode, fieldPolicies: deniedFieldPolicies);
        await SavePermitPolicyAsync(
            applicationId,
            entityCode,
            allowedRoleCode,
            fieldPolicies: allowedFieldPolicies,
            allowAggregate: true);
        await SavePermitPolicyAsync(applicationId, entityCode, maskedRoleCode, fieldPolicies: maskedFieldPolicies);
        await CreatePrincipalAsync("computed.sales.order.reader.denied", deniedApiKey, deniedRoleCode);
        await CreatePrincipalAsync("computed.sales.order.reader.allowed", allowedApiKey, allowedRoleCode);
        await CreatePrincipalAsync("computed.sales.order.reader.masked", maskedApiKey, maskedRoleCode);

        var recordId = await CreateRecordAsync(entityCode, """{ "order_no": "CF-SO-001", "amount": 7 }""");

        const string query = """
            {
              "source": { "entity_id": "computed_sales_order" },
              "projection": [ { "field_id": "amount_copy" } ]
            }
            """;
        using (var deniedResponse = await QueryAsync(query, deniedApiKey))
        {
            var denied = await AssertErrorAsync(
                deniedResponse,
                403,
                QueryErrorCodes.QueryFieldUsageForbidden);
            Assert.False(denied.TryGetProperty("items", out _));
        }

        using (var response = await QueryAsync(query, allowedApiKey))
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var body = await ReadJsonAsync(response);
            var items = body.GetProperty("items");
            Assert.Single(items.EnumerateArray());
            var data = items[0].GetProperty("data");
            var computedResult = data.GetProperty("amount_copy");
            Assert.Equal("result", computedResult.GetProperty("kind").GetString());
            Assert.Equal("1.1.0", computedResult.GetProperty("protocol_version").GetString());
            Assert.Equal("amount_copy", computedResult.GetProperty("field_id").GetString());
            Assert.True(computedResult.GetProperty("computed").GetBoolean());
            Assert.False(computedResult.GetProperty("masked").GetBoolean());
            Assert.Equal(1, computedResult.GetProperty("definition_version").GetInt32());
            Assert.Equal("2.0.0", computedResult.GetProperty("engine_semantic_version").GetString());
            var value = computedResult.GetProperty("value");
            Assert.Equal("integer", value.GetProperty("value_type").GetString());
            Assert.Equal(7, value.GetProperty("value").GetInt32());
            Assert.Single(data.EnumerateObject());

            var fieldPermissions = body.GetProperty("field_permissions");
            var amountCopyPermissions = fieldPermissions.GetProperty("amount_copy");
            Assert.True(amountCopyPermissions.GetProperty("can_read").GetBoolean());
            Assert.True(amountCopyPermissions.GetProperty("can_aggregate").GetBoolean());
            Assert.False(amountCopyPermissions.GetProperty("can_write").GetBoolean());
            Assert.True(fieldPermissions.GetProperty("amount").GetProperty("can_compute").GetBoolean());
            Assert.False(fieldPermissions.TryGetProperty("internal_code", out _));
            var privateNotePermissions = fieldPermissions.GetProperty("private_note");
            Assert.False(privateNotePermissions.GetProperty("can_read").GetBoolean());
            Assert.True(privateNotePermissions.GetProperty("can_write").GetBoolean());
        }

        using (var maskedResponse = await QueryAsync(query, maskedApiKey))
        {
            Assert.Equal(HttpStatusCode.OK, maskedResponse.StatusCode);
            var maskedBody = await ReadJsonAsync(maskedResponse);
            var maskedResult = maskedBody.GetProperty("items")[0]
                .GetProperty("data")
                .GetProperty("amount_copy");
            Assert.True(maskedResult.GetProperty("masked").GetBoolean());
            Assert.Equal("null", maskedResult.GetProperty("value").GetProperty("value_type").GetString());
            Assert.False(maskedResult.GetProperty("value").TryGetProperty("value", out _));
        }

        // The computed result is a display projection, never a persisted business field.
        await using (var connection = await Database.OpenConnectionAsync())
        await using (var command = new NpgsqlCommand(
            "SELECT data ? 'amount_copy' FROM business.business_record WHERE id = @record_id",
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
                "field_id": "amount_copy",
                "value": 7
              }
            }
            """;
        using var filteredResponse = await QueryAsync(filteredQuery, allowedApiKey);
        var filterError = await AssertErrorAsync(
            filteredResponse,
            422,
            QueryErrorCodes.QueryDerivedFieldUnsupported);
        Assert.False(filterError.TryGetProperty("items", out _));

        const string sortedQuery = """
            {
              "source": { "entity_id": "computed_sales_order" },
              "sort": [ { "field_id": "amount_copy", "direction": "asc" } ]
            }
            """;
        using var sortedResponse = await QueryAsync(sortedQuery, allowedApiKey);
        var sortError = await AssertErrorAsync(
            sortedResponse,
            422,
            QueryErrorCodes.QueryDerivedFieldUnsupported);
        Assert.False(sortError.TryGetProperty("items", out _));

        const string aggregateQuery = """
            {
              "source": { "entity_id": "computed_sales_order" },
              "aggregates": [
                { "function": "sum", "field_id": "amount_copy", "alias": "amount_copy_sum" }
              ]
            }
            """;
        using var aggregateResponse = await AggregateAsync(aggregateQuery, allowedApiKey);
        var aggregateError = await AssertErrorAsync(
            aggregateResponse,
            422,
            QueryErrorCodes.QueryDerivedFieldUnsupported);
        Assert.False(aggregateError.TryGetProperty("rows", out _));
    }
}
