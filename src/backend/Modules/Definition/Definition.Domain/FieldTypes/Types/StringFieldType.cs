using System.Text.Json;

namespace LowCodePlatform.Definition.Domain.FieldTypes;

public sealed class StringFieldType : FieldTypeDefinitionBase
{
    private static readonly JsonElement ValueSchema = JsonSchemaFactory.Parse("""
    {
      "type": "string"
    }
    """);

    public StringFieldType() : base("string")
    {
    }

    public override JsonElement GetValueSchema() => ValueSchema;

    protected override FieldValueValidationResult ValidateNonNullValue(JsonElement value, FieldValidationContext context) =>
        value.ValueKind == JsonValueKind.String
            ? Valid()
            : InvalidValue("String field value must be a JSON string.");
}
