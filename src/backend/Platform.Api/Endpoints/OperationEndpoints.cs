using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using LowCodePlatform.Api.Auth;
using LowCodePlatform.Api.Middleware;
using LowCodePlatform.Operation.Application.Abstractions;
using LowCodePlatform.Operation.Application.Validation;
using LowCodePlatform.Operation.Application.Services;
using LowCodePlatform.Operation.Domain.Operations;
using LowCodePlatform.Operation.Contracts;

namespace LowCodePlatform.Api.Endpoints;

public sealed record RegisterOperationRequest(
    [property: JsonPropertyName("application_code")] string? ApplicationCode,
    [property: JsonPropertyName("definition")] JsonElement? Definition);

public sealed record ExecuteOperationRequest(
    [property: JsonPropertyName("operation_version")] int? OperationVersion,
    [property: JsonPropertyName("input")] JsonElement? Input,
    [property: JsonPropertyName("target_record_id")] Guid? TargetRecordId,
    [property: JsonPropertyName("idempotency_key")] string? IdempotencyKey,
    [property: JsonPropertyName("expected_version")] int? ExpectedVersion);

public sealed record OperationDefinitionResponse(
    [property: JsonPropertyName("operation_id")] string OperationId,
    [property: JsonPropertyName("application_code")] string ApplicationCode,
    [property: JsonPropertyName("version")] int Version,
    [property: JsonPropertyName("status")] string Status,
    [property: JsonPropertyName("schema_version")] string SchemaVersion,
    [property: JsonPropertyName("content_hash")] string ContentHash,
    [property: JsonPropertyName("definition")] OperationDefinitionDocument? Definition,
    [property: JsonPropertyName("created_at")] DateTimeOffset CreatedAt,
    [property: JsonPropertyName("published_at")] DateTimeOffset? PublishedAt)
{
    public static OperationDefinitionResponse From(OperationDefinitionRecord record, string applicationCode) => new(
        record.OperationId,
        applicationCode,
        record.Version,
        record.Status,
        record.SchemaVersion,
        record.ContentHash,
        record.Document,
        record.CreatedAt,
        record.PublishedAt);
}

public static class OperationEndpoints
{
    private const string ManagementBasePath = "/api/v1/management/operations";
    private const string RuntimeBasePath = "/api/v1/runtime/applications/{applicationCode}/operations";

    public static IEndpointRouteBuilder MapOperationEndpoints(this IEndpointRouteBuilder endpoints)
    {
        ArgumentNullException.ThrowIfNull(endpoints);

        var management = endpoints.MapGroup(ManagementBasePath).WithTags("Management - Operations")
            .RequireAuthorization(PlatformAdminPolicy.Name);

        management.MapPost("", RegisterOperationAsync)
            .WithName("RegisterOperation")
            .Produces<OperationDefinitionResponse>(StatusCodes.Status201Created)
            .Produces<ApiErrorResponse>(StatusCodes.Status400BadRequest)
            .Produces<ApiErrorResponse>(StatusCodes.Status401Unauthorized)
            .Produces<ApiErrorResponse>(StatusCodes.Status404NotFound)
            .Produces<ApiErrorResponse>(StatusCodes.Status409Conflict)
            .Produces<ApiErrorResponse>(StatusCodes.Status422UnprocessableEntity)
            .RequireAuthorization();

        management.MapPost("/{applicationCode}/{operationId}/publish", PublishOperationAsync)
            .WithName("PublishOperation")
            .Produces<OperationDefinitionResponse>(StatusCodes.Status200OK)
            .Produces<ApiErrorResponse>(StatusCodes.Status401Unauthorized)
            .Produces<ApiErrorResponse>(StatusCodes.Status404NotFound)
            .Produces<ApiErrorResponse>(StatusCodes.Status409Conflict)
            .Produces<ApiErrorResponse>(StatusCodes.Status422UnprocessableEntity)
            .RequireAuthorization();

        management.MapGet("/{applicationCode}/{operationId}", GetOperationAsync)
            .WithName("GetPublishedOperation")
            .Produces<OperationDefinitionResponse>(StatusCodes.Status200OK)
            .Produces<ApiErrorResponse>(StatusCodes.Status404NotFound)
            .RequireAuthorization();

        var runtime = endpoints.MapGroup(RuntimeBasePath).WithTags("Runtime - Operations");

        runtime.MapPost("/{operationId}/execute", ExecuteOperationAsync)
            .WithName("ExecuteOperation")
            .Produces<OperationExecutionResult>(StatusCodes.Status200OK)
            .Produces<ApiErrorResponse>(StatusCodes.Status400BadRequest)
            .Produces<ApiErrorResponse>(StatusCodes.Status401Unauthorized)
            .Produces<ApiErrorResponse>(StatusCodes.Status403Forbidden)
            .Produces<ApiErrorResponse>(StatusCodes.Status404NotFound)
            .Produces<ApiErrorResponse>(StatusCodes.Status409Conflict)
            .Produces<ApiErrorResponse>(StatusCodes.Status422UnprocessableEntity)
            .Produces<ApiErrorResponse>(StatusCodes.Status500InternalServerError)
            .RequireAuthorization();

        return endpoints;
    }

