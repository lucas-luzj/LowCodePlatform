using System.Globalization;
using System.Text.Json;
using LowCodePlatform.Api.Auth;
using LowCodePlatform.Api.Middleware;
using LowCodePlatform.Authorization.Application.Abstractions;
using LowCodePlatform.Authorization.Contracts;
using LowCodePlatform.BusinessData.Application.Abstractions;
using LowCodePlatform.BusinessData.Contracts;
using LowCodePlatform.Definition.Application.Abstractions;
using LowCodePlatform.Definition.Contracts;

namespace LowCodePlatform.Api.Endpoints;

public static class RuntimeRecordEndpoints
{
    private const string BasePath = "/api/v1/runtime/applications/{applicationCode}/entities/{entityCode}/records";
    private const string InvalidRequestCode = "INVALID_REQUEST";
    private static readonly JsonSerializerOptions RequestJsonOptions = new(JsonSerializerDefaults.General);

    public static IEndpointRouteBuilder MapRuntimeRecordEndpoints(this IEndpointRouteBuilder endpoints)
    {
        ArgumentNullException.ThrowIfNull(endpoints);

        var group = endpoints.MapGroup(BasePath).WithTags("Runtime - Records");

        group.MapPost("", CreateRecordAsync)
            .WithName("CreateBusinessRecord")
            .Produces<BusinessRecordResult>(StatusCodes.Status201Created)
            .Produces<ApiErrorResponse>(StatusCodes.Status400BadRequest)
            .Produces<ApiErrorResponse>(StatusCodes.Status401Unauthorized)
            .Produces<ApiErrorResponse>(StatusCodes.Status403Forbidden)
            .Produces<ApiErrorResponse>(StatusCodes.Status404NotFound)
            .Produces<ApiErrorResponse>(StatusCodes.Status409Conflict)
            .Produces<ApiErrorResponse>(StatusCodes.Status413PayloadTooLarge)
            .Produces<ApiErrorResponse>(StatusCodes.Status422UnprocessableEntity)
            .RequireAuthorization();

        group.MapGet("/{recordId:guid}", GetRecordAsync)
            .WithName("GetBusinessRecord")
            .Produces<BusinessRecordResult>(StatusCodes.Status200OK)
            .Produces<ApiErrorResponse>(StatusCodes.Status401Unauthorized)
            .Produces<ApiErrorResponse>(StatusCodes.Status404NotFound)
            .Produces<ApiErrorResponse>(StatusCodes.Status422UnprocessableEntity)
            .RequireAuthorization();

        group.MapPatch("/{recordId:guid}", UpdateRecordAsync)
            .WithName("UpdateBusinessRecord")
            .Produces<BusinessRecordResult>(StatusCodes.Status200OK)
            .Produces<ApiErrorResponse>(StatusCodes.Status400BadRequest)
            .Produces<ApiErrorResponse>(StatusCodes.Status401Unauthorized)
            .Produces<ApiErrorResponse>(StatusCodes.Status403Forbidden)
            .Produces<ApiErrorResponse>(StatusCodes.Status404NotFound)
            .Produces<ApiErrorResponse>(StatusCodes.Status409Conflict)
            .Produces<ApiErrorResponse>(StatusCodes.Status413PayloadTooLarge)
            .Produces<ApiErrorResponse>(StatusCodes.Status422UnprocessableEntity)
            .Produces<ApiErrorResponse>(StatusCodes.Status428PreconditionRequired)
            .RequireAuthorization();

        group.MapDelete("/{recordId:guid}", DeleteRecordAsync)
            .WithName("DeleteBusinessRecord")
            .Produces(StatusCodes.Status204NoContent)
            .Produces<ApiErrorResponse>(StatusCodes.Status401Unauthorized)
            .Produces<ApiErrorResponse>(StatusCodes.Status403Forbidden)
            .Produces<ApiErrorResponse>(StatusCodes.Status404NotFound)
            .Produces<ApiErrorResponse>(StatusCodes.Status409Conflict)
            .Produces<ApiErrorResponse>(StatusCodes.Status428PreconditionRequired)
            .RequireAuthorization();

        return endpoints;
    }

