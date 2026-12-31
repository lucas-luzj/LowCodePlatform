using System.Net;
using System.Text.Json;
using LowCodePlatform.Authorization.Contracts;
using LowCodePlatform.Query.Contracts;
using LowCodePlatform.Query.IntegrationTests.Acceptance;
using LowCodePlatform.Query.IntegrationTests.Support;
using Npgsql;
using Xunit;

namespace LowCodePlatform.Query.IntegrationTests.Security;

/// <summary>
/// PCR-004 BQM query authorization remediation tests. Runs against real PostgreSQL through the
/// full HTTP + authentication + PDP + BQM validator + SQL compiler pipeline.
/// </summary>
public sealed class QueryAuthorizationRemediationTests : SalesScenarioTestBase
{
    private Task SaveSalesRepPolicyAsync(
        string entityCode,
        RecordScopeAst? recordScope = null,
        bool allowAggregate = true,
        params (string Field, FieldPolicyRule Rule)[] rules) =>
        SavePermitPolicyAsync(
            ApplicationId,
            entityCode,
            SalesRepRole,
            recordScope: recordScope ?? RecordScopeAst.OwnedBySelf(),
            fieldPolicies: rules.ToDictionary(
                static item => item.Field,
                static item => item.Rule,
                StringComparer.Ordinal),
            allowAggregate: allowAggregate);

    private async Task SetOwnerUserAsync(Guid recordId, Guid userId)
    {
        await using var connection = await Database.OpenConnectionAsync();
        await using var command = new NpgsqlCommand(
            "UPDATE business.business_record SET owner_user_id = @user_id WHERE id = @id",
            connection);
        command.Parameters.AddWithValue("user_id", userId);
        command.Parameters.AddWithValue("id", recordId);
        var affected = await command.ExecuteNonQueryAsync();
        Assert.Equal(1, affected);
    }

    private static async Task<string> AssertErrorWithTextAsync(
        HttpResponseMessage response,
        int expectedStatusCode,
        string expectedCode,
        params string[] forbiddenSubstrings)
    {
        Assert.Equal(expectedStatusCode, (int)response.StatusCode);
        var text = await response.Content.ReadAsStringAsync();
        using var document = JsonDocument.Parse(text);
        var root = document.RootElement;
        Assert.Equal(expectedCode, root.GetProperty("code").GetString());
        Assert.False(string.IsNullOrWhiteSpace(root.GetProperty("message").GetString()));
        Assert.False(root.TryGetProperty("items", out _));
        Assert.False(root.TryGetProperty("data", out _));
        foreach (var forbidden in forbiddenSubstrings)
        {
            Assert.DoesNotContain(forbidden, text, StringComparison.Ordinal);
        }

        return text;
    }

