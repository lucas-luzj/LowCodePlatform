using LowCodePlatform.Authorization.Contracts;

namespace LowCodePlatform.Authorization.Application.Abstractions;

/// <summary>
/// Application-level resource authorization decision. Only a reason code is reported; no
/// application content or record data is ever included.
/// </summary>
public sealed record ApplicationAccessDecision(bool Allowed, string ReasonCode)
{
    public static ApplicationAccessDecision Permit(string reasonCode = "") => new(true, reasonCode);

    public static ApplicationAccessDecision Deny(string reasonCode) => new(false, reasonCode);
}

/// <summary>
/// Single authoritative A3 entry point for application-level resource authorization.
/// <para>
/// The concrete application-resource policy model (subject, resource identifier, action,
/// default-deny and cross-application boundaries) is still being defined
/// (DEC-D6-02 / D6-S1B-2). Callers must consume this evaluator instead of implementing their
/// own role or policy checks; the registered default is fail-closed.
/// </para>
/// </summary>
public interface IApplicationAccessEvaluator
{
    Task<ApplicationAccessDecision> EvaluateAsync(
        PrincipalContext principal,
        Guid applicationId,
        string applicationCode,
        CancellationToken cancellationToken = default);
}
