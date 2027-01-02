using System.Security.Cryptography;
using System.Text.Json;
using LowCodePlatform.BusinessModule.Contracts;

namespace LowCodePlatform.BusinessModule.Application.Services;

/// <summary>
/// R2-3a draft validation and compile-preview pipeline. It deliberately has no publish,
/// activation, upstream provisioning or runtime-resolution operation. Those remain unavailable
/// until the exact upstream versioned ports are frozen and implemented.
/// </summary>
public sealed class BusinessModuleDraftCompiler
{
    private static readonly JsonSerializerOptions ArtifactJsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower
    };

    private readonly IBusinessModuleSchemaValidator _schemaValidator;
    private readonly IBusinessModuleVersionReferenceResolver _referenceResolver;

    public BusinessModuleDraftCompiler(
        IBusinessModuleSchemaValidator schemaValidator,
        IBusinessModuleVersionReferenceResolver referenceResolver)
    {
        ArgumentNullException.ThrowIfNull(schemaValidator);
        ArgumentNullException.ThrowIfNull(referenceResolver);
        _schemaValidator = schemaValidator;
        _referenceResolver = referenceResolver;
    }

    public Task<BusinessModuleValidationResult> ValidateDraftAsync(
        JsonElement document,
        CancellationToken cancellationToken = default) =>
        ValidateDraftCoreAsync(document, resolveReferences: true, cancellationToken: cancellationToken);

    /// <summary>
    /// Validates the immutable draft document and its canonical hash without requiring
    /// upstream references to be published yet. This is the save-draft boundary only;
    /// validation/compile-preview still resolve every exact reference fail-closed.
    /// </summary>
    public Task<BusinessModuleValidationResult> ValidateDraftStructureAsync(
        JsonElement document,
        CancellationToken cancellationToken = default) =>
        ValidateDraftCoreAsync(document, resolveReferences: false, cancellationToken: cancellationToken);

    private async Task<BusinessModuleValidationResult> ValidateDraftCoreAsync(
        JsonElement document,
        bool resolveReferences,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var diagnostics = _schemaValidator.Validate(document).ToList();
        if (diagnostics.Count > 0)
        {
            return Invalid(diagnostics);
        }

        BusinessModuleDefinition? definition;
        try
        {
            definition = document.Deserialize<BusinessModuleDefinition>();
        }
        catch (JsonException)
        {
            return Invalid(
            [
                new BusinessModuleDiagnostic(
                    BusinessModuleContractConstants.InvalidDefinition,
                    "Business module definition could not be decoded.")
            ]);
        }

        string canonicalContentHash;
        try
        {
            canonicalContentHash = definition is null
                ? string.Empty
                : BusinessModuleContentHasher.Compute(document);
        }
        catch (JsonException)
        {
            return Invalid(
            [
                new BusinessModuleDiagnostic(
                    BusinessModuleContractConstants.ContentHashMismatch,
                    "BusinessModule content cannot be canonicalized for hash verification.")
            ]);
        }

        if (definition is null
            || !string.Equals(definition.Status, BusinessModuleContractConstants.StatusDraft, StringComparison.Ordinal)
            || definition.VersionReferences is null)
        {
            return Invalid(
            [
                new BusinessModuleDiagnostic(
                    BusinessModuleContractConstants.InvalidDefinition,
                    "Only a valid Draft module definition can be validated or compiled for preview.")
            ]);
        }

        if (!string.Equals(definition.ContentHash, canonicalContentHash, StringComparison.Ordinal))
        {
            return Invalid(
            [
                new BusinessModuleDiagnostic(
                    BusinessModuleContractConstants.ContentHashMismatch,
                    "BusinessModule content hash does not match its canonical content.")
            ]);
        }

        if (!resolveReferences)
        {
            return new BusinessModuleValidationResult(true, []);
        }

        var diagnosticsByReference = new List<BusinessModuleDiagnostic>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var reference in definition.VersionReferences)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (reference is null)
            {
                diagnosticsByReference.Add(new BusinessModuleDiagnostic(
                    BusinessModuleContractConstants.BindingUnresolvable,
                    "A module version reference is invalid."));
                continue;
            }

            var identity = reference.TargetType + "\0" + reference.TargetCode;
            if (!seen.Add(identity))
            {
                diagnosticsByReference.Add(new BusinessModuleDiagnostic(
                    BusinessModuleContractConstants.BindingUnresolvable,
                    "A module contains duplicate target bindings.",
                    reference.TargetType + ":" + reference.TargetCode));
                continue;
            }

            // Resolver failures are infrastructure failures, not proof that the requested
            // reference is absent. Preserve cancellation and operational errors for the caller;
            // only an explicit null/mismatched result is a validation diagnostic.
            var resolved = await _referenceResolver.ResolveExactAsync(
                definition.ApplicationCode,
                reference,
                cancellationToken).ConfigureAwait(false);

            if (resolved is null
                || !resolved.IsPublished
                || !string.Equals(resolved.TargetType, reference.TargetType, StringComparison.Ordinal)
                || !string.Equals(resolved.TargetCode, reference.TargetCode, StringComparison.Ordinal)
                || resolved.TargetVersion != reference.TargetVersion
                || resolved.MappingVersion != reference.MappingVersion)
            {
                diagnosticsByReference.Add(new BusinessModuleDiagnostic(
                    BusinessModuleContractConstants.BindingUnresolvable,
                    "A referenced platform artifact is not available as the requested published version.",
                    reference.TargetType + ":" + reference.TargetCode));
                continue;
            }

            if (!string.Equals(resolved.ArtifactHash, reference.TargetArtifactHash, StringComparison.Ordinal))
            {
                diagnosticsByReference.Add(new BusinessModuleDiagnostic(
                    BusinessModuleContractConstants.ArtifactHashMismatch,
                    "A referenced platform artifact hash does not match the requested binding.",
                    reference.TargetType + ":" + reference.TargetCode));
            }
        }

        return diagnosticsByReference.Count == 0
            ? new BusinessModuleValidationResult(true, [])
            : Invalid(diagnosticsByReference);
    }

    public async Task<BusinessModuleCompilePreviewResult> CompilePreviewAsync(
        JsonElement document,
        CancellationToken cancellationToken = default)
    {
        var validation = await ValidateDraftAsync(document, cancellationToken).ConfigureAwait(false);
        if (!validation.IsValid)
        {
            return new BusinessModuleCompilePreviewResult(
                false,
                null,
                null,
                validation.Diagnostics);
        }

        var definition = document.Deserialize<BusinessModuleDefinition>();
        if (definition is null)
        {
            return new BusinessModuleCompilePreviewResult(
                false,
                null,
                null,
                [
                    new BusinessModuleDiagnostic(
                        BusinessModuleContractConstants.InvalidDefinition,
                        "Business module definition could not be decoded.")
                ]);
        }

        var artifact = new BusinessModuleCompiledArtifactPreview(
            BusinessModuleContractConstants.SchemaVersion,
            BusinessModuleContractConstants.CompilerVersion,
            definition.ApplicationCode,
            definition.ModuleCode,
            definition.ModuleVersion,
            definition.DraftRevision,
            definition.ContentHash,
            Array.AsReadOnly(definition.VersionReferences
                .OrderBy(static reference => reference.TargetType, StringComparer.Ordinal)
                .ThenBy(static reference => reference.TargetCode, StringComparer.Ordinal)
                .ToArray()));

        var artifactJson = JsonSerializer.SerializeToElement(artifact, ArtifactJsonOptions);
        var canonicalArtifact = BusinessModuleContentHasher.Canonicalize(artifactJson);
        var artifactBytes = System.Text.Encoding.UTF8.GetBytes(canonicalArtifact);
        var artifactHash = "sha256:" + Convert.ToHexString(SHA256.HashData(artifactBytes)).ToLowerInvariant();

        return new BusinessModuleCompilePreviewResult(true, artifactHash, artifactJson, []);
    }

    private static BusinessModuleValidationResult Invalid(
        IReadOnlyList<BusinessModuleDiagnostic> diagnostics) =>
        new(false, Array.AsReadOnly(diagnostics.ToArray()));
}
