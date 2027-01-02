using System.Text.Json;
using LowCodePlatform.BusinessData.Contracts;
using Xunit;

namespace LowCodePlatform.BusinessData.UnitTests.Runtime;

public sealed class BusinessDataRuntimeAggregateTests
{
    [Fact]
    public async Task CreateAsync_WithChildren_InsertsParentAndChildrenAtomically()
    {
        var harness = RuntimeHarness.CreateSalesDemo();
        var customer = await harness.Runtime.CreateAsync(
            RuntimeTestData.CreateCommand(RuntimeTestData.CustomerEntityCode, RuntimeTestData.CustomerJson()));
        var product = await harness.Runtime.CreateAsync(
            RuntimeTestData.CreateCommand(RuntimeTestData.ProductEntityCode, RuntimeTestData.ProductJson()));
        var now = harness.Time.GetUtcNow();
        var recordCountBefore = harness.Records.All.Count;
        var commitsBefore = harness.Transactions.CommitCount;

        var order = await harness.Runtime.CreateAsync(RuntimeTestData.CreateCommand(
            RuntimeTestData.SalesOrderEntityCode,
            RuntimeTestData.SalesOrderJson(customer.Id, totalAmount: "200.00"),
            children: Children(
                "order_items",
                RuntimeTestData.SalesOrderItemJson(product.Id, quantity: "2", unitPrice: "50.00", itemAmount: "100.00"),
                RuntimeTestData.SalesOrderItemJson(product.Id, quantity: "1", unitPrice: "100.00", itemAmount: "100.00"))));

        Assert.Equal(1, order.Version);
        Assert.NotNull(order.Children);
        var items = Assert.Single(order.Children!);
        Assert.Equal("order_items", items.Key);
        Assert.Equal(2, items.Value.Count);
        foreach (var item in items.Value)
        {
            Assert.Equal(RuntimeTestData.SalesOrderItemEntityCode, item.EntityCode);
            Assert.Equal(RuntimeTestData.ApplicationDbId, item.ApplicationId);
            Assert.Equal(RuntimeTestData.SalesOrderItemEntityId, item.EntityId);
            Assert.Equal(1, item.Version);
            Assert.Equal(order.Id.ToString("D"), item.Data.GetProperty("sales_order_id").GetString());
            Assert.Equal(product.Id.ToString("D"), item.Data.GetProperty("product_id").GetString());
            Assert.Equal(RuntimeTestData.PrincipalId, item.System.CreatedBy);
            Assert.Equal(RuntimeTestData.PrincipalId, item.System.OwnerUserId);
            Assert.Equal(RuntimeTestData.DepartmentId, item.System.OwnerDepartmentId);
            Assert.Equal(now, item.System.CreatedAt);
            Assert.Equal(1, item.System.DefinitionVersion);
            Assert.Equal(1, item.System.MappingVersion);
        }

        Assert.Equal("2", items.Value[0].Data.GetProperty("quantity").GetProperty("value").GetString());
        Assert.Equal(recordCountBefore + 3, harness.Records.All.Count);
        Assert.Equal(commitsBefore + 1, harness.Transactions.CommitCount);
        Assert.Equal(0, harness.Transactions.RollbackCount);
        Assert.Empty(harness.Relations.All);

        var loadedChild = await harness.Runtime.GetAsync(
            RuntimeTestData.GetQuery(RuntimeTestData.SalesOrderItemEntityCode, items.Value[0].Id));
        Assert.Equal(order.Id.ToString("D"), loadedChild.Data.GetProperty("sales_order_id").GetString());
    }

