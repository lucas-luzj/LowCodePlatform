using System.Text.Json;
using LowCodePlatform.Definition.Domain.FieldTypes;
using Xunit;

namespace LowCodePlatform.Definition.UnitTests.FieldTypes;

internal static class FieldTypeTestSupport
{
    public static readonly IFieldTypeRegistry Registry = DefaultFieldTypeRegistry.Create();

    public static JsonElement Json(string json)
    {
        using var document = JsonDocument.Parse(json);
        return document.RootElement.Clone();
    }

    public static FieldValidationContext Context(
        JsonElement? typeConfig = null,
        JsonElement? constraints = null,
        bool isRequired = true,
        string fieldId = "test_field",
        string entityId = "test_entity") =>
        new(fieldId, entityId, typeConfig, constraints, isRequired);

    public static IFieldTypeDefinition Type(string typeId)
    {
        var definition = Registry.Get(typeId);
        Assert.NotNull(definition);
        return definition;
    }

    public static FieldValueValidationResult Validate(
        string typeId,
        string valueJson,
        JsonElement? typeConfig = null,
        JsonElement? constraints = null,
        bool isRequired = true) =>
        Type(typeId).ValidateValue(Json(valueJson), Context(typeConfig, constraints, isRequired));
}
