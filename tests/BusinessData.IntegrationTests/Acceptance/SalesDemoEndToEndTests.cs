using System.Net.Http.Headers;
using System.Text.Json;
using LowCodePlatform.BusinessData.Contracts;
using LowCodePlatform.BusinessData.IntegrationTests.Api;
using LowCodePlatform.BusinessData.IntegrationTests.Support;
using Xunit;

namespace LowCodePlatform.BusinessData.IntegrationTests.Acceptance;

/// <summary>
/// A2-15: Sales Demo end-to-end acceptance driven exclusively through the generic
/// management package/publish APIs and runtime record/relation APIs.
/// </summary>
public sealed class SalesDemoEndToEndTests : RuntimeApiTestBase
{
    protected override Task OnInitializedAsync() => SeedSalesDemoAsync();

    [PostgresFact]
    public async Task SalesOrderAggregate_CreateReadUpdate_PreservesPrecisionAndSystemMetadata()
    {
        var customerResponse = await SendAsync(
            HttpMethod.Post,
            RecordPath("sales_demo", "customer"),
            """
            {
              "data": {
                "customer_code": "C-1001",
                "name": "华东客户",
                "contact_phone": "+86 138-0000-0000",
                "address": "上海市浦东新区世纪大道 100 号"
              }
            }
            """);
        Assert.Equal(201, (int)customerResponse.StatusCode);
        var customer = await ReadJsonAsync(customerResponse);
        var customerId = customer.GetProperty("id").GetGuid();
        Assert.Equal("+86 138-0000-0000", customer.GetProperty("data").GetProperty("contact_phone").GetString());

        var product1 = await CreateProductAsync("P-1001", "工业传感器", "件", "199.99");
        var product2 = await CreateProductAsync("P-1002", "精密轴承", "件", "88.50");
        var product1Id = product1.GetProperty("id").GetGuid();
        var product2Id = product2.GetProperty("id").GetGuid();

        var orderPayload = $$"""
        {
          "data": {
            "order_no": "SO-2026-0001",
            "customer_id": "{{customerId:D}}",
            "order_date": "2026-12-27",
            "business_status": "draft",
            "total_amount": { "amount": "1234567890123456.88", "currency": "CNY" }
          },
          "children": {
            "order_items": [
              {
                "product_id": "{{product1Id:D}}",
                "quantity": { "value": "1.2500", "unit": "件" },
                "unit_price": { "amount": "0.10", "currency": "CNY" },
                "discount": "0.8750",
                "item_amount": { "amount": "0.13", "currency": "CNY" }
              },
              {
                "product_id": "{{product2Id:D}}",
                "quantity": { "value": "2", "unit": "件" },
                "unit_price": { "amount": 1234567890123456.78, "currency": "CNY" },
                "discount": "1.0000",
                "item_amount": { "amount": "1234567890123456.78", "currency": "CNY" }
              }
            ]
          }
        }
        """;

        var createResponse = await SendAsync(
            HttpMethod.Post,
            RecordPath("sales_demo", "sales_order"),
            orderPayload);
        Assert.Equal(201, (int)createResponse.StatusCode);
        Assert.Equal("\"1\"", createResponse.Headers.ETag?.Tag);

        var created = await ReadJsonAsync(createResponse);
        var orderId = created.GetProperty("id").GetGuid();
        Assert.Equal("sales_order", created.GetProperty("entity_code").GetString());
        Assert.Equal(1, created.GetProperty("version").GetInt64());
        Assert.Equal(
            $"/api/v1/runtime/applications/sales_demo/entities/sales_order/records/{orderId:D}",
            createResponse.Headers.Location?.ToString());

        var createdData = created.GetProperty("data");
        Assert.Equal("SO-2026-0001", createdData.GetProperty("order_no").GetString());
        Assert.Equal(customerId, Guid.Parse(createdData.GetProperty("customer_id").GetString()!));
        Assert.Equal("2026-12-27", createdData.GetProperty("order_date").GetString());
        Assert.Equal("draft", createdData.GetProperty("business_status").GetString());
        AssertMoney(createdData.GetProperty("total_amount"), "1234567890123456.88", "CNY");

        var createdSystem = created.GetProperty("system");
        Assert.Equal(DefaultOperatorId, createdSystem.GetProperty("created_by").GetGuid());
        Assert.Equal(DefaultOperatorId, createdSystem.GetProperty("modified_by").GetGuid());
        Assert.Equal(DefaultOperatorId, createdSystem.GetProperty("owner_user_id").GetGuid());
        Assert.Equal(1, createdSystem.GetProperty("definition_version").GetInt32());
        Assert.Equal(1, createdSystem.GetProperty("mapping_version").GetInt32());
        Assert.True(createdSystem.GetProperty("created_at").GetDateTimeOffset() > DateTimeOffset.UnixEpoch);

        var children = created.GetProperty("children").GetProperty("order_items");
        Assert.Equal(2, children.GetArrayLength());
        var item1 = children[0];
        var item2 = children[1];
        var item1Id = item1.GetProperty("id").GetGuid();
        var item2Id = item2.GetProperty("id").GetGuid();

        foreach (var child in new[] { item1, item2 })
        {
            Assert.Equal("sales_order_item", child.GetProperty("entity_code").GetString());
            Assert.Equal(1, child.GetProperty("version").GetInt64());
            Assert.Equal(orderId, Guid.Parse(child.GetProperty("data").GetProperty("sales_order_id").GetString()!));
            Assert.Equal(DefaultOperatorId, child.GetProperty("system").GetProperty("created_by").GetGuid());
            Assert.Equal(1, child.GetProperty("system").GetProperty("definition_version").GetInt32());
            Assert.Equal(1, child.GetProperty("system").GetProperty("mapping_version").GetInt32());
        }

        var item1Data = item1.GetProperty("data");
        Assert.Equal(product1Id, Guid.Parse(item1Data.GetProperty("product_id").GetString()!));
        AssertQuantity(item1Data.GetProperty("quantity"), "1.2500", "件");
        AssertMoney(item1Data.GetProperty("unit_price"), "0.10", "CNY");
        Assert.Equal("0.8750", item1Data.GetProperty("discount").GetString());
        AssertMoney(item1Data.GetProperty("item_amount"), "0.13", "CNY");

        var item2Data = item2.GetProperty("data");
        Assert.Equal(product2Id, Guid.Parse(item2Data.GetProperty("product_id").GetString()!));
        AssertQuantity(item2Data.GetProperty("quantity"), "2", "件");
        AssertMoney(item2Data.GetProperty("unit_price"), "1234567890123456.78", "CNY");
        Assert.Equal("1.0000", item2Data.GetProperty("discount").GetString());
        AssertMoney(item2Data.GetProperty("item_amount"), "1234567890123456.78", "CNY");

        Assert.Equal(6, await CountRowsAsync("business_record"));

        var getOrderResponse = await SendAsync(
            HttpMethod.Get,
            $"{RecordPath("sales_demo", "sales_order")}/{orderId:D}");
        Assert.Equal(200, (int)getOrderResponse.StatusCode);
        Assert.Equal("\"1\"", getOrderResponse.Headers.ETag?.Tag);
        var fetchedOrder = await ReadJsonAsync(getOrderResponse);
        Assert.Equal(orderId, fetchedOrder.GetProperty("id").GetGuid());
        AssertMoney(fetchedOrder.GetProperty("data").GetProperty("total_amount"), "1234567890123456.88", "CNY");
        Assert.Equal(1, fetchedOrder.GetProperty("system").GetProperty("definition_version").GetInt32());
        Assert.Equal(1, fetchedOrder.GetProperty("system").GetProperty("mapping_version").GetInt32());
        Assert.Equal(DefaultOperatorId, fetchedOrder.GetProperty("system").GetProperty("created_by").GetGuid());

        var getItem1Response = await SendAsync(
            HttpMethod.Get,
            $"{RecordPath("sales_demo", "sales_order_item")}/{item1Id:D}");
        Assert.Equal(200, (int)getItem1Response.StatusCode);
        var fetchedItem1 = await ReadJsonAsync(getItem1Response);
        AssertMoney(fetchedItem1.GetProperty("data").GetProperty("unit_price"), "0.10", "CNY");
        Assert.Equal("0.8750", fetchedItem1.GetProperty("data").GetProperty("discount").GetString());

        var getItem2Response = await SendAsync(
            HttpMethod.Get,
            $"{RecordPath("sales_demo", "sales_order_item")}/{item2Id:D}");
        Assert.Equal(200, (int)getItem2Response.StatusCode);
        var fetchedItem2 = await ReadJsonAsync(getItem2Response);
        AssertMoney(fetchedItem2.GetProperty("data").GetProperty("unit_price"), "1234567890123456.78", "CNY");
        Assert.Equal(orderId, Guid.Parse(fetchedItem2.GetProperty("data").GetProperty("sales_order_id").GetString()!));

        var orderPath = $"{RecordPath("sales_demo", "sales_order")}/{orderId:D}";
        var updateResponse = await SendAsync(
            HttpMethod.Patch,
            orderPath,
            """{ "data": { "order_no": "SO-2026-0001-A", "business_status": "submitted" } }""",
            configure: request => request.Headers.TryAddWithoutValidation("If-Match", "\"1\""));
        Assert.Equal(200, (int)updateResponse.StatusCode);
        Assert.Equal("\"2\"", updateResponse.Headers.ETag?.Tag);
        var updatedOrder = await ReadJsonAsync(updateResponse);
        Assert.Equal(2, updatedOrder.GetProperty("version").GetInt64());
        Assert.Equal("SO-2026-0001-A", updatedOrder.GetProperty("data").GetProperty("order_no").GetString());
        Assert.Equal("submitted", updatedOrder.GetProperty("data").GetProperty("business_status").GetString());
        // Missing fields on update keep their original values.
        Assert.Equal(customerId, Guid.Parse(updatedOrder.GetProperty("data").GetProperty("customer_id").GetString()!));
        Assert.Equal("2026-12-27", updatedOrder.GetProperty("data").GetProperty("order_date").GetString());
        AssertMoney(updatedOrder.GetProperty("data").GetProperty("total_amount"), "1234567890123456.88", "CNY");
        Assert.Equal(1, updatedOrder.GetProperty("system").GetProperty("definition_version").GetInt32());
        Assert.Equal(1, updatedOrder.GetProperty("system").GetProperty("mapping_version").GetInt32());

        var readonlyOrderResponse = await SendAsync(
            HttpMethod.Patch,
            orderPath,
            """{ "data": { "total_amount": { "amount": "1.00", "currency": "CNY" } } }""",
            configure: request => request.Headers.TryAddWithoutValidation("If-Match", "\"2\""));
        var readonlyOrderError = await AssertErrorAsync(readonlyOrderResponse, 422, BusinessDataErrorCodes.FieldReadOnly);
        var readonlyOrderDiagnostics = readonlyOrderError.GetProperty("diagnostics");
        Assert.Equal("data.total_amount", readonlyOrderDiagnostics[0].GetProperty("path").GetString());

        var orderAfterRejectedUpdate = await SendAsync(HttpMethod.Get, orderPath);
        Assert.Equal(200, (int)orderAfterRejectedUpdate.StatusCode);
        var unchangedOrder = await ReadJsonAsync(orderAfterRejectedUpdate);
        Assert.Equal(2, unchangedOrder.GetProperty("version").GetInt64());
        AssertMoney(unchangedOrder.GetProperty("data").GetProperty("total_amount"), "1234567890123456.88", "CNY");

        var itemPath = $"{RecordPath("sales_demo", "sales_order_item")}/{item1Id:D}";
        var updateItemResponse = await SendAsync(
            HttpMethod.Patch,
            itemPath,
            """{ "data": { "quantity": { "value": "3.5000", "unit": "件" }, "discount": "0.9000" } }""",
            configure: request => request.Headers.TryAddWithoutValidation("If-Match", "\"1\""));
        Assert.Equal(200, (int)updateItemResponse.StatusCode);
        var updatedItem = await ReadJsonAsync(updateItemResponse);
        Assert.Equal(2, updatedItem.GetProperty("version").GetInt64());
        var updatedItemData = updatedItem.GetProperty("data");
        AssertQuantity(updatedItemData.GetProperty("quantity"), "3.5000", "件");
        Assert.Equal("0.9000", updatedItemData.GetProperty("discount").GetString());
        Assert.Equal(product1Id, Guid.Parse(updatedItemData.GetProperty("product_id").GetString()!));
        AssertMoney(updatedItemData.GetProperty("unit_price"), "0.10", "CNY");
        AssertMoney(updatedItemData.GetProperty("item_amount"), "0.13", "CNY");

        var readonlyItemResponse = await SendAsync(
            HttpMethod.Patch,
            itemPath,
            """{ "data": { "item_amount": { "amount": "9.99", "currency": "CNY" } } }""",
            configure: request => request.Headers.TryAddWithoutValidation("If-Match", "\"2\""));
        var readonlyItemError = await AssertErrorAsync(readonlyItemResponse, 422, BusinessDataErrorCodes.FieldReadOnly);
        Assert.Equal("data.item_amount", readonlyItemError.GetProperty("diagnostics")[0].GetProperty("path").GetString());
    }

