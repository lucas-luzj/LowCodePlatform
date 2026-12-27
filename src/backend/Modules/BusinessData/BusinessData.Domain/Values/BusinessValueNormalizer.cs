using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using LowCodePlatform.BusinessData.Contracts;

namespace LowCodePlatform.BusinessData.Domain.Values;

/// <summary>
/// Normalizes business values into their canonical JSON representation.
/// Decimal, money.amount and quantity.value always become canonical decimal strings so that
/// no binary floating point rounding can occur; date and datetime keep their distinct semantics.
/// </summary>
public static class BusinessValueNormalizer
{
    private static readonly Regex DateRegex = new(@"\A\d{4}-\d{2}-\d{2}\z", RegexOptions.CultureInvariant);
    private static readonly Regex DateTimeRegex = new(
        @"\A\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}(\.\d{1,7})?(Z|[+-]\d{2}:\d{2})\z",
        RegexOptions.CultureInvariant);

    public static bool TryNormalize(
        string logicalType,
        JsonElement value,
        out JsonElement normalized,
        out string? error)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(logicalType);

        switch (logicalType)
        {
            case "decimal":
                return TryNormalizeDecimal(value, out normalized, out error);

            case "money":
                return TryNormalizeMoney(value, out normalized, out error);

            case "quantity":
                return TryNormalizeQuantity(value, out normalized, out error);

            case "date":
            case "datetime":
                return TryNormalizeTemporal(logicalType, value, out normalized, out error);

            default:
                normalized = value.Clone();
                error = null;
                return true;
        }
    }

    private static bool TryNormalizeTemporal(
        string logicalType,
        JsonElement value,
        out JsonElement normalized,
        out string? error)
    {
        normalized = default;
        error = null;
        if (value.ValueKind != JsonValueKind.String || value.GetString() is not { } text)
        {
            error = $"{logicalType} value must be a string.";
            return false;
        }

        if (string.Equals(logicalType, "date", StringComparison.Ordinal))
        {
            if (!DateRegex.IsMatch(text)
                || !DateOnly.TryParseExact(text, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _))
            {
                error = "Date value must be a valid yyyy-MM-dd calendar date.";
                return false;
            }
        }
        else
        {
            if (!DateTimeRegex.IsMatch(text)
                || !DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.None, out _))
            {
                error = "DateTime value must be a valid RFC 3339 instant with timezone offset.";
                return false;
            }
        }

        // Date and datetime are deliberately kept verbatim; no timezone or format rewriting occurs.
        normalized = value.Clone();
        return true;
    }

    private static bool TryNormalizeDecimal(JsonElement value, out JsonElement normalized, out string? error)
    {
        if (!DecimalText.TryReadCanonical(value, out var text, out error))
        {
            normalized = default;
            return false;
        }

        normalized = JsonSerializer.SerializeToElement(text);
        return true;
    }

    private static bool TryNormalizeMoney(JsonElement value, out JsonElement normalized, out string? error)
    {
        normalized = default;
        error = null;
        if (value.ValueKind != JsonValueKind.Object)
        {
            error = "Money value must be an object with an 'amount' member.";
            return false;
        }

        if (!value.TryGetProperty("amount", out var amountElement)
            || !DecimalText.TryReadCanonical(amountElement, out var amountText, out error))
        {
            error ??= "Money value requires an 'amount' member.";
            return false;
        }

        string? currency = null;
        if (value.TryGetProperty("currency", out var currencyElement))
        {
            if (currencyElement.ValueKind != JsonValueKind.String)
            {
                error = "Money value currency must be a string.";
                return false;
            }

            currency = currencyElement.GetString();
        }

        normalized = WriteObject(writer =>
        {
            writer.WriteString("amount", amountText);
            if (currency is not null)
            {
                writer.WriteString("currency", currency);
            }
        });
        error = null;
        return true;
    }

    private static bool TryNormalizeQuantity(JsonElement value, out JsonElement normalized, out string? error)
    {
        normalized = default;
        error = null;
        if (value.ValueKind != JsonValueKind.Object)
        {
            error = "Quantity value must be an object with a 'value' member.";
            return false;
        }

        if (!value.TryGetProperty("value", out var quantityElement)
            || !DecimalText.TryReadCanonical(quantityElement, out var quantityText, out error))
        {
            error ??= "Quantity value requires a 'value' member.";
            return false;
        }

        string? unit = null;
        if (value.TryGetProperty("unit", out var unitElement))
        {
            if (unitElement.ValueKind != JsonValueKind.String)
            {
                error = "Quantity value unit must be a string.";
                return false;
            }

            unit = unitElement.GetString();
        }

        normalized = WriteObject(writer =>
        {
            writer.WriteString("value", quantityText);
            if (unit is not null)
            {
                writer.WriteString("unit", unit);
            }
        });
        error = null;
        return true;
    }

    private static JsonElement WriteObject(Action<Utf8JsonWriter> writeProperties)
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = false }))
        {
            writer.WriteStartObject();
            writeProperties(writer);
            writer.WriteEndObject();
        }

        using var document = JsonDocument.Parse(stream.ToArray());
        return document.RootElement.Clone();
    }
}
