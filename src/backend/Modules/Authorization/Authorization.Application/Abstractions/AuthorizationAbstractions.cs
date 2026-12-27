using LowCodePlatform.Authorization.Contracts;

namespace LowCodePlatform.Authorization.Application.Abstractions;

/// <summary>
/// Authoritative lookup for active principals, departments, roles and API key SHA-256 hashes.
/// </summary>
public interface IPrincipalDirectory
{
    Task<PrincipalContext?> FindByApiKeyHashAsync(
        string apiKeySha256Hex,
        CancellationToken cancellationToken = default);

    Task<PrincipalContext?> GetByIdAsync(
        Guid principalId,
        CancellationToken cancellationToken = default);
}

/// <summary>
/// Persistence or in-memory source for entity/field access policies.
/// </summary>
public interface IAuthorizationPolicyStore
{
    Task<IReadOnlyList<EntityAccessPolicy>> ListPoliciesAsync(
        Guid applicationId,
        string entityCode,
        IReadOnlyCollection<string> roleCodes,
        CancellationToken cancellationToken = default);

    Task SavePolicyAsync(
        EntityAccessPolicy policy,
        CancellationToken cancellationToken = default);
}

/// <summary>
/// Policy Decision Point. Fail-closed: default deny, explicit deny overrides permit,
/// indeterminate decisions are never allowed to pass.
/// </summary>
public interface IAuthorizationPdp
{
    Task<AuthorizationDecision> EvaluateAsync(
        AuthorizationRequest request,
        CancellationToken cancellationToken = default);
}

/// <summary>
/// Deterministic field masking helper applied strictly before results leave the runtime.
/// </summary>
public interface IFieldMasker
{
    string Mask(string? value, string? strategy = null);
}
