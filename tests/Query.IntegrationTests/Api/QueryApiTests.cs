using System.Net;
using System.Text.Json;
using LowCodePlatform.Authorization.Contracts;
using LowCodePlatform.Query.IntegrationTests.Support;
using Npgsql;
using Xunit;

namespace LowCodePlatform.Query.IntegrationTests.Api;

public sealed class QueryApiTests : QueryApiTestBase
{
    protected override Task OnInitializedAsync() => SeedSalesDemoAsync();

    [PostgresFact]
    public async Task Query_EntityPermitWithoutApplicationAccess_IsDenied()
    {
        var applicationId = await GetApplicationDbIdAsync();
        const string role = "entity_only_reader";
        const string apiKey = "sk-entity-only-reader";
        await SavePermitPolicyAsync(applicationId, "customer", role);
        await CreatePrincipalAsync("entity.only.reader", apiKey, role);

        // Remove only the independently granted application.access policy while leaving
        // the EntityAccessPolicy permit intact.
        await using (var connection = await Database.OpenConnectionAsync())
        await using (var command = new NpgsqlCommand(
            """
            DELETE FROM auth.resource_policy
            WHERE application_id = @application_id
              AND resource_type = 'application'
              AND resource_id = 'sales_demo'
              AND action = 'access'
              AND subject_id = @role_code;

            UPDATE auth.resource_policy_revision
            SET revision = revision + 1, updated_at = now()
            WHERE application_id = @application_id;
            """,
            connection))
        {
            command.Parameters.AddWithValue("application_id", applicationId);
            command.Parameters.AddWithValue("role_code", role);
            await command.ExecuteNonQueryAsync();
        }

        using var response = await QueryAsync(
            """{ "source": { "entity_id": "customer" } }""",
            apiKey);
        await AssertErrorAsync(
            response,
            403,
            AuthorizationErrorCodes.ApplicationAccessDenied);
    }

    [PostgresFact]
    public async Task Query_FilterSortOffsetPagination_ReturnsProjectedRowsAndTotalCount()
    {
        var applicationId = await GetApplicationDbIdAsync();
        const string role = "q1_reader";
        const string apiKey = "sk-q1-reader-key";
        await SavePermitPolicyAsync(applicationId, "customer", role);
        await CreatePrincipalAsync("q1.reader", apiKey, role);

        await CreateRecordAsync("customer", """{ "customer_code": "C0001", "name": "客户一" }""");
        await CreateRecordAsync("customer", """{ "customer_code": "C0002", "name": "客户二" }""");
        await CreateRecordAsync("customer", """{ "customer_code": "C0003", "name": "客户三" }""");
        await CreateRecordAsync("customer", """{ "customer_code": "C0004", "name": "客户四" }""");
        await CreateRecordAsync("customer", """{ "customer_code": "C0005", "name": "客户五" }""");

        var query = """
            {
              "source": { "entity_id": "customer" },
              "projection": [
                { "field_id": "customer_code" },
                { "field_id": "name", "alias": "customer_name" }
              ],
              "filter": {
                "operator": "starts_with",
                "field_id": "customer_code",
                "value": "C00"
              },
              "sort": [ { "field_id": "customer_code", "direction": "desc" } ],
              "pagination": { "mode": "offset", "page": 1, "page_size": 2 }
            }
            """;

        using var response = await QueryAsync(query, apiKey);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await ReadJsonAsync(response);

        Assert.Equal(1, body.GetProperty("page").GetInt32());
        Assert.Equal(2, body.GetProperty("page_size").GetInt32());
        Assert.Equal(5, body.GetProperty("total_count").GetInt64());
        Assert.True(body.GetProperty("has_more").GetBoolean());
        var items = body.GetProperty("items");
        Assert.Equal(2, items.GetArrayLength());

        var first = items[0];
        Assert.NotEqual(Guid.Empty, first.GetProperty("id").GetGuid());
        Assert.True(first.GetProperty("version").GetInt64() >= 1);
        var firstData = first.GetProperty("data");
        Assert.Equal("C0005", firstData.GetProperty("customer_code").GetString());
        Assert.Equal("客户五", firstData.GetProperty("customer_name").GetString());
        Assert.Equal(2, firstData.EnumerateObject().Count());
        Assert.False(first.TryGetProperty("relations", out _));

        var secondPageQuery = query.Replace("\"page\": 1", "\"page\": 2", StringComparison.Ordinal);
        using var secondResponse = await QueryAsync(secondPageQuery, apiKey);
        Assert.Equal(HttpStatusCode.OK, secondResponse.StatusCode);
        var secondBody = await ReadJsonAsync(secondResponse);
        var secondItems = secondBody.GetProperty("items");
        Assert.Equal(2, secondItems.GetArrayLength());
        Assert.Equal("C0003", secondItems[0].GetProperty("data").GetProperty("customer_code").GetString());
        Assert.Equal("C0002", secondItems[1].GetProperty("data").GetProperty("customer_code").GetString());
        Assert.True(secondBody.GetProperty("has_more").GetBoolean());
    }

