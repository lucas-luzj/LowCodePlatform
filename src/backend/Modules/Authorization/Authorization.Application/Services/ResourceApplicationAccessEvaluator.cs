using LowCodePlatform.Authorization.Application.Abstractions;
using LowCodePlatform.Authorization.Contracts;

namespace LowCodePlatform.Authorization.Application.Services;

/// <summary>
/// Application-level access evaluator backed by unified resource authorization (A3).
/// </summary>
public sealed class ResourceApplicationAccessEvaluator : IApplicationAccessEvaluator
{
    private readonly IAuthorizationService _authorizationService;

    public ResourceApplicationAccessEvaluator(IAuthorizationService authorizationService)
    {
        ArgumentNullException.ThrowIfNull(authorizationService);
        _authorizationService = authorizationService;
    }

    public async Task<ApplicationAccessDecision> EvaluateAsync(
        PrincipalContext principal,
        Guid applicationId,
        string applicationCode,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(principal);
        cancellationToken.ThrowIfCancellationRequested();

        var decision = await _authorizationService.EvaluateResourceAsync(
            new ResourceAuthorizationRequest(
                principal,
                new AuthorizationResource(
                    applicationId,
                    AuthorizationContractConstants.ResourceTypeApplication,
                    applicationCode),
                AuthorizationContractConstants.ActionAccess,
                string.Empty),
            cancellationToken).ConfigureAwait(false);

        return decision.Decision switch
        {
            AuthorizationDecisionType.Permit =>
                ApplicationAccessDecision.Permit(AuthorizationContractConstants.ReasonPermit),
            AuthorizationDecisionType.Indeterminate =>
                ApplicationAccessDecision.Deny(
                    decision.ReasonCodes.Contains(AuthorizationContractConstants.ReasonServiceUnavailable, StringComparer.Ordinal)
                        ? AuthorizationErrorCodes.ServiceUnavailable
                        : AuthorizationErrorCodes.Indeterminate),
            _ =>
                ApplicationAccessDecision.Deny(AuthorizationErrorCodes.ApplicationAccessDenied)
        };
    }
}
