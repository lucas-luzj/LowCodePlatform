using System.Globalization;
using System.Text.Json;
using LowCodePlatform.Api.Auth;
using LowCodePlatform.Api.Middleware;
using LowCodePlatform.Definition.Application.Abstractions;
using LowCodePlatform.Definition.Application.Computation;
using LowCodePlatform.Definition.Contracts;

namespace LowCodePlatform.Api.Endpoints;

public static class DefinitionEndpoints
{
    private const string BasePath = "/api/v1/management/definitions";
    private const string DefinitionIdMismatchCode = "DEFINITION_ID_MISMATCH";
    private static readonly JsonSerializerOptions DocumentJsonOptions = new(JsonSerializerDefaults.General);

    public static IEndpointRouteBuilder MapDefinitionEndpoints(this IEndpointRouteBuilder endpoints)
    {
        ArgumentNullException.ThrowIfNull(endpoints);

        var group = endpoints.MapGroup(BasePath).WithTags("Management - Definitions")
            .RequireAuthorization(PlatformAdminPolicy.Name);

        group.MapPost("", CreateDefinitionAsync)
            .WithName("CreateDefinition")
            .Produces<DefinitionResponse>(StatusCodes.Status201Created)
            .Produces<ApiErrorResponse>(StatusCodes.Status400BadRequest)
            .Produces<ApiErrorResponse>(StatusCodes.Status401Unauthorized)
            .Produces<ApiErrorResponse>(StatusCodes.Status404NotFound)
            .Produces<ApiErrorResponse>(StatusCodes.Status409Conflict)
            .Produces<ValidationResult>(StatusCodes.Status422UnprocessableEntity)
            .RequireAuthorization();

        group.MapGet("", ListDefinitionsAsync)
            .WithName("ListDefinitions")
            .Produces<IReadOnlyList<DefinitionResponse>>(StatusCodes.Status200OK)
            .Produces<ApiErrorResponse>(StatusCodes.Status400BadRequest);

        group.MapGet("/{applicationId}/{definitionType}/{definitionId}", GetDefinitionAsync)
            .WithName("GetDefinition")
            .Produces<DefinitionResponse>(StatusCodes.Status200OK)
            .Produces<ApiErrorResponse>(StatusCodes.Status404NotFound);

        group.MapPost("/{applicationId}/{definitionType}/{definitionId}/versions", CreateDefinitionVersionAsync)
            .WithName("CreateDefinitionVersion")
            .Produces<DefinitionResponse>(StatusCodes.Status201Created)
            .Produces<ApiErrorResponse>(StatusCodes.Status400BadRequest)
            .Produces<ApiErrorResponse>(StatusCodes.Status401Unauthorized)
            .Produces<ApiErrorResponse>(StatusCodes.Status404NotFound)
            .Produces<ApiErrorResponse>(StatusCodes.Status409Conflict)
            .Produces<ValidationResult>(StatusCodes.Status422UnprocessableEntity)
            .Produces<ApiErrorResponse>(428)
            .RequireAuthorization();

        group.MapPost("/{applicationId}/{definitionType}/{definitionId}/validate", ValidateDefinitionAsync)
            .WithName("ValidateDefinition")
            .Produces<ValidationResult>(StatusCodes.Status200OK)
            .Produces<ApiErrorResponse>(StatusCodes.Status401Unauthorized)
            .Produces<ApiErrorResponse>(StatusCodes.Status404NotFound)
            .RequireAuthorization();

        group.MapPost("/{applicationId}/{definitionType}/{definitionId}/publish", PublishDefinitionAsync)
            .WithName("PublishDefinition")
            .Produces<DefinitionResponse>(StatusCodes.Status200OK)
            .Produces<ApiErrorResponse>(StatusCodes.Status401Unauthorized)
            .Produces<ApiErrorResponse>(StatusCodes.Status404NotFound)
            .Produces<ApiErrorResponse>(StatusCodes.Status409Conflict)
            .Produces<ValidationResult>(StatusCodes.Status422UnprocessableEntity)
            .RequireAuthorization();

        group.MapGet("/{applicationId}/{definitionType}/{definitionId}/versions", ListDefinitionVersionsAsync)
            .WithName("ListDefinitionVersions")
            .Produces<IReadOnlyList<DefinitionResponse>>(StatusCodes.Status200OK)
            .Produces<ApiErrorResponse>(StatusCodes.Status404NotFound);

        group.MapGet("/{applicationId}/{definitionType}/{definitionId}/versions/{version:int}", GetDefinitionVersionAsync)
            .WithName("GetDefinitionVersion")
            .Produces<DefinitionResponse>(StatusCodes.Status200OK)
            .Produces<ApiErrorResponse>(StatusCodes.Status404NotFound);

        return endpoints;
    }

