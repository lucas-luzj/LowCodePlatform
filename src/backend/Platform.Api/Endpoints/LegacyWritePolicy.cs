using LowCodePlatform.Api.Middleware;

namespace LowCodePlatform.Api.Endpoints;

/// <summary>Permanent default-deny policy for legacy direct runtime CRUD endpoints.</summary>
public static class LegacyWritePolicy
{
    public const string DisabledErrorCode = "LEGACY_WRITE_DISABLED";
    public const string DisabledMessage =
        "Direct runtime record writes are disabled; use POST /api/v1/runtime/applications/{applicationCode}/operations/{operationId}/execute.";

    public static bool IsEnabled() => false;

    public static IResult Disabled(HttpContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var correlationId = CorrelationId.GetOrCreate(context);
        var error = new ApiErrorResponse(DisabledErrorCode, DisabledMessage, correlationId);
        return Results.Json(error, statusCode: StatusCodes.Status403Forbidden);
    }
}
