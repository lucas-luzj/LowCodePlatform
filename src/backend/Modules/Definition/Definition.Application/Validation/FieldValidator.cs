using System.Text.Json;
using LowCodePlatform.Definition.Application.Abstractions;
using LowCodePlatform.Definition.Contracts;
using LowCodePlatform.Definition.Domain.FieldTypes;

namespace LowCodePlatform.Definition.Application.Validation;

/// <summary>
/// SV-004: field IDs must be unique within an entity.
/// SV-005: field types must be registered in the field type registry.
/// SV-006: field default values must satisfy the field type.
/// SV-013: business fields must not shadow system field names.
/// </summary>
public sealed class FieldValidator : IDefinitionValidator
{
    public string Name => "field";

    public Task<IReadOnlyList<Diagnostic>> ValidateAsync(
        DefinitionValidationContext context,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(context);
        cancellationToken.ThrowIfCancellationRequested();

        var diagnostics = new List<Diagnostic>();
        var entities = DefinitionValidationHelpers.OfType(context, DefinitionContractConstants.TypeEntity);

        foreach (var entity in entities)
        {
            var seenFieldIds = new HashSet<string>(StringComparer.Ordinal);
            foreach (var (index, field) in DefinitionValidationHelpers.GetFields(entity))
            {
                var hasFieldId = DefinitionValidationHelpers.TryGetNonEmptyString(field, "field_id", out var fieldId);
                var pathPrefix = $"content.fields[{index}]";

                if (hasFieldId)
                {
                    if (!seenFieldIds.Add(fieldId))
                    {
                        diagnostics.Add(DefinitionValidationHelpers.Error(
                            DiagnosticCode.FieldIdDuplicate,
                            entity.DefinitionId,
                            $"{pathPrefix}.field_id",
                            $"Field ID '{fieldId}' is duplicated in entity '{entity.DefinitionId}'.",
                            entity.DefinitionId));
                    }

                    if (DefinitionContractConstants.SystemFieldNames.Contains(fieldId))
                    {
                        diagnostics.Add(DefinitionValidationHelpers.Error(
                            DiagnosticCode.FieldSystemNameConflict,
                            entity.DefinitionId,
                            $"{pathPrefix}.field_id",
                            $"Business field ID '{fieldId}' conflicts with a reserved system field name.",
                            entity.DefinitionId));
                    }
                }

                var typeId = DefinitionValidationHelpers.GetStringOrNull(field, "type");
                if (string.IsNullOrEmpty(typeId) || !context.FieldTypes.IsRegistered(typeId))
                {
                    diagnostics.Add(DefinitionValidationHelpers.Error(
                        DiagnosticCode.FieldTypeUnknown,
                        entity.DefinitionId,
                        $"{pathPrefix}.type",
                        $"Field type '{typeId}' is not registered.",
                        entity.DefinitionId));
                    continue;
                }

                ValidateDefaultValue(context, entity, field, fieldId, typeId, pathPrefix, diagnostics);
            }
        }

        return Task.FromResult<IReadOnlyList<Diagnostic>>(diagnostics);
    }

    private static void ValidateDefaultValue(
        DefinitionValidationContext context,
        DefinitionDocument entity,
        JsonElement field,
        string fieldId,
        string typeId,
        string pathPrefix,
        List<Diagnostic> diagnostics)
    {
        if (!field.TryGetProperty("default", out var defaultValue)
            || defaultValue.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined)
        {
            return;
        }

        var fieldType = context.FieldTypes.Get(typeId);
        if (fieldType is null)
        {
            return;
        }

        JsonElement? typeConfig = DefinitionValidationHelpers.TryGetObject(field, "type_config", out var config)
            ? config
            : null;
        JsonElement? constraints = DefinitionValidationHelpers.TryGetObject(field, "constraints", out var constraintElement)
            ? constraintElement
            : null;
        var isRequired = field.TryGetProperty("required", out var requiredElement)
            && requiredElement.ValueKind == JsonValueKind.True;

        var validationContext = new FieldValidationContext(
            fieldId,
            entity.DefinitionId,
            typeConfig,
            constraints,
            isRequired);
        var result = fieldType.ValidateValue(defaultValue, validationContext);
        if (!result.IsValid)
        {
            diagnostics.Add(DefinitionValidationHelpers.Error(
                DiagnosticCode.FieldDefaultInvalid,
                entity.DefinitionId,
                $"{pathPrefix}.default",
                $"Default value for field '{fieldId}' is invalid for type '{typeId}': {result.ErrorMessage ?? result.ErrorCode}",
                entity.DefinitionId));
        }
    }
}
