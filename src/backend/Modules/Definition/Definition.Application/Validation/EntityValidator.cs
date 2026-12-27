using LowCodePlatform.Definition.Application.Abstractions;
using LowCodePlatform.Definition.Contracts;

namespace LowCodePlatform.Definition.Application.Validation;

/// <summary>
/// SV-002: entity definition IDs must be unique.
/// SV-003: entity codes must be unique within the application.
/// </summary>
public sealed class EntityValidator : IDefinitionValidator
{
    public string Name => "entity";

    public Task<IReadOnlyList<Diagnostic>> ValidateAsync(
        DefinitionValidationContext context,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(context);
        cancellationToken.ThrowIfCancellationRequested();

        var diagnostics = new List<Diagnostic>();
        var entities = DefinitionValidationHelpers.OfType(context, DefinitionContractConstants.TypeEntity);

        var seenEntityIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var entity in entities)
        {
            if (!seenEntityIds.Add(entity.DefinitionId))
            {
                diagnostics.Add(DefinitionValidationHelpers.Error(
                    DiagnosticCode.EntityIdDuplicate,
                    entity.DefinitionId,
                    "definition_id",
                    $"Entity definition ID '{entity.DefinitionId}' is duplicated.",
                    entity.DefinitionId));
            }
        }

        var firstEntityByCode = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var entity in entities)
        {
            if (!DefinitionValidationHelpers.TryGetContentObject(entity, out var content)
                || !DefinitionValidationHelpers.TryGetNonEmptyString(content, "code", out var code))
            {
                continue;
            }

            if (firstEntityByCode.TryGetValue(code, out var firstEntityId))
            {
                diagnostics.Add(DefinitionValidationHelpers.Error(
                    DiagnosticCode.EntityCodeDuplicate,
                    entity.DefinitionId,
                    "content.code",
                    $"Entity code '{code}' is already used by entity '{firstEntityId}'.",
                    firstEntityId));
            }
            else
            {
                firstEntityByCode.Add(code, entity.DefinitionId);
            }
        }

        return Task.FromResult<IReadOnlyList<Diagnostic>>(diagnostics);
    }
}