    private static async Task<IResult> CreateRecordAsync(
        string applicationCode,
        string entityCode,
        HttpContext context,
        IConfiguration configuration,
        IBusinessDataRuntime runtime,
        IApplicationRepository applications,
        IRecordIdentityResolver identityResolver,
        IApplicationAccessEvaluator applicationAccess,
        IAuthorizationPdp entityPdp,
        IRecordAuthorizationEvaluator recordAuthorization,
        IFieldAccessEvaluator fieldAccess,
        CancellationToken cancellationToken)
    {
        if (!LegacyWritePolicy.IsEnabled(configuration))
        {
            return LegacyWritePolicy.Disabled(context);
        }

        var body = await RuntimeApiSupport.ReadJsonBodyAsync(context, cancellationToken).ConfigureAwait(false);
        var request = body.Deserialize<CreateRecordRequest>(RequestJsonOptions);
        if (request is null || request.Data.ValueKind != JsonValueKind.Object)
        {
            throw BusinessDataException.BadRequest(
                InvalidRequestCode,
                "The request body must contain a 'data' JSON object.");
        }

        var authorized = await RuntimeApiSupport.AuthorizeAggregateCreateAsync(
            applicationCode,
            entityCode,
            request,
            context,
            applications,
            identityResolver,
            applicationAccess,
            entityPdp,
            recordAuthorization,
            cancellationToken).ConfigureAwait(false);

        var executionContext = RuntimeApiSupport.BuildExecutionContext(context);
        var result = await runtime.CreateAsync(
            new CreateRecordCommand(
                applicationCode,
                entityCode,
                request.Data,
                request.Children,
                executionContext),
            cancellationToken).ConfigureAwait(false);

        IReadOnlyDictionary<string, IReadOnlyList<BusinessRecordResult>>? projectedChildren = null;
        if (result.Children is not null)
        {
            var children = new Dictionary<string, IReadOnlyList<BusinessRecordResult>>(StringComparer.Ordinal);
            foreach (var (relationshipCode, records) in result.Children)
            {
                if (!authorized.ChildDecisions.TryGetValue(relationshipCode, out var childDecision))
                {
                    // The runtime may only persist child groups that were pre-authorized.
                    throw AuthorizationException.ResourceIndeterminate(
                        $"Authorization for aggregate relationship '{relationshipCode}' was not established.");
                }

                children[relationshipCode] = records
                    .Select(child => child with
                    {
                        Data = fieldAccess.ProjectReadableData(childDecision.FieldPolicies, child.Data)
                    })
                    .ToArray();
            }

            projectedChildren = children;
        }

        var safeResult = result with
        {
            Data = fieldAccess.ProjectReadableData(authorized.ParentDecision.FieldPolicies, result.Data),
            Children = projectedChildren
        };
        context.Response.Headers.ETag = RuntimeApiSupport.FormatETag(safeResult.Version);
        var location = RuntimeApiSupport.BuildRecordLocation(applicationCode, entityCode, safeResult.Id);
        return Results.Created(location, safeResult);
    }

