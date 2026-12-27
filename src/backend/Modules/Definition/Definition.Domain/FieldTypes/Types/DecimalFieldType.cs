using System.Text.Json;

namespace LowCodePlatform.Definition.Domain.FieldTypes;

public sealed class DecimalFieldType : FieldTypeDefinitionBase
{
    private const int MaxScale = 18;

    private static readonly string[] AllowedConfigProperties = ["precision", "scale"];

    private static readonly JsonElement ValueSchema = JsonSchemaFactory.Parse("""
    {
      "type": ["string", "number"],
      "pattern": "^-?(0|[1-9][0-9]*)(\\.[0-9]+)?$",
      "description": "规范化十进制字符串（推荐），亦接受无指数 JSON 数字字面量；禁止经 IEEE 754 浮点转换"
    }
    """);

    public DecimalFieldType() : base("decimal")
    {
    }

    public override JsonElement GetValueSchema() => ValueSchema;

    public override FieldValueValidationResult ValidateTypeConfig(JsonElement? typeConfig)
    {
        if (typeConfig is null || typeConfig.Value.ValueKind != JsonValueKind.Object)
        {
            return InvalidConfig("Decimal field requires a type_config object with precision and scale.");
        }

        var config = typeConfig.Value;
        if (!JsonConfigReader.HasOnlyProperties(config, AllowedConfigProperties, out var error))
        {
            return InvalidConfig(error!);
        }

        return DecimalConfigRules.TryReadPrecisionAndScale(config, MaxScale, out _, out _, out error)
            ? Valid()
            : InvalidConfig(error!);
    }

    protected override FieldValueValidationResult ValidateNonNullValue(JsonElement value, FieldValidationContext context)
    {
        var configResult = ValidateTypeConfig(context.TypeConfig);
        if (!configResult.IsValid)
        {
            return configResult;
        }

        if (!DecimalConfigRules.TryReadPrecisionAndScale(context.TypeConfig!.Value, MaxScale, out var precision, out var scale, out var error))
        {
            return InvalidConfig(error!);
        }

        if (!DecimalValueRules.TryReadCanonicalDecimal(value, out var text, out error))
        {
            return InvalidValue(error!);
        }

        return DecimalValueRules.FitsPrecisionAndScale(text, precision, scale, out error)
            ? Valid()
            : InvalidValue(error!);
    }
}