    [PostgresFact]
    public async Task RelatedEntity_FieldPolicyAndUsage_RejectWithoutDataLeak()
    {
        await SaveSalesRepPolicyAsync("sales_order");
        await SaveSalesRepPolicyAsync(
            "customer",
            rules:
            [
                ("address", new FieldPolicyRule(
                    FieldPermissionLevel.Hidden,
                    null,
                    [AuthorizationContractConstants.FieldUsageRead, AuthorizationContractConstants.FieldUsageFilter])),
                ("contact_phone", new FieldPolicyRule(
                    FieldPermissionLevel.Masked,
                    "phone",
                    [AuthorizationContractConstants.FieldUsageRead])),
                ("name", new FieldPolicyRule(
                    FieldPermissionLevel.Read,
                    null,
                    [AuthorizationContractConstants.FieldUsageFilter]))
            ]);

        // Hidden related field in projection -> 403, no record content.
        const string hiddenProjection = """
            {
              "source": { "entity_id": "sales_order" },
              "relationships": [
                {
                  "relationship_id": "customer_orders",
                  "alias": "customer",
                  "mode": "project",
                  "projection": [ { "field_id": "address" } ]
                }
              ]
            }
            """;
        using (var response = await QueryAsync(hiddenProjection, ApiKeyA))
        {
            await AssertErrorWithTextAsync(
                response,
                403,
                QueryErrorCodes.QueryFieldForbidden,
                CustomerAddressA,
                "客户甲");
        }

        // Hidden related field in filter -> 403, secret value never echoed.
        const string hiddenFilter = $$"""
            {
              "source": { "entity_id": "sales_order" },
              "relationships": [
                {
                  "relationship_id": "customer_orders",
                  "alias": "customer",
                  "mode": "project",
                  "filter": {
                    "operator": "eq",
                    "field_id": "address",
                    "value": "{{CustomerAddressA}}"
                  }
                }
              ]
            }
            """;
        using (var response = await QueryAsync(hiddenFilter, ApiKeyA))
        {
            await AssertErrorWithTextAsync(
                response,
                403,
                QueryErrorCodes.QueryFieldForbidden,
                CustomerAddressA,
                "客户甲");
        }

        // Related filter missing filter usage -> 403 QUERY_FIELD_USAGE_FORBIDDEN, no phone value.
        const string usageFilter = $$"""
            {
              "source": { "entity_id": "sales_order" },
              "relationships": [
                {
                  "relationship_id": "customer_orders",
                  "alias": "customer",
                  "mode": "project",
                  "filter": {
                    "operator": "eq",
                    "field_id": "contact_phone",
                    "value": "{{CustomerPhoneA}}"
                  }
                }
              ]
            }
            """;
        using (var response = await QueryAsync(usageFilter, ApiKeyA))
        {
            await AssertErrorWithTextAsync(
                response,
                403,
                QueryErrorCodes.QueryFieldUsageForbidden,
                CustomerPhoneA,
                "客户甲");
        }

        // Related projection missing read usage -> 403 QUERY_FIELD_USAGE_FORBIDDEN, no name value.
        const string usageProjection = """
            {
              "source": { "entity_id": "sales_order" },
              "relationships": [
                {
                  "relationship_id": "customer_orders",
                  "alias": "customer",
                  "mode": "project",
                  "projection": [ { "field_id": "name" } ]
                }
              ]
            }
            """;
        using (var response = await QueryAsync(usageProjection, ApiKeyA))
        {
            await AssertErrorWithTextAsync(
                response,
                403,
                QueryErrorCodes.QueryFieldUsageForbidden,
                "客户甲");
        }

        // Implicit related projection: fields whose usages omit read must not be returned,
        // while readable masked fields keep masking.
        var ownOrder = $$"""
            {
              "source": { "entity_id": "sales_order" },
              "filter": { "operator": "eq", "field_id": "id", "value": "{{OrderA1Id:D}}" },
              "relationships": [
                {
                  "relationship_id": "customer_orders",
                  "alias": "customer",
                  "mode": "project"
                }
              ]
            }
            """;
        using (var response = await QueryAsync(ownOrder, ApiKeyA))
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var (body, text) = await ReadJsonAndTextAsync(response);
            var related = body.GetProperty("items")[0].GetProperty("relations").GetProperty("customer");
            Assert.False(related.TryGetProperty("name", out _));
            Assert.False(related.TryGetProperty("address", out _));
            Assert.Equal("138****8000", related.GetProperty("contact_phone").GetString());
            Assert.DoesNotContain("客户甲", text, StringComparison.Ordinal);
            Assert.DoesNotContain(CustomerPhoneA, text, StringComparison.Ordinal);
        }
    }

    [PostgresFact]
    public async Task RelatedEntity_RecordScope_IsEnforcedInProjectAndExistsModes()
    {
        await SaveSalesRepPolicyAsync("sales_order");
        await SaveSalesRepPolicyAsync(
            "customer",
            rules:
            [
                ("address", new FieldPolicyRule(FieldPermissionLevel.Hidden))
            ]);

        // A owns an order referencing B's customer: the related row must stay invisible.
        var crossOrderId = await CreateOrderAsAsync(
            ApiKeyA,
            "SO-A-CROSS-R",
            CustomerBId,
            "approved",
            "10.00",
            "2026-01-14");
        await SetOwnerDepartmentAsync(crossOrderId, DepartmentSalesId);

        var crossProject = $$"""
            {
              "source": { "entity_id": "sales_order" },
              "filter": { "operator": "eq", "field_id": "id", "value": "{{crossOrderId:D}}" },
              "relationships": [
                {
                  "relationship_id": "customer_orders",
                  "alias": "customer",
                  "mode": "project"
                }
              ]
            }
            """;
        using (var response = await QueryAsync(crossProject, ApiKeyA))
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var (body, text) = await ReadJsonAndTextAsync(response);
            var items = body.GetProperty("items");
            Assert.Equal(1, items.GetArrayLength());
            Assert.Equal(
                JsonValueKind.Null,
                items[0].GetProperty("relations").GetProperty("customer").ValueKind);
            Assert.DoesNotContain("C-B-001", text, StringComparison.Ordinal);
            Assert.DoesNotContain("客户乙", text, StringComparison.Ordinal);
            Assert.DoesNotContain(CustomerAddressB, text, StringComparison.Ordinal);
            Assert.DoesNotContain(CustomerPhoneB, text, StringComparison.Ordinal);
        }

        // Control: A's own customer is visible in project mode.
        var ownProject = $$"""
            {
              "source": { "entity_id": "sales_order" },
              "filter": { "operator": "eq", "field_id": "id", "value": "{{OrderA1Id:D}}" },
              "relationships": [
                {
                  "relationship_id": "customer_orders",
                  "alias": "customer",
                  "mode": "project",
                  "projection": [ { "field_id": "name" } ]
                }
              ]
            }
            """;
        using (var response = await QueryAsync(ownProject, ApiKeyA))
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var body = await ReadJsonAsync(response);
            var related = body.GetProperty("items")[0].GetProperty("relations").GetProperty("customer");
            Assert.Equal("客户甲", related.GetProperty("name").GetString());
        }

        // EXISTS mode: the cross order references a customer outside A's target scope, so it
        // must not match the exists predicate.
        const string existsQuery = """
            {
              "source": { "entity_id": "sales_order" },
              "relationships": [
                {
                  "relationship_id": "customer_orders",
                  "alias": "customer",
                  "mode": "exists"
                }
              ],
              "sort": [ { "field_id": "order_no", "direction": "asc" } ]
            }
            """;
        using (var response = await QueryAsync(existsQuery, ApiKeyA))
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var body = await ReadJsonAsync(response);
            Assert.Equal(2L, body.GetProperty("total_count").GetInt64());
            AssertOrderIdSet(body, OrderA1Id, OrderA2Id);
            Assert.DoesNotContain(crossOrderId, GetItemIds(body));
        }

        const string existsCrossFilter = """
            {
              "source": { "entity_id": "sales_order" },
              "relationships": [
                {
                  "relationship_id": "customer_orders",
                  "alias": "customer",
                  "mode": "exists",
                  "filter": {
                    "operator": "eq",
                    "field_id": "customer_code",
                    "value": "C-B-001"
                  }
                }
              ]
            }
            """;
        using (var response = await QueryAsync(existsCrossFilter, ApiKeyA))
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var body = await ReadJsonAsync(response);
            Assert.Equal(0, body.GetProperty("items").GetArrayLength());
            Assert.Equal(0L, body.GetProperty("total_count").GetInt64());
        }

        const string existsHiddenFilter = $$"""
            {
              "source": { "entity_id": "sales_order" },
              "relationships": [
                {
                  "relationship_id": "customer_orders",
                  "alias": "customer",
                  "mode": "exists",
                  "filter": {
                    "operator": "eq",
                    "field_id": "address",
                    "value": "{{CustomerAddressB}}"
                  }
                }
              ]
            }
            """;
        using (var response = await QueryAsync(existsHiddenFilter, ApiKeyA))
        {
            await AssertErrorWithTextAsync(
                response,
                403,
                QueryErrorCodes.QueryFieldForbidden,
                CustomerAddressB,
                "客户乙");
        }
    }

    [PostgresFact]
    public async Task NestedRelationship_ScopeAndFieldPolicies_AreEnforced()
    {
        await SaveSalesRepPolicyAsync("sales_order");
        await SaveSalesRepPolicyAsync("sales_order_item");
        await SaveSalesRepPolicyAsync("product");

        var productAId = await CreateRecordAsAsync(
            ApiKeyA,
            "product",
            """{ "product_code": "P-A-001", "name": "商品甲", "unit": "件", "default_price": { "amount": "10.00", "currency": "CNY" } }""");
        var productBId = await CreateRecordAsAsync(
            ApiKeyB,
            "product",
            """{ "product_code": "P-B-001", "name": "商品乙", "unit": "件", "default_price": { "amount": "20.00", "currency": "CNY" } }""");
        await SetOwnerDepartmentAsync(productAId, DepartmentSalesId);
        await SetOwnerDepartmentAsync(productBId, DepartmentSalesId);

        // Both items are owned by A; item B references B's product (outside A's product scope).
        var itemAId = await CreateRecordAsAsync(
            ApiKeyA,
            "sales_order_item",
            $$"""
            {
              "sales_order_id": "{{OrderA1Id:D}}",
              "product_id": "{{productAId:D}}",
              "quantity": { "value": "1", "unit": "件" },
              "unit_price": { "amount": "10.00", "currency": "CNY" },
              "discount": "1.0000",
              "item_amount": { "amount": "10.00", "currency": "CNY" }
            }
            """);
        var itemBId = await CreateRecordAsAsync(
            ApiKeyA,
            "sales_order_item",
            $$"""
            {
              "sales_order_id": "{{OrderA1Id:D}}",
              "product_id": "{{productBId:D}}",
              "quantity": { "value": "1", "unit": "件" },
              "unit_price": { "amount": "20.00", "currency": "CNY" },
              "discount": "1.0000",
              "item_amount": { "amount": "20.00", "currency": "CNY" }
            }
            """);
        await SetOwnerDepartmentAsync(itemAId, DepartmentSalesId);
        await SetOwnerDepartmentAsync(itemBId, DepartmentSalesId);

        // Nested exists filter only matches item B's product, which is outside A's target scope,
        // so the order has no authorized matching item and must be excluded.
        var nestedScoped = $$"""
            {
              "source": { "entity_id": "sales_order" },
              "filter": { "operator": "eq", "field_id": "id", "value": "{{OrderA1Id:D}}" },
              "relationships": [
                {
                  "relationship_id": "order_items",
                  "alias": "items",
                  "mode": "exists",
                  "relationships": [
                    {
                      "relationship_id": "item_product",
                      "alias": "product",
                      "mode": "exists",
                      "filter": {
                        "operator": "eq",
                        "field_id": "product_code",
                        "value": "P-B-001"
                      }
                    }
                  ]
                }
              ]
            }
            """;
        using (var response = await QueryAsync(nestedScoped, ApiKeyA))
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var (body, text) = await ReadJsonAndTextAsync(response);
            Assert.Equal(0, body.GetProperty("items").GetArrayLength());
            Assert.Equal(0L, body.GetProperty("total_count").GetInt64());
            Assert.DoesNotContain("P-B-001", text, StringComparison.Ordinal);
            Assert.DoesNotContain("商品乙", text, StringComparison.Ordinal);
        }

        // Control: nested exists matching A's own product keeps the order visible.
        var nestedVisible = $$"""
            {
              "source": { "entity_id": "sales_order" },
              "filter": { "operator": "eq", "field_id": "id", "value": "{{OrderA1Id:D}}" },
              "relationships": [
                {
                  "relationship_id": "order_items",
                  "alias": "items",
                  "mode": "exists",
                  "relationships": [
                    {
                      "relationship_id": "item_product",
                      "alias": "product",
                      "mode": "exists",
                      "filter": {
                        "operator": "eq",
                        "field_id": "product_code",
                        "value": "P-A-001"
                      }
                    }
                  ]
                }
              ]
            }
            """;
        using (var response = await QueryAsync(nestedVisible, ApiKeyA))
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var body = await ReadJsonAsync(response);
            Assert.Equal(1, body.GetProperty("items").GetArrayLength());
            Assert.Equal(OrderA1Id, body.GetProperty("items")[0].GetProperty("id").GetGuid());
        }

        // Nested target field policies: usage whitelist and hidden fields are enforced.
        await SaveSalesRepPolicyAsync(
            "product",
            rules:
            [
                ("name", new FieldPolicyRule(
                    FieldPermissionLevel.Read,
                    null,
                    [AuthorizationContractConstants.FieldUsageRead])),
                ("unit", new FieldPolicyRule(
                    FieldPermissionLevel.Hidden,
                    null,
                    [AuthorizationContractConstants.FieldUsageRead]))
            ]);

        var nestedUsageDenied = $$"""
            {
              "source": { "entity_id": "sales_order" },
              "filter": { "operator": "eq", "field_id": "id", "value": "{{OrderA1Id:D}}" },
              "relationships": [
                {
                  "relationship_id": "order_items",
                  "alias": "items",
                  "mode": "exists",
                  "relationships": [
                    {
                      "relationship_id": "item_product",
                      "alias": "product",
                      "mode": "exists",
                      "filter": {
                        "operator": "eq",
                        "field_id": "name",
                        "value": "商品甲"
                      }
                    }
                  ]
                }
              ]
            }
            """;
        using (var response = await QueryAsync(nestedUsageDenied, ApiKeyA))
        {
            await AssertErrorWithTextAsync(
                response,
                403,
                QueryErrorCodes.QueryFieldUsageForbidden,
                "商品甲",
                "SO-A-001");
        }

        var nestedHiddenDenied = $$"""
            {
              "source": { "entity_id": "sales_order" },
              "filter": { "operator": "eq", "field_id": "id", "value": "{{OrderA1Id:D}}" },
              "relationships": [
                {
                  "relationship_id": "order_items",
                  "alias": "items",
                  "mode": "exists",
                  "relationships": [
                    {
                      "relationship_id": "item_product",
                      "alias": "product",
                      "mode": "exists",
                      "projection": [ { "field_id": "unit" } ]
                    }
                  ]
                }
              ]
            }
            """;
        using (var response = await QueryAsync(nestedHiddenDenied, ApiKeyA))
        {
            await AssertErrorWithTextAsync(
                response,
                403,
                QueryErrorCodes.QueryFieldForbidden,
                "商品甲",
                "SO-A-001");
        }
    }

    [PostgresFact]
    public async Task Aggregate_ScopeFieldUsageAndRelationships_AreEnforced()
    {
        await SaveSalesRepPolicyAsync(
            "sales_order",
            rules:
            [
                ("total_amount", new FieldPolicyRule(
                    FieldPermissionLevel.Read,
                    null,
                    [AuthorizationContractConstants.FieldUsageRead])),
                ("business_status", new FieldPolicyRule(
                    FieldPermissionLevel.Read,
                    null,
                    [AuthorizationContractConstants.FieldUsageRead, AuthorizationContractConstants.FieldUsageAggregate])),
                ("order_date", new FieldPolicyRule(
                    FieldPermissionLevel.Hidden,
                    null,
                    [AuthorizationContractConstants.FieldUsageRead]))
            ]);

        // Root record scope: A only sees their 2 orders, never B's or other-department rows.
        const string countQuery = """
            {
              "source": { "entity_id": "sales_order" },
              "aggregates": [ { "function": "count", "alias": "order_count" } ]
            }
            """;
        using (var response = await AggregateAsync(countQuery, ApiKeyA))
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var body = await ReadJsonAsync(response);
            var row = body.GetProperty("rows")[0];
            Assert.Equal(2L, row.GetProperty("values").GetProperty("order_count").GetInt64());
        }

        // Non-aggregatable field (usages missing aggregate) -> 403 usage error.
        const string aggregateUsageDenied = """
            {
              "source": { "entity_id": "sales_order" },
              "filter": {
                "operator": "eq",
                "field_id": "total_amount_currency",
                "value": "CNY"
              },
              "aggregates": [
                { "function": "sum", "field_id": "total_amount", "alias": "total_sum" }
              ]
            }
            """;
        using (var response = await AggregateAsync(aggregateUsageDenied, ApiKeyA))
        {
            await AssertErrorWithTextAsync(
                response,
                403,
                QueryErrorCodes.QueryFieldUsageForbidden,
                "SO-A-001",
                "100.00");
        }

        // Group by hidden field -> 403 field error.
        const string groupByHidden = """
            {
              "source": { "entity_id": "sales_order" },
              "group_by": [ "order_date" ],
              "aggregates": [ { "function": "count", "alias": "cnt" } ]
            }
            """;
        using (var response = await AggregateAsync(groupByHidden, ApiKeyA))
        {
            await AssertErrorWithTextAsync(
                response,
                403,
                QueryErrorCodes.QueryFieldForbidden,
                "SO-A-001");
        }

        // Filter usage missing filter -> 403 usage error.
        const string filterUsageDenied = """
            {
              "source": { "entity_id": "sales_order" },
              "filter": {
                "operator": "eq",
                "field_id": "business_status",
                "value": "approved"
              },
              "aggregates": [ { "function": "count", "alias": "cnt" } ]
            }
            """;
        using (var response = await AggregateAsync(filterUsageDenied, ApiKeyA))
        {
            await AssertErrorWithTextAsync(
                response,
                403,
                QueryErrorCodes.QueryFieldUsageForbidden,
                "SO-A-001");
        }

        // Aggregate + relationships is explicitly rejected (previously ignored).
        const string aggregateWithRelationship = """
            {
              "source": { "entity_id": "sales_order" },
              "relationships": [
                {
                  "relationship_id": "customer_orders",
                  "alias": "customer",
                  "mode": "project"
                }
              ],
              "aggregates": [ { "function": "count", "alias": "cnt" } ]
            }
            """;
        using (var response = await AggregateAsync(aggregateWithRelationship, ApiKeyA))
        {
            await AssertErrorWithTextAsync(
                response,
                422,
                QueryErrorCodes.QueryAggregateInvalid,
                "SO-A-001");
        }
    }

    [PostgresFact]
    public async Task CursorPagination_DoesNotBypassScopeOrFieldUsage()
    {
        await SaveSalesRepPolicyAsync(
            "sales_order",
            rules:
            [
                ("order_no", new FieldPolicyRule(
                    FieldPermissionLevel.Read,
                    null,
                    [AuthorizationContractConstants.FieldUsageRead, AuthorizationContractConstants.FieldUsageSort])),
                ("business_status", new FieldPolicyRule(
                    FieldPermissionLevel.Read,
                    null,
                    [AuthorizationContractConstants.FieldUsageRead]))
            ]);

        // Sort without sort usage is rejected in cursor mode as well.
        const string cursorSortDenied = """
            {
              "source": { "entity_id": "sales_order" },
              "sort": [ { "field_id": "business_status", "direction": "asc" } ],
              "pagination": { "mode": "cursor", "page_size": 1 }
            }
            """;
        using (var response = await QueryAsync(cursorSortDenied, ApiKeyA))
        {
            await AssertErrorWithTextAsync(
                response,
                403,
                QueryErrorCodes.QueryFieldUsageForbidden,
                "SO-B-001");
        }

        const string firstPageQuery = """
            {
              "source": { "entity_id": "sales_order" },
              "sort": [ { "field_id": "order_no", "direction": "asc" } ],
              "pagination": { "mode": "cursor", "page_size": 1 }
            }
            """;
        string nextCursor;
        using (var response = await QueryAsync(firstPageQuery, ApiKeyA))
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var body = await ReadJsonAsync(response);
            Assert.True(body.GetProperty("has_more").GetBoolean());
            Assert.Equal(new[] { OrderA1Id }, GetItemIds(body));
            nextCursor = body.GetProperty("next_cursor").GetString() ?? string.Empty;
            Assert.False(string.IsNullOrWhiteSpace(nextCursor));
        }

        var secondPageQuery = $$"""
            {
              "source": { "entity_id": "sales_order" },
              "sort": [ { "field_id": "order_no", "direction": "asc" } ],
              "pagination": { "mode": "cursor", "page_size": 1, "cursor": "{{nextCursor}}" }
            }
            """;
        using (var response = await QueryAsync(secondPageQuery, ApiKeyA))
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var body = await ReadJsonAsync(response);
            Assert.False(body.GetProperty("has_more").GetBoolean());
            Assert.Equal(new[] { OrderA2Id }, GetItemIds(body));
            Assert.DoesNotContain(OrderB1Id, GetItemIds(body));
        }

        // A cursor issued for principal A cannot be replayed by principal B.
        using (var response = await QueryAsync(secondPageQuery, ApiKeyB))
        {
            await AssertErrorWithTextAsync(
                response,
                400,
                QueryErrorCodes.QueryPaginationInvalid,
                "SO-A-002");
        }
    }

    [PostgresFact]
    public async Task ImplicitProjection_DoesNotReturnFieldsWithoutReadUsage()
    {
        await SaveSalesRepPolicyAsync(
            "sales_order",
            rules:
            [
                ("business_status", new FieldPolicyRule(
                    FieldPermissionLevel.Read,
                    null,
                    [AuthorizationContractConstants.FieldUsageFilter])),
                ("order_no", new FieldPolicyRule(
                    FieldPermissionLevel.Read,
                    null,
                    [AuthorizationContractConstants.FieldUsageRead]))
            ]);

        const string query = """
            {
              "source": { "entity_id": "sales_order" },
              "filter": {
                "operator": "eq",
                "field_id": "business_status",
                "value": "approved"
              }
            }
            """;
        using (var response = await QueryAsync(query, ApiKeyA))
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var (body, text) = await ReadJsonAndTextAsync(response);
            var items = body.GetProperty("items");
            Assert.Equal(1, items.GetArrayLength());
            Assert.Equal(OrderA1Id, items[0].GetProperty("id").GetGuid());
            var data = items[0].GetProperty("data");
            Assert.False(data.TryGetProperty("business_status", out _));
            Assert.Equal("SO-A-001", data.GetProperty("order_no").GetString());
            Assert.DoesNotContain("approved", text, StringComparison.Ordinal);
        }
    }

    [PostgresFact]
    public async Task ErrorSemantics_DoNotLeakRestrictedFieldOrRecordExistence()
    {
        await SaveSalesRepPolicyAsync("sales_order");
        await SaveSalesRepPolicyAsync(
            "customer",
            rules:
            [
                ("address", new FieldPolicyRule(FieldPermissionLevel.Hidden)),
                ("contact_phone", new FieldPolicyRule(
                    FieldPermissionLevel.Read,
                    null,
                    [AuthorizationContractConstants.FieldUsageRead]))
            ]);

        const string hiddenProjection = """
            {
              "source": { "entity_id": "customer" },
              "projection": [ { "field_id": "address" } ]
            }
            """;
        using (var response = await QueryAsync(hiddenProjection, ApiKeyA))
        {
            await AssertErrorWithTextAsync(
                response,
                403,
                QueryErrorCodes.QueryFieldForbidden,
                CustomerAddressA,
                "客户甲");
        }

        var hiddenFilter = $$"""
            {
              "source": { "entity_id": "customer" },
              "filter": {
                "operator": "eq",
                "field_id": "address",
                "value": "{{CustomerAddressA}}"
              }
            }
            """;
        using (var response = await QueryAsync(hiddenFilter, ApiKeyA))
        {
            await AssertErrorWithTextAsync(
                response,
                403,
                QueryErrorCodes.QueryFieldForbidden,
                CustomerAddressA,
                "客户甲");
        }

        var usageFilter = $$"""
            {
              "source": { "entity_id": "customer" },
              "filter": {
                "operator": "eq",
                "field_id": "contact_phone",
                "value": "{{CustomerPhoneA}}"
              }
            }
            """;
        using (var response = await QueryAsync(usageFilter, ApiKeyA))
        {
            await AssertErrorWithTextAsync(
                response,
                403,
                QueryErrorCodes.QueryFieldUsageForbidden,
                CustomerPhoneA,
                "客户甲");
        }

        // Restricted record vs non-existent record: both return the same empty page shape,
        // so existence cannot be inferred from status, error code or row count.
        var restrictedRecordQuery = $$"""
            {
              "source": { "entity_id": "sales_order" },
              "filter": { "operator": "eq", "field_id": "id", "value": "{{OrderB1Id:D}}" }
            }
            """;
        var missingRecordQuery = $$"""
            {
              "source": { "entity_id": "sales_order" },
              "filter": { "operator": "eq", "field_id": "id", "value": "{{Guid.NewGuid():D}}" }
            }
            """;
        string restrictedText;
        using (var response = await QueryAsync(restrictedRecordQuery, ApiKeyA))
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var (body, text) = await ReadJsonAndTextAsync(response);
            Assert.Equal(0, body.GetProperty("items").GetArrayLength());
            Assert.Equal(0L, body.GetProperty("total_count").GetInt64());
            Assert.False(body.GetProperty("has_more").GetBoolean());
            Assert.DoesNotContain("SO-B-001", text, StringComparison.Ordinal);
            restrictedText = text;
        }

        using (var response = await QueryAsync(missingRecordQuery, ApiKeyA))
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var (body, text) = await ReadJsonAndTextAsync(response);
            Assert.Equal(0, body.GetProperty("items").GetArrayLength());
            Assert.Equal(0L, body.GetProperty("total_count").GetInt64());
            Assert.False(body.GetProperty("has_more").GetBoolean());
            Assert.Equal(restrictedText, text);
        }
    }
}