    [Fact]
    public async Task CreateAsync_WithChildren_InjectsParentIdOverridingClientValue()
    {
        var harness = RuntimeHarness.CreateSalesDemo();
        var customer = await harness.Runtime.CreateAsync(
            RuntimeTestData.CreateCommand(RuntimeTestData.CustomerEntityCode, RuntimeTestData.CustomerJson()));
        var product = await harness.Runtime.CreateAsync(
            RuntimeTestData.CreateCommand(RuntimeTestData.ProductEntityCode, RuntimeTestData.ProductJson()));
        var forgedParentId = Guid.NewGuid();
        var childJson = $$"""
            {
              "sales_order_id": "{{forgedParentId:D}}",
              "product_id": "{{product.Id:D}}",
              "quantity": { "value": "1", "unit": "件" },
              "unit_price": { "amount": "10.00", "currency": "CNY" },
              "discount": "1.0000",
              "item_amount": { "amount": "10.00", "currency": "CNY" }
            }
            """;

        var order = await harness.Runtime.CreateAsync(RuntimeTestData.CreateCommand(
            RuntimeTestData.SalesOrderEntityCode,
            RuntimeTestData.SalesOrderJson(customer.Id),
            children: Children("order_items", childJson)));

        var child = Assert.Single(Assert.Single(order.Children!).Value);
        Assert.Equal(order.Id.ToString("D"), child.Data.GetProperty("sales_order_id").GetString());
        Assert.NotEqual(forgedParentId.ToString("D"), child.Data.GetProperty("sales_order_id").GetString());
    }

    [Fact]
    public async Task CreateAsync_InvalidChildValidation_RollsBackParentAndAllChildren()
    {
        var harness = RuntimeHarness.CreateSalesDemo();
        var customer = await harness.Runtime.CreateAsync(
            RuntimeTestData.CreateCommand(RuntimeTestData.CustomerEntityCode, RuntimeTestData.CustomerJson()));
        var product = await harness.Runtime.CreateAsync(
            RuntimeTestData.CreateCommand(RuntimeTestData.ProductEntityCode, RuntimeTestData.ProductJson()));
        var recordCountBefore = harness.Records.All.Count;
        var invalidChildJson = """
            {
              "quantity": { "value": "1", "unit": "件" },
              "unit_price": { "amount": "10.00", "currency": "CNY" },
              "discount": "1.0000",
              "item_amount": { "amount": "10.00", "currency": "CNY" }
            }
            """;

        var exception = await Assert.ThrowsAsync<BusinessDataException>(() =>
            harness.Runtime.CreateAsync(RuntimeTestData.CreateCommand(
                RuntimeTestData.SalesOrderEntityCode,
                RuntimeTestData.SalesOrderJson(customer.Id),
                children: Children(
                    "order_items",
                    RuntimeTestData.SalesOrderItemJson(product.Id),
                    invalidChildJson))));

        Assert.Equal(BusinessDataErrorCodes.FieldRequired, exception.Code);
        Assert.Equal(422, exception.HttpStatusCode);
        Assert.Contains(exception.Diagnostics, diagnostic =>
            diagnostic.Code == BusinessDataErrorCodes.FieldRequired
            && diagnostic.Path == "children.order_items[1].data.product_id");
        Assert.Equal(recordCountBefore, harness.Records.All.Count);
        // Child validation runs inside the aggregate write transaction; the failed create is rolled back.
        Assert.Equal(1, harness.Transactions.RollbackCount);
        Assert.Empty(harness.Relations.All);
    }

    [Fact]
    public async Task CreateAsync_InvalidChildReference_RollsBackParentAndAllChildren()
    {
        var harness = RuntimeHarness.CreateSalesDemo();
        var customer = await harness.Runtime.CreateAsync(
            RuntimeTestData.CreateCommand(RuntimeTestData.CustomerEntityCode, RuntimeTestData.CustomerJson()));
        var product = await harness.Runtime.CreateAsync(
            RuntimeTestData.CreateCommand(RuntimeTestData.ProductEntityCode, RuntimeTestData.ProductJson()));
        var recordCountBefore = harness.Records.All.Count;

        var exception = await Assert.ThrowsAsync<BusinessDataException>(() =>
            harness.Runtime.CreateAsync(RuntimeTestData.CreateCommand(
                RuntimeTestData.SalesOrderEntityCode,
                RuntimeTestData.SalesOrderJson(customer.Id),
                children: Children(
                    "order_items",
                    RuntimeTestData.SalesOrderItemJson(product.Id),
                    RuntimeTestData.SalesOrderItemJson(Guid.NewGuid())))));

        Assert.Equal(BusinessDataErrorCodes.ReferenceTargetNotFound, exception.Code);
        Assert.Equal(422, exception.HttpStatusCode);
        Assert.Equal(recordCountBefore, harness.Records.All.Count);
        // Child reference validation runs inside the aggregate write transaction; the failed create is rolled back.
        Assert.Equal(1, harness.Transactions.RollbackCount);
    }

