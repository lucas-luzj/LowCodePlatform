using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using LowCodePlatform.Api.Auth;
using LowCodePlatform.Api.Middleware;
using LowCodePlatform.Infrastructure.Ui;

namespace LowCodePlatform.Api.Endpoints;

public sealed record SaveUiDefinitionRequest(
    [property: JsonPropertyName("base_revision")] long? BaseRevision,
    [property: JsonPropertyName("definition")] JsonElement? Definition);

public sealed record ValidateUiDefinitionRequest(
    [property: JsonPropertyName("definition")] JsonElement? Definition);

public sealed record PreviewUiDefinitionRequest(
    [property: JsonPropertyName("definition")] JsonElement? Definition,
    [property: JsonPropertyName("revision")] long? Revision);

public sealed record UiErrorResponse(
    [property: JsonPropertyName("code")] string Code,
    [property: JsonPropertyName("message")] string Message,
    [property: JsonPropertyName("correlation_id")] string CorrelationId,
    [property: JsonPropertyName("current_revision")]
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    long? CurrentRevision = null,
    [property: JsonPropertyName("diagnostics")]
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    IReadOnlyList<UiDiagnostic>? Diagnostics = null);

public static class UiDefinitionEndpoints
{
    private const string BasePath = "/api/v1/management/applications/{applicationCode}/ui-definitions";
    private const string RuntimeBasePath = "/api/v1/runtime/applications/{applicationCode}/ui-definitions";

    private static readonly Regex IdentifierPattern = new("^[a-z][a-z0-9_]{0,149}$", RegexOptions.Compiled);

    public static IEndpointRouteBuilder MapUiDefinitionEndpoints(this IEndpointRouteBuilder endpoints)
    {
        ArgumentNullException.ThrowIfNull(endpoints);

        var group = endpoints.MapGroup(BasePath).WithTags("Management - UI Definitions")
            .RequireAuthorization(PlatformAdminPolicy.Name);

        group.MapGet("", ListUiDefinitionsAsync)
            .WithName("ListUiDefinitions")
            .Produces<IReadOnlyList<UiDefinitionListItem>>(StatusCodes.Status200OK)
            .Produces<ApiErrorResponse>(StatusCodes.Status401Unauthorized)
            .Produces<ApiErrorResponse>(StatusCodes.Status404NotFound)
            .RequireAuthorization();

        group.MapGet("/{pageId}", GetUiDefinitionAsync)
            .WithName("GetUiDefinition")
            .Produces<UiDefinitionRecord>(StatusCodes.Status200OK)
            .Produces<ApiErrorResponse>(StatusCodes.Status401Unauthorized)
            .Produces<ApiErrorResponse>(StatusCodes.Status404NotFound)
            .RequireAuthorization();

        group.MapPut("/{pageId}", SaveUiDefinitionAsync)
            .WithName("SaveUiDefinition")
            .Produces<UiDefinitionRecord>(StatusCodes.Status200OK)
            .Produces<UiDefinitionRecord>(StatusCodes.Status201Created)
            .Produces<ApiErrorResponse>(StatusCodes.Status400BadRequest)
            .Produces<ApiErrorResponse>(StatusCodes.Status401Unauthorized)
            .Produces<ApiErrorResponse>(StatusCodes.Status404NotFound)
            .Produces<ApiErrorResponse>(StatusCodes.Status409Conflict)
            .Produces<ApiErrorResponse>(StatusCodes.Status422UnprocessableEntity)
            .RequireAuthorization();

        group.MapPost("/{pageId}/validate", ValidateUiDefinitionAsync)
            .WithName("ValidateUiDefinition")
            .Produces<UiValidationResult>(StatusCodes.Status200OK)
            .Produces<ApiErrorResponse>(StatusCodes.Status400BadRequest)
            .Produces<ApiErrorResponse>(StatusCodes.Status401Unauthorized)
            .RequireAuthorization();

        group.MapPost("/{pageId}/preview", PreviewUiDefinitionAsync)
            .WithName("PreviewUiDefinition")
            .Produces<UiPreviewResult>(StatusCodes.Status200OK)
            .Produces<ApiErrorResponse>(StatusCodes.Status400BadRequest)
            .Produces<ApiErrorResponse>(StatusCodes.Status401Unauthorized)
            .Produces<ApiErrorResponse>(StatusCodes.Status422UnprocessableEntity)
            .RequireAuthorization();

        // Runtime surface: business principals need the saved page definition to render a
        // runtime page. Management routes above stay platform-admin only; this read route is
        // authenticated business-principal only (the shared bootstrap Admin key is rejected).
        var runtime = endpoints.MapGroup(RuntimeBasePath).WithTags("Runtime - UI Definitions");

        runtime.MapGet("/{pageId}", GetRuntimeUiDefinitionAsync)
            .WithName("GetRuntimeUiDefinition")
            .Produces<UiDefinitionRecord>(StatusCodes.Status200OK)
            .Produces<ApiErrorResponse>(StatusCodes.Status400BadRequest)
            .Produces<ApiErrorResponse>(StatusCodes.Status401Unauthorized)
            .Produces<ApiErrorResponse>(StatusCodes.Status403Forbidden)
            .Produces<ApiErrorResponse>(StatusCodes.Status404NotFound)
            .RequireAuthorization();

        return endpoints;
    }

