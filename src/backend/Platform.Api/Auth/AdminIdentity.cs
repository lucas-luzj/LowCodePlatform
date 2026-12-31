using System.Security.Claims;
using LowCodePlatform.Authorization.Contracts;
using LowCodePlatform.Definition.Contracts;
using LowCodePlatform.Workflow.Contracts;

namespace LowCodePlatform.Api.Auth;

public static class AdminAuthenticationDefaults
{
    public const string Scheme = "AdminApiKey";
    public const string ApiKeyHeader = "X-Admin-Api-Key";
    public const string ActiveDepartmentHeader = "X-Active-Department-Id";
    public const string OperatorIdItemKey = "lowcode.admin.operator_id";
    public const string PrincipalContextItemKey = "lowcode.principal_context";
}

public static class AdminIdentity
{
    /// <summary>
    /// Returns the server-resolved operator id for management endpoints. Defense in depth: even
    /// if an endpoint forgets to attach <see cref="PlatformAdminPolicy.Name"/>, non-admin
    /// principals are rejected with 403 <see cref="AuthorizationErrorCodes.AdminPermissionRequired"/>.
    /// </summary>
    public static Guid RequireAdminOperatorId(HttpContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        if (!PlatformAdminPolicy.IsPlatformAdmin(context))
        {
            throw AuthorizationException.Forbidden(
                AuthorizationErrorCodes.AdminPermissionRequired,
                "Platform administrator permission is required to access this endpoint.");
        }

        if (context.Items.TryGetValue(AdminAuthenticationDefaults.OperatorIdItemKey, out var value)
            && value is Guid operatorId)
        {
            return operatorId;
        }

        var claim = context.User.FindFirstValue(ClaimTypes.NameIdentifier)
            ?? context.User.FindFirstValue("sub");
        if (!string.IsNullOrWhiteSpace(claim) && Guid.TryParse(claim, out var parsed))
        {
            return parsed;
        }

        throw AuthorizationException.Unauthorized("The authenticated operator identity is missing.");
    }

    /// <summary>
    /// Backwards-compatible alias for <see cref="RequireAdminOperatorId"/>; all callers are
    /// management endpoints and therefore require platform administrator permission.
    /// </summary>
    public static Guid RequireOperatorId(HttpContext context) => RequireAdminOperatorId(context);

    /// <summary>
    /// Returns the server-resolved <see cref="PrincipalContext"/> built by the authentication
    /// handler. Client-supplied identity headers are never consulted.
    /// </summary>
    public static PrincipalContext RequirePrincipalContext(HttpContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        if (context.Items.TryGetValue(AdminAuthenticationDefaults.PrincipalContextItemKey, out var value)
            && value is PrincipalContext principal)
        {
            return principal;
        }

        throw AuthorizationException.Unauthorized("The authenticated principal context is missing.");
    }

    /// <summary>
    /// Returns the server-resolved business principal for runtime endpoints. The shared bootstrap
    /// Admin API key is an operations credential and is explicitly rejected here; business calls
    /// must authenticate with an independent principal API key.
    /// </summary>
    public static PrincipalContext RequireBusinessPrincipalContext(HttpContext context)
    {
        var principal = RequirePrincipalContext(context);
        if (principal.IsBootstrapCredential)
        {
            throw AuthorizationException.Forbidden(
                AuthorizationErrorCodes.BootstrapCredentialForbidden,
                "The shared Admin API key is restricted to bootstrap/operations endpoints and cannot be used as a business principal. Use a principal API key.");
        }

        if (!principal.IsActive)
        {
            throw AuthorizationException.Unauthorized(
                "The authenticated business principal is inactive.");
        }

        return principal;
    }

    /// <summary>
    /// Returns the server-resolved principal for platform service endpoints (integration event
    /// gateway and operations timer trigger). Only the shared bootstrap Admin API key carries
    /// <see cref="PrincipalContext.IsBootstrapCredential"/>; business principal credentials are
    /// rejected with 403 <c>WORKFLOW_FORBIDDEN</c>.
    /// </summary>
    public static PrincipalContext RequireBootstrapServiceContext(HttpContext context)
    {
        var principal = RequirePrincipalContext(context);
        if (!principal.IsBootstrapCredential)
        {
            throw new WorkflowException(
                WorkflowErrorCodes.Forbidden,
                "This endpoint requires the platform bootstrap service credential (Admin API key).",
                403);
        }

        return principal;
    }
}