    [PostgresFact]
    public async Task Query_FieldSecurity_TrimsHiddenAndMasksFields_ForRootAndRelatedEntities()
    {
        var applicationId = await GetApplicationDbIdAsync();
        const string role = "masked_reader";
        const string apiKey = "sk-masked-reader-key";

        var customerPolicies = new Dictionary<string, FieldPolicyRule>(StringComparer.Ordinal)
        {
            ["contact_phone"] = new(FieldPermissionLevel.Masked, "phone"),
            ["address"] = new(FieldPermissionLevel.Hidden),
            ["name"] = new(FieldPermissionLevel.Read)
        };
        var orderPolicies = new Dictionary<string, FieldPolicyRule>(StringComparer.Ordinal)
        {
            ["order_no"] = new(FieldPermissionLevel.Masked, "full")
        };
        await SavePermitPolicyAsync(applicationId, "customer", role, fieldPolicies: customerPolicies);
        await SavePermitPolicyAsync(applicationId, "sales_order", role, fieldPolicies: orderPolicies);
        await CreatePrincipalAsync("masked.reader", apiKey, role);

        var customerId = await CreateRecordAsync(
            "customer",
            """{ "customer_code": "MC001", "name": "掩码客户", "contact_phone": "13800138000", "address": "秘密地址" }""");
        await CreateRecordAsync(
            "sales_order",
            $$"""
            {
              "order_no": "SO-MASK-1",
              "customer_id": "{{customerId:D}}",
              "order_date": "2026-01-15",
              "business_status": "draft",
              "total_amount": { "amount": "100.00", "currency": "CNY" }
            }
            """);

        // Root entity: masked field is deterministically masked, hidden field is removed.
        using (var customerResponse = await QueryAsync("""{ "source": { "entity_id": "customer" } }""", apiKey))
        {
            Assert.Equal(HttpStatusCode.OK, customerResponse.StatusCode);
            var customerBody = await ReadJsonAsync(customerResponse);
            var data = customerBody.GetProperty("items")[0].GetProperty("data");
            Assert.Equal("138****8000", data.GetProperty("contact_phone").GetString());
            Assert.Equal("掩码客户", data.GetProperty("name").GetString());
            Assert.False(data.TryGetProperty("address", out _));
        }

        // Related entity projection applies the same hidden/masked trimming.
        var orderQuery = """
            {
              "source": { "entity_id": "sales_order" },
              "relationships": [
                {
                  "relationship_id": "customer_orders",
                  "alias": "customer",
                  "mode": "project"
                }
              ]
            }
            """;
        using (var orderResponse = await QueryAsync(orderQuery, apiKey))
        {
            Assert.Equal(HttpStatusCode.OK, orderResponse.StatusCode);
            var orderBody = await ReadJsonAsync(orderResponse);
            var order = orderBody.GetProperty("items")[0];
            Assert.Equal(new string('*', "SO-MASK-1".Length), order.GetProperty("data").GetProperty("order_no").GetString());

            var related = order.GetProperty("relations").GetProperty("customer");
            Assert.Equal("138****8000", related.GetProperty("contact_phone").GetString());
            Assert.Equal("掩码客户", related.GetProperty("name").GetString());
            Assert.False(related.TryGetProperty("address", out _));
        }

        // Requesting a hidden field explicitly is rejected before execution.
        var forbiddenQuery = """
            {
              "source": { "entity_id": "customer" },
              "projection": [ { "field_id": "address" } ]
            }
            """;
        using var forbiddenResponse = await QueryAsync(forbiddenQuery, apiKey);
        await AssertErrorAsync(forbiddenResponse, 403, "QUERY_FIELD_FORBIDDEN");
    }

