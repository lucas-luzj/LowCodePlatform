using System.Text.Json;
using LowCodePlatform.BusinessModule.Contracts;

namespace LowCodePlatform.BusinessModule.Application.Services;

/// <summary>
/// Validates the frozen BusinessModuleDefinition structure and canonical hash before saving
/// a mutable draft. Exact upstream reference resolution is deferred to validate/compile-preview;
/// this service exposes no publish, activate or runtime operation.
/// </summary>
public sealed class BusinessModuleDraftService
{
    private readonly IBusinessModuleDraftRepository _repository;
    private readonly BusinessModuleDraftCompiler _compiler;

    public BusinessModuleDraftService(
        IBusinessModuleDraftRepository repository,
        BusinessModuleDraftCompiler compiler)
    {
        ArgumentNullException.ThrowIfNull(repository);
        ArgumentNullException.ThrowIfNull(compiler);
        _repository = repository;
        _compiler = compiler;
    }

    public async Task<BusinessModuleDraftSaveResult> SaveDraftAsync(
        BusinessModuleDraftWriteRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        cancellationToken.ThrowIfCancellationRequested();

        if (request.ExpectedDraftRevision < 0 || request.ExpectedDraftRevision >= int.MaxValue)
        {
            return Invalid("Expected draft revision is outside the supported range.");
        }

        if (request.Content.ValueKind != JsonValueKind.Object)
        {
            return Invalid("BusinessModule draft content must be a JSON object.");
        }

        if (!IsSha256(request.ContentHash))
        {
            return Invalid("Draft content hash must use sha256:<64 lowercase hex> format.");
        }

        // Reject identity/revision mismatches before resolving any upstream artifact references.
        // This prevents a malformed save request from probing references in another application.
        BusinessModuleDefinition? definition;
        try
        {
            definition = request.Content.Deserialize<BusinessModuleDefinition>();
        }
        catch (JsonException)
        {
            definition = null;
        }

        string canonicalContentHash;
        try
        {
            canonicalContentHash = definition is null
                ? string.Empty
                : BusinessModuleContentHasher.Compute(request.Content);
        }
        catch (JsonException)
        {
            return new BusinessModuleDraftSaveResult(false, null, [new BusinessModuleDiagnostic(
                BusinessModuleContractConstants.ContentHashMismatch,
                "BusinessModule content cannot be canonicalized for hash verification.")]);
        }

        if (definition is null)
        {
            return Invalid("BusinessModule definition could not be decoded.");
        }

        if (!string.Equals(canonicalContentHash, request.ContentHash, StringComparison.Ordinal)
            || !string.Equals(definition.ContentHash, canonicalContentHash, StringComparison.Ordinal))
        {
            return new BusinessModuleDraftSaveResult(false, null, [new BusinessModuleDiagnostic(
                BusinessModuleContractConstants.ContentHashMismatch,
                "BusinessModule content hash does not match its canonical content.")]);
        }

        if (!string.Equals(definition.ApplicationCode, request.ApplicationCode, StringComparison.Ordinal)
            || !string.Equals(definition.ModuleCode, request.ModuleCode, StringComparison.Ordinal)
            || definition.ModuleVersion != request.ModuleVersion
            || !string.Equals(definition.Status, BusinessModuleContractConstants.StatusDraft, StringComparison.Ordinal)
            || definition.DraftRevision != request.ExpectedDraftRevision + 1)
        {
            return Invalid("Draft metadata or expected revision does not match the save request.");
        }

        var validation = await _compiler.ValidateDraftStructureAsync(request.Content, cancellationToken)
            .ConfigureAwait(false);
        if (!validation.IsValid)
        {
            return new BusinessModuleDraftSaveResult(false, null, validation.Diagnostics);
        }

        var draft = await _repository.SaveDraftAsync(request, cancellationToken).ConfigureAwait(false);
        return new BusinessModuleDraftSaveResult(true, draft, []);
    }

    public Task<BusinessModuleDraftRecord?> GetDraftAsync(
        string applicationCode,
        string moduleCode,
        int moduleVersion,
        CancellationToken cancellationToken = default) =>
        _repository.GetDraftAsync(applicationCode, moduleCode, moduleVersion, cancellationToken);

    private static bool IsSha256(string? value) =>
        value is { Length: 71 }
        && value.StartsWith("sha256:", StringComparison.Ordinal)
        && value.AsSpan(7).ToString().All(static character =>
            character is >= '0' and <= '9' or >= 'a' and <= 'f');

    private static BusinessModuleDraftSaveResult Invalid(string message) =>
        new(
            false,
            null,
            [new BusinessModuleDiagnostic(
                BusinessModuleContractConstants.InvalidDefinition,
                message)]);
}
