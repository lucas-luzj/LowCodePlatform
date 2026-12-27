using System.Text.Json;
using System.Text.RegularExpressions;

namespace LowCodePlatform.Definition.Domain.FieldTypes;

public sealed class UuidFieldType : FieldTypeDefinitionBase
{
    private static readonly JsonElement ValueSchema = JsonSchemaFactory.Parse("""
    {
      "type": "string",
      "format": "uuid",
      "pattern": "^[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}$"
    }
    """);

    private static readonly Regex ShapeRegex = new(
        @"\A[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}\z",
        RegexOptions.CultureInvariant);

    public UuidFieldType() : base("uuid")
    {
    }

    public override JsonElement GetValueSchema() => ValueSchema;

    protected override FieldValueValidationResult ValidateNonNullValue(JsonElement value, FieldValidationContext context)
    {
        if (value.ValueKind != JsonValueKind.String)
        {
            return InvalidValue("Uuid field value must be a string in 8-4-4-4-12 hexadecimal format.");
        }

        var text = value.GetString();
        if (text is null || !ShapeRegex.IsMatch(text) || !Guid.TryParseExact(text, "D", out _))
        {
            return InvalidValue("Uuid field value must be a valid UUID in 8-4-4-4-12 hexadecimal format.");
        }

        return Valid();
    }
}
