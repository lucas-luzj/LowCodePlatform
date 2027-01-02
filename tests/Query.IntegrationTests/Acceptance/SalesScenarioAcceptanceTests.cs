using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using LowCodePlatform.Authorization.Contracts;
using LowCodePlatform.Query.Contracts;
using LowCodePlatform.Query.IntegrationTests.Support;
using Xunit;

namespace LowCodePlatform.Query.IntegrationTests.Acceptance;

/// <summary>
/// DOC-019 §2.12 acceptance items 1-7: three-role sales scenario end-to-end against the real
/// Query REST API and PostgreSQL 18.
/// </summary>
public sealed class SalesScenarioAcceptanceTests : SalesScenarioTestBase
{
    [PostgresFact]
    public async Task Acceptance_ComputedDisplayProjection_UsesExactSnapshotA3AndMasking()
    {
        await PublishSalesOrderComputedVersionAsync();
        await UpdateSalesRepOrderFieldPolicyAsync(allowDependencyCompute: true, maskComputedResult: false);

        const string query = """
            {
              "source": { "entity_id": "sales_order" },
              "projection": [ { "field_id": "order_no_copy" } ],
              "sort": [ { "field_id": "order_no", "direction": "asc" } ]
            }
            """;

        using (var response = await QueryAsync(query, ApiKeyA))
        {
            Assert.True(
                response.StatusCode == HttpStatusCode.OK,
                $"Computed display query failed: {await response.Content.ReadAsStringAsync()}");
            var body = await ReadJsonAsync(response);
            Assert.Equal(2L, body.GetProperty("total_count").GetInt64());
            foreach (var item in body.GetProperty("items").EnumerateArray())
            {
                var computed = item.GetProperty("data").GetProperty("order_no_copy");
                Assert.Equal("result", computed.GetProperty("kind").GetString());
                Assert.Equal("1.1.0", computed.GetProperty("protocol_version").GetString());
                Assert.Equal("order_no_copy", computed.GetProperty("field_id").GetString());
                Assert.True(computed.GetProperty("computed").GetBoolean());
                Assert.False(computed.GetProperty("masked").GetBoolean());
                Assert.Equal("string", computed.GetProperty("value").GetProperty("value_type").GetString());
                Assert.StartsWith("SO-A-", computed.GetProperty("value").GetProperty("value").GetString());
            }
        }

        // Read permission alone is insufficient: the complete dependency closure must also
        // authorize compute usage before the query executor is allowed to access business data.
        await UpdateSalesRepOrderFieldPolicyAsync(allowDependencyCompute: false, maskComputedResult: false);
        using (var denied = await QueryAsync(query, ApiKeyA))
        {
            await AssertErrorAsync(denied, 403, QueryErrorCodes.QueryFieldUsageForbidden);
        }

        // A masked root field remains visible as a typed null result; no computed value is emitted.
        await UpdateSalesRepOrderFieldPolicyAsync(allowDependencyCompute: true, maskComputedResult: true);
        using (var maskedResponse = await QueryAsync(query, ApiKeyA))
        {
            Assert.Equal(HttpStatusCode.OK, maskedResponse.StatusCode);
            var body = await ReadJsonAsync(maskedResponse);
            var computed = body.GetProperty("items")[0].GetProperty("data").GetProperty("order_no_copy");
            Assert.True(computed.GetProperty("masked").GetBoolean());
            Assert.Equal("null", computed.GetProperty("value").GetProperty("value_type").GetString());
            Assert.False(computed.GetProperty("value").TryGetProperty("value", out _));
        }
    }

