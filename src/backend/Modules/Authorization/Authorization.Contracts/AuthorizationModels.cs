using System.Text.Json.Serialization;

namespace LowCodePlatform.Authorization.Contracts;

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum AuthorizationDecisionType
{
    Permit,
    Deny,
    NotApplicable,
    Indeterminate
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum FieldPermissionLevel
{
    Hidden,
    WriteOnly,
    Masked,
    Read,
    Edit
}

/// <summary>
/// Time-bounded membership between a principal and a department. A principal may hold several
/// active memberships; exactly one may be primary and acts as the default active department.
/// </summary>
public sealed record DepartmentMembership(
    Guid DepartmentId,
    bool IsPrimary = false,
    bool IsManager = false,
    DateTimeOffset? ValidFrom = null,
    DateTimeOffset? ValidTo = null);

/// <summary>
/// Server-built identity and department context used by the PDP and query authorization planner.
/// Client-supplied department or role claims are never trusted as authorization scope:
/// <list type="bullet">
/// <item><see cref="DepartmentMemberships"/> is the set of active department memberships.</item>
/// <item><see cref="ActiveDepartmentId"/> is the server-validated department selected for this
/// request; PDP and record scopes must only ever use this value.</item>
/// <item><see cref="ManagedDepartmentIds"/> lists departments the principal manages.</item>
/// <item><see cref="IsBootstrapCredential"/> marks the shared operational Admin API key identity
/// which is restricted to bootstrap/ops endpoints and never accepted as a business principal.</item>
/// </list>
/// </summary>
public sealed record PrincipalContext(
    Guid PrincipalId,
    string Username,
    string DisplayName,
    Guid? ActiveDepartmentId,
    IReadOnlyList<string> RoleCodes,
    IReadOnlyList<Guid> ManagedDepartmentIds,
    bool IsActive = true,
    IReadOnlyList<DepartmentMembership>? DepartmentMemberships = null,
    bool IsBootstrapCredential = false)
{
    /// <summary>Active department memberships (never null).</summary>
    public IReadOnlyList<DepartmentMembership> DepartmentMemberships { get; init; } =
        DepartmentMemberships ?? [];
}

/// <summary>
/// Discriminated AST describing row-level record visibility enforced before filtering,
/// sorting, pagination and aggregation.
/// </summary>
public sealed record RecordScopeAst(
    [property: JsonPropertyName("kind")] string Kind,
    [property: JsonPropertyName("department_ids")] IReadOnlyList<Guid>? DepartmentIds = null,
    [property: JsonPropertyName("children")] IReadOnlyList<RecordScopeAst>? Children = null)
{
    public const string KindAll = AuthorizationContractConstants.ScopeAll;
    public const string KindNone = AuthorizationContractConstants.ScopeNone;
    public const string KindCreatedBySelf = AuthorizationContractConstants.ScopeCreatedBySelf;
    public const string KindOwnedBySelf = AuthorizationContractConstants.ScopeOwnedBySelf;
    public const string KindCurrentDepartment = AuthorizationContractConstants.ScopeCurrentDepartment;
    public const string KindSpecificDepartments = AuthorizationContractConstants.ScopeSpecificDepartments;
    public const string KindManagedDepartments = AuthorizationContractConstants.ScopeManagedDepartments;
    public const string KindUnion = "union";
    public const string KindIntersection = "intersection";

    public static RecordScopeAst All() => new(KindAll);
    public static RecordScopeAst None() => new(KindNone);
    public static RecordScopeAst CreatedBySelf() => new(KindCreatedBySelf);
    public static RecordScopeAst OwnedBySelf() => new(KindOwnedBySelf);
    public static RecordScopeAst CurrentDepartment() => new(KindCurrentDepartment);
    public static RecordScopeAst SpecificDepartments(IReadOnlyList<Guid> departmentIds) =>
        new(KindSpecificDepartments, DepartmentIds: departmentIds);
    public static RecordScopeAst ManagedDepartments() => new(KindManagedDepartments);
    public static RecordScopeAst Union(IReadOnlyList<RecordScopeAst> scopes) =>
        new(KindUnion, Children: scopes);
    public static RecordScopeAst Intersection(IReadOnlyList<RecordScopeAst> scopes) =>
        new(KindIntersection, Children: scopes);
}

public sealed record FieldPolicyRule(
    [property: JsonPropertyName("level")] FieldPermissionLevel Level,
    [property: JsonPropertyName("mask_strategy")] string? MaskStrategy = null,
    [property: JsonPropertyName("usages")]
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    IReadOnlyList<string>? Usages = null);

public sealed record EntityAccessPolicy(
    Guid Id,
    Guid ApplicationId,
    string EntityCode,
    string RoleCode,
    string Effect,
    RecordScopeAst RecordScope,
    IReadOnlyDictionary<string, FieldPolicyRule> FieldPolicies,
    bool AllowAggregate,
    int Priority = 100,
    bool IsActive = true);

public sealed record AuthorizationRequest(
    PrincipalContext Principal,
    Guid ApplicationId,
    string ApplicationCode,
    string EntityCode,
    string Action,
    bool RequireAggregate = false);

public sealed record AuthorizationDecision(
    AuthorizationDecisionType Decision,
    RecordScopeAst RecordScope,
    IReadOnlyDictionary<string, FieldPolicyRule> FieldPolicies,
    bool AllowAggregate,
    IReadOnlyList<string> ReasonCodes,
    IReadOnlyList<Guid> MatchedPolicyIds)
{
    public bool IsPermitted => Decision == AuthorizationDecisionType.Permit;

    public static AuthorizationDecision Deny(string reasonCode, IReadOnlyList<Guid>? matchedPolicyIds = null) =>
        new(
            AuthorizationDecisionType.Deny,
            RecordScopeAst.None(),
            new Dictionary<string, FieldPolicyRule>(StringComparer.Ordinal),
            AllowAggregate: false,
            [reasonCode],
            matchedPolicyIds ?? []);

    public static AuthorizationDecision Indeterminate(string reasonCode) =>
        new(
            AuthorizationDecisionType.Indeterminate,
            RecordScopeAst.None(),
            new Dictionary<string, FieldPolicyRule>(StringComparer.Ordinal),
            AllowAggregate: false,
            [reasonCode],
            []);
}