    [Fact]
    public async Task CreateAsync_ChildValidationError_PrefixesDiagnosticPath()
    {
        var harness = RuntimeHarness.CreateSalesDemo();
        var customer = await harness.Runtime.CreateAsync(
            RuntimeTestData.CreateCommand(RuntimeTestData.CustomerEntityCode, RuntimeTestData.CustomerJson()));
        var product = await harness.Runtime.CreateAsync(
            RuntimeTestData.CreateCommand(RuntimeTestData.ProductEntityCode, RuntimeTestData.ProductJson()));
        var invalidUnitChild = RuntimeTestData.SalesOrderItemJson(product.Id).Replace("\"unit\": \"件\"", "\"unit\": \"kg\"", StringComparison.Ordinal);

        var exception = await Assert.ThrowsAsync<BusinessDataException>(() =>
            harness.Runtime.CreateAsync(RuntimeTestData.CreateCommand(
                RuntimeTestData.SalesOrderEntityCode,
                RuntimeTestData.SalesOrderJson(customer.Id),
                children: Children("order_items", invalidUnitChild))));

        Assert.Equal(422, exception.HttpStatusCode);
        Assert.Contains(exception.Diagnostics, diagnostic =>
            diagnostic.Path == "children.order_items[0].data.quantity");
    }

    [Fact]
    public async Task CreateAsync_ChildrenKeyIsEntityName_IsRejected()
    {
        var harness = RuntimeHarness.CreateSalesDemo();
        var customer = await harness.Runtime.CreateAsync(
            RuntimeTestData.CreateCommand(RuntimeTestData.CustomerEntityCode, RuntimeTestData.CustomerJson()));
        var recordCountBefore = harness.Records.All.Count;

        var exception = await Assert.ThrowsAsync<BusinessDataException>(() =>
            harness.Runtime.CreateAsync(RuntimeTestData.CreateCommand(
                RuntimeTestData.SalesOrderEntityCode,
                RuntimeTestData.SalesOrderJson(customer.Id),
                children: Children(
                    RuntimeTestData.SalesOrderItemEntityCode,
                    """{ "product_id": "00000000-0000-0000-0000-000000000001" }"""))));

        Assert.Equal(BusinessDataErrorCodes.RelationshipNotFound, exception.Code);
        Assert.Equal(404, exception.HttpStatusCode);
        Assert.Equal(recordCountBefore, harness.Records.All.Count);
    }

    [Theory]
    [InlineData("customer_orders")]
    [InlineData("item_product")]
    public async Task CreateAsync_ChildrenKeyNotOwnedByParentEntity_IsRejected(string relationshipCode)
    {
        var harness = RuntimeHarness.CreateSalesDemo();
        var customer = await harness.Runtime.CreateAsync(
            RuntimeTestData.CreateCommand(RuntimeTestData.CustomerEntityCode, RuntimeTestData.CustomerJson()));
        var recordCountBefore = harness.Records.All.Count;

        var exception = await Assert.ThrowsAsync<BusinessDataException>(() =>
            harness.Runtime.CreateAsync(RuntimeTestData.CreateCommand(
                RuntimeTestData.SalesOrderEntityCode,
                RuntimeTestData.SalesOrderJson(customer.Id),
                children: Children(relationshipCode, """{ "name": "x" }"""))));

        Assert.Equal(BusinessDataErrorCodes.RelationshipCardinalityViolation, exception.Code);
        Assert.Equal(422, exception.HttpStatusCode);
        Assert.Equal(recordCountBefore, harness.Records.All.Count);
    }

