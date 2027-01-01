using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using LowCodePlatform.Authorization.Contracts;
using LowCodePlatform.BusinessData.Contracts;
using LowCodePlatform.BusinessData.IntegrationTests.Api;
using LowCodePlatform.BusinessData.IntegrationTests.Support;
using Xunit;

namespace LowCodePlatform.BusinessData.IntegrationTests.Security;

public sealed class BusinessDataSecurityTests : RuntimeApiTestBase
{
    protected override Task OnInitializedAsync() => SeedSalesDemoAsync();

    [PostgresFact]
    public async Task SqlInjectionStrings_AreStoredVerbatim_AndSchemaRemainsIntact()
    {
        var customerCode = "C-' OR '1'='1";
        var name = "x'); DROP TABLE business.business_record; --";
        var json = $$"""
            {
              "customer_code": {{JsonSerializer.Serialize(customerCode)}},
              "name": {{JsonSerializer.Serialize(name)}}
            }
            """;
        var id = await SeedBusinessRecordAsync("sales_demo", "customer", json);

        using var get = await SendAsync(
            HttpMethod.Get,
            $"{RecordPath("sales_demo", "customer")}/{id:D}");
        Assert.Equal(HttpStatusCode.OK, get.StatusCode);
        var body = await ReadJsonAsync(get);
        Assert.Equal(customerCode, body.GetProperty("data").GetProperty("customer_code").GetString());
        Assert.Equal(name, body.GetProperty("data").GetProperty("name").GetString());

        // Parameterized fixture insertion and runtime read must not alter the table structure.
        Assert.True(await CountRowsAsync("business_record") >= 1);
        using var schemaProbe = await SendAsync(
            HttpMethod.Get,
            $"{RecordPath("sales_demo", "customer")}/{id:D}");
        Assert.Equal(HttpStatusCode.OK, schemaProbe.StatusCode);
    }

    [PostgresFact]
    public async Task ForgedSystemFields_CannotMutateThroughLegacyCreateOrUpdateEndpoints()
    {
        var created = await CreateCustomerAsync("C-FORGED-1", "合法客户");
        var id = created.GetProperty("id").GetGuid();
        var path = $"{RecordPath("sales_demo", "customer")}/{id:D}";
        var before = await CountRowsAsync("business_record");

        using (var create = await SendAsync(
                   HttpMethod.Post,
                   RecordPath("sales_demo", "customer"),
                   $$"""
                   {
                     "data": {
                       "customer_code": "C-FORGED-2",
                       "name": "伪造创建者",
                       "created_by": "99999999-9999-4999-8999-999999999999",
                       "owner_user_id": "99999999-9999-4999-8999-999999999999",
                       "version": 99
                     }
                   }
                   """))
        {
            await AssertErrorAsync(create, 403, "LEGACY_WRITE_DISABLED");
        }

        using (var update = await SendAsync(
                   HttpMethod.Patch,
                   path,
                   """{ "data": { "name": "伪造修改者", "created_by": "99999999-9999-4999-8999-999999999999" } }""",
                   configure: request => request.Headers.TryAddWithoutValidation("If-Match", "\"1\"")))
        {
            await AssertErrorAsync(update, 403, "LEGACY_WRITE_DISABLED");
        }

        Assert.Equal(before, await CountRowsAsync("business_record"));
        using var get = await SendAsync(HttpMethod.Get, path);
        Assert.Equal(HttpStatusCode.OK, get.StatusCode);
        var fetched = await ReadJsonAsync(get);
        Assert.Equal("合法客户", fetched.GetProperty("data").GetProperty("name").GetString());
        Assert.Equal(DefaultOperatorId, fetched.GetProperty("system").GetProperty("created_by").GetGuid());
        Assert.Equal(1, fetched.GetProperty("version").GetInt64());
    }

