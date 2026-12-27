using System.Text.Json;
using System.Text.RegularExpressions;

namespace LowCodePlatform.Definition.Domain.FieldTypes;

public sealed class ReferenceFieldType : FieldTypeDefinitionBase
{
    private const int MaxValueLength = 200;

    private static readonly string[] AllowedConfigProperties = ["target_entity_id"];
    private static readonly Regex EntityIdRegex = new(@"\A[a-z][a-z0-9_]{0,149}\z", RegexOptions.CultureInvariant);

    private static readonly JsonElement ValueSchema = JsonSchemaFactory.Parse("""
    {
      "type": "string",
      "minLength": 1,
      "maxLength": 200,
      "description": "目标实体记录的标识值"
    }
    """);

    public ReferenceFieldType() : base("reference")
    {
    }

    public override JsonElement GetValueSchema() => ValueSchema;

    public override FieldValueValidationResult ValidateTypeConfig(JsonElement? typeConfig)
    {
        if (typeConfig is null || typeConfig.Value.ValueKind != JsonValueKind.Object)
        {
            return InvalidConfig("Reference field requires a type_config object with target_entity_id.");
        }

        var config = typeConfig.Value;
        if (!JsonConfigReader.HasOnlyProperties(config, AllowedConfigProperties, out var error))
        {
            return InvalidConfig(error!);
        }

        if (!JsonConfigReader.TryGetString(config, "target_entity_id", out var targetEntityId, out error))
        {
            return InvalidConfig(error!);
        }

        return EntityIdRegex.IsMatch(targetEntityId)
            ? Valid()
            : InvalidConfig("type_config.target_entity_id must match ^[a-z][a-z0-9_]{0,149}$.");
    }

    protected override FieldValueValidationResult ValidateNonNullValue(JsonElement value, FieldValidationContext context)
    {
        if (value.ValueKind != JsonValueKind.String)
        {
            return InvalidValue("Reference field value must be a non-empty string identifying the target record.");
        }

        var text = value.GetString();
        if (string.IsNullOrWhiteSpace(text) || text.Length > MaxValueLength)
        {
            return InvalidValue($"Reference field value must be a non-empty string of at most {MaxValueLength} characters.");
        }

        return Valid();
    }
}
