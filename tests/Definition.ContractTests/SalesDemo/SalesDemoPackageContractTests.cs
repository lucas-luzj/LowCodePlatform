using System.Text.Json;
using System.Text.Json.Nodes;
using Json.Schema;
using LowCodePlatform.Definition.Contracts;
using Xunit;

namespace LowCodePlatform.Definition.ContractTests.SalesDemo;

public sealed class SalesDemoPackageContractTests
{
    private const string PackageRoot = "definitions/applications/sales-demo";

    private static readonly string[] SchemaFiles =
    {
        "definitions/schemas/common/definition-envelope.schema.json",
        "definitions/schemas/definition/application.schema.json",
        "definitions/schemas/definition/field.schema.json",
        "definitions/schemas/definition/entity.schema.json",
        "definitions/schemas/definition/relationship.schema.json"
    };

    private static readonly Lazy<SchemaBundle> Schemas = new(LoadSchemas);

    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "global.json")))
        {
            dir = dir.Parent;
        }

        return dir?.FullName ?? throw new DirectoryNotFoundException("Repository root (global.json) not found.");
    }

    private static string ToPlatformPath(string relativePath) =>
        relativePath.Replace('/', Path.DirectorySeparatorChar);

    private static SchemaBundle LoadSchemas()
    {
        var root = FindRepoRoot();
        var loaded = SchemaFiles
            .Select(schemaFile => JsonSchema.FromText(File.ReadAllText(Path.Combine(root, ToPlatformPath(schemaFile)))))
            .ToArray();

        return new SchemaBundle(loaded, loaded[1], loaded[3], loaded[4]);
    }

    private static string PackageFile(string relativePath) =>
        Path.Combine(FindRepoRoot(), ToPlatformPath($"{PackageRoot}/{relativePath}"));

    private static JsonObject LoadObject(string relativePath)
    {
        var fullPath = PackageFile(relativePath);
        Assert.True(File.Exists(fullPath), $"Definition file missing: {fullPath}");
        return JsonNode.Parse(File.ReadAllText(fullPath))!.AsObject();
    }

    private static string[] EntityFiles() =>
        Directory.GetFiles(PackageFile("entities"), "*.json").Select(f => Path.GetFileName(f)!).OrderBy(n => n, StringComparer.Ordinal).ToArray();

    private static string[] RelationshipFiles() =>
        Directory.GetFiles(PackageFile("relationships"), "*.json").Select(f => Path.GetFileName(f)!).OrderBy(n => n, StringComparer.Ordinal).ToArray();

    private static JsonObject? FindField(JsonObject entity, string fieldId) =>
        entity["content"]!["fields"]!.AsArray()
            .Select(f => f!.AsObject())
            .FirstOrDefault(f => f["field_id"]!.GetValue<string>() == fieldId);

    [Theory]
    [InlineData("application.json", "application")]
    [InlineData("entities/customer.json", "entity")]
    [InlineData("entities/product.json", "entity")]
    [InlineData("entities/sales-order.json", "entity")]
    [InlineData("entities/sales-order-item.json", "entity")]
    [InlineData("relationships/customer-orders.json", "relationship")]
    [InlineData("relationships/order-items.json", "relationship")]
    [InlineData("relationships/item-product.json", "relationship")]
    public void PackageFile_ShouldExistParseAndPassFormalSchema(string relativePath, string definitionType)
    {
        var fullPath = PackageFile(relativePath);
        Assert.True(File.Exists(fullPath), $"Definition file missing: {fullPath}");

        var text = File.ReadAllText(fullPath);
        var instance = JsonNode.Parse(text) ?? throw new InvalidOperationException($"Failed to parse {relativePath}.");

        var bundle = Schemas.Value;
        var schema = definitionType switch
        {
            "application" => bundle.Application,
            "entity" => bundle.Entity,
            "relationship" => bundle.Relationship,
            _ => throw new ArgumentOutOfRangeException(nameof(definitionType))
        };

        var options = new EvaluationOptions { OutputFormat = OutputFormat.List };
        foreach (var registered in bundle.All)
        {
            options.SchemaRegistry.Register(registered);
        }

        var result = schema.Evaluate(instance, options);
        Assert.True(result.IsValid, $"Schema validation failed for {relativePath}: {JsonSerializer.Serialize(result)}");

        var document = JsonSerializer.Deserialize<DefinitionDocument>(text)
            ?? throw new InvalidOperationException($"Failed to deserialize {relativePath}.");
        Assert.Equal(definitionType, document.DefinitionType);
        Assert.Equal("1.0.0", document.SchemaVersion);
        Assert.Equal("sales_demo", document.ApplicationId);
        Assert.Equal(1, document.DefinitionVersion);
    }

    [Fact]
    public void Application_ShouldReferenceExactlyAllEntityAndRelationshipFiles()
    {
        var application = LoadObject("application.json");
        Assert.Equal("sales_demo", application["definition_id"]!.GetValue<string>());
        Assert.Equal("sales_demo", application["application_id"]!.GetValue<string>());

        var content = application["content"]!.AsObject();
        Assert.Equal("sales_demo", content["code"]!.GetValue<string>());
        Assert.Equal("CNY", content["settings"]!["default_currency"]!.GetValue<string>());
        Assert.Equal("Asia/Shanghai", content["settings"]!["timezone"]!.GetValue<string>());
        Assert.Equal("zh-CN", content["settings"]!["default_language"]!.GetValue<string>());

        var references = content["definition_references"]!.AsObject();
        var referencedEntities = references["entities"]!.AsArray().Select(n => n!.GetValue<string>()).ToArray();
        var referencedRelationships = references["relationships"]!.AsArray().Select(n => n!.GetValue<string>()).ToArray();

        Assert.Equal(referencedEntities.Length, referencedEntities.Distinct(StringComparer.Ordinal).Count());
        Assert.Equal(referencedRelationships.Length, referencedRelationships.Distinct(StringComparer.Ordinal).Count());

        var entityIds = EntityFiles()
            .Select(file => LoadObject($"entities/{file}"))
            .Select(e => e["definition_id"]!.GetValue<string>())
            .ToArray();
        var relationshipIds = RelationshipFiles()
            .Select(file => LoadObject($"relationships/{file}"))
            .Select(r => r["definition_id"]!.GetValue<string>())
            .ToArray();

        Assert.Equal(entityIds.OrderBy(id => id, StringComparer.Ordinal), referencedEntities.OrderBy(id => id, StringComparer.Ordinal));
        Assert.Equal(relationshipIds.OrderBy(id => id, StringComparer.Ordinal), referencedRelationships.OrderBy(id => id, StringComparer.Ordinal));

        Assert.Equal(4, entityIds.Length);
        Assert.Equal(3, relationshipIds.Length);
    }

    [Fact]
    public void Definitions_ShouldHaveUniqueIdsAndCodes_AndCompleteMetadata()
    {
        var entityFiles = EntityFiles();
        var relationshipFiles = RelationshipFiles();

        Assert.Equal(4, entityFiles.Length);
        Assert.Equal(3, relationshipFiles.Length);

        var allDefinitionIds = new List<string> { "sales_demo" };
        var entityCodes = new List<string>();

        foreach (var file in entityFiles)
        {
            var entity = LoadObject($"entities/{file}");
            allDefinitionIds.Add(entity["definition_id"]!.GetValue<string>());
            Assert.False(string.IsNullOrWhiteSpace(entity["description"]?.GetValue<string>()), $"Entity {file} missing description.");

            var content = entity["content"]!.AsObject();
            entityCodes.Add(content["code"]!.GetValue<string>());
            Assert.Equal("uuid", content["identity"]!["strategy"]!.GetValue<string>());
            Assert.NotNull(content["storage"]);
            Assert.NotNull(content["system_fields"]);

            var systemFields = content["system_fields"]!.AsObject();
            foreach (var systemField in new[] { "owner_department_id", "owner_user_id", "created_by", "created_at", "modified_by", "modified_at", "version" })
            {
                Assert.True(systemFields[systemField]?.GetValue<bool>() == true, $"Entity {file} missing system field {systemField}.");
            }

            var fields = content["fields"]!.AsArray().Select(f => f!.AsObject()).ToArray();
            Assert.NotEmpty(fields);

            var fieldIds = fields.Select(f => f["field_id"]!.GetValue<string>()).ToArray();
            Assert.Equal(fieldIds.Length, fieldIds.Distinct(StringComparer.Ordinal).Count());

            foreach (var field in fields)
            {
                var fieldId = field["field_id"]!.GetValue<string>();
                Assert.False(DefinitionContractConstants.SystemFieldNames.Contains(fieldId), $"Field {fieldId} overrides a system field.");
                Assert.False(string.IsNullOrWhiteSpace(field["description"]?.GetValue<string>()), $"Field {fieldId} in {file} missing description.");
                Assert.NotNull(field["storage_hint"]);
            }
        }

        foreach (var file in relationshipFiles)
        {
            var relationship = LoadObject($"relationships/{file}");
            allDefinitionIds.Add(relationship["definition_id"]!.GetValue<string>());
            Assert.False(string.IsNullOrWhiteSpace(relationship["description"]?.GetValue<string>()), $"Relationship {file} missing description.");
        }

        Assert.Equal(entityCodes.Count, entityCodes.Distinct(StringComparer.Ordinal).Count());
        Assert.Equal(allDefinitionIds.Count, allDefinitionIds.Distinct(StringComparer.Ordinal).Count());
    }

    [Fact]
    public void ReferenceFields_ShouldResolveToExistingEntities()
    {
        var entityIds = EntityFiles()
            .Select(file => LoadObject($"entities/{file}"))
            .ToDictionary(e => e["definition_id"]!.GetValue<string>(), e => e, StringComparer.Ordinal);

        foreach (var (entityId, entity) in entityIds)
        {
            foreach (var field in entity["content"]!["fields"]!.AsArray().Select(f => f!.AsObject()))
            {
                if (field["type"]!.GetValue<string>() != "reference")
                {
                    continue;
                }

                var targetEntityId = field["type_config"]!["target_entity_id"]!.GetValue<string>();
                Assert.True(
                    entityIds.ContainsKey(targetEntityId),
                    $"Field {entityId}.{field["field_id"]} references missing entity {targetEntityId}.");
            }
        }
    }

    [Fact]
    public void Relationships_ShouldResolveEntitiesFieldsAndMappingDirection()
    {
        var entities = EntityFiles()
            .Select(file => LoadObject($"entities/{file}"))
            .ToDictionary(e => e["definition_id"]!.GetValue<string>(), e => e, StringComparer.Ordinal);

        foreach (var file in RelationshipFiles())
        {
            var relationship = LoadObject($"relationships/{file}");
            var content = relationship["content"]!.AsObject();

            var relationshipType = content["relationship_type"]!.GetValue<string>();
            var sourceEntityId = content["source"]!["entity_id"]!.GetValue<string>();
            var targetEntityId = content["target"]!["entity_id"]!.GetValue<string>();
            var targetFieldId = content["mapping"]!["target_field_id"]!.GetValue<string>();
            var sourceKey = content["mapping"]!["source_key"]!.GetValue<string>();
            var ownership = content["ownership"]!.GetValue<string>();
            var deletePolicy = content["lifecycle"]!["delete_policy"]!.GetValue<string>();

            Assert.True(entities.ContainsKey(sourceEntityId), $"{file}: source entity {sourceEntityId} not found.");
            Assert.True(entities.ContainsKey(targetEntityId), $"{file}: target entity {targetEntityId} not found.");
            Assert.Equal("id", sourceKey);

            var targetField = FindField(entities[targetEntityId], targetFieldId);
            Assert.True(targetField is not null, $"{file}: target field {targetFieldId} not found on {targetEntityId}.");
            Assert.Equal("reference", targetField!["type"]!.GetValue<string>());
            Assert.Equal(sourceEntityId, targetField["type_config"]!["target_entity_id"]!.GetValue<string>());

            if (ownership == "aggregate_child")
            {
                Assert.Equal("cascade", deletePolicy);
            }
            else
            {
                Assert.Equal("restrict", deletePolicy);
            }
        }
    }

    [Fact]
    public void Relationships_ShouldMatchExpectedSalesDemoStructure()
    {
        var customerOrders = LoadObject("relationships/customer-orders.json")["content"]!.AsObject();
        Assert.Equal("customer_orders", LoadObject("relationships/customer-orders.json")["definition_id"]!.GetValue<string>());
        Assert.Equal("one_to_many", customerOrders["relationship_type"]!.GetValue<string>());
        Assert.Equal("customer", customerOrders["source"]!["entity_id"]!.GetValue<string>());
        Assert.Equal("sales_order", customerOrders["target"]!["entity_id"]!.GetValue<string>());
        Assert.Equal("customer_id", customerOrders["mapping"]!["target_field_id"]!.GetValue<string>());
        Assert.Equal("independent", customerOrders["ownership"]!.GetValue<string>());
        Assert.Equal("restrict", customerOrders["lifecycle"]!["delete_policy"]!.GetValue<string>());

        var orderItemsRoot = LoadObject("relationships/order-items.json");
        var orderItems = orderItemsRoot["content"]!.AsObject();
        Assert.Equal("order_items", orderItemsRoot["definition_id"]!.GetValue<string>());
        Assert.Equal("one_to_many", orderItems["relationship_type"]!.GetValue<string>());
        Assert.Equal("sales_order", orderItems["source"]!["entity_id"]!.GetValue<string>());
        Assert.Equal("sales_order_item", orderItems["target"]!["entity_id"]!.GetValue<string>());
        Assert.Equal("sales_order_id", orderItems["mapping"]!["target_field_id"]!.GetValue<string>());
        Assert.Equal("aggregate_child", orderItems["ownership"]!.GetValue<string>());
        Assert.Equal("cascade", orderItems["lifecycle"]!["delete_policy"]!.GetValue<string>());

        var itemProductRoot = LoadObject("relationships/item-product.json");
        var itemProduct = itemProductRoot["content"]!.AsObject();
        Assert.Equal("item_product", itemProductRoot["definition_id"]!.GetValue<string>());
        Assert.Equal("one_to_many", itemProduct["relationship_type"]!.GetValue<string>());
        Assert.Equal("product", itemProduct["source"]!["entity_id"]!.GetValue<string>());
        Assert.Equal("sales_order_item", itemProduct["target"]!["entity_id"]!.GetValue<string>());
        Assert.Equal("product_id", itemProduct["mapping"]!["target_field_id"]!.GetValue<string>());
        Assert.Equal("independent", itemProduct["ownership"]!.GetValue<string>());
        Assert.Equal("restrict", itemProduct["lifecycle"]!["delete_policy"]!.GetValue<string>());
    }

    [Fact]
    public void MoneyFields_ShouldUseStrictTypeConfig_AndCalculatedFieldsRemainReadonlyWithoutExpression()
    {
        var salesOrder = LoadObject("entities/sales-order.json");
        var totalAmount = FindField(salesOrder, "total_amount")
            ?? throw new InvalidOperationException("sales_order.total_amount not found.");
        Assert.True(totalAmount["readonly"]!.GetValue<bool>());
        Assert.Equal(new[] { "currency", "precision", "rounding", "scale" }, totalAmount["type_config"]!.AsObject().Select(p => p.Key).OrderBy(k => k, StringComparer.Ordinal).ToArray());

        var salesOrderItem = LoadObject("entities/sales-order-item.json");
        var itemAmount = FindField(salesOrderItem, "item_amount")
            ?? throw new InvalidOperationException("sales_order_item.item_amount not found.");
        Assert.True(itemAmount["readonly"]!.GetValue<bool>());
        Assert.Equal(new[] { "currency", "precision", "rounding", "scale" }, itemAmount["type_config"]!.AsObject().Select(p => p.Key).OrderBy(k => k, StringComparer.Ordinal).ToArray());

        var quantity = FindField(salesOrderItem, "quantity")
            ?? throw new InvalidOperationException("sales_order_item.quantity not found.");
        Assert.Equal(18, quantity["type_config"]!["precision"]!.GetValue<int>());
        Assert.Equal(4, quantity["type_config"]!["scale"]!.GetValue<int>());
        Assert.Equal("件", quantity["type_config"]!["unit"]!.GetValue<string>());

        var discount = FindField(salesOrderItem, "discount")
            ?? throw new InvalidOperationException("sales_order_item.discount not found.");
        Assert.Equal(8, discount["type_config"]!["precision"]!.GetValue<int>());
        Assert.Equal(4, discount["type_config"]!["scale"]!.GetValue<int>());
    }

    private sealed record SchemaBundle(
        IReadOnlyList<JsonSchema> All,
        JsonSchema Application,
        JsonSchema Entity,
        JsonSchema Relationship);
}
