using System.Text.Json;

namespace LowCodePlatform.Definition.Domain.FieldTypes;

public sealed class FileFieldType : FieldTypeDefinitionBase
{
    private static readonly JsonElement ValueSchema = JsonSchemaFactory.Parse("""
    {
      "description": "文件引用字段，仅定义占位，A-1 阶段不约束运行时值结构。"
    }
    """);

    public FileFieldType() : base("file", isDefinedOnly: true)
    {
    }

    public override JsonElement GetValueSchema() => ValueSchema;

    protected override FieldValueValidationResult ValidateNonNullValue(JsonElement value, FieldValidationContext context) => Valid();
}
