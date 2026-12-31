using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using LowCodePlatform.BusinessData.Contracts;
using LowCodePlatform.BusinessData.IntegrationTests.Api;
using LowCodePlatform.BusinessData.IntegrationTests.Support;
using Xunit;

namespace LowCodePlatform.BusinessData.IntegrationTests.Security;

/// <summary>
/// DOC-020 Section 17.4 security regression coverage for the generic business data runtime.
/// </summary>
public sealed class BusinessDataSecurityTests : RuntimeApiTestBase
{
    protected override Task OnInitializedAsync() => SeedSalesDemoAsync();

    [PostgresFact]
    public async Task SqlInjectionStrings_AreStoredVerbatim_AndSchemaRemainsIntact()
    {
        const string injectionName = "'; DROP TABLE business.business_record; --";
        const string injectionAddress = "x' OR '1'='1";
        const string injectionCode = "C'; DELETE FROM business.business_record; --";

        var createResponse = await SendAsync(
            HttpMethod.Post,
            RecordPath("sales_demo", "customer"),
            """
            {
              "data": {
                "customer_code": "C-SEC-001",
                "name": "'; DROP TABLE business.business_record; --",
                "address": "x' OR '1'='1"
              }
            }
            """);
        Assert.Equal(201, (int)createResponse.StatusCode);
        var created = await ReadJsonAsync(createResponse);
        var createdId = created.GetProperty("id").GetGuid();

        var getResponse = await SendAsync(
            HttpMethod.Get,
            $"{RecordPath("sales_demo", "customer")}/{createdId:D}");
        Assert.Equal(200, (int)getResponse.StatusCode);
        var fetched = await ReadJsonAsync(getResponse);
        Assert.Equal(injectionName, fetched.GetProperty("data").GetProperty("name").GetString());
        Assert.Equal(injectionAddress, fetched.GetProperty("data").GetProperty("address").GetString());

        var codeInjectionResponse = await SendAsync(
            HttpMethod.Post,
            RecordPath("sales_demo", "customer"),
            $$"""
            {
              "data": {
                "customer_code": "{{injectionCode}}",
                "name": "编码注入测试"
              }
            }
            """);
        Assert.Equal(201, (int)codeInjectionResponse.StatusCode);
        var codeInjectionRecord = await ReadJsonAsync(codeInjectionResponse);
        var codeInjectionId = codeInjectionRecord.GetProperty("id").GetGuid();
        Assert.Equal(
            injectionCode,
            codeInjectionRecord.GetProperty("data").GetProperty("customer_code").GetString());

        var getCodeInjectionResponse = await SendAsync(
            HttpMethod.Get,
            $"{RecordPath("sales_demo", "customer")}/{codeInjectionId:D}");
        Assert.Equal(200, (int)getCodeInjectionResponse.StatusCode);
        var fetchedCodeInjection = await ReadJsonAsync(getCodeInjectionResponse);
        Assert.Equal(
            injectionCode,
            fetchedCodeInjection.GetProperty("data").GetProperty("customer_code").GetString());

        Assert.Equal(2, await CountRowsAsync("business_record"));

        var pathInjectionResponse = await SendAsync(
            HttpMethod.Get,
            $"/api/v1/runtime/applications/sales_demo/entities/{Uri.EscapeDataString("customer'; DROP TABLE business.business_record; --")}/records/{createdId:D}");
        await AssertErrorAsync(pathInjectionResponse, 404, BusinessDataErrorCodes.EntityDefinitionNotFound);

        Assert.Equal(2, await CountRowsAsync("business_record"));
        var healthyCreate = await CreateCustomerAsync("C-SEC-002", "表结构完好性验证");
        Assert.Equal("customer", healthyCreate.GetProperty("entity_code").GetString());
        Assert.Equal(3, await CountRowsAsync("business_record"));
    }

    [PostgresFact]
    public async Task ForgedSystemFields_AreRejected_OnCreateAndUpdate()
    {
        var forgedFields = new (string Field, string JsonValue)[]
        {
            ("created_by", "\"99999999-9999-4999-8999-999999999999\""),
            ("modified_by", "\"99999999-9999-4999-8999-999999999999\""),
            ("version", "99"),
            ("deleted_at", "\"2026-12-27T00:00:00Z\"")
        };

        foreach (var (field, jsonValue) in forgedFields)
        {
            var body = $$"""
            {
              "data": {
                "customer_code": "C-FORGE-{{field}}",
                "name": "伪造系统字段",
                "{{field}}": {{jsonValue}}
              }
            }
            """;
            var response = await SendAsync(HttpMethod.Post, RecordPath("sales_demo", "customer"), body);
            var error = await AssertErrorAsync(response, 422, BusinessDataErrorCodes.SystemFieldWriteForbidden);
            var diagnostics = error.GetProperty("diagnostics");
            Assert.True(diagnostics.GetArrayLength() > 0);
            Assert.Equal(
                BusinessDataErrorCodes.SystemFieldWriteForbidden,
                diagnostics[0].GetProperty("code").GetString());
            Assert.Equal($"data.{field}", diagnostics[0].GetProperty("path").GetString());
        }

        Assert.Equal(0, await CountRowsAsync("business_record"));

        var created = await CreateCustomerAsync("C-FORGE-OK", "合法客户");
        var customerId = created.GetProperty("id").GetGuid();
        var customerPath = $"{RecordPath("sales_demo", "customer")}/{customerId:D}";

        var patchResponse = await SendAsync(
            HttpMethod.Patch,
            customerPath,
            """
            {
              "data": {
                "name": "篡改尝试",
                "modified_by": "99999999-9999-4999-8999-999999999999"
              }
            }
            """,
            configure: request => request.Headers.TryAddWithoutValidation("If-Match", "\"1\""));
        var patchError = await AssertErrorAsync(patchResponse, 422, BusinessDataErrorCodes.SystemFieldWriteForbidden);
        Assert.Equal(
            "data.modified_by",
            patchError.GetProperty("diagnostics")[0].GetProperty("path").GetString());

        var getResponse = await SendAsync(HttpMethod.Get, customerPath);
        Assert.Equal(200, (int)getResponse.StatusCode);
        var fetched = await ReadJsonAsync(getResponse);
        Assert.Equal(1, fetched.GetProperty("version").GetInt64());
        Assert.Equal("合法客户", fetched.GetProperty("data").GetProperty("name").GetString());
        Assert.Equal(DefaultOperatorId, fetched.GetProperty("system").GetProperty("modified_by").GetGuid());
    }

    [PostgresFact]
    public async Task CrossEntityAndCrossApplication_ReadsAndReferences_AreRejected()
    {
        var customer = await CreateCustomerAsync("C-CROSS-1", "跨实体客户");
        var customerId = customer.GetProperty("id").GetGuid();
        var product = await CreateProductAsync("P-CROSS-1", "跨实体商品", "件", "15.00");
        var productId = product.GetProperty("id").GetGuid();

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

        var crossEntityRead = await SendAsync(
            HttpMethod.Get,
            $"{RecordPath("sales_demo", "product")}/{customerId:D}");
        await AssertErrorAsync(crossEntityRead, 404, BusinessDataErrorCodes.RecordNotFound);

        var crossEntityOrderRead = await SendAsync(
            HttpMethod.Get,
            $"{RecordPath("sales_demo", "sales_order")}/{customerId:D}");
        await AssertErrorAsync(crossEntityOrderRead, 404, BusinessDataErrorCodes.RecordNotFound);

        var crossEntityReference = await SendAsync(
            HttpMethod.Post,
            RecordPath("sales_demo", "sales_order"),
            $$"""
            {
              "data": {
                "order_no": "SO-CROSS-1",
                "customer_id": "{{productId:D}}",
                "order_date": "2026-12-27",
                "business_status": "draft",
                "total_amount": { "amount": "15.00", "currency": "CNY" }
              }
            }
            """);
        var crossEntityReferenceError = await AssertErrorAsync(
            crossEntityReference,
            422,
            BusinessDataErrorCodes.ReferenceTargetNotFound);
        Assert.Equal(
            "data.customer_id",
            crossEntityReferenceError.GetProperty("diagnostics")[0].GetProperty("path").GetString());

        var crossEntityItemReference = await SendAsync(
            HttpMethod.Post,
            RecordPath("sales_demo", "sales_order_item"),
            $$"""
            {
              "data": {
                "sales_order_id": "{{customerId:D}}",
                "product_id": "{{productId:D}}",
                "quantity": { "value": "1", "unit": "件" },
                "unit_price": { "amount": "15.00", "currency": "CNY" },
                "discount": "1.0000",
                "item_amount": { "amount": "15.00", "currency": "CNY" }
              }
            }
            """);
        var crossEntityItemError = await AssertErrorAsync(
            crossEntityItemReference,
            422,
            BusinessDataErrorCodes.ReferenceTargetNotFound);
        Assert.Equal(
            "data.sales_order_id",
            crossEntityItemError.GetProperty("diagnostics")[0].GetProperty("path").GetString());

        var secCustomerResponse = await SendAsync(
            HttpMethod.Post,
            RecordPath("sec_app", "sec_customer"),
            """{ "data": { "name": "另一应用客户" } }""");
        Assert.Equal(201, (int)secCustomerResponse.StatusCode);
        var secCustomer = await ReadJsonAsync(secCustomerResponse);
        var secCustomerId = secCustomer.GetProperty("id").GetGuid();

        var crossApplicationRead = await SendAsync(
            HttpMethod.Get,
            $"{RecordPath("sec_app", "sec_customer")}/{customerId:D}");
        await AssertErrorAsync(crossApplicationRead, 404, BusinessDataErrorCodes.RecordNotFound);

        var crossApplicationReverseRead = await SendAsync(
            HttpMethod.Get,
            $"{RecordPath("sales_demo", "customer")}/{secCustomerId:D}");
        await AssertErrorAsync(crossApplicationReverseRead, 404, BusinessDataErrorCodes.RecordNotFound);

        var entityFromOtherApplication = await SendAsync(
            HttpMethod.Get,
            $"{RecordPath("sec_app", "customer")}/{customerId:D}");
        await AssertErrorAsync(entityFromOtherApplication, 404, BusinessDataErrorCodes.EntityDefinitionNotFound);

        var unknownApplication = await SendAsync(
            HttpMethod.Get,
            $"{RecordPath("no_such_app", "customer")}/{customerId:D}");
        await AssertErrorAsync(unknownApplication, 404, BusinessDataErrorCodes.ApplicationNotFound);

        var crossApplicationReference = await SendAsync(
            HttpMethod.Post,
            RecordPath("sec_app", "sec_order"),
            $$"""
            {
              "data": {
                "customer_ref": "{{customerId:D}}",
                "title": "跨应用引用"
              }
            }
            """);
        var crossApplicationReferenceError = await AssertErrorAsync(
            crossApplicationReference,
            422,
            BusinessDataErrorCodes.ReferenceTargetNotFound);
        Assert.Equal(
            "data.customer_ref",
            crossApplicationReferenceError.GetProperty("diagnostics")[0].GetProperty("path").GetString());

        var validOtherOrder = await SendAsync(
            HttpMethod.Post,
            RecordPath("sec_app", "sec_order"),
            $$"""
            {
              "data": {
                "customer_ref": "{{secCustomerId:D}}",
                "title": "同应用合法引用"
              }
            }
            """);
        Assert.Equal(201, (int)validOtherOrder.StatusCode);
    }

    [PostgresFact]
    public async Task UnknownFields_AndJsonPathInjectionKeys_AreRejected()
    {
        var unknownFieldResponse = await SendAsync(
            HttpMethod.Post,
            RecordPath("sales_demo", "customer"),
            """
            {
              "data": {
                "customer_code": "C-UNKNOWN-1",
                "name": "未知字段",
                "unknown_field": "x"
              }
            }
            """);
        var unknownFieldError = await AssertErrorAsync(unknownFieldResponse, 422, BusinessDataErrorCodes.UnknownField);
        Assert.Equal(
            "data.unknown_field",
            unknownFieldError.GetProperty("diagnostics")[0].GetProperty("path").GetString());

        var injectionKeyResponse = await SendAsync(
            HttpMethod.Post,
            RecordPath("sales_demo", "customer"),
            """
            {
              "data": {
                "customer_code": "C-UNKNOWN-2",
                "name": "注入字段名",
                "name'; DROP TABLE business.business_record;--": "x"
              }
            }
            """);
        var injectionKeyError = await AssertErrorAsync(
            injectionKeyResponse,
            422,
            BusinessDataErrorCodes.UnknownField);
        Assert.Equal(
            "data.name'; DROP TABLE business.business_record;--",
            injectionKeyError.GetProperty("diagnostics")[0].GetProperty("path").GetString());

        var jsonPathKeyResponse = await SendAsync(
            HttpMethod.Post,
            RecordPath("sales_demo", "customer"),
            """
            {
              "data": {
                "customer_code": "C-UNKNOWN-3",
                "name": "路径注入",
                "$.data.name": "x",
                "address.city": "y"
              }
            }
            """);
        var jsonPathKeyError = await AssertErrorAsync(
            jsonPathKeyResponse,
            422,
            BusinessDataErrorCodes.UnknownField);
        var jsonPathDiagnostics = jsonPathKeyError.GetProperty("diagnostics");
        Assert.Equal(2, jsonPathDiagnostics.GetArrayLength());
        var paths = jsonPathDiagnostics.EnumerateArray()
            .Select(item => item.GetProperty("path").GetString())
            .ToList();
        Assert.Contains("data.$.data.name", paths);
        Assert.Contains("data.address.city", paths);

        Assert.Equal(0, await CountRowsAsync("business_record"));
    }

    [PostgresFact]
    public async Task SoftDeletedRecord_CannotBeReadOrReferenced()
    {
        var customer = await CreateCustomerAsync("C-SOFTDEL-1", "待删订单客户");
        var customerId = customer.GetProperty("id").GetGuid();
        var product = await CreateProductAsync("P-SOFTDEL-1", "软删除商品", "件", "25.00");
        var productId = product.GetProperty("id").GetGuid();

        var orderResponse = await SendAsync(
            HttpMethod.Post,
            RecordPath("sales_demo", "sales_order"),
            $$"""
            {
              "data": {
                "order_no": "SO-SOFTDEL-1",
                "customer_id": "{{customerId:D}}",
                "order_date": "2026-12-27",
                "business_status": "draft",
                "total_amount": { "amount": "25.00", "currency": "CNY" }
              }
            }
            """);
        Assert.Equal(201, (int)orderResponse.StatusCode);
        var orderId = (await ReadJsonAsync(orderResponse)).GetProperty("id").GetGuid();
        var orderPath = $"{RecordPath("sales_demo", "sales_order")}/{orderId:D}";

        var deleteOrderResponse = await SendAsync(
            HttpMethod.Delete,
            orderPath,
            configure: request => request.Headers.TryAddWithoutValidation("If-Match", "\"1\""));
        Assert.Equal(204, (int)deleteOrderResponse.StatusCode);

        var getDeletedOrder = await SendAsync(HttpMethod.Get, orderPath);
        await AssertErrorAsync(getDeletedOrder, 404, BusinessDataErrorCodes.RecordNotFound);

        var patchDeletedOrder = await SendAsync(
            HttpMethod.Patch,
            orderPath,
            """{ "data": { "business_status": "submitted" } }""",
            configure: request => request.Headers.TryAddWithoutValidation("If-Match", "\"1\""));
        await AssertErrorAsync(patchDeletedOrder, 404, BusinessDataErrorCodes.RecordNotFound);

        var referenceDeletedOrder = await SendAsync(
            HttpMethod.Post,
            RecordPath("sales_demo", "sales_order_item"),
            $$"""
            {
              "data": {
                "sales_order_id": "{{orderId:D}}",
                "product_id": "{{productId:D}}",
                "quantity": { "value": "1", "unit": "件" },
                "unit_price": { "amount": "25.00", "currency": "CNY" },
                "discount": "1.0000",
                "item_amount": { "amount": "25.00", "currency": "CNY" }
              }
            }
            """);
        var referenceDeletedOrderError = await AssertErrorAsync(
            referenceDeletedOrder,
            422,
            BusinessDataErrorCodes.ReferenceTargetNotFound);
        Assert.Equal(
            "data.sales_order_id",
            referenceDeletedOrderError.GetProperty("diagnostics")[0].GetProperty("path").GetString());

        var unreferencedCustomer = await CreateCustomerAsync("C-SOFTDEL-2", "待删未引用客户");
        var unreferencedCustomerId = unreferencedCustomer.GetProperty("id").GetGuid();
        var deleteCustomerResponse = await SendAsync(
            HttpMethod.Delete,
            $"{RecordPath("sales_demo", "customer")}/{unreferencedCustomerId:D}",
            configure: request => request.Headers.TryAddWithoutValidation("If-Match", "\"1\""));
        Assert.Equal(204, (int)deleteCustomerResponse.StatusCode);

        var getDeletedCustomer = await SendAsync(
            HttpMethod.Get,
            $"{RecordPath("sales_demo", "customer")}/{unreferencedCustomerId:D}");
        await AssertErrorAsync(getDeletedCustomer, 404, BusinessDataErrorCodes.RecordNotFound);

        var referenceDeletedCustomer = await SendAsync(
            HttpMethod.Post,
            RecordPath("sales_demo", "sales_order"),
            $$"""
            {
              "data": {
                "order_no": "SO-SOFTDEL-2",
                "customer_id": "{{unreferencedCustomerId:D}}",
                "order_date": "2026-12-27",
                "business_status": "draft",
                "total_amount": { "amount": "25.00", "currency": "CNY" }
              }
            }
            """);
        var referenceDeletedCustomerError = await AssertErrorAsync(
            referenceDeletedCustomer,
            422,
            BusinessDataErrorCodes.ReferenceTargetNotFound);
        Assert.Equal(
            "data.customer_id",
            referenceDeletedCustomerError.GetProperty("diagnostics")[0].GetProperty("path").GetString());
    }

    [PostgresFact]
    public async Task OversizedRequestBodies_OverOneMiB_Return413RequestSizeExceeded()
    {
        var padding = new string('a', BusinessDataContractConstants.MaxRequestBytes + 1024);
        var oversizedCreateBody =
            $$"""{ "data": { "customer_code": "C-BIG-1", "name": "超大请求", "address": "{{padding}}" } }""";

        var createResponse = await SendAsync(
            HttpMethod.Post,
            RecordPath("sales_demo", "customer"),
            oversizedCreateBody);
        var createError = await AssertErrorAsync(
            createResponse,
            413,
            BusinessDataErrorCodes.RequestSizeExceeded);
        Assert.Equal(JsonValueKind.Array, createError.GetProperty("diagnostics").ValueKind);

        var created = await CreateCustomerAsync("C-BIG-2", "正常大小客户");
        var customerId = created.GetProperty("id").GetGuid();
        var oversizedUpdateBody = $$"""{ "data": { "address": "{{padding}}" } }""";
        var updateResponse = await SendAsync(
            HttpMethod.Patch,
            $"{RecordPath("sales_demo", "customer")}/{customerId:D}",
            oversizedUpdateBody,
            configure: request => request.Headers.TryAddWithoutValidation("If-Match", "\"1\""));
        await AssertErrorAsync(updateResponse, 413, BusinessDataErrorCodes.RequestSizeExceeded);
    }

    [PostgresFact]
    public async Task RuntimeEndpoints_WithoutOrWithInvalidApiKey_Return401()
    {
        var recordId = Guid.NewGuid();
        var requests = new[]
        {
            new HttpRequestMessage(
                HttpMethod.Post,
                "/api/v1/runtime/applications/sales_demo/entities/customer/records")
            {
                Content = new StringContent(
                    """{ "data": { "customer_code": "C-AUTH-1", "name": "未认证" } }""",
                    Encoding.UTF8,
                    "application/json")
            },
            new HttpRequestMessage(
                HttpMethod.Get,
                $"/api/v1/runtime/applications/sales_demo/entities/customer/records/{recordId:D}"),
            new HttpRequestMessage(
                HttpMethod.Patch,
                $"/api/v1/runtime/applications/sales_demo/entities/customer/records/{recordId:D}")
            {
                Content = new StringContent(
                    """{ "data": { "name": "未认证" } }""",
                    Encoding.UTF8,
                    "application/json")
            },
            new HttpRequestMessage(
                HttpMethod.Delete,
                $"/api/v1/runtime/applications/sales_demo/entities/customer/records/{recordId:D}"),
            new HttpRequestMessage(
                HttpMethod.Post,
                "/api/v1/runtime/applications/sales_demo/relationships/customer_orders/links")
            {
                Content = new StringContent(
                    $$"""{ "source_record_id": "{{Guid.NewGuid():D}}", "target_record_id": "{{Guid.NewGuid():D}}" }""",
                    Encoding.UTF8,
                    "application/json")
            },
            new HttpRequestMessage(
                HttpMethod.Get,
                $"/api/v1/runtime/applications/sales_demo/relationships/customer_orders/links?source_record_id={Guid.NewGuid():D}"),
            new HttpRequestMessage(
                HttpMethod.Delete,
                $"/api/v1/runtime/applications/sales_demo/relationships/customer_orders/links?source_record_id={Guid.NewGuid():D}&target_record_id={Guid.NewGuid():D}")
        };

        foreach (var request in requests)
        {
            if (request.Method == HttpMethod.Patch || request.Method == HttpMethod.Delete)
            {
                request.Headers.TryAddWithoutValidation("If-Match", "\"1\"");
            }

            using var response = await Client.SendAsync(request);
            await AssertErrorAsync(response, 401, BusinessDataErrorCodes.Unauthorized);
        }

        using var wrongKeyRequest = new HttpRequestMessage(
            HttpMethod.Get,
            $"/api/v1/runtime/applications/sales_demo/entities/customer/records/{recordId:D}");
        wrongKeyRequest.Headers.Authorization = new AuthenticationHeaderValue("Bearer", "invalid-api-key");
        using var wrongKeyResponse = await Client.SendAsync(wrongKeyRequest);
        await AssertErrorAsync(wrongKeyResponse, 401, BusinessDataErrorCodes.Unauthorized);
    }

    private async Task<JsonElement> CreateProductAsync(string productCode, string name, string unit, string priceAmount)
    {
        var response = await SendAsync(
            HttpMethod.Post,
            RecordPath("sales_demo", "product"),
            $$"""
            {
              "data": {
                "product_code": "{{productCode}}",
                "name": "{{name}}",
                "unit": "{{unit}}",
                "default_price": { "amount": "{{priceAmount}}", "currency": "CNY" }
              }
            }
            """);
        Assert.Equal(201, (int)response.StatusCode);
        return await ReadJsonAsync(response);
    }
}
