using LowCodePlatform.Authorization.Application.Abstractions;
using LowCodePlatform.Authorization.Contracts;

namespace LowCodePlatform.Authorization.Application.Services;

/// <summary>
/// Fail-closed default for application-level resource authorization. The policy model is not
/// yet approved (DEC-D6-02 / D6-S1B-2), so every request is denied with <c>AUTH_FORBIDDEN</c>.
/// Runtime consumers of this evaluator stay unavailable until a real A3 policy implementation
/// replaces this registration; integration tests may substitute a narrow test seam only to
/// verify the caller's publish-gating and ordering behaviour.
/// </summary>
public sealed class FailClosedApplicationAccessEvaluator : IApplicationAccessEvaluator
{
    public Task<ApplicationAccessDecision> EvaluateAsync(
        PrincipalContext principal,
        Guid applicationId,
        string applicationCode,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(principal);
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(ApplicationAccessDecision.Deny(AuthorizationErrorCodes.Forbidden));
    }
}
