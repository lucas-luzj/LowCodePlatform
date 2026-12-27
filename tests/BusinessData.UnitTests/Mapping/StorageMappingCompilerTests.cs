using System.Text.Json;
using System.Text.Json.Nodes;
using Json.Schema;
using LowCodePlatform.BusinessData.Application.Mapping;
using LowCodePlatform.BusinessData.Contracts;
using LowCodePlatform.Definition.Contracts;
using Xunit;

namespace LowCodePlatform.BusinessData.UnitTests.Mapping;

public sealed class StorageMappingCompilerTests
{
    private static readonly StorageMappingCompiler Compiler = new();

    [Theory]
    [InlineData("customer", 4, "customer_orders")]
    [InlineData("product", 4, "item_product")]
    [InlineData("sales_order", 5, "customer_orders,order_items")]
    [InlineData("sales_order_item", 6, "item_product,order_items")]
    public void Compile_SalesDemoEntities_SucceedsWithExpectedStructure(
        string entityCode,
        int expectedFieldCount,
        string expectedRelationshipCodesCsv)
    {
        var expectedRelationshipCodes = expectedRelationshipCodesCsv.Split(',');
        var context = SalesDemoMappingFixture.CreateContext(entityCode);

        var result = Compiler.Compile(context);

        Assert.True(result.Succeeded, string.Join("; ", result.Diagnostics.Select(diagnostic => diagnostic.Message)));
        Assert.Empty(result.Diagnostics);
        Assert.NotNull(result.Mapping);

        var mapping = result.Mapping!;
        Assert.Equal(entityCode, mapping.EntityCode);
        Assert.Equal(context.ApplicationDbId, mapping.ApplicationId);
        Assert.Equal(context.EntityDbId, mapping.EntityId);
        Assert.Equal(context.MappingId, mapping.MappingId);
        Assert.Equal(1, mapping.MappingVersion);
        Assert.Equal(1, mapping.DefinitionVersion);
        Assert.Equal(BusinessDataContractConstants.MappingSchemaVersion, mapping.MappingSchemaVersion);
        Assert.Equal(BusinessDataContractConstants.CompilerVersion, mapping.CompilerVersion);
        Assert.Equal(BusinessDataContractConstants.StorageModelSharedRecordTable, mapping.StorageModel);
        Assert.Equal(BusinessDataContractConstants.RecordTableId, mapping.RecordTableId);
        Assert.Equal(StorageMappingStatus.Active, mapping.Status);
        Assert.True(mapping.Compatibility.Readable);
        Assert.True(mapping.Compatibility.Writable);
        Assert.Empty(mapping.Compatibility.BreakingChanges);
        Assert.Equal(expectedFieldCount, mapping.Fields.Count);
        Assert.Matches("^sha256:[0-9a-f]{64}$", mapping.MappingHash);

        Assert.Equal(
            expectedRelationshipCodes.OrderBy(code => code, StringComparer.Ordinal),
            mapping.Relationships.Select(relationship => relationship.RelationshipCode).ToArray());

        foreach (var field in mapping.Fields.Values)
        {
            Assert.Equal([field.FieldId], field.JsonPath);
        }
    }

    [Fact]
    public void Compile_SalesOrder_ExtractsReferenceEntitiesAndIndexes()
    {
        var result = Compiler.Compile(SalesDemoMappingFixture.CreateContext("sales_order"));

        var mapping = Assert.IsType<StorageMapping>(result.Mapping);
        Assert.Equal("customer", mapping.Fields["customer_id"].ReferenceEntityId);
        Assert.Null(mapping.Fields["order_no"].ReferenceEntityId);
        Assert.True(mapping.Fields["order_no"].Unique);
        Assert.Equal(FieldStorageStrategy.IndexedProjection, mapping.Fields["order_no"].Strategy);
        Assert.Equal(FieldStorageStrategy.Jsonb, mapping.Fields["order_date"].Strategy);
        Assert.True(mapping.Fields["total_amount"].Readonly);
        Assert.False(mapping.Fields["order_no"].Nullable);
        Assert.True(mapping.Fields["order_date"].Required);

        Assert.Equal(
            ["ix_sales_order_order_no", "ix_sales_order_customer_id"],
            mapping.Indexes.Select(index => index.IndexKey).ToArray());
        var orderNoIndex = mapping.Indexes.Single(index => index.IndexKey == "ix_sales_order_order_no");
        Assert.True(orderNoIndex.Unique);
        Assert.Equal("btree", orderNoIndex.IndexType);
        Assert.Equal("entity", orderNoIndex.Scope);
        Assert.Equal(["order_no"], orderNoIndex.Fields);
        var customerIndex = mapping.Indexes.Single(index => index.IndexKey == "ix_sales_order_customer_id");
        Assert.False(customerIndex.Unique);
    }