    [PostgresFact]
    public async Task Query_ExistsRelationship_FiltersParentsWithoutRowFanOut()
    {
        var applicationId = await GetApplicationDbIdAsync();
        const string role = "q2_reader";
        const string apiKey = "sk-q2-reader-key";
        await SavePermitPolicyAsync(applicationId, "customer", role);
        await SavePermitPolicyAsync(applicationId, "sales_order", role);
        await CreatePrincipalAsync("q2.reader", apiKey, role);

        var customerWithOrders = await CreateRecordAsync("customer", """{ "customer_code": "E1", "name": "有订单客户" }""");
        var customerWithoutOrders = await CreateRecordAsync("customer", """{ "customer_code": "E2", "name": "无订单客户" }""");

        await CreateOrderAsync(customerWithOrders, "SO-E1-A", "approved", "100.00");
        await CreateOrderAsync(customerWithOrders, "SO-E1-B", "approved", "50.00");
        await CreateOrderAsync(customerWithoutOrders, "SO-E2-A", "draft", "20.00");

        var query = """
            {
              "source": { "entity_id": "customer" },
              "relationships": [
                {
                  "relationship_id": "customer_orders",
                  "alias": "orders",
                  "mode": "exists",
                  "filter": {
                    "operator": "eq",
                    "field_id": "business_status",
                    "value": "approved"
                  }
                }
              ],
              "sort": [ { "field_id": "customer_code", "direction": "asc" } ]
            }
            """;

        using var response = await QueryAsync(query, apiKey);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await ReadJsonAsync(response);
        var items = body.GetProperty("items");
        Assert.Equal(1, items.GetArrayLength());
        Assert.Equal("E1", items[0].GetProperty("data").GetProperty("customer_code").GetString());
        Assert.False(items[0].TryGetProperty("relations", out _));
        Assert.Equal(1, body.GetProperty("total_count").GetInt64());
    }

    [PostgresFact]
    public async Task Query_CursorPagination_ReturnsNextCursorAndSupportsDefaultSort()
    {
        var applicationId = await GetApplicationDbIdAsync();
        const string role = "cursor_reader";
        const string apiKey = "sk-cursor-reader-key";
        await SavePermitPolicyAsync(applicationId, "customer", role);
        await CreatePrincipalAsync("cursor.reader", apiKey, role);

        await CreateRecordAsync("customer", """{ "customer_code": "K1", "name": "游标一" }""");
        await CreateRecordAsync("customer", """{ "customer_code": "K2", "name": "游标二" }""");
        await CreateRecordAsync("customer", """{ "customer_code": "K3", "name": "游标三" }""");

        var firstPageQuery = """
            {
              "source": { "entity_id": "customer" },
              "sort": [ { "field_id": "customer_code", "direction": "asc" } ],
              "pagination": { "mode": "cursor", "page_size": 2 }
            }
            """;
        using var firstResponse = await QueryAsync(firstPageQuery, apiKey);
        Assert.Equal(HttpStatusCode.OK, firstResponse.StatusCode);
        var firstBody = await ReadJsonAsync(firstResponse);
        Assert.Equal(2, firstBody.GetProperty("items").GetArrayLength());
        Assert.True(firstBody.GetProperty("has_more").GetBoolean());
        Assert.Equal(JsonValueKind.Null, firstBody.GetProperty("total_count").ValueKind);
        var nextCursor = firstBody.GetProperty("next_cursor").GetString();
        Assert.False(string.IsNullOrWhiteSpace(nextCursor));
        Assert.Equal("K1", firstBody.GetProperty("items")[0].GetProperty("data").GetProperty("customer_code").GetString());
        Assert.Equal("K2", firstBody.GetProperty("items")[1].GetProperty("data").GetProperty("customer_code").GetString());

        var secondPageQuery = $$"""
            {
              "source": { "entity_id": "customer" },
              "sort": [ { "field_id": "customer_code", "direction": "asc" } ],
              "pagination": { "mode": "cursor", "page_size": 2, "cursor": "{{nextCursor}}" }
            }
            """;
        using var secondResponse = await QueryAsync(secondPageQuery, apiKey);
        Assert.Equal(HttpStatusCode.OK, secondResponse.StatusCode);
        var secondBody = await ReadJsonAsync(secondResponse);
        var secondItems = secondBody.GetProperty("items");
        Assert.Equal(1, secondItems.GetArrayLength());
        Assert.Equal("K3", secondItems[0].GetProperty("data").GetProperty("customer_code").GetString());
        Assert.False(secondBody.GetProperty("has_more").GetBoolean());
        Assert.False(secondBody.TryGetProperty("next_cursor", out _));

        // Default sort (modified_at desc, id asc) also produces a usable cursor.
        var defaultFirstQuery = """
            {
              "source": { "entity_id": "customer" },
              "pagination": { "mode": "cursor", "page_size": 1 }
            }
            """;
        using var defaultFirstResponse = await QueryAsync(defaultFirstQuery, apiKey);
        Assert.Equal(HttpStatusCode.OK, defaultFirstResponse.StatusCode);
        var defaultFirstBody = await ReadJsonAsync(defaultFirstResponse);
        Assert.Equal(1, defaultFirstBody.GetProperty("items").GetArrayLength());
        Assert.True(defaultFirstBody.GetProperty("has_more").GetBoolean());
        var defaultCursor = defaultFirstBody.GetProperty("next_cursor").GetString();
        Assert.False(string.IsNullOrWhiteSpace(defaultCursor));
        var firstId = defaultFirstBody.GetProperty("items")[0].GetProperty("id").GetGuid();

        var defaultSecondQuery = $$"""
            {
              "source": { "entity_id": "customer" },
              "pagination": { "mode": "cursor", "page_size": 1, "cursor": "{{defaultCursor}}" }
            }
            """;
        using var defaultSecondResponse = await QueryAsync(defaultSecondQuery, apiKey);
        Assert.Equal(HttpStatusCode.OK, defaultSecondResponse.StatusCode);
        var defaultSecondBody = await ReadJsonAsync(defaultSecondResponse);
        Assert.Equal(1, defaultSecondBody.GetProperty("items").GetArrayLength());
        Assert.NotEqual(firstId, defaultSecondBody.GetProperty("items")[0].GetProperty("id").GetGuid());
    }