    private async Task PublishSalesOrderComputedVersionAsync()
    {
        using var currentResponse = await SendAsync(
            HttpMethod.Get,
            "/api/v1/management/definitions/sales_demo/entity/sales_order");
        Assert.Equal(HttpStatusCode.OK, currentResponse.StatusCode);
        var current = JsonNode.Parse(await currentResponse.Content.ReadAsStringAsync())!.AsObject();
        var content = current["content"]!.DeepClone().AsObject();
        var fields = content["fields"]!.AsArray();
        fields.Add(new JsonObject
        {
            ["field_id"] = "order_no_copy",
            ["name"] = "订单编号副本",
            ["type"] = "string",
            ["required"] = false,
            ["readonly"] = true,
            ["computed"] = new JsonObject
            {
                ["schema_version"] = "1.0.0",
                ["field_id"] = "order_no_copy",
                ["mode"] = "display",
                ["result_type"] = "string",
                ["expression"] = new JsonObject
                {
                    ["kind"] = "field_ref",
                    ["field"] = "order_no"
                },
                ["dependencies"] = new JsonArray("order_no"),
                ["expression_version"] = 2
            }
        });

        var definition = new JsonObject
        {
            ["schema_version"] = "1.1.0",
            ["application_id"] = "sales_demo",
            ["definition_id"] = "sales_order",
            ["definition_type"] = "entity",
            ["definition_version"] = 2,
            ["name"] = current["name"]!.GetValue<string>(),
            ["content"] = content
        };
        if (current["description"] is JsonValue description
            && description.TryGetValue<string>(out var descriptionText))
        {
            definition["description"] = descriptionText;
        }
        if (current["extensions"] is { } extensions)
        {
            definition["extensions"] = extensions.DeepClone();
        }

        var requestBody = new JsonObject { ["definition"] = definition }.ToJsonString();
        using var createVersion = await SendAsync(
            HttpMethod.Post,
            "/api/v1/management/definitions/sales_demo/entity/sales_order/versions",
            requestBody,
            configure: request => request.Headers.TryAddWithoutValidation("If-Match", "\"1\""));
        Assert.Equal(HttpStatusCode.Created, createVersion.StatusCode);

        await PublishDefinitionAsync("entity", "sales_order");
    }

    private async Task UpdateSalesRepOrderFieldPolicyAsync(
        bool allowDependencyCompute,
        bool maskComputedResult)
    {
        var policies = await Database.Policies.ListPoliciesAsync(
            ApplicationId,
            "sales_order",
            [SalesRepRole]);
        var policy = Assert.Single(policies);
        var fieldPolicies = policy.FieldPolicies.ToDictionary(
            item => item.Key,
            item => item.Value,
            StringComparer.Ordinal);
        fieldPolicies["order_no"] = new(
            FieldPermissionLevel.Read,
            Usages: allowDependencyCompute ? ["read", "sort", "compute"] : ["read", "sort"]);
        fieldPolicies["order_no_copy"] = new(
            maskComputedResult ? FieldPermissionLevel.Masked : FieldPermissionLevel.Read,
            Usages: ["read"]);

        await Database.Policies.SavePolicyAsync(policy with { FieldPolicies = fieldPolicies });
    }

    [PostgresFact]
    public async Task Acceptance01_SalesRepA_OrderList_ExcludesSalesRepBOrders_AndTotalCount()
    {
        const string query = """
            {
              "source": { "entity_id": "sales_order" },
              "sort": [ { "field_id": "order_no", "direction": "asc" } ]
            }
            """;

        using var response = await QueryAsync(query, ApiKeyA);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await ReadJsonAsync(response);

        Assert.Equal(2L, body.GetProperty("total_count").GetInt64());
        AssertOrderIdSet(body, OrderA1Id, OrderA2Id);
        Assert.DoesNotContain(OrderB1Id, GetItemIds(body));
        Assert.DoesNotContain(OrderOtherId, GetItemIds(body));

        // Sales rep B only sees the records they own (B1 in dept_sales + Other in dept_other).
        using var responseB = await QueryAsync(query, ApiKeyB);
        Assert.Equal(HttpStatusCode.OK, responseB.StatusCode);
        var bodyB = await ReadJsonAsync(responseB);
        Assert.Equal(2L, bodyB.GetProperty("total_count").GetInt64());
        AssertOrderIdSet(bodyB, OrderB1Id, OrderOtherId);
    }

    [PostgresFact]
    public async Task Acceptance02_SalesRepA_QueryingKnownSalesRepBOrderUuid_CannotReadIt()
    {
        var byBId = $$"""
            {
              "source": { "entity_id": "sales_order" },
              "filter": {
                "operator": "eq",
                "field_id": "id",
                "value": "{{OrderB1Id:D}}"
              }
            }
            """;
        using (var response = await QueryAsync(byBId, ApiKeyA))
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var body = await ReadJsonAsync(response);
            Assert.Equal(0, body.GetProperty("items").GetArrayLength());
            Assert.Equal(0L, body.GetProperty("total_count").GetInt64());
        }