    [Fact]
    public void Compile_SalesOrderItem_RelationshipMappingsKeepTargetFieldId()
    {
        var result = Compiler.Compile(SalesDemoMappingFixture.CreateContext("sales_order_item"));

        var mapping = Assert.IsType<StorageMapping>(result.Mapping);
        var orderItems = mapping.Relationships.Single(item => item.RelationshipCode == "order_items");
        Assert.Equal("one_to_many", orderItems.RelationshipType);
        Assert.Equal(RelationshipStorageStrategy.ReferenceField, orderItems.Strategy);
        Assert.Equal("sales_order_id", orderItems.TargetFieldId);
        Assert.Equal("aggregate_child", orderItems.Ownership);
        Assert.Equal("cascade", orderItems.DeletePolicy);
        Assert.Equal("sales_order", orderItems.SourceEntityCode);
        Assert.Equal("sales_order_item", orderItems.TargetEntityCode);

        var itemProduct = mapping.Relationships.Single(item => item.RelationshipCode == "item_product");
        Assert.Equal(RelationshipStorageStrategy.ReferenceField, itemProduct.Strategy);
        Assert.Equal("product_id", itemProduct.TargetFieldId);
        Assert.Equal("independent", itemProduct.Ownership);
        Assert.Equal("restrict", itemProduct.DeletePolicy);

        Assert.Equal("sales_order", mapping.Fields["sales_order_id"].ReferenceEntityId);
        Assert.Equal("product", mapping.Fields["product_id"].ReferenceEntityId);
        Assert.Equal("quantity", mapping.Fields["quantity"].LogicalType);
        Assert.Equal("decimal", mapping.Fields["discount"].LogicalType);
        Assert.True(mapping.Fields["item_amount"].Readonly);
    }

    [Theory]
    [InlineData("customer")]
    [InlineData("product")]
    [InlineData("sales_order")]
    [InlineData("sales_order_item")]
    public void Compile_SalesDemoMappings_ValidateAgainstStorageMappingSchema(string entityCode)
    {
        var result = Compiler.Compile(SalesDemoMappingFixture.CreateContext(entityCode));
        Assert.True(result.Succeeded);
        Assert.NotNull(result.Mapping);

        var schema = JsonSchema.FromText(File.ReadAllText(SalesDemoMappingFixture.StorageMappingSchemaPath));
        var options = CreateOfflineOptions(schema);
        var instance = JsonSerializer.SerializeToElement(result.Mapping!);

        var evaluation = schema.Evaluate(instance, options);
        Assert.True(evaluation.IsValid, $"Compiled mapping for '{entityCode}' failed storage-mapping.schema.json.");
    }

    [Fact]
    public void Compile_SchemaValidation_RejectsTamperedMappings()
    {
        var result = Compiler.Compile(SalesDemoMappingFixture.CreateContext("customer"));
        var schema = JsonSchema.FromText(File.ReadAllText(SalesDemoMappingFixture.StorageMappingSchemaPath));
        var options = CreateOfflineOptions(schema);
        var valid = JsonSerializer.SerializeToElement(result.Mapping!);

        var extraProperty = JsonNode.Parse(valid.GetRawText())!.AsObject();
        extraProperty["unexpected"] = true;
        Assert.False(schema.Evaluate(JsonSerializer.SerializeToElement(extraProperty), options).IsValid);

        var badHash = JsonNode.Parse(valid.GetRawText())!.AsObject();
        badHash["mapping_hash"] = "not-a-hash";
        Assert.False(schema.Evaluate(JsonSerializer.SerializeToElement(badHash), options).IsValid);

        var badStrategy = JsonNode.Parse(valid.GetRawText())!.AsObject();
        badStrategy["fields"]!["name"]!["strategy"] = "system_column";
        Assert.False(schema.Evaluate(JsonSerializer.SerializeToElement(badStrategy), options).IsValid);
    }

