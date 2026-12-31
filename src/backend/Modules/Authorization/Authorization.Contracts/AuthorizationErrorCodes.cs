namespace LowCodePlatform.Authorization.Contracts;

public static class AuthorizationErrorCodes
{
    public const string Unauthorized = "AUTH_UNAUTHORIZED";
    public const string Forbidden = "AUTH_FORBIDDEN";
    public const string Indeterminate = "AUTH_INDETERMINATE";
    public const string PolicyInvalid = "AUTH_POLICY_INVALID";
    public const string FieldForbidden = "AUTH_FIELD_FORBIDDEN";
    public const string AggregateForbidden = "AUTH_AGGREGATE_FORBIDDEN";
    public const string DepartmentForbidden = "AUTH_DEPARTMENT_FORBIDDEN";
    public const string BootstrapCredentialForbidden = "AUTH_BOOTSTRAP_CREDENTIAL_FORBIDDEN";
    public const string AdminPermissionRequired = "AUTH_ADMIN_PERMISSION_REQUIRED";
    public const string ApplicationAccessDenied = "APPLICATION_ACCESS_DENIED";
    public const string PageAccessDenied = "PAGE_ACCESS_DENIED";
    public const string ServiceUnavailable = "AUTH_SERVICE_UNAVAILABLE";
    public const string ResourceMismatch = "AUTH_RESOURCE_MISMATCH";
    public const string PolicyConflict = "AUTH_POLICY_CONFLICT";
    public const string PolicyNotFound = "AUTH_POLICY_NOT_FOUND";
}
