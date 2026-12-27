using LowCodePlatform.Authorization.Application.Abstractions;
using LowCodePlatform.Authorization.Contracts;

namespace LowCodePlatform.Authorization.Application.Services;

/// <summary>
/// Deterministic, non-reversible field masker. Unknown or missing strategies fall back to
/// <c>default</c> so a raw sensitive value can never be returned by accident. Exceptions and logs
/// never contain the original value.
/// </summary>
public sealed class DefaultFieldMasker : IFieldMasker
{
    public const string StrategyPhone = "phone";
    public const string StrategyEmail = "email";
    public const string StrategyFull = "full";

    public string Mask(string? value, string? strategy = null)
    {
        if (string.IsNullOrEmpty(value))
        {
            return string.Empty;
        }

        var normalized = string.IsNullOrWhiteSpace(strategy)
            ? AuthorizationContractConstants.DefaultMaskStrategy
            : strategy.Trim().ToLowerInvariant();

        return normalized switch
        {
            StrategyPhone => MaskPhone(value),
            StrategyEmail => MaskEmail(value),
            StrategyFull => new string('*', value.Length),
            _ => MaskDefault(value)
        };
    }

    private static string MaskDefault(string value)
    {
        if (value.Length <= 2)
        {
            return new string('*', value.Length);
        }

        return string.Concat(value.AsSpan(0, 1), new string('*', value.Length - 2), value.AsSpan(value.Length - 1, 1));
    }

    private static string MaskPhone(string value)
    {
        if (value.Length < 8)
        {
            return new string('*', value.Length);
        }

        return string.Concat(value.AsSpan(0, 3), "****", value.AsSpan(value.Length - 4, 4));
    }

    private static string MaskEmail(string value)
    {
        var atIndex = value.LastIndexOf('@');
        if (atIndex <= 0 || atIndex == value.Length - 1)
        {
            return new string('*', value.Length);
        }

        var domain = value.AsSpan(atIndex + 1);
        return string.Concat(value.AsSpan(0, 1), "***@", domain);
    }
}