    [Fact]
    public async Task CreateAsync_ChildrenKeyManyToMany_IsRejected()
    {
        var harness = CreateOneToOneOrManyToManyHarness("many_to_many");
        var parent = await harness.Runtime.CreateAsync(RuntimeTestData.CreateCommand(
            "parent",
            """{ "name": "parent" }"""));
        var recordCountBefore = harness.Records.All.Count;

        var exception = await Assert.ThrowsAsync<BusinessDataException>(() =>
            harness.Runtime.CreateAsync(RuntimeTestData.CreateCommand(
                "parent",
                """{ "name": "parent2" }""",
                children: Children("parent_children", """{ "name": "child" }"""))));

        Assert.Equal(BusinessDataErrorCodes.RelationshipCardinalityViolation, exception.Code);
        Assert.Equal(422, exception.HttpStatusCode);
        Assert.Equal(recordCountBefore, harness.Records.All.Count);
        Assert.Equal(parent.Id, Assert.Single(harness.Records.All).Id);
    }

    [Fact]
    public async Task CreateAsync_ChildrenKeyUnpublishedRelationship_IsRejectedAsNotFound()
    {
        var harness = CreateCustomParentChildHarness("one_to_many", relationshipStatus: "draft");
        await harness.Runtime.CreateAsync(RuntimeTestData.CreateCommand(
            "parent",
            """{ "name": "parent" }"""));
        var recordCountBefore = harness.Records.All.Count;

        var exception = await Assert.ThrowsAsync<BusinessDataException>(() =>
            harness.Runtime.CreateAsync(RuntimeTestData.CreateCommand(
                "parent",
                """{ "name": "parent2" }""",
                children: Children("parent_children", """{ "name": "child" }"""))));

        Assert.Equal(BusinessDataErrorCodes.RelationshipNotFound, exception.Code);
        Assert.Equal(404, exception.HttpStatusCode);
        Assert.Equal(recordCountBefore, harness.Records.All.Count);
    }

    [Fact]
    public async Task CreateAsync_ChildrenExceedMaxChildrenPerRequest_IsRejectedWith413()
    {
        var harness = RuntimeHarness.CreateSalesDemo();
        var customer = await harness.Runtime.CreateAsync(
            RuntimeTestData.CreateCommand(RuntimeTestData.CustomerEntityCode, RuntimeTestData.CustomerJson()));
        var recordCountBefore = harness.Records.All.Count;
        var tooMany = Enumerable.Repeat(RuntimeTestData.Json("{}"), BusinessDataContractConstants.MaxChildrenPerRequest + 1).ToList();
        var children = new Dictionary<string, IReadOnlyList<JsonElement>>(StringComparer.Ordinal)
        {
            ["order_items"] = tooMany
        };

        var exception = await Assert.ThrowsAsync<BusinessDataException>(() =>
            harness.Runtime.CreateAsync(RuntimeTestData.CreateCommand(
                RuntimeTestData.SalesOrderEntityCode,
                RuntimeTestData.SalesOrderJson(customer.Id),
                children: children)));

        Assert.Equal(BusinessDataErrorCodes.RequestSizeExceeded, exception.Code);
        Assert.Equal(413, exception.HttpStatusCode);
        Assert.Equal(recordCountBefore, harness.Records.All.Count);
    }

    [Fact]
    public async Task CreateAsync_NestedChildrenBeyondMaxDepth_IsRejected()
    {
        var harness = RuntimeHarness.CreateSalesDemo();
        var customer = await harness.Runtime.CreateAsync(
            RuntimeTestData.CreateCommand(RuntimeTestData.CustomerEntityCode, RuntimeTestData.CustomerJson()));
        var product = await harness.Runtime.CreateAsync(
            RuntimeTestData.CreateCommand(RuntimeTestData.ProductEntityCode, RuntimeTestData.ProductJson()));
        var nestedChildJson = $$"""
            {
              "product_id": "{{product.Id:D}}",
              "quantity": { "value": "1", "unit": "件" },
              "unit_price": { "amount": "10.00", "currency": "CNY" },
              "discount": "1.0000",
              "item_amount": { "amount": "10.00", "currency": "CNY" },
              "children": []
            }
            """;

        var exception = await Assert.ThrowsAsync<BusinessDataException>(() =>
            harness.Runtime.CreateAsync(RuntimeTestData.CreateCommand(
                RuntimeTestData.SalesOrderEntityCode,
                RuntimeTestData.SalesOrderJson(customer.Id),
                children: Children("order_items", nestedChildJson))));

        Assert.Equal(BusinessDataErrorCodes.FieldValueInvalid, exception.Code);
        Assert.Equal(422, exception.HttpStatusCode);
        Assert.Contains(exception.Diagnostics, diagnostic =>
            diagnostic.Path == "children.order_items[0].children");
    }

