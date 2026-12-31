using LowCodePlatform.Authorization.Contracts;

namespace LowCodePlatform.Authorization.Domain;

/// <summary>
/// Strict case-sensitive registry and validator for Phase 1 unified resource authorization
/// resource types, actions, identifiers, department scopes, and policies.
/// </summary>
public static class ResourceAuthorizationRegistry
{
    private const int MaxIdentifierLength = 150;

    private static readonly IReadOnlyDictionary<string, IReadOnlySet<string>> ActionsByResourceType =
        new Dictionary<string, IReadOnlySet<string>>(StringComparer.Ordinal)
        {
            [AuthorizationContractConstants.ResourceTypeApplication] = new HashSet<string>(StringComparer.Ordinal)
            {
                AuthorizationContractConstants.ActionDiscover,
                AuthorizationContractConstants.ActionAccess,
                AuthorizationContractConstants.ActionAdmin
            },
            [AuthorizationContractConstants.ResourceTypePage] = new HashSet<string>(StringComparer.Ordinal)
            {
                AuthorizationContractConstants.ActionRead,
                AuthorizationContractConstants.ActionInteract,
                AuthorizationContractConstants.ActionDesign,
                AuthorizationContractConstants.ActionPublish
            }
        };

    private static readonly IReadOnlySet<string> ValidEffects =
        new HashSet<string>(StringComparer.Ordinal)
        {
            AuthorizationContractConstants.EffectPermit,
            AuthorizationContractConstants.EffectDeny
        };

    private static readonly IReadOnlySet<string> ValidStatuses =
        new HashSet<string>(StringComparer.Ordinal)
        {
            AuthorizationContractConstants.PolicyStatusActive,
            AuthorizationContractConstants.PolicyStatusRevoked
        };

    /// <summary>
    /// Returns <c>true</c> if <paramref name="resourceType"/> is a registered Phase 1 resource type.
    /// </summary>
    public static bool IsValidResourceType(string? resourceType) =>
        resourceType is not null && ActionsByResourceType.ContainsKey(resourceType);

    /// <summary>
    /// Returns <c>true</c> if <paramref name="action"/> is registered for <paramref name="resourceType"/>.
    /// </summary>
    public static bool IsValidAction(string? resourceType, string? action) =>
        resourceType is not null
        && action is not null
        && ActionsByResourceType.TryGetValue(resourceType, out var actions)
        && actions.Contains(action);

    /// <summary>
    /// Validates an opaque resource or subject identifier: non-empty, untrimmed-free, no wildcards,
    /// and at most 150 characters long.
    /// </summary>
    public static bool IsValidIdentifier(string? value) =>
        !string.IsNullOrEmpty(value)
        && value.Length <= MaxIdentifierLength
        && string.Equals(value.Trim(), value, StringComparison.Ordinal)
        && !value.Contains('*', StringComparison.Ordinal);

    /// <summary>
    /// Returns <c>true</c> for high-risk actions that must bypass decision caches and re-evaluate
    /// at the execution point (<c>page.design</c>, <c>page.publish</c>, <c>application.admin</c>).
    /// </summary>
    public static bool IsHighRiskAction(string? resourceType, string? action) =>
        (string.Equals(resourceType, AuthorizationContractConstants.ResourceTypePage, StringComparison.Ordinal)
            && (string.Equals(action, AuthorizationContractConstants.ActionDesign, StringComparison.Ordinal)
                || string.Equals(action, AuthorizationContractConstants.ActionPublish, StringComparison.Ordinal)))
        || (string.Equals(resourceType, AuthorizationContractConstants.ResourceTypeApplication, StringComparison.Ordinal)
            && string.Equals(action, AuthorizationContractConstants.ActionAdmin, StringComparison.Ordinal));