    private static async Task<IResult> GetRecordAsync(
        string applicationCode,
        string entityCode,
        Guid recordId,
        HttpContext context,
        IBusinessDataRuntime runtime,
        IApplicationRepository applications,
        IRecordIdentityResolver identityResolver,
        IApplicationAccessEvaluator applicationAccess,
        IAuthorizationPdp entityPdp,
        IRecordAuthorizationEvaluator recordAuthorization,
        IFieldAccessEvaluator fieldAccess,
        CancellationToken cancellationToken)
    {
        var principal = AdminIdentity.RequireBusinessPrincipalContext(context);
        if (!principal.IsActive)
        {
            throw AuthorizationException.Unauthorized("The business principal is inactive.");
        }

        var application = await applications.GetByCodeAsync(applicationCode, cancellationToken).ConfigureAwait(false);
        if (application is null || !string.Equals(application.Status, "active", StringComparison.Ordinal))
        {
            throw BusinessDataException.NotFound(
                BusinessDataErrorCodes.ApplicationNotFound,
                $"Application '{applicationCode}' was not found.");
        }

        var applicationDecision = await applicationAccess.EvaluateAsync(
            principal,
            application.Id,
            application.ApplicationCode,
            cancellationToken).ConfigureAwait(false);
        if (!applicationDecision.Allowed)
        {
            if (string.Equals(applicationDecision.ReasonCode, AuthorizationErrorCodes.ServiceUnavailable, StringComparison.Ordinal))
            {
                throw AuthorizationException.ServiceUnavailable("Authorization service is temporarily unavailable.");
            }

            throw AuthorizationException.ApplicationAccessDenied("The principal is not authorized to access this application.");
        }

        var entity = await identityResolver.ResolvePublishedEntityAsync(
            applicationCode,
            entityCode,
            version: null,
            cancellationToken).ConfigureAwait(false);

        var entityDecision = await entityPdp.EvaluateAsync(
            new AuthorizationRequest(
                principal,
                entity.ApplicationDbId,
                entity.ApplicationCode,
                entity.EntityCode,
                "read"),
            cancellationToken).ConfigureAwait(false);
        if (entityDecision.Decision != AuthorizationDecisionType.Permit)
        {
            if (entityDecision.Decision == AuthorizationDecisionType.Indeterminate)
            {
                throw AuthorizationException.ResourceIndeterminate("Entity authorization could not be determined.");
            }

            throw AuthorizationException.Forbidden(
                AuthorizationErrorCodes.Forbidden,
                "The principal is not authorized to read this entity.");
        }

        // Resolve application and entity authorization before loading the record so
        // callers without either permission cannot probe record existence.
        var executionContext = RuntimeApiSupport.BuildExecutionContext(context);
        var result = await runtime.GetAsync(
            new GetRecordQuery(applicationCode, entityCode, recordId, executionContext),
            cancellationToken).ConfigureAwait(false);

        var recordDecision = recordAuthorization.Evaluate(
            new RecordAuthorizationContext(
                principal,
                entityDecision,
                new RecordAuthorizationResource(
                    result.Id,
                    result.System.OwnerDepartmentId,
                    result.System.OwnerUserId,
                    result.System.CreatedBy)));
        if (!recordDecision.Allowed)
        {
            throw AuthorizationException.Forbidden(
                recordDecision.DenyCode ?? AuthorizationErrorCodes.Forbidden,
                recordDecision.DenyMessage ?? "The principal is not authorized to read this record.");
        }

        var safeResult = result with
        {
            Data = fieldAccess.ProjectReadableData(entityDecision.FieldPolicies, result.Data)
        };

        context.Response.Headers.ETag = RuntimeApiSupport.FormatETag(safeResult.Version);
        return Results.Ok(safeResult);
    }

    private static async Task<IResult> UpdateRecordAsync(
        string applicationCode,
        string entityCode,
        Guid recordId,
        HttpContext context,
        IConfiguration configuration,
        IBusinessDataRuntime runtime,
        IApplicationRepository applications,
        IRecordIdentityResolver identityResolver,
        IApplicationAccessEvaluator applicationAccess,
        IAuthorizationPdp entityPdp,
        IRecordAuthorizationEvaluator recordAuthorization,
        IFieldAccessEvaluator fieldAccess,
        CancellationToken cancellationToken)
    {
        if (!LegacyWritePolicy.IsEnabled(configuration))
        {
            return LegacyWritePolicy.Disabled(context);
        }

        var expectedVersion = RuntimeApiSupport.ParseIfMatchVersion(context.Request);

        var body = await RuntimeApiSupport.ReadJsonBodyAsync(context, cancellationToken).ConfigureAwait(false);
        var request = body.Deserialize<UpdateRecordRequest>(RequestJsonOptions);
        if (request is null || request.Data.ValueKind != JsonValueKind.Object)
        {
            throw BusinessDataException.BadRequest(
                InvalidRequestCode,
                "The request body must contain a 'data' JSON object.");
        }

        var authorized = await RuntimeApiSupport.AuthorizeEntityWriteAsync(
            applicationCode,
            entityCode,
            "update",
            context,
            applications,
            identityResolver,
            applicationAccess,
            entityPdp,
            cancellationToken).ConfigureAwait(false);
        var executionContext = RuntimeApiSupport.BuildExecutionContext(context);
        var existing = await runtime.GetAsync(
            new GetRecordQuery(applicationCode, entityCode, recordId, executionContext),
            cancellationToken).ConfigureAwait(false);
        RuntimeApiSupport.EnsureRecordWriteAccess(
            recordAuthorization,
            authorized.Principal,
            authorized.Decision,
            new RecordAuthorizationResource(
                existing.Id,
                existing.System.OwnerDepartmentId,
                existing.System.OwnerUserId,
                existing.System.CreatedBy),
            request.Data.EnumerateObject().Select(property => property.Name).ToArray());

        var result = await runtime.UpdateAsync(
            new UpdateRecordCommand(
                applicationCode,
                entityCode,
                recordId,
                expectedVersion,
                request.Data,
                executionContext),
            cancellationToken).ConfigureAwait(false);

        var safeResult = result with
        {
            Data = fieldAccess.ProjectReadableData(authorized.Decision.FieldPolicies, result.Data)
        };
        context.Response.Headers.ETag = RuntimeApiSupport.FormatETag(safeResult.Version);
        return Results.Ok(safeResult);
    }

