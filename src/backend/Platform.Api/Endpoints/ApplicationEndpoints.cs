using LowCodePlatform.Api.Auth;
using LowCodePlatform.Api.Middleware;
using LowCodePlatform.Definition.Application.Abstractions;
using LowCodePlatform.Definition.Contracts;

namespace LowCodePlatform.Api.Endpoints;

public static class ApplicationEndpoints
{
    private const string BasePath = "/api/v1/management/applications";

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
}
