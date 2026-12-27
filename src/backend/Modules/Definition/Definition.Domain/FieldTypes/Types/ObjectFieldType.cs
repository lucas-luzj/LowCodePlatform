using System.Text.Json;

namespace LowCodePlatform.Definition.Domain.FieldTypes;

public sealed class ObjectFieldType : FieldTypeDefinitionBase
{
    private static readonly JsonElement ValueSchema = JsonSchemaFactory.Parse("""
    {
      "description": "复合对象字段，仅定义占位，A-1 阶段不约束运行时值结构。"
    }
    """);

    public ObjectFieldType() : base("object", isDefinedOnly: true)
    {
    }

    public override JsonElement GetValueSchema() => ValueSchema;

    protected override FieldValueValidationResult ValidateNonNullValue(JsonElement value, FieldValidationContext context) => Valid();
}