    private static async Task<IResult> DeleteRecordAsync(
        string applicationCode,
        string entityCode,
        Guid recordId,
        HttpContext context,
        IConfiguration configuration,
        IBusinessDataRuntime runtime,
        IApplicationRepository applications,
        IRecordIdentityResolver identityResolver,
        IApplicationAccessEvaluator applicationAccess,
        IAuthorizationPdp entityPdp,
        IRecordAuthorizationEvaluator recordAuthorization,
        CancellationToken cancellationToken)
    {
        if (!LegacyWritePolicy.IsEnabled(configuration))
        {
            return LegacyWritePolicy.Disabled(context);
        }

        var expectedVersion = RuntimeApiSupport.ParseIfMatchVersion(context.Request);
        var authorized = await RuntimeApiSupport.AuthorizeEntityWriteAsync(
            applicationCode,
            entityCode,
            "delete",
            context,
            applications,
            identityResolver,
            applicationAccess,
            entityPdp,
            cancellationToken).ConfigureAwait(false);
        var executionContext = RuntimeApiSupport.BuildExecutionContext(context);
        var existing = await runtime.GetAsync(
            new GetRecordQuery(applicationCode, entityCode, recordId, executionContext),
            cancellationToken).ConfigureAwait(false);
        RuntimeApiSupport.EnsureRecordWriteAccess(
            recordAuthorization,
            authorized.Principal,
            authorized.Decision,
            new RecordAuthorizationResource(
                existing.Id,
                existing.System.OwnerDepartmentId,
                existing.System.OwnerUserId,
                existing.System.CreatedBy),
            fieldsToWrite: null);

        await runtime.DeleteAsync(
            new DeleteRecordCommand(
                applicationCode,
                entityCode,
                recordId,
                expectedVersion,
                executionContext),
            cancellationToken).ConfigureAwait(false);

        return Results.NoContent();
    }
}

/// <summary>
/// Shared HTTP helpers for runtime endpoints: bounded body reading, If-Match parsing and
/// server-side execution context construction. Client-supplied identity headers are never read.
/// </summary>
internal static class RuntimeApiSupport
{
    private const string InvalidRequestCode = "INVALID_REQUEST";