    /// <summary>
    /// Validates that <paramref name="resource"/> is non-null and has a non-empty application id,
    /// registered resource type, and valid non-wildcard resource id.
    /// </summary>
    public static bool ValidateResource(AuthorizationResource? resource, out string? errorMessage)
    {
        if (resource is null)
        {
            errorMessage = "Resource is required.";
            return false;
        }

        if (resource.ApplicationId == Guid.Empty)
        {
            errorMessage = "Resource ApplicationId must not be empty.";
            return false;
        }

        if (!IsValidResourceType(resource.ResourceType))
        {
            errorMessage = $"Unknown resource type '{resource.ResourceType}'.";
            return false;
        }

        if (!IsValidIdentifier(resource.ResourceId))
        {
            errorMessage = "Resource ResourceId must be non-empty, trimmed, at most 150 characters, and must not contain wildcards.";
            return false;
        }

        errorMessage = null;
        return true;
    }

    /// <summary>
    /// Validates both resource shape and whether <paramref name="action"/> is registered for that resource type.
    /// </summary>
    public static bool ValidateResourceAndAction(
        AuthorizationResource? resource,
        string? action,
        out string reasonCode,
        out string? errorMessage)
    {
        if (!ValidateResource(resource, out errorMessage))
        {
            reasonCode = AuthorizationContractConstants.ReasonInvalidResource;
            return false;
        }

        if (!IsValidAction(resource!.ResourceType, action))
        {
            reasonCode = AuthorizationContractConstants.ReasonInvalidAction;
            errorMessage = $"Unknown action '{action}' for resource type '{resource.ResourceType}'.";
            return false;
        }

        reasonCode = string.Empty;
        errorMessage = null;
        return true;
    }

    /// <summary>
    /// Validates that the active department is backed by a currently effective server-resolved
    /// membership. A null active department is valid and can only match global policies.
    /// </summary>
    public static bool ValidateDepartmentContext(
        PrincipalContext? principal,
        DateTimeOffset nowUtc,
        out string? errorMessage)
    {
        if (principal is null)
        {
            errorMessage = "Principal context is required.";
            return false;
        }

        if (principal.ActiveDepartmentId is null)
        {
            errorMessage = null;
            return true;
        }

        var activeDepartmentId = principal.ActiveDepartmentId.Value;
        if (activeDepartmentId == Guid.Empty)
        {
            errorMessage = "Active department must not be empty.";
            return false;
        }

        var hasCurrentMembership = principal.DepartmentMemberships is not null
            && principal.DepartmentMemberships.Any(membership =>
                membership is not null
                && membership.DepartmentId == activeDepartmentId
                && membership.DepartmentId != Guid.Empty
                && (membership.ValidFrom is null || membership.ValidFrom.Value <= nowUtc)
                && (membership.ValidTo is null || membership.ValidTo.Value > nowUtc));

        if (!hasCurrentMembership)
        {
            errorMessage = "Active department is not backed by a current membership.";
            return false;
        }

        errorMessage = null;
        return true;
    }

    /// <summary>
    /// Validates that the active department is backed by a currently effective membership.
    /// A null active department is valid and can only match global policies.
    /// </summary>
    public static bool ValidateDepartmentContext(
        PrincipalContext? principal,
        DateTimeOffset nowUtc,
        out string? errorMessage)
    {
        if (principal is null)
        {
            errorMessage = "Principal context is required.";
            return false;
        }

        if (principal.ActiveDepartmentId is null)
        {
            errorMessage = null;
            return true;
        }

        var activeDepartmentId = principal.ActiveDepartmentId.Value;
        if (activeDepartmentId == Guid.Empty)
        {
            errorMessage = "Active department must not be empty.";
            return false;
        }

        var hasCurrentMembership = principal.DepartmentMemberships.Any(membership =>
            membership.DepartmentId == activeDepartmentId
            && membership.DepartmentId != Guid.Empty
            && (membership.ValidFrom is null || membership.ValidFrom.Value <= nowUtc)
            && (membership.ValidTo is null || membership.ValidTo.Value > nowUtc));

        if (!hasCurrentMembership)
        {
            errorMessage = "Active department is not backed by a current membership.";
            return false;
        }

        errorMessage = null;
        return true;
    }

