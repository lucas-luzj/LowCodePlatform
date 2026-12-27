using System.Text.Json;

namespace LowCodePlatform.Definition.Domain.FieldTypes;

public sealed class IntegerFieldType : FieldTypeDefinitionBase
{
    private static readonly JsonElement ValueSchema = JsonSchemaFactory.Parse("""
    {
      "type": "integer"
    }
    """);

    public IntegerFieldType() : base("integer")
    {
    }

    public override JsonElement GetValueSchema() => ValueSchema;

    protected override FieldValueValidationResult ValidateNonNullValue(JsonElement value, FieldValidationContext context) =>
        DecimalValueRules.IsCanonicalInteger(value)
            ? Valid()
            : InvalidValue("Integer field value must be a JSON integer literal without a fractional part or exponent.");
}