    [PostgresFact]
    public async Task Aggregate_GroupByWithCurrencyLock_ReturnsGroupedRows()
    {
        var applicationId = await GetApplicationDbIdAsync();
        const string role = "agg_reader";
        const string apiKey = "sk-agg-reader-key";
        await SavePermitPolicyAsync(applicationId, "sales_order", role, allowAggregate: true);
        await CreatePrincipalAsync("agg.reader", apiKey, role);

        var customerId = await CreateRecordAsync("customer", """{ "customer_code": "AG001", "name": "聚合客户" }""");
        await CreateOrderAsync(customerId, "SO-AGG-1", "approved", "100.00");
        await CreateOrderAsync(customerId, "SO-AGG-2", "approved", "50.50");
        await CreateOrderAsync(customerId, "SO-AGG-3", "draft", "20.00");

        var aggregateQuery = """
            {
              "source": { "entity_id": "sales_order" },
              "filter": {
                "operator": "eq",
                "field_id": "total_amount_currency",
                "value": "CNY"
              },
              "group_by": [ "business_status" ],
              "aggregates": [
                { "function": "count", "alias": "order_count" },
                { "function": "sum", "field_id": "total_amount", "alias": "total_sum" }
              ]
            }
            """;

        using var response = await AggregateAsync(aggregateQuery, apiKey);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await ReadJsonAsync(response);
        Assert.Equal(2, body.GetProperty("total_groups").GetInt32());
        var rows = body.GetProperty("rows");
        Assert.Equal(2, rows.GetArrayLength());

        JsonElement? approvedRow = null;
        foreach (var row in rows.EnumerateArray())
        {
            if (row.GetProperty("keys").GetProperty("business_status").GetString() == "approved")
            {
                approvedRow = row.Clone();
            }
        }

        Assert.NotNull(approvedRow);
        Assert.Equal(2L, approvedRow!.Value.GetProperty("values").GetProperty("order_count").GetInt64());
        Assert.Equal(150.50m, approvedRow.Value.GetProperty("values").GetProperty("total_sum").GetDecimal());
    }

