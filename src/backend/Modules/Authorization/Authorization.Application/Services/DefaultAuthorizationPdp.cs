using LowCodePlatform.Authorization.Application.Abstractions;
using LowCodePlatform.Authorization.Contracts;
using LowCodePlatform.Authorization.Domain;

namespace LowCodePlatform.Authorization.Application.Services;

/// <summary>
/// Fail-closed Policy Decision Point. Rules:
/// <list type="bullet">
/// <item>Inactive principals, missing roles and unmatched policies deny access.</item>
/// <item>Any matching active <c>deny</c> policy wins over all <c>permit</c> policies.</item>
/// <item>Store failures, malformed policies or invalid record scopes produce <c>Indeterminate</c>.</item>
/// <item>Matching <c>permit</c> policies merge record scopes with union and merge field policies with
/// strict least-privilege priority: explicit <c>Hidden</c>/<c>WriteOnly</c> cannot be elevated by
/// another role, otherwise the higher read level (<c>Masked &lt; Read &lt; Edit</c>) wins.</item>
/// </list>
/// </summary>
public sealed class DefaultAuthorizationPdp : IAuthorizationPdp
{
    private readonly IAuthorizationPolicyStore _policyStore;

    public DefaultAuthorizationPdp(IAuthorizationPolicyStore policyStore)
    {
        _policyStore = policyStore ?? throw new ArgumentNullException(nameof(policyStore));
    }

