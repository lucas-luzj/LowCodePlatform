using System.Text.Json;

namespace LowCodePlatform.Definition.Domain.FieldTypes;

public sealed class BooleanFieldType : FieldTypeDefinitionBase
{
    private static readonly JsonElement ValueSchema = JsonSchemaFactory.Parse("""
    {
      "type": "boolean"
    }
    """);

    public BooleanFieldType() : base("boolean")
    {
    }

    public override JsonElement GetValueSchema() => ValueSchema;

    protected override FieldValueValidationResult ValidateNonNullValue(JsonElement value, FieldValidationContext context) =>
        value.ValueKind is JsonValueKind.True or JsonValueKind.False
            ? Valid()
            : InvalidValue("Boolean field value must be a JSON boolean (true/false), not a string or number.");
}