    [PostgresFact]
    public async Task Aggregate_WithoutPermission_Returns403_AndMultiCurrencyIsRejected()
    {
        var applicationId = await GetApplicationDbIdAsync();
        const string deniedRole = "agg_denied";
        const string deniedKey = "sk-agg-denied-key";
        await SavePermitPolicyAsync(applicationId, "sales_order", deniedRole, allowAggregate: false);
        await CreatePrincipalAsync("agg.denied", deniedKey, deniedRole);

        var countQuery = """
            {
              "source": { "entity_id": "sales_order" },
              "group_by": [ "business_status" ],
              "aggregates": [ { "function": "count", "alias": "order_count" } ]
            }
            """;
        using (var deniedResponse = await AggregateAsync(countQuery, deniedKey))
        {
            await AssertErrorAsync(deniedResponse, 403, "AUTH_AGGREGATE_FORBIDDEN");
        }

        const string allowedRole = "agg_allowed";
        const string allowedKey = "sk-agg-allowed-key";
        await SavePermitPolicyAsync(applicationId, "sales_order", allowedRole, allowAggregate: true);
        await CreatePrincipalAsync("agg.allowed", allowedKey, allowedRole);

        var multiCurrencyQuery = """
            {
              "source": { "entity_id": "sales_order" },
              "group_by": [ "business_status" ],
              "aggregates": [ { "function": "sum", "field_id": "total_amount", "alias": "total_sum" } ]
            }
            """;
        using var multiCurrencyResponse = await AggregateAsync(multiCurrencyQuery, allowedKey);
        await AssertErrorAsync(multiCurrencyResponse, 422, "QUERY_CURRENCY_MIXING_FORBIDDEN");
    }

    [PostgresFact]
    public async Task Query_RecordScopeCurrentDepartment_OnlyReturnsAuthorizedRows_AndIgnoresClientHeaders()
    {
        var applicationId = await GetApplicationDbIdAsync();
        var departmentA = await Database.CreateDepartmentAsync("dept_a", "部门A");
        var departmentB = await Database.CreateDepartmentAsync("dept_b", "部门B");

        const string role = "dept_reader";
        const string apiKey = "sk-dept-reader-key";
        await SavePermitPolicyAsync(applicationId, "customer", role, recordScope: RecordScopeAst.CurrentDepartment());
        await CreatePrincipalAsync("dept.reader", apiKey, role, departmentId: departmentA);

        var ownRecordId = await CreateRecordAsync("customer", """{ "customer_code": "D1", "name": "本部门客户" }""");
        var otherRecordId = await CreateRecordAsync("customer", """{ "customer_code": "D2", "name": "其他部门客户" }""");
        await SetOwnerDepartmentAsync(ownRecordId, departmentA);
        await SetOwnerDepartmentAsync(otherRecordId, departmentB);

        using var response = await QueryAsync(
            """{ "source": { "entity_id": "customer" } }""",
            apiKey,
            configure: request =>
            {
                request.Headers.Add("X-User-Id", Guid.NewGuid().ToString("D"));
                request.Headers.Add("X-Department-Id", departmentB.ToString("D"));
                request.Headers.Add("X-Role", "admin");
            });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await ReadJsonAsync(response);
        var items = body.GetProperty("items");
        Assert.Equal(1, items.GetArrayLength());
        Assert.Equal(ownRecordId, items[0].GetProperty("id").GetGuid());
        Assert.Equal("D1", items[0].GetProperty("data").GetProperty("customer_code").GetString());
        Assert.Equal(1, body.GetProperty("total_count").GetInt64());
    }

