using LowCodePlatform.Api.Auth;
using LowCodePlatform.Api.Middleware;
using LowCodePlatform.Workflow.Application.Abstractions;
using LowCodePlatform.Workflow.Contracts;

namespace LowCodePlatform.Api.Endpoints;

/// <summary>
/// Trusted integration gateway for external workflow events. Only the platform bootstrap service
/// credential (Admin API key) is accepted; business principal credentials are rejected with
/// 403 <c>WORKFLOW_FORBIDDEN</c>.
/// </summary>
public static class IntegrationWorkflowEndpoints
{
    private const string IntegrationInstancesBasePath = "/api/v1/integration/workflows/instances";

    public static IEndpointRouteBuilder MapIntegrationWorkflowEndpoints(this IEndpointRouteBuilder endpoints)
    {
        ArgumentNullException.ThrowIfNull(endpoints);

        var integrationInstances = endpoints
            .MapGroup(IntegrationInstancesBasePath)
            .WithTags("Integration - Workflows");

        integrationInstances.MapPost("/{instanceId}/events", DeliverWorkflowEventAsync)
            .WithName("DeliverWorkflowEvent")
            .Produces<WorkflowEventDeliveryResult>(StatusCodes.Status200OK)
            .Produces<ApiErrorResponse>(StatusCodes.Status400BadRequest)
            .Produces<ApiErrorResponse>(StatusCodes.Status401Unauthorized)
            .Produces<ApiErrorResponse>(StatusCodes.Status403Forbidden)
            .Produces<ApiErrorResponse>(StatusCodes.Status404NotFound)
            .Produces<ApiErrorResponse>(StatusCodes.Status409Conflict)
            .RequireAuthorization();

        return endpoints;
    }

    private static async Task<IResult> DeliverWorkflowEventAsync(
        Guid instanceId,
        DeliverWorkflowEventRequest? request,
        HttpContext context,
        IWorkflowRuntime runtime,
        CancellationToken cancellationToken)
    {
        _ = AdminIdentity.RequireBootstrapServiceContext(context);
        if (request is null || string.IsNullOrWhiteSpace(request.StepId) || string.IsNullOrWhiteSpace(request.EventId))
        {
            throw new WorkflowException(
                WorkflowErrorCodes.InvalidRequest,
                "step_id and event_id are required.",
                400);
        }

        var result = await runtime
            .DeliverEventAsync(instanceId, request.StepId, request.EventId, request.Payload, cancellationToken)
            .ConfigureAwait(false);
        return Results.Ok(result);
    }
}