    [PostgresFact]
    public async Task ConcurrentOrderUpdates_SameVersionIfMatch_OneSucceedsAndOneConflicts()
    {
        var customer = await CreateCustomerAsync("C-3001", "并发测试客户");
        var customerId = customer.GetProperty("id").GetGuid();
        var product = await CreateProductAsync("P-3001", "并发测试商品", "件", "10.00");
        Assert.Equal("product", product.GetProperty("entity_code").GetString());

        var orderResponse = await SendAsync(
            HttpMethod.Post,
            RecordPath("sales_demo", "sales_order"),
            $$"""
            {
              "data": {
                "order_no": "SO-CONCURRENT-1",
                "customer_id": "{{customerId:D}}",
                "order_date": "2026-12-27",
                "business_status": "draft",
                "total_amount": { "amount": "100.00", "currency": "CNY" }
              }
            }
            """);
        Assert.Equal(201, (int)orderResponse.StatusCode);
        var order = await ReadJsonAsync(orderResponse);
        var orderId = order.GetProperty("id").GetGuid();
        var orderPath = $"{RecordPath("sales_demo", "sales_order")}/{orderId:D}";

        async Task<(HttpResponseMessage Response, string Body)> SendUpdateAsync(string status)
        {
            var response = await SendAsync(
                HttpMethod.Patch,
                orderPath,
                $$"""{ "data": { "business_status": "{{status}}" } }""",
                configure: request => request.Headers.TryAddWithoutValidation("If-Match", "\"1\""));
            return (response, await response.Content.ReadAsStringAsync());
        }

        var results = await Task.WhenAll(SendUpdateAsync("submitted"), SendUpdateAsync("approved"));
        var success = Assert.Single(results, result => (int)result.Response.StatusCode == 200);
        var conflict = Assert.Single(results, result => (int)result.Response.StatusCode == 409);

        Assert.Equal("\"2\"", success.Response.Headers.ETag?.Tag);
        using (var successBody = JsonDocument.Parse(success.Body))
        {
            var winnerStatus = successBody.RootElement.GetProperty("data").GetProperty("business_status").GetString();
            Assert.Contains(winnerStatus, new[] { "submitted", "approved" });

            using var conflictBody = JsonDocument.Parse(conflict.Body);
            var conflictRoot = conflictBody.RootElement;
            Assert.Equal(BusinessDataErrorCodes.RecordVersionConflict, conflictRoot.GetProperty("code").GetString());
            Assert.False(string.IsNullOrWhiteSpace(conflictRoot.GetProperty("message").GetString()));
            Assert.False(string.IsNullOrWhiteSpace(conflictRoot.GetProperty("correlation_id").GetString()));
            Assert.Equal(JsonValueKind.Array, conflictRoot.GetProperty("diagnostics").ValueKind);
            Assert.Equal(0, conflictRoot.GetProperty("diagnostics").GetArrayLength());
            Assert.False(conflictRoot.TryGetProperty("stackTrace", out _));

            var finalGet = await SendAsync(HttpMethod.Get, orderPath);
            Assert.Equal(200, (int)finalGet.StatusCode);
            Assert.Equal("\"2\"", finalGet.Headers.ETag?.Tag);
            var finalOrder = await ReadJsonAsync(finalGet);
            Assert.Equal(2, finalOrder.GetProperty("version").GetInt64());
            Assert.Equal(winnerStatus, finalOrder.GetProperty("data").GetProperty("business_status").GetString());
        }
    }

