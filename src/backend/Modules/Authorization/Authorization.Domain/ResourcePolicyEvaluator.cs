using LowCodePlatform.Authorization.Contracts;

namespace LowCodePlatform.Authorization.Domain;

/// <summary>
/// Pure deterministic evaluator for unified resource authorization policies.
/// Uses strict case-sensitive (<see cref="StringComparison.Ordinal"/>) exact matching,
/// deny-overrides conflict resolution without priority, and fail-closed validation.
/// </summary>
public static class ResourcePolicyEvaluator
{
    public static ResourceAuthorizationDecision Evaluate(
        PrincipalContext principal,
        AuthorizationResource resource,
        string action,
        IReadOnlyList<ResourcePolicy> policies,
        long policyRevision)
    {
        if (principal is null || resource is null || policies is null)
        {
            return ResourceAuthorizationDecision.Indeterminate(
                AuthorizationContractConstants.ReasonPolicyEvaluationFailed,
                policyRevision);
        }

        if (!ResourceAuthorizationRegistry.ValidateDepartmentContext(principal, DateTimeOffset.UtcNow, out _))
        {
            return ResourceAuthorizationDecision.Indeterminate(
                AuthorizationContractConstants.ReasonInvalidDepartmentContext,
                policyRevision);
        }

        if (!ResourceAuthorizationRegistry.ValidateDepartmentContext(principal, DateTimeOffset.UtcNow, out _))
        {
            return ResourceAuthorizationDecision.Indeterminate(
                AuthorizationContractConstants.ReasonInvalidDepartmentContext,
                policyRevision);
        }

        var effectiveRoles = new HashSet<string>(StringComparer.Ordinal);
        foreach (var role in principal.GetEffectiveRoleCodes())
        {
            if (!string.IsNullOrWhiteSpace(role))
            {
                effectiveRoles.Add(role);
            }
        }

        var denyPolicyIds = new List<Guid>();
        var permitPolicyIds = new List<Guid>();

        foreach (var policy in policies)
        {
            if (policy is null || !ResourceAuthorizationRegistry.ValidatePolicy(policy, out _))
            {
                return ResourceAuthorizationDecision.Indeterminate(
                    AuthorizationContractConstants.ReasonPolicyEvaluationFailed,
                    policyRevision);
            }

            if (policy.ApplicationId != resource.ApplicationId
                || !string.Equals(policy.ResourceType, resource.ResourceType, StringComparison.Ordinal)
                || !string.Equals(policy.ResourceId, resource.ResourceId, StringComparison.Ordinal)
                || !string.Equals(policy.Action, action, StringComparison.Ordinal)
                || !string.Equals(policy.Status, AuthorizationContractConstants.PolicyStatusActive, StringComparison.Ordinal)
                || !string.Equals(policy.SubjectType, AuthorizationContractConstants.SubjectTypeRole, StringComparison.Ordinal)
                || !effectiveRoles.Contains(policy.SubjectId))
            {
                continue;
            }

            if (!MatchesDepartmentScope(principal, policy))
            {
                continue;
            }

            if (string.Equals(policy.Effect, AuthorizationContractConstants.EffectDeny, StringComparison.Ordinal))
            {
                denyPolicyIds.Add(policy.Id);
            }
            else if (string.Equals(policy.Effect, AuthorizationContractConstants.EffectPermit, StringComparison.Ordinal))
            {
                permitPolicyIds.Add(policy.Id);
            }
        }

        if (denyPolicyIds.Count > 0)
        {
            denyPolicyIds.Sort();
            return ResourceAuthorizationDecision.Deny(
                AuthorizationContractConstants.ReasonDenyPolicyMatched,
                policyRevision,
                denyPolicyIds);
        }

        if (permitPolicyIds.Count > 0)
        {
            permitPolicyIds.Sort();
            return ResourceAuthorizationDecision.Permit(
                policyRevision,
                permitPolicyIds,
                AuthorizationContractConstants.ReasonPermitPolicyMatched);
        }

        return ResourceAuthorizationDecision.NotApplicable(
            policyRevision,
            AuthorizationContractConstants.ReasonNoMatchingPolicy);
    }

    private static bool MatchesDepartmentScope(PrincipalContext principal, ResourcePolicy policy)
    {
        if (string.Equals(policy.DepartmentScope, AuthorizationContractConstants.DepartmentScopeGlobal, StringComparison.Ordinal))
        {
            return true;
        }

        if (string.Equals(policy.DepartmentScope, AuthorizationContractConstants.DepartmentScopeExactDepartment, StringComparison.Ordinal))
        {
            return principal.ActiveDepartmentId is { } activeDept
                && activeDept != Guid.Empty
                && activeDept == policy.DepartmentId!.Value;
        }

        return false;
    }
}
