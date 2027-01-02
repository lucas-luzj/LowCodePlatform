using System.Text.Json;
using LowCodePlatform.Expressions.Contracts;

namespace LowCodePlatform.Expressions.Engine.Evaluation;

/// <summary>
/// Converts a trusted Engine result into the explicit ComputationProtocol 1.1 representation.
/// Masked values are replaced before serialization so their raw value never reaches the wire.
/// </summary>
public static class ComputedFieldV2ResultSerializer
{
    public static ComputationResult CreateResult(
        string fieldId,
        ExpressionValue value,
        bool computed,
        bool masked,
        int? definitionVersion,
        string engineSemanticVersion)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(fieldId);
        ArgumentNullException.ThrowIfNull(value);
        ArgumentException.ThrowIfNullOrWhiteSpace(engineSemanticVersion);
        if (definitionVersion is < 1)
            throw new ArgumentOutOfRangeException(nameof(definitionVersion));
        if (!System.Text.RegularExpressions.Regex.IsMatch(
                fieldId,
                "^[a-z][a-z0-9_]{0,149}$",
                System.Text.RegularExpressions.RegexOptions.CultureInvariant)
            || !System.Text.RegularExpressions.Regex.IsMatch(
                engineSemanticVersion,
                "^[0-9]+\\.[0-9]+\\.[0-9]+$",
                System.Text.RegularExpressions.RegexOptions.CultureInvariant))
            throw new InvalidOperationException("Computation result identity or semantic version is invalid.");

        var protocolValue = masked
            ? new ComputationResultValue.NullValue()
            : ComputationResultValue.FromExpressionValue(value);

        return new ComputationResult(
            fieldId,
            computed,
            masked,
            protocolValue,
            definitionVersion,
            engineSemanticVersion);
    }

    public static string Serialize(
        string fieldId,
        ExpressionValue value,
        bool computed,
        bool masked,
        int? definitionVersion,
        string engineSemanticVersion) =>
        JsonSerializer.Serialize(CreateResult(
            fieldId,
            value,
            computed,
            masked,
            definitionVersion,
            engineSemanticVersion));
}
