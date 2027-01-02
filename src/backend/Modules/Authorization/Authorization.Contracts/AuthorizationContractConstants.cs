namespace LowCodePlatform.Authorization.Contracts;

public static class AuthorizationContractConstants
{
    public const string ContractRevision = "authorization-contract/1.1.0";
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

    public const string ResourceTypeApplication = "application";
    public const string ResourceTypePage = "page";
    public const string ResourceTypeBusinessModule = "business_module";

    public const string ActionDiscover = "discover";
    public const string ActionAccess = "access";
    public const string ActionAdmin = "admin";
    public const string ActionRead = "read";
    public const string ActionInteract = "interact";
    public const string ActionDesign = "design";
    public const string ActionPublish = "publish";
    public const string ActionCreate = "create";
    public const string ActionEditDraft = "edit_draft";
    public const string ActionValidate = "validate";
    public const string ActionActivate = "activate";
    public const string ActionReadDraft = "read_draft";
    public const string ActionReadHistory = "read_history";
    public const string ActionReadPublication = "read_publication";

    public const string SubjectTypeRole = "role";

    public const string DepartmentScopeGlobal = "global";
    public const string DepartmentScopeExactDepartment = "exact_department";

    public const string PolicyStatusActive = "active";
    public const string PolicyStatusRevoked = "revoked";

    public const string ReasonPermitPolicyMatched = "PERMIT_POLICY_MATCHED";
    public const string ReasonDenyPolicyMatched = "DENY_POLICY_MATCHED";
    public const string ReasonNoMatchingPolicy = "NO_MATCHING_POLICY";
    public const string ReasonInvalidResource = "INVALID_RESOURCE";
    public const string ReasonInvalidAction = "INVALID_ACTION";
    public const string ReasonResourceMismatch = "RESOURCE_MISMATCH";
    public const string ReasonInvalidPrincipalContext = "INVALID_PRINCIPAL_CONTEXT";
    public const string ReasonInvalidDepartmentContext = "INVALID_DEPARTMENT_CONTEXT";
    public const string ReasonPolicyStoreUnavailable = "POLICY_STORE_UNAVAILABLE";
    public const string ReasonPolicyEvaluationFailed = "POLICY_EVALUATION_FAILED";
    public const string ReasonPolicyRevisionUnavailable = "POLICY_REVISION_UNAVAILABLE";

    /// <summary>
    /// Standard audit event names defined by A3-RESOURCE-AUTH-SPEC-001 §15.1.
    /// </summary>
    public const string AuditEventResourcePolicyCreated = "ResourcePolicyCreated";
    public const string AuditEventResourcePolicyUpdated = "ResourcePolicyUpdated";
    public const string AuditEventResourcePolicyRevoked = "ResourcePolicyRevoked";
    public const string AuditEventResourceAuthorizationDenied = "ResourceAuthorizationDenied";
    public const string AuditEventResourceAuthorizationIndeterminate = "ResourceAuthorizationIndeterminate";
    public const string AuditEventApplicationAccessGranted = "ApplicationAccessGranted";
    public const string AuditEventApplicationAccessDenied = "ApplicationAccessDenied";
    public const string AuditEventPageAccessGranted = "PageAccessGranted";
    public const string AuditEventPageAccessDenied = "PageAccessDenied";
    public const string AuditEventSensitiveAuthorizationFailure = "SensitiveAuthorizationFailure";

    /// <summary>
    /// Complete set of resource types supported by Phase 1 unified resource authorization.
    /// </summary>
    public static readonly IReadOnlySet<string> AllResourceTypes =
        new HashSet<string>(StringComparer.Ordinal)
        {
            ResourceTypeApplication,
            ResourceTypePage,
            ResourceTypeBusinessModule
        };

    /// <summary>
    /// Registered safe reason codes emitted by unified resource authorization decisions (§16.1).
    /// </summary>
    public static readonly IReadOnlySet<string> AllReasonCodes =
        new HashSet<string>(StringComparer.Ordinal)
        {
            ReasonPermitPolicyMatched,
            ReasonDenyPolicyMatched,
            ReasonNoMatchingPolicy,
            ReasonInvalidResource,
            ReasonInvalidAction,
            ReasonResourceMismatch,
            ReasonInvalidPrincipalContext,
            ReasonInvalidDepartmentContext,
            ReasonPolicyStoreUnavailable,
            ReasonPolicyEvaluationFailed,
            ReasonPolicyRevisionUnavailable
        };
}
