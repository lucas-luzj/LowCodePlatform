using System.Text.Json;
using System.Text.Json.Serialization;
using LowCodePlatform.Api.Auth;
using LowCodePlatform.Api.Middleware;
using LowCodePlatform.Definition.Application.Abstractions;
using LowCodePlatform.Definition.Application.Import;
using LowCodePlatform.Definition.Contracts;

namespace LowCodePlatform.Api.Endpoints;

public sealed record PackageImportResponse(
    [property: JsonPropertyName("application")] ApplicationResponse Application,
    [property: JsonPropertyName("definitions")] IReadOnlyList<DefinitionResponse> Definitions,
    [property: JsonPropertyName("validation")] ValidationResult Validation);

public static class PackageImportEndpoints
{
    private const string BasePath = "/api/v1/management/packages";

    public static IEndpointRouteBuilder MapPackageImportEndpoints(this IEndpointRouteBuilder endpoints)
    {
        ArgumentNullException.ThrowIfNull(endpoints);

        var group = endpoints.MapGroup(BasePath).WithTags("Management - Packages")
            .RequireAuthorization(PlatformAdminPolicy.Name);

        group.MapPost("/import", ImportPackageAsync)
            .WithName("ImportDefinitionPackage")
            .Produces<PackageImportResponse>(StatusCodes.Status201Created)
            .Produces<ApiErrorResponse>(StatusCodes.Status400BadRequest)
            .Produces<ApiErrorResponse>(StatusCodes.Status401Unauthorized)
            .Produces<ApiErrorResponse>(StatusCodes.Status409Conflict)
            .Produces<ValidationResult>(StatusCodes.Status422UnprocessableEntity)
            .RequireAuthorization();

        return endpoints;
    }

    private static async Task<IResult> ImportPackageAsync(
        JsonElement body,
        HttpContext context,
        DefinitionPackageImporter importer,
        IApplicationRepository applications,
        CancellationToken cancellationToken)
    {
        if (body.ValueKind != JsonValueKind.Array)
        {
            throw new DefinitionDomainException(
                "INVALID_REQUEST",
                "The request body must be a JSON array of definition documents.",
                StatusCodes.Status400BadRequest);
        }

        var documents = new List<JsonElement>();
        foreach (var item in body.EnumerateArray())
        {
            documents.Add(item.Clone());
        }

        // The audit operator always comes from the server-side authenticated identity.
        var operatorId = AdminIdentity.RequireOperatorId(context);

        var result = await importer
            .ImportAsync(documents, operatorId, cancellationToken)
            .ConfigureAwait(false);

        if (!result.Validation.Valid)
        {
            return Results.Json(result.Validation, statusCode: StatusCodes.Status422UnprocessableEntity);
        }

        var applicationCode = result.Application?.ApplicationCode
            ?? throw new DefinitionDomainException(
                DiagnosticCode.ApplicationNotFound,
                "The imported package did not contain an application definition.",
                StatusCodes.Status500InternalServerError);

        var application = await applications
            .GetByCodeAsync(applicationCode, cancellationToken)
            .ConfigureAwait(false)
            ?? throw new DefinitionDomainException(
                DiagnosticCode.ApplicationNotFound,
                $"Application '{applicationCode}' was not found after import.",
                StatusCodes.Status500InternalServerError);

        var response = new PackageImportResponse(
            ApplicationResponse.From(application),
            result.Definitions.Select(DefinitionResponse.From).ToList(),
            result.Validation);

        return Results.Created(
            $"/api/v1/management/applications/{Uri.EscapeDataString(application.ApplicationCode)}",
            response);
    }
}
