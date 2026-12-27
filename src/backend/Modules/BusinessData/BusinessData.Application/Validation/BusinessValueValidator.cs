using System.Text.Json;
using LowCodePlatform.BusinessData.Application.Abstractions;
using LowCodePlatform.BusinessData.Contracts;
using LowCodePlatform.BusinessData.Domain.Validation;
using LowCodePlatform.BusinessData.Domain.Values;
using LowCodePlatform.Definition.Contracts;
using LowCodePlatform.Definition.Domain.FieldTypes;

namespace LowCodePlatform.BusinessData.Application.Validation;

/// <summary>
/// Validates and normalizes a business record payload against an entity definition using the
/// A-1 field type registry plus the A-2 extended type / constraint rules. The validator is pure:
/// it performs no I/O and never mutates its input.
/// </summary>
public sealed class BusinessValueValidator : IBusinessValueValidator
{
    private readonly IFieldTypeRegistry _fieldTypes;

    public BusinessValueValidator(IFieldTypeRegistry fieldTypes)
    {
        _fieldTypes = fieldTypes ?? throw new ArgumentNullException(nameof(fieldTypes));
    }

    public ValidationResult Validate(
        StoredDefinitionRecord entityDefinition,
        JsonElement data,
        BusinessValidationMode mode,
        out JsonElement normalizedData)
    {
        ArgumentNullException.ThrowIfNull(entityDefinition);

        var diagnostics = new List<Diagnostic>();
        var normalizedValues = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        normalizedData = ParseElement("{}");

        if (data.ValueKind != JsonValueKind.Object)
        {
            diagnostics.Add(Error(
                BusinessDataErrorCodes.FieldValueInvalid,
                entityDefinition.DefinitionId,
                "data",
                "Business data must be a JSON object."));
            return ValidationResult.FromDiagnostics(diagnostics);
        }

        var fields = EntityFieldSchemaReader.Read(entityDefinition);
        var fieldsById = new Dictionary<string, EntityFieldSchema>(StringComparer.Ordinal);
        foreach (var field in fields)
        {
            fieldsById[field.FieldId] = field;
        }

        var patch = PatchFieldExtractor.Extract(data);
        foreach (var key in patch.Keys.OrderBy(name => name, StringComparer.Ordinal))
        {
            if (DefinitionContractConstants.SystemFieldNames.Contains(key))
            {
                diagnostics.Add(Error(
                    BusinessDataErrorCodes.SystemFieldWriteForbidden,
                    entityDefinition.DefinitionId,
                    $"data.{key}",
                    $"System field '{key}' cannot be written through business data."));
            }
            else if (!fieldsById.ContainsKey(key))
            {
                diagnostics.Add(Error(
                    BusinessDataErrorCodes.UnknownField,
                    entityDefinition.DefinitionId,
                    $"data.{key}",
                    $"Field '{key}' is not defined on entity '{entityDefinition.DefinitionId}'."));
            }
        }

        foreach (var field in fields)
        {
            var path = $"data.{field.FieldId}";
            var state = patch.TryGetValue(field.FieldId, out var patchValue)
                ? patchValue
                : PatchFieldValue.Missing;

            if (mode == BusinessValidationMode.Create)
            {
                ApplyCreateField(field, state, entityDefinition, path, normalizedValues, diagnostics);
            }
            else
            {
                ApplyUpdateField(field, state, entityDefinition, path, normalizedValues, diagnostics);
            }
        }

        normalizedData = BuildNormalizedData(fields, normalizedValues);
        return ValidationResult.FromDiagnostics(diagnostics);
    }

    private void ApplyCreateField(
        EntityFieldSchema field,
        PatchFieldValue patchValue,
        StoredDefinitionRecord entityDefinition,
        string path,
        Dictionary<string, JsonElement> normalizedValues,
        List<Diagnostic> diagnostics)
    {
        switch (patchValue.State)
        {
            case PatchFieldState.Missing:
                if (field.HasDefault)
                {
                    ApplyDefaultValue(field, entityDefinition, path, normalizedValues, diagnostics);
                }
                else if (field.Required)
                {
                    diagnostics.Add(Error(
                        BusinessDataErrorCodes.FieldRequired,
                        entityDefinition.DefinitionId,
                        path,
                        $"Field '{field.FieldId}' is required."));
                }

                break;

            case PatchFieldState.Null:
                if (!field.Nullable)
                {
                    diagnostics.Add(Error(
                        BusinessDataErrorCodes.FieldNullNotAllowed,
                        entityDefinition.DefinitionId,
                        path,
                        $"Field '{field.FieldId}' does not allow null."));
                }
                else
                {
                    normalizedValues[field.FieldId] = ParseElement("null");
                }

                break;

            case PatchFieldState.Value:
                ValidateAndStore(field, patchValue.Value, entityDefinition, path, normalizedValues, diagnostics);
                break;
        }
    }

