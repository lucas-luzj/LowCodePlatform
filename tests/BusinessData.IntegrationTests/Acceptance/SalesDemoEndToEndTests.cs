using System.Text.Json;
using LowCodePlatform.BusinessData.Contracts;
using LowCodePlatform.BusinessData.IntegrationTests.Api;
using LowCodePlatform.BusinessData.IntegrationTests.Support;
using Xunit;

namespace LowCodePlatform.BusinessData.IntegrationTests.Acceptance;

public sealed class SalesDemoEndToEndTests : RuntimeApiTestBase
{
    protected override Task OnInitializedAsync() => SeedSalesDemoAsync();

    [PostgresFact]
    public async Task SalesDemoPublishedRecords_ReadExactPrecisionAndSystemMetadata()
    {
        var customerId = await SeedBusinessRecordAsync(
            "sales_demo",
            "customer",
            JsonSerializer.Serialize(new
            {
                customer_code = "C-1001",
                name = "华东客户",
                contact_phone = "+86 138-0000-0000",
                address = "上海市浦东新区世纪大道 100 号"
            }));
        var product1Id = await SeedBusinessRecordAsync(
            "sales_demo",
            "product",
            JsonSerializer.Serialize(new
            {
                product_code = "P-1001",
                name = "工业传感器",
                unit = "件",
                default_price = new { amount = "199.99", currency = "CNY" }
            }));
        var product2Id = await SeedBusinessRecordAsync(
            "sales_demo",
            "product",
            JsonSerializer.Serialize(new
            {
                product_code = "P-1002",
                name = "精密轴承",
                unit = "件",
                default_price = new { amount = "88.50", currency = "CNY" }
            }));
        var orderId = await SeedBusinessRecordAsync(
            "sales_demo",
            "sales_order",
            JsonSerializer.Serialize(new
            {
                order_no = "SO-2026-0001",
                customer_id = customerId.ToString("D"),
                order_date = "2026-12-27",
                business_status = "draft",
                total_amount = new { amount = "1234567890123456.88", currency = "CNY" }
            }));
        var item1Id = await SeedBusinessRecordAsync(
            "sales_demo",
            "sales_order_item",
            JsonSerializer.Serialize(new
            {
                sales_order_id = orderId.ToString("D"),
                product_id = product1Id.ToString("D"),
                quantity = new { value = "1.2500", unit = "件" },
                unit_price = new { amount = "0.10", currency = "CNY" },
                discount = "0.8750",
                item_amount = new { amount = "0.13", currency = "CNY" }
            }));
        var item2Id = await SeedBusinessRecordAsync(
            "sales_demo",
            "sales_order_item",
            JsonSerializer.Serialize(new
            {
                sales_order_id = orderId.ToString("D"),
                product_id = product2Id.ToString("D"),
                quantity = new { value = "2", unit = "件" },
                unit_price = new { amount = "1234567890123456.78", currency = "CNY" },
                discount = "1.0000",
                item_amount = new { amount = "1234567890123456.78", currency = "CNY" }
            }));

        Assert.Equal(6, await CountRowsAsync("business_record"));

        var order = await GetRecordAsync("sales_order", orderId);
        Assert.Equal("SO-2026-0001", order.GetProperty("data").GetProperty("order_no").GetString());
        AssertMoney(order.GetProperty("data").GetProperty("total_amount"), "1234567890123456.88", "CNY");
        Assert.Equal(DefaultOperatorId, order.GetProperty("system").GetProperty("created_by").GetGuid());
        Assert.Equal(1, order.GetProperty("version").GetInt64());
        Assert.True(order.GetProperty("system").GetProperty("definition_version").GetInt32() >= 1);
        Assert.True(order.GetProperty("system").GetProperty("mapping_version").GetInt32() >= 1);

        var customer = await GetRecordAsync("customer", customerId);
        Assert.Equal("+86 138-0000-0000", customer.GetProperty("data").GetProperty("contact_phone").GetString());

        var item1 = await GetRecordAsync("sales_order_item", item1Id);
        Assert.Equal(product1Id, Guid.Parse(item1.GetProperty("data").GetProperty("product_id").GetString()!));
        AssertQuantity(item1.GetProperty("data").GetProperty("quantity"), "1.2500", "件");
        AssertMoney(item1.GetProperty("data").GetProperty("unit_price"), "0.10", "CNY");
        Assert.Equal("0.8750", item1.GetProperty("data").GetProperty("discount").GetString());

        var item2 = await GetRecordAsync("sales_order_item", item2Id);
        Assert.Equal(product2Id, Guid.Parse(item2.GetProperty("data").GetProperty("product_id").GetString()!));
        AssertMoney(item2.GetProperty("data").GetProperty("unit_price"), "1234567890123456.78", "CNY");
        AssertMoney(item2.GetProperty("data").GetProperty("item_amount"), "1234567890123456.78", "CNY");
    }