    [PostgresFact]
    public async Task Query_SqlInjectionPayloads_AreRejectedOrParameterized()
    {
        var applicationId = await GetApplicationDbIdAsync();
        const string role = "injection_reader";
        const string apiKey = "sk-injection-reader-key";
        await SavePermitPolicyAsync(applicationId, "customer", role);
        await CreatePrincipalAsync("injection.reader", apiKey, role);

        await CreateRecordAsync("customer", """{ "customer_code": "S1", "name": "注入测试客户" }""");
        var recordCountBefore = await CountBusinessRecordsAsync();

        var injectionValueQuery = """
            {
              "source": { "entity_id": "customer" },
              "filter": {
                "operator": "eq",
                "field_id": "customer_code",
                "value": "S1' OR '1'='1"
              }
            }
            """;
        using (var valueResponse = await QueryAsync(injectionValueQuery, apiKey))
        {
            Assert.Equal(HttpStatusCode.OK, valueResponse.StatusCode);
            var body = await ReadJsonAsync(valueResponse);
            Assert.Equal(0, body.GetProperty("items").GetArrayLength());
            Assert.Equal(0, body.GetProperty("total_count").GetInt64());
        }

        var injectionFieldQuery = """
            {
              "source": { "entity_id": "customer" },
              "filter": {
                "operator": "eq",
                "field_id": "name; DROP TABLE business.business_record",
                "value": "x"
              }
            }
            """;
        using (var fieldResponse = await QueryAsync(injectionFieldQuery, apiKey))
        {
            await AssertErrorAsync(fieldResponse, 400, "QUERY_SCHEMA_INVALID");
        }

        var injectionSourceQuery = """
            {
              "source": { "entity_id": "customer; DROP TABLE business.business_record" }
            }
            """;
        using (var sourceResponse = await QueryAsync(injectionSourceQuery, apiKey))
        {
            await AssertErrorAsync(sourceResponse, 400, "QUERY_SCHEMA_INVALID");
        }

        Assert.Equal(recordCountBefore, await CountBusinessRecordsAsync());
        using var stillQueryable = await QueryAsync(
            """{ "source": { "entity_id": "customer" }, "filter": { "operator": "eq", "field_id": "customer_code", "value": "S1" } }""",
            apiKey);
        Assert.Equal(HttpStatusCode.OK, stillQueryable.StatusCode);
        var stillBody = await ReadJsonAsync(stillQueryable);
        Assert.Equal(1, stillBody.GetProperty("items").GetArrayLength());
    }

    [PostgresFact]
    public async Task Query_Authentication_RejectsBootstrapAdminKey_SupportsDbPrincipal_AndRejectsInvalidCredentials()
    {
        var applicationId = await GetApplicationDbIdAsync();
        await SavePermitPolicyAsync(applicationId, "customer", "admin");

        // The shared Admin API key is an ops/bootstrap credential and must never act as a
        // business principal on runtime query endpoints.
        using (var adminResponse = await QueryAsync("""{ "source": { "entity_id": "customer" } }"""))
        {
            await AssertErrorAsync(adminResponse, 403, "AUTH_BOOTSTRAP_CREDENTIAL_FORBIDDEN");
        }

        using (var wrongKeyResponse = await QueryAsync("""{ "source": { "entity_id": "customer" } }""", "sk-wrong-key"))
        {
            await AssertErrorAsync(wrongKeyResponse, 401, "AUTH_UNAUTHORIZED");
        }

        const string role = "no_policy_role";
        const string apiKey = "sk-no-policy-key";
        await CreatePrincipalAsync("no.policy", apiKey, role);
        using var deniedResponse = await QueryAsync("""{ "source": { "entity_id": "customer" } }""", apiKey);
        await AssertErrorAsync(deniedResponse, 403, "AUTH_FORBIDDEN");
    }

