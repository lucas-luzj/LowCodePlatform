using LowCodePlatform.BusinessModule.Contracts;

namespace LowCodePlatform.BusinessModule.Application.Services;

/// <summary>
/// Safe default until exact-version adapters for each upstream artifact type are registered.
/// Drafts can be saved without resolution; validation and compile-preview reject every
/// unresolved non-empty reference rather than guessing its version or artifact hash.
/// </summary>
public sealed class FailClosedBusinessModuleVersionReferenceResolver : IBusinessModuleVersionReferenceResolver
{
    public Task<BusinessModuleResolvedReference?> ResolveExactAsync(
        string applicationCode,
        BusinessModuleVersionReference reference,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult<BusinessModuleResolvedReference?>(null);
    }
}