    [Fact]
    public void Compile_SameInputTwice_ProducesIdenticalMappingHash()
    {
        var first = Compiler.Compile(SalesDemoMappingFixture.CreateContext("sales_order_item"));
        var second = Compiler.Compile(SalesDemoMappingFixture.CreateContext("sales_order_item"));

        Assert.True(first.Succeeded);
        Assert.True(second.Succeeded);
        Assert.Equal(first.Mapping!.MappingHash, second.Mapping!.MappingHash);
        Assert.Equal(
            JsonSerializer.Serialize(first.Mapping),
            JsonSerializer.Serialize(second.Mapping));
    }

    [Fact]
    public void Compile_RelationshipInputOrder_DoesNotChangeMappingHash()
    {
        var relationships = SalesDemoMappingFixture.LoadRelationships();
        var forward = Compiler.Compile(SalesDemoMappingFixture.CreateContext(
            "sales_order_item",
            relationships.OrderBy(record => record.DefinitionId, StringComparer.Ordinal).ToList()));
        var reversed = Compiler.Compile(SalesDemoMappingFixture.CreateContext(
            "sales_order_item",
            relationships.OrderByDescending(record => record.DefinitionId, StringComparer.Ordinal).ToList()));

        Assert.True(forward.Succeeded);
        Assert.True(reversed.Succeeded);
        Assert.Equal(forward.Mapping!.MappingHash, reversed.Mapping!.MappingHash);
        Assert.Equal(
            forward.Mapping.Relationships.Select(item => item.RelationshipCode),
            reversed.Mapping.Relationships.Select(item => item.RelationshipCode));
    }

    [Fact]
    public void Compile_DifferentCompilerVersion_ChangesMappingHash()
    {
        var baseline = Compiler.Compile(SalesDemoMappingFixture.CreateContext("customer"));
        var context = SalesDemoMappingFixture.CreateContext("customer");
        var changedVersion = Compiler.Compile(context with { CompilerVersion = "2.0.0" });

        Assert.True(baseline.Succeeded);
        Assert.True(changedVersion.Succeeded);
        Assert.NotEqual(baseline.Mapping!.MappingHash, changedVersion.Mapping!.MappingHash);
    }

    [Fact]
    public void Compile_UnknownFieldType_ReturnsFieldTypeUnknown()
    {
        var context = SalesDemoMappingFixture.CreateContextForEntityJson(
            "customer",
            """
            {
              "fields": [
                { "field_id": "mystery", "type": "bogus", "required": true }
              ]
            }
            """);

        var result = Compiler.Compile(context);

        Assert.False(result.Succeeded);
        Assert.Null(result.Mapping);
        var diagnostic = Assert.Single(result.Diagnostics);
        Assert.Equal(DiagnosticCode.FieldTypeUnknown, diagnostic.Code);
        Assert.Equal(DiagnosticSeverity.Error, diagnostic.Severity);
        Assert.Equal("customer", diagnostic.DefinitionId);
        Assert.Equal("content.fields[0].type", diagnostic.Path);
    }

    [Theory]
    [InlineData("created_by")]
    [InlineData("id")]
    [InlineData("version")]
    public void Compile_SystemFieldDeclaredAsDynamicField_ReturnsFieldSystemNameConflict(string systemFieldName)
    {
        var context = SalesDemoMappingFixture.CreateContextForEntityJson(
            "customer",
            $$"""
            {
              "fields": [
                { "field_id": "{{systemFieldName}}", "type": "string", "required": false }
              ]
            }
            """);

        var result = Compiler.Compile(context);

        Assert.False(result.Succeeded);
        var diagnostic = Assert.Single(result.Diagnostics);
        Assert.Equal(DiagnosticCode.FieldSystemNameConflict, diagnostic.Code);
        Assert.Equal("content.fields[0].field_id", diagnostic.Path);
    }