    [PostgresFact]
    public async Task CrossEntityAndCrossApplicationReads_AreRejected()
    {
        var customerId = (await CreateCustomerAsync("C-CROSS-1", "跨实体客户"))
            .GetProperty("id").GetGuid();
        var productId = await SeedBusinessRecordAsync(
            "sales_demo",
            "product",
            """{ "product_code": "P-CROSS-1", "name": "跨实体商品", "unit": "件", "default_price": { "amount": "15.00", "currency": "CNY" } }""");

        var otherPackage = new[]
        {
            """
            {
              "definition_id": "sec_app",
              "definition_type": "application",
              "schema_version": "1.0.0",
              "definition_version": 1,
              "application_id": "sec_app",
              "name": "安全测试应用",
              "content": {
                "code": "sec_app",
                "display_name": "安全测试应用",
                "settings": {
                  "default_currency": "CNY",
                  "timezone": "Asia/Shanghai",
                  "default_language": "zh-CN"
                },
                "definition_references": {
                  "entities": ["sec_customer", "sec_order"],
                  "relationships": []
                }
              }
            }
            """,
            """
            {
              "definition_id": "sec_customer",
              "definition_type": "entity",
              "schema_version": "1.0.0",
              "definition_version": 1,
              "application_id": "sec_app",
              "name": "安全测试客户",
              "content": {
                "code": "SecCustomer",
                "identity": { "strategy": "uuid" },
                "fields": [
                  { "field_id": "name", "name": "名称", "type": "string", "required": true }
                ]
              }
            }
            """,
            """
            {
              "definition_id": "sec_order",
              "definition_type": "entity",
              "schema_version": "1.0.0",
              "definition_version": 1,
              "application_id": "sec_app",
              "name": "安全测试订单",
              "content": {
                "code": "SecOrder",
                "identity": { "strategy": "uuid" },
                "fields": [
                  {
                    "field_id": "customer_ref",
                    "name": "客户引用",
                    "type": "reference",
                    "required": true,
                    "type_config": { "target_entity_id": "sec_customer" }
                  },
                  { "field_id": "title", "name": "标题", "type": "string", "required": true }
                ]
              }
            }
            """
        };
        await ImportPackageAsync(otherPackage);
        await PublishDefinitionAsync("sec_app", "entity", "sec_customer");
        await PublishDefinitionAsync("sec_app", "entity", "sec_order");
        await SeedRuntimeReadAuthorizationAsync("sec_app", ["sec_customer", "sec_order"]);

        var secCustomerId = await SeedBusinessRecordAsync(
            "sec_app",
            "sec_customer",
            """{ "name": "另一应用客户" }""");

        using (var crossEntity = await SendAsync(
                   HttpMethod.Get,
                   $"{RecordPath("sales_demo", "product")}/{customerId:D}"))
        {
            await AssertErrorAsync(crossEntity, 404, BusinessDataErrorCodes.RecordNotFound);
        }

        using (var crossEntityOrder = await SendAsync(
                   HttpMethod.Get,
                   $"{RecordPath("sales_demo", "sales_order")}/{customerId:D}"))
        {
            await AssertErrorAsync(crossEntityOrder, 404, BusinessDataErrorCodes.RecordNotFound);
        }

        using (var crossApplication = await SendAsync(
                   HttpMethod.Get,
                   $"{RecordPath("sec_app", "sec_customer")}/{customerId:D}"))
        {
            await AssertErrorAsync(crossApplication, 404, BusinessDataErrorCodes.RecordNotFound);
        }

        using (var reverseCrossApplication = await SendAsync(
                   HttpMethod.Get,
                   $"{RecordPath("sales_demo", "customer")}/{secCustomerId:D}"))
        {
            await AssertErrorAsync(reverseCrossApplication, 404, BusinessDataErrorCodes.RecordNotFound);
        }

        using (var entityFromOtherApplication = await SendAsync(
                   HttpMethod.Get,
                   $"{RecordPath("sec_app", "customer")}/{customerId:D}"))
        {
            await AssertErrorAsync(entityFromOtherApplication, 404, BusinessDataErrorCodes.EntityDefinitionNotFound);
        }

        using (var unknownApplication = await SendAsync(
                   HttpMethod.Get,
                   $"{RecordPath("no_such_app", "customer")}/{customerId:D}"))
        {
            await AssertErrorAsync(unknownApplication, 404, BusinessDataErrorCodes.ApplicationNotFound);
        }

        // Cross-entity/cross-application reference creation is not available through legacy
        // BusinessData routes. Operation is the sole write boundary; this path is fixed-deny.
        var before = await CountRowsAsync("business_record");
        using (var crossEntityWrite = await SendAsync(
                   HttpMethod.Post,
                   RecordPath("sales_demo", "sales_order"),
                   $$""" { "data": { "customer_id": "{{productId:D}}" } } """))
        {
            await AssertErrorAsync(crossEntityWrite, 403, "LEGACY_WRITE_DISABLED");
        }

        using (var crossApplicationWrite = await SendAsync(
                   HttpMethod.Post,
                   RecordPath("sec_app", "sec_order"),
                   $$""" { "data": { "customer_ref": "{{customerId:D}}", "title": "跨应用引用" } } """))
        {
            await AssertErrorAsync(crossApplicationWrite, 403, "LEGACY_WRITE_DISABLED");
        }

        Assert.Equal(before, await CountRowsAsync("business_record"));
    }