    private static async Task<IResult> GetRuntimeUiDefinitionAsync(
        string applicationCode,
        string pageId,
        HttpContext context,
        UiDefinitionStore store,
        CancellationToken cancellationToken)
    {
        AdminIdentity.RequireBusinessPrincipalContext(context);

        if (!IsValidIdentifier(applicationCode) || !IsValidIdentifier(pageId))
        {
            return Error(context, 400, "INVALID_REQUEST", "applicationCode or pageId is invalid.");
        }

        var record = await store.GetAsync(applicationCode, pageId, cancellationToken).ConfigureAwait(false);
        if (record is null)
        {
            return Error(
                context,
                404,
                UiErrorCodes.DefinitionNotFound,
                $"UI definition '{pageId}' was not found in application '{applicationCode}'.");
        }

        return Results.Ok(record);
    }

    private static async Task<IResult> ListUiDefinitionsAsync(
        string applicationCode,
        HttpContext context,
        UiDefinitionStore store,
        CancellationToken cancellationToken)
    {
        if (!IsValidIdentifier(applicationCode))
        {
            return Error(context, 400, "INVALID_REQUEST", "applicationCode is invalid.");
        }

        try
        {
            var items = await store.ListAsync(applicationCode, cancellationToken).ConfigureAwait(false);
            return Results.Ok(items);
        }
        catch (UiDefinitionException exception)
        {
            return Error(context, exception.HttpStatusCode, exception.Code, exception.Message);
        }
    }

    private static async Task<IResult> GetUiDefinitionAsync(
        string applicationCode,
        string pageId,
        HttpContext context,
        UiDefinitionStore store,
        CancellationToken cancellationToken)
    {
        if (!IsValidIdentifier(applicationCode) || !IsValidIdentifier(pageId))
        {
            return Error(context, 400, "INVALID_REQUEST", "applicationCode or pageId is invalid.");
        }

        var record = await store.GetAsync(applicationCode, pageId, cancellationToken).ConfigureAwait(false);
        if (record is null)
        {
            return Error(
                context,
                404,
                UiErrorCodes.DefinitionNotFound,
                $"UI definition '{pageId}' was not found in application '{applicationCode}'.");
        }

        return Results.Ok(record);
    }

