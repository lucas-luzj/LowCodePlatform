namespace LowCodePlatform.Authorization.Contracts;

public static class AuthorizationContractConstants
{
    public const string ContractRevision = "authorization-contract/1.0.0";
    public const string SchemaName = "auth";

    public const string EffectPermit = "permit";
    public const string EffectDeny = "deny";

    public const string FieldLevelHidden = "hidden";
    public const string FieldLevelRead = "read";
    public const string FieldLevelMasked = "masked";
    public const string FieldLevelEdit = "edit";
    public const string FieldLevelWriteOnly = "write_only";

    public const string ScopeAll = "all";
    public const string ScopeNone = "none";
    public const string ScopeCreatedBySelf = "created_by_self";
    public const string ScopeOwnedBySelf = "owned_by_self";
    public const string ScopeCurrentDepartment = "current_department";
    public const string ScopeSpecificDepartments = "specific_departments";
    public const string ScopeManagedDepartments = "managed_departments";

    public const string DefaultMaskStrategy = "default";

    public const string FieldUsageRead = "read";
    public const string FieldUsageWrite = "write";
    public const string FieldUsageFilter = "filter";
    public const string FieldUsageSort = "sort";
    public const string FieldUsageAggregate = "aggregate";
    public const string FieldUsageExport = "export";
    public const string FieldUsageCompute = "compute";

    /// <summary>
    /// Complete set of field usage identifiers accepted in <c>FieldPolicyRule.usages</c>.
    /// </summary>
    public static readonly IReadOnlySet<string> AllFieldUsages =
        new HashSet<string>(StringComparer.Ordinal)
        {
            FieldUsageRead,
            FieldUsageWrite,
            FieldUsageFilter,
            FieldUsageSort,
            FieldUsageAggregate,
            FieldUsageExport,
            FieldUsageCompute
        };

    /// <summary>
    /// Role code assigned to the shared operational Admin API key (bootstrap/ops only). It is
    /// intentionally distinct from ordinary business roles such as <c>admin</c>.
    /// </summary>
    public const string OpsAdminRole = "ops_admin";

    /// <summary>
    /// Platform administrator role allowed to access management endpoints.
    /// </summary>
    public const string PlatformAdminRole = "platform_admin";
}
