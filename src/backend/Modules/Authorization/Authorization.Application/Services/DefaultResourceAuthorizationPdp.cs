using System.Globalization;
using LowCodePlatform.Authorization.Application.Abstractions;
using LowCodePlatform.Authorization.Contracts;
using LowCodePlatform.Authorization.Domain;

namespace LowCodePlatform.Authorization.Application.Services;

/// <summary>
/// Default fail-closed Policy Decision Point for unified resource authorization (A3).
/// Aligns reason codes with §16.1, audit event names with §15.1, and enforces fail-closed
/// audit reliability for high-risk actions per §15.3.
/// </summary>
public sealed class DefaultResourceAuthorizationPdp : IResourceAuthorizationPdp
{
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
                ResourceAuthorizationDecision.Deny(AuthorizationContractConstants.ReasonInvalidPrincipalContext),
                cancellationToken).ConfigureAwait(false);
        }

        if (!principal.IsActive)
        {
            return await FinalizeWithAuditAsync(
                request,
                ResourceAuthorizationDecision.Deny(AuthorizationContractConstants.ReasonInvalidPrincipalContext),
                cancellationToken).ConfigureAwait(false);
        }

        if (principal.GetIsBootstrapAdmin())
        {
            return await FinalizeWithAuditAsync(
                request,
                ResourceAuthorizationDecision.Deny(AuthorizationContractConstants.ReasonInvalidPrincipalContext),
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
                    AuthorizationContractConstants.ReasonPolicyEvaluationFailed);
            }
            catch (Exception)
            {
                decision = ResourceAuthorizationDecision.Indeterminate(
                    AuthorizationContractConstants.ReasonPolicyRevisionUnavailable);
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
                ResourceAuthorizationDecision.Indeterminate(AuthorizationContractConstants.ReasonPolicyEvaluationFailed),
                cancellationToken).ConfigureAwait(false);
        }
        catch (Exception)
        {
            return await FinalizeWithAuditAsync(
                request,
                ResourceAuthorizationDecision.Indeterminate(AuthorizationContractConstants.ReasonPolicyStoreUnavailable),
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
        var isHighRisk = ResourceAuthorizationRegistry.IsHighRiskAction(resource?.ResourceType, request.Action);
        var auditEvent = ResolveAuditEventName(resource?.ResourceType, request.Action, decision.Decision, isHighRisk);

        var details = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["action"] = request.Action ?? string.Empty,
            ["application_id"] = resource is not null ? resource.ApplicationId.ToString("D") : string.Empty,
            ["decision"] = ToWireDecision(decision.Decision),
            ["reason_codes"] = string.Join(",", decision.ReasonCodes),
            ["policy_revision"] = decision.PolicyRevision.ToString(CultureInfo.InvariantCulture)
        };

        var entry = new AuditEventRecord(
            PrincipalId: principal is not null && principal.PrincipalId != Guid.Empty ? principal.PrincipalId : null,
            ActiveDepartmentId: principal?.ActiveDepartmentId,
            Action: auditEvent,
            ResourceType: resource?.ResourceType,
            ResourceId: resource?.ResourceId,
            Result: ToWireDecision(decision.Decision),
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
            // §15.3: High-risk operations require reliable audit recording; fail closed instead of
            // silently allowing execution when audit persistence fails.
            if (isHighRisk)
            {
                return ResourceAuthorizationDecision.Indeterminate(
                    AuthorizationContractConstants.ReasonPolicyEvaluationFailed,
                    decision.PolicyRevision);
            }
        }

        return decision;
    }

    private static string ResolveAuditEventName(
        string? resourceType,
        string? action,
        AuthorizationDecisionType decision,
        bool isHighRisk)
    {
        if (decision == AuthorizationDecisionType.Indeterminate)
        {
            return isHighRisk
                ? AuthorizationContractConstants.AuditEventSensitiveAuthorizationFailure
                : AuthorizationContractConstants.AuditEventResourceAuthorizationIndeterminate;
        }

        if (isHighRisk && decision != AuthorizationDecisionType.Permit)
        {
            return AuthorizationContractConstants.AuditEventSensitiveAuthorizationFailure;
        }

        if (string.Equals(resourceType, AuthorizationContractConstants.ResourceTypeApplication, StringComparison.Ordinal)
            && string.Equals(action, AuthorizationContractConstants.ActionAccess, StringComparison.Ordinal))
        {
            return decision == AuthorizationDecisionType.Permit
                ? AuthorizationContractConstants.AuditEventApplicationAccessGranted
                : AuthorizationContractConstants.AuditEventApplicationAccessDenied;
        }

        if (string.Equals(resourceType, AuthorizationContractConstants.ResourceTypePage, StringComparison.Ordinal))
        {
            return decision == AuthorizationDecisionType.Permit
                ? AuthorizationContractConstants.AuditEventPageAccessGranted
                : AuthorizationContractConstants.AuditEventPageAccessDenied;
        }

        return decision == AuthorizationDecisionType.Permit
            ? AuthorizationContractConstants.AuditEventApplicationAccessGranted
            : AuthorizationContractConstants.AuditEventResourceAuthorizationDenied;
    }

    private static string ToWireDecision(AuthorizationDecisionType decision) =>
        decision switch
        {
            AuthorizationDecisionType.Permit => "permit",
            AuthorizationDecisionType.Deny => "deny",
            AuthorizationDecisionType.NotApplicable => "not_applicable",
            _ => "indeterminate"
        };
}
