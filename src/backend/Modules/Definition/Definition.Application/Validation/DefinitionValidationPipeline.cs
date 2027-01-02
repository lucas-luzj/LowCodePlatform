using LowCodePlatform.Definition.Application.Abstractions;
using LowCodePlatform.Definition.Contracts;

namespace LowCodePlatform.Definition.Application.Validation;

/// <summary>
/// Composes the semantic validators into a deterministic, in-memory pipeline.
/// The pipeline never accesses I/O and never mutates the supplied definitions.
/// </summary>
public sealed class DefinitionValidationPipeline : IDefinitionValidator
{
    private readonly IReadOnlyList<IDefinitionValidator> _validators;

    public DefinitionValidationPipeline(IEnumerable<IDefinitionValidator> validators)
    {
        ArgumentNullException.ThrowIfNull(validators);
        _validators = validators.ToList();
    }

    public string Name => "pipeline";

    public IReadOnlyList<IDefinitionValidator> Validators => _validators;

    public static DefinitionValidationPipeline CreateDefault() =>
        new(
        [
            new ApplicationValidator(),
            new EntityValidator(),
            new FieldValidator(),
            new ComputedFieldDefinitionValidator(),
            new ReferenceValidator(),
            new RelationshipValidator(),
            new VersionValidator()
        ]);

    public async Task<IReadOnlyList<Diagnostic>> ValidateAsync(
        DefinitionValidationContext context,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(context);

        var diagnostics = new List<Diagnostic>();
        foreach (var validator in _validators)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var validatorDiagnostics = await validator.ValidateAsync(context, cancellationToken).ConfigureAwait(false);
            if (validatorDiagnostics.Count > 0)
            {
                diagnostics.AddRange(validatorDiagnostics);
            }
        }

        return diagnostics;
    }
}
