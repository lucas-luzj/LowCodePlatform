using System.Text.Json;
using LowCodePlatform.Definition.Application.Abstractions;
using LowCodePlatform.Definition.Contracts;

namespace LowCodePlatform.Definition.Application.Validation;

/// <summary>
/// SV-001: application definition IDs must be unique and every referenced
/// entity/relationship definition must exist in the validation context.
/// </summary>
public sealed class ApplicationValidator : IDefinitionValidator
{
    public string Name => "application";

    public Task<IReadOnlyList<Diagnostic>> ValidateAsync(
        DefinitionValidationContext context,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(context);
        cancellationToken.ThrowIfCancellationRequested();

        var diagnostics = new List<Diagnostic>();
        var applications = DefinitionValidationHelpers.OfType(context, DefinitionContractConstants.TypeApplication);
        var seenApplicationIds = new HashSet<string>(StringComparer.Ordinal);

        foreach (var application in applications)
        {
            if (!seenApplicationIds.Add(application.DefinitionId))
            {
                diagnostics.Add(DefinitionValidationHelpers.Error(
                    DiagnosticCode.ApplicationIdDuplicate,
                    application.DefinitionId,
                    "definition_id",
                    $"Application definition ID '{application.DefinitionId}' is duplicated.",
                    application.DefinitionId));
            }
        }

        var entityIds = new HashSet<string>(
            DefinitionValidationHelpers.OfType(context, DefinitionContractConstants.TypeEntity)
                .Select(definition => definition.DefinitionId),
            StringComparer.Ordinal);
        var relationshipIds = new HashSet<string>(
            DefinitionValidationHelpers.OfType(context, DefinitionContractConstants.TypeRelationship)
                .Select(definition => definition.DefinitionId),
            StringComparer.Ordinal);

        foreach (var application in applications)
        {
            if (!DefinitionValidationHelpers.TryGetContentObject(application, out var content)
                || !DefinitionValidationHelpers.TryGetObject(content, "definition_references", out var references))
            {
                continue;
            }

            ValidateReferenceArray(
                application.DefinitionId,
                references,
                "entities",
                entityIds,
                diagnostics);
            ValidateReferenceArray(
                application.DefinitionId,
                references,
                "relationships",
                relationshipIds,
                diagnostics);
        }

        return Task.FromResult<IReadOnlyList<Diagnostic>>(diagnostics);
    }

    private static void ValidateReferenceArray(
        string applicationDefinitionId,
        JsonElement references,
        string propertyName,
        IReadOnlySet<string> knownIds,
        List<Diagnostic> diagnostics)
    {
        if (!references.TryGetProperty(propertyName, out var array) || array.ValueKind != JsonValueKind.Array)
        {
            return;
        }

        var index = 0;
        foreach (var item in array.EnumerateArray())
        {
            if (item.ValueKind == JsonValueKind.String)
            {
                var referencedId = item.GetString();
                if (string.IsNullOrEmpty(referencedId) || !knownIds.Contains(referencedId))
                {
                    diagnostics.Add(DefinitionValidationHelpers.Error(
                        DiagnosticCode.ApplicationReferenceNotFound,
                        applicationDefinitionId,
                        $"content.definition_references.{propertyName}[{index}]",
                        $"Application references '{propertyName}' definition '{referencedId}' which does not exist.",
                        referencedId));
                }
            }

            index++;
        }
    }
}