    [Theory]
    [InlineData("system_column")]
    [InlineData("relation_table")]
    public void Compile_IllegalStorageStrategyForDynamicField_ReturnsStorageMappingInvalid(string strategy)
    {
        var context = SalesDemoMappingFixture.CreateContextForEntityJson(
            "customer",
            $$"""
            {
              "fields": [
                {
                  "field_id": "name",
                  "type": "string",
                  "required": true,
                  "storage_hint": { "strategy": "{{strategy}}" }
                }
              ]
            }
            """);

        var result = Compiler.Compile(context);

        Assert.False(result.Succeeded);
        var diagnostic = Assert.Single(result.Diagnostics);
        Assert.Equal(BusinessDataErrorCodes.StorageMappingInvalid, diagnostic.Code);
        Assert.Equal("content.fields[0].storage_hint.strategy", diagnostic.Path);
    }

    [Fact]
    public void Compile_DuplicateFieldId_ReturnsStorageMappingInvalid()
    {
        var context = SalesDemoMappingFixture.CreateContextForEntityJson(
            "customer",
            """
            {
              "fields": [
                { "field_id": "name", "type": "string", "required": true },
                { "field_id": "name", "type": "string", "required": false }
              ]
            }
            """);

        var result = Compiler.Compile(context);

        Assert.False(result.Succeeded);
        var diagnostic = Assert.Single(result.Diagnostics);
        Assert.Equal(BusinessDataErrorCodes.StorageMappingInvalid, diagnostic.Code);
        Assert.Equal("content.fields[1].field_id", diagnostic.Path);
    }

