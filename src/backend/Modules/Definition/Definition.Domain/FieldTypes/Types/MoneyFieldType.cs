using System.Text.Json;
using System.Text.RegularExpressions;

namespace LowCodePlatform.Definition.Domain.FieldTypes;

public sealed class MoneyFieldType : FieldTypeDefinitionBase
{
    private const int MaxScale = 10;

    private static readonly string[] AllowedConfigProperties = ["currency", "precision", "scale", "rounding"];
    private static readonly string[] AllowedValueProperties = ["amount", "currency"];
    private static readonly string[] RoundingModes = ["half_up", "half_even", "floor", "ceiling", "truncate"];
    private static readonly Regex CurrencyRegex = new(@"\A[A-Z]{3}\z", RegexOptions.CultureInvariant);

    private static readonly JsonElement ValueSchema = JsonSchemaFactory.Parse("""
    {
      "type": "object",
      "additionalProperties": false,
      "required": ["amount"],
      "properties": {
        "amount": {
          "type": ["string", "number"],
          "pattern": "^-?(0|[1-9][0-9]*)(\\.[0-9]+)?$",
          "description": "规范化十进制金额字符串（推荐），亦接受无指数 JSON 数字字面量"
        },
        "currency": {
          "type": "string",
          "pattern": "^[A-Z]{3}$",
          "description": "可选；提供时必须与 type_config.currency 一致"
        }
      }
    }
    """);

    public MoneyFieldType() : base("money")
    {
    }

    public override JsonElement GetValueSchema() => ValueSchema;

    public override FieldValueValidationResult ValidateTypeConfig(JsonElement? typeConfig)
    {
        if (typeConfig is null || typeConfig.Value.ValueKind != JsonValueKind.Object)
        {
            return InvalidConfig("Money field requires a type_config object with currency, precision, scale and rounding.");
        }

        var config = typeConfig.Value;
        if (!JsonConfigReader.HasOnlyProperties(config, AllowedConfigProperties, out var error))
        {
            return InvalidConfig(error!);
        }

        if (!JsonConfigReader.TryGetString(config, "currency", out var currency, out error) || !CurrencyRegex.IsMatch(currency))
        {
            return InvalidConfig(error ?? "type_config.currency must be a 3-letter uppercase ISO currency code.");
        }

        if (!DecimalConfigRules.TryReadPrecisionAndScale(config, MaxScale, out _, out _, out error))
        {
            return InvalidConfig(error!);
        }

        if (!JsonConfigReader.TryGetString(config, "rounding", out var rounding, out error))
        {
            return InvalidConfig(error!);
        }

        if (Array.IndexOf(RoundingModes, rounding) < 0)
        {
            return InvalidConfig($"type_config.rounding must be one of: {string.Join(", ", RoundingModes)}.");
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
        JsonConfigReader.TryGetString(config, "currency", out var configuredCurrency, out _);
        DecimalConfigRules.TryReadPrecisionAndScale(config, MaxScale, out var precision, out var scale, out _);

        if (value.ValueKind != JsonValueKind.Object)
        {
            return InvalidValue("Money field value must be an object with an 'amount' member.");
        }

        if (!JsonConfigReader.HasOnlyProperties(value, AllowedValueProperties, out var error))
        {
            return InvalidValue(error!);
        }

        if (!value.TryGetProperty("amount", out var amountElement))
        {
            return InvalidValue("Money field value requires an 'amount' member.");
        }

        if (!DecimalValueRules.TryReadCanonicalDecimal(amountElement, out var amountText, out error))
        {
            return InvalidValue(error!);
        }

        if (!DecimalValueRules.FitsPrecisionAndScale(amountText, precision, scale, out error))
        {
            return InvalidValue(error!);
        }

        if (value.TryGetProperty("currency", out var currencyElement))
        {
            if (currencyElement.ValueKind != JsonValueKind.String)
            {
                return InvalidValue("Money value currency must be a string.");
            }

            var currency = currencyElement.GetString();
            if (currency is null || !CurrencyRegex.IsMatch(currency))
            {
                return InvalidValue("Money value currency must be a 3-letter uppercase ISO currency code.");
            }

            if (!string.Equals(currency, configuredCurrency, StringComparison.Ordinal))
            {
                return InvalidValue($"Money value currency '{currency}' does not match type_config.currency '{configuredCurrency}'.");
            }
        }

        return Valid();
    }
}
