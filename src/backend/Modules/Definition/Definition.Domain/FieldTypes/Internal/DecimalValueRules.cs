using System.Text.Json;
using System.Text.RegularExpressions;

namespace LowCodePlatform.Definition.Domain.FieldTypes;

internal static class DecimalValueRules
{
    public const string CanonicalPattern = @"^-?(0|[1-9][0-9]*)(\.[0-9]+)?$";
    public const string IntegerPattern = @"^-?(0|[1-9][0-9]*)$";

    // \A and \z are used so that a trailing newline is never accepted.
    private static readonly Regex CanonicalRegex = new(@"\A-?(0|[1-9][0-9]*)(\.[0-9]+)?\z", RegexOptions.CultureInvariant);
    private static readonly Regex IntegerRegex = new(@"\A-?(0|[1-9][0-9]*)\z", RegexOptions.CultureInvariant);

    /// <summary>
    /// Reads a decimal value without ever converting through <see cref="double"/> or <see cref="decimal"/>.
    /// Accepted forms: canonical decimal string (e.g. "123.45", "-0.01") or a plain JSON number literal.
    /// </summary>
    public static bool TryReadCanonicalDecimal(JsonElement value, out string text, out string? error)
    {
        text = string.Empty;

        switch (value.ValueKind)
        {
            case JsonValueKind.String:
            {
                var raw = value.GetString();
                if (raw is null || !CanonicalRegex.IsMatch(raw))
                {
                    error = "Value must be a canonical decimal string such as \"123.45\" or \"-0.01\".";
                    return false;
                }

                text = raw;
                error = null;
                return true;
            }

            case JsonValueKind.Number:
            {
                var raw = value.GetRawText();
                if (!CanonicalRegex.IsMatch(raw))
                {
                    error = "Numeric value must be a plain decimal literal without exponent notation.";
                    return false;
                }

                text = raw;
                error = null;
                return true;
            }

            default:
                error = "Value must be a canonical decimal string or a plain JSON number.";
                return false;
        }
    }

    public static bool IsCanonicalInteger(JsonElement value) =>
        value.ValueKind == JsonValueKind.Number && IntegerRegex.IsMatch(value.GetRawText());

    public static bool FitsPrecisionAndScale(string text, int precision, int scale, out string? error)
    {
        var body = text.StartsWith('-') ? text[1..] : text;
        var dotIndex = body.IndexOf('.');
        var integerPart = dotIndex >= 0 ? body[..dotIndex] : body;
        var fractionPart = dotIndex >= 0 ? body[(dotIndex + 1)..] : string.Empty;

        // "0.xx" has no significant integer digits.
        var integerDigits = integerPart == "0" ? 0 : integerPart.Length;
        var fractionDigits = fractionPart.Length;
        var maxIntegerDigits = precision - scale;

        if (fractionDigits > scale)
        {
            error = $"Decimal scale {fractionDigits} exceeds the configured scale {scale}.";
            return false;
        }

        if (integerDigits > maxIntegerDigits)
        {
            error = $"Decimal value exceeds the configured precision {precision} (scale {scale}).";
            return false;
        }

        error = null;
        return true;
    }
}
