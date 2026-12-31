using LowCodePlatform.Authorization.Contracts;

namespace LowCodePlatform.Authorization.Application.Abstractions;

public interface IResourceAuthorizationPdp
{
    Task<ResourceAuthorizationDecision> EvaluateAsync(
        ResourceAuthorizationRequest request,
        CancellationToken cancellationToken = default);
}

public interface IAuthorizationService
{
    Task<ResourceAuthorizationDecision> EvaluateResourceAsync(
        ResourceAuthorizationRequest request,
        CancellationToken cancellationToken = default);
}

public interface IResourcePolicyStore
{
    Task<long> GetPolicyRevisionAsync(
        Guid applicationId,
        CancellationToken cancellationToken = default);

    Task<(long Revision, IReadOnlyList<ResourcePolicy> Policies)> ListActivePoliciesAsync(
        Guid applicationId,
        string resourceType,
        string resourceId,
        string action,
        IReadOnlyCollection<string> roleCodes,
        CancellationToken cancellationToken = default);

    Task<ResourcePolicyListResult> ListPoliciesByApplicationAsync(
        Guid applicationId,
        string? resourceType = null,
        string? resourceId = null,
        string? status = null,
        CancellationToken cancellationToken = default);

    Task<ResourcePolicy?> GetByIdAsync(
        Guid applicationId,
        Guid policyId,
        CancellationToken cancellationToken = default);

    Task<ResourcePolicyMutationResult> CreatePolicyAsync(
        CreateResourcePolicyCommand command,
        CancellationToken cancellationToken = default);

    Task<ResourcePolicyMutationResult> UpdatePolicyAsync(
        UpdateResourcePolicyCommand command,
        CancellationToken cancellationToken = default);

    Task<ResourcePolicyMutationResult> RevokePolicyAsync(
        RevokeResourcePolicyCommand command,
        CancellationToken cancellationToken = default);
}

public readonly record struct ResourceAuthorizationCacheKey(
    Guid PrincipalId,
    Guid? ActiveDepartmentId,
    string EffectiveRoleRevision,
    Guid ApplicationId,
    string ResourceType,
    string ResourceId,
    string Action,
    long PolicyRevision);

public interface IResourceAuthorizationCache
{
    bool TryGet(ResourceAuthorizationCacheKey key, out ResourceAuthorizationDecision? decision);
    void Set(ResourceAuthorizationCacheKey key, ResourceAuthorizationDecision decision);
    void InvalidateApplication(Guid applicationId);
    void InvalidatePrincipal(Guid principalId);
    void InvalidateAll();
}

public interface IResourcePolicyManagementService
{
    Task<ResourcePolicyListResult> ListPoliciesAsync(
        Guid applicationId,
        string? resourceType = null,
        string? resourceId = null,
        string? status = null,
        CancellationToken cancellationToken = default);

    Task<ResourcePolicy?> GetByIdAsync(
        Guid applicationId,
        Guid policyId,
        CancellationToken cancellationToken = default);

    Task<ResourcePolicyMutationResult> CreatePolicyAsync(
        CreateResourcePolicyCommand command,
        CancellationToken cancellationToken = default);

    Task<ResourcePolicyMutationResult> UpdatePolicyAsync(
        UpdateResourcePolicyCommand command,
        CancellationToken cancellationToken = default);

    Task<ResourcePolicyMutationResult> RevokePolicyAsync(
        RevokeResourcePolicyCommand command,
        CancellationToken cancellationToken = default);
}
