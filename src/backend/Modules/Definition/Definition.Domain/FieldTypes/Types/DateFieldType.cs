using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace LowCodePlatform.Definition.Domain.FieldTypes;

public sealed class DateFieldType : FieldTypeDefinitionBase
{
    private static readonly JsonElement ValueSchema = JsonSchemaFactory.Parse("""
    {
      "type": "string",
      "format": "date",
      "pattern": "^\\d{4}-\\d{2}-\\d{2}$"
    }
    """);

    private static readonly Regex ShapeRegex = new(@"\A\d{4}-\d{2}-\d{2}\z", RegexOptions.CultureInvariant);

    public DateFieldType() : base("date")
    {
    }

    public override JsonElement GetValueSchema() => ValueSchema;

    protected override FieldValueValidationResult ValidateNonNullValue(JsonElement value, FieldValidationContext context)
    {
        if (value.ValueKind != JsonValueKind.String)
        {
            return InvalidValue("Date field value must be a string in yyyy-MM-dd format.");
        }

        var text = value.GetString();
        if (text is null || !ShapeRegex.IsMatch(text))
        {
            return InvalidValue("Date field value must match yyyy-MM-dd.");
        }

        return DateOnly.TryParseExact(text, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _)
            ? Valid()
            : InvalidValue("Date field value is not a valid calendar date.");
    }
}
