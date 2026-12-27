using LowCodePlatform.Definition.Application.Abstractions;
using LowCodePlatform.Definition.Contracts;

namespace LowCodePlatform.Definition.Application.Validation;

/// <summary>
/// SV-015: definition versions must be >= 1 and every definition's application_id
/// must match the application context being validated.
/// </summary>
public sealed class VersionValidator : IDefinitionValidator
{
    public string Name => "version";

    public Task<IReadOnlyList<Diagnostic>> ValidateAsync(
        DefinitionValidationContext context,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(context);
        cancellationToken.ThrowIfCancellationRequested();

        var diagnostics = new List<Diagnostic>();

        foreach (var definition in context.Definitions)
        {
            if (definition.DefinitionVersion < 1)
            {
                diagnostics.Add(DefinitionValidationHelpers.Error(
                    DiagnosticCode.DefinitionVersionInvalid,
                    definition.DefinitionId,
                    "definition_version",
                    $"Definition version '{definition.DefinitionVersion}' must be greater than or equal to 1.",
                    definition.DefinitionId));
            }

            if (!string.Equals(definition.ApplicationId, context.ApplicationId, StringComparison.Ordinal))
            {
                diagnostics.Add(DefinitionValidationHelpers.Error(
                    DiagnosticCode.ApplicationContextMismatch,
                    definition.DefinitionId,
                    "application_id",
                    $"Definition application_id '{definition.ApplicationId}' does not match context application '{context.ApplicationId}'.",
                    context.ApplicationId));
            }
        }

        return Task.FromResult<IReadOnlyList<Diagnostic>>(diagnostics);
    }
}
