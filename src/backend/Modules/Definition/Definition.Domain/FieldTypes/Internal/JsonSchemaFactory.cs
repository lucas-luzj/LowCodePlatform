using System.Text.Json;

namespace LowCodePlatform.Definition.Domain.FieldTypes;

internal static class JsonSchemaFactory
{
    public static JsonElement Parse(string schemaJson)
    {
        using var document = JsonDocument.Parse(schemaJson);
        return document.RootElement.Clone();
    }
}