    public static async Task<(
        PrincipalContext Principal,
        AuthorizationDecision ParentDecision,
        IReadOnlyDictionary<string, AuthorizationDecision> ChildDecisions)>
        AuthorizeAggregateCreateAsync(
            string applicationCode,
            string entityCode,
            CreateRecordRequest request,
            HttpContext context,
            IApplicationRepository applications,
            IRecordIdentityResolver identityResolver,
            IApplicationAccessEvaluator applicationAccess,
            IAuthorizationPdp entityPdp,
            IRecordAuthorizationEvaluator recordAuthorization,
            CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var parent = await AuthorizeEntityWriteAsync(
            applicationCode,
            entityCode,
            "create",
            context,
            applications,
            identityResolver,
            applicationAccess,
            entityPdp,
            cancellationToken).ConfigureAwait(false);

        EnsureRecordWriteAccess(
            recordAuthorization,
            parent.Principal,
            parent.Decision,
            new RecordAuthorizationResource(
                Guid.NewGuid(),
                parent.Principal.ActiveDepartmentId,
                parent.Principal.PrincipalId,
                parent.Principal.PrincipalId),
            request.Data.EnumerateObject().Select(property => property.Name).ToArray());

        var childDecisions = new Dictionary<string, AuthorizationDecision>(StringComparer.Ordinal);
        if (request.Children is not null)
        {
            foreach (var (relationshipCode, childItems) in request.Children)
            {
                // Resolve only after independent application access has been granted. The
                // relationship resolver also enforces published-definition and application scope.
                var relationship = await identityResolver.ResolvePublishedRelationshipAsync(
                    applicationCode,
                    relationshipCode,
                    cancellationToken).ConfigureAwait(false);

                var child = await AuthorizeEntityWriteAsync(
                    applicationCode,
                    relationship.TargetEntityCode,
                    "create",
                    context,
                    applications,
                    identityResolver,
                    applicationAccess,
                    entityPdp,
                    cancellationToken).ConfigureAwait(false);

                foreach (var childItem in childItems)
                {
                    // Invalid JSON shapes are rejected by BusinessDataRuntime's validation
                    // before persistence. For object payloads, authorize every client-supplied
                    // field. The relationship FK is injected server-side and is not client input.
                    var fieldsToWrite = childItem.ValueKind == JsonValueKind.Object
                        ? childItem.EnumerateObject().Select(property => property.Name).ToArray()
                        : Array.Empty<string>();

                    EnsureRecordWriteAccess(
                        recordAuthorization,
                        child.Principal,
                        child.Decision,
                        new RecordAuthorizationResource(
                            Guid.NewGuid(),
                            child.Principal.ActiveDepartmentId,
                            child.Principal.PrincipalId,
                            child.Principal.PrincipalId),
                        fieldsToWrite);
                }

                childDecisions[relationshipCode] = child.Decision;
            }
        }

        return (parent.Principal, parent.Decision, childDecisions);
    }

    public static async Task<(PrincipalContext Principal, ApplicationRecord Application)>
        AuthorizeApplicationAccessAsync(
            string applicationCode,
            HttpContext context,
            IApplicationRepository applications,
            IApplicationAccessEvaluator applicationAccess,
            CancellationToken cancellationToken)
    {
        var principal = AdminIdentity.RequireBusinessPrincipalContext(context);
        var application = await applications.GetByCodeAsync(applicationCode, cancellationToken).ConfigureAwait(false);
        if (application is null || !string.Equals(application.Status, "active", StringComparison.Ordinal))
        {
            throw BusinessDataException.NotFound(
                BusinessDataErrorCodes.ApplicationNotFound,
                $"Application '{applicationCode}' was not found.");
        }

        var appDecision = await applicationAccess.EvaluateAsync(
            principal,
            application.Id,
            application.ApplicationCode,
            cancellationToken).ConfigureAwait(false);
        if (!appDecision.Allowed)
        {
            if (string.Equals(appDecision.ReasonCode, AuthorizationErrorCodes.ServiceUnavailable, StringComparison.Ordinal))
            {
                throw AuthorizationException.ServiceUnavailable("Authorization service is temporarily unavailable.");
            }

            throw AuthorizationException.ApplicationAccessDenied(
                "The principal is not authorized to access this application.");
        }

        return (principal, application);
    }

