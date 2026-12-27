using System.Text.Json;
using LowCodePlatform.Definition.Domain.FieldTypes;
using Xunit;

namespace LowCodePlatform.Definition.UnitTests.FieldTypes;

public sealed class FieldTypeRegistryTests
{
    private static readonly string[] ImplementedTypeIds =
    [
        "string", "integer", "decimal", "boolean", "date", "datetime", "uuid",
        "enum", "money", "quantity", "reference", "phone", "email"
    ];

    private static readonly string[] DefinedOnlyTypeIds = ["file", "array", "object"];

    private static readonly string[] AllTypeIds = [.. ImplementedTypeIds, .. DefinedOnlyTypeIds];

    [Fact]
    public void DefaultRegistry_RegistersAllSixteenTypes()
    {
        var registry = DefaultFieldTypeRegistry.Create();

        Assert.Equal(16, registry.ListAll().Count);
        Assert.Equal(
            AllTypeIds.OrderBy(id => id, StringComparer.Ordinal),
            registry.ListAll().Select(d => d.TypeId).OrderBy(id => id, StringComparer.Ordinal));
    }

    [Theory]
    [InlineData("string")]
    [InlineData("integer")]
    [InlineData("decimal")]
    [InlineData("boolean")]
    [InlineData("date")]
    [InlineData("datetime")]
    [InlineData("uuid")]
    [InlineData("enum")]
    [InlineData("money")]
    [InlineData("quantity")]
    [InlineData("reference")]
    [InlineData("phone")]
    [InlineData("email")]
    [InlineData("file")]
    [InlineData("array")]
    [InlineData("object")]
    public void DefaultRegistry_Get_ReturnsRegisteredDefinitionWithVersion100(string typeId)
    {
        var registry = DefaultFieldTypeRegistry.Create();

        Assert.True(registry.IsRegistered(typeId));
        var definition = registry.Get(typeId);
        Assert.NotNull(definition);
        Assert.Equal(typeId, definition.TypeId);
        Assert.Equal("1.0.0", definition.Version);
    }

    [Theory]
    [InlineData("string", false)]
    [InlineData("integer", false)]
    [InlineData("decimal", false)]
    [InlineData("boolean", false)]
    [InlineData("date", false)]
    [InlineData("datetime", false)]
    [InlineData("uuid", false)]
    [InlineData("enum", false)]
    [InlineData("money", false)]
    [InlineData("quantity", false)]
    [InlineData("reference", false)]
    [InlineData("phone", false)]
    [InlineData("email", false)]
    [InlineData("file", true)]
    [InlineData("array", true)]
    [InlineData("object", true)]
    public void DefaultRegistry_IsDefinedOnlyFlag_MatchesContract(string typeId, bool expectedDefinedOnly)
    {
        var definition = DefaultFieldTypeRegistry.Create().Get(typeId);

        Assert.NotNull(definition);
        Assert.Equal(expectedDefinedOnly, definition.IsDefinedOnly);
    }

    [Theory]
    [InlineData("unknown")]
    [InlineData("")]
    [InlineData("String")]
    [InlineData("STRING")]
    [InlineData("MONEY")]
    [InlineData("Decimal")]
    [InlineData("int")]
    public void Get_And_IsRegistered_AreCaseSensitiveAndReturnNullForUnknownTypes(string typeId)
    {
        var registry = DefaultFieldTypeRegistry.Create();

        Assert.Null(registry.Get(typeId));
        Assert.False(registry.IsRegistered(typeId));
    }

    [Fact]
    public void Register_DuplicateTypeId_ThrowsInvalidOperationException()
    {
        var registry = new InMemoryFieldTypeRegistry();
        registry.Register(new StringFieldType());

        var exception = Assert.Throws<InvalidOperationException>(() => registry.Register(new StringFieldType()));

        Assert.Contains("string", exception.Message);
        Assert.Single(registry.ListAll());
    }

    [Fact]
    public void Register_TypeIdDifferingOnlyByCase_IsAllowedBecauseComparisonIsOrdinal()
    {
        var registry = new InMemoryFieldTypeRegistry();
        registry.Register(new StringFieldType());
        var upperCaseDefinition = new StubFieldType("String");

        registry.Register(upperCaseDefinition);

        Assert.Equal(2, registry.ListAll().Count);
        Assert.Same(upperCaseDefinition, registry.Get("String"));
        Assert.IsType<StringFieldType>(registry.Get("string"));
    }

    [Fact]
    public void Register_NullDefinition_ThrowsArgumentNullException()
    {
        var registry = new InMemoryFieldTypeRegistry();

        Assert.Throws<ArgumentNullException>(() => registry.Register(null!));
    }

    [Fact]
    public void Register_CustomDefinition_IsReturnedByGetAndListAll()
    {
        var registry = new InMemoryFieldTypeRegistry();
        var definition = new StubFieldType("custom_type");

        registry.Register(definition);

        Assert.Same(definition, registry.Get("custom_type"));
        Assert.True(registry.IsRegistered("custom_type"));
        var all = Assert.Single(registry.ListAll());
        Assert.Same(definition, all);
    }

    [Fact]
    public void ListAll_ReturnsSnapshotUnaffectedByLaterRegistrations()
    {
        var registry = new InMemoryFieldTypeRegistry();
        registry.Register(new StringFieldType());
        var snapshot = registry.ListAll();

        registry.Register(new IntegerFieldType());

        Assert.Single(snapshot);
        Assert.Equal(2, registry.ListAll().Count);
    }

    [Fact]
    public void EveryRegisteredType_GetValueSchema_ReturnsJsonSchemaObject()
    {
        var registry = DefaultFieldTypeRegistry.Create();

        foreach (var definition in registry.ListAll())
        {
            var schema = definition.GetValueSchema();
            Assert.Equal(JsonValueKind.Object, schema.ValueKind);

            if (definition.IsDefinedOnly)
            {
                Assert.True(schema.TryGetProperty("description", out _), $"{definition.TypeId} schema should describe placeholder semantics.");
            }
            else
            {
                Assert.True(schema.TryGetProperty("type", out _), $"{definition.TypeId} schema should declare a JSON type.");
            }
        }
    }

    [Fact]
    public void EveryRegisteredType_TypeIdIsNonEmptyAndDistinct()
    {
        var definitions = DefaultFieldTypeRegistry.Create().ListAll();

        Assert.All(definitions, definition => Assert.False(string.IsNullOrWhiteSpace(definition.TypeId)));
        Assert.Equal(definitions.Count, definitions.Select(d => d.TypeId).Distinct(StringComparer.Ordinal).Count());
        Assert.All(definitions, definition => Assert.False(string.IsNullOrWhiteSpace(definition.Version)));
    }

    private sealed class StubFieldType(string typeId) : IFieldTypeDefinition
    {
        public string TypeId { get; } = typeId;

        public string Version => "1.0.0";

        public bool IsDefinedOnly => false;

        public JsonElement GetValueSchema() => FieldTypeTestSupport.Json("{}");

        public FieldValueValidationResult ValidateValue(JsonElement value, FieldValidationContext context) =>
            FieldValueValidationResult.Ok();

        public FieldValueValidationResult ValidateTypeConfig(JsonElement? typeConfig) =>
            FieldValueValidationResult.Ok();
    }
}
