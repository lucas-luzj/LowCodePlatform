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
/// Single authoritative A3 entry point for application-level resource authorization
/// (<c>A3-RESOURCE-AUTH-SPEC-001</c>). Production DI registers
/// <c>ResourceApplicationAccessEvaluator</c>, which evaluates <c>application.access</c> through
/// <see cref="IAuthorizationService"/>. Callers must consume A3 abstractions instead of
/// implementing their own role or policy checks.
/// </summary>
public interface IApplicationAccessEvaluator
{
    Task<ApplicationAccessDecision> EvaluateAsync(
        PrincipalContext principal,
        Guid applicationId,
        string applicationCode,
        CancellationToken cancellationToken = default);
}
