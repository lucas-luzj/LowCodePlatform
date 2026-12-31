using System.Text.Json.Serialization;
using LowCodePlatform.Api.Auth;
using LowCodePlatform.Api.Middleware;
using LowCodePlatform.Authorization.Application.Abstractions;
using LowCodePlatform.Authorization.Contracts;
using LowCodePlatform.Definition.Application.Abstractions;
using LowCodePlatform.Definition.Contracts;

namespace LowCodePlatform.Api.Endpoints;

public sealed record CreateResourcePolicyRequest(
    [property: JsonPropertyName("resource_type")] string? ResourceType,
    [property: JsonPropertyName("resource_id")] string? ResourceId,
    [property: JsonPropertyName("action")] string? Action,
    [property: JsonPropertyName("effect")] string? Effect,
    [property: JsonPropertyName("subject_type")] string? SubjectType,
    [property: JsonPropertyName("subject_id")] string? SubjectId,
    [property: JsonPropertyName("department_scope")] string? DepartmentScope,
    [property: JsonPropertyName("department_id")] Guid? DepartmentId,
    [property: JsonPropertyName("expected_revision")] long? ExpectedRevision);

public sealed record UpdateResourcePolicyRequest(
    [property: JsonPropertyName("effect")] string? Effect,
    [property: JsonPropertyName("department_scope")] string? DepartmentScope,
    [property: JsonPropertyName("department_id")] Guid? DepartmentId,
    [property: JsonPropertyName("status")] string? Status,
    [property: JsonPropertyName("expected_revision")] long? ExpectedRevision);

public sealed record RevokeResourcePolicyRequest(
    [property: JsonPropertyName("expected_revision")] long? ExpectedRevision);

public sealed record ResourcePolicyDto(
    [property: JsonPropertyName("policy_id")] Guid PolicyId,
    [property: JsonPropertyName("application_id")] Guid ApplicationId,
    [property: JsonPropertyName("resource_type")] string ResourceType,
    [property: JsonPropertyName("resource_id")] string ResourceId,
    [property: JsonPropertyName("action")] string Action,
    [property: JsonPropertyName("effect")] string Effect,
    [property: JsonPropertyName("subject_type")] string SubjectType,
    [property: JsonPropertyName("subject_id")] string SubjectId,
    [property: JsonPropertyName("department_scope")] string DepartmentScope,
    [property: JsonPropertyName("department_id")] Guid? DepartmentId,
    [property: JsonPropertyName("status")] string Status,
    [property: JsonPropertyName("created_at")] DateTimeOffset CreatedAt,
    [property: JsonPropertyName("created_by")] Guid? CreatedBy,
    [property: JsonPropertyName("updated_at")] DateTimeOffset UpdatedAt,
    [property: JsonPropertyName("updated_by")] Guid? UpdatedBy)
{
    public static ResourcePolicyDto From(ResourcePolicy policy) => new(
        policy.Id,
        policy.ApplicationId,
        policy.ResourceType,
        policy.ResourceId,
        policy.Action,
        policy.Effect,
        policy.SubjectType,
        policy.SubjectId,
        policy.DepartmentScope,
        policy.DepartmentId,
        policy.Status,
        policy.CreatedAt,
        policy.CreatedBy,
        policy.UpdatedAt,
        policy.UpdatedBy);
}

public sealed record ResourcePolicyListResponse(
    [property: JsonPropertyName("application_id")] Guid ApplicationId,
    [property: JsonPropertyName("revision")] long Revision,
    [property: JsonPropertyName("policies")] IReadOnlyList<ResourcePolicyDto> Policies);

public sealed record ResourcePolicyMutationResponse(
    [property: JsonPropertyName("policy")] ResourcePolicyDto Policy,
    [property: JsonPropertyName("revision")] long Revision);

/// <summary>
/// Management endpoints for Phase 1 unified resource authorization policies (A3-RESOURCE-AUTH-SPEC-001 §14).
/// Hard deletes are intentionally omitted per §6.4; policies are revoked with optimistic concurrency.
/// </summary>
public static class ResourcePolicyEndpoints
{
    private const string BasePath = "/api/v1/management/applications/{applicationCode}/resource-policies";

