namespace LowCodePlatform.Authorization.Contracts;

/// <summary>
/// Canonical resource identifier evaluated by unified resource authorization (A3).
/// </summary>
public sealed record AuthorizationResource(
    Guid ApplicationId,
    string ResourceType,
    string ResourceId);

/// <summary>
/// Input request for a unified resource authorization decision.
/// </summary>
public sealed record ResourceAuthorizationRequest(
    PrincipalContext Principal,
    AuthorizationResource Resource,
    string Action,
    string CorrelationId);

/// <summary>
/// Decision returned by unified resource authorization evaluation.
/// </summary>
public sealed record ResourceAuthorizationDecision(
    AuthorizationDecisionType Decision,
    IReadOnlyList<string> ReasonCodes,
    IReadOnlyList<Guid> MatchedPolicyIds,
    long PolicyRevision)
{
    public bool IsPermitted => Decision == AuthorizationDecisionType.Permit;

    public static ResourceAuthorizationDecision Permit(
        long policyRevision,
        IReadOnlyList<Guid>? matchedPolicyIds = null,
        string? reasonCode = null) =>
        new(
            AuthorizationDecisionType.Permit,
            [reasonCode ?? AuthorizationContractConstants.ReasonPermitPolicyMatched],
            matchedPolicyIds ?? [],
            policyRevision);

    public static ResourceAuthorizationDecision Deny(
        string reasonCode,
        long policyRevision = 0,
        IReadOnlyList<Guid>? matchedPolicyIds = null) =>
        new(
            AuthorizationDecisionType.Deny,
            [reasonCode],
            matchedPolicyIds ?? [],
            policyRevision);

    public static ResourceAuthorizationDecision NotApplicable(
        long policyRevision,
        string? reasonCode = null) =>
        new(
            AuthorizationDecisionType.NotApplicable,
            [reasonCode ?? AuthorizationContractConstants.ReasonNoMatchingPolicy],
            [],
            policyRevision);

    public static ResourceAuthorizationDecision Indeterminate(
        string reasonCode,
        long policyRevision = 0) =>
        new(
            AuthorizationDecisionType.Indeterminate,
            [reasonCode],
            [],
            policyRevision);
}

/// <summary>
/// Persisted resource-level access policy evaluated with strict exact matching and deny-overrides.
/// </summary>
public sealed record ResourcePolicy(
    Guid Id,
    Guid ApplicationId,
    string ResourceType,
    string ResourceId,
    string Action,
    string Effect,
    string SubjectType,
    string SubjectId,
    string DepartmentScope,
    Guid? DepartmentId,
    string Status,
    DateTimeOffset CreatedAt,
    Guid? CreatedBy,
    DateTimeOffset UpdatedAt,
    Guid? UpdatedBy);

/// <summary>
/// Monotonic policy revision metadata scoped to an application.
/// </summary>
public sealed record ResourcePolicyRevision(
    Guid ApplicationId,
    long Revision,
    DateTimeOffset UpdatedAt);

/// <summary>
/// Command to create a new resource authorization policy.
/// </summary>
public sealed record CreateResourcePolicyCommand(
    Guid ApplicationId,
    string ResourceType,
    string ResourceId,
    string Action,
    string Effect,
    string SubjectType,
    string SubjectId,
    string DepartmentScope,
    Guid? DepartmentId,
    long? ExpectedRevision,
    Guid? ActorId,
    string CorrelationId);

/// <summary>
/// Command to update an existing resource authorization policy.
/// </summary>
public sealed record UpdateResourcePolicyCommand(
    Guid ApplicationId,
    Guid PolicyId,
    string Effect,
    string DepartmentScope,
    Guid? DepartmentId,
    string Status,
    long? ExpectedRevision,
    Guid? ActorId,
    string CorrelationId);

/// <summary>
/// Command to revoke an existing resource authorization policy.
/// </summary>
public sealed record RevokeResourcePolicyCommand(
    Guid ApplicationId,
    Guid PolicyId,
    long? ExpectedRevision,
    Guid? ActorId,
    string CorrelationId);

/// <summary>
/// Result returned after creating, updating, or revoking a resource policy.
/// </summary>
public sealed record ResourcePolicyMutationResult(
    ResourcePolicy Policy,
    long Revision);

/// <summary>
/// Snapshot list of resource policies and the corresponding application revision.
/// </summary>
public sealed record ResourcePolicyListResult(
    Guid ApplicationId,
    long Revision,
    IReadOnlyList<ResourcePolicy> Policies);

/// <summary>
/// Adapter extensions for <see cref="PrincipalContext"/> used by unified resource authorization
/// without modifying existing Entity authorization contracts.
/// </summary>
public static class PrincipalContextExtensions
{
    public static IReadOnlyList<string> GetEffectiveRoleCodes(this PrincipalContext principal) =>
        principal.RoleCodes ?? [];

    public static bool GetIsAuthenticated(this PrincipalContext principal) =>
        principal.PrincipalId != Guid.Empty && principal.IsActive;

    public static bool GetIsBootstrapAdmin(this PrincipalContext principal) =>
        principal.IsBootstrapCredential;
}
