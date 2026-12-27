using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using LowCodePlatform.BusinessData.Contracts;
using LowCodePlatform.BusinessData.Domain.Values;

namespace LowCodePlatform.BusinessData.Domain.Validation;

public sealed record FieldConstraintViolation(string Code, string Message);

/// <summary>
/// Evaluates the A-1 <c>constraints</c> block (min_length, max_length, pattern, min, max)
/// against an already normalized field value. Nullability is handled by the value validator.
/// </summary>
public static class FieldConstraintValidator
{
    private static readonly TimeSpan RegexTimeout = TimeSpan.FromSeconds(1);

    public static IReadOnlyList<FieldConstraintViolation> Validate(
        string logicalType,
        JsonElement normalizedValue,
        JsonElement? constraints)
    {
        var violations = new List<FieldConstraintViolation>();
        if (constraints is null || constraints.Value.ValueKind != JsonValueKind.Object)
        {
            return violations;
        }

        var constraint = constraints.Value;
        ValidateStringConstraints(constraint, normalizedValue, violations);
        ValidatePatternConstraint(constraint, normalizedValue, violations);
        ValidateRangeConstraint(logicalType, constraint, normalizedValue, violations);
        return violations;
    }

    private static void ValidateStringConstraints(
        JsonElement constraints,
        JsonElement value,
        List<FieldConstraintViolation> violations)
    {
        if (value.ValueKind != JsonValueKind.String)
        {
            return;
        }

        var text = value.GetString() ?? string.Empty;
        if (TryGetNonNegativeInt(constraints, "min_length", out var minLength) && text.Length < minLength)
        {
            violations.Add(new FieldConstraintViolation(
                BusinessDataErrorCodes.FieldValueOutOfRange,
                $"Value length {text.Length} is less than min_length {minLength}."));
        }

        if (TryGetNonNegativeInt(constraints, "max_length", out var maxLength) && text.Length > maxLength)
        {
            violations.Add(new FieldConstraintViolation(
                BusinessDataErrorCodes.FieldValueOutOfRange,
                $"Value length {text.Length} exceeds max_length {maxLength}."));
        }
    }

    private static void ValidatePatternConstraint(
        JsonElement constraints,
        JsonElement value,
        List<FieldConstraintViolation> violations)
    {
        if (value.ValueKind != JsonValueKind.String
            || !constraints.TryGetProperty("pattern", out var patternElement)
            || patternElement.ValueKind != JsonValueKind.String)
        {
            return;
        }

        var pattern = patternElement.GetString();
        if (pattern is null)
        {
            return;
        }

        var text = value.GetString() ?? string.Empty;
        try
        {
            if (!Regex.IsMatch(text, pattern, RegexOptions.CultureInvariant, RegexTimeout))
            {
                violations.Add(new FieldConstraintViolation(
                    BusinessDataErrorCodes.FieldFormatInvalid,
                    $"Value does not match the required pattern '{pattern}'."));
            }
        }
        catch (ArgumentException)
        {
            violations.Add(new FieldConstraintViolation(
                BusinessDataErrorCodes.FieldFormatInvalid,
                $"Field constraint pattern '{pattern}' is not a valid regular expression."));
        }
        catch (RegexMatchTimeoutException)
        {
            violations.Add(new FieldConstraintViolation(
                BusinessDataErrorCodes.FieldFormatInvalid,
                "Value pattern evaluation timed out."));
        }
    }

    private static void ValidateRangeConstraint(
        string logicalType,
        JsonElement constraints,
        JsonElement value,
        List<FieldConstraintViolation> violations)
    {
        if (!constraints.TryGetProperty("min", out _)
            && !constraints.TryGetProperty("max", out _))
        {
            return;
        }

        switch (logicalType)
        {
            case "integer":
            case "decimal":
            case "money":
            case "quantity":
                CompareDecimalRange(logicalType, constraints, value, violations);
                break;

            case "date":
                CompareDateRange(constraints, value, violations);
                break;

            case "datetime":
                CompareDateTimeRange(constraints, value, violations);
                break;
        }
    }

    private static void CompareDecimalRange(
        string logicalType,
        JsonElement constraints,
        JsonElement value,
        List<FieldConstraintViolation> violations)
    {
        var valueText = ExtractDecimalText(logicalType, value);
        if (valueText is null)
        {
            return;
        }

        if (constraints.TryGetProperty("min", out var minElement)
            && TryReadBoundDecimal(minElement, out var minText)
            && DecimalText.Compare(valueText, minText) is < 0)
        {
            violations.Add(new FieldConstraintViolation(
                BusinessDataErrorCodes.FieldValueOutOfRange,
                $"Value {valueText} is less than the minimum {minText}."));
        }

        if (constraints.TryGetProperty("max", out var maxElement)
            && TryReadBoundDecimal(maxElement, out var maxText)
            && DecimalText.Compare(valueText, maxText) is > 0)
        {
            violations.Add(new FieldConstraintViolation(
                BusinessDataErrorCodes.FieldValueOutOfRange,
                $"Value {valueText} exceeds the maximum {maxText}."));
        }
    }