    public static IEndpointRouteBuilder MapResourcePolicyEndpoints(this IEndpointRouteBuilder endpoints)
    {
        ArgumentNullException.ThrowIfNull(endpoints);

        var group = endpoints.MapGroup(BasePath)
            .WithTags("Management - Resource Policies")
            .RequireAuthorization(PlatformAdminPolicy.Name);

        group.MapGet("", ListResourcePoliciesAsync)
            .WithName("ListResourcePolicies")
            .Produces<ResourcePolicyListResponse>(StatusCodes.Status200OK)
            .Produces<ApiErrorResponse>(StatusCodes.Status400BadRequest)
            .Produces<ApiErrorResponse>(StatusCodes.Status401Unauthorized)
            .Produces<ApiErrorResponse>(StatusCodes.Status403Forbidden)
            .Produces<ApiErrorResponse>(StatusCodes.Status404NotFound)
            .Produces<ApiErrorResponse>(StatusCodes.Status422UnprocessableEntity)
            .RequireAuthorization();

        group.MapPost("", CreateResourcePolicyAsync)
            .WithName("CreateResourcePolicy")
            .Produces<ResourcePolicyMutationResponse>(StatusCodes.Status201Created)
            .Produces<ApiErrorResponse>(StatusCodes.Status400BadRequest)
            .Produces<ApiErrorResponse>(StatusCodes.Status401Unauthorized)
            .Produces<ApiErrorResponse>(StatusCodes.Status403Forbidden)
            .Produces<ApiErrorResponse>(StatusCodes.Status404NotFound)
            .Produces<ApiErrorResponse>(StatusCodes.Status409Conflict)
            .Produces<ApiErrorResponse>(StatusCodes.Status422UnprocessableEntity)
            .RequireAuthorization();

        group.MapPut("/{policyId:guid}", UpdateResourcePolicyAsync)
            .WithName("UpdateResourcePolicy")
            .Produces<ResourcePolicyMutationResponse>(StatusCodes.Status200OK)
            .Produces<ApiErrorResponse>(StatusCodes.Status400BadRequest)
            .Produces<ApiErrorResponse>(StatusCodes.Status401Unauthorized)
            .Produces<ApiErrorResponse>(StatusCodes.Status403Forbidden)
            .Produces<ApiErrorResponse>(StatusCodes.Status404NotFound)
            .Produces<ApiErrorResponse>(StatusCodes.Status409Conflict)
            .Produces<ApiErrorResponse>(StatusCodes.Status422UnprocessableEntity)
            .RequireAuthorization();

        group.MapPost("/{policyId:guid}/revoke", RevokeResourcePolicyAsync)
            .WithName("RevokeResourcePolicy")
            .Produces<ResourcePolicyMutationResponse>(StatusCodes.Status200OK)
            .Produces<ApiErrorResponse>(StatusCodes.Status400BadRequest)
            .Produces<ApiErrorResponse>(StatusCodes.Status401Unauthorized)
            .Produces<ApiErrorResponse>(StatusCodes.Status403Forbidden)
            .Produces<ApiErrorResponse>(StatusCodes.Status404NotFound)
            .Produces<ApiErrorResponse>(StatusCodes.Status409Conflict)
            .Produces<ApiErrorResponse>(StatusCodes.Status422UnprocessableEntity)
            .RequireAuthorization();

        return endpoints;
    }

    private static async Task<IResult> ListResourcePoliciesAsync(
        string applicationCode,
        HttpContext context,
        IApplicationRepository applications,
        IResourcePolicyManagementService policyService,
        CancellationToken cancellationToken)
    {
        AdminIdentity.RequireAdminOperatorId(context);

        var application = await ResolveApplicationAsync(applicationCode, applications, cancellationToken)
            .ConfigureAwait(false);

        var query = context.Request.Query;
        var resourceType = GetOptionalQueryValue(query, "resource_type");
        var resourceId = GetOptionalQueryValue(query, "resource_id");
        var status = GetOptionalQueryValue(query, "status");

        var result = await policyService
            .ListPoliciesAsync(application.Id, resourceType, resourceId, status, cancellationToken)
            .ConfigureAwait(false);

        return Results.Ok(new ResourcePolicyListResponse(
            result.ApplicationId,
            result.Revision,
            result.Policies.Select(ResourcePolicyDto.From).ToList()));
    }

