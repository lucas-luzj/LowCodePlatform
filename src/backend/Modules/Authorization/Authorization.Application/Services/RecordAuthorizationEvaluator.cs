using LowCodePlatform.Authorization.Application.Abstractions;
using LowCodePlatform.Authorization.Contracts;

namespace LowCodePlatform.Authorization.Application.Services;

/// <summary>
/// Pure, fail-closed evaluator for record-level scopes and field write policies.
/// <para>
/// Record scopes follow the same semantics as the Query side <c>RecordScopeSqlCompiler</c>:
/// <c>all</c>, <c>none</c>, <c>created_by_self</c>, <c>owned_by_self</c>,
/// <c>current_department</c>, <c>specific_departments</c>, <c>managed_departments</c>,
/// <c>union</c> and <c>intersection</c>. Unknown kinds, missing scopes, empty union/intersection
/// children and <c>current_department</c> without a validated active department all deny.
/// </para>
/// <para>
/// Field write policies: a field without an explicit rule is writable; <c>Edit</c> and
/// <c>WriteOnly</c> are writable only when the rule has no <c>usages</c> whitelist or the
/// whitelist contains <c>write</c>; <c>Read</c>, <c>Masked</c>, <c>Hidden</c> and undefined levels
/// deny.
/// </para>
/// </summary>
public sealed class DefaultRecordAuthorizationEvaluator : IRecordAuthorizationEvaluator
{
    public const string ScopeForbiddenCode = "OPERATION_FORBIDDEN";
    public const string FieldForbiddenCode = "OPERATION_FIELD_FORBIDDEN";

    public RecordAuthorizationResult Evaluate(RecordAuthorizationContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        if (context.Principal is null || context.Decision is null || context.Record is null)
        {
            return Deny(ScopeForbiddenCode, "Record authorization context is incomplete.");
        }

        if (context.Decision.Decision != AuthorizationDecisionType.Permit)
        {
            return Deny(ScopeForbiddenCode, "The principal is not authorized to execute this operation.");
        }

        if (!EvaluateScope(context.Decision.RecordScope, context.Principal, context.Record))
        {
            return Deny(ScopeForbiddenCode, "The target record is outside the permitted record scope.");
        }

        var deniedFields = EvaluateFieldPolicies(
            context.Decision.FieldPolicies,
            context.FieldsToWrite);
        if (deniedFields.Count > 0)
        {
            return new RecordAuthorizationResult(
                Allowed: false,
                DenyCode: FieldForbiddenCode,
                DenyMessage: "The principal is not authorized to write one or more target fields.",
                DeniedFields: deniedFields);
        }

        return new RecordAuthorizationResult(
            Allowed: true,
            DenyCode: null,
            DenyMessage: null,
            DeniedFields: []);
    }

    private static RecordAuthorizationResult Deny(string code, string message) =>
        new(
            Allowed: false,
            DenyCode: code,
            DenyMessage: message,
            DeniedFields: []);

    private static bool EvaluateScope(
        RecordScopeAst? scope,
        PrincipalContext principal,
        RecordAuthorizationResource record)
    {
        if (scope is null)
        {
            return false;
        }

        var kind = scope.Kind?.Trim().ToLowerInvariant();
        switch (kind)
        {
            case RecordScopeAst.KindAll:
                return true;

            case RecordScopeAst.KindNone:
                return false;

            case RecordScopeAst.KindCreatedBySelf:
                return record.CreatedBy == principal.PrincipalId;

            case RecordScopeAst.KindOwnedBySelf:
                return record.OwnerUserId is { } ownerUserId && ownerUserId == principal.PrincipalId;

            case RecordScopeAst.KindCurrentDepartment:
                if (principal.ActiveDepartmentId is not { } activeDepartmentId)
                {
                    return false;
                }

                return record.OwnerDepartmentId is { } ownerDepartmentId
                    && ownerDepartmentId == activeDepartmentId;

            case RecordScopeAst.KindSpecificDepartments:
                if (scope.DepartmentIds is null || scope.DepartmentIds.Count == 0)
                {
                    return false;
                }

                return record.OwnerDepartmentId is { } specificDepartmentId
                    && scope.DepartmentIds.Contains(specificDepartmentId);

            case RecordScopeAst.KindManagedDepartments:
                if (principal.ManagedDepartmentIds is null || principal.ManagedDepartmentIds.Count == 0)
                {
                    return false;
                }

                return record.OwnerDepartmentId is { } managedDepartmentId
                    && principal.ManagedDepartmentIds.Contains(managedDepartmentId);

            case RecordScopeAst.KindUnion:
                if (scope.Children is null || scope.Children.Count == 0)
                {
                    return false;
                }

                foreach (var child in scope.Children)
                {
                    if (EvaluateScope(child, principal, record))
                    {
                        return true;
                    }
                }

                return false;

            case RecordScopeAst.KindIntersection:
                if (scope.Children is null || scope.Children.Count == 0)
                {
                    return false;
                }

                foreach (var child in scope.Children)
                {
                    if (!EvaluateScope(child, principal, record))
                    {
                        return false;
                    }
                }

                return true;

            default:
                return false;
        }
    }

    private static List<string> EvaluateFieldPolicies(
        IReadOnlyDictionary<string, FieldPolicyRule>? fieldPolicies,
        IReadOnlyCollection<string>? fieldsToWrite)
    {
        var denied = new List<string>();
        if (fieldsToWrite is null || fieldsToWrite.Count == 0)
        {
            return denied;
        }

        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var field in fieldsToWrite)
        {
            if (string.IsNullOrWhiteSpace(field))
            {
                denied.Add(field ?? string.Empty);
                continue;
            }

            if (!seen.Add(field))
            {
                continue;
            }

            if (fieldPolicies is null || !fieldPolicies.TryGetValue(field, out var rule) || rule is null)
            {
                // No explicit rule: writable by default.
                continue;
            }

            if (rule.Level is FieldPermissionLevel.Edit or FieldPermissionLevel.WriteOnly)
            {
                if (rule.Usages is not null
                    && !rule.Usages.Contains(AuthorizationContractConstants.FieldUsageWrite, StringComparer.Ordinal))
                {
                    denied.Add(field);
                }

                continue;
            }

            // Read, Masked, Hidden and any undefined level fail closed.
            denied.Add(field);
        }

        return denied;
    }
}