    [PostgresFact]
    public async Task AggregateCreate_WithInvalidChild_RollsBackParentAndSiblingRows()
    {
        var customer = await CreateCustomerAsync("C-4001", "回滚测试客户");
        var customerId = customer.GetProperty("id").GetGuid();
        var product = await CreateProductAsync("P-4001", "回滚测试商品", "件", "50.00");
        var productId = product.GetProperty("id").GetGuid();
        Assert.Equal(2, await CountRowsAsync("business_record"));

        var invalidProductOrder = $$"""
        {
          "data": {
            "order_no": "SO-ROLLBACK-1",
            "customer_id": "{{customerId:D}}",
            "order_date": "2026-12-27",
            "business_status": "draft",
            "total_amount": { "amount": "100.00", "currency": "CNY" }
          },
          "children": {
            "order_items": [
              {
                "product_id": "{{productId:D}}",
                "quantity": { "value": "1", "unit": "件" },
                "unit_price": { "amount": "50.00", "currency": "CNY" },
                "discount": "1.0000",
                "item_amount": { "amount": "50.00", "currency": "CNY" }
              },
              {
                "product_id": "{{Guid.NewGuid():D}}",
                "quantity": { "value": "1", "unit": "件" },
                "unit_price": { "amount": "50.00", "currency": "CNY" },
                "discount": "1.0000",
                "item_amount": { "amount": "50.00", "currency": "CNY" }
              }
            ]
          }
        }
        """;
        var invalidProductResponse = await SendAsync(
            HttpMethod.Post,
            RecordPath("sales_demo", "sales_order"),
            invalidProductOrder);
        var invalidProductError = await AssertErrorAsync(
            invalidProductResponse,
            422,
            BusinessDataErrorCodes.ReferenceTargetNotFound);
        var invalidProductDiagnostics = invalidProductError.GetProperty("diagnostics");
        Assert.True(invalidProductDiagnostics.GetArrayLength() > 0);
        Assert.Equal(
            BusinessDataErrorCodes.ReferenceTargetNotFound,
            invalidProductDiagnostics[0].GetProperty("code").GetString());
        Assert.Equal("data.product_id", invalidProductDiagnostics[0].GetProperty("path").GetString());
        Assert.Equal(2, await CountRowsAsync("business_record"));

        var overflowOrder = $$"""
        {
          "data": {
            "order_no": "SO-ROLLBACK-2",
            "customer_id": "{{customerId:D}}",
            "order_date": "2026-12-27",
            "business_status": "draft",
            "total_amount": { "amount": "100.00", "currency": "CNY" }
          },
          "children": {
            "order_items": [
              {
                "product_id": "{{productId:D}}",
                "quantity": { "value": "1", "unit": "件" },
                "unit_price": { "amount": "10.999", "currency": "CNY" },
                "discount": "1.0000",
                "item_amount": { "amount": "10.999", "currency": "CNY" }
              }
            ]
          }
        }
        """;
        var overflowResponse = await SendAsync(
            HttpMethod.Post,
            RecordPath("sales_demo", "sales_order"),
            overflowOrder);
        var overflowError = await AssertErrorAsync(overflowResponse, 422, BusinessDataErrorCodes.FieldValueInvalid);
        var overflowDiagnostics = overflowError.GetProperty("diagnostics");
        Assert.True(overflowDiagnostics.GetArrayLength() > 0);
        Assert.Equal(
            "children.order_items[0].data.unit_price",
            overflowDiagnostics[0].GetProperty("path").GetString());
        Assert.Equal(2, await CountRowsAsync("business_record"));
    }

