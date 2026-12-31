using LowCodePlatform.Authorization.Application.Abstractions;
using LowCodePlatform.Authorization.Contracts;
using LowCodePlatform.Authorization.Domain;

namespace LowCodePlatform.Authorization.Application.Services;

/// <summary>
/// Application service managing unified resource authorization policies with strict validation
/// and immediate per-application decision cache invalidation on mutations.
/// </summary>
public sealed class ResourcePolicyManagementService : IResourcePolicyManagementService
{
    private readonly IResourcePolicyStore _store;
    private readonly IResourceAuthorizationCache _cache;

    public ResourcePolicyManagementService(
        IResourcePolicyStore store,
        IResourceAuthorizationCache cache)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(cache);
        _store = store;
        _cache = cache;
    }

    public Task<ResourcePolicyListResult> ListPoliciesAsync(
        Guid applicationId,
        string? resourceType = null,
        string? resourceId = null,
        string? status = null,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (applicationId == Guid.Empty)
        {
            throw AuthorizationException.PolicyInvalid("ApplicationId must not be empty.");
        }

        if (resourceType is not null && !ResourceAuthorizationRegistry.IsValidResourceType(resourceType))
        {
            throw AuthorizationException.PolicyInvalid($"Unknown resource type '{resourceType}'.");
        }

        if (resourceId is not null && !ResourceAuthorizationRegistry.IsValidIdentifier(resourceId))
        {
            throw AuthorizationException.PolicyInvalid(
                "ResourceId must be non-empty, trimmed, at most 150 characters, and must not contain wildcards.");
        }

        if (status is not null
            && !string.Equals(status, AuthorizationContractConstants.PolicyStatusActive, StringComparison.Ordinal)
            && !string.Equals(status, AuthorizationContractConstants.PolicyStatusRevoked, StringComparison.Ordinal))
        {
            throw AuthorizationException.PolicyInvalid($"Invalid policy status '{status}'.");
        }

        return _store.ListPoliciesByApplicationAsync(
            applicationId,
            resourceType,
            resourceId,
            status,
            cancellationToken);
    }

    public Task<ResourcePolicy?> GetByIdAsync(
        Guid applicationId,
        Guid policyId,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (applicationId == Guid.Empty)
        {
            throw AuthorizationException.PolicyInvalid("ApplicationId must not be empty.");
        }

        return _store.GetByIdAsync(applicationId, policyId, cancellationToken);
    }

    public async Task<ResourcePolicyMutationResult> CreatePolicyAsync(
        CreateResourcePolicyCommand command,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        cancellationToken.ThrowIfCancellationRequested();

        if (command.ExpectedRevision < 0)
        {
            throw AuthorizationException.PolicyInvalid("ExpectedRevision must be non-negative.");
        }

        if (!ResourceAuthorizationRegistry.ValidatePolicyFields(
                command.ApplicationId,
                command.ResourceType,
                command.ResourceId,
                command.Action,
                command.Effect,
                command.SubjectType,
                command.SubjectId,
                command.DepartmentScope,
                command.DepartmentId,
                AuthorizationContractConstants.PolicyStatusActive,
                out var errorMessage))
        {
            throw AuthorizationException.PolicyInvalid(errorMessage ?? "Invalid resource policy.");
        }

        var result = await _store.CreatePolicyAsync(command, cancellationToken).ConfigureAwait(false);
        _cache.InvalidateApplication(command.ApplicationId);
        return result;
    }

    public async Task<ResourcePolicyMutationResult> UpdatePolicyAsync(
        UpdateResourcePolicyCommand command,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        cancellationToken.ThrowIfCancellationRequested();

        if (command.ExpectedRevision < 0)
        {
            throw AuthorizationException.PolicyInvalid("ExpectedRevision must be non-negative.");
        }

        if (!ResourceAuthorizationRegistry.ValidatePolicyFields(
                command.ApplicationId,
                AuthorizationContractConstants.ResourceTypeApplication,
                "_update",
                AuthorizationContractConstants.ActionAccess,
                command.Effect,
                AuthorizationContractConstants.SubjectTypeRole,
                "_update",
                command.DepartmentScope,
                command.DepartmentId,
                command.Status,
                out var errorMessage))
        {
            throw AuthorizationException.PolicyInvalid(errorMessage ?? "Invalid resource policy update.");
        }

        var result = await _store.UpdatePolicyAsync(command, cancellationToken).ConfigureAwait(false);
        _cache.InvalidateApplication(command.ApplicationId);
        return result;
    }

    public async Task<ResourcePolicyMutationResult> RevokePolicyAsync(
        RevokeResourcePolicyCommand command,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        cancellationToken.ThrowIfCancellationRequested();

        if (command.ApplicationId == Guid.Empty)
        {
            throw AuthorizationException.PolicyInvalid("ApplicationId must not be empty.");
        }

        if (command.ExpectedRevision < 0)
        {
            throw AuthorizationException.PolicyInvalid("ExpectedRevision must be non-negative.");
        }

        var result = await _store.RevokePolicyAsync(command, cancellationToken).ConfigureAwait(false);
        _cache.InvalidateApplication(command.ApplicationId);
        return result;
    }
}