    /// <summary>
    /// Validates department scope and its pairing with <paramref name="departmentId"/>.
    /// </summary>
    public static bool ValidateDepartmentScope(
        string? departmentScope,
        Guid? departmentId,
        out string? errorMessage)
    {
        if (string.Equals(departmentScope, AuthorizationContractConstants.DepartmentScopeGlobal, StringComparison.Ordinal))
        {
            if (departmentId is not null)
            {
                errorMessage = "Global department scope must not specify a DepartmentId.";
                return false;
            }

            errorMessage = null;
            return true;
        }

        if (string.Equals(departmentScope, AuthorizationContractConstants.DepartmentScopeExactDepartment, StringComparison.Ordinal))
        {
            if (departmentId is null || departmentId == Guid.Empty)
            {
                errorMessage = "Exact department scope requires a non-empty DepartmentId.";
                return false;
            }

            errorMessage = null;
            return true;
        }

        errorMessage = $"Invalid department scope '{departmentScope}'.";
        return false;
    }

    /// <summary>
    /// Validates all fields of a resource authorization policy strictly and case-sensitively.
    /// </summary>
    public static bool ValidatePolicyFields(
        Guid applicationId,
        string? resourceType,
        string? resourceId,
        string? action,
        string? effect,
        string? subjectType,
        string? subjectId,
        string? departmentScope,
        Guid? departmentId,
        string? status,
        out string? errorMessage)
    {
        if (applicationId == Guid.Empty)
        {
            errorMessage = "Policy ApplicationId must not be empty.";
            return false;
        }

        if (!IsValidResourceType(resourceType))
        {
            errorMessage = $"Unknown resource type '{resourceType}'.";
            return false;
        }

        if (!IsValidIdentifier(resourceId))
        {
            errorMessage = "Policy ResourceId must be non-empty, trimmed, at most 150 characters, and must not contain wildcards.";
            return false;
        }

        if (!IsValidAction(resourceType, action))
        {
            errorMessage = $"Unknown action '{action}' for resource type '{resourceType}'.";
            return false;
        }

        if (effect is null || !ValidEffects.Contains(effect))
        {
            errorMessage = $"Invalid policy effect '{effect}'.";
            return false;
        }

        if (!string.Equals(subjectType, AuthorizationContractConstants.SubjectTypeRole, StringComparison.Ordinal))
        {
            errorMessage = $"Invalid subject type '{subjectType}'.";
            return false;
        }

        if (!IsValidIdentifier(subjectId))
        {
            errorMessage = "Policy SubjectId must be non-empty, trimmed, at most 150 characters, and must not contain wildcards.";
            return false;
        }

        if (!ValidateDepartmentScope(departmentScope, departmentId, out errorMessage))
        {
            return false;
        }

        if (status is null || !ValidStatuses.Contains(status))
        {
            errorMessage = $"Invalid policy status '{status}'.";
            return false;
        }

        errorMessage = null;
        return true;
    }

    /// <summary>
    /// Validates a stored <see cref="ResourcePolicy"/> before evaluation so malformed or wildcard
    /// policies fail closed with <see cref="AuthorizationDecisionType.Indeterminate"/>.
    /// </summary>
    public static bool ValidatePolicy(ResourcePolicy? policy, out string? errorMessage)
    {
        if (policy is null)
        {
            errorMessage = "Policy is required.";
            return false;
        }

        return ValidatePolicyFields(
            policy.ApplicationId,
            policy.ResourceType,
            policy.ResourceId,
            policy.Action,
            policy.Effect,
            policy.SubjectType,
            policy.SubjectId,
            policy.DepartmentScope,
            policy.DepartmentId,
            policy.Status,
            out errorMessage);
    }
}
