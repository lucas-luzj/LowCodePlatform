using System.Globalization;
using LowCodePlatform.Api.Auth;
using LowCodePlatform.Authorization.Application.Abstractions;
using LowCodePlatform.Authorization.Contracts;

namespace LowCodePlatform.Api.Middleware;

/// <summary>
/// Records one append-only audit event per authenticated request containing the server-validated
/// principal id and active department id. Raw credentials are never written to the audit trail.
/// Audit failures are logged and never break the request.
/// </summary>
public sealed class AuditMiddleware
{
    private readonly RequestDelegate _next;
    private readonly ILogger<AuditMiddleware> _logger;

    public AuditMiddleware(RequestDelegate next, ILogger<AuditMiddleware> logger)
    {
        _next = next;
        _logger = logger;
    }

    public async Task InvokeAsync(HttpContext context, IAuditTrail auditTrail)
    {
        var failed = false;
        try
        {
            await _next(context);
        }
        catch
        {
            failed = true;
            throw;
        }
        finally
        {
            if (context.Items.TryGetValue(AdminAuthenticationDefaults.PrincipalContextItemKey, out var value)
                && value is PrincipalContext principal)
            {
                try
                {
                    var result = failed
                        ? "exception"
                        : context.Response.StatusCode.ToString(CultureInfo.InvariantCulture);
                    await auditTrail.RecordAsync(
                        new AuditEventRecord(
                            PrincipalId: principal.PrincipalId,
                            ActiveDepartmentId: principal.ActiveDepartmentId,
                            Action: "http.request",
                            ResourceType: "endpoint",
                            ResourceId: context.Request.Method + " " + context.Request.Path.Value,
                            Result: result,
                            CorrelationId: CorrelationId.GetOrCreate(context),
                            Details: new Dictionary<string, string>(StringComparer.Ordinal)
                            {
                                ["bootstrap"] = principal.IsBootstrapCredential ? "true" : "false"
                            }),
                        CancellationToken.None);
                }
                catch (Exception exception)
                {
                    _logger.LogWarning(exception, "Failed to record audit event.");
                }
            }
        }
    }
}
