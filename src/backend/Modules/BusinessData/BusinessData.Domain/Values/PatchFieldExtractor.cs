using System.Text.Json;
using LowCodePlatform.BusinessData.Contracts;

namespace LowCodePlatform.BusinessData.Domain.Values;

/// <summary>
/// Parses a request JSON object into a tri-state field map. Missing fields are absent from
/// the dictionary, explicit JSON <c>null</c> becomes <see cref="PatchFieldState.Null"/> and
/// every other value becomes <see cref="PatchFieldState.Value"/>; Missing and Null are never conflated.
/// </summary>
public static class PatchFieldExtractor
{
    public static IReadOnlyDictionary<string, PatchFieldValue> Extract(JsonElement data)
    {
        if (data.ValueKind != JsonValueKind.Object)
        {
            throw new ArgumentException("Patch data must be a JSON object.", nameof(data));
        }

        var result = new Dictionary<string, PatchFieldValue>(StringComparer.Ordinal);
        foreach (var property in data.EnumerateObject())
        {
            result[property.Name] = PatchFieldValue.FromValue(property.Value);
        }

        return result;
    }
}
