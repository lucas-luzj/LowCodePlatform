using System.Text.Json;

namespace LowCodePlatform.Definition.Domain.FieldTypes;

public abstract class FieldTypeDefinitionBase : IFieldTypeDefinition
{
    public const string DefaultVersion = "1.0.0";

    protected FieldTypeDefinitionBase(string typeId, bool isDefinedOnly = false, string version = DefaultVersion)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(typeId);
        ArgumentException.ThrowIfNullOrWhiteSpace(version);

        TypeId = typeId;
        Version = version;
        IsDefinedOnly = isDefinedOnly;
    }

    public string TypeId { get; }

    public string Version { get; }

    public bool IsDefinedOnly { get; }

    public abstract JsonElement GetValueSchema();

    public virtual FieldValueValidationResult ValidateTypeConfig(JsonElement? typeConfig)
    {
        if (typeConfig is null || typeConfig.Value.ValueKind == JsonValueKind.Undefined)
        {
            return Valid();
        }

        return typeConfig.Value.ValueKind == JsonValueKind.Object
            ? Valid()
            : InvalidConfig("type_config must be a JSON object.");
    }

    public FieldValueValidationResult ValidateValue(JsonElement value, FieldValidationContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        if (value.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined)
        {
            return IsNullAllowed(context)
                ? Valid()
                : InvalidValue($"Field '{context.FieldId}' is required and does not allow null.");
        }

        return ValidateNonNullValue(value, context);
    }

    protected abstract FieldValueValidationResult ValidateNonNullValue(JsonElement value, FieldValidationContext context);

    protected static FieldValueValidationResult Valid() => FieldValueValidationResult.Ok();

    protected static FieldValueValidationResult InvalidValue(string message) =>
        FieldValueValidationResult.Fail(FieldTypeErrorCodes.ValueInvalid, message);

    protected static FieldValueValidationResult InvalidConfig(string message) =>
        FieldValueValidationResult.Fail(FieldTypeErrorCodes.TypeConfigInvalid, message);

    private static bool IsNullAllowed(FieldValidationContext context)
    {
        if (!context.IsRequired)
        {
            return true;
        }

        var constraints = context.Constraints;
        if (constraints is null || constraints.Value.ValueKind != JsonValueKind.Object)
        {
            return false;
        }

        return constraints.Value.TryGetProperty("nullable", out var nullable)
            && nullable.ValueKind == JsonValueKind.True;
    }
}
