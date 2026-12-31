using System.Globalization;
using LowCodePlatform.Authorization.Application.Abstractions;
using LowCodePlatform.Authorization.Contracts;
using LowCodePlatform.Authorization.Domain;

namespace LowCodePlatform.Authorization.Application.Services;

/// <summary>
/// Default fail-closed Policy Decision Point for unified resource authorization (A3).
/// </summary>
public sealed class DefaultResourceAuthorizationPdp : IResourceAuthorizationPdp
{
    private const string AuditActionEvaluate = "resource_auth.evaluate";

    private readonly IResourcePolicyStore _policyStore;
    private readonly IAuditTrail? _auditTrail;

    public DefaultResourceAuthorizationPdp(
        IResourcePolicyStore policyStore,
        IAuditTrail? auditTrail = null)
    {
        ArgumentNullException.ThrowIfNull(policyStore);
        _policyStore = policyStore;
        _auditTrail = auditTrail;
    }

    public async Task<ResourceAuthorizationDecision> EvaluateAsync(
        ResourceAuthorizationRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        cancellationToken.ThrowIfCancellationRequested();

        var principal = request.Principal;
        if (principal is null || principal.PrincipalId == Guid.Empty)
        {
            return await FinalizeWithAuditAsync(
                request,
                ResourceAuthorizationDecision.Deny(AuthorizationContractConstants.ReasonUnauthenticated),
                cancellationToken).ConfigureAwait(false);
        }

        if (!principal.IsActive)
        {
            return await FinalizeWithAuditAsync(
                request,
                ResourceAuthorizationDecision.Deny(AuthorizationContractConstants.ReasonPrincipalInactive),
                cancellationToken).ConfigureAwait(false);
        }

        if (principal.GetIsBootstrapAdmin())
        {
            return await FinalizeWithAuditAsync(
                request,
                ResourceAuthorizationDecision.Deny(AuthorizationContractConstants.ReasonBootstrapAdminForbidden),
                cancellationToken).ConfigureAwait(false);
        }

        var resource = request.Resource;
        if (!ResourceAuthorizationRegistry.ValidateResourceAndAction(
                resource,
                request.Action,
                out var validationReasonCode,
                out _))
        {
            return await FinalizeWithAuditAsync(
                request,
                ResourceAuthorizationDecision.Indeterminate(validationReasonCode),
                cancellationToken).ConfigureAwait(false);
        }

        if (principal.ActiveDepartmentId is { } activeDept)
        {
            if (activeDept == Guid.Empty
                || (principal.DepartmentMemberships.Count > 0
                    && !principal.DepartmentMemberships.Any(m => m.DepartmentId == activeDept)))
            {
                return await FinalizeWithAuditAsync(
                    request,
                    ResourceAuthorizationDecision.Indeterminate(AuthorizationContractConstants.ReasonInvalidDepartmentContext),
                    cancellationToken).ConfigureAwait(false);
            }
        }

        var effectiveRoles = principal.GetEffectiveRoleCodes()
            .Where(r => !string.IsNullOrWhiteSpace(r))
            .Distinct(StringComparer.Ordinal)
            .ToArray();

        ResourceAuthorizationDecision decision;
        if (effectiveRoles.Length == 0)
        {
            try
            {
                var revision = await _policyStore.GetPolicyRevisionAsync(resource.ApplicationId, cancellationToken)
                    .ConfigureAwait(false);
                decision = ResourceAuthorizationDecision.NotApplicable(
                    revision,
                    AuthorizationContractConstants.ReasonNoMatchingPolicy);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (AuthorizationException)
            {
                decision = ResourceAuthorizationDecision.Indeterminate(
                    AuthorizationContractConstants.ReasonPolicyEvaluationError);
            }
            catch (Exception)
            {
                decision = ResourceAuthorizationDecision.Indeterminate(
                    AuthorizationContractConstants.ReasonServiceUnavailable);
            }

            return await FinalizeWithAuditAsync(request, decision, cancellationToken).ConfigureAwait(false);
        }

        long policyRevision;
        IReadOnlyList<ResourcePolicy> policies;
        try
        {
            (policyRevision, policies) = await _policyStore.ListActivePoliciesAsync(
                resource.ApplicationId,
                resource.ResourceType,
                resource.ResourceId,
                request.Action,
                effectiveRoles,
                cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (AuthorizationException)
        {
            return await FinalizeWithAuditAsync(
                request,
                ResourceAuthorizationDecision.Indeterminate(AuthorizationContractConstants.ReasonPolicyEvaluationError),
                cancellationToken).ConfigureAwait(false);
        }
        catch (Exception)
        {
            return await FinalizeWithAuditAsync(
                request,
                ResourceAuthorizationDecision.Indeterminate(AuthorizationContractConstants.ReasonServiceUnavailable),
                cancellationToken).ConfigureAwait(false);
        }

        decision = ResourcePolicyEvaluator.Evaluate(
            principal,
            resource,
            request.Action,
            policies,
            policyRevision);

        return await FinalizeWithAuditAsync(request, decision, cancellationToken).ConfigureAwait(false);
    }

    private async Task<ResourceAuthorizationDecision> FinalizeWithAuditAsync(
        ResourceAuthorizationRequest request,
        ResourceAuthorizationDecision decision,
        CancellationToken cancellationToken)
    {
        if (_auditTrail is null)
        {
            return decision;
        }

        var principal = request.Principal;
        var resource = request.Resource;
        var details = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["action"] = request.Action ?? string.Empty,
            ["application_id"] = resource is not null ? resource.ApplicationId.ToString("D") : string.Empty,
            ["decision"] = decision.Decision.ToString(),
            ["reason_codes"] = string.Join(",", decision.ReasonCodes),
            ["policy_revision"] = decision.PolicyRevision.ToString(CultureInfo.InvariantCulture)
        };

        var entry = new AuditEventRecord(
            PrincipalId: principal is not null && principal.PrincipalId != Guid.Empty ? principal.PrincipalId : null,
            ActiveDepartmentId: principal?.ActiveDepartmentId,
            Action: AuditActionEvaluate,
            ResourceType: resource?.ResourceType,
            ResourceId: resource?.ResourceId,
            Result: decision.Decision.ToString(),
            CorrelationId: request.CorrelationId,
            Details: details);

        try
        {
            await _auditTrail.RecordAsync(entry, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception)
        {
            // Best-effort audit recording for read evaluation must never alter or override the decision.
        }

        return decision;
    }
}