    private static async Task<IResult> CreateDefinitionAsync(
        CreateDefinitionRequest? request,
        HttpContext context,
        DefinitionValidationCoordinator validation,
        IDefinitionRepository definitions,
        ICanonicalJsonHasher hasher,
        CancellationToken cancellationToken)
    {
        if (request is null
            || string.IsNullOrWhiteSpace(request.ApplicationId)
            || string.IsNullOrWhiteSpace(request.DefinitionType)
            || request.Definition is not { } definitionElement
            || definitionElement.ValueKind != JsonValueKind.Object)
        {
            throw new DefinitionDomainException(
                "INVALID_REQUEST",
                "application_id, definition_type and definition are required.",
                StatusCodes.Status400BadRequest);
        }

        var applicationId = request.ApplicationId.Trim();
        var definitionType = request.DefinitionType.Trim();

        var schemaResult = validation.ValidateSchema(definitionElement, definitionType);
        if (!schemaResult.Valid)
        {
            return Results.Json(schemaResult, statusCode: StatusCodes.Status422UnprocessableEntity);
        }

        var document = definitionElement.Deserialize<DefinitionDocument>(DocumentJsonOptions)
            ?? throw DefinitionDomainException.Unprocessable(
                DiagnosticCode.SchemaValidationFailed,
                "The definition document could not be deserialized.");

        // The semantic pipeline enforces SV-015: the body application_id must match the request context.
        var semanticResult = await validation.ValidateCandidateAsync(applicationId, document, cancellationToken)
            .ConfigureAwait(false);
        if (!semanticResult.Valid)
        {
            return Results.Json(semanticResult, statusCode: StatusCodes.Status422UnprocessableEntity);
        }

        var operatorId = AdminIdentity.RequireOperatorId(context);
        var contentHash = hasher.ComputeSha256(document.Content);
        var created = await definitions.CreateAsync(document, contentHash, operatorId, cancellationToken)
            .ConfigureAwait(false);

        var location = BuildDefinitionLocation(created);
        return Results.Created(location, DefinitionResponse.From(created));
    }

    private static async Task<IResult> ListDefinitionsAsync(
        HttpContext context,
        IDefinitionRepository definitions,
        CancellationToken cancellationToken)
    {
        var applicationId = FirstNonEmpty(
            context.Request.Query["applicationId"].ToString(),
            context.Request.Query["application_id"].ToString());
        if (applicationId is null)
        {
            throw new DefinitionDomainException(
                "INVALID_REQUEST",
                "The applicationId query parameter is required.",
                StatusCodes.Status400BadRequest);
        }

        var definitionType = FirstNonEmpty(
            context.Request.Query["definitionType"].ToString(),
            context.Request.Query["definition_type"].ToString());

        var records = await definitions.ListAsync(applicationId, definitionType, cancellationToken)
            .ConfigureAwait(false);
        return Results.Ok(records.Select(DefinitionResponse.From).ToList());
    }

    private static async Task<IResult> GetDefinitionAsync(
        string applicationId,
        string definitionType,
        string definitionId,
        IDefinitionRepository definitions,
        CancellationToken cancellationToken)
    {
        var record = await definitions.GetAsync(applicationId, definitionType, definitionId, null, cancellationToken)
            .ConfigureAwait(false)
            ?? throw DefinitionNotFound(applicationId, definitionType, definitionId);

        return Results.Ok(DefinitionResponse.From(record));
    }

