using LowCodePlatform.Authorization.Contracts;

namespace LowCodePlatform.Authorization.Application.Abstractions;

/// <summary>
/// Request to authorize a published computed field against its complete, transitive dependency
/// closure. The caller must obtain these identifiers from an immutable Definition dependency
/// graph, not from client input. The root field is checked for read; dependencies require both
/// read and compute. Aggregate callers must set <see cref="RequiresAggregate"/> from the published
/// expression and apply the returned record scope before evaluating any aggregate.
/// </summary>
public sealed record ComputedFieldAuthorizationRequest(
    PrincipalContext Principal,
    Guid ApplicationId,
    string ApplicationCode,
    string EntityCode,
    string ComputedFieldId,
    long DefinitionVersion,
    int ExpressionVersion,
    string EngineSemanticVersion,
    IReadOnlyCollection<string> DependencyClosureFieldIds,
    bool RequiresAggregate = false,
    string? CorrelationId = null);

/// <summary>
/// Sanitized A3 result. It deliberately contains no denied field identifiers or field values.
/// A permit also carries the PDP record scope that must be enforced before aggregate execution.
/// </summary>
public sealed record ComputedFieldAuthorizationDecision(
    bool Allowed,
    string? ErrorCode,
    long PolicyRevision,
    RecordScopeAst RecordScope)
{
    public static ComputedFieldAuthorizationDecision Permit(long revision, RecordScopeAst scope) =>
        new(true, null, revision, scope ?? RecordScopeAst.None());

    public static ComputedFieldAuthorizationDecision Deny(string code, long revision = 0) =>
        new(false, code, revision, RecordScopeAst.None());
}

/// <summary>
/// Authoritative A3 entry point for computed-field dependency closure authorization (REM-CF-008/011).
/// Implementations reuse IAuthorizationPdp and IFieldAccessEvaluator; they must not implement a
/// parallel policy model or return denied field identifiers to the caller.
/// </summary>
public interface IComputedFieldAuthorizationEvaluator
{
    Task<ComputedFieldAuthorizationDecision> EvaluateAsync(
        ComputedFieldAuthorizationRequest request,
        CancellationToken cancellationToken = default);
}

/// <summary>
/// Cache identity for one computed-field authorization decision. Every input that can change the
/// authorization result or dependency set is bound into the key, including policy revision.
/// </summary>
public readonly record struct ComputedFieldAuthorizationCacheKey(
    Guid PrincipalId,
    Guid? ActiveDepartmentId,
    string EffectiveRoleSetHash,
    Guid ApplicationId,
    string ApplicationCode,
    string EntityCode,
    string ComputedFieldId,
    long DefinitionVersion,
    int ExpressionVersion,
    string EngineSemanticVersion,
    string DependencyClosureHash,
    bool RequiresAggregate,
    long PolicyRevision);

public interface IComputedFieldAuthorizationCache
{
    bool TryGet(
        ComputedFieldAuthorizationCacheKey key,
        out ComputedFieldAuthorizationDecision? decision);

    void Set(
        ComputedFieldAuthorizationCacheKey key,
        ComputedFieldAuthorizationDecision decision);

    void InvalidateApplication(Guid applicationId);
    void InvalidatePrincipal(Guid principalId);
    void InvalidateAll();
}
