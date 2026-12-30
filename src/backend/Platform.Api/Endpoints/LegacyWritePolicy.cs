using LowCodePlatform.Api.Middleware;

namespace LowCodePlatform.Api.Endpoints;

/// <summary>
/// Controls the legacy direct runtime CRUD write endpoints. By default all direct business
/// writes are disabled (403 <see cref="DisabledErrorCode"/>) so every business write must go
/// through the unified Operation Runtime; the switch exists only as an explicit migration window.
/// </summary>
public static class LegacyWritePolicy
{
    public const string ConfigurationKey = "Runtime:LegacyRecordWrites:Enabled";
    public const string DisabledErrorCode = "LEGACY_WRITE_DISABLED";
    public const string DisabledMessage =
        "Direct runtime record writes are disabled; use POST /api/v1/runtime/operations/{operationId}/execute.";

    public static bool IsEnabled(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        return string.Equals(configuration[ConfigurationKey], "true", StringComparison.OrdinalIgnoreCase);
    }

    public static IResult Disabled(HttpContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var correlationId = CorrelationId.GetOrCreate(context);
        var error = new ApiErrorResponse(DisabledErrorCode, DisabledMessage, correlationId);
        return Results.Json(error, statusCode: StatusCodes.Status403Forbidden);
    }
}