    private static async Task<IResult> CreateDefinitionVersionAsync(
        string applicationId,
        string definitionType,
        string definitionId,
        CreateDefinitionVersionRequest? request,
        HttpContext context,
        DefinitionValidationCoordinator validation,
        IDefinitionRepository definitions,
        ICanonicalJsonHasher hasher,
        CancellationToken cancellationToken)
    {
        var expectedBaseVersion = ParseIfMatchVersion(context.Request);
        var current = await definitions.GetAsync(applicationId, definitionType, definitionId, null, cancellationToken)
            .ConfigureAwait(false)
            ?? throw DefinitionNotFound(applicationId, definitionType, definitionId);

        if (current.Version != expectedBaseVersion)
        {
            throw DefinitionDomainException.Conflict(
                DiagnosticCode.DefinitionVersionConflict,
                $"If-Match version {expectedBaseVersion} does not match the current version {current.Version} of definition '{definitionId}'.");
        }

        if (request?.Definition is not { } definitionElement || definitionElement.ValueKind != JsonValueKind.Object)
        {
            throw new DefinitionDomainException(
                "INVALID_REQUEST",
                "definition is required.",
                StatusCodes.Status400BadRequest);
        }

        var schemaResult = validation.ValidateSchema(definitionElement, definitionType);
        if (!schemaResult.Valid)
        {
            return Results.Json(schemaResult, statusCode: StatusCodes.Status422UnprocessableEntity);
        }

        var document = definitionElement.Deserialize<DefinitionDocument>(DocumentJsonOptions)
            ?? throw DefinitionDomainException.Unprocessable(
                DiagnosticCode.SchemaValidationFailed,
                "The definition document could not be deserialized.");

        if (!string.Equals(document.DefinitionId, definitionId, StringComparison.Ordinal))
        {
            throw DefinitionDomainException.Unprocessable(
                DefinitionIdMismatchCode,
                $"Definition body definition_id '{document.DefinitionId}' does not match path definition_id '{definitionId}'.");
        }

        var semanticResult = await validation.ValidateCandidateAsync(applicationId, document, cancellationToken)
            .ConfigureAwait(false);
        if (!semanticResult.Valid)
        {
            return Results.Json(semanticResult, statusCode: StatusCodes.Status422UnprocessableEntity);
        }

        var operatorId = AdminIdentity.RequireOperatorId(context);
        var contentHash = hasher.ComputeSha256(document.Content);
        var created = await definitions.CreateVersionAsync(
            document,
            expectedBaseVersion,
            contentHash,
            operatorId,
            cancellationToken).ConfigureAwait(false);

        var location = $"{BuildDefinitionLocation(created)}/versions/{created.Version.ToString(CultureInfo.InvariantCulture)}";
        return Results.Created(location, DefinitionResponse.From(created));
    }

    private static async Task<IResult> ValidateDefinitionAsync(
        string applicationId,
        string definitionType,
        string definitionId,
        DefinitionValidationCoordinator validation,
        IDefinitionRepository definitions,
        CancellationToken cancellationToken)
    {
        var record = await definitions.GetAsync(applicationId, definitionType, definitionId, null, cancellationToken)
            .ConfigureAwait(false)
            ?? throw DefinitionNotFound(applicationId, definitionType, definitionId);

        var result = await validation.ValidateStoredAsync(record, cancellationToken).ConfigureAwait(false);
        return Results.Ok(result);
    }

