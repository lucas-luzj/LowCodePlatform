using System.Text.Json;
using System.Text.Json.Serialization;
using LowCodePlatform.Api.Auth;
using LowCodePlatform.Api.Middleware;
using LowCodePlatform.Operation.Application.Abstractions;
using LowCodePlatform.Operation.Contracts;

namespace LowCodePlatform.Api.Endpoints;

public sealed record RegisterBepRequest(
    [property: JsonPropertyName("application_code")] string? ApplicationCode,
    [property: JsonPropertyName("definition")] JsonElement? Definition);

public sealed record ExecuteBepRequest(
    [property: JsonPropertyName("bep_version")] int? BepVersion,
    [property: JsonPropertyName("input")] JsonElement? Input,
    [property: JsonPropertyName("context")] JsonElement? Context,
    [property: JsonPropertyName("business_key")] string? BusinessKey,
    [property: JsonPropertyName("max_duration_seconds")] int? MaxDurationSeconds,
    [property: JsonPropertyName("max_nodes")] int? MaxNodes);

public sealed record BepDefinitionResponse(
    [property: JsonPropertyName("bep_id")] string BepId,
    [property: JsonPropertyName("application_code")] string ApplicationCode,
    [property: JsonPropertyName("version")] int Version,
    [property: JsonPropertyName("status")] string Status,
    [property: JsonPropertyName("schema_version")] string SchemaVersion,
    [property: JsonPropertyName("content_hash")] string ContentHash,
    [property: JsonPropertyName("definition")] BepDefinitionDocument? Definition,
    [property: JsonPropertyName("created_at")] DateTimeOffset CreatedAt,
    [property: JsonPropertyName("published_at")] DateTimeOffset? PublishedAt)
{
    public static BepDefinitionResponse From(BepDefinitionRecord record, string applicationCode) => new(
        record.BepId,
        applicationCode,
        record.Version,
        record.Status,
        record.SchemaVersion,
        record.ContentHash,
        record.Document,
        record.CreatedAt,
        record.PublishedAt);
}

public static class BepEndpoints
{
    private const string ManagementBasePath = "/api/v1/management/beps";
    private const string RuntimeBasePath = "/api/v1/runtime/applications/{applicationCode}/beps";
    private const string InstanceBasePath = "/api/v1/runtime/bep-instances";

    public static IEndpointRouteBuilder MapBepEndpoints(this IEndpointRouteBuilder endpoints)
    {
        ArgumentNullException.ThrowIfNull(endpoints);

        var management = endpoints.MapGroup(ManagementBasePath).WithTags("Management - BEPs")
            .RequireAuthorization(PlatformAdminPolicy.Name);

        management.MapPost("", RegisterBepAsync)
            .WithName("RegisterBep")
            .Produces<BepDefinitionResponse>(StatusCodes.Status201Created)
            .Produces<ApiErrorResponse>(StatusCodes.Status400BadRequest)
            .Produces<ApiErrorResponse>(StatusCodes.Status401Unauthorized)
            .Produces<ApiErrorResponse>(StatusCodes.Status404NotFound)
            .Produces<ApiErrorResponse>(StatusCodes.Status409Conflict)
            .Produces<ApiErrorResponse>(StatusCodes.Status422UnprocessableEntity)
            .RequireAuthorization();

        management.MapPost("/{applicationCode}/{bepId}/publish", PublishBepAsync)
            .WithName("PublishBep")
            .Produces<BepDefinitionResponse>(StatusCodes.Status200OK)
            .Produces<ApiErrorResponse>(StatusCodes.Status401Unauthorized)
            .Produces<ApiErrorResponse>(StatusCodes.Status404NotFound)
            .Produces<ApiErrorResponse>(StatusCodes.Status409Conflict)
            .Produces<ApiErrorResponse>(StatusCodes.Status422UnprocessableEntity)
            .RequireAuthorization();

        management.MapGet("/{applicationCode}/{bepId}", GetBepAsync)
            .WithName("GetPublishedBep")
            .Produces<BepDefinitionResponse>(StatusCodes.Status200OK)
            .Produces<ApiErrorResponse>(StatusCodes.Status404NotFound)
            .RequireAuthorization();

        var runtime = endpoints.MapGroup(RuntimeBasePath).WithTags("Runtime - BEPs");

        runtime.MapPost("/{bepId}/execute", ExecuteBepAsync)
            .WithName("ExecuteBep")
            .Produces<BepInstanceResult>(StatusCodes.Status200OK)
            .Produces<ApiErrorResponse>(StatusCodes.Status400BadRequest)
            .Produces<ApiErrorResponse>(StatusCodes.Status401Unauthorized)
            .Produces<ApiErrorResponse>(StatusCodes.Status403Forbidden)
            .Produces<ApiErrorResponse>(StatusCodes.Status404NotFound)
            .Produces<ApiErrorResponse>(StatusCodes.Status422UnprocessableEntity)
            .Produces<ApiErrorResponse>(StatusCodes.Status500InternalServerError)
            .RequireAuthorization();

        var instances = endpoints.MapGroup(InstanceBasePath).WithTags("Runtime - BEP Instances");

        instances.MapPost("/{instanceId:guid}/resume", ResumeBepAsync)
            .WithName("ResumeBepInstance")
            .Produces<BepInstanceResult>(StatusCodes.Status200OK)
            .Produces<ApiErrorResponse>(StatusCodes.Status401Unauthorized)
            .Produces<ApiErrorResponse>(StatusCodes.Status403Forbidden)
            .Produces<ApiErrorResponse>(StatusCodes.Status404NotFound)
            .RequireAuthorization();

        instances.MapGet("/{instanceId:guid}", GetBepInstanceAsync)
            .WithName("GetBepInstance")
            .Produces<BepInstanceResult>(StatusCodes.Status200OK)
            .Produces<ApiErrorResponse>(StatusCodes.Status401Unauthorized)
            .Produces<ApiErrorResponse>(StatusCodes.Status403Forbidden)
            .Produces<ApiErrorResponse>(StatusCodes.Status404NotFound)
            .RequireAuthorization();

        return endpoints;
    }

