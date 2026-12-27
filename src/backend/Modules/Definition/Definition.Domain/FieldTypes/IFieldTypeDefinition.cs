using System.Text.Json;

namespace LowCodePlatform.Definition.Domain.FieldTypes;

public sealed record FieldValidationContext(
    string FieldId,
    string EntityId,
    JsonElement? TypeConfig,
    JsonElement? Constraints,
    bool IsRequired);

public sealed record FieldValueValidationResult(
    bool IsValid,
    string? ErrorCode,
    string? ErrorMessage)
{
    public static FieldValueValidationResult Ok() => new(true, null, null);
    public static FieldValueValidationResult Fail(string code, string message) => new(false, code, message);
}

public interface IFieldTypeDefinition
{
    string TypeId { get; }
    string Version { get; }
    bool IsDefinedOnly { get; }
    JsonElement GetValueSchema();
    FieldValueValidationResult ValidateValue(JsonElement value, FieldValidationContext context);
    FieldValueValidationResult ValidateTypeConfig(JsonElement? typeConfig);
}

public interface IFieldTypeRegistry
{
    void Register(IFieldTypeDefinition definition);
    IFieldTypeDefinition? Get(string typeId);
    bool IsRegistered(string typeId);
    IReadOnlyCollection<IFieldTypeDefinition> ListAll();
}
