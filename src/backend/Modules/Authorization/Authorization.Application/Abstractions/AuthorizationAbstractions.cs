using LowCodePlatform.Authorization.Contracts;

namespace LowCodePlatform.Authorization.Application.Abstractions;

/// <summary>
/// Authoritative lookup for active principals, departments, roles and API key SHA-256 hashes.
/// </summary>
public interface IPrincipalDirectory
{
    /// <summary>
    /// Resolves a principal by API key hash and builds the server-validated context.
    /// When <paramref name="requestedDepartmentId"/> is supplied it must be an active membership
    /// of the principal, otherwise <see cref="AuthorizationException"/> with
    /// <see cref="AuthorizationErrorCodes.DepartmentForbidden"/> is thrown.
    /// </summary>
    Task<PrincipalContext?> FindByApiKeyHashAsync(
        string apiKeySha256Hex,
        Guid? requestedDepartmentId = null,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Resolves a principal by id with the same active-department validation semantics as
    /// <see cref="FindByApiKeyHashAsync"/>.
    /// </summary>
    Task<PrincipalContext?> GetByIdAsync(
        Guid principalId,
        Guid? requestedDepartmentId = null,
        CancellationToken cancellationToken = default);
}

/// <summary>
/// Append-only audit trail. Implementations persist the server-validated principal and active
/// department context for each recorded event.
/// </summary>
public interface IAuditTrail
{
    Task RecordAsync(AuditEventRecord entry, CancellationToken cancellationToken = default);
}

/// <summary>
/// Audit entry recorded by the API host. Never contains raw credentials or secrets.
/// </summary>
public sealed record AuditEventRecord(
    Guid? PrincipalId,
    Guid? ActiveDepartmentId,
    string Action,
    string? ResourceType = null,
    string? ResourceId = null,
    string? Result = null,
    string? CorrelationId = null,
    IReadOnlyDictionary<string, string>? Details = null);

/// <summary>
/// Persistence or in-memory source for entity/field access policies.
/// </summary>
public interface IAuthorizationPolicyStore
{
    /// <summary>
    /// Monotonic application policy revision shared by entity and resource policies.
    /// All entity policy mutations are covered by the database revision trigger.
    /// </summary>
    Task<long> GetPolicyRevisionAsync(
        Guid applicationId,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<EntityAccessPolicy>> ListPoliciesAsync(
        Guid applicationId,
        string entityCode,
        IReadOnlyCollection<string> roleCodes,
        CancellationToken cancellationToken = default);

    Task SavePolicyAsync(
        EntityAccessPolicy policy,
        CancellationToken cancellationToken = default);
}

/// <summary>
/// Policy Decision Point. Fail-closed: default deny, explicit deny overrides permit,
/// indeterminate decisions are never allowed to pass.
/// </summary>
public interface IAuthorizationPdp
{
    Task<AuthorizationDecision> EvaluateAsync(
        AuthorizationRequest request,
        CancellationToken cancellationToken = default);
}

/// <summary>
/// Deterministic field masking helper applied strictly before results leave the runtime.
/// </summary>
public interface IFieldMasker
{
    string Mask(string? value, string? strategy = null);
}
