using System.Text.Json;
using LowCodePlatform.Api.Auth;
using LowCodePlatform.Api.Middleware;
using LowCodePlatform.Api.Services;
using LowCodePlatform.Query.Application.Abstractions;
using LowCodePlatform.Query.Contracts;

namespace LowCodePlatform.Api.Endpoints;

public static class QueryEndpoints
{
    private const string BasePath = "/api/v1/runtime/applications/{applicationCode}/query";

    public static IEndpointRouteBuilder MapQueryEndpoints(this IEndpointRouteBuilder endpoints)
    {
        ArgumentNullException.ThrowIfNull(endpoints);

        var group = endpoints.MapGroup(BasePath).WithTags("Runtime - Query");

        group.MapPost("", QueryAsync)
            .WithName("ExecuteQuery")
            .Produces<QueryResultPage>(StatusCodes.Status200OK)
            .Produces<ApiErrorResponse>(StatusCodes.Status400BadRequest)
            .Produces<ApiErrorResponse>(StatusCodes.Status401Unauthorized)
            .Produces<ApiErrorResponse>(StatusCodes.Status403Forbidden)
            .Produces<ApiErrorResponse>(StatusCodes.Status404NotFound)
            .Produces<ApiErrorResponse>(StatusCodes.Status413PayloadTooLarge)
            .Produces<ApiErrorResponse>(StatusCodes.Status422UnprocessableEntity)
            .Produces<ApiErrorResponse>(StatusCodes.Status504GatewayTimeout)
            .RequireAuthorization();

        endpoints.MapPost(
                "/api/v1/runtime/applications/{applicationCode}/query-bindings",
                QueryBindingAsync)
            .WithName("ExecuteQueryBinding")
            .WithTags("Runtime - Query")
            .Produces<QueryResultPage>(StatusCodes.Status200OK)
            .Produces<ApiErrorResponse>(StatusCodes.Status400BadRequest)
            .Produces<ApiErrorResponse>(StatusCodes.Status401Unauthorized)
            .Produces<ApiErrorResponse>(StatusCodes.Status403Forbidden)
            .Produces<ApiErrorResponse>(StatusCodes.Status404NotFound)
            .Produces<ApiErrorResponse>(StatusCodes.Status413PayloadTooLarge)
            .Produces<ApiErrorResponse>(StatusCodes.Status422UnprocessableEntity)
            .Produces<ApiErrorResponse>(StatusCodes.Status504GatewayTimeout)
            .RequireAuthorization();

        group.MapPost("/aggregate", AggregateAsync)
            .WithName("ExecuteAggregateQuery")
            .Produces<AggregateQueryResult>(StatusCodes.Status200OK)
            .Produces<ApiErrorResponse>(StatusCodes.Status400BadRequest)
            .Produces<ApiErrorResponse>(StatusCodes.Status401Unauthorized)
            .Produces<ApiErrorResponse>(StatusCodes.Status403Forbidden)
            .Produces<ApiErrorResponse>(StatusCodes.Status404NotFound)
            .Produces<ApiErrorResponse>(StatusCodes.Status413PayloadTooLarge)
            .Produces<ApiErrorResponse>(StatusCodes.Status422UnprocessableEntity)
            .Produces<ApiErrorResponse>(StatusCodes.Status504GatewayTimeout)
            .RequireAuthorization();

        return endpoints;
    }

    private static async Task<IResult> QueryAsync(
        string applicationCode,
        HttpContext context,
        IQueryRuntime runtime,
        CancellationToken cancellationToken)
    {
        var rawRequest = await QueryApiSupport.ReadJsonBodyAsync(context, cancellationToken).ConfigureAwait(false);
        var principal = AdminIdentity.RequireBusinessPrincipalContext(context);
        var result = await runtime
            .QueryAsync(applicationCode, rawRequest, principal, cancellationToken)
            .ConfigureAwait(false);
        return Results.Ok(result);
    }

    private static async Task<IResult> QueryBindingAsync(
        string applicationCode,
        HttpContext context,
        QueryBindingRuntime runtime,
        CancellationToken cancellationToken)
    {
        var rawRequest = await QueryApiSupport.ReadJsonBodyAsync(context, cancellationToken).ConfigureAwait(false);
        var principal = AdminIdentity.RequireBusinessPrincipalContext(context);
        var result = await runtime
            .ExecuteAsync(applicationCode, rawRequest, principal, cancellationToken)
            .ConfigureAwait(false);
        return Results.Ok(result);
    }

    private static async Task<IResult> AggregateAsync(
        string applicationCode,
        HttpContext context,
        IQueryRuntime runtime,
        CancellationToken cancellationToken)
    {
        var rawRequest = await QueryApiSupport.ReadJsonBodyAsync(context, cancellationToken).ConfigureAwait(false);
        var principal = AdminIdentity.RequireBusinessPrincipalContext(context);
        var result = await runtime
            .AggregateAsync(applicationCode, rawRequest, principal, cancellationToken)
            .ConfigureAwait(false);
        return Results.Ok(result);
    }
}

internal static class QueryApiSupport
{
    public static async Task<JsonElement> ReadJsonBodyAsync(HttpContext context, CancellationToken cancellationToken)
    {
        var maxBytes = QueryContractConstants.MaxRequestBytes;
        if (context.Request.ContentLength > maxBytes)
        {
            throw QueryException.PayloadTooLarge(
                $"The query request body exceeds the maximum allowed size of {maxBytes} bytes.");
        }

        using var buffer = new MemoryStream();
        var chunk = new byte[16 * 1024];
        while (true)
        {
            var read = await context.Request.Body
                .ReadAsync(chunk.AsMemory(0, chunk.Length), cancellationToken)
                .ConfigureAwait(false);
            if (read == 0)
            {
                break;
            }

            if (buffer.Length + read > maxBytes)
            {
                throw QueryException.PayloadTooLarge(
                    $"The query request body exceeds the maximum allowed size of {maxBytes} bytes.");
            }

            buffer.Write(chunk, 0, read);
        }

        if (buffer.Length == 0)
        {
            throw QueryException.BadRequest(
                QueryErrorCodes.QuerySchemaInvalid,
                "The query request body is required.");
        }

        buffer.Position = 0;
        using var document = await JsonDocument.ParseAsync(buffer, cancellationToken: cancellationToken)
            .ConfigureAwait(false);
        return document.RootElement.Clone();
    }
}
