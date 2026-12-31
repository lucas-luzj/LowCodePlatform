using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using LowCodePlatform.Api.Middleware;
using LowCodePlatform.Authorization.Application.Abstractions;
using LowCodePlatform.Authorization.Contracts;
using LowCodePlatform.Authorization.Infrastructure.Security;
using LowCodePlatform.Definition.Contracts;
using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.Options;

namespace LowCodePlatform.Api.Auth;

public sealed class AdminAuthenticationOptions : AuthenticationSchemeOptions
{
}

/// <summary>
/// A-1/A-2/A-3 authentication: validates the configured operational Admin API key (primary key
/// plus optional rotation keys in <c>Admin:PreviousApiKeys</c>) supplied via
/// <c>Authorization: Bearer &lt;key&gt;</c> or <c>X-Admin-Api-Key</c>, and resolves real
/// multi-user principals from <c>auth.principal</c> by API key SHA-256 hash.
/// <para>
/// The Admin key is a bootstrap/operations credential only: it is mapped to a fixed
/// <c>ops_admin</c> principal flagged <see cref="PrincipalContext.IsBootstrapCredential"/> and is
/// rejected on business runtime endpoints. It never touches the <c>auth.*</c> schema so legacy
/// databases keep working. Database lookup failures safely degrade to an authentication failure
/// and never grant access.
/// </para>
/// <para>
/// A client may request an active department via the <c>X-Active-Department-Id</c> header. The
/// value is only accepted after the server verifies it is an active membership of the resolved
/// principal; otherwise the request is rejected with 403 <c>AUTH_DEPARTMENT_FORBIDDEN</c>.
/// </para>
/// </summary>
public sealed class AdminAuthenticationHandler : AuthenticationHandler<AdminAuthenticationOptions>
{
    private readonly IConfiguration _configuration;
    private readonly IPrincipalDirectory? _principalDirectory;

    public AdminAuthenticationHandler(
        IOptionsMonitor<AdminAuthenticationOptions> options,
        ILoggerFactory logger,
        UrlEncoder encoder,
        IConfiguration configuration,
        IPrincipalDirectory? principalDirectory = null)
        : base(options, logger, encoder)
    {
        _configuration = configuration;
        _principalDirectory = principalDirectory;
    }

    protected override async Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        var credential = ExtractCredential(Request);
        if (string.IsNullOrWhiteSpace(credential))
        {
            return AuthenticateResult.NoResult();
        }

        var requestedDepartmentId = ResolveRequestedDepartment();

        var primaryKey = ResolveConfiguredKey();
        if (MatchesAnyConfiguredKey(credential, primaryKey))
        {
            if (requestedDepartmentId is not null)
            {
                throw AuthorizationException.Forbidden(
                    AuthorizationErrorCodes.DepartmentForbidden,
                    "The bootstrap Admin API key has no department memberships and cannot select an active department.");
            }

            var operatorId = ResolveOperatorId(primaryKey);
            var adminContext = new PrincipalContext(
                PrincipalId: operatorId,
                Username: "admin",
                DisplayName: "admin",
                ActiveDepartmentId: null,
                RoleCodes: [AuthorizationContractConstants.OpsAdminRole],
                ManagedDepartmentIds: [],
                IsActive: true,
                DepartmentMemberships: [],
                IsBootstrapCredential: true);
            return BuildSuccess(operatorId, operatorId.ToString("D"), adminContext);
        }

        if (_principalDirectory is not null)
        {
            try
            {
                var apiKeyHash = ApiKeyHasher.ComputeSha256Hex(credential);
                var principal = await _principalDirectory
                    .FindByApiKeyHashAsync(apiKeyHash, requestedDepartmentId, Context.RequestAborted)
                    .ConfigureAwait(false);
                if (principal is not null)
                {
                    return BuildSuccess(principal.PrincipalId, principal.Username, principal);
                }
            }
            catch (OperationCanceledException) when (Context.RequestAborted.IsCancellationRequested)
            {
                throw;
            }
            catch (AuthorizationException)
            {
                // Invalid active department selection must surface as 403, not 401.
                throw;
            }
            catch (Exception exception)
            {
                // Legacy databases created before migration 004 have no auth.* schema; a lookup
                // failure must never break the admin-key path nor allow an invalid credential.
                Logger.LogWarning(exception, "Database principal lookup failed.");
            }
        }

