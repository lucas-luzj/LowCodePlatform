using System.Text.Json;
using LowCodePlatform.Definition.Application.Abstractions;
using LowCodePlatform.Definition.Contracts;
using LowCodePlatform.Definition.Domain.FieldTypes;

namespace LowCodePlatform.Api.Endpoints;

/// <summary>
/// Runs schema validation and the in-memory semantic validation pipeline for API
/// requests. Existing definitions are loaded through the repository abstraction so
/// endpoints never access the database directly.
/// </summary>
public sealed class DefinitionValidationCoordinator
{
    private static readonly JsonSerializerOptions DocumentSerializerOptions = new(JsonSerializerDefaults.General);

    private readonly IDefinitionSchemaValidator _schemaValidator;
    private readonly IDefinitionValidator _semanticValidator;
    private readonly IDefinitionRepository _definitions;
    private readonly IFieldTypeRegistry _fieldTypes;

    public DefinitionValidationCoordinator(
        IDefinitionSchemaValidator schemaValidator,
        IDefinitionValidator semanticValidator,
        IDefinitionRepository definitions,
        IFieldTypeRegistry fieldTypes)
    {
        _schemaValidator = schemaValidator;
        _semanticValidator = semanticValidator;
        _definitions = definitions;
        _fieldTypes = fieldTypes;
    }

    public ValidationResult ValidateSchema(JsonElement definition, string? expectedDefinitionType) =>
        _schemaValidator.Validate(definition, expectedDefinitionType);

    public async Task<ValidationResult> ValidateStoredAsync(
        StoredDefinitionRecord record,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(record);

        var element = JsonSerializer.SerializeToElement(record.Document, DocumentSerializerOptions);
        var schemaResult = _schemaValidator.Validate(element, record.DefinitionType);
        if (!schemaResult.Valid)
        {
            return schemaResult;
        }

        return await ValidateSemanticsAsync(record.ApplicationId, record.Document, cancellationToken).ConfigureAwait(false);
    }

    public Task<ValidationResult> ValidateCandidateAsync(
        string applicationId,
        DefinitionDocument candidate,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(applicationId);
        ArgumentNullException.ThrowIfNull(candidate);
        return ValidateSemanticsAsync(applicationId, candidate, cancellationToken);
    }

    private async Task<ValidationResult> ValidateSemanticsAsync(
        string applicationId,
        DefinitionDocument candidate,
        CancellationToken cancellationToken)
    {
        var existing = await _definitions.ListAsync(applicationId, null, cancellationToken).ConfigureAwait(false);
        var contextDefinitions = new List<DefinitionDocument>(existing.Count + 1);

        foreach (var stored in existing)
        {
            if (string.Equals(stored.DefinitionType, candidate.DefinitionType, StringComparison.Ordinal)
                && string.Equals(stored.DefinitionId, candidate.DefinitionId, StringComparison.Ordinal))
            {
                continue;
            }

            contextDefinitions.Add(stored.Document);
        }

        contextDefinitions.Add(candidate);

        var context = new DefinitionValidationContext
        {
            ApplicationId = applicationId,
            Definitions = contextDefinitions,
            FieldTypes = _fieldTypes
        };

        var diagnostics = await _semanticValidator.ValidateAsync(context, cancellationToken).ConfigureAwait(false);
        return ValidationResult.FromDiagnostics(diagnostics);
    }
}
