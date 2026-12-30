namespace LowCodePlatform.Authorization.Contracts;

/// <summary>
/// Shared validation for field policy rules. Policy stores call this on save and load so invalid
/// policies (undefined permission levels or unknown field usages) are rejected with
/// <see cref="AuthorizationErrorCodes.PolicyInvalid"/> instead of silently weakening authorization.
/// </summary>
public static class FieldPolicyValidation
{
    public static bool IsKnownUsage(string? usage) =>
        usage is not null && AuthorizationContractConstants.AllFieldUsages.Contains(usage);

    public static void ValidateFieldPolicies(IReadOnlyDictionary<string, FieldPolicyRule>? fieldPolicies)
    {
        if (fieldPolicies is null)
        {
            return;
        }

        foreach (var (field, rule) in fieldPolicies)
        {
            if (string.IsNullOrWhiteSpace(field) || rule is null || !Enum.IsDefined(rule.Level))
            {
                throw AuthorizationException.PolicyInvalid("Field policy is invalid.");
            }

            if (rule.Usages is null)
            {
                continue;
            }

            foreach (var usage in rule.Usages)
            {
                if (!IsKnownUsage(usage))
                {
                    throw AuthorizationException.PolicyInvalid(
                        $"Field policy for '{field}' contains an unknown usage '{usage ?? "<null>"}'.");
                }
            }
        }
    }
}