    private static async Task<IResult> PublishDefinitionAsync(
        string applicationId,
        string definitionType,
        string definitionId,
        DefinitionValidationCoordinator validation,
        IDefinitionRepository definitions,
        ComputedDefinitionSnapshotBuilder snapshotBuilder,
        CancellationToken cancellationToken)
    {
        var record = await definitions.GetAsync(applicationId, definitionType, definitionId, null, cancellationToken)
            .ConfigureAwait(false)
            ?? throw DefinitionNotFound(applicationId, definitionType, definitionId);

        var result = await validation.ValidateStoredAsync(record, cancellationToken).ConfigureAwait(false);
        if (!result.Valid)
        {
            return Results.Json(result, statusCode: StatusCodes.Status422UnprocessableEntity);
        }

        ComputedDefinitionSnapshotBuildResult snapshot;
        try
        {
            snapshot = snapshotBuilder.Build(record);
        }
        catch (ComputedDefinitionSnapshotException exception)
        {
            throw DefinitionDomainException.Unprocessable(
                DiagnosticCode.ComputedFieldDefinitionInvalid,
                exception.Message);
        }

        var snapshotWrite = snapshot.Snapshot is { } snapshotJson
            ? new ComputedDefinitionSnapshotWriteRequest(
                snapshot.SnapshotId!.Value,
                ComputedDefinitionSnapshotBuilder.SnapshotSchemaVersion,
                snapshot.SnapshotHash!,
                snapshotJson)
            : null;

        var published = await definitions.PublishWithComputedSnapshotAsync(
            applicationId,
            definitionType,
            definitionId,
            record.Version,
            snapshotWrite,
            cancellationToken).ConfigureAwait(false);

        return Results.Ok(DefinitionResponse.From(published));
    }

    private static async Task<IResult> ListDefinitionVersionsAsync(
        string applicationId,
        string definitionType,
        string definitionId,
        IDefinitionRepository definitions,
        CancellationToken cancellationToken)
    {
        var versions = await definitions.ListVersionsAsync(applicationId, definitionType, definitionId, cancellationToken)
            .ConfigureAwait(false);
        if (versions.Count == 0)
        {
            throw DefinitionNotFound(applicationId, definitionType, definitionId);
        }

        return Results.Ok(versions.Select(DefinitionResponse.From).ToList());
    }

    private static async Task<IResult> GetDefinitionVersionAsync(
        string applicationId,
        string definitionType,
        string definitionId,
        int version,
        IDefinitionRepository definitions,
        CancellationToken cancellationToken)
    {
        if (version < 1)
        {
            throw DefinitionNotFound(applicationId, definitionType, definitionId);
        }

        var record = await definitions.GetAsync(applicationId, definitionType, definitionId, version, cancellationToken)
            .ConfigureAwait(false)
            ?? throw DefinitionNotFound(applicationId, definitionType, definitionId);

        return Results.Ok(DefinitionResponse.From(record));
    }

    private static int ParseIfMatchVersion(HttpRequest request)
    {
        var raw = request.Headers.IfMatch.ToString();
        if (string.IsNullOrWhiteSpace(raw))
        {
            throw DefinitionDomainException.PreconditionRequired(
                "The If-Match header is required and must identify the current version, for example \"version-1\" or \"1\".");
        }

        var value = raw.Trim();
        if (value.StartsWith("W/", StringComparison.OrdinalIgnoreCase))
        {
            value = value[2..].Trim();
        }

        if (value.Length >= 2 && value[0] == '"' && value[^1] == '"')
        {
            value = value[1..^1].Trim();
        }

        if (value.StartsWith("version-", StringComparison.OrdinalIgnoreCase))
        {
            value = value["version-".Length..];
        }

        if (!int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var version) || version < 1)
        {
            throw DefinitionDomainException.PreconditionRequired(
                $"The If-Match header '{raw}' is not a supported version precondition. Use \"version-<n>\" or \"<n>\".");
        }

        return version;
    }

    private static DefinitionDomainException DefinitionNotFound(
        string applicationId,
        string definitionType,
        string definitionId) =>
        DefinitionDomainException.NotFound(
            DiagnosticCode.DefinitionNotFound,
            $"Definition '{applicationId}/{definitionType}/{definitionId}' was not found.");

    private static string BuildDefinitionLocation(StoredDefinitionRecord record) =>
        $"{BasePath}/{Uri.EscapeDataString(record.ApplicationId)}/{Uri.EscapeDataString(record.DefinitionType)}/{Uri.EscapeDataString(record.DefinitionId)}";

    private static string? FirstNonEmpty(params string[] values)
    {
        foreach (var value in values)
        {
            if (!string.IsNullOrWhiteSpace(value))
            {
                return value.Trim();
            }
        }

        return null;
    }
}