    private static void CompareDateRange(
        JsonElement constraints,
        JsonElement value,
        List<FieldConstraintViolation> violations)
    {
        if (value.ValueKind != JsonValueKind.String)
        {
            return;
        }

        var text = value.GetString();
        if (text is null)
        {
            return;
        }

        if (constraints.TryGetProperty("min", out var minElement)
            && minElement.ValueKind == JsonValueKind.String
            && minElement.GetString() is { } minText
            && CompareDates(text, minText) is < 0)
        {
            violations.Add(new FieldConstraintViolation(
                BusinessDataErrorCodes.FieldValueOutOfRange,
                $"Date {text} is earlier than the minimum {minText}."));
        }

        if (constraints.TryGetProperty("max", out var maxElement)
            && maxElement.ValueKind == JsonValueKind.String
            && maxElement.GetString() is { } maxText
            && CompareDates(text, maxText) is > 0)
        {
            violations.Add(new FieldConstraintViolation(
                BusinessDataErrorCodes.FieldValueOutOfRange,
                $"Date {text} is later than the maximum {maxText}."));
        }
    }

    private static void CompareDateTimeRange(
        JsonElement constraints,
        JsonElement value,
        List<FieldConstraintViolation> violations)
    {
        if (value.ValueKind != JsonValueKind.String)
        {
            return;
        }

        var text = value.GetString();
        if (text is null)
        {
            return;
        }

        if (constraints.TryGetProperty("min", out var minElement)
            && minElement.ValueKind == JsonValueKind.String
            && minElement.GetString() is { } minText
            && CompareDateTimes(text, minText) is < 0)
        {
            violations.Add(new FieldConstraintViolation(
                BusinessDataErrorCodes.FieldValueOutOfRange,
                $"DateTime {text} is earlier than the minimum {minText}."));
        }

        if (constraints.TryGetProperty("max", out var maxElement)
            && maxElement.ValueKind == JsonValueKind.String
            && maxElement.GetString() is { } maxText
            && CompareDateTimes(text, maxText) is > 0)
        {
            violations.Add(new FieldConstraintViolation(
                BusinessDataErrorCodes.FieldValueOutOfRange,
                $"DateTime {text} is later than the maximum {maxText}."));
        }
    }

    private static string? ExtractDecimalText(string logicalType, JsonElement value)
    {
        switch (logicalType)
        {
            case "integer":
                return value.ValueKind == JsonValueKind.Number && DecimalText.TryReadCanonical(value, out var integerText, out _)
                    ? integerText
                    : null;

            case "decimal":
                return value.ValueKind == JsonValueKind.String && value.GetString() is { } decimalText
                    ? decimalText
                    : null;

            case "money":
                return value.ValueKind == JsonValueKind.Object
                    && value.TryGetProperty("amount", out var amount)
                    && amount.ValueKind == JsonValueKind.String
                    ? amount.GetString()
                    : null;

            case "quantity":
                return value.ValueKind == JsonValueKind.Object
                    && value.TryGetProperty("value", out var quantity)
                    && quantity.ValueKind == JsonValueKind.String
                    ? quantity.GetString()
                    : null;

            default:
                return null;
        }
    }

    private static bool TryReadBoundDecimal(JsonElement element, out string text)
    {
        text = string.Empty;
        switch (element.ValueKind)
        {
            case JsonValueKind.String:
            {
                var raw = element.GetString();
                return raw is not null && DecimalText.TryReadCanonical(raw, out text, out _);
            }

            case JsonValueKind.Number:
                return DecimalText.TryReadCanonical(element, out text, out _);

            default:
                return false;
        }
    }

    private static int? CompareDates(string left, string right)
    {
        if (DateOnly.TryParseExact(left, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var leftDate)
            && DateOnly.TryParseExact(right, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var rightDate))
        {
            return leftDate.CompareTo(rightDate);
        }

        return string.CompareOrdinal(left, right);
    }

    private static int? CompareDateTimes(string left, string right)
    {
        if (DateTimeOffset.TryParse(left, CultureInfo.InvariantCulture, DateTimeStyles.None, out var leftInstant)
            && DateTimeOffset.TryParse(right, CultureInfo.InvariantCulture, DateTimeStyles.None, out var rightInstant))
        {
            return leftInstant.UtcDateTime.CompareTo(rightInstant.UtcDateTime);
        }

        return string.CompareOrdinal(left, right);
    }

    private static bool TryGetNonNegativeInt(JsonElement element, string name, out int value)
    {
        value = 0;
        return element.TryGetProperty(name, out var property)
            && property.ValueKind == JsonValueKind.Number
            && property.TryGetInt32(out value)
            && value >= 0;
    }
}
