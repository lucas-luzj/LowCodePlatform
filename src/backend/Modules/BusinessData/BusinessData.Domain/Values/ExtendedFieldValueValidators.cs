using System.Text.Json;
using System.Text.RegularExpressions;
using LowCodePlatform.BusinessData.Contracts;
using LowCodePlatform.Definition.Domain.FieldTypes;

namespace LowCodePlatform.BusinessData.Domain.Values;

/// <summary>
/// Runtime value validation for the three field types that A-1 only defines as placeholders
/// (IsDefinedOnly = true): <c>file</c>, <c>array</c> and <c>object</c>.
/// </summary>
public static class ExtendedFieldValueValidators
{
    private const string FileIdProperty = "file_id";
    private const string FileNameProperty = "file_name";
    private const string MediaTypeProperty = "media_type";
    private const string SizeProperty = "size";

    private static readonly string[] AllowedFileProperties = [FileIdProperty, FileNameProperty, MediaTypeProperty, SizeProperty];

    private static readonly Regex UuidRegex = new(
        @"\A[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}\z",
        RegexOptions.CultureInvariant);

    public static FieldValueValidationResult Validate(string typeId, JsonElement value) =>
        typeId switch
        {
            "file" => ValidateFileReference(value),
            "array" => ValidateArray(value),
            "object" => ValidateObject(value),
            _ => Fail($"Unsupported extended field type '{typeId}'.")
        };

    public static FieldValueValidationResult ValidateFileReference(JsonElement value)
    {
        if (value.ValueKind != JsonValueKind.Object)
        {
            return Fail("File field value must be a JSON object with file_id, file_name, media_type and size.");
        }

        foreach (var property in value.EnumerateObject())
        {
            if (Array.IndexOf(AllowedFileProperties, property.Name) < 0)
            {
                return Fail($"File reference property '{property.Name}' is not allowed.");
            }
        }

        if (!value.TryGetProperty(FileIdProperty, out var fileId)
            || fileId.ValueKind != JsonValueKind.String
            || fileId.GetString() is not { } fileIdText
            || !UuidRegex.IsMatch(fileIdText)
            || !Guid.TryParseExact(fileIdText, "D", out _))
        {
            return Fail("File reference requires a valid UUID 'file_id'.");
        }

        if (!value.TryGetProperty(FileNameProperty, out var fileName)
            || fileName.ValueKind != JsonValueKind.String
            || string.IsNullOrWhiteSpace(fileName.GetString()))
        {
            return Fail("File reference requires a non-empty string 'file_name'.");
        }

        if (!value.TryGetProperty(MediaTypeProperty, out var mediaType)
            || mediaType.ValueKind != JsonValueKind.String
            || string.IsNullOrWhiteSpace(mediaType.GetString()))
        {
            return Fail("File reference requires a non-empty string 'media_type'.");
        }

        if (!value.TryGetProperty(SizeProperty, out var size)
            || !DecimalText.TryReadInteger(size, out var sizeText)
            || !DecimalText.TryParseBigInteger(sizeText, out var sizeValue)
            || sizeValue < 0)
        {
            return Fail("File reference requires a non-negative integer 'size'.");
        }

        return FieldValueValidationResult.Ok();
    }

    public static FieldValueValidationResult ValidateArray(JsonElement value) =>
        value.ValueKind == JsonValueKind.Array
            ? FieldValueValidationResult.Ok()
            : Fail("Array field value must be a JSON array.");

    public static FieldValueValidationResult ValidateObject(JsonElement value) =>
        value.ValueKind == JsonValueKind.Object
            ? FieldValueValidationResult.Ok()
            : Fail("Object field value must be a JSON object.");

    private static FieldValueValidationResult Fail(string message) =>
        FieldValueValidationResult.Fail(BusinessDataErrorCodes.FieldValueInvalid, message);
}