    [PostgresFact]
    public async Task SoftDelete_RestrictedByReferencingOrder_AndHidesUnreferencedCustomer()
    {
        var referencedCustomer = await CreateCustomerAsync("C-5001", "被引用客户");
        var referencedCustomerId = referencedCustomer.GetProperty("id").GetGuid();
        var unreferencedCustomer = await CreateCustomerAsync("C-5002", "未引用客户");
        var unreferencedCustomerId = unreferencedCustomer.GetProperty("id").GetGuid();
        var product = await CreateProductAsync("P-5001", "删除策略商品", "件", "20.00");
        Assert.Equal("product", product.GetProperty("entity_code").GetString());

        var orderResponse = await SendAsync(
            HttpMethod.Post,
            RecordPath("sales_demo", "sales_order"),
            $$"""
            {
              "data": {
                "order_no": "SO-DELETE-1",
                "customer_id": "{{referencedCustomerId:D}}",
                "order_date": "2026-12-27",
                "business_status": "draft",
                "total_amount": { "amount": "20.00", "currency": "CNY" }
              }
            }
            """);
        Assert.Equal(201, (int)orderResponse.StatusCode);

        var referencedCustomerPath = $"{RecordPath("sales_demo", "customer")}/{referencedCustomerId:D}";
        var restrictedResponse = await SendAsync(
            HttpMethod.Delete,
            referencedCustomerPath,
            configure: request => request.Headers.TryAddWithoutValidation("If-Match", "\"1\""));
        var restrictedError = await AssertErrorAsync(
            restrictedResponse,
            409,
            BusinessDataErrorCodes.RecordDeleteRestricted);
        Assert.Equal(JsonValueKind.Array, restrictedError.GetProperty("diagnostics").ValueKind);
        Assert.Equal(0, restrictedError.GetProperty("diagnostics").GetArrayLength());

        var stillThereResponse = await SendAsync(HttpMethod.Get, referencedCustomerPath);
        Assert.Equal(200, (int)stillThereResponse.StatusCode);
        Assert.Equal("\"1\"", stillThereResponse.Headers.ETag?.Tag);

        var unreferencedCustomerPath = $"{RecordPath("sales_demo", "customer")}/{unreferencedCustomerId:D}";
        var deleteResponse = await SendAsync(
            HttpMethod.Delete,
            unreferencedCustomerPath,
            configure: request => request.Headers.TryAddWithoutValidation("If-Match", "\"1\""));
        Assert.Equal(204, (int)deleteResponse.StatusCode);
        Assert.Equal(string.Empty, await deleteResponse.Content.ReadAsStringAsync());

        var getDeletedResponse = await SendAsync(HttpMethod.Get, unreferencedCustomerPath);
        await AssertErrorAsync(getDeletedResponse, 404, BusinessDataErrorCodes.RecordNotFound);

        var deleteAgainResponse = await SendAsync(
            HttpMethod.Delete,
            unreferencedCustomerPath,
            configure: request => request.Headers.TryAddWithoutValidation("If-Match", "\"1\""));
        await AssertErrorAsync(deleteAgainResponse, 404, BusinessDataErrorCodes.RecordNotFound);
    }

