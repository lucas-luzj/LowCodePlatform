using System.Text.Json;

namespace LowCodePlatform.Definition.Domain.FieldTypes;

internal static class DecimalConfigRules
{
    public const int MinPrecision = 1;
    public const int MaxPrecision = 38;

    public static bool TryReadPrecisionAndScale(
        JsonElement config,
        int maxScale,
        out int precision,
        out int scale,
        out string? error)
    {
        precision = 0;
        scale = 0;

        if (!JsonConfigReader.TryGetInt32(config, "precision", out precision, out error))
        {
            return false;
        }

        if (precision < MinPrecision || precision > MaxPrecision)
        {
            error = $"type_config.precision must be between {MinPrecision} and {MaxPrecision}.";
            return false;
        }

        if (!JsonConfigReader.TryGetInt32(config, "scale", out scale, out error))
        {
            return false;
        }

        if (scale < 0 || scale > maxScale)
        {
            error = $"type_config.scale must be between 0 and {maxScale}.";
            return false;
        }

        if (scale > precision)
        {
            error = "type_config.scale must not exceed type_config.precision.";
            return false;
        }

        error = null;
        return true;
    }
}
