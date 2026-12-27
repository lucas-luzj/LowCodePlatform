using System.Text.Json;

namespace LowCodePlatform.Definition.Domain.FieldTypes;

public sealed class QuantityFieldType : FieldTypeDefinitionBase
{
    private const int MaxScale = 10;
    private const int MaxUnitLength = 32;

    private static readonly string[] AllowedConfigProperties = ["precision", "scale", "unit"];
    private static readonly string[] AllowedValueProperties = ["value", "unit"];

    private static readonly JsonElement ValueSchema = JsonSchemaFactory.Parse("""
    {
      "type": "object",
      "additionalProperties": false,
      "required": ["value"],
      "properties": {
        "value": {
          "type": ["string", "number"],
          "pattern": "^-?(0|[1-9][0-9]*)(\\.[0-9]+)?$",
          "description": "规范化十进制数量字符串（推荐），亦接受无指数 JSON 数字字面量"
        },
        "unit": {
          "type": "string",
          "minLength": 1,
          "maxLength": 32,
          "description": "可选；提供时必须与 type_config.unit 一致"
        }
      }
    }
    """);

    public QuantityFieldType() : base("quantity")
    {
    }

    public override JsonElement GetValueSchema() => ValueSchema;

    public override FieldValueValidationResult ValidateTypeConfig(JsonElement? typeConfig)
    {
        if (typeConfig is null || typeConfig.Value.ValueKind != JsonValueKind.Object)
        {
            return InvalidConfig("Quantity field requires a type_config object with precision, scale and unit.");
        }

        var config = typeConfig.Value;
        if (!JsonConfigReader.HasOnlyProperties(config, AllowedConfigProperties, out var error))
        {
            return InvalidConfig(error!);
        }

        if (!DecimalConfigRules.TryReadPrecisionAndScale(config, MaxScale, out _, out _, out error))
        {
            return InvalidConfig(error!);
        }

        if (!JsonConfigReader.TryGetString(config, "unit", out var unit, out error))
        {
            return InvalidConfig(error!);
        }

        if (unit.Length is < 1 or > MaxUnitLength)
        {
            return InvalidConfig($"type_config.unit must be between 1 and {MaxUnitLength} characters.");
        }

        return Valid();
    }

    protected override FieldValueValidationResult ValidateNonNullValue(JsonElement value, FieldValidationContext context)
    {
        var configResult = ValidateTypeConfig(context.TypeConfig);
        if (!configResult.IsValid)
        {
            return configResult;
        }

        var config = context.TypeConfig!.Value;
        JsonConfigReader.TryGetString(config, "unit", out var configuredUnit, out _);
        DecimalConfigRules.TryReadPrecisionAndScale(config, MaxScale, out var precision, out var scale, out _);

        if (value.ValueKind != JsonValueKind.Object)
        {
            return InvalidValue("Quantity field value must be an object with a 'value' member.");
        }

        if (!JsonConfigReader.HasOnlyProperties(value, AllowedValueProperties, out var error))
        {
            return InvalidValue(error!);
        }

        if (!value.TryGetProperty("value", out var quantityElement))
        {
            return InvalidValue("Quantity field value requires a 'value' member.");
        }

        if (!DecimalValueRules.TryReadCanonicalDecimal(quantityElement, out var quantityText, out error))
        {
            return InvalidValue(error!);
        }

        if (!DecimalValueRules.FitsPrecisionAndScale(quantityText, precision, scale, out error))
        {
            return InvalidValue(error!);
        }

        if (value.TryGetProperty("unit", out var unitElement))
        {
            if (unitElement.ValueKind != JsonValueKind.String)
            {
                return InvalidValue("Quantity value unit must be a string.");
            }

            var unit = unitElement.GetString();
            if (string.IsNullOrEmpty(unit) || unit.Length > MaxUnitLength)
            {
                return InvalidValue($"Quantity value unit must be between 1 and {MaxUnitLength} characters.");
            }

            if (!string.Equals(unit, configuredUnit, StringComparison.Ordinal))
            {
                return InvalidValue($"Quantity value unit '{unit}' does not match type_config.unit '{configuredUnit}'.");
            }
        }

        return Valid();
    }
}
