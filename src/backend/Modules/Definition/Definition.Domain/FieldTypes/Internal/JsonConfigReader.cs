using System.Text.Json;

namespace LowCodePlatform.Definition.Domain.FieldTypes;

internal static class JsonConfigReader
{
    public static bool TryGetString(JsonElement config, string name, out string value, out string? error)
    {
        value = string.Empty;

        if (!config.TryGetProperty(name, out var property))
        {
            error = $"type_config.{name} is required.";
            return false;
        }

        if (property.ValueKind != JsonValueKind.String)
        {
            error = $"type_config.{name} must be a string.";
            return false;
        }

        value = property.GetString() ?? string.Empty;
        error = null;
        return true;
    }

    public static bool TryGetInt32(JsonElement config, string name, out int value, out string? error)
    {
        value = 0;

        if (!config.TryGetProperty(name, out var property))
        {
            error = $"type_config.{name} is required.";
            return false;
        }

        if (property.ValueKind != JsonValueKind.Number || !property.TryGetInt32(out value))
        {
            error = $"type_config.{name} must be an integer.";
            return false;
        }

        error = null;
        return true;
    }

    public static bool HasOnlyProperties(JsonElement config, string[] allowedNames, out string? error)
    {
        foreach (var property in config.EnumerateObject())
        {
            if (Array.IndexOf(allowedNames, property.Name) < 0)
            {
                error = $"type_config property '{property.Name}' is not allowed.";
                return false;
            }
        }

        error = null;
        return true;
    }
}