    private static async Task<IResult> SaveUiDefinitionAsync(
        string applicationCode,
        string pageId,
        SaveUiDefinitionRequest? request,
        HttpContext context,
        UiDefinitionStore store,
        CancellationToken cancellationToken)
    {
        if (!IsValidIdentifier(applicationCode) || !IsValidIdentifier(pageId))
        {
            return Error(context, 400, "INVALID_REQUEST", "applicationCode or pageId is invalid.");
        }

        if (request is null
            || request.BaseRevision is null
            || request.BaseRevision < 0
            || request.Definition is not { } definition
            || definition.ValueKind != JsonValueKind.Object)
        {
            return Error(
                context,
                400,
                "INVALID_REQUEST",
                "base_revision (non-negative integer) and definition (JSON object) are required.");
        }

        try
        {
            var operatorId = AdminIdentity.RequireOperatorId(context);
            var record = await store
                .SaveAsync(applicationCode, pageId, request.BaseRevision.Value, definition, operatorId, cancellationToken)
                .ConfigureAwait(false);

            if (record.Revision == 1)
            {
                var location = $"/api/v1/management/applications/{Uri.EscapeDataString(applicationCode)}/ui-definitions/{Uri.EscapeDataString(pageId)}";
                return Results.Created(location, record);
            }

            return Results.Ok(record);
        }
        catch (UiDefinitionValidationException exception)
        {
            return Error(
                context,
                422,
                UiErrorCodes.DefinitionInvalid,
                "UI definition is invalid.",
                diagnostics: exception.Diagnostics);
        }
        catch (UiRevisionConflictException exception)
        {
            return Error(
                context,
                409,
                UiErrorCodes.RevisionConflict,
                exception.Message,
                currentRevision: exception.CurrentRevision);
        }
        catch (UiDefinitionException exception)
        {
            return Error(context, exception.HttpStatusCode, exception.Code, exception.Message);
        }
    }

    private static IResult ValidateUiDefinitionAsync(
        string applicationCode,
        string pageId,
        ValidateUiDefinitionRequest? request,
        HttpContext context,
        UiDefinitionStore store)
    {
        if (!IsValidIdentifier(applicationCode) || !IsValidIdentifier(pageId))
        {
            return Error(context, 400, "INVALID_REQUEST", "applicationCode or pageId is invalid.");
        }

        if (request?.Definition is not { } definition || definition.ValueKind != JsonValueKind.Object)
        {
            return Error(context, 400, "INVALID_REQUEST", "definition (JSON object) is required.");
        }

        var result = store.Validate(definition);
        return Results.Ok(result);
    }

    private static IResult PreviewUiDefinitionAsync(
        string applicationCode,
        string pageId,
        PreviewUiDefinitionRequest? request,
        HttpContext context,
        UiDefinitionStore store)
    {
        if (!IsValidIdentifier(applicationCode) || !IsValidIdentifier(pageId))
        {
            return Error(context, 400, "INVALID_REQUEST", "applicationCode or pageId is invalid.");
        }

        if (request?.Definition is not { } definition || definition.ValueKind != JsonValueKind.Object)
        {
            return Error(context, 400, "INVALID_REQUEST", "definition (JSON object) is required.");
        }

        var revision = request.Revision ?? ReadDefinitionVersion(definition) ?? 1;
        if (revision < 1)
        {
            revision = 1;
        }

        var result = store.CompilePreview(definition, pageId, revision);
        if (!result.Valid)
        {
            return Error(
                context,
                422,
                UiErrorCodes.DefinitionInvalid,
                "UI definition is invalid and cannot be compiled into a preview render plan.",
                diagnostics: result.Diagnostics);
        }

        return Results.Ok(result);
    }

    private static long? ReadDefinitionVersion(JsonElement definition)
    {
        if (definition.TryGetProperty("version", out var versionElement)
            && versionElement.ValueKind == JsonValueKind.Number
            && versionElement.TryGetInt64(out var version)
            && version >= 1)
        {
            return version;
        }

        return null;
    }

    private static bool IsValidIdentifier(string value) => IdentifierPattern.IsMatch(value);

    private static IResult Error(
        HttpContext context,
        int statusCode,
        string code,
        string message,
        long? currentRevision = null,
        IReadOnlyList<UiDiagnostic>? diagnostics = null) =>
        Results.Json(
            new UiErrorResponse(code, message, CorrelationId.GetOrCreate(context), currentRevision, diagnostics),
            statusCode: statusCode);
}
