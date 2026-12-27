using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace LowCodePlatform.Definition.Domain.FieldTypes;

public sealed class DateTimeFieldType : FieldTypeDefinitionBase
{
    private static readonly JsonElement ValueSchema = JsonSchemaFactory.Parse("""
    {
      "type": "string",
      "format": "date-time",
      "pattern": "^\\d{4}-\\d{2}-\\d{2}T\\d{2}:\\d{2}:\\d{2}(\\.\\d{1,7})?(Z|[+-]\\d{2}:\\d{2})$",
      "description": "RFC 3339 日期时间，必须带时区（Z 或 ±HH:mm），小数秒最多 7 位"
    }
    """);

    private static readonly Regex ShapeRegex = new(
        @"\A\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}(\.\d{1,7})?(Z|[+-]\d{2}:\d{2})\z",
        RegexOptions.CultureInvariant);

    public DateTimeFieldType() : base("datetime")
    {
    }

    public override JsonElement GetValueSchema() => ValueSchema;

    protected override FieldValueValidationResult ValidateNonNullValue(JsonElement value, FieldValidationContext context)
    {
        if (value.ValueKind != JsonValueKind.String)
        {
            return InvalidValue("DateTime field value must be an ISO-8601 / RFC 3339 string with timezone offset.");
        }

        var text = value.GetString();
        if (text is null || !ShapeRegex.IsMatch(text))
        {
            return InvalidValue("DateTime field value must match yyyy-MM-ddTHH:mm:ss[.fffffff](Z|±HH:mm).");
        }

        return DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.None, out _)
            ? Valid()
            : InvalidValue("DateTime field value is not a valid date-time instant.");
    }
}
