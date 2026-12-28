using LowCodePlatform.Authorization.Contracts;

namespace LowCodePlatform.Authorization.Application.Abstractions;

/// <summary>
/// Ownership metadata of the target business record required to evaluate record-level scopes.
/// </summary>
public sealed record RecordAuthorizationResource(
    Guid RecordId,
    Guid? OwnerDepartmentId,
    Guid? OwnerUserId,
    Guid CreatedBy);

/// <summary>
/// Input for record-level and field-level authorization evaluation. <see cref="FieldsToWrite"/>
/// lists the fields the caller intends to write; <c>null</c> or empty skips field checks.
/// </summary>
public sealed record RecordAuthorizationContext(
    PrincipalContext Principal,
    AuthorizationDecision Decision,
    RecordAuthorizationResource Record,
    IReadOnlyCollection<string>? FieldsToWrite = null);

/// <summary>
/// Result of record-level and field-level authorization evaluation. Fail-closed: when
/// <see cref="Allowed"/> is <c>false</c> the operation must be rejected with <see cref="DenyCode"/>.
/// </summary>
public sealed record RecordAuthorizationResult(
    bool Allowed,
    string? DenyCode,
    string? DenyMessage,
    IReadOnlyCollection<string> DeniedFields);

/// <summary>
/// Evaluates the PDP-provided record scope and field policies against a concrete record.
/// Implementations are pure functions with no IO and must fail closed.
/// </summary>
public interface IRecordAuthorizationEvaluator
{
    RecordAuthorizationResult Evaluate(RecordAuthorizationContext context);
}