    private static async Task<IResult> CreateResourcePolicyAsync(
        string applicationCode,
        CreateResourcePolicyRequest? request,
        HttpContext context,
        IApplicationRepository applications,
        IResourcePolicyManagementService policyService,
        CancellationToken cancellationToken)
    {
        var operatorId = AdminIdentity.RequireAdminOperatorId(context);

        if (request is null
            || request.ResourceType is null
            || request.ResourceId is null
            || request.Action is null
            || request.Effect is null
            || request.SubjectType is null
            || request.SubjectId is null
            || request.DepartmentScope is null
            || request.ExpectedRevision is null
            || request.ExpectedRevision < 0)
        {
            return Error(
                context,
                StatusCodes.Status400BadRequest,
                "INVALID_REQUEST",
                "resource_type, resource_id, action, effect, subject_type, subject_id, department_scope, and non-negative expected_revision are required.");
        }

        var application = await ResolveApplicationAsync(applicationCode, applications, cancellationToken)
            .ConfigureAwait(false);

        var correlationId = CorrelationId.GetOrCreate(context);
        var result = await policyService
            .CreatePolicyAsync(
                new CreateResourcePolicyCommand(
                    application.Id,
                    request.ResourceType,
                    request.ResourceId,
                    request.Action,
                    request.Effect,
                    request.SubjectType,
                    request.SubjectId,
                    request.DepartmentScope,
                    request.DepartmentId,
                    request.ExpectedRevision!.Value,
                    operatorId,
                    correlationId),
                cancellationToken)
            .ConfigureAwait(false);

        var location =
            $"/api/v1/management/applications/{Uri.EscapeDataString(applicationCode)}/resource-policies/{result.Policy.Id:D}";

        return Results.Created(
            location,
            new ResourcePolicyMutationResponse(ResourcePolicyDto.From(result.Policy), result.Revision));
    }

    private static async Task<IResult> UpdateResourcePolicyAsync(
        string applicationCode,
        Guid policyId,
        UpdateResourcePolicyRequest? request,
        HttpContext context,
        IApplicationRepository applications,
        IResourcePolicyManagementService policyService,
        CancellationToken cancellationToken)
    {
        var operatorId = AdminIdentity.RequireAdminOperatorId(context);

        if (request is null
            || request.Effect is null
            || request.DepartmentScope is null
            || request.Status is null
            || request.ExpectedRevision is null
            || request.ExpectedRevision < 0)
        {
            return Error(
                context,
                StatusCodes.Status400BadRequest,
                "INVALID_REQUEST",
                "effect, department_scope, status, and non-negative expected_revision are required.");
        }

        var application = await ResolveApplicationAsync(applicationCode, applications, cancellationToken)
            .ConfigureAwait(false);

        var correlationId = CorrelationId.GetOrCreate(context);
        var result = await policyService
            .UpdatePolicyAsync(
                new UpdateResourcePolicyCommand(
                    application.Id,
                    policyId,
                    request.Effect,
                    request.DepartmentScope,
                    request.DepartmentId,
                    request.Status,
                    request.ExpectedRevision!.Value,
                    operatorId,
                    correlationId),
                cancellationToken)
            .ConfigureAwait(false);

        return Results.Ok(new ResourcePolicyMutationResponse(ResourcePolicyDto.From(result.Policy), result.Revision));
    }

    private static async Task<IResult> RevokeResourcePolicyAsync(
        string applicationCode,
        Guid policyId,
        RevokeResourcePolicyRequest? request,
        HttpContext context,
        IApplicationRepository applications,
        IResourcePolicyManagementService policyService,
        CancellationToken cancellationToken)
    {
        var operatorId = AdminIdentity.RequireAdminOperatorId(context);

        if (request is null || request.ExpectedRevision is null || request.ExpectedRevision < 0)
        {
            return Error(
                context,
                StatusCodes.Status400BadRequest,
                "INVALID_REQUEST",
                "non-negative expected_revision is required.");
        }

        var application = await ResolveApplicationAsync(applicationCode, applications, cancellationToken)
            .ConfigureAwait(false);

        var correlationId = CorrelationId.GetOrCreate(context);
        var result = await policyService
            .RevokePolicyAsync(
                new RevokeResourcePolicyCommand(
                    application.Id,
                    policyId,
                    request.ExpectedRevision!.Value,
                    operatorId,
                    correlationId),
                cancellationToken)
            .ConfigureAwait(false);

        return Results.Ok(new ResourcePolicyMutationResponse(ResourcePolicyDto.From(result.Policy), result.Revision));
    }

    private static async Task<ApplicationRecord> ResolveApplicationAsync(
        string applicationCode,
        IApplicationRepository applications,
        CancellationToken cancellationToken) =>
        await applications.GetByCodeAsync(applicationCode, cancellationToken).ConfigureAwait(false)
            ?? throw DefinitionDomainException.NotFound(
                DiagnosticCode.ApplicationNotFound,
                $"Application '{applicationCode}' was not found.");

    private static string? GetOptionalQueryValue(IQueryCollection query, string name)
    {
        if (!query.TryGetValue(name, out var values) || values.Count == 0)
        {
            return null;
        }

        var raw = values[0];
        return string.IsNullOrEmpty(raw) ? null : raw;
    }

    private static IResult Error(HttpContext context, int statusCode, string code, string message) =>
        Results.Json(
            new ApiErrorResponse(code, message, CorrelationId.GetOrCreate(context)),
            statusCode: statusCode);
}
