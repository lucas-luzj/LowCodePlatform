using System.Text.Json;
using System.Text.RegularExpressions;

namespace LowCodePlatform.Definition.Domain.FieldTypes;

public sealed class EmailFieldType : FieldTypeDefinitionBase
{
    private const int MaxTotalLength = 254;
    private const int MaxLocalLength = 64;
    private const int MaxDomainLength = 253;

    private static readonly JsonElement ValueSchema = JsonSchemaFactory.Parse("""
    {
      "type": "string",
      "format": "email",
      "pattern": "^[^@\\s]+@[^@\\s]+\\.[^@\\s]+$"
    }
    """);

    private static readonly Regex LocalPartRegex = new(
        @"\A[A-Za-z0-9.!#$%&'*+/=?^_`{|}~-]+\z",
        RegexOptions.CultureInvariant);

    private static readonly Regex DomainLabelRegex = new(
        @"\A[A-Za-z0-9](?:[A-Za-z0-9-]{0,61}[A-Za-z0-9])?\z",
        RegexOptions.CultureInvariant);

    public EmailFieldType() : base("email")
    {
    }

    public override JsonElement GetValueSchema() => ValueSchema;

    protected override FieldValueValidationResult ValidateNonNullValue(JsonElement value, FieldValidationContext context)
    {
        if (value.ValueKind != JsonValueKind.String)
        {
            return InvalidValue("Email field value must be a string.");
        }

        var text = value.GetString();
        if (string.IsNullOrEmpty(text) || text.Length > MaxTotalLength)
        {
            return InvalidValue($"Email field value must be non-empty and at most {MaxTotalLength} characters.");
        }

        var atIndex = text.IndexOf('@');
        if (atIndex <= 0 || atIndex != text.LastIndexOf('@') || atIndex == text.Length - 1)
        {
            return InvalidValue("Email field value must contain exactly one '@' separating local part and domain.");
        }

        var localPart = text[..atIndex];
        if (localPart.Length > MaxLocalLength
            || localPart.StartsWith('.')
            || localPart.EndsWith('.')
            || localPart.Contains("..", StringComparison.Ordinal)
            || !LocalPartRegex.IsMatch(localPart))
        {
            return InvalidValue("Email local part is invalid.");
        }

        var domain = text[(atIndex + 1)..];
        if (domain.Length > MaxDomainLength)
        {
            return InvalidValue("Email domain is too long.");
        }

        var labels = domain.Split('.');
        if (labels.Length < 2)
        {
            return InvalidValue("Email domain must contain at least one dot-separated top-level domain.");
        }

        foreach (var label in labels)
        {
            if (!DomainLabelRegex.IsMatch(label))
            {
                return InvalidValue("Email domain contains an invalid label.");
            }
        }

        if (labels[^1].Length < 2)
        {
            return InvalidValue("Email top-level domain must contain at least 2 characters.");
        }

        return Valid();
    }
}