    private static async Task<IResult> RegisterBepAsync(
        RegisterBepRequest? request,
        HttpContext context,
        IBepDefinitionRepository definitions,
        CancellationToken cancellationToken)
    {
        if (request is null
            || string.IsNullOrWhiteSpace(request.ApplicationCode)
            || request.Definition is not { } definitionElement
            || definitionElement.ValueKind != JsonValueKind.Object)
        {
            throw new OperationException(
                BepRuntimeErrorCodes.InputInvalid,
                "application_code and definition are required.",
                400);
        }

        BepDefinitionDocument? document;
        try
        {
            document = JsonSerializer.Deserialize<BepDefinitionDocument>(definitionElement.GetRawText());
        }
        catch (JsonException exception)
        {
            throw new OperationException(
                BepErrorCodes.InvalidDefinition,
                $"BEP definition is not valid JSON: {exception.Message}",
                422,
                innerException: exception);
        }

        if (document is null)
        {
            throw new OperationException(
                BepErrorCodes.InvalidDefinition,
                "BEP definition is required.",
                422);
        }

        var applicationCode = request.ApplicationCode.Trim();
        var operatorId = AdminIdentity.RequireOperatorId(context);
        var record = await definitions
            .RegisterDraftAsync(applicationCode, document, operatorId, cancellationToken)
            .ConfigureAwait(false);

        var location = $"{ManagementBasePath}/{Uri.EscapeDataString(applicationCode)}/{Uri.EscapeDataString(record.BepId)}";
        return Results.Created(location, BepDefinitionResponse.From(record, applicationCode));
    }

    private static async Task<IResult> PublishBepAsync(
        string applicationCode,
        string bepId,
        HttpContext context,
        IBepDefinitionRepository definitions,
        CancellationToken cancellationToken)
    {
        var version = 0;
        var rawVersion = context.Request.Query["version"].ToString();
        if (!string.IsNullOrWhiteSpace(rawVersion) && int.TryParse(rawVersion, out var parsedVersion))
        {
            version = parsedVersion;
        }

        var operatorId = AdminIdentity.RequireOperatorId(context);
        var record = await definitions
            .PublishAsync(applicationCode, bepId, version, operatorId, cancellationToken)
            .ConfigureAwait(false);
        return Results.Ok(BepDefinitionResponse.From(record, applicationCode));
    }

    private static async Task<IResult> GetBepAsync(
        string applicationCode,
        string bepId,
        HttpContext context,
        IBepDefinitionRepository definitions,
        CancellationToken cancellationToken)
    {
        int? version = null;
        var rawVersion = context.Request.Query["version"].ToString();
        if (!string.IsNullOrWhiteSpace(rawVersion))
        {
            if (!int.TryParse(rawVersion, out var parsedVersion) || parsedVersion < 1)
            {
                throw new OperationException(
                    BepRuntimeErrorCodes.InputInvalid,
                    "version query parameter must be a positive integer.",
                    400);
            }

            version = parsedVersion;
        }

        var record = await definitions
            .GetPublishedAsync(applicationCode, bepId, version, cancellationToken)
            .ConfigureAwait(false)
            ?? throw new OperationException(
                BepRuntimeErrorCodes.DefinitionNotFound,
                $"Published BEP '{bepId}' was not found in application '{applicationCode}'.",
                404);
        return Results.Ok(BepDefinitionResponse.From(record, applicationCode));
    }

    private static async Task<IResult> ExecuteBepAsync(
        string applicationCode,
        string bepId,
        ExecuteBepRequest? request,
        HttpContext context,
        IBepRuntime runtime,
        CancellationToken cancellationToken)
    {
        var principal = AdminIdentity.RequireBusinessPrincipalContext(context);
        var correlationId = CorrelationId.GetOrCreate(context);
        var result = await runtime
            .StartAsync(
                new BepStartCommand(
                    applicationCode,
                    bepId,
                    request?.BepVersion,
                    request?.Input,
                    request?.Context,
                    principal,
                    correlationId,
                    request?.BusinessKey,
                    request?.MaxDurationSeconds,
                    request?.MaxNodes),
                cancellationToken)
            .ConfigureAwait(false);
        return Results.Ok(result);
    }

    private static async Task<IResult> ResumeBepAsync(
        Guid instanceId,
        HttpContext context,
        IBepRuntime runtime,
        CancellationToken cancellationToken)
    {
        var principal = AdminIdentity.RequireBusinessPrincipalContext(context);
        var result = await runtime.ResumeAsync(instanceId, principal, cancellationToken).ConfigureAwait(false);
        return Results.Ok(result);
    }

    private static async Task<IResult> GetBepInstanceAsync(
        Guid instanceId,
        HttpContext context,
        IBepRuntime runtime,
        CancellationToken cancellationToken)
    {
        var principal = AdminIdentity.RequireBusinessPrincipalContext(context);
        var result = await runtime.GetInstanceAsync(instanceId, principal, cancellationToken).ConfigureAwait(false)
            ?? throw new OperationException(
                BepRuntimeErrorCodes.InstanceNotFound,
                $"BEP instance '{instanceId:D}' was not found.",
                404);
        return Results.Ok(result);
    }
}
