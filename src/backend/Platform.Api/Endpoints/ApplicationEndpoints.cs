using System.Text.Json.Serialization;
using LowCodePlatform.Api.Auth;
using LowCodePlatform.Api.Middleware;
using LowCodePlatform.Authorization.Application.Abstractions;
using LowCodePlatform.Authorization.Contracts;
using LowCodePlatform.Definition.Application.Abstractions;
using LowCodePlatform.Definition.Contracts;

namespace LowCodePlatform.Api.Endpoints;

public sealed record UpdateApplicationRequest(
    [property: JsonPropertyName("display_name")] string? DisplayName,
    [property: JsonPropertyName("description")] string? Description,
    [property: JsonPropertyName("status")] string? Status);

public sealed record RuntimeApplicationSummaryResponse(
    [property: JsonPropertyName("application_code")] string ApplicationCode,
    [property: JsonPropertyName("display_name")] string DisplayName,
    [property: JsonPropertyName("description")] string? Description,
    [property: JsonPropertyName("status")] string Status)
{
    public static RuntimeApplicationSummaryResponse From(ApplicationRecord record) => new(
        record.ApplicationCode,
        record.DisplayName,
        record.Description,
        record.Status);
}

public static class ApplicationEndpoints
{
    private const string BasePath = "/api/v1/management/applications";
    private const string RuntimeBasePath = "/api/v1/runtime/applications";

    public static IEndpointRouteBuilder MapApplicationEndpoints(this IEndpointRouteBuilder endpoints)
    {
        ArgumentNullException.ThrowIfNull(endpoints);

        var group = endpoints.MapGroup(BasePath).WithTags("Management - Applications")
            .RequireAuthorization(PlatformAdminPolicy.Name);

        group.MapPost("", CreateApplicationAsync)
            .WithName("CreateApplication")
            .Produces<ApplicationResponse>(StatusCodes.Status201Created)
            .Produces<ApiErrorResponse>(StatusCodes.Status400BadRequest)
            .Produces<ApiErrorResponse>(StatusCodes.Status401Unauthorized)
            .Produces<ApiErrorResponse>(StatusCodes.Status409Conflict)
            .RequireAuthorization();

        group.MapGet("", ListApplicationsAsync)
            .WithName("ListApplications")
            .Produces<IReadOnlyList<ApplicationResponse>>(StatusCodes.Status200OK);

        group.MapGet("/{applicationCode}", GetApplicationAsync)
            .WithName("GetApplication")
            .Produces<ApplicationResponse>(StatusCodes.Status200OK)
            .Produces<ApiErrorResponse>(StatusCodes.Status404NotFound);

        group.MapPut("/{applicationCode}", UpdateApplicationAsync)
            .WithName("UpdateApplication")
            .Produces<ApplicationResponse>(StatusCodes.Status200OK)
            .Produces<ApiErrorResponse>(StatusCodes.Status400BadRequest)
            .Produces<ApiErrorResponse>(StatusCodes.Status401Unauthorized)
            .Produces<ApiErrorResponse>(StatusCodes.Status403Forbidden)
            .Produces<ApiErrorResponse>(StatusCodes.Status404NotFound)
            .Produces<ApiErrorResponse>(StatusCodes.Status503ServiceUnavailable)
            .RequireAuthorization();

        var runtime = endpoints.MapGroup(RuntimeBasePath).WithTags("Runtime - Applications");

        runtime.MapGet("", DiscoverRuntimeApplicationsAsync)
            .WithName("DiscoverRuntimeApplications")
            .Produces<IReadOnlyList<RuntimeApplicationSummaryResponse>>(StatusCodes.Status200OK)
            .Produces<ApiErrorResponse>(StatusCodes.Status401Unauthorized)
            .Produces<ApiErrorResponse>(StatusCodes.Status403Forbidden)
            .Produces<ApiErrorResponse>(StatusCodes.Status503ServiceUnavailable)
            .RequireAuthorization();

        return endpoints;
    }

    private static async Task<IResult> CreateApplicationAsync(
        CreateApplicationRequest? request,
        HttpContext context,
        IApplicationRepository applications,
        CancellationToken cancellationToken)
    {
        if (request is null
            || string.IsNullOrWhiteSpace(request.ApplicationCode)
            || string.IsNullOrWhiteSpace(request.DisplayName))
        {
            throw new DefinitionDomainException(
                "INVALID_REQUEST",
                "application_code and display_name are required.",
                StatusCodes.Status400BadRequest);
        }

        // The audit operator always comes from the server-side authenticated identity.
        var operatorId = AdminIdentity.RequireOperatorId(context);

        var record = await applications.CreateAsync(
            request.ApplicationCode.Trim(),
            request.DisplayName.Trim(),
            request.Description,
            operatorId,
            cancellationToken).ConfigureAwait(false);

        return Results.Created(
            $"{BasePath}/{Uri.EscapeDataString(record.ApplicationCode)}",
            ApplicationResponse.From(record));
    }

