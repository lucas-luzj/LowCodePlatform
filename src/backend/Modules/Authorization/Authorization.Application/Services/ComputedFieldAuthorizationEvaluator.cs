using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using LowCodePlatform.Authorization.Application.Abstractions;
using LowCodePlatform.Authorization.Contracts;

namespace LowCodePlatform.Authorization.Application.Services;

/// <summary>
/// A3's single authoritative computed-field dependency-closure authorization service (REM-CF-008/011).
/// It obtains entity and field policy decisions only from the existing PDP and field evaluator.
/// The service never reads records, resolves Definition metadata or executes expressions.
/// </summary>
public sealed class ComputedFieldAuthorizationEvaluator : IComputedFieldAuthorizationEvaluator
{
    private const string DependencyForbidden = "COMPUTED_FIELD_DEPENDENCY_FORBIDDEN";
    private const string UsageForbidden = "COMPUTED_FIELD_USAGE_FORBIDDEN";
    private const string InvalidRequest = "COMPUTED_FIELD_DEPENDENCY_INVALID";
    private const int MaximumDependencies = 64;
    private static readonly Regex IdentifierPattern = new(
        "^[a-z][a-z0-9_]{0,149}$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex SemanticVersionPattern = new(
        "^[0-9]+\\.[0-9]+\\.[0-9]+$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private readonly IApplicationAccessEvaluator _applicationAccessEvaluator;
    private readonly IAuthorizationPdp _pdp;
    private readonly IAuthorizationPolicyStore _policyStore;
    private readonly IFieldAccessEvaluator _fieldAccessEvaluator;
    private readonly IComputedFieldAuthorizationCache _cache;

    public ComputedFieldAuthorizationEvaluator(
        IApplicationAccessEvaluator applicationAccessEvaluator,
        IAuthorizationPdp pdp,
        IAuthorizationPolicyStore policyStore,
        IFieldAccessEvaluator fieldAccessEvaluator,
        IComputedFieldAuthorizationCache cache)
    {
        ArgumentNullException.ThrowIfNull(applicationAccessEvaluator);
        ArgumentNullException.ThrowIfNull(pdp);
        ArgumentNullException.ThrowIfNull(policyStore);
        ArgumentNullException.ThrowIfNull(fieldAccessEvaluator);
        ArgumentNullException.ThrowIfNull(cache);
        _applicationAccessEvaluator = applicationAccessEvaluator;
        _pdp = pdp;
        _policyStore = policyStore;
        _fieldAccessEvaluator = fieldAccessEvaluator;
        _cache = cache;
    }

    public async Task<ComputedFieldAuthorizationDecision> EvaluateAsync(
        ComputedFieldAuthorizationRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        cancellationToken.ThrowIfCancellationRequested();

        if (!IsValidRequest(request))
        {
            return ComputedFieldAuthorizationDecision.Deny(InvalidRequest);
        }

        // Take an immutable snapshot so the dependency set used for validation, cache identity
        // and field checks cannot drift if a caller supplied a mutable collection.
        request = request with
        {
            DependencyClosureFieldIds = Array.AsReadOnly(request.DependencyClosureFieldIds.ToArray())
        };

        var principal = request.Principal;
        if (!principal.IsActive
            || principal.IsBootstrapCredential
            || principal.PrincipalId == Guid.Empty
            || principal.RoleCodes is null
            || principal.RoleCodes.Count == 0)
        {
            return ComputedFieldAuthorizationDecision.Deny(DependencyForbidden);
        }

        var roles = principal.RoleCodes
            .Where(static role => !string.IsNullOrWhiteSpace(role))
            .Select(static role => role.Trim().ToLowerInvariant())
            .Distinct(StringComparer.Ordinal)
            .OrderBy(static role => role, StringComparer.Ordinal)
            .ToArray();
        if (roles.Length == 0)
        {
            return ComputedFieldAuthorizationDecision.Deny(DependencyForbidden);
        }

        long initialRevision;
        try
        {
            initialRevision = await _policyStore
                .GetPolicyRevisionAsync(request.ApplicationId, cancellationToken)
                .ConfigureAwait(false);
            if (initialRevision < 0)
            {
                return ComputedFieldAuthorizationDecision.Deny(DependencyForbidden);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception)
        {
            // A revision read failure means the cache cannot be proven current.
            return ComputedFieldAuthorizationDecision.Deny(DependencyForbidden);
        }

        var key = CreateCacheKey(request, roles, initialRevision);
        if (_cache.TryGet(key, out var cached) && cached is not null)
        {
            // Re-check the revision after lookup so a concurrent committed policy mutation cannot
            // be hidden by a cache hit whose first revision read happened just before the commit.
            try
            {
                var cacheValidationRevision = await _policyStore
                    .GetPolicyRevisionAsync(request.ApplicationId, cancellationToken)
                    .ConfigureAwait(false);
                if (cacheValidationRevision == initialRevision)
                {
                    return cached;
                }

                return ComputedFieldAuthorizationDecision.Deny(
                    DependencyForbidden,
                    cacheValidationRevision);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception)
            {
                return ComputedFieldAuthorizationDecision.Deny(DependencyForbidden, initialRevision);
            }
        }

        ApplicationAccessDecision applicationDecision;
        try
        {
            applicationDecision = await _applicationAccessEvaluator.EvaluateAsync(
                principal,
                request.ApplicationId,
                request.ApplicationCode,
                cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception)
        {
            return ComputedFieldAuthorizationDecision.Deny(DependencyForbidden, initialRevision);
        }

        if (!applicationDecision.Allowed)
        {
            return ComputedFieldAuthorizationDecision.Deny(DependencyForbidden, initialRevision);
        }

        AuthorizationDecision entityDecision;
        try
        {
            entityDecision = await _pdp.EvaluateAsync(
                new AuthorizationRequest(
                    principal,
                    request.ApplicationId,
                    request.ApplicationCode,
                    request.EntityCode,
                    AuthorizationContractConstants.ActionRead,
                    request.RequiresAggregate),
                cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception)
        {
            return ComputedFieldAuthorizationDecision.Deny(DependencyForbidden, initialRevision);
        }

        // The revision must be stable across policy evaluation. This closes the gap between
        // the PDP's policy read and the cache identity if a policy mutation commits concurrently.
        long finalRevision;
        try
        {
            finalRevision = await _policyStore
                .GetPolicyRevisionAsync(request.ApplicationId, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception)
        {
            return ComputedFieldAuthorizationDecision.Deny(DependencyForbidden, initialRevision);
        }

        if (finalRevision != initialRevision)
        {
            return ComputedFieldAuthorizationDecision.Deny(DependencyForbidden, finalRevision);
        }

        if (entityDecision.Decision != AuthorizationDecisionType.Permit)
        {
            return ComputedFieldAuthorizationDecision.Deny(DependencyForbidden, finalRevision);
        }

        // Computed field output itself is an ordinary readable field.
        if (!_fieldAccessEvaluator.IsFieldAllowed(
                entityDecision.FieldPolicies,
                request.ComputedFieldId,
                FieldAccessPurpose.Read))
        {
            return ComputedFieldAuthorizationDecision.Deny(UsageForbidden, finalRevision);
        }

        // Every transitive dependency is independently required to be readable AND computable.
        // Hidden/WriteOnly/Masked are denied by A3's sole FieldAccessEvaluator. A non-null usages
        // list must contain both independent grants; null retains the frozen legacy compatibility.
        foreach (var dependencyFieldId in request.DependencyClosureFieldIds)
        {
            if (!_fieldAccessEvaluator.IsFieldAllowed(
                    entityDecision.FieldPolicies,
                    dependencyFieldId,
                    FieldAccessPurpose.Read)
                || !_fieldAccessEvaluator.IsFieldAllowed(
                    entityDecision.FieldPolicies,
                    dependencyFieldId,
                    FieldAccessPurpose.Compute))
            {
                return ComputedFieldAuthorizationDecision.Deny(UsageForbidden, finalRevision);
            }
        }

        var allowed = ComputedFieldAuthorizationDecision.Permit(
            finalRevision,
            entityDecision.RecordScope ?? RecordScopeAst.None());
        _cache.Set(key, allowed);
        return allowed;
    }

    private static bool IsValidRequest(ComputedFieldAuthorizationRequest request)
    {
        if (request.Principal is null
            || request.ApplicationId == Guid.Empty
            || request.DefinitionVersion < 1
            || request.ExpressionVersion < 2
            || !IdentifierPattern.IsMatch(request.ApplicationCode ?? string.Empty)
            || !IdentifierPattern.IsMatch(request.EntityCode ?? string.Empty)
            || !IdentifierPattern.IsMatch(request.ComputedFieldId ?? string.Empty)
            || !SemanticVersionPattern.IsMatch(request.EngineSemanticVersion ?? string.Empty)
            || string.IsNullOrWhiteSpace(request.CorrelationId)
            || request.DependencyClosureFieldIds is null
            || request.DependencyClosureFieldIds.Count > MaximumDependencies)
        {
            return false;
        }

        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var fieldId in request.DependencyClosureFieldIds)
        {
            if (!IdentifierPattern.IsMatch(fieldId ?? string.Empty)
                || string.Equals(fieldId, request.ComputedFieldId, StringComparison.Ordinal)
                || !seen.Add(fieldId))
            {
                return false;
            }
        }

        return true;
    }

    private static ComputedFieldAuthorizationCacheKey CreateCacheKey(
        ComputedFieldAuthorizationRequest request,
        IReadOnlyList<string> normalizedRoles,
        long policyRevision) =>
        new(
            request.Principal.PrincipalId,
            request.Principal.ActiveDepartmentId,
            HashStrings(normalizedRoles),
            request.ApplicationId,
            request.EntityCode,
            request.ComputedFieldId,
            request.DefinitionVersion,
            request.ExpressionVersion,
            request.EngineSemanticVersion,
            HashStrings(request.DependencyClosureFieldIds.OrderBy(static field => field, StringComparer.Ordinal).ToArray()),
            request.RequiresAggregate,
            policyRevision);

    private static string HashStrings(IEnumerable<string> values)
    {
        var builder = new StringBuilder();
        foreach (var value in values)
        {
            builder.Append(value.Length.ToString(System.Globalization.CultureInfo.InvariantCulture));
            builder.Append(':');
            builder.Append(value);
        }

        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(builder.ToString())))
            .ToLowerInvariant();
    }
}
