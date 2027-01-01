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
    private const int MaximumDependencyTargets = 32;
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

        // Snapshot dependency targets before validation so one mutable caller collection
        // cannot change the field set between validation, cache identity and PDP evaluation.
        try
        {
            if (request.DependencyTargets is null)
            {
                return ComputedFieldAuthorizationDecision.Deny(InvalidRequest);
            }

            request = request with
            {
                DependencyTargets = Array.AsReadOnly(request.DependencyTargets
                    .Select(target => target is null
                        ? null!
                        : target with
                        {
                            FieldIds = target.FieldIds is null
                                ? null!
                                : Array.AsReadOnly(target.FieldIds.ToArray())
                        })
                    .ToArray())
            };
        }
        catch (Exception)
        {
            return ComputedFieldAuthorizationDecision.Deny(InvalidRequest);
        }

        if (!IsValidRequest(request))
        {
            return ComputedFieldAuthorizationDecision.Deny(InvalidRequest);
        }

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

        var targets = request.DependencyTargets.ToDictionary(
            static target => target.EntityCode,
            StringComparer.Ordinal);
        if (!targets.ContainsKey(request.EntityCode))
        {
            targets.Add(
                request.EntityCode,
                new ComputedFieldDependencyAuthorizationTarget(
                    request.EntityCode,
                    Array.Empty<string>()));
        }

        var entityScopes = new List<ComputedFieldEntityRecordScope>(targets.Count);
        foreach (var target in targets.Values.OrderBy(static target => target.EntityCode, StringComparer.Ordinal))
        {
            AuthorizationDecision entityDecision;
            try
            {
                entityDecision = await _pdp.EvaluateAsync(
                    new AuthorizationRequest(
                        principal,
                        request.ApplicationId,
                        request.ApplicationCode,
                        target.EntityCode,
                        AuthorizationContractConstants.ActionRead,
                        target.RequiresAggregate),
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

            if (entityDecision.Decision != AuthorizationDecisionType.Permit)
            {
                return ComputedFieldAuthorizationDecision.Deny(DependencyForbidden, initialRevision);
            }

            if (string.Equals(target.EntityCode, request.EntityCode, StringComparison.Ordinal)
                && !_fieldAccessEvaluator.IsFieldAllowed(
                    entityDecision.FieldPolicies,
                    request.ComputedFieldId,
                    FieldAccessPurpose.Read))
            {
                return ComputedFieldAuthorizationDecision.Deny(UsageForbidden, initialRevision);
            }

            // The target entity may differ for field_path_ref or aggregate_ref. Its own PDP and
            // field policy map must authorize every transitive dependency; root-entity policies
            // are never reused for related-entity fields.
            foreach (var dependencyFieldId in target.FieldIds)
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
                    return ComputedFieldAuthorizationDecision.Deny(UsageForbidden, initialRevision);
                }
            }

            entityScopes.Add(new ComputedFieldEntityRecordScope(
                target.EntityCode,
                entityDecision.RecordScope ?? RecordScopeAst.None(),
                target.RequiresAggregate));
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
            Array.AsReadOnly(entityScopes.ToArray()));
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
            || request.DependencyTargets is null
            || request.DependencyTargets.Count > MaximumDependencyTargets)
        {
            return false;
        }

        var seenTargets = new HashSet<string>(StringComparer.Ordinal);
        var totalDependencies = 0;
        foreach (var target in request.DependencyTargets)
        {
            if (target is null
                || !IdentifierPattern.IsMatch(target.EntityCode ?? string.Empty)
                || target.FieldIds is null
                || !seenTargets.Add(target.EntityCode))
            {
                return false;
            }

            var seenFields = new HashSet<string>(StringComparer.Ordinal);
            foreach (var fieldId in target.FieldIds)
            {
                totalDependencies++;
                if (totalDependencies > MaximumDependencies
                    || !IdentifierPattern.IsMatch(fieldId ?? string.Empty)
                    || (string.Equals(target.EntityCode, request.EntityCode, StringComparison.Ordinal)
                        && string.Equals(fieldId, request.ComputedFieldId, StringComparison.Ordinal))
                    || !seenFields.Add(fieldId))
                {
                    return false;
                }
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
            request.ApplicationCode,
            request.EntityCode,
            request.ComputedFieldId,
            request.DefinitionVersion,
            request.ExpressionVersion,
            request.EngineSemanticVersion,
            HashDependencyTargets(request.DependencyTargets),
            policyRevision);

    private static string HashDependencyTargets(
        IReadOnlyCollection<ComputedFieldDependencyAuthorizationTarget> targets)
    {
        var builder = new StringBuilder();
        var orderedTargets = targets
            .OrderBy(static target => target.EntityCode, StringComparer.Ordinal)
            .ToArray();
        AppendPart(builder, orderedTargets.Length.ToString(System.Globalization.CultureInfo.InvariantCulture));

        foreach (var target in orderedTargets)
        {
            AppendPart(builder, target.EntityCode);
            AppendPart(builder, target.RequiresAggregate ? "1" : "0");
            var fields = target.FieldIds
                .OrderBy(static field => field, StringComparer.Ordinal)
                .ToArray();
            AppendPart(builder, fields.Length.ToString(System.Globalization.CultureInfo.InvariantCulture));
            foreach (var field in fields)
            {
                AppendPart(builder, field);
            }
        }

        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(builder.ToString())))
            .ToLowerInvariant();
    }

    private static void AppendPart(StringBuilder builder, string value)
    {
        builder.Append(value.Length.ToString(System.Globalization.CultureInfo.InvariantCulture));
        builder.Append(':');
        builder.Append(value);
    }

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