    private static async Task<IResult> RegisterOperationAsync(
        RegisterOperationRequest? request,
        HttpContext context,
        OperationDefinitionValidator validator,
        IOperationDefinitionRepository definitions,
        CancellationToken cancellationToken)
    {
        if (request is null
            || string.IsNullOrWhiteSpace(request.ApplicationCode)
            || request.Definition is not { } definitionElement
            || definitionElement.ValueKind != JsonValueKind.Object)
        {
            throw new OperationException(
                OperationErrorCodes.DefinitionInvalid,
                "application_code and definition are required.",
                400);
        }

        var applicationCode = request.ApplicationCode.Trim();
        var validated = validator.ValidateDocument(definitionElement);
        var operatorId = AdminIdentity.RequireOperatorId(context);
        var record = await definitions
            .RegisterDraftAsync(applicationCode, validated.Document, operatorId, cancellationToken)
            .ConfigureAwait(false);

        var location = $"{ManagementBasePath}/{Uri.EscapeDataString(applicationCode)}/{Uri.EscapeDataString(record.OperationId)}";
        return Results.Created(location, OperationDefinitionResponse.From(record, applicationCode));
    }

    private static async Task<IResult> PublishOperationAsync(
        string applicationCode,
        string operationId,
        HttpContext context,
        IOperationDefinitionRepository definitions,
        OperationSequenceDefinitionResolver sequenceResolver,
        CancellationToken cancellationToken)
    {
        var operatorId = AdminIdentity.RequireOperatorId(context);
        var current = await definitions.GetCurrentAsync(applicationCode, operationId, cancellationToken)
            .ConfigureAwait(false)
            ?? throw new OperationException(
                OperationErrorCodes.NotFound,
                $"Operation draft '{operationId}' was not found in application '{applicationCode}'.",
                404);

        if (current.Document is null)
            throw new OperationException(
                OperationErrorCodes.DefinitionInvalid,
                "The Operation draft document is missing.",
                422);

        var parsedDefinition = OperationDefinitionParser.Parse(current.Document);
        var binding = parsedDefinition.BusinessAction?.ActionBinding;
        if (string.Equals(binding?.Type, "operation_sequence", StringComparison.Ordinal))
        {
            try
            {
                await sequenceResolver.ResolveAsync(
                    applicationCode,
                    current.ApplicationDbId,
                    parsedDefinition,
                    binding!,
                    cancellationToken).ConfigureAwait(false);
            }
            catch (OperationSequenceDefinitionException exception)
            {
                throw new OperationException(
                    OperationErrorCodes.DefinitionInvalid,
                    $"The operation_sequence cannot be published: {exception.Message}",
                    422);
            }
        }

        var record = await definitions
            .PublishIfContentHashMatchesAsync(applicationCode, operationId, current.ContentHash, operatorId, cancellationToken)
            .ConfigureAwait(false);
        return Results.Ok(OperationDefinitionResponse.From(record, applicationCode));
    }

    private static async Task<IResult> GetOperationAsync(
        string applicationCode,
        string operationId,
        IOperationDefinitionRepository definitions,
        CancellationToken cancellationToken)
    {
        var record = await definitions
            .GetPublishedAsync(applicationCode, operationId, null, cancellationToken)
            .ConfigureAwait(false)
            ?? throw new OperationException(
                OperationErrorCodes.NotFound,
                $"Published operation '{operationId}' was not found in application '{applicationCode}'.",
                404);
        return Results.Ok(OperationDefinitionResponse.From(record, applicationCode));
    }

    private static async Task<IResult> ExecuteOperationAsync(
        string applicationCode,
        string operationId,
        ExecuteOperationRequest? request,
        HttpContext context,
        IOperationRuntime runtime,
        CancellationToken cancellationToken)
    {
        // Runtime endpoints reject the shared bootstrap Admin key and always derive the
        // principal from the server-side authenticated business principal.
        var principal = AdminIdentity.RequireBusinessPrincipalContext(context);
        if (request is null)
        {
            throw new OperationException(
                OperationErrorCodes.InputInvalid,
                "The operation execution request body is required.",
                400);
        }

        var expectedVersion = request.ExpectedVersion ?? ParseOptionalIfMatchVersion(context.Request);
        var input = request.Input is { } inputElement
                    && inputElement.ValueKind is not (JsonValueKind.Undefined or JsonValueKind.Null)
            ? inputElement.Clone()
            : EmptyObject();
        var correlationId = CorrelationId.GetOrCreate(context);
        var operationRequest = new OperationRequest
        {
            OperationId = operationId,
            OperationVersion = request.OperationVersion,
            Input = input,
            TargetRecordId = request.TargetRecordId,
            IdempotencyKey = request.IdempotencyKey,
            ExpectedVersion = expectedVersion
        };
        var result = await runtime
            .ExecuteAsync(
                new OperationExecuteCommand(applicationCode, operationRequest, principal, correlationId),
                cancellationToken)
            .ConfigureAwait(false);
        return Results.Ok(result);
    }

    private static int? ParseOptionalIfMatchVersion(HttpRequest request)
    {
        var raw = request.Headers.IfMatch.ToString();
        if (string.IsNullOrWhiteSpace(raw))
        {
            return null;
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

        if (!int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var version) || version < 1)
        {
            throw new OperationException(
                OperationErrorCodes.InputInvalid,
                $"The If-Match header '{raw}' is not a supported version precondition. Use a positive integer such as \"1\".",
                400);
        }

        return version;
    }

    private static JsonElement EmptyObject()
    {
        using var document = JsonDocument.Parse("{}");
        return document.RootElement.Clone();
    }
}
