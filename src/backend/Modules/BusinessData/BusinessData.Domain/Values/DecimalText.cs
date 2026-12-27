using System.Globalization;
using System.Numerics;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace LowCodePlatform.BusinessData.Domain.Values;

/// <summary>
/// Arbitrary-precision decimal text helpers. Values are handled as canonical decimal strings
/// only; no <see cref="double"/> or fixed-width <see cref="decimal"/> conversion is used.
/// </summary>
public static class DecimalText
{
    public const string CanonicalPattern = @"^-?(0|[1-9][0-9]*)(\.[0-9]+)?$";
    public const string IntegerPattern = @"^-?(0|[1-9][0-9]*)$";

    private static readonly Regex CanonicalRegex = new(@"\A-?(0|[1-9][0-9]*)(\.[0-9]+)?\z", RegexOptions.CultureInvariant);
    private static readonly Regex IntegerRegex = new(@"\A-?(0|[1-9][0-9]*)\z", RegexOptions.CultureInvariant);

    /// <summary>
    /// Reads a canonical decimal string or a plain JSON number literal (no exponent notation).
    /// Rejects NaN, Infinity, scientific notation and non-canonical strings such as leading zeros.
    /// </summary>
    public static bool TryReadCanonical(JsonElement value, out string text, out string? error)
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

    public static bool TryReadCanonical(string? raw, out string text, out string? error)
    {
        text = string.Empty;
        if (raw is null || !CanonicalRegex.IsMatch(raw))
        {
            error = "Value must be a canonical decimal string such as \"123.45\" or \"-0.01\".";
            return false;
        }

        text = raw;
        error = null;
        return true;
    }

    public static bool IsCanonicalInteger(JsonElement value) =>
        value.ValueKind == JsonValueKind.Number && IntegerRegex.IsMatch(value.GetRawText());

    public static bool TryReadInteger(JsonElement value, out string text)
    {
        if (value.ValueKind == JsonValueKind.Number && IntegerRegex.IsMatch(value.GetRawText()))
        {
            text = value.GetRawText();
            return true;
        }

        text = string.Empty;
        return false;
    }

    public static bool TryParseBigInteger(string canonicalDecimalOrInteger, out BigInteger value)
    {
        value = BigInteger.Zero;
        if (!CanonicalRegex.IsMatch(canonicalDecimalOrInteger))
        {
            return false;
        }

        var dotIndex = canonicalDecimalOrInteger.IndexOf('.');
        var integerPart = dotIndex >= 0 ? canonicalDecimalOrInteger[..dotIndex] : canonicalDecimalOrInteger;
        return BigInteger.TryParse(integerPart, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out value);
    }

    /// <summary>
    /// Compares two canonical decimal strings numerically without any precision loss.
    /// Returns -1, 0 or 1. Returns null when either input is not canonical.
    /// </summary>
    public static int? Compare(string left, string right)
    {
        if (!CanonicalRegex.IsMatch(left) || !CanonicalRegex.IsMatch(right))
        {
            return null;
        }

        var leftNegative = left.StartsWith('-');
        var rightNegative = right.StartsWith('-');
        var leftBody = leftNegative ? left[1..] : left;
        var rightBody = rightNegative ? right[1..] : right;

        var leftZero = IsZero(leftBody);
        var rightZero = IsZero(rightBody);
        if (leftZero && rightZero)
        {
            return 0;
        }

        if (leftNegative != rightNegative)
        {
            return leftNegative ? -1 : 1;
        }

        var magnitude = CompareMagnitude(leftBody, rightBody);
        return leftNegative ? -magnitude : magnitude;
    }

    private static bool IsZero(string body)
    {
        foreach (var character in body)
        {
            if (character is not ('0' or '.'))
            {
                return false;
            }
        }

        return true;
    }

    private static int CompareMagnitude(string leftBody, string rightBody)
    {
        var leftDot = leftBody.IndexOf('.');
        var rightDot = rightBody.IndexOf('.');
        var leftInteger = leftDot >= 0 ? leftBody[..leftDot] : leftBody;
        var rightInteger = rightDot >= 0 ? rightBody[..rightDot] : rightBody;
        var leftFraction = leftDot >= 0 ? leftBody[(leftDot + 1)..] : string.Empty;
        var rightFraction = rightDot >= 0 ? rightBody[(rightDot + 1)..] : string.Empty;

        leftInteger = leftInteger.TrimStart('0');
        rightInteger = rightInteger.TrimStart('0');

        if (leftInteger.Length != rightInteger.Length)
        {
            return leftInteger.Length < rightInteger.Length ? -1 : 1;
        }

        var integerComparison = string.CompareOrdinal(leftInteger, rightInteger);
        if (integerComparison != 0)
        {
            return integerComparison < 0 ? -1 : 1;
        }

        var maxFractionLength = Math.Max(leftFraction.Length, rightFraction.Length);
        for (var index = 0; index < maxFractionLength; index++)
        {
            var leftDigit = index < leftFraction.Length ? leftFraction[index] : '0';
            var rightDigit = index < rightFraction.Length ? rightFraction[index] : '0';
            if (leftDigit != rightDigit)
            {
                return leftDigit < rightDigit ? -1 : 1;
            }
        }

        return 0;
    }
}
