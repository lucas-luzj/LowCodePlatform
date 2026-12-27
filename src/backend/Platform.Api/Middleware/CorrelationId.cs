namespace LowCodePlatform.Api.Middleware;

public static class CorrelationId
{
    public const string HeaderName = "X-Correlation-Id";
    private const string ItemKey = "lowcode.correlation_id";
    private const int MaxLength = 128;

    public static string GetOrCreate(HttpContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        if (context.Items.TryGetValue(ItemKey, out var existing) && existing is string existingId)
        {
            return existingId;
        }

        var incoming = context.Request.Headers[HeaderName].ToString().Trim();
        var correlationId = incoming.Length is > 0 and <= MaxLength
            ? incoming
            : Guid.NewGuid().ToString("N");

        context.Items[ItemKey] = correlationId;
        context.Response.Headers[HeaderName] = correlationId;
        return correlationId;
    }
}