    [PostgresFact]
    public async Task UnknownFields_AndJsonPathInjectionKeys_CannotMutateThroughLegacyWriteEndpoint()
    {
        var before = await CountRowsAsync("business_record");
        var payloads = new[]
        {
            """{ "data": { "customer_code": "C-UNKNOWN-1", "name": "unknown", "is_platform_admin": true } }""",
            """{ "data": { "customer_code": "C-UNKNOWN-2", "name": "unknown", "$where": "1==1" } }""",
            """{ "data": { "customer_code": "C-UNKNOWN-3", "name": "unknown", "__proto__": { "is_admin": true } } }"""
        };
        foreach (var payload in payloads)
        {
            using var response = await SendAsync(HttpMethod.Post, RecordPath("sales_demo", "customer"), payload);
            await AssertErrorAsync(response, 403, "LEGACY_WRITE_DISABLED");
        }

        Assert.Equal(before, await CountRowsAsync("business_record"));
    }

    [PostgresFact]
    public async Task SoftDeletedRecord_CannotBeRead_AndLegacyWritesRemainDisabled()
    {
        var id = await SeedBusinessRecordAsync(
            "sales_demo",
            "customer",
            """{ "customer_code": "C-DELETED-1", "name": "即将删除的客户" }""");
        await ExecuteSqlAsync(
            $$"""
            UPDATE business.business_record
            SET deleted_at = now(), deleted_by = '{{DefaultOperatorId:D}}'
            WHERE id = '{{id:D}}';
            """);

        using (var read = await SendAsync(
                   HttpMethod.Get,
                   $"{RecordPath("sales_demo", "customer")}/{id:D}"))
        {
            await AssertErrorAsync(read, 404, BusinessDataErrorCodes.RecordNotFound);
        }

        using var write = await SendAsync(
            HttpMethod.Post,
            RecordPath("sales_demo", "sales_order"),
            """{ "data": { "order_no": "SO-DELETED-REF" } }""");
        await AssertErrorAsync(write, 403, "LEGACY_WRITE_DISABLED");
    }

    [PostgresFact]
    public async Task OversizedLegacyWriteBodies_CannotMutateBusinessRecords()
    {
        var before = await CountRowsAsync("business_record");
        var payload = "{\"data\":{\"customer_code\":\"C-LARGE\",\"name\":\""
            + new string('x', 1_048_576)
            + "\"}}";
        using var response = await SendAsync(
            HttpMethod.Post,
            RecordPath("sales_demo", "customer"),
            payload);
        Assert.Equal(403, (int)response.StatusCode);
        var body = await ReadJsonAsync(response);
        Assert.Equal("LEGACY_WRITE_DISABLED", body.GetProperty("code").GetString());
        Assert.Equal(before, await CountRowsAsync("business_record"));
    }

    [Fact]
    public async Task RuntimeEndpoints_WithoutOrWithInvalidApiKey_Return401()
    {
        using (var noKeyResponse = await SendAsync(
                   HttpMethod.Get,
                   "/api/v1/runtime/applications/sales_demo/entities/customer/records",
                   authenticated: false))
        {
            var body = await AssertErrorAsync(noKeyResponse, 401, AuthorizationErrorCodes.Unauthorized);
            Assert.False(body.TryGetProperty("stackTrace", out _));
        }

        using var invalidKeyResponse = await SendAsync(
            HttpMethod.Get,
            "/api/v1/runtime/applications/sales_demo/entities/customer/records",
            configure: request => request.Headers.Authorization =
                new AuthenticationHeaderValue("Bearer", "not-a-valid-runtime-key"));
        var invalidBody = await AssertErrorAsync(
            invalidKeyResponse, 401, AuthorizationErrorCodes.Unauthorized);
        Assert.False(invalidBody.TryGetProperty("stackTrace", out _));
    }
}