    private void ApplyUpdateField(
        EntityFieldSchema field,
        PatchFieldValue patchValue,
        StoredDefinitionRecord entityDefinition,
        string path,
        Dictionary<string, JsonElement> normalizedValues,
        List<Diagnostic> diagnostics)
    {
        switch (patchValue.State)
        {
            case PatchFieldState.Missing:
                // Update keeps the existing value; defaults are never re-applied.
                break;

            case PatchFieldState.Null:
                if (field.Readonly)
                {
                    diagnostics.Add(Error(
                        BusinessDataErrorCodes.FieldReadOnly,
                        entityDefinition.DefinitionId,
                        path,
                        $"Field '{field.FieldId}' is read-only and cannot be modified."));
                }
                else if (!field.Nullable)
                {
                    diagnostics.Add(Error(
                        BusinessDataErrorCodes.FieldNullNotAllowed,
                        entityDefinition.DefinitionId,
                        path,
                        $"Field '{field.FieldId}' does not allow null."));
                }
                else
                {
                    normalizedValues[field.FieldId] = ParseElement("null");
                }

                break;

            case PatchFieldState.Value:
                if (field.Readonly)
                {
                    diagnostics.Add(Error(
                        BusinessDataErrorCodes.FieldReadOnly,
                        entityDefinition.DefinitionId,
                        path,
                        $"Field '{field.FieldId}' is read-only and cannot be modified."));
                }
                else
                {
                    ValidateAndStore(field, patchValue.Value, entityDefinition, path, normalizedValues, diagnostics);
                }

                break;
        }
    }

    private void ApplyDefaultValue(
        EntityFieldSchema field,
        StoredDefinitionRecord entityDefinition,
        string path,
        Dictionary<string, JsonElement> normalizedValues,
        List<Diagnostic> diagnostics)
    {
        var defaultDiagnostics = new List<Diagnostic>();
        if (ValidateAndStore(field, field.DefaultValue, entityDefinition, path, normalizedValues, defaultDiagnostics))
        {
            return;
        }

        normalizedValues.Remove(field.FieldId);
        diagnostics.Add(Error(
            DiagnosticCode.FieldDefaultInvalid,
            entityDefinition.DefinitionId,
            path,
            $"Default value for field '{field.FieldId}' is invalid: {string.Join("; ", defaultDiagnostics.Select(item => item.Message))}"));
    }

    private bool ValidateAndStore(
        EntityFieldSchema field,
        JsonElement value,
        StoredDefinitionRecord entityDefinition,
        string path,
        Dictionary<string, JsonElement> normalizedValues,
        List<Diagnostic> diagnostics)
    {
        var fieldType = _fieldTypes.Get(field.LogicalType);
        if (fieldType is null)
        {
            diagnostics.Add(Error(
                BusinessDataErrorCodes.FieldValueInvalid,
                entityDefinition.DefinitionId,
                path,
                $"Field type '{field.LogicalType}' is not registered."));
            return false;
        }

        if (fieldType.IsDefinedOnly)
        {
            var extendedResult = ExtendedFieldValueValidators.Validate(field.LogicalType, value);
            if (!extendedResult.IsValid)
            {
                diagnostics.Add(Error(
                    BusinessDataErrorCodes.FieldValueInvalid,
                    entityDefinition.DefinitionId,
                    path,
                    extendedResult.ErrorMessage ?? $"Field '{field.FieldId}' value is invalid."));
                return false;
            }
        }
        else
        {
            var context = new FieldValidationContext(
                FieldId: field.FieldId,
                EntityId: entityDefinition.DefinitionId,
                TypeConfig: field.TypeConfig,
                Constraints: field.Constraints,
                IsRequired: field.Required);
            var typeResult = fieldType.ValidateValue(value, context);
            if (!typeResult.IsValid)
            {
                diagnostics.Add(Error(
                    BusinessDataErrorCodes.FieldValueInvalid,
                    entityDefinition.DefinitionId,
                    path,
                    typeResult.ErrorMessage ?? $"Field '{field.FieldId}' value is invalid."));
                return false;
            }
        }

        if (!BusinessValueNormalizer.TryNormalize(field.LogicalType, value, out var normalized, out var normalizeError))
        {
            diagnostics.Add(Error(
                BusinessDataErrorCodes.FieldValueInvalid,
                entityDefinition.DefinitionId,
                path,
                normalizeError ?? $"Field '{field.FieldId}' value could not be normalized."));
            return false;
        }

        var violations = FieldConstraintValidator.Validate(field.LogicalType, normalized, field.Constraints);
        if (violations.Count > 0)
        {
            foreach (var violation in violations)
            {
                diagnostics.Add(Error(violation.Code, entityDefinition.DefinitionId, path, violation.Message));
            }

            return false;
        }

        normalizedValues[field.FieldId] = normalized;
        return true;
    }

    private static JsonElement BuildNormalizedData(
        IReadOnlyList<EntityFieldSchema> fields,
        IReadOnlyDictionary<string, JsonElement> normalizedValues)
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = false }))
        {
            writer.WriteStartObject();
            foreach (var field in fields)
            {
                if (!normalizedValues.TryGetValue(field.FieldId, out var value))
                {
                    continue;
                }

                writer.WritePropertyName(field.FieldId);
                value.WriteTo(writer);
            }

            writer.WriteEndObject();
        }

        using var document = JsonDocument.Parse(stream.ToArray());
        return document.RootElement.Clone();
    }

    private static JsonElement ParseElement(string json)
    {
        using var document = JsonDocument.Parse(json);
        return document.RootElement.Clone();
    }

    private static Diagnostic Error(string code, string? definitionId, string path, string message) =>
        new(code, DiagnosticSeverity.Error, definitionId, path, message);
}