    public static async Task<(PrincipalContext Principal, ResolvedEntityDefinition Entity, AuthorizationDecision Decision)>
        AuthorizeEntityWriteAsync(
            string applicationCode,
            string entityCode,
            string action,
            HttpContext context,
            IApplicationRepository applications,
            IRecordIdentityResolver identityResolver,
            IApplicationAccessEvaluator applicationAccess,
            IAuthorizationPdp entityPdp,
            CancellationToken cancellationToken)
    {
        var (principal, _) = await AuthorizeApplicationAccessAsync(
            applicationCode,
            context,
            applications,
            applicationAccess,
            cancellationToken).ConfigureAwait(false);
        var entity = await identityResolver.ResolvePublishedEntityAsync(
            applicationCode,
            entityCode,
            version: null,
            cancellationToken).ConfigureAwait(false);
        var decision = await entityPdp.EvaluateAsync(
            new AuthorizationRequest(
                principal,
                entity.ApplicationDbId,
                entity.ApplicationCode,
                entity.EntityCode,
                action),
            cancellationToken).ConfigureAwait(false);
        if (decision.Decision == AuthorizationDecisionType.Indeterminate)
        {
            throw AuthorizationException.ResourceIndeterminate(
                "Entity authorization could not be determined.");
        }

        if (decision.Decision != AuthorizationDecisionType.Permit)
        {
            throw AuthorizationException.Forbidden(
                AuthorizationErrorCodes.Forbidden,
                $"The principal is not authorized to {action} this entity.");
        }

        return (principal, entity, decision);
    }

    public static void EnsureRecordWriteAccess(
        IRecordAuthorizationEvaluator evaluator,
        PrincipalContext principal,
        AuthorizationDecision decision,
        RecordAuthorizationResource record,
        IReadOnlyCollection<string>? fieldsToWrite)
    {
        var result = evaluator.Evaluate(new RecordAuthorizationContext(
            principal,
            decision,
            record,
            fieldsToWrite));
        if (!result.Allowed)
        {
            throw AuthorizationException.Forbidden(
                result.DenyCode ?? AuthorizationErrorCodes.Forbidden,
                result.DenyMessage ?? "The principal is not authorized to write this record.");
        }
    }

    public static async Task<JsonElement> ReadJsonBodyAsync(HttpContext context, CancellationToken cancellationToken)
    {
        var maxBytes = BusinessDataContractConstants.MaxRequestBytes;
        if (context.Request.ContentLength > maxBytes)
        {
            throw BusinessDataException.PayloadTooLarge(
                $"The request body exceeds the maximum allowed size of {maxBytes} bytes.");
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
                throw BusinessDataException.PayloadTooLarge(
                    $"The request body exceeds the maximum allowed size of {maxBytes} bytes.");
            }

            buffer.Write(chunk, 0, read);
        }

        if (buffer.Length == 0)
        {
            throw BusinessDataException.BadRequest(InvalidRequestCode, "The request body is required.");
        }

        buffer.Position = 0;
        using var document = await JsonDocument.ParseAsync(buffer, cancellationToken: cancellationToken)
            .ConfigureAwait(false);
        return document.RootElement.Clone();
    }

    public static long ParseIfMatchVersion(HttpRequest request)
    {
        var raw = request.Headers.IfMatch.ToString();
        if (string.IsNullOrWhiteSpace(raw))
        {
            throw BusinessDataException.PreconditionRequired(
                "The If-Match header is required and must identify the current version, for example \"1\" or 1.");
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

        if (!long.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var version) || version < 1)
        {
            throw BusinessDataException.PreconditionRequired(
                $"The If-Match header '{raw}' is not a supported version precondition. Use a positive integer such as \"1\" or 1.");
        }

        return version;
    }

    public static BusinessExecutionContext BuildExecutionContext(HttpContext context)
    {
        // Principal, initiator and active department always come from the server-side
        // authenticated business principal (never from client-supplied headers or body).
        var principal = AdminIdentity.RequireBusinessPrincipalContext(context);
        return new BusinessExecutionContext
        {
            ExecutionId = Guid.NewGuid(),
            PrincipalId = principal.PrincipalId,
            InitiatorId = principal.PrincipalId,
            CurrentDepartmentId = principal.ActiveDepartmentId,
            Source = "api",
            CorrelationId = CorrelationId.GetOrCreate(context),
            ApplicationReleaseId = string.Empty
        };
    }

    public static string FormatETag(long version) =>
        "\"" + version.ToString(CultureInfo.InvariantCulture) + "\"";

    public static string BuildRecordLocation(string applicationCode, string entityCode, Guid recordId) =>
        $"/api/v1/runtime/applications/{Uri.EscapeDataString(applicationCode)}/entities/{Uri.EscapeDataString(entityCode)}/records/{recordId:D}";
}