    [PostgresFact]
    public async Task DynamicManyToManyRelationship_CreateListDuplicateAndDeleteFullLifecycle()
    {
        var customer = await CreateCustomerAsync("C-6001", "多对多客户");
        var customerId = customer.GetProperty("id").GetGuid();
        var product = await CreateProductAsync("P-6001", "多对多商品", "件", "30.00");
        var productId = product.GetProperty("id").GetGuid();

        var orderResponse = await SendAsync(
            HttpMethod.Post,
            RecordPath("sales_demo", "sales_order"),
            $$"""
            {
              "data": {
                "order_no": "SO-M2M-1",
                "customer_id": "{{customerId:D}}",
                "order_date": "2026-12-27",
                "business_status": "draft",
                "total_amount": { "amount": "30.00", "currency": "CNY" }
              }
            }
            """);
        Assert.Equal(201, (int)orderResponse.StatusCode);
        var orderId = (await ReadJsonAsync(orderResponse)).GetProperty("id").GetGuid();

        var junctionEntityResponse = await SendAsync(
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
            """);
        Assert.Equal(201, (int)junctionEntityResponse.StatusCode);
        await PublishDefinitionAsync("sales_demo", "entity", "sales_order_product");

        var relationshipResponse = await SendAsync(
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
        await PublishDefinitionAsync("sales_demo", "relationship", "sales_order_products");

        var linksPath = RelationLinksPath("sales_demo", "sales_order_products");
        var linkPayload =
            $$"""{ "source_record_id": "{{orderId:D}}", "target_record_id": "{{productId:D}}" }""";

        var createLinkResponse = await SendAsync(HttpMethod.Post, linksPath, linkPayload);
        Assert.Equal(201, (int)createLinkResponse.StatusCode);
        var createdLink = await ReadJsonAsync(createLinkResponse);
        Assert.Equal(orderId, createdLink.GetProperty("source_record_id").GetGuid());
        Assert.Equal(productId, createdLink.GetProperty("target_record_id").GetGuid());
        Assert.NotEqual(Guid.Empty, createdLink.GetProperty("relationship_id").GetGuid());
        Assert.NotEqual(Guid.Empty, createdLink.GetProperty("id").GetGuid());
        Assert.Equal(DefaultOperatorId, createdLink.GetProperty("created_by").GetGuid());
        Assert.True(createdLink.TryGetProperty("created_at", out _));

        var duplicateResponse = await SendAsync(HttpMethod.Post, linksPath, linkPayload);
        var duplicateError = await AssertErrorAsync(duplicateResponse, 409, BusinessDataErrorCodes.RelationshipDuplicate);
        Assert.Equal(0, duplicateError.GetProperty("diagnostics").GetArrayLength());

        var listResponse = await SendAsync(
            HttpMethod.Get,
            $"{linksPath}?source_record_id={orderId:D}");
        Assert.Equal(200, (int)listResponse.StatusCode);
        var listed = await ReadJsonAsync(listResponse);
        var listedLink = Assert.Single(listed.EnumerateArray());
        Assert.Equal(orderId, listedLink.GetProperty("source_record_id").GetGuid());
        Assert.Equal(productId, listedLink.GetProperty("target_record_id").GetGuid());

        var orderDeleteWhileLinked = await SendAsync(
            HttpMethod.Delete,
            $"{RecordPath("sales_demo", "sales_order")}/{orderId:D}",
            configure: request => request.Headers.TryAddWithoutValidation("If-Match", "\"1\""));
        await AssertErrorAsync(orderDeleteWhileLinked, 409, BusinessDataErrorCodes.RecordDeleteRestricted);

        var deleteLinkResponse = await SendAsync(
            HttpMethod.Delete,
            $"{linksPath}?source_record_id={orderId:D}&target_record_id={productId:D}");
        Assert.Equal(204, (int)deleteLinkResponse.StatusCode);
        Assert.Equal(string.Empty, await deleteLinkResponse.Content.ReadAsStringAsync());

        var listAfterDeleteResponse = await SendAsync(
            HttpMethod.Get,
            $"{linksPath}?source_record_id={orderId:D}");
        Assert.Equal(200, (int)listAfterDeleteResponse.StatusCode);
        var remaining = await ReadJsonAsync(listAfterDeleteResponse);
        Assert.Equal(0, remaining.GetArrayLength());

        var deleteAgainResponse = await SendAsync(
            HttpMethod.Delete,
            $"{linksPath}?source_record_id={orderId:D}&target_record_id={productId:D}");
        await AssertErrorAsync(deleteAgainResponse, 404, BusinessDataErrorCodes.RelationshipNotFound);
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

    private static void AssertMoney(JsonElement money, string expectedAmount, string expectedCurrency)
    {
        Assert.Equal(JsonValueKind.Object, money.ValueKind);
        Assert.Equal(expectedAmount, money.GetProperty("amount").GetString());
        Assert.Equal(expectedCurrency, money.GetProperty("currency").GetString());
    }

    private static void AssertQuantity(JsonElement quantity, string expectedValue, string expectedUnit)
    {
        Assert.Equal(JsonValueKind.Object, quantity.ValueKind);
        Assert.Equal(expectedValue, quantity.GetProperty("value").GetString());
        Assert.Equal(expectedUnit, quantity.GetProperty("unit").GetString());
    }
}