    private static async Task<IResult> ListApplicationsAsync(
        IApplicationRepository applications,
        CancellationToken cancellationToken)
    {
        var records = await applications.ListAsync(cancellationToken).ConfigureAwait(false);
        return Results.Ok(records.Select(ApplicationResponse.From).ToList());
    }

    private static async Task<IResult> GetApplicationAsync(
        string applicationCode,
        IApplicationRepository applications,
        CancellationToken cancellationToken)
    {
        var record = await applications.GetByCodeAsync(applicationCode, cancellationToken).ConfigureAwait(false)
            ?? throw DefinitionDomainException.NotFound(
                DiagnosticCode.ApplicationNotFound,
                $"Application '{applicationCode}' was not found.");

        return Results.Ok(ApplicationResponse.From(record));
    }

    private static async Task<IResult> UpdateApplicationAsync(
        string applicationCode,
        UpdateApplicationRequest? request,
        HttpContext context,
        IApplicationRepository applications,
        IAuthorizationService authorizationService,
        IResourceAuthorizationCache cache,
        CancellationToken cancellationToken)
    {
        var operatorId = AdminIdentity.RequireAdminOperatorId(context);

        if (request is null
            || string.IsNullOrWhiteSpace(request.DisplayName)
            || request.DisplayName.Trim().Length > 200
            || (request.Status is not null
                && !string.Equals(request.Status, "active", StringComparison.Ordinal)
                && !string.Equals(request.Status, "archived", StringComparison.Ordinal)))
        {
            throw new DefinitionDomainException(
                "INVALID_REQUEST",
                "display_name is required and must not exceed 200 characters; status must be 'active' or 'archived' when provided.",
                StatusCodes.Status400BadRequest);
        }

        var existing = await applications.GetByCodeAsync(applicationCode, cancellationToken).ConfigureAwait(false)
            ?? throw DefinitionDomainException.NotFound(
                DiagnosticCode.ApplicationNotFound,
                $"Application '{applicationCode}' was not found.");

        // A3-RESOURCE-AUTH-SPEC-001 §11.3: application.admin is mandatory with no bootstrap bypass.
        var principal = AdminIdentity.RequirePrincipalContext(context);
        var correlationId = CorrelationId.GetOrCreate(context);
        var decision = await authorizationService
            .EvaluateResourceAsync(
                new ResourceAuthorizationRequest(
                    principal,
                    new AuthorizationResource(
                        existing.Id,
                        AuthorizationContractConstants.ResourceTypeApplication,
                        existing.ApplicationCode),
                    AuthorizationContractConstants.ActionAdmin,
                    correlationId),
                cancellationToken)
            .ConfigureAwait(false);

        ThrowIfNotPermitted(decision);

        var updated = await applications.UpdateAsync(
                existing.ApplicationCode,
                request.DisplayName.Trim(),
                request.Description,
                request.Status,
                operatorId,
                cancellationToken)
            .ConfigureAwait(false)
            ?? throw DefinitionDomainException.NotFound(
                DiagnosticCode.ApplicationNotFound,
                $"Application '{applicationCode}' was not found.");

        // §10.3: application state/metadata changes must invalidate cached decisions for the app.
        cache.InvalidateApplication(updated.Id);
        return Results.Ok(ApplicationResponse.From(updated));
    }

    private static async Task<IResult> DiscoverRuntimeApplicationsAsync(
        HttpContext context,
        IApplicationRepository applications,
        IAuthorizationService authorizationService,
        CancellationToken cancellationToken)
    {
        // A3-RESOURCE-AUTH-SPEC-001 §11.2: discover is evaluated independently per application;
        // application.access never substitutes for application.discover.
        var principal = AdminIdentity.RequireBusinessPrincipalContext(context);
        var correlationId = CorrelationId.GetOrCreate(context);
        var records = await applications.ListAsync(cancellationToken).ConfigureAwait(false);

        var visible = new List<RuntimeApplicationSummaryResponse>();
        foreach (var record in records)
        {
            // Archived applications are not discoverable at runtime, even if a stale
            // application.discover policy remains active.
            if (!string.Equals(record.Status, "active", StringComparison.Ordinal))
            {
                continue;
            }
            var decision = await authorizationService
                .EvaluateResourceAsync(
                    new ResourceAuthorizationRequest(
                        principal,
                        new AuthorizationResource(
                            record.Id,
                            AuthorizationContractConstants.ResourceTypeApplication,
                            record.ApplicationCode),
                        AuthorizationContractConstants.ActionDiscover,
                        correlationId),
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

            if (decision.IsPermitted)
            {
                visible.Add(RuntimeApplicationSummaryResponse.From(record));
            }
        }

        return Results.Ok(visible);
    }

    private static void ThrowIfNotPermitted(ResourceAuthorizationDecision decision)
    {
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
            throw AuthorizationException.ApplicationAccessDenied(
                "The principal is not authorized to administer this application.");
        }
    }
}
