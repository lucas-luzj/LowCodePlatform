using System.Text.Json;
using LowCodePlatform.Authorization.Contracts;

namespace LowCodePlatform.Authorization.Application.Abstractions;

/// <summary>
/// Field usage purpose evaluated by the authoritative A3 field access evaluator. Read and
/// compute are independent permissions and never imply each other.
/// </summary>
public enum FieldAccessPurpose
{
    Read,
    Compute
}

/// <summary>
/// Result of evaluating a set of field names for a purpose. Only field names are reported;
/// field values are never included so the result can be safely placed in error messages.
/// </summary>
public sealed record FieldAccessDecision(
    IReadOnlyList<string> AllowedFields,
    IReadOnlyList<string> DeniedFields)
{
    public bool IsAllowed => DeniedFields.Count == 0;
}

/// <summary>
/// Single authoritative implementation of A3 field access rules shared by Operation and BEP.
/// <para>
/// Rules:
/// <list type="bullet">
/// <item>No explicit rule for a field: allowed (legacy policy compatibility).</item>
/// <item><c>Hidden</c>/<c>WriteOnly</c>: denied for every purpose.</item>
/// <item><c>Masked</c>: allowed for read (masked output), denied as a compute input so results
/// cannot be used to reconstruct the raw value.</item>
/// <item><c>Read</c>/<c>Edit</c>: base-allowed for read and compute.</item>
/// <item>Non-null <c>usages</c> whitelist: read requires <c>read</c>; compute requires
/// <c>compute</c>. The two usages are independent.</item>
/// <item>Undefined permission levels fail closed.</item>
/// </list>
/// </para>
/// </summary>
public interface IFieldAccessEvaluator
{
    bool IsFieldAllowed(
        IReadOnlyDictionary<string, FieldPolicyRule>? fieldPolicies,
        string field,
        FieldAccessPurpose purpose);

    FieldAccessDecision Evaluate(
        IReadOnlyDictionary<string, FieldPolicyRule>? fieldPolicies,
        IReadOnlyCollection<string> fields,
        FieldAccessPurpose purpose);

    /// <summary>
    /// Produces a read-safe copy of a record data object: fields denied for read are removed and
    /// <c>Masked</c> fields are masked using the configured mask strategy.
    /// </summary>
    JsonElement ProjectReadableData(
        IReadOnlyDictionary<string, FieldPolicyRule>? fieldPolicies,
        JsonElement data);
}
