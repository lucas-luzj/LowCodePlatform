using System.Text.Json;
using LowCodePlatform.Api.Auth;
using LowCodePlatform.Api.Middleware;
using LowCodePlatform.Authorization.Application.Abstractions;
using LowCodePlatform.Authorization.Contracts;
using LowCodePlatform.BusinessData.Application.Abstractions;
using LowCodePlatform.BusinessData.Contracts;
using LowCodePlatform.Definition.Application.Abstractions;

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

        await RuntimeApiSupport.AuthorizeApplicationAccessAsync(
            applicationCode,
            context,
            applications,
            applicationAccess,
            cancellationToken).ConfigureAwait(false);
        var relationship = await identityResolver.ResolvePublishedRelationshipAsync(
            applicationCode,
            relationshipCode,
            cancellationToken).ConfigureAwait(false);
        if (!string.Equals(relationship.RelationshipType, "many_to_many", StringComparison.Ordinal))
        {
            // Match BusinessDataRuntime's relationship-kind contract before probing either
            // endpoint record. Unsupported cardinality is a definition error, not a record lookup.
            throw BusinessDataException.Unprocessable(
                BusinessDataErrorCodes.RelationshipCardinalityViolation,
                $"Relationship '{relationshipCode}' does not support direct link mutations.");
        }

        var sourceAuth = await RuntimeApiSupport.AuthorizeEntityWriteAsync(
            applicationCode,
            relationship.SourceEntityCode,
            "update",
            context,
            applications,
            identityResolver,
            applicationAccess,
            entityPdp,
            cancellationToken).ConfigureAwait(false);
        var targetAuth = await RuntimeApiSupport.AuthorizeEntityWriteAsync(
            applicationCode,
            relationship.TargetEntityCode,
            "update",
            context,
            applications,
            identityResolver,
            applicationAccess,
            entityPdp,
            cancellationToken).ConfigureAwait(false);
        var executionContext = RuntimeApiSupport.BuildExecutionContext(context);
        var sourceRecord = await runtime.GetAsync(
            new GetRecordQuery(applicationCode, relationship.SourceEntityCode, request.SourceRecordId, executionContext),
            cancellationToken).ConfigureAwait(false);
        var targetRecord = await runtime.GetAsync(
            new GetRecordQuery(applicationCode, relationship.TargetEntityCode, request.TargetRecordId, executionContext),
            cancellationToken).ConfigureAwait(false);
        RuntimeApiSupport.EnsureRecordWriteAccess(
            recordAuthorization,
            sourceAuth.Principal,
            sourceAuth.Decision,
            new RecordAuthorizationResource(
                sourceRecord.Id,
                sourceRecord.System.OwnerDepartmentId,
                sourceRecord.System.OwnerUserId,
                sourceRecord.System.CreatedBy),
            fieldsToWrite: null);
        RuntimeApiSupport.EnsureRecordWriteAccess(
            recordAuthorization,
            targetAuth.Principal,
            targetAuth.Decision,
            new RecordAuthorizationResource(
                targetRecord.Id,
                targetRecord.System.OwnerDepartmentId,
                targetRecord.System.OwnerUserId,
                targetRecord.System.CreatedBy),
            fieldsToWrite: null);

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
        IApplicationRepository applications,
        IRecordIdentityResolver identityResolver,
        IApplicationAccessEvaluator applicationAccess,
        IAuthorizationPdp entityPdp,
        IRecordAuthorizationEvaluator recordAuthorization,
        CancellationToken cancellationToken)
    {
        var principal = AdminIdentity.RequireBusinessPrincipalContext(context);
        if (!principal.IsActive)
        {
            throw AuthorizationException.Unauthorized("The business principal is inactive.");
        }

        var sourceRecordId = RequireGuidQuery(context.Request, "source_record_id");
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

        // Do not resolve or disclose relationship definitions until the caller has
        // passed the independent application.access check.
        var executionContext = RuntimeApiSupport.BuildExecutionContext(context);
        var relationship = await identityResolver.ResolvePublishedRelationshipAsync(
            applicationCode,
            relationshipCode,
            cancellationToken).ConfigureAwait(false);

        var sourceEntity = await identityResolver.ResolvePublishedEntityAsync(
            applicationCode,
            relationship.SourceEntityCode,
            version: null,
            cancellationToken).ConfigureAwait(false);
        var targetEntity = await identityResolver.ResolvePublishedEntityAsync(
            applicationCode,
            relationship.TargetEntityCode,
            version: null,
            cancellationToken).ConfigureAwait(false);

        var sourceDecision = await entityPdp.EvaluateAsync(
            new AuthorizationRequest(principal, sourceEntity.ApplicationDbId, sourceEntity.ApplicationCode, sourceEntity.EntityCode, "read"),
            cancellationToken).ConfigureAwait(false);
        var targetDecision = await entityPdp.EvaluateAsync(
            new AuthorizationRequest(principal, targetEntity.ApplicationDbId, targetEntity.ApplicationCode, targetEntity.EntityCode, "read"),
            cancellationToken).ConfigureAwait(false);
        EnsureEntityReadPermitted(sourceDecision);
        EnsureEntityReadPermitted(targetDecision);

        var sourceRecord = await runtime.GetAsync(
            new GetRecordQuery(applicationCode, relationship.SourceEntityCode, sourceRecordId, executionContext),
            cancellationToken).ConfigureAwait(false);
        EnsureRecordScope(recordAuthorization, principal, sourceDecision, sourceRecord);

        var relations = await runtime.ListRelationsAsync(
            new ListRelationsQuery(applicationCode, relationshipCode, sourceRecordId, executionContext),
            cancellationToken).ConfigureAwait(false);

        var visible = new List<RecordRelationResult>(relations.Count);
        foreach (var relation in relations)
        {
            var targetRecord = await runtime.GetAsync(
                new GetRecordQuery(applicationCode, relationship.TargetEntityCode, relation.TargetRecordId, executionContext),
                cancellationToken).ConfigureAwait(false);
            if (IsRecordInScope(recordAuthorization, principal, targetDecision, targetRecord))
            {
                visible.Add(relation);
            }
        }

        return Results.Ok(visible);
    }

    private static void EnsureEntityReadPermitted(AuthorizationDecision decision)
    {
        if (decision.Decision == AuthorizationDecisionType.Permit)
        {
            return;
        }

        if (decision.Decision == AuthorizationDecisionType.Indeterminate)
        {
            throw AuthorizationException.ResourceIndeterminate("Entity authorization could not be determined.");
        }

        throw AuthorizationException.Forbidden(
            AuthorizationErrorCodes.Forbidden,
            "The principal is not authorized to read this relationship.");
    }

    private static void EnsureRecordScope(
        IRecordAuthorizationEvaluator evaluator,
        PrincipalContext principal,
        AuthorizationDecision decision,
        BusinessRecordResult record)
    {
        if (!IsRecordInScope(evaluator, principal, decision, record))
        {
            throw AuthorizationException.Forbidden(
                AuthorizationErrorCodes.Forbidden,
                "The source record is outside the permitted record scope.");
        }
    }

    private static bool IsRecordInScope(
        IRecordAuthorizationEvaluator evaluator,
        PrincipalContext principal,
        AuthorizationDecision decision,
        BusinessRecordResult record) =>
        evaluator.Evaluate(new RecordAuthorizationContext(
            principal,
            decision,
            new RecordAuthorizationResource(
                record.Id,
                record.System.OwnerDepartmentId,
                record.System.OwnerUserId,
                record.System.CreatedBy))).Allowed;

    private static async Task<IResult> DeleteRelationAsync(
        string applicationCode,
        string relationshipCode,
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

        var sourceRecordId = RequireGuidQuery(context.Request, "source_record_id");
        var targetRecordId = RequireGuidQuery(context.Request, "target_record_id");
        await RuntimeApiSupport.AuthorizeApplicationAccessAsync(
            applicationCode,
            context,
            applications,
            applicationAccess,
            cancellationToken).ConfigureAwait(false);
        var relationship = await identityResolver.ResolvePublishedRelationshipAsync(
            applicationCode,
            relationshipCode,
            cancellationToken).ConfigureAwait(false);
        if (!string.Equals(relationship.RelationshipType, "many_to_many", StringComparison.Ordinal))
        {
            // Match BusinessDataRuntime's relationship-kind contract before probing either
            // endpoint record. Unsupported cardinality is a definition error, not a record lookup.
            throw BusinessDataException.Unprocessable(
                BusinessDataErrorCodes.RelationshipCardinalityViolation,
                $"Relationship '{relationshipCode}' does not support direct link mutations.");
        }

        var sourceAuth = await RuntimeApiSupport.AuthorizeEntityWriteAsync(
            applicationCode,
            relationship.SourceEntityCode,
            "update",
            context,
            applications,
            identityResolver,
            applicationAccess,
            entityPdp,
            cancellationToken).ConfigureAwait(false);
        var targetAuth = await RuntimeApiSupport.AuthorizeEntityWriteAsync(
            applicationCode,
            relationship.TargetEntityCode,
            "update",
            context,
            applications,
            identityResolver,
            applicationAccess,
            entityPdp,
            cancellationToken).ConfigureAwait(false);
        var executionContext = RuntimeApiSupport.BuildExecutionContext(context);
        var sourceRecord = await runtime.GetAsync(
            new GetRecordQuery(applicationCode, relationship.SourceEntityCode, sourceRecordId, executionContext),
            cancellationToken).ConfigureAwait(false);
        var targetRecord = await runtime.GetAsync(
            new GetRecordQuery(applicationCode, relationship.TargetEntityCode, targetRecordId, executionContext),
            cancellationToken).ConfigureAwait(false);
        RuntimeApiSupport.EnsureRecordWriteAccess(
            recordAuthorization,
            sourceAuth.Principal,
            sourceAuth.Decision,
            new RecordAuthorizationResource(
                sourceRecord.Id,
                sourceRecord.System.OwnerDepartmentId,
                sourceRecord.System.OwnerUserId,
                sourceRecord.System.CreatedBy),
            fieldsToWrite: null);
        RuntimeApiSupport.EnsureRecordWriteAccess(
            recordAuthorization,
            targetAuth.Principal,
            targetAuth.Decision,
            new RecordAuthorizationResource(
                targetRecord.Id,
                targetRecord.System.OwnerDepartmentId,
                targetRecord.System.OwnerUserId,
                targetRecord.System.CreatedBy),
            fieldsToWrite: null);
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