    [PostgresFact]
    public async Task Query_ActiveDepartmentSwitch_ChangesScopeOwnershipAndAuditContext_AndRejectsNonMember()
    {
        var applicationId = await GetApplicationDbIdAsync();
        var departmentA = await Database.CreateDepartmentAsync("dept_a", "部门A");
        var departmentB = await Database.CreateDepartmentAsync("dept_b", "部门B");
        var departmentC = await Database.CreateDepartmentAsync("dept_c", "部门C");

        const string role = "multi_dept_reader";
        const string apiKey = "sk-multi-dept-reader-key";
        await SavePermitPolicyAsync(applicationId, "customer", role, recordScope: RecordScopeAst.CurrentDepartment());
        var principalId = await CreatePrincipalAsync("multi.dept.reader", apiKey, role, departmentId: departmentA);
        await Database.UpsertMembershipAsync(principalId, departmentB, isPrimary: false);

        var recordA = await CreateRecordAsync("customer", """{ "customer_code": "MA1", "name": "部门A客户" }""");
        var recordB = await CreateRecordAsync("customer", """{ "customer_code": "MB1", "name": "部门B客户" }""");
        await SetOwnerDepartmentAsync(recordA, departmentA);
        await SetOwnerDepartmentAsync(recordB, departmentB);

        using (var defaultResponse = await QueryAsync("""{ "source": { "entity_id": "customer" } }""", apiKey))
        {
            Assert.Equal(HttpStatusCode.OK, defaultResponse.StatusCode);
            var body = await ReadJsonAsync(defaultResponse);
            Assert.Equal(new[] { recordA }, GetItemIds(body));
        }

        using (var switchedResponse = await QueryAsync(
                   """{ "source": { "entity_id": "customer" } }""",
                   apiKey,
                   request => request.Headers.Add("X-Active-Department-Id", departmentB.ToString("D"))))
        {
            Assert.Equal(HttpStatusCode.OK, switchedResponse.StatusCode);
            var body = await ReadJsonAsync(switchedResponse);
            Assert.Equal(new[] { recordB }, GetItemIds(body));
        }

        // Selecting a department the principal is not a member of is rejected with 403.
        using (var forbiddenResponse = await QueryAsync(
                   """{ "source": { "entity_id": "customer" } }""",
                   apiKey,
                   request => request.Headers.Add("X-Active-Department-Id", departmentC.ToString("D"))))
        {
            await AssertErrorAsync(forbiddenResponse, 403, "AUTH_DEPARTMENT_FORBIDDEN");
        }

        // The legacy direct-write endpoint is intentionally disabled. Seed a second
        // principal-owned row directly in this isolated PostgreSQL test database, then bind
        // its department owner. The supported write path is covered by Operation integration
        // tests; this Query test remains focused on active-department scope and audit context.
        var recordCreatedForDepartmentB = await SeedBusinessRecordAsync(
            "customer",
            """{ "customer_code": "MB2", "name": "部门B新客户" }""",
            apiKey);
        await SetOwnerDepartmentAsync(recordCreatedForDepartmentB, departmentB);

        using (var departmentAAfterSeed = await QueryAsync(
                   """{ "source": { "entity_id": "customer" } }""",
                   apiKey,
                   request => request.Headers.Add("X-Active-Department-Id", departmentA.ToString("D"))))
        {
            Assert.Equal(HttpStatusCode.OK, departmentAAfterSeed.StatusCode);
            var body = await ReadJsonAsync(departmentAAfterSeed);
            Assert.Equal(new[] { recordA }, GetItemIds(body));
        }

        using (var departmentBAfterSeed = await QueryAsync(
                   """{ "source": { "entity_id": "customer" } }""",
                   apiKey,
                   request => request.Headers.Add("X-Active-Department-Id", departmentB.ToString("D"))))
        {
            Assert.Equal(HttpStatusCode.OK, departmentBAfterSeed.StatusCode);
            var body = await ReadJsonAsync(departmentBAfterSeed);
            Assert.Equal(
                new[] { recordB, recordCreatedForDepartmentB }.OrderBy(id => id),
                GetItemIds(body).OrderBy(id => id));
        }

        // Audit trail stores the principal and the active department used for each request.
        var auditEvents = await Database.ListAuditEventsAsync("http.request");
        Assert.Contains(auditEvents, e => e.PrincipalId == principalId && e.ActiveDepartmentId == departmentA);
        Assert.Contains(auditEvents, e => e.PrincipalId == principalId && e.ActiveDepartmentId == departmentB);
    }

