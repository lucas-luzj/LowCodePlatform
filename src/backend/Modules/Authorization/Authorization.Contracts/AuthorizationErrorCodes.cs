namespace LowCodePlatform.Authorization.Contracts;

public static class AuthorizationErrorCodes
{
    public const string Unauthorized = "AUTH_UNAUTHORIZED";
    public const string Forbidden = "AUTH_FORBIDDEN";
    public const string Indeterminate = "AUTH_INDETERMINATE";
    public const string PolicyInvalid = "AUTH_POLICY_INVALID";
    public const string FieldForbidden = "AUTH_FIELD_FORBIDDEN";
    public const string AggregateForbidden = "AUTH_AGGREGATE_FORBIDDEN";
}
