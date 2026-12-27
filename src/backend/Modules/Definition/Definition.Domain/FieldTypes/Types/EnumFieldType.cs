using System.Text.Json;

namespace LowCodePlatform.Definition.Domain.FieldTypes;

public sealed class EnumFieldType : FieldTypeDefinitionBase
{
    private static readonly string[] AllowedConfigProperties = ["values"];

    private static readonly JsonElement ValueSchema = JsonSchemaFactory.Parse("""
    {
      "type": "string",
      "description": "枚举值，必须是 type_config.values 中的字符串之一（大小写敏感）"
    }
    """);

    public EnumFieldType() : base("enum")
    {
    }

    public override JsonElement GetValueSchema() => ValueSchema;

    public override FieldValueValidationResult ValidateTypeConfig(JsonElement? typeConfig)
    {
        if (typeConfig is null || typeConfig.Value.ValueKind != JsonValueKind.Object)
        {
            return InvalidConfig("Enum field requires a type_config object with a non-empty 'values' array.");
        }

        return TryReadValues(typeConfig.Value, out _, out var error)
            ? Valid()
            : InvalidConfig(error!);
    }

    protected override FieldValueValidationResult ValidateNonNullValue(JsonElement value, FieldValidationContext context)
    {
        if (context.TypeConfig is null || context.TypeConfig.Value.ValueKind != JsonValueKind.Object)
        {
            return InvalidConfig("Enum field requires a type_config object with a non-empty 'values' array.");
        }

        if (!TryReadValues(context.TypeConfig.Value, out var allowedValues, out var error))
        {
            return InvalidConfig(error!);
        }

        if (value.ValueKind != JsonValueKind.String)
        {
            return InvalidValue("Enum field value must be a string.");
        }

        var text = value.GetString();
        return text is not null && allowedValues.Contains(text, StringComparer.Ordinal)
            ? Valid()
            : InvalidValue($"Enum field value '{text}' is not one of the allowed values.");
    }

    private static bool TryReadValues(JsonElement config, out List<string> values, out string? error)
    {
        values = [];

        if (!JsonConfigReader.HasOnlyProperties(config, AllowedConfigProperties, out error))
        {
            return false;
        }

        if (!config.TryGetProperty("values", out var valuesElement))
        {
            error = "type_config.values is required.";
            return false;
        }

        if (valuesElement.ValueKind != JsonValueKind.Array)
        {
            error = "type_config.values must be an array.";
            return false;
        }

        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var item in valuesElement.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.String)
            {
                error = "type_config.values items must be strings.";
                return false;
            }

            var text = item.GetString();
            if (string.IsNullOrEmpty(text))
            {
                error = "type_config.values items must be non-empty strings.";
                return false;
            }

            if (!seen.Add(text))
            {
                error = $"type_config.values contains duplicate value '{text}'.";
                return false;
            }

            values.Add(text);
        }

        if (values.Count == 0)
        {
            error = "type_config.values must contain at least one value.";
            return false;
        }

        error = null;
        return true;
    }
}