    [Fact]
    public void Compile_TooManyIndexes_ExceedsIndexBudget()
    {
        var fields = string.Join(
            ",\n",
            Enumerable.Range(1, BusinessDataContractConstants.MaxIndexesPerEntity + 1)
                .Select(index => $$"""{ "field_id": "field_{{index}}", "type": "string", "required": false, "storage_hint": { "strategy": "indexed_projection", "index": true } }"""));
        var context = SalesDemoMappingFixture.CreateContextForEntityJson(
            "customer",
            $$"""{ "fields": [ {{fields}} ] }""");

        var result = Compiler.Compile(context);

        Assert.False(result.Succeeded);
        Assert.Contains(
            result.Diagnostics,
            diagnostic => diagnostic.Code == BusinessDataErrorCodes.StorageMappingInvalid
                && diagnostic.Message.Contains("maximum", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void Compile_TooManyUniqueIndexes_ExceedsUniqueIndexBudget()
    {
        var fields = string.Join(
            ",\n",
            Enumerable.Range(1, BusinessDataContractConstants.MaxUniqueIndexesPerEntity + 1)
                .Select(index => $$"""{ "field_id": "field_{{index}}", "type": "string", "required": false, "unique": true }"""));
        var context = SalesDemoMappingFixture.CreateContextForEntityJson(
            "customer",
            $$"""{ "fields": [ {{fields}} ] }""");

        var result = Compiler.Compile(context);

        Assert.False(result.Succeeded);
        Assert.Contains(
            result.Diagnostics,
            diagnostic => diagnostic.Code == BusinessDataErrorCodes.StorageMappingInvalid
                && diagnostic.Message.Contains("unique", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void Compile_NullableResolution_FollowsConstraintsOrRequiredFlag()
    {
        var context = SalesDemoMappingFixture.CreateContextForEntityJson(
            "customer",
            """
            {
              "fields": [
                { "field_id": "required_no_nullable", "type": "string", "required": true },
                { "field_id": "optional_default_nullable", "type": "string", "required": false },
                { "field_id": "required_but_nullable", "type": "string", "required": true, "constraints": { "nullable": true } },
                { "field_id": "optional_but_not_nullable", "type": "string", "required": false, "constraints": { "nullable": false } }
              ]
            }
            """);

        var result = Compiler.Compile(context);

        var mapping = Assert.IsType<StorageMapping>(result.Mapping);
        Assert.False(mapping.Fields["required_no_nullable"].Nullable);
        Assert.True(mapping.Fields["optional_default_nullable"].Nullable);
        Assert.True(mapping.Fields["required_but_nullable"].Nullable);
        Assert.False(mapping.Fields["optional_but_not_nullable"].Nullable);
    }

    [Fact]
    public void Compile_RelationshipWithoutLifecycle_DefaultsDeletePolicyToRestrict()
    {
        var context = SalesDemoMappingFixture.CreateContextForRelationshipJson(
            "sales_order",
            "customer_orders",
            """
            {
              "relationship_type": "one_to_many",
              "source": { "entity_id": "customer" },
              "target": { "entity_id": "sales_order" },
              "mapping": { "source_key": "id", "target_field_id": "customer_id" },
              "ownership": "independent"
            }
            """);

        var result = Compiler.Compile(context);

        var mapping = Assert.IsType<StorageMapping>(result.Mapping);
        var relationship = Assert.Single(mapping.Relationships);
        Assert.Equal("restrict", relationship.DeletePolicy);
        Assert.Equal(RelationshipStorageStrategy.ReferenceField, relationship.Strategy);
        Assert.Equal("customer_id", relationship.TargetFieldId);
    }

    [Fact]
    public void Compile_ManyToManyRelationship_UsesRelationTableAndNullTargetField()
    {
        var context = SalesDemoMappingFixture.CreateContextForRelationshipJson(
            "sales_order",
            "order_tags",
            """
            {
              "relationship_type": "many_to_many",
              "source": { "entity_id": "sales_order" },
              "target": { "entity_id": "customer" },
              "mapping": { "source_key": "id", "target_field_id": "customer_id" },
              "ownership": "independent",
              "lifecycle": { "delete_policy": "cascade" }
            }
            """);

        var result = Compiler.Compile(context);

        var mapping = Assert.IsType<StorageMapping>(result.Mapping);
        var relationship = Assert.Single(mapping.Relationships);
        Assert.Equal(RelationshipStorageStrategy.RelationTable, relationship.Strategy);
        Assert.Null(relationship.TargetFieldId);
        Assert.Equal("cascade", relationship.DeletePolicy);
    }

    [Fact]
    public void Compile_UnrelatedRelationship_IsExcludedFromEntityMapping()
    {
        var unrelated = SalesDemoMappingFixture.CreateRecord(
            "customer_orders",
            DefinitionContractConstants.TypeRelationship,
            """
            {
              "definition_id": "customer_orders",
              "definition_type": "relationship",
              "schema_version": "1.0.0",
              "definition_version": 1,
              "application_id": "sales_demo",
              "name": "customer_orders",
              "content": {
                "relationship_type": "one_to_many",
                "source": { "entity_id": "customer" },
                "target": { "entity_id": "sales_order" },
                "mapping": { "source_key": "id", "target_field_id": "customer_id" },
                "ownership": "independent",
                "lifecycle": { "delete_policy": "restrict" }
              }
            }
            """,
            Guid.Parse("cccccccc-0000-0000-0000-000000000002"));

        var context = SalesDemoMappingFixture.CreateContextForEntityJson(
            "product",
            """{"fields":[{"field_id":"name","type":"string","required":true}]}""",
            [unrelated]);

        var result = Compiler.Compile(context);

        var mapping = Assert.IsType<StorageMapping>(result.Mapping);
        Assert.Empty(mapping.Relationships);
    }

    [Fact]
    public void Compile_ReferenceField_ExtractsTargetEntityIdAndRejectsMissingTypeConfigGracefully()
    {
        var context = SalesDemoMappingFixture.CreateContextForEntityJson(
            "sales_order",
            """
            {
              "fields": [
                {
                  "field_id": "customer_id",
                  "type": "reference",
                  "required": true,
                  "type_config": { "target_entity_id": "customer" }
                },
                {
                  "field_id": "dangling_id",
                  "type": "reference",
                  "required": false
                }
              ]
            }
            """);

        var result = Compiler.Compile(context);

        Assert.True(result.Succeeded);
        Assert.Equal("customer", result.Mapping!.Fields["customer_id"].ReferenceEntityId);
        Assert.Null(result.Mapping.Fields["dangling_id"].ReferenceEntityId);
    }

    private static EvaluationOptions CreateOfflineOptions(JsonSchema schema)
    {
        var options = new EvaluationOptions
        {
            OutputFormat = OutputFormat.List,
            RequireFormatValidation = false,
            ValidateAgainstMetaSchema = false
        };
        options.SchemaRegistry.Fetch = static uri =>
            throw new InvalidOperationException($"Offline schema resolution failed for '{uri}'.");
        options.SchemaRegistry.Register(schema);
        return options;
    }
}
