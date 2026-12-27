using LowCodePlatform.BusinessData.Application.Mapping;
using LowCodePlatform.BusinessData.Contracts;
using LowCodePlatform.BusinessData.Domain.Storage;
using Xunit;

namespace LowCodePlatform.BusinessData.UnitTests.Mapping;

public sealed class StorageMappingCompatibilityCheckerTests
{
    private static readonly StorageMappingCompiler Compiler = new();

    private static StorageMapping Compile(string entityCode) =>
        Compiler.Compile(SalesDemoMappingFixture.CreateContext(entityCode)).Mapping
        ?? throw new InvalidOperationException($"Compilation failed for '{entityCode}'.");

    private static Dictionary<string, FieldStorageMapping> CopyFields(StorageMapping mapping) =>
        mapping.Fields.ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal);

    [Fact]
    public void Check_AddedOptionalField_IsCompatible()
    {
        var previous = Compile("customer");
        var fields = CopyFields(previous);
        fields["remark"] = new FieldStorageMapping(
            FieldId: "remark",
            LogicalType: "string",
            Strategy: FieldStorageStrategy.Jsonb,
            JsonPath: ["remark"],
            Required: false,
            Nullable: true,
            Readonly: false,
            Unique: false);

        var compatibility = StorageMappingCompatibilityChecker.Check(previous, previous with { Fields = fields });

        Assert.True(compatibility.Readable);
        Assert.True(compatibility.Writable);
        Assert.Empty(compatibility.BreakingChanges);
    }

    [Fact]
    public void Check_AddedRequiredField_IsBreaking()
    {
        var previous = Compile("customer");
        var fields = CopyFields(previous);
        fields["mandatory_code"] = new FieldStorageMapping(
            FieldId: "mandatory_code",
            LogicalType: "string",
            Strategy: FieldStorageStrategy.Jsonb,
            JsonPath: ["mandatory_code"],
            Required: true,
            Nullable: false,
            Readonly: false,
            Unique: false);

        var compatibility = StorageMappingCompatibilityChecker.Check(previous, previous with { Fields = fields });

        Assert.False(compatibility.Readable);
        Assert.False(compatibility.Writable);
        Assert.Contains("field_added_required:mandatory_code", compatibility.BreakingChanges);
    }

    [Fact]
    public void Check_RemovedField_IsBreaking()
    {
        var previous = Compile("customer");
        var fields = CopyFields(previous);
        fields.Remove("address");

        var compatibility = StorageMappingCompatibilityChecker.Check(previous, previous with { Fields = fields });

        Assert.False(compatibility.Readable);
        Assert.Contains("field_removed:address", compatibility.BreakingChanges);
    }

    [Fact]
    public void Check_LogicalTypeChange_IsBreaking()
    {
        var previous = Compile("customer");
        var fields = CopyFields(previous);
        fields["name"] = fields["name"] with { LogicalType = "integer" };

        var compatibility = StorageMappingCompatibilityChecker.Check(previous, previous with { Fields = fields });

        Assert.False(compatibility.Writable);
        Assert.Contains("field_logical_type_changed:name", compatibility.BreakingChanges);
    }

    [Fact]
    public void Check_ReferenceEntityChange_IsBreaking()
    {
        var previous = Compile("sales_order");
        var fields = CopyFields(previous);
        fields["customer_id"] = fields["customer_id"] with { ReferenceEntityId = "product" };

        var compatibility = StorageMappingCompatibilityChecker.Check(previous, previous with { Fields = fields });

        Assert.False(compatibility.Readable);
        Assert.Contains("field_reference_entity_changed:customer_id", compatibility.BreakingChanges);
    }

    [Fact]
    public void Check_StrategyChange_IsBreaking()
    {
        var previous = Compile("sales_order");
        var fields = CopyFields(previous);
        fields["order_no"] = fields["order_no"] with { Strategy = FieldStorageStrategy.Jsonb };

        var compatibility = StorageMappingCompatibilityChecker.Check(previous, previous with { Fields = fields });

        Assert.False(compatibility.Writable);
        Assert.Contains("field_strategy_changed:order_no", compatibility.BreakingChanges);
    }

    [Fact]
    public void Check_UniqueChange_IsBreaking()
    {
        var previous = Compile("customer");
        var fields = CopyFields(previous);
        fields["name"] = fields["name"] with { Unique = true };

        var compatibility = StorageMappingCompatibilityChecker.Check(previous, previous with { Fields = fields });

        Assert.False(compatibility.Readable);
        Assert.Contains("field_unique_changed:name", compatibility.BreakingChanges);
    }

    [Fact]
    public void Check_NullableTightened_IsBreaking()
    {
        var previous = Compile("customer");
        Assert.True(previous.Fields["address"].Nullable);
        var fields = CopyFields(previous);
        fields["address"] = fields["address"] with { Nullable = false };

        var compatibility = StorageMappingCompatibilityChecker.Check(previous, previous with { Fields = fields });

        Assert.False(compatibility.Readable);
        Assert.Contains("field_nullable_tightened:address", compatibility.BreakingChanges);
    }

    [Fact]
    public void Check_NullableRelaxed_IsCompatible()
    {
        var previous = Compile("customer");
        var fields = CopyFields(previous);
        fields["name"] = fields["name"] with { Nullable = true };

        var compatibility = StorageMappingCompatibilityChecker.Check(previous, previous with { Fields = fields });

        Assert.True(compatibility.Readable);
        Assert.True(compatibility.Writable);
        Assert.Empty(compatibility.BreakingChanges);
    }

    [Fact]
    public void Check_RelationshipCardinalityAndStrategyChange_IsBreaking()
    {
        var previous = Compile("sales_order_item");
        var relationships = previous.Relationships
            .Select(item => item.RelationshipCode == "order_items"
                ? item with { RelationshipType = "one_to_one", Strategy = RelationshipStorageStrategy.RelationTable }
                : item)
            .ToList();

        var compatibility = StorageMappingCompatibilityChecker.Check(previous, previous with { Relationships = relationships });

        Assert.False(compatibility.Writable);
        Assert.Contains("relationship_type_changed:order_items", compatibility.BreakingChanges);
        Assert.Contains("relationship_strategy_changed:order_items", compatibility.BreakingChanges);
    }

    [Fact]
    public void Check_RelationshipTargetFieldChangeAndRemoval_IsBreaking()
    {
        var previous = Compile("sales_order_item");
        var relationships = previous.Relationships
            .Where(item => item.RelationshipCode != "item_product")
            .Select(item => item.RelationshipCode == "order_items"
                ? item with { TargetFieldId = "product_id" }
                : item)
            .ToList();

        var compatibility = StorageMappingCompatibilityChecker.Check(previous, previous with { Relationships = relationships });

        Assert.False(compatibility.Readable);
        Assert.Contains("relationship_removed:item_product", compatibility.BreakingChanges);
        Assert.Contains("relationship_target_field_changed:order_items", compatibility.BreakingChanges);
    }
}