        // Probing by business order number is equally scoped.
        const string byBOrderNo = """
            {
              "source": { "entity_id": "sales_order" },
              "filter": {
                "operator": "eq",
                "field_id": "order_no",
                "value": "SO-B-001"
              }
            }
            """;
        using (var response = await QueryAsync(byBOrderNo, ApiKeyA))
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var body = await ReadJsonAsync(response);
            Assert.Equal(0, body.GetProperty("items").GetArrayLength());
            Assert.Equal(0L, body.GetProperty("total_count").GetInt64());
        }

        // Control: A can read their own order by the same UUID filter.
        var byAId = $$"""
            {
              "source": { "entity_id": "sales_order" },
              "filter": {
                "operator": "eq",
                "field_id": "id",
                "value": "{{OrderA1Id:D}}"
              }
            }
            """;
        using (var response = await QueryAsync(byAId, ApiKeyA))
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var body = await ReadJsonAsync(response);
            Assert.Equal(1, body.GetProperty("items").GetArrayLength());
            Assert.Equal(OrderA1Id, body.GetProperty("items")[0].GetProperty("id").GetGuid());
        }
    }

    [PostgresFact]
    public async Task Acceptance03_SalesRepA_RelatedCustomer_RespectsTargetScopeAndFieldPolicies()
    {
        // A owns an order that references B's customer: the related customer must stay invisible.
        var crossOrderId = await CreateOrderAsAsync(
            ApiKeyA,
            "SO-A-CROSS",
            CustomerBId,
            "draft",
            "10.00",
            "2026-01-14");
        await SetOwnerDepartmentAsync(crossOrderId, DepartmentSalesId);

        var crossQuery = $$"""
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
        using (var response = await QueryAsync(crossQuery, ApiKeyA))
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var (body, text) = await ReadJsonAndTextAsync(response);
            var items = body.GetProperty("items");
            Assert.Equal(1, items.GetArrayLength());
            var relations = items[0].GetProperty("relations");
            Assert.Equal(JsonValueKind.Null, relations.GetProperty("customer").ValueKind);
            Assert.DoesNotContain(CustomerAddressB, text, StringComparison.Ordinal);
            Assert.DoesNotContain(CustomerPhoneB, text, StringComparison.Ordinal);
            Assert.DoesNotContain("客户乙", text, StringComparison.Ordinal);
        }

        // A cannot read B's customer directly.
        var customerBQuery = $$"""
            {
              "source": { "entity_id": "customer" },
              "filter": { "operator": "eq", "field_id": "id", "value": "{{CustomerBId:D}}" }
            }
            """;
        using (var response = await QueryAsync(customerBQuery, ApiKeyA))
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var body = await ReadJsonAsync(response);
            Assert.Equal(0, body.GetProperty("items").GetArrayLength());
            Assert.Equal(0L, body.GetProperty("total_count").GetInt64());
        }

        // Control: A can read their own customer, with field policies applied.
        var customerAQuery = $$"""
            {
              "source": { "entity_id": "customer" },
              "filter": { "operator": "eq", "field_id": "id", "value": "{{CustomerAId:D}}" }
            }
            """;
        using (var response = await QueryAsync(customerAQuery, ApiKeyA))
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var body = await ReadJsonAsync(response);
            var items = body.GetProperty("items");
            Assert.Equal(1, items.GetArrayLength());
            var data = items[0].GetProperty("data");
            Assert.Equal("138****8000", data.GetProperty("contact_phone").GetString());
            Assert.False(data.TryGetProperty("address", out _));
        }

        // Related-entity filter on the hidden field is rejected before execution.
        const string hiddenRelationFilter = """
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
                    "value": "甲客户秘密地址"
                  }
                }
              ]
            }
            """;
        using (var response = await QueryAsync(hiddenRelationFilter, ApiKeyA))
        {
            await AssertErrorAsync(response, 403, QueryErrorCodes.QueryFieldForbidden);
        }

        // Related-entity projection of the hidden field is rejected before execution.
        const string hiddenRelationProjection = """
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
        using (var response = await QueryAsync(hiddenRelationProjection, ApiKeyA))
        {
            await AssertErrorAsync(response, 403, QueryErrorCodes.QueryFieldForbidden);
        }

        // Even a readable related filter cannot match a related row outside A's target scope.
        const string scopedRelationFilter = """
            {
              "source": { "entity_id": "sales_order" },
              "relationships": [
                {
                  "relationship_id": "customer_orders",
                  "alias": "customer",
                  "mode": "project",
                  "filter": {
                    "operator": "eq",
                    "field_id": "customer_code",
                    "value": "C-B-001"
                  }
                }
              ]
            }
            """;
        using (var response = await QueryAsync(scopedRelationFilter, ApiKeyA))
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var (body, text) = await ReadJsonAndTextAsync(response);
            var items = body.GetProperty("items");
            Assert.Equal(3, items.GetArrayLength());
            Assert.Equal(3L, body.GetProperty("total_count").GetInt64());
            foreach (var item in items.EnumerateArray())
            {
                // Project-mode relationship filters only shape the joined relation; B's customer
                // can never be joined because the target record scope excludes it.
                Assert.Equal(JsonValueKind.Null, item.GetProperty("relations").GetProperty("customer").ValueKind);
            }

            Assert.DoesNotContain("C-B-001", text, StringComparison.Ordinal);
            Assert.DoesNotContain("客户乙", text, StringComparison.Ordinal);
            Assert.DoesNotContain(CustomerAddressB, text, StringComparison.Ordinal);
        }

        // A's own order projects A's own customer with masking applied and hidden fields removed.
        var ownOrderQuery = $$"""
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
        using (var response = await QueryAsync(ownOrderQuery, ApiKeyA))
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var (body, text) = await ReadJsonAndTextAsync(response);
            var related = body.GetProperty("items")[0].GetProperty("relations").GetProperty("customer");
            Assert.Equal("138****8000", related.GetProperty("contact_phone").GetString());
            Assert.Equal("客户甲", related.GetProperty("name").GetString());
            Assert.False(related.TryGetProperty("address", out _));
            Assert.DoesNotContain(CustomerPhoneA, text, StringComparison.Ordinal);
            Assert.DoesNotContain(CustomerAddressA, text, StringComparison.Ordinal);
        }
    }

    [PostgresFact]
    public async Task Acceptance04_SalesRepA_Aggregates_CannotInferSalesRepBOrders()
    {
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

        const string scopedAggregate = """
            {
              "source": { "entity_id": "sales_order" },
              "filter": {
                "operator": "eq",
                "field_id": "total_amount_currency",
                "value": "CNY"
              },
              "aggregates": [
                { "function": "count", "alias": "order_count" },
                { "function": "sum", "field_id": "total_amount", "alias": "total_sum" },
                { "function": "avg", "field_id": "total_amount", "alias": "avg_amount" }
              ]
            }
            """;
        using (var response = await AggregateAsync(scopedAggregate, ApiKeyA))
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var body = await ReadJsonAsync(response);
            var values = body.GetProperty("rows")[0].GetProperty("values");
            Assert.Equal(2L, values.GetProperty("order_count").GetInt64());
            // 100.00 + 50.00 only; B's 999.00 and the other department's 5000.00 are excluded.
            Assert.Equal(150.00m, values.GetProperty("total_sum").GetDecimal());
            Assert.Equal(75.00m, values.GetProperty("avg_amount").GetDecimal());
        }

        var probeB = $$"""
            {
              "source": { "entity_id": "sales_order" },
              "filter": { "operator": "eq", "field_id": "id", "value": "{{OrderB1Id:D}}" },
              "aggregates": [ { "function": "count", "alias": "order_count" } ]
            }
            """;
        using (var response = await AggregateAsync(probeB, ApiKeyA))
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var body = await ReadJsonAsync(response);
            var values = body.GetProperty("rows")[0].GetProperty("values");
            Assert.Equal(0L, values.GetProperty("order_count").GetInt64());
        }
    }

    [PostgresFact]
    public async Task Acceptance05_SalesManager_SeesManagedDepartmentOrders_NotOtherDepartments()
    {
        const string listQuery = """
            {
              "source": { "entity_id": "sales_order" }
            }
            """;
        using (var response = await QueryAsync(listQuery, ApiKeyManager))
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var body = await ReadJsonAsync(response);
            Assert.Equal(3L, body.GetProperty("total_count").GetInt64());
            AssertOrderIdSet(body, OrderA1Id, OrderA2Id, OrderB1Id);
            Assert.DoesNotContain(OrderOtherId, GetItemIds(body));
        }

        var otherDeptProbe = $$"""
            {
              "source": { "entity_id": "sales_order" },
              "filter": { "operator": "eq", "field_id": "id", "value": "{{OrderOtherId:D}}" }
            }
            """;
        using (var response = await QueryAsync(otherDeptProbe, ApiKeyManager))
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var body = await ReadJsonAsync(response);
            Assert.Equal(0, body.GetProperty("items").GetArrayLength());
            Assert.Equal(0L, body.GetProperty("total_count").GetInt64());
        }

        const string managerAggregate = """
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
        using (var response = await AggregateAsync(managerAggregate, ApiKeyManager))
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var body = await ReadJsonAsync(response);
            var values = body.GetProperty("rows")[0].GetProperty("values");
            Assert.Equal(3L, values.GetProperty("order_count").GetInt64());
            // 100.00 + 50.00 + 999.00; the other department's 5000.00 is excluded.
            Assert.Equal(1149.00m, values.GetProperty("total_sum").GetDecimal());
        }
    }

    [PostgresFact]
    public async Task Acceptance06_HiddenField_NeverReturned_AndForbiddenAsFilterSortGroupBy()
    {
        using (var response = await QueryAsync("""{ "source": { "entity_id": "customer" } }""", ApiKeyA))
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var (body, text) = await ReadJsonAndTextAsync(response);
            var items = body.GetProperty("items");
            Assert.Equal(1, items.GetArrayLength());
            var data = items[0].GetProperty("data");
            Assert.False(data.TryGetProperty("address", out _));
            Assert.DoesNotContain(CustomerAddressA, text, StringComparison.Ordinal);
        }

        const string projectionQuery = """
            {
              "source": { "entity_id": "customer" },
              "projection": [ { "field_id": "address" } ]
            }
            """;
        using (var response = await QueryAsync(projectionQuery, ApiKeyA))
        {
            await AssertErrorAsync(response, 403, QueryErrorCodes.QueryFieldForbidden);
        }

        const string filterQuery = """
            {
              "source": { "entity_id": "customer" },
              "filter": { "operator": "eq", "field_id": "address", "value": "甲客户秘密地址" }
            }
            """;
        using (var response = await QueryAsync(filterQuery, ApiKeyA))
        {
            await AssertErrorAsync(response, 403, QueryErrorCodes.QueryFieldForbidden);
        }

        const string sortQuery = """
            {
              "source": { "entity_id": "customer" },
              "sort": [ { "field_id": "address", "direction": "asc" } ]
            }
            """;
        using (var response = await QueryAsync(sortQuery, ApiKeyA))
        {
            await AssertErrorAsync(response, 403, QueryErrorCodes.QueryFieldForbidden);
        }

        const string groupByQuery = """
            {
              "source": { "entity_id": "customer" },
              "group_by": [ "address" ],
              "aggregates": [ { "function": "count", "alias": "customer_count" } ]
            }
            """;
        using (var response = await AggregateAsync(groupByQuery, ApiKeyA))
        {
            await AssertErrorAsync(response, 403, QueryErrorCodes.QueryFieldForbidden);
        }
    }

    [PostgresFact]
    public async Task Acceptance07_MaskedFields_MaskedInRootAndRelatedQueries_CannotBypass()
    {
        const string projectedPhone = """
            {
              "source": { "entity_id": "customer" },
              "projection": [ { "field_id": "contact_phone", "alias": "phone" } ]
            }
            """;
        using (var response = await QueryAsync(projectedPhone, ApiKeyA))
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var (body, text) = await ReadJsonAndTextAsync(response);
            var data = body.GetProperty("items")[0].GetProperty("data");
            Assert.Equal("138****8000", data.GetProperty("phone").GetString());
            Assert.DoesNotContain(CustomerPhoneA, text, StringComparison.Ordinal);
        }

        var ownOrderQuery = $$"""
            {
              "source": { "entity_id": "sales_order" },
              "filter": { "operator": "eq", "field_id": "id", "value": "{{OrderA1Id:D}}" }
            }
            """;
        using (var response = await QueryAsync(ownOrderQuery, ApiKeyA))
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var (body, text) = await ReadJsonAndTextAsync(response);
            var data = body.GetProperty("items")[0].GetProperty("data");
            Assert.Equal(new string('*', "SO-A-001".Length), data.GetProperty("order_no").GetString());
            Assert.DoesNotContain("SO-A-001", text, StringComparison.Ordinal);
        }

        var relatedQuery = $$"""
            {
              "source": { "entity_id": "sales_order" },
              "filter": { "operator": "eq", "field_id": "id", "value": "{{OrderA1Id:D}}" },
              "relationships": [
                {
                  "relationship_id": "customer_orders",
                  "alias": "customer",
                  "mode": "project",
                  "projection": [ { "field_id": "contact_phone", "alias": "phone" } ]
                }
              ]
            }
            """;
        using (var response = await QueryAsync(relatedQuery, ApiKeyA))
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var (body, text) = await ReadJsonAndTextAsync(response);
            var related = body.GetProperty("items")[0].GetProperty("relations").GetProperty("customer");
            Assert.Equal("138****8000", related.GetProperty("phone").GetString());
            Assert.DoesNotContain(CustomerPhoneA, text, StringComparison.Ordinal);
        }

        var relatedDefaultProjection = $$"""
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
        using (var response = await QueryAsync(relatedDefaultProjection, ApiKeyA))
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var (body, text) = await ReadJsonAndTextAsync(response);
            var related = body.GetProperty("items")[0].GetProperty("relations").GetProperty("customer");
            Assert.Equal("138****8000", related.GetProperty("contact_phone").GetString());
            Assert.False(related.TryGetProperty("address", out _));
            Assert.DoesNotContain(CustomerPhoneA, text, StringComparison.Ordinal);
            Assert.DoesNotContain(CustomerAddressA, text, StringComparison.Ordinal);
        }
    }

    [PostgresFact]
    public async Task AcceptancePagination_MobileAndDesktopModes_ApplySameAuthorizationScope()
    {
        const string desktopQuery = """
            {
              "source": { "entity_id": "sales_order" },
              "sort": [ { "field_id": "order_no", "direction": "asc" } ],
              "pagination": { "mode": "offset", "page": 1, "page_size": 20 }
            }
            """;
        using (var response = await QueryAsync(desktopQuery, ApiKeyA))
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var body = await ReadJsonAsync(response);
            Assert.Equal(2L, body.GetProperty("total_count").GetInt64());
            AssertOrderIdSet(body, OrderA1Id, OrderA2Id);
        }

        const string mobilePageOne = """
            {
              "source": { "entity_id": "sales_order" },
              "sort": [ { "field_id": "order_no", "direction": "asc" } ],
              "pagination": { "mode": "offset", "page": 1, "page_size": 1 }
            }
            """;
        using (var response = await QueryAsync(mobilePageOne, ApiKeyA))
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var body = await ReadJsonAsync(response);
            Assert.Equal(2L, body.GetProperty("total_count").GetInt64());
            Assert.True(body.GetProperty("has_more").GetBoolean());
            Assert.Equal(new[] { OrderA1Id }, GetItemIds(body));
        }

        const string mobilePageTwo = """
            {
              "source": { "entity_id": "sales_order" },
              "sort": [ { "field_id": "order_no", "direction": "asc" } ],
              "pagination": { "mode": "offset", "page": 2, "page_size": 1 }
            }
            """;
        using (var response = await QueryAsync(mobilePageTwo, ApiKeyA))
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var body = await ReadJsonAsync(response);
            Assert.Equal(2L, body.GetProperty("total_count").GetInt64());
            Assert.False(body.GetProperty("has_more").GetBoolean());
            Assert.Equal(new[] { OrderA2Id }, GetItemIds(body));
        }

        const string cursorFirstQuery = """
            {
              "source": { "entity_id": "sales_order" },
              "sort": [ { "field_id": "order_no", "direction": "asc" } ],
              "pagination": { "mode": "cursor", "page_size": 1 }
            }
            """;
        string nextCursor;
        using (var response = await QueryAsync(cursorFirstQuery, ApiKeyA))
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var body = await ReadJsonAsync(response);
            Assert.Equal(JsonValueKind.Null, body.GetProperty("total_count").ValueKind);
            Assert.True(body.GetProperty("has_more").GetBoolean());
            Assert.Equal(new[] { OrderA1Id }, GetItemIds(body));
            nextCursor = body.GetProperty("next_cursor").GetString() ?? string.Empty;
            Assert.False(string.IsNullOrWhiteSpace(nextCursor));
        }

        var cursorSecondQuery = $$"""
            {
              "source": { "entity_id": "sales_order" },
              "sort": [ { "field_id": "order_no", "direction": "asc" } ],
              "pagination": { "mode": "cursor", "page_size": 1, "cursor": "{{nextCursor}}" }
            }
            """;
        using (var response = await QueryAsync(cursorSecondQuery, ApiKeyA))
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var body = await ReadJsonAsync(response);
            Assert.False(body.GetProperty("has_more").GetBoolean());
            Assert.Equal(new[] { OrderA2Id }, GetItemIds(body));
        }
    }
}
