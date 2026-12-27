using System.Text.Json;
using LowCodePlatform.Definition.Application.Abstractions;
using LowCodePlatform.Definition.Contracts;

namespace LowCodePlatform.Definition.Application.Validation;

/// <summary>
/// SV-007: reference fields must point to an existing target entity.
/// </summary>
public sealed class ReferenceValidator : IDefinitionValidator
{
    public string Name => "reference";

    public Task<IReadOnlyList<Diagnostic>> ValidateAsync(
        DefinitionValidationContext context,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(context);
        cancellationToken.ThrowIfCancellationRequested();

        var diagnostics = new List<Diagnostic>();
        var entityLookup = DefinitionValidationHelpers.BuildEntityLookup(context);

        foreach (var entity in DefinitionValidationHelpers.OfType(context, DefinitionContractConstants.TypeEntity))
        {
            foreach (var (index, field) in DefinitionValidationHelpers.GetFields(entity))
            {
                var typeId = DefinitionValidationHelpers.GetStringOrNull(field, "type");
                if (!string.Equals(typeId, "reference", StringComparison.Ordinal))
                {
                    continue;
                }

                string? targetEntityId = null;
                if (DefinitionValidationHelpers.TryGetObject(field, "type_config", out var typeConfig))
                {
                    targetEntityId = DefinitionValidationHelpers.GetStringOrNull(typeConfig, "target_entity_id");
                }

                if (string.IsNullOrEmpty(targetEntityId) || !entityLookup.ContainsKey(targetEntityId))
                {
                    diagnostics.Add(DefinitionValidationHelpers.Error(
                        DiagnosticCode.ReferenceTargetEntityNotFound,
                        entity.DefinitionId,
                        $"content.fields[{index}].type_config.target_entity_id",
                        $"Reference field target entity '{targetEntityId}' does not exist.",
                        targetEntityId));
                }
            }
        }

        return Task.FromResult<IReadOnlyList<Diagnostic>>(diagnostics);
    }
}
