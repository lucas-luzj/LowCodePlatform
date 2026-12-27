using System.Text.Json;
using System.Text.RegularExpressions;

namespace LowCodePlatform.Definition.Domain.FieldTypes;

public sealed class PhoneFieldType : FieldTypeDefinitionBase
{
    private const int MinDigits = 3;
    private const int MaxDigits = 20;
    private const int MaxLength = 25;

    private static readonly JsonElement ValueSchema = JsonSchemaFactory.Parse("""
    {
      "type": "string",
      "pattern": "^\\+?[0-9()\\- ]{3,25}$",
      "description": "电话号码：可选 + 前缀，3-20 位数字，可含空格、连字符和圆括号"
    }
    """);

    private static readonly Regex AllowedCharsRegex = new(@"\A\+?[0-9()\- ]+\z", RegexOptions.CultureInvariant);

    public PhoneFieldType() : base("phone")
    {
    }

    public override JsonElement GetValueSchema() => ValueSchema;

    protected override FieldValueValidationResult ValidateNonNullValue(JsonElement value, FieldValidationContext context)
    {
        if (value.ValueKind != JsonValueKind.String)
        {
            return InvalidValue("Phone field value must be a string.");
        }

        var text = value.GetString();
        if (string.IsNullOrEmpty(text) || text.Length > MaxLength || !AllowedCharsRegex.IsMatch(text))
        {
            return InvalidValue("Phone field value contains unsupported characters or exceeds the allowed length.");
        }

        var digitCount = 0;
        foreach (var character in text)
        {
            if (char.IsAsciiDigit(character))
            {
                digitCount++;
            }
        }

        if (digitCount < MinDigits || digitCount > MaxDigits)
        {
            return InvalidValue($"Phone field value must contain between {MinDigits} and {MaxDigits} digits.");
        }

        return Valid();
    }
}
