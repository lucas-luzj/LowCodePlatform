using System.Security.Claims;
using LowCodePlatform.Api.Middleware;
using LowCodePlatform.Authorization.Contracts;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Authorization.Policy;

namespace LowCodePlatform.Api.Auth;

/// <summary>
/// Platform management authorization policy. Management endpoints require an authenticated
/// principal that is one of:
/// <list type="bullet">
/// <item>the bootstrap/operations Admin API credential (<c>credential_kind=bootstrap</c> or
/// <see cref="PrincipalContext.IsBootstrapCredential"/>),</item>
/// <item>a server-resolved principal holding the <c>ops_admin</c> role, or</item>
/// <item>a server-resolved principal holding the <c>platform_admin</c> role.</item>
/// </list>
/// Ordinary business principals (e.g. <c>sales_user</c>) and unauthenticated requests never
/// satisfy this policy. Roles come from the server-resolved <see cref="PrincipalContext"/> and
/// are never read from client-supplied headers.
/// </summary>
public static class PlatformAdminPolicy
{
    public const string Name = "PlatformAdmin";
    public const string BootstrapCredentialClaimType = "credential_kind";
    public const string BootstrapCredentialClaimValue = "bootstrap";

    public static AuthorizationPolicy Create() =>
        new AuthorizationPolicyBuilder()
            .RequireAuthenticatedUser()
            .RequireAssertion(context => IsPlatformAdmin(context.User))
            .Build();

    public static bool IsPlatformAdmin(HttpContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        if (context.Items.TryGetValue(AdminAuthenticationDefaults.PrincipalContextItemKey, out var value)
            && value is PrincipalContext principal)
        {
            if (principal.IsBootstrapCredential)
            {
                return true;
            }

            if (principal.RoleCodes is not null && principal.RoleCodes.Any(IsAdminRole))
            {
                return true;
            }
        }

        return IsPlatformAdmin(context.User);
    }

    public static bool IsPlatformAdmin(ClaimsPrincipal? user)
    {
        if (user?.Identity?.IsAuthenticated != true)
        {
            return false;
        }

        if (user.HasClaim(BootstrapCredentialClaimType, BootstrapCredentialClaimValue))
        {
            return true;
        }

        foreach (var claim in user.FindAll(ClaimTypes.Role))
        {
            if (IsAdminRole(claim.Value))
            {
                return true;
            }
        }

        foreach (var claim in user.FindAll("role"))
        {
            if (IsAdminRole(claim.Value))
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsAdminRole(string? role) =>
        string.Equals(role, AuthorizationContractConstants.OpsAdminRole, StringComparison.OrdinalIgnoreCase)
        || string.Equals(role, AuthorizationContractConstants.PlatformAdminRole, StringComparison.OrdinalIgnoreCase);
}

/// <summary>
/// Writes the unified error envelope for authorization failures. Unauthenticated requests still
/// go through the default challenge (401 <c>AUTH_UNAUTHORIZED</c>); authenticated principals that do
/// not satisfy the required policy receive 403 <c>AUTH_ADMIN_PERMISSION_REQUIRED</c>.
/// </summary>
public sealed class PlatformAdminAuthorizationResultHandler : IAuthorizationMiddlewareResultHandler
{
    private readonly AuthorizationMiddlewareResultHandler _default = new();

    public async Task HandleAsync(
        RequestDelegate next,
        HttpContext context,
        AuthorizationPolicy policy,
        PolicyAuthorizationResult authorizeResult)
    {
        if (authorizeResult.Forbidden)
        {
            if (!context.Response.HasStarted)
            {
                context.Response.StatusCode = StatusCodes.Status403Forbidden;
                context.Response.ContentType = "application/json; charset=utf-8";
                var correlationId = CorrelationId.GetOrCreate(context);
                await context.Response.WriteAsJsonAsync(new ApiErrorResponse(
                    AuthorizationErrorCodes.AdminPermissionRequired,
                    "Platform administrator permission is required to access this endpoint.",
                    correlationId));
            }

            return;
        }

        await _default.HandleAsync(next, context, policy, authorizeResult);
    }
}