    [PostgresFact]
    public async Task Query_CursorPagination_TamperedOrCrossContextCursor_IsRejected()
    {
        var applicationId = await GetApplicationDbIdAsync();
        var departmentA = await Database.CreateDepartmentAsync("cursor_dept_a", "游标部门A");
        var departmentB = await Database.CreateDepartmentAsync("cursor_dept_b", "游标部门B");

        const string role = "cursor_binding_reader";
        await SavePermitPolicyAsync(applicationId, "customer", role);
        const string apiKeyOne = "sk-cursor-binding-one";
        const string apiKeyTwo = "sk-cursor-binding-two";
        var principalOne = await CreatePrincipalAsync("cursor.binding.one", apiKeyOne, role, departmentId: departmentA);
        await Database.UpsertMembershipAsync(principalOne, departmentB, isPrimary: false);
        await CreatePrincipalAsync("cursor.binding.two", apiKeyTwo, role, departmentId: departmentA);

        await CreateRecordAsync("customer", """{ "customer_code": "CB1", "name": "游标绑定一" }""");
        await CreateRecordAsync("customer", """{ "customer_code": "CB2", "name": "游标绑定二" }""");
        await CreateRecordAsync("customer", """{ "customer_code": "CB3", "name": "游标绑定三" }""");

        const string firstPageQuery = """
            {
              "source": { "entity_id": "customer" },
              "sort": [ { "field_id": "customer_code", "direction": "asc" } ],
              "pagination": { "mode": "cursor", "page_size": 2 }
            }
            """;
        string nextCursor;
        using (var firstResponse = await QueryAsync(firstPageQuery, apiKeyOne))
        {
            Assert.Equal(HttpStatusCode.OK, firstResponse.StatusCode);
            var body = await ReadJsonAsync(firstResponse);
            nextCursor = body.GetProperty("next_cursor").GetString() ?? string.Empty;
            Assert.False(string.IsNullOrWhiteSpace(nextCursor));
        }

        // 1) Tampering any byte of the signed token is rejected.
        var tampered = (nextCursor[0] == 'A' ? 'B' : 'A') + nextCursor[1..];
        using (var tamperedResponse = await QueryAsync(
                   $$"""
                   {
                     "source": { "entity_id": "customer" },
                     "sort": [ { "field_id": "customer_code", "direction": "asc" } ],
                     "pagination": { "mode": "cursor", "page_size": 2, "cursor": "{{tampered}}" }
                   }
                   """,
                   apiKeyOne))
        {
            await AssertErrorAsync(tamperedResponse, 400, "QUERY_PAGINATION_INVALID");
        }

        // 2) Replaying a cursor under a different principal is rejected.
        using (var otherPrincipalResponse = await QueryAsync(
                   $$"""
                   {
                     "source": { "entity_id": "customer" },
                     "sort": [ { "field_id": "customer_code", "direction": "asc" } ],
                     "pagination": { "mode": "cursor", "page_size": 2, "cursor": "{{nextCursor}}" }
                   }
                   """,
                   apiKeyTwo))
        {
            await AssertErrorAsync(otherPrincipalResponse, 400, "QUERY_PAGINATION_INVALID");
        }

        // 3) Replaying a cursor under a different active department is rejected.
        using (var otherDepartmentResponse = await QueryAsync(
                   $$"""
                   {
                     "source": { "entity_id": "customer" },
                     "sort": [ { "field_id": "customer_code", "direction": "asc" } ],
                     "pagination": { "mode": "cursor", "page_size": 2, "cursor": "{{nextCursor}}" }
                   }
                   """,
                   apiKeyOne,
                   request => request.Headers.Add("X-Active-Department-Id", departmentB.ToString("D"))))
        {
            await AssertErrorAsync(otherDepartmentResponse, 400, "QUERY_PAGINATION_INVALID");
        }

        // 4) Replaying a cursor under a different filter is rejected.
        using (var otherFilterResponse = await QueryAsync(
                   $$"""
                   {
                     "source": { "entity_id": "customer" },
                     "filter": { "operator": "starts_with", "field_id": "customer_code", "value": "CB" },
                     "sort": [ { "field_id": "customer_code", "direction": "asc" } ],
                     "pagination": { "mode": "cursor", "page_size": 2, "cursor": "{{nextCursor}}" }
                   }
                   """,
                   apiKeyOne))
        {
            await AssertErrorAsync(otherFilterResponse, 400, "QUERY_PAGINATION_INVALID");
        }

        // 5) The same cursor with the original query context still paginates normally.
        using (var secondPageResponse = await QueryAsync(
                   $$"""
                   {
                     "source": { "entity_id": "customer" },
                     "sort": [ { "field_id": "customer_code", "direction": "asc" } ],
                     "pagination": { "mode": "cursor", "page_size": 2, "cursor": "{{nextCursor}}" }
                   }
                   """,
                   apiKeyOne))
        {
            Assert.Equal(HttpStatusCode.OK, secondPageResponse.StatusCode);
            var body = await ReadJsonAsync(secondPageResponse);
            var items = body.GetProperty("items");
            Assert.Equal(1, items.GetArrayLength());
            Assert.Equal("CB3", items[0].GetProperty("data").GetProperty("customer_code").GetString());
        }
    }

    private static Guid[] GetItemIds(JsonElement body) =>
        body.GetProperty("items")
            .EnumerateArray()
            .Select(static item => item.GetProperty("id").GetGuid())
            .ToArray();

    private async Task CreateOrderAsync(Guid customerId, string orderNo, string status, string amount)
    {
        await CreateRecordAsync(
            "sales_order",
            $$"""
            {
              "order_no": "{{orderNo}}",
              "customer_id": "{{customerId:D}}",
              "order_date": "2026-01-15",
              "business_status": "{{status}}",
              "total_amount": { "amount": "{{amount}}", "currency": "CNY" }
            }
            """);
    }
}