        return string.IsNullOrWhiteSpace(primaryKey)
            ? AuthenticateResult.Fail("Admin API key is not configured.")
            : AuthenticateResult.Fail("Invalid admin API key.");
    }

    protected override async Task HandleChallengeAsync(AuthenticationProperties properties)
    {
        Response.StatusCode = StatusCodes.Status401Unauthorized;
        Response.Headers["WWW-Authenticate"] = "Bearer";
        Response.ContentType = "application/json; charset=utf-8";

        var correlationId = CorrelationId.GetOrCreate(Context);
        await Response.WriteAsJsonAsync(new ApiErrorResponse(
            AuthorizationErrorCodes.Unauthorized,
            "Authentication is required. Provide a valid API key via 'Authorization: Bearer <key>' or the 'X-Admin-Api-Key' header.",
            correlationId));
    }

    public static Guid DeriveOperatorId(string credential)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(credential);

        var hash = SHA256.HashData(Encoding.UTF8.GetBytes("lowcode-platform-admin-operator:" + credential));
        Span<byte> bytes = stackalloc byte[16];
        hash.AsSpan(0, 16).CopyTo(bytes);
        return new Guid(bytes);
    }

    private AuthenticateResult BuildSuccess(Guid principalId, string username, PrincipalContext principalContext)
    {
        var claims = new List<Claim>
        {
            new(ClaimTypes.NameIdentifier, principalId.ToString("D")),
            new("sub", principalId.ToString("D")),
            new(ClaimTypes.Name, username)
        };

        foreach (var roleCode in principalContext.RoleCodes ?? [])
        {
            if (!string.IsNullOrWhiteSpace(roleCode))
            {
                claims.Add(new Claim(ClaimTypes.Role, roleCode));
            }
        }

        if (principalContext.ActiveDepartmentId is { } activeDepartmentId)
        {
            claims.Add(new Claim("active_department_id", activeDepartmentId.ToString("D")));
        }

        if (principalContext.IsBootstrapCredential)
        {
            claims.Add(new Claim("credential_kind", "bootstrap"));
        }

        var identity = new ClaimsIdentity(claims, Scheme.Name);
        var claimsPrincipal = new ClaimsPrincipal(identity);
        Context.Items[AdminAuthenticationDefaults.OperatorIdItemKey] = principalId;
        Context.Items[AdminAuthenticationDefaults.PrincipalContextItemKey] = principalContext;

        return AuthenticateResult.Success(new AuthenticationTicket(claimsPrincipal, Scheme.Name));
    }

    private Guid? ResolveRequestedDepartment()
    {
        var raw = Request.Headers[AdminAuthenticationDefaults.ActiveDepartmentHeader].ToString();
        if (string.IsNullOrWhiteSpace(raw))
        {
            return null;
        }

        if (!Guid.TryParse(raw.Trim(), out var departmentId) || departmentId == Guid.Empty)
        {
            throw AuthorizationException.Forbidden(
                AuthorizationErrorCodes.DepartmentForbidden,
                $"The {AdminAuthenticationDefaults.ActiveDepartmentHeader} header must be a valid non-empty UUID.");
        }

        return departmentId;
    }

    private string? ResolveConfiguredKey()
    {
        var key = _configuration["Admin:ApiKey"];
        if (string.IsNullOrWhiteSpace(key))
        {
            key = _configuration["ADMIN_API_KEY"];
        }

        return key;
    }

    private bool MatchesAnyConfiguredKey(string credential, string? primaryKey)
    {
        if (!string.IsNullOrWhiteSpace(primaryKey) && FixedTimeEquals(credential, primaryKey))
        {
            return true;
        }

        foreach (var previousKey in ResolvePreviousKeys())
        {
            if (FixedTimeEquals(credential, previousKey))
            {
                return true;
            }
        }

        return false;
    }

    private IReadOnlyList<string> ResolvePreviousKeys()
    {
        var raw = _configuration["Admin:PreviousApiKeys"];
        if (string.IsNullOrWhiteSpace(raw))
        {
            raw = _configuration["ADMIN_PREVIOUS_API_KEYS"];
        }

        if (string.IsNullOrWhiteSpace(raw))
        {
            return [];
        }

        return raw
            .Split([',', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(static key => key.Length > 0)
            .ToArray();
    }

    private Guid ResolveOperatorId(string? configuredKey)
    {
        var configured = _configuration["Admin:OperatorId"];
        if (string.IsNullOrWhiteSpace(configured))
        {
            configured = _configuration["ADMIN_OPERATOR_ID"];
        }

        if (!string.IsNullOrWhiteSpace(configured) && Guid.TryParse(configured, out var operatorId))
        {
            return operatorId;
        }

        return DeriveOperatorId(configuredKey!);
    }

    private static string? ExtractCredential(HttpRequest request)
    {
        var headerKey = request.Headers[AdminAuthenticationDefaults.ApiKeyHeader].ToString();
        if (!string.IsNullOrWhiteSpace(headerKey))
        {
            return headerKey.Trim();
        }

        var authorization = request.Headers.Authorization.ToString();
        if (!string.IsNullOrWhiteSpace(authorization)
            && authorization.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
        {
            var token = authorization["Bearer ".Length..].Trim();
            if (token.Length > 0)
            {
                return token;
            }
        }

        return null;
    }

    private static bool FixedTimeEquals(string left, string right)
    {
        var leftBytes = Encoding.UTF8.GetBytes(left);
        var rightBytes = Encoding.UTF8.GetBytes(right);
        return CryptographicOperations.FixedTimeEquals(leftBytes, rightBytes);
    }
}
