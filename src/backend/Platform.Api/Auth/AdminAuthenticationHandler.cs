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
/// A-1/A-2/A-3 authentication: validates a configured admin API key supplied either via
/// <c>Authorization: Bearer &lt;key&gt;</c> or <c>X-Admin-Api-Key</c>, and additionally resolves
/// real multi-user principals from <c>auth.principal</c> by API key SHA-256 hash. The admin
/// key path never touches the <c>auth.*</c> schema so legacy databases keep working; database
/// lookup failures safely degrade to an authentication failure and never grant access.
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

        var configuredKey = ResolveConfiguredKey();
        if (!string.IsNullOrWhiteSpace(configuredKey) && FixedTimeEquals(credential, configuredKey))
        {
            var operatorId = ResolveOperatorId(configuredKey);
            var adminContext = new PrincipalContext(
                PrincipalId: operatorId,
                Username: "admin",
                DisplayName: "admin",
                DepartmentId: null,
                RoleCodes: ["admin"],
                ManagedDepartmentIds: [],
                IsActive: true);
            return BuildSuccess(operatorId, operatorId.ToString("D"), adminContext);
        }

        if (_principalDirectory is not null)
        {
            try
            {
                var apiKeyHash = ApiKeyHasher.ComputeSha256Hex(credential);
                var principal = await _principalDirectory
                    .FindByApiKeyHashAsync(apiKeyHash, Context.RequestAborted)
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
            catch (Exception exception)
            {
                // Legacy databases created before migration 004 have no auth.* schema; a lookup
                // failure must never break the admin-key path nor allow an invalid credential.
                Logger.LogWarning(exception, "Database principal lookup failed.");
            }
        }

        return string.IsNullOrWhiteSpace(configuredKey)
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
            DiagnosticCode.Unauthorized,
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

        var identity = new ClaimsIdentity(claims, Scheme.Name);
        var claimsPrincipal = new ClaimsPrincipal(identity);
        Context.Items[AdminAuthenticationDefaults.OperatorIdItemKey] = principalId;
        Context.Items[AdminAuthenticationDefaults.PrincipalContextItemKey] = principalContext;

        return AuthenticateResult.Success(new AuthenticationTicket(claimsPrincipal, Scheme.Name));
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

    private Guid ResolveOperatorId(string configuredKey)
    {
        var configured = _configuration["Admin:OperatorId"];
        if (string.IsNullOrWhiteSpace(configured))
        {
            configured = _configuration["ADMIN_OPERATOR_ID"];
        }

        return !string.IsNullOrWhiteSpace(configured) && Guid.TryParse(configured, out var operatorId)
            ? operatorId
            : DeriveOperatorId(configuredKey);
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