    [Fact]
    public async Task CreateAsync_ChildrenWithOneToOneRelationship_IsSupported()
    {
        var harness = CreateCustomParentChildHarness("one_to_one", relationshipStatus: "published");

        var parent = await harness.Runtime.CreateAsync(RuntimeTestData.CreateCommand(
            "parent",
            """{ "name": "parent" }""",
            children: Children("parent_children", """{ "name": "only-child" }""")));

        var child = Assert.Single(Assert.Single(parent.Children!).Value);
        Assert.Equal("child", child.EntityCode);
        Assert.Equal(parent.Id.ToString("D"), child.Data.GetProperty("parent_id").GetString());
        Assert.Equal("only-child", child.Data.GetProperty("name").GetString());
        Assert.Equal(2, harness.Records.All.Count);
        Assert.Empty(harness.Relations.All);
    }

    [Fact]
    public async Task CreateAsync_ChildrenWithOneToOneRelationship_MoreThanOneChild_IsRejected()
    {
        var harness = CreateCustomParentChildHarness("one_to_one", relationshipStatus: "published");
        var recordCountBefore = harness.Records.All.Count;

        var exception = await Assert.ThrowsAsync<BusinessDataException>(() =>
            harness.Runtime.CreateAsync(RuntimeTestData.CreateCommand(
                "parent",
                """{ "name": "parent" }""",
                children: Children(
                    "parent_children",
                    """{ "name": "child-1" }""",
                    """{ "name": "child-2" }"""))));

        Assert.Equal(BusinessDataErrorCodes.RelationshipCardinalityViolation, exception.Code);
        Assert.Equal(422, exception.HttpStatusCode);
        Assert.Equal(recordCountBefore, harness.Records.All.Count);
        Assert.Equal(1, harness.Transactions.RollbackCount);
    }

    private static IReadOnlyDictionary<string, IReadOnlyList<JsonElement>> Children(string relationshipCode, params string[] itemsJson) =>
        new Dictionary<string, IReadOnlyList<JsonElement>>(StringComparer.Ordinal)
        {
            [relationshipCode] = itemsJson.Select(RuntimeTestData.Json).ToList()
        };

    private static RuntimeHarness CreateCustomParentChildHarness(string relationshipType, string relationshipStatus)
    {
        var harness = new RuntimeHarness();
        var parentEntityId = Guid.Parse("61616161-6161-6161-6161-616161616161");
        var childEntityId = Guid.Parse("62626262-6262-6262-6262-626262626262");
        harness.Applications.Add(RuntimeTestData.Application(RuntimeTestData.ApplicationDbId, RuntimeTestData.ApplicationCode));
        harness.Definitions.Add(RuntimeTestData.EntityDefinition(
            RuntimeTestData.ApplicationDbId,
            RuntimeTestData.ApplicationCode,
            parentEntityId,
            "parent",
            """[{ "field_id": "name", "type": "string", "required": true }]"""));
        harness.Definitions.Add(RuntimeTestData.EntityDefinition(
            RuntimeTestData.ApplicationDbId,
            RuntimeTestData.ApplicationCode,
            childEntityId,
            "child",
            """
            [
              {
                "field_id": "parent_id",
                "type": "reference",
                "required": false,
                "type_config": { "target_entity_id": "parent" }
              },
              { "field_id": "name", "type": "string", "required": false }
            ]
            """));
        harness.Definitions.Add(RuntimeTestData.RelationshipDefinition(
            RuntimeTestData.ApplicationDbId,
            RuntimeTestData.ApplicationCode,
            Guid.Parse("63636363-6363-6363-6363-636363636363"),
            "parent_children",
            relationshipType,
            "parent",
            "child",
            targetFieldId: "parent_id",
            status: relationshipStatus));
        return harness;
    }

    private static RuntimeHarness CreateOneToOneOrManyToManyHarness(string relationshipType) =>
        CreateCustomParentChildHarness(relationshipType, relationshipStatus: "published");
}
