using System.Text.Json;
using LowCodePlatform.Api.Middleware;
using LowCodePlatform.BusinessData.Application.Abstractions;
using LowCodePlatform.BusinessData.Contracts;

namespace LowCodePlatform.Api.Endpoints;

public static class RuntimeRelationEndpoints
{
    private const string BasePath = "/api/v1/runtime/applications/{applicationCode}/relationships/{relationshipCode}/links";
    private const string InvalidRequestCode = "INVALID_REQUEST";
    private static readonly JsonSerializerOptions RequestJsonOptions = new(JsonSerializerDefaults.General);

    public static IEndpointRouteBuilder MapRuntimeRelationEndpoints(this IEndpointRouteBuilder endpoints)
    {
        ArgumentNullException.ThrowIfNull(endpoints);

        var group = endpoints.MapGroup(BasePath).WithTags("Runtime - Relationships");

        group.MapPost("", CreateRelationAsync)
            .WithName("CreateRecordRelation")
            .Produces<RecordRelationResult>(StatusCodes.Status201Created)
            .Produces<ApiErrorResponse>(StatusCodes.Status400BadRequest)
            .Produces<ApiErrorResponse>(StatusCodes.Status401Unauthorized)
            .Produces<ApiErrorResponse>(StatusCodes.Status403Forbidden)
            .Produces<ApiErrorResponse>(StatusCodes.Status404NotFound)
            .Produces<ApiErrorResponse>(StatusCodes.Status409Conflict)
            .Produces<ApiErrorResponse>(StatusCodes.Status413PayloadTooLarge)
            .Produces<ApiErrorResponse>(StatusCodes.Status422UnprocessableEntity)
            .RequireAuthorization();

        group.MapGet("", ListRelationsAsync)
            .WithName("ListRecordRelations")
            .Produces<IReadOnlyList<RecordRelationResult>>(StatusCodes.Status200OK)
            .Produces<ApiErrorResponse>(StatusCodes.Status400BadRequest)
            .Produces<ApiErrorResponse>(StatusCodes.Status401Unauthorized)
            .Produces<ApiErrorResponse>(StatusCodes.Status404NotFound)
            .Produces<ApiErrorResponse>(StatusCodes.Status422UnprocessableEntity)
            .RequireAuthorization();

        group.MapDelete("", DeleteRelationAsync)
            .WithName("DeleteRecordRelation")
            .Produces(StatusCodes.Status204NoContent)
            .Produces<ApiErrorResponse>(StatusCodes.Status400BadRequest)
            .Produces<ApiErrorResponse>(StatusCodes.Status401Unauthorized)
            .Produces<ApiErrorResponse>(StatusCodes.Status403Forbidden)
            .Produces<ApiErrorResponse>(StatusCodes.Status404NotFound)
            .Produces<ApiErrorResponse>(StatusCodes.Status422UnprocessableEntity)
            .RequireAuthorization();

        return endpoints;
    }

    private static async Task<IResult> CreateRelationAsync(
        string applicationCode,
        string relationshipCode,
        HttpContext context,
        IConfiguration configuration,
        IBusinessDataRuntime runtime,
        CancellationToken cancellationToken)
    {
        if (!LegacyWritePolicy.IsEnabled(configuration))
        {
            return LegacyWritePolicy.Disabled(context);
        }

        var body = await RuntimeApiSupport.ReadJsonBodyAsync(context, cancellationToken).ConfigureAwait(false);
        var request = body.Deserialize<CreateRelationRequest>(RequestJsonOptions);
        if (request is null
            || request.SourceRecordId == Guid.Empty
            || request.TargetRecordId == Guid.Empty)
        {
            throw BusinessDataException.BadRequest(
                InvalidRequestCode,
                "source_record_id and target_record_id are required UUID values.");
        }

        var executionContext = RuntimeApiSupport.BuildExecutionContext(context);
        var result = await runtime.CreateRelationAsync(
            new CreateRelationCommand(
                applicationCode,
                relationshipCode,
                request.SourceRecordId,
                request.TargetRecordId,
                executionContext),
            cancellationToken).ConfigureAwait(false);

        var location =
            $"/api/v1/runtime/applications/{Uri.EscapeDataString(applicationCode)}/relationships/{Uri.EscapeDataString(relationshipCode)}/links" +
            $"?source_record_id={result.SourceRecordId:D}&target_record_id={result.TargetRecordId:D}";
        return Results.Created(location, result);
    }

    private static async Task<IResult> ListRelationsAsync(
        string applicationCode,
        string relationshipCode,
        HttpContext context,
        IBusinessDataRuntime runtime,
        CancellationToken cancellationToken)
    {
        var sourceRecordId = RequireGuidQuery(context.Request, "source_record_id");
        var executionContext = RuntimeApiSupport.BuildExecutionContext(context);
        var relations = await runtime.ListRelationsAsync(
            new ListRelationsQuery(applicationCode, relationshipCode, sourceRecordId, executionContext),
            cancellationToken).ConfigureAwait(false);

        return Results.Ok(relations);
    }

    private static async Task<IResult> DeleteRelationAsync(
        string applicationCode,
        string relationshipCode,
        HttpContext context,
        IConfiguration configuration,
        IBusinessDataRuntime runtime,
        CancellationToken cancellationToken)
    {
        if (!LegacyWritePolicy.IsEnabled(configuration))
        {
            return LegacyWritePolicy.Disabled(context);
        }

        var sourceRecordId = RequireGuidQuery(context.Request, "source_record_id");
        var targetRecordId = RequireGuidQuery(context.Request, "target_record_id");
        var executionContext = RuntimeApiSupport.BuildExecutionContext(context);
        await runtime.DeleteRelationAsync(
            new DeleteRelationCommand(
                applicationCode,
                relationshipCode,
                sourceRecordId,
                targetRecordId,
                executionContext),
            cancellationToken).ConfigureAwait(false);

        return Results.NoContent();
    }

    private static Guid RequireGuidQuery(HttpRequest request, string name)
    {
        var raw = request.Query[name].ToString();
        if (string.IsNullOrWhiteSpace(raw) || !Guid.TryParse(raw, out var value) || value == Guid.Empty)
        {
            throw BusinessDataException.BadRequest(
                InvalidRequestCode,
                $"The {name} query parameter is required and must be a valid UUID.");
        }

        return value;
    }
}