    [PostgresFact]
    public async Task LegacySalesDemoRecordWrites_ArePermanentlyDisabled()
    {
        var customerId = await SeedBusinessRecordAsync(
            "sales_demo", "customer",
            """{ "customer_code": "C-2001", "name": "只读客户" }""");
        var path = $"{RecordPath("sales_demo", "customer")}/{customerId:D}";
        var before = await CountRowsAsync("business_record");

        using (var create = await SendAsync(
                   HttpMethod.Post,
                   RecordPath("sales_demo", "customer"),
                   """{ "data": { "customer_code": "C-2002", "name": "禁止创建" } }"""))
            await AssertErrorAsync(create, 403, "LEGACY_WRITE_DISABLED");

        using (var update = await SendAsync(
                   HttpMethod.Patch,
                   path,
                   """{ "data": { "name": "禁止修改" } }""",
                   configure: request => request.Headers.TryAddWithoutValidation("If-Match", "\"1\"")))
            await AssertErrorAsync(update, 403, "LEGACY_WRITE_DISABLED");

        using (var delete = await SendAsync(HttpMethod.Delete, path,
                   configure: request => request.Headers.TryAddWithoutValidation("If-Match", "\"1\"")))
            await AssertErrorAsync(delete, 403, "LEGACY_WRITE_DISABLED");

        Assert.Equal(before, await CountRowsAsync("business_record"));
        var fetched = await GetRecordAsync("customer", customerId);
        Assert.Equal("只读客户", fetched.GetProperty("data").GetProperty("name").GetString());
    }

    [PostgresFact]
    public async Task LegacyAggregateAndInvalidChildWrites_ArePermanentlyDisabled()
    {
        var before = await CountRowsAsync("business_record");
        using (var validAggregate = await SendAsync(
                   HttpMethod.Post,
                   RecordPath("sales_demo", "sales_order"),
                   """{ "data": { "order_no": "SO-LEGACY", "total_amount": { "amount": "1.00", "currency": "CNY" } }, "children": { "order_items": [] } }"""))
            await AssertErrorAsync(validAggregate, 403, "LEGACY_WRITE_DISABLED");

        using (var invalidAggregate = await SendAsync(
                   HttpMethod.Post,
                   RecordPath("sales_demo", "sales_order"),
                   """{ "data": { "order_no": "SO-INVALID" }, "children": { "order_items": [ {} ] } }"""))
            await AssertErrorAsync(invalidAggregate, 403, "LEGACY_WRITE_DISABLED");

        Assert.Equal(before, await CountRowsAsync("business_record"));
    }

    [PostgresFact]
    public async Task SoftDeletedCustomer_IsNotReturnedByBusinessDataRead()
    {
        var id = await SeedBusinessRecordAsync(
            "sales_demo", "customer",
            """{ "customer_code": "C-5001", "name": "已删除客户" }""");
        await ExecuteSqlAsync(
            $$"""
            UPDATE business.business_record SET deleted_at = now(), deleted_by = '{{DefaultOperatorId:D}}'
            WHERE id = '{{id:D}}';
            """);

        using var response = await SendAsync(
            HttpMethod.Get,
            $"{RecordPath("sales_demo", "customer")}/{id:D}");
        await AssertErrorAsync(response, 404, BusinessDataErrorCodes.RecordNotFound);
    }

    [PostgresFact]
    public async Task LegacyDynamicRelationshipCreateAndDelete_ArePermanentlyDisabled()
    {
        var path = RelationLinksPath("sales_demo", "sales_order_products");
        using (var create = await SendAsync(
                   HttpMethod.Post,
                   path,
                   $$"""{ "source_record_id": "{{Guid.NewGuid():D}}", "target_record_id": "{{Guid.NewGuid():D}}" }"""))
            await AssertErrorAsync(create, 403, "LEGACY_WRITE_DISABLED");

        using var delete = await SendAsync(
            HttpMethod.Delete,
            $"{path}?source_record_id={Guid.NewGuid():D}&target_record_id={Guid.NewGuid():D}");
        await AssertErrorAsync(delete, 403, "LEGACY_WRITE_DISABLED");
    }

    private async Task<JsonElement> GetRecordAsync(string entityCode, Guid id)
    {
        using var response = await SendAsync(HttpMethod.Get, $"{RecordPath("sales_demo", entityCode)}/{id:D}");
        Assert.Equal(200, (int)response.StatusCode);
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