    public async Task<AuthorizationDecision> EvaluateAsync(
        AuthorizationRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        cancellationToken.ThrowIfCancellationRequested();

        var principal = request.Principal;
        if (principal is null || !principal.IsActive)
        {
            return AuthorizationDecision.Deny(AuthorizationErrorCodes.Forbidden);
        }

        var roleCodes = (principal.RoleCodes ?? [])
            .Where(static role => !string.IsNullOrWhiteSpace(role))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();

        if (roleCodes.Length == 0)
        {
            return AuthorizationDecision.Deny(AuthorizationErrorCodes.Forbidden);
        }

        IReadOnlyList<EntityAccessPolicy> policies;
        try
        {
            policies = await _policyStore
                .ListPoliciesAsync(request.ApplicationId, request.EntityCode, roleCodes, cancellationToken)
                .ConfigureAwait(false) ?? [];
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception)
        {
            return AuthorizationDecision.Indeterminate(AuthorizationErrorCodes.Indeterminate);
        }

        var matched = policies
            .Where(policy => policy is not null
                && policy.IsActive
                && policy.ApplicationId == request.ApplicationId
                && string.Equals(policy.EntityCode, request.EntityCode, StringComparison.OrdinalIgnoreCase)
                && !string.IsNullOrWhiteSpace(policy.RoleCode)
                && roleCodes.Contains(policy.RoleCode, StringComparer.OrdinalIgnoreCase))
            .ToList();

        if (matched.Count == 0)
        {
            return AuthorizationDecision.Deny(AuthorizationErrorCodes.Forbidden);
        }

        var permits = new List<(EntityAccessPolicy Policy, RecordScopeAst Scope)>();
        var denies = new List<EntityAccessPolicy>();

        try
        {
            foreach (var policy in matched)
            {
                var effect = policy.Effect?.Trim().ToLowerInvariant();
                if (effect is not (AuthorizationContractConstants.EffectPermit or AuthorizationContractConstants.EffectDeny))
                {
                    return AuthorizationDecision.Indeterminate(AuthorizationErrorCodes.Indeterminate);
                }

                ValidateFieldPolicies(policy.FieldPolicies);
                var scope = RecordScopeNormalizer.Normalize(policy.RecordScope);

                if (effect == AuthorizationContractConstants.EffectDeny)
                {
                    denies.Add(policy);
                }
                else
                {
                    permits.Add((policy, scope));
                }
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception)
        {
            return AuthorizationDecision.Indeterminate(AuthorizationErrorCodes.Indeterminate);
        }

        if (denies.Count > 0)
        {
            return AuthorizationDecision.Deny(
                AuthorizationErrorCodes.Forbidden,
                denies.Select(static policy => policy.Id).OrderBy(static id => id).ToArray());
        }

        permits.Sort(static (left, right) =>
        {
            var priority = right.Policy.Priority.CompareTo(left.Policy.Priority);
            return priority != 0 ? priority : left.Policy.Id.CompareTo(right.Policy.Id);
        });

        RecordScopeAst mergedScope;
        try
        {
            mergedScope = RecordScopeNormalizer.Union(permits.Select(static permit => permit.Scope));
        }
        catch (Exception)
        {
            return AuthorizationDecision.Indeterminate(AuthorizationErrorCodes.Indeterminate);
        }

        var mergedFields = MergeFieldPolicies(permits.Select(static permit => permit.Policy));
        var allowAggregate = permits.Any(static permit => permit.Policy.AllowAggregate);
        var matchedPolicyIds = permits.Select(static permit => permit.Policy.Id).ToArray();

        if (request.RequireAggregate && !allowAggregate)
        {
            return AuthorizationDecision.Deny(AuthorizationErrorCodes.AggregateForbidden, matchedPolicyIds);
        }

        return new AuthorizationDecision(
            AuthorizationDecisionType.Permit,
            mergedScope,
            mergedFields,
            allowAggregate,
            [AuthorizationContractConstants.EffectPermit],
            matchedPolicyIds);
    }

    private static void ValidateFieldPolicies(IReadOnlyDictionary<string, FieldPolicyRule>? fieldPolicies)
    {
        FieldPolicyValidation.ValidateFieldPolicies(fieldPolicies);
    }

    private static IReadOnlyDictionary<string, FieldPolicyRule> MergeFieldPolicies(IEnumerable<EntityAccessPolicy> policies)
    {
        var order = new List<string>();
        var rulesByField = new Dictionary<string, List<FieldPolicyRule>>(StringComparer.Ordinal);

        foreach (var policy in policies)
        {
            if (policy.FieldPolicies is null)
            {
                continue;
            }

            foreach (var (field, rule) in policy.FieldPolicies)
            {
                if (!rulesByField.TryGetValue(field, out var rules))
                {
                    rules = [];
                    rulesByField[field] = rules;
                    order.Add(field);
                }

                rules.Add(rule);
            }
        }

        var merged = new Dictionary<string, FieldPolicyRule>(StringComparer.Ordinal);
        foreach (var field in order)
        {
            merged[field] = MergeRules(rulesByField[field]);
        }

        return merged;
    }

    private static FieldPolicyRule MergeRules(IReadOnlyList<FieldPolicyRule> rules)
    {
        var mergedUsages = MergeUsages(rules);

        if (rules.Any(static rule => rule.Level == FieldPermissionLevel.Hidden))
        {
            return new FieldPolicyRule(FieldPermissionLevel.Hidden, null, mergedUsages);
        }

        var writeOnly = rules.FirstOrDefault(static rule => rule.Level == FieldPermissionLevel.WriteOnly);
        if (writeOnly is not null)
        {
            return new FieldPolicyRule(FieldPermissionLevel.WriteOnly, writeOnly.MaskStrategy, mergedUsages);
        }

        var best = rules[0];
        for (var index = 1; index < rules.Count; index++)
        {
            var candidate = rules[index];
            var candidateRank = ReadRank(candidate.Level);
            var bestRank = ReadRank(best.Level);

            if (candidateRank > bestRank
                || (candidateRank == bestRank
                    && string.IsNullOrWhiteSpace(best.MaskStrategy)
                    && !string.IsNullOrWhiteSpace(candidate.MaskStrategy)))
            {
                best = candidate;
            }
        }

        return new FieldPolicyRule(best.Level, best.MaskStrategy, mergedUsages);
    }

    /// <summary>
    /// Least-privilege merge of field usage whitelists: a rule with <c>null</c> usages imposes no
    /// usage restriction, so the merged whitelist is the intersection of all non-null lists.
    /// When every rule has <c>null</c> usages the legacy behaviour (<c>null</c>) is preserved.
    /// </summary>
    private static IReadOnlyList<string>? MergeUsages(IReadOnlyList<FieldPolicyRule> rules)
    {
        List<string>? intersection = null;
        foreach (var rule in rules)
        {
            if (rule.Usages is null)
            {
                continue;
            }

            var normalized = rule.Usages
                .Where(static usage => !string.IsNullOrWhiteSpace(usage))
                .Distinct(StringComparer.Ordinal)
                .ToList();
            if (intersection is null)
            {
                intersection = normalized;
            }
            else
            {
                intersection = intersection
                    .Where(usage => normalized.Contains(usage, StringComparer.Ordinal))
                    .ToList();
            }
        }

        return intersection;
    }

    private static int ReadRank(FieldPermissionLevel level) => level switch
    {
        FieldPermissionLevel.Masked => 1,
        FieldPermissionLevel.Read => 2,
        FieldPermissionLevel.Edit => 3,
        _ => 0
    };
}
