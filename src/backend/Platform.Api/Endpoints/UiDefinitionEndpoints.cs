using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using LowCodePlatform.Api.Auth;
using LowCodePlatform.Api.Middleware;
using LowCodePlatform.Authorization.Application.Abstractions;
using LowCodePlatform.Authorization.Contracts;
using LowCodePlatform.Definition.Application.Abstractions;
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

public sealed record PublishUiDefinitionRequest(
    [property: JsonPropertyName("expected_revision")] long? ExpectedRevision);

public sealed record PageInteractAuthorizationResponse(
    [property: JsonPropertyName("permitted")] bool Permitted,
    [property: JsonPropertyName("application_code")] string ApplicationCode,
    [property: JsonPropertyName("page_id")] string PageId,
    [property: JsonPropertyName("action")] string Action);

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
            .Produces<ApiErrorResponse>(StatusCodes.Status403Forbidden)
            .Produces<ApiErrorResponse>(StatusCodes.Status404NotFound)
            .Produces<ApiErrorResponse>(StatusCodes.Status409Conflict)
            .Produces<ApiErrorResponse>(StatusCodes.Status422UnprocessableEntity)
            .Produces<ApiErrorResponse>(StatusCodes.Status503ServiceUnavailable)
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

        group.MapPost("/{pageId}/publish", PublishUiDefinitionAsync)
            .WithName("PublishUiDefinition")
            .Produces<UiDefinitionRecord>(StatusCodes.Status200OK)
            .Produces<ApiErrorResponse>(StatusCodes.Status400BadRequest)
            .Produces<ApiErrorResponse>(StatusCodes.Status401Unauthorized)
            .Produces<ApiErrorResponse>(StatusCodes.Status403Forbidden)
            .Produces<ApiErrorResponse>(StatusCodes.Status404NotFound)
            .Produces<ApiErrorResponse>(StatusCodes.Status409Conflict)
            .Produces<ApiErrorResponse>(StatusCodes.Status422UnprocessableEntity)
            .Produces<ApiErrorResponse>(StatusCodes.Status503ServiceUnavailable)
            .RequireAuthorization();

        // Runtime surface: authenticated business principals read only explicitly published
        // definitions. Management routes above stay platform-admin only. Resource authorization
        // is enforced by A3 unified resource authorization (A3-RESOURCE-AUTH-SPEC-001).
        var runtime = endpoints.MapGroup(RuntimeBasePath).WithTags("Runtime - UI Definitions");

        runtime.MapGet("/{pageId}", GetRuntimeUiDefinitionAsync)
            .WithName("GetRuntimeUiDefinition")
            .Produces<UiDefinitionRecord>(StatusCodes.Status200OK)
            .Produces<ApiErrorResponse>(StatusCodes.Status400BadRequest)
            .Produces<ApiErrorResponse>(StatusCodes.Status401Unauthorized)
            .Produces<ApiErrorResponse>(StatusCodes.Status403Forbidden)
            .Produces<ApiErrorResponse>(StatusCodes.Status404NotFound)
            .Produces<ApiErrorResponse>(StatusCodes.Status503ServiceUnavailable)
            .RequireAuthorization();

        runtime.MapPost("/{pageId}/interact/authorize", AuthorizePageInteractAsync)
            .WithName("AuthorizePageInteract")
            .Produces<PageInteractAuthorizationResponse>(StatusCodes.Status200OK)
            .Produces<ApiErrorResponse>(StatusCodes.Status400BadRequest)
            .Produces<ApiErrorResponse>(StatusCodes.Status401Unauthorized)
            .Produces<ApiErrorResponse>(StatusCodes.Status403Forbidden)
            .Produces<ApiErrorResponse>(StatusCodes.Status404NotFound)
            .Produces<ApiErrorResponse>(StatusCodes.Status503ServiceUnavailable)
            .RequireAuthorization();

        return endpoints;
    }

    private static async Task<IResult> PublishUiDefinitionAsync(
        string applicationCode,
        string pageId,
        PublishUiDefinitionRequest? request,
        HttpContext context,
        UiDefinitionStore store,
        IApplicationRepository applications,
        IAuthorizationService authorizationService,
        CancellationToken cancellationToken)
    {
        var operatorId = AdminIdentity.RequireOperatorId(context);

        if (!IsValidIdentifier(applicationCode) || !IsValidIdentifier(pageId))
        {
            return Error(context, 400, "INVALID_REQUEST", "applicationCode or pageId is invalid.");
        }

        if (request?.ExpectedRevision is not { } expectedRevision || expectedRevision < 1)
        {
            return Error(context, 400, "INVALID_REQUEST", "expected_revision (positive integer) is required.");
        }

        var application = await applications.GetByCodeAsync(applicationCode, cancellationToken).ConfigureAwait(false);
        if (application is null)
        {
            return Error(
                context,
                404,
                UiErrorCodes.ApplicationNotFound,
                $"Application '{applicationCode}' was not found.");
        }

        // A3-RESOURCE-AUTH-SPEC-001 §11.1 & §12.4: enforce Application.access then Page.publish
        // with no bootstrap Admin bypass.
        var principal = AdminIdentity.RequirePrincipalContext(context);
        var correlationId = CorrelationId.GetOrCreate(context);
        await AuthorizeResourceOrThrowAsync(
                authorizationService,
                principal,
                new AuthorizationResource(
                    application.Id,
                    AuthorizationContractConstants.ResourceTypeApplication,
                    application.ApplicationCode),
                AuthorizationContractConstants.ActionAccess,
                correlationId,
                cancellationToken)
            .ConfigureAwait(false);
        await AuthorizeResourceOrThrowAsync(
                authorizationService,
                principal,
                new AuthorizationResource(
                    application.Id,
                    AuthorizationContractConstants.ResourceTypePage,
                    pageId),
                AuthorizationContractConstants.ActionPublish,
                correlationId,
                cancellationToken)
            .ConfigureAwait(false);

        try
        {
            var record = await store
                .PublishAsync(applicationCode, pageId, expectedRevision, operatorId, cancellationToken)
                .ConfigureAwait(false);
            return Results.Ok(record);
        }
        catch (UiDefinitionValidationException exception)
        {
            return Error(
                context,
                422,
                UiErrorCodes.DefinitionInvalid,
                "UI definition is invalid and cannot be published.",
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

    private static async Task<IResult> GetRuntimeUiDefinitionAsync(
        string applicationCode,
        string pageId,
        HttpContext context,
        UiDefinitionStore store,
        IApplicationRepository applications,
        IAuthorizationService authorizationService,
        CancellationToken cancellationToken)
    {
        // Order (A3-RESOURCE-AUTH-SPEC-001 §13.1): identity -> reject bootstrap -> validate
        // identifiers -> resolve application -> Application.access -> Page.read -> read published
        // definition scoped by application_id. Unauthorized callers must never probe page existence.
        var principal = AdminIdentity.RequireBusinessPrincipalContext(context);

        if (!IsValidIdentifier(applicationCode) || !IsValidIdentifier(pageId))
        {
            return Error(context, 400, "INVALID_REQUEST", "applicationCode or pageId is invalid.");
        }

        var application = await applications.GetByCodeAsync(applicationCode, cancellationToken).ConfigureAwait(false);
        if (application is null
            || !string.Equals(application.Status, "active", StringComparison.Ordinal))
        {
            return Error(
                context,
                404,
                UiErrorCodes.ApplicationNotFound,
                $"Application '{applicationCode}' was not found.");
        }

        var correlationId = CorrelationId.GetOrCreate(context);
        await AuthorizeResourceOrThrowAsync(
                authorizationService,
                principal,
                new AuthorizationResource(
                    application.Id,
                    AuthorizationContractConstants.ResourceTypeApplication,
                    application.ApplicationCode),
                AuthorizationContractConstants.ActionAccess,
                correlationId,
                cancellationToken)
            .ConfigureAwait(false);
        await AuthorizeResourceOrThrowAsync(
                authorizationService,
                principal,
                new AuthorizationResource(
                    application.Id,
                    AuthorizationContractConstants.ResourceTypePage,
                    pageId),
                AuthorizationContractConstants.ActionRead,
                correlationId,
                cancellationToken)
            .ConfigureAwait(false);

        var record = await store
            .GetPublishedByApplicationIdAsync(application.Id, pageId, cancellationToken)
            .ConfigureAwait(false);
        if (record is null)
        {
            return Error(
                context,
                404,
                UiErrorCodes.DefinitionNotPublished,
                $"UI definition '{pageId}' is not published in application '{applicationCode}'.");
        }

        return Results.Ok(record);
    }

    private static async Task<IResult> AuthorizePageInteractAsync(
        string applicationCode,
        string pageId,
        HttpContext context,
        UiDefinitionStore store,
        IApplicationRepository applications,
        IAuthorizationService authorizationService,
        CancellationToken cancellationToken)
    {
        // A3-RESOURCE-AUTH-SPEC-001 §12.2: require Application.access AND Page.interact independently;
        // Page.read never substitutes for Page.interact, and unauthorized callers cannot probe existence.
        var principal = AdminIdentity.RequireBusinessPrincipalContext(context);

        if (!IsValidIdentifier(applicationCode) || !IsValidIdentifier(pageId))
        {
            return Error(context, 400, "INVALID_REQUEST", "applicationCode or pageId is invalid.");
        }

        var application = await applications.GetByCodeAsync(applicationCode, cancellationToken).ConfigureAwait(false);
        if (application is null
            || !string.Equals(application.Status, "active", StringComparison.Ordinal))
        {
            return Error(
                context,
                404,
                UiErrorCodes.ApplicationNotFound,
                $"Application '{applicationCode}' was not found.");
        }

        var correlationId = CorrelationId.GetOrCreate(context);
        await AuthorizeResourceOrThrowAsync(
                authorizationService,
                principal,
                new AuthorizationResource(
                    application.Id,
                    AuthorizationContractConstants.ResourceTypeApplication,
                    application.ApplicationCode),
                AuthorizationContractConstants.ActionAccess,
                correlationId,
                cancellationToken)
            .ConfigureAwait(false);
        await AuthorizeResourceOrThrowAsync(
                authorizationService,
                principal,
                new AuthorizationResource(
                    application.Id,
                    AuthorizationContractConstants.ResourceTypePage,
                    pageId),
                AuthorizationContractConstants.ActionInteract,
                correlationId,
                cancellationToken)
            .ConfigureAwait(false);

        var record = await store
            .GetPublishedByApplicationIdAsync(application.Id, pageId, cancellationToken)
            .ConfigureAwait(false);
        if (record is null)
        {
            return Error(
                context,
                404,
                UiErrorCodes.DefinitionNotPublished,
                $"UI definition '{pageId}' is not published in application '{applicationCode}'.");
        }

        return Results.Ok(new PageInteractAuthorizationResponse(
            Permitted: true,
            ApplicationCode: application.ApplicationCode,
            PageId: pageId,
            Action: AuthorizationContractConstants.ActionInteract));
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
        IApplicationRepository applications,
        IAuthorizationService authorizationService,
        CancellationToken cancellationToken)
    {
        var operatorId = AdminIdentity.RequireOperatorId(context);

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

        var application = await applications.GetByCodeAsync(applicationCode, cancellationToken).ConfigureAwait(false);
        if (application is null)
        {
            return Error(
                context,
                404,
                UiErrorCodes.ApplicationNotFound,
                $"Application '{applicationCode}' was not found.");
        }

        // A3-RESOURCE-AUTH-SPEC-001 §11.1 & §12.3: enforce Application.access then Page.design
        // with no bootstrap Admin bypass.
        var principal = AdminIdentity.RequirePrincipalContext(context);
        var correlationId = CorrelationId.GetOrCreate(context);
        await AuthorizeResourceOrThrowAsync(
                authorizationService,
                principal,
                new AuthorizationResource(
                    application.Id,
                    AuthorizationContractConstants.ResourceTypeApplication,
                    application.ApplicationCode),
                AuthorizationContractConstants.ActionAccess,
                correlationId,
                cancellationToken)
            .ConfigureAwait(false);
        await AuthorizeResourceOrThrowAsync(
                authorizationService,
                principal,
                new AuthorizationResource(
                    application.Id,
                    AuthorizationContractConstants.ResourceTypePage,
                    pageId),
                AuthorizationContractConstants.ActionDesign,
                correlationId,
                cancellationToken)
            .ConfigureAwait(false);

        try
        {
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

    private static async Task AuthorizeResourceOrThrowAsync(
        IAuthorizationService authorizationService,
        PrincipalContext principal,
        AuthorizationResource resource,
        string action,
        string correlationId,
        CancellationToken cancellationToken)
    {
        var decision = await authorizationService
            .EvaluateResourceAsync(
                new ResourceAuthorizationRequest(principal, resource, action, correlationId),
                cancellationToken)
            .ConfigureAwait(false);

        if (decision.Decision == AuthorizationDecisionType.Indeterminate)
        {
            if (decision.ReasonCodes.Any(code =>
                    string.Equals(code, AuthorizationContractConstants.ReasonPolicyStoreUnavailable, StringComparison.Ordinal)
                    || string.Equals(code, AuthorizationContractConstants.ReasonPolicyRevisionUnavailable, StringComparison.Ordinal)))
            {
                throw AuthorizationException.ServiceUnavailable("Authorization service is temporarily unavailable.");
            }

            throw AuthorizationException.ResourceIndeterminate("Authorization decision could not be determined.");
        }

        if (!decision.IsPermitted)
        {
            if (string.Equals(resource.ResourceType, AuthorizationContractConstants.ResourceTypeApplication, StringComparison.Ordinal))
            {
                throw AuthorizationException.ApplicationAccessDenied("The principal is not authorized to access this application.");
            }

            throw AuthorizationException.PageAccessDenied("The principal is not authorized to perform this action on the page.");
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
