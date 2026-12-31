using System.Security.Cryptography;
using System.Text;
using LowCodePlatform.Authorization.Application.Abstractions;
using LowCodePlatform.Authorization.Contracts;
using LowCodePlatform.Authorization.Domain;

namespace LowCodePlatform.Authorization.Application.Services;

/// <summary>
/// Revision-verified caching wrapper around <see cref="IResourceAuthorizationPdp"/>.
/// High-risk actions and invalid requests always bypass the cache.
/// </summary>
public sealed class DefaultAuthorizationService : IAuthorizationService
{
    private readonly IResourceAuthorizationPdp _pdp;
    private readonly IResourcePolicyStore _policyStore;
    private readonly IResourceAuthorizationCache _cache;

    public DefaultAuthorizationService(
        IResourceAuthorizationPdp pdp,
        IResourcePolicyStore policyStore,
        IResourceAuthorizationCache cache)
    {
        ArgumentNullException.ThrowIfNull(pdp);
        ArgumentNullException.ThrowIfNull(policyStore);
        ArgumentNullException.ThrowIfNull(cache);
        _pdp = pdp;
        _policyStore = policyStore;
        _cache = cache;
    }

    public async Task<ResourceAuthorizationDecision> EvaluateResourceAsync(
        ResourceAuthorizationRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        cancellationToken.ThrowIfCancellationRequested();

        if (!IsCacheEligible(request))
        {
            return await _pdp.EvaluateAsync(request, cancellationToken).ConfigureAwait(false);
        }

        var principal = request.Principal;
        var resource = request.Resource;

        long policyRevision;
        try
        {
            policyRevision = await _policyStore.GetPolicyRevisionAsync(resource.ApplicationId, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception)
        {
            return ResourceAuthorizationDecision.Indeterminate(AuthorizationContractConstants.ReasonPolicyRevisionUnavailable);
        }

        var effectiveRoleRevision = ComputeEffectiveRoleRevision(principal.GetEffectiveRoleCodes());
        var cacheKey = new ResourceAuthorizationCacheKey(
            principal.PrincipalId,
            principal.ActiveDepartmentId,
            effectiveRoleRevision,
            resource.ApplicationId,
            resource.ResourceType,
            resource.ResourceId,
            request.Action,
            policyRevision);

        if (_cache.TryGet(cacheKey, out var cached) && cached is not null)
        {
            // The membership validity window may have elapsed while the revision lookup ran.
            // Re-check immediately before returning a cached authorization decision.
            if (ResourceAuthorizationRegistry.ValidateDepartmentContext(principal, DateTimeOffset.UtcNow, out _))
            {
                return cached;
            }

            return await _pdp.EvaluateAsync(request, cancellationToken).ConfigureAwait(false);
        }

        var decision = await _pdp.EvaluateAsync(request, cancellationToken).ConfigureAwait(false);
        if (decision.Decision != AuthorizationDecisionType.Indeterminate
            && decision.PolicyRevision == policyRevision)
        {
            // Membership validity can expire while the PDP is evaluating policies.
            // Never persist a decision unless the department context is still valid
            // at the cache-write boundary. Re-enter the PDP so an invalid context
            // follows its normal fail-closed audit path.
            if (!ResourceAuthorizationRegistry.ValidateDepartmentContext(
                    principal,
                    DateTimeOffset.UtcNow,
                    out _))
            {
                return await _pdp.EvaluateAsync(request, cancellationToken).ConfigureAwait(false);
            }

            _cache.Set(cacheKey, decision);
        }

        return decision;
    }

    private static bool IsCacheEligible(ResourceAuthorizationRequest request)
    {
        var principal = request.Principal;
        if (principal is null
            || principal.PrincipalId == Guid.Empty
            || !principal.IsActive
            || principal.GetIsBootstrapAdmin())
        {
            return false;
        }

        if (!ResourceAuthorizationRegistry.ValidateDepartmentContext(principal, DateTimeOffset.UtcNow, out _))
        {
            return false;
        }

        if (!ResourceAuthorizationRegistry.ValidateResourceAndAction(
                request.Resource,
                request.Action,
                out _,
                out _))
        {
            return false;
        }

        return !ResourceAuthorizationRegistry.IsHighRiskAction(request.Resource.ResourceType, request.Action);
    }

    private static string ComputeEffectiveRoleRevision(IReadOnlyList<string> roleCodes)
    {
        var normalized = roleCodes
            .Where(r => !string.IsNullOrWhiteSpace(r))
            .Distinct(StringComparer.Ordinal)
            .OrderBy(r => r, StringComparer.Ordinal);

        var canonical = string.Join("\0", normalized);
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(canonical));
        return Convert.ToHexString(hash).ToLowerInvariant();
    }
}
