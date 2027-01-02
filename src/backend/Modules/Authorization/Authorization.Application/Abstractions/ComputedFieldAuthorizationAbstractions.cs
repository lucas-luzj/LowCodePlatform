using LowCodePlatform.Authorization.Contracts;

namespace LowCodePlatform.Authorization.Application.Abstractions;

/// <summary>
/// Published dependency field set scoped to one owning entity. Definition constructs these targets
/// from the immutable published snapshot, including relationship-path resolution. A target with
/// RequiresAggregate=true must have its record scope applied before reading or aggregating rows.
/// </summary>
public sealed record ComputedFieldDependencyAuthorizationTarget(
    string EntityCode,
    IReadOnlyCollection<string> FieldIds,
    bool RequiresAggregate = false);

/// <summary>
/// Request to authorize a published computed field against its complete, transitive dependency
/// closure. The root field is checked for read in EntityCode; each dependency is checked for both
/// read and compute under its own owning entity's PDP. Relationship path resolution is performed
/// by Definition against the immutable published snapshot, never by the Engine or the client.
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
    IReadOnlyCollection<ComputedFieldDependencyAuthorizationTarget> DependencyTargets,
    string? CorrelationId = null);

/// <summary>
/// Record-scope requirement for one entity in the authorized dependency closure.
/// Consumers must enforce every scope before reading the entity's fields; for aggregate targets
/// this must happen before the aggregation is computed.
/// </summary>
public sealed record ComputedFieldEntityRecordScope(
    string EntityCode,
    RecordScopeAst RecordScope,
    bool RequiresAggregate);

/// <summary>
/// Sanitized A3 result. It deliberately contains no denied field identifiers or field values.
/// Scopes are returned per entity to prevent a root entity's record policy from being reused for
/// relationship or aggregate dependencies owned by a different entity.
/// </summary>
public sealed record ComputedFieldAuthorizationDecision(
    bool Allowed,
    string? ErrorCode,
    long PolicyRevision,
    IReadOnlyList<ComputedFieldEntityRecordScope> EntityRecordScopes,
    bool Masked = false)
{
    public static ComputedFieldAuthorizationDecision Permit(
        long revision,
        IReadOnlyList<ComputedFieldEntityRecordScope> entityRecordScopes,
        bool masked = false) =>
        new(true, null, revision, entityRecordScopes ?? [], masked);

    public static ComputedFieldAuthorizationDecision Deny(string code, long revision = 0) =>
        new(false, code, revision, [], false);
}

/// <summary>
/// Authoritative A3 entry point for computed-field dependency closure authorization (REM-CF-008/011).
/// Implementations reuse IApplicationAccessEvaluator, IAuthorizationPdp and IFieldAccessEvaluator;
/// they must not implement a parallel policy model or return denied field identifiers to the caller.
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
