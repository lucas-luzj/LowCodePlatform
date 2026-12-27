using System.Text.Json;

namespace LowCodePlatform.Definition.Domain.FieldTypes;

public sealed class ArrayFieldType : FieldTypeDefinitionBase
{
    private static readonly JsonElement ValueSchema = JsonSchemaFactory.Parse("""
    {
      "description": "数组字段，仅定义占位，A-1 阶段不约束运行时元素结构。"
    }
    """);

    public ArrayFieldType() : base("array", isDefinedOnly: true)
    {
    }

    public override JsonElement GetValueSchema() => ValueSchema;

    protected override FieldValueValidationResult ValidateNonNullValue(JsonElement value, FieldValidationContext context) => Valid();
}
