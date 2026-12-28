using System.Text.Json;
using System.Text.Json.Serialization;
using LowCodePlatform.Api.Auth;
using LowCodePlatform.Api.Middleware;
using LowCodePlatform.Workflow.Application.Abstractions;
using LowCodePlatform.Workflow.Contracts;

namespace LowCodePlatform.Api.Endpoints;

public sealed record RegisterWorkflowRequest(
    [property: JsonPropertyName("application_code")] string? ApplicationCode,
    [property: JsonPropertyName("definition")] JsonElement? Definition);

public sealed record WorkflowDefinitionResponse(
    [property: JsonPropertyName("workflow_id")] string WorkflowId,
    [property: JsonPropertyName("application_code")] string ApplicationCode,
    [property: JsonPropertyName("version")] int Version,
    [property: JsonPropertyName("status")] string Status,
    [property: JsonPropertyName("schema_version")] string SchemaVersion,
    [property: JsonPropertyName("content_hash")] string ContentHash,
    [property: JsonPropertyName("definition")] WorkflowDefinitionDocument? Definition,
    [property: JsonPropertyName("created_at")] DateTimeOffset CreatedAt,
    [property: JsonPropertyName("published_at")] DateTimeOffset? PublishedAt)
{
    public static WorkflowDefinitionResponse From(WorkflowDefinitionRecord record, string applicationCode) => new(
        record.WorkflowId,
        applicationCode,
        record.Version,
        record.Status,
        record.SchemaVersion,
        record.ContentHash,
        record.Document,
        record.CreatedAt,
        record.PublishedAt);
}

public sealed record StartWorkflowRequest(
    [property: JsonPropertyName("version")] int? Version,
    [property: JsonPropertyName("business_key")] string? BusinessKey,
    [property: JsonPropertyName("target_entity_id")] string? TargetEntityId,
    [property: JsonPropertyName("target_record_id")] Guid? TargetRecordId,
    [property: JsonPropertyName("input")] JsonElement? Input,
    [property: JsonPropertyName("context")] JsonElement? Context);

public sealed record CompleteWorkflowTaskRequest(
    [property: JsonPropertyName("input")] JsonElement? Input);

public sealed record RejectWorkflowTaskRequest(
    [property: JsonPropertyName("reason")] string? Reason);

public sealed record TransferWorkflowTaskRequest(
    [property: JsonPropertyName("to_principal_id")] Guid ToPrincipalId);

public sealed record ProcessDueTimersRequest(
    [property: JsonPropertyName("now")] DateTimeOffset? Now);

public sealed record ProcessDueTimersResponse(
    [property: JsonPropertyName("processed")] int Processed);

public sealed record DeliverWorkflowEventRequest(
    [property: JsonPropertyName("step_id")] string? StepId,
    [property: JsonPropertyName("event_id")] string? EventId,
    [property: JsonPropertyName("payload")] JsonElement? Payload);

public static class WorkflowEndpoints
{
    private const string ManagementBasePath = "/api/v1/management/workflows";
    private const string RuntimeApplicationsBasePath = "/api/v1/runtime/applications/{applicationCode}/workflows";
    private const string RuntimeInstancesBasePath = "/api/v1/runtime/workflows/instances";
    private const string RuntimeTasksBasePath = "/api/v1/runtime/workflow-tasks";

    public static IEndpointRouteBuilder MapWorkflowEndpoints(this IEndpointRouteBuilder endpoints)
    {
        ArgumentNullException.ThrowIfNull(endpoints);

        var management = endpoints.MapGroup(ManagementBasePath).WithTags("Management - Workflows");

        management.MapPost("", RegisterWorkflowAsync)
            .WithName("RegisterWorkflow")
            .Produces<WorkflowDefinitionResponse>(StatusCodes.Status201Created)
            .Produces<ApiErrorResponse>(StatusCodes.Status400BadRequest)
            .Produces<ApiErrorResponse>(StatusCodes.Status401Unauthorized)
            .Produces<ApiErrorResponse>(StatusCodes.Status404NotFound)
            .Produces<ApiErrorResponse>(StatusCodes.Status409Conflict)
            .Produces<ApiErrorResponse>(StatusCodes.Status422UnprocessableEntity)
            .RequireAuthorization();

        management.MapPost("/{applicationCode}/{workflowId}/publish", PublishWorkflowAsync)
            .WithName("PublishWorkflow")
            .Produces<WorkflowDefinitionResponse>(StatusCodes.Status200OK)
            .Produces<ApiErrorResponse>(StatusCodes.Status401Unauthorized)
            .Produces<ApiErrorResponse>(StatusCodes.Status404NotFound)
            .Produces<ApiErrorResponse>(StatusCodes.Status409Conflict)
            .Produces<ApiErrorResponse>(StatusCodes.Status422UnprocessableEntity)
            .RequireAuthorization();

        management.MapGet("/{applicationCode}/{workflowId}", GetWorkflowAsync)
            .WithName("GetPublishedWorkflow")
            .Produces<WorkflowDefinitionResponse>(StatusCodes.Status200OK)
            .Produces<ApiErrorResponse>(StatusCodes.Status404NotFound)
            .RequireAuthorization();

        var runtimeApplications = endpoints.MapGroup(RuntimeApplicationsBasePath).WithTags("Runtime - Workflows");

        runtimeApplications.MapPost("/{workflowId}/start", StartWorkflowAsync)
            .WithName("StartWorkflow")
            .Produces<WorkflowInstanceDetail>(StatusCodes.Status200OK)
            .Produces<ApiErrorResponse>(StatusCodes.Status400BadRequest)
            .Produces<ApiErrorResponse>(StatusCodes.Status401Unauthorized)
            .Produces<ApiErrorResponse>(StatusCodes.Status403Forbidden)
            .Produces<ApiErrorResponse>(StatusCodes.Status404NotFound)
            .Produces<ApiErrorResponse>(StatusCodes.Status409Conflict)
            .Produces<ApiErrorResponse>(StatusCodes.Status422UnprocessableEntity)
            .RequireAuthorization();

        var runtimeInstances = endpoints.MapGroup(RuntimeInstancesBasePath).WithTags("Runtime - Workflows");

        runtimeInstances.MapPost("/{instanceId}/resume", ResumeWorkflowAsync)
            .WithName("ResumeWorkflow")
            .Produces<WorkflowInstanceDetail>(StatusCodes.Status200OK)
            .Produces<ApiErrorResponse>(StatusCodes.Status401Unauthorized)
            .Produces<ApiErrorResponse>(StatusCodes.Status403Forbidden)
            .Produces<ApiErrorResponse>(StatusCodes.Status404NotFound)
            .Produces<ApiErrorResponse>(StatusCodes.Status409Conflict)
            .RequireAuthorization();

        runtimeInstances.MapPost("/{instanceId}/cancel", CancelWorkflowAsync)
            .WithName("CancelWorkflow")
            .Produces<WorkflowInstanceDetail>(StatusCodes.Status200OK)
            .Produces<ApiErrorResponse>(StatusCodes.Status401Unauthorized)
            .Produces<ApiErrorResponse>(StatusCodes.Status403Forbidden)
            .Produces<ApiErrorResponse>(StatusCodes.Status404NotFound)
            .Produces<ApiErrorResponse>(StatusCodes.Status409Conflict)
            .RequireAuthorization();

        runtimeInstances.MapGet("/{instanceId}", GetWorkflowInstanceAsync)
            .WithName("GetWorkflowInstance")
            .Produces<WorkflowInstanceDetail>(StatusCodes.Status200OK)
            .Produces<ApiErrorResponse>(StatusCodes.Status401Unauthorized)
            .Produces<ApiErrorResponse>(StatusCodes.Status403Forbidden)
            .Produces<ApiErrorResponse>(StatusCodes.Status404NotFound)
            .RequireAuthorization();

        runtimeInstances.MapPost("/{instanceId}/events", DeliverWorkflowEventAsync)
            .WithName("DeliverWorkflowEvent")
            .Produces<WorkflowEventDeliveryResult>(StatusCodes.Status200OK)
            .Produces<ApiErrorResponse>(StatusCodes.Status400BadRequest)
            .Produces<ApiErrorResponse>(StatusCodes.Status401Unauthorized)
            .Produces<ApiErrorResponse>(StatusCodes.Status403Forbidden)
            .Produces<ApiErrorResponse>(StatusCodes.Status404NotFound)
            .Produces<ApiErrorResponse>(StatusCodes.Status409Conflict)
            .RequireAuthorization();

        var runtimeTasks = endpoints.MapGroup(RuntimeTasksBasePath).WithTags("Runtime - Workflow Tasks");

        runtimeTasks.MapGet("", ListWorkflowTasksAsync)
            .WithName("ListWorkflowTasks")
            .Produces<IReadOnlyList<HumanTask>>(StatusCodes.Status200OK)
            .Produces<ApiErrorResponse>(StatusCodes.Status401Unauthorized)
            .Produces<ApiErrorResponse>(StatusCodes.Status403Forbidden)
            .RequireAuthorization();

        runtimeTasks.MapPost("/{taskId}/claim", ClaimWorkflowTaskAsync)
            .WithName("ClaimWorkflowTask")
            .Produces<HumanTask>(StatusCodes.Status200OK)
            .Produces<ApiErrorResponse>(StatusCodes.Status401Unauthorized)
            .Produces<ApiErrorResponse>(StatusCodes.Status403Forbidden)
            .Produces<ApiErrorResponse>(StatusCodes.Status404NotFound)
            .Produces<ApiErrorResponse>(StatusCodes.Status409Conflict)
            .RequireAuthorization();

        runtimeTasks.MapPost("/{taskId}/complete", CompleteWorkflowTaskAsync)
            .WithName("CompleteWorkflowTask")
            .Produces<WorkflowInstanceDetail>(StatusCodes.Status200OK)
            .Produces<ApiErrorResponse>(StatusCodes.Status401Unauthorized)
            .Produces<ApiErrorResponse>(StatusCodes.Status403Forbidden)
            .Produces<ApiErrorResponse>(StatusCodes.Status404NotFound)
            .Produces<ApiErrorResponse>(StatusCodes.Status409Conflict)
            .Produces<ApiErrorResponse>(StatusCodes.Status422UnprocessableEntity)
            .RequireAuthorization();

        runtimeTasks.MapPost("/{taskId}/reject", RejectWorkflowTaskAsync)
            .WithName("RejectWorkflowTask")
            .Produces<WorkflowInstanceDetail>(StatusCodes.Status200OK)
            .Produces<ApiErrorResponse>(StatusCodes.Status401Unauthorized)
            .Produces<ApiErrorResponse>(StatusCodes.Status403Forbidden)
            .Produces<ApiErrorResponse>(StatusCodes.Status404NotFound)
            .Produces<ApiErrorResponse>(StatusCodes.Status409Conflict)
            .RequireAuthorization();

        runtimeTasks.MapPost("/{taskId}/transfer", TransferWorkflowTaskAsync)
            .WithName("TransferWorkflowTask")
            .Produces<HumanTask>(StatusCodes.Status200OK)
            .Produces<ApiErrorResponse>(StatusCodes.Status401Unauthorized)
            .Produces<ApiErrorResponse>(StatusCodes.Status403Forbidden)
            .Produces<ApiErrorResponse>(StatusCodes.Status404NotFound)
            .Produces<ApiErrorResponse>(StatusCodes.Status409Conflict)
            .RequireAuthorization();

        var runtimeWorkflows = endpoints.MapGroup("/api/v1/runtime/workflows").WithTags("Runtime - Workflows");

        runtimeWorkflows.MapPost("/process-due-timers", ProcessDueTimersAsync)
            .WithName("ProcessDueWorkflowTimers")
            .Produces<ProcessDueTimersResponse>(StatusCodes.Status200OK)
            .Produces<ApiErrorResponse>(StatusCodes.Status401Unauthorized)
            .Produces<ApiErrorResponse>(StatusCodes.Status403Forbidden)
            .RequireAuthorization();

        return endpoints;
    }

    private static async Task<IResult> RegisterWorkflowAsync(
        RegisterWorkflowRequest? request,
        HttpContext context,
        IWorkflowDefinitionRepository definitions,
        CancellationToken cancellationToken)
    {
        if (request is null
            || string.IsNullOrWhiteSpace(request.ApplicationCode)
            || request.Definition is not { } definitionElement
            || definitionElement.ValueKind != JsonValueKind.Object)
        {
            throw new WorkflowException(
                WorkflowErrorCodes.InvalidRequest,
                "application_code and definition are required.",
                400);
        }

        WorkflowDefinitionDocument? document;
        try
        {
            document = JsonSerializer.Deserialize<WorkflowDefinitionDocument>(definitionElement.GetRawText());
        }
        catch (JsonException exception)
        {
            throw new WorkflowException(
                WorkflowErrorCodes.DefinitionInvalid,
                $"Workflow definition does not match the contract: {exception.Message}",
                422,
                innerException: exception);
        }

        if (document is null)
        {
            throw new WorkflowException(
                WorkflowErrorCodes.DefinitionInvalid,
                "Workflow definition must not be null.",
                422);
        }

        var applicationCode = request.ApplicationCode.Trim();
        var operatorId = AdminIdentity.RequireOperatorId(context);
        var record = await definitions
            .RegisterDraftAsync(applicationCode, document, operatorId, cancellationToken)
            .ConfigureAwait(false);
        var location = $"{ManagementBasePath}/{Uri.EscapeDataString(applicationCode)}/{Uri.EscapeDataString(record.WorkflowId)}";
        return Results.Created(location, WorkflowDefinitionResponse.From(record, applicationCode));
    }

    private static async Task<IResult> PublishWorkflowAsync(
        string applicationCode,
        string workflowId,
        int? version,
        HttpContext context,
        IWorkflowDefinitionRepository definitions,
        CancellationToken cancellationToken)
    {
        var operatorId = AdminIdentity.RequireOperatorId(context);
        var targetVersion = version;
        if (targetVersion is null)
        {
            var latest = await definitions
                .GetLatestAsync(applicationCode, workflowId, cancellationToken)
                .ConfigureAwait(false)
                ?? throw new WorkflowException(
                    WorkflowErrorCodes.DefinitionNotFound,
                    $"Workflow '{workflowId}' was not found in application '{applicationCode}'.",
                    404);
            targetVersion = latest.Version;
        }

        var record = await definitions
            .PublishAsync(applicationCode, workflowId, targetVersion.Value, operatorId, cancellationToken)
            .ConfigureAwait(false);
        return Results.Ok(WorkflowDefinitionResponse.From(record, applicationCode));
    }

    private static async Task<IResult> GetWorkflowAsync(
        string applicationCode,
        string workflowId,
        IWorkflowDefinitionRepository definitions,
        CancellationToken cancellationToken)
    {
        var record = await definitions
            .GetPublishedAsync(applicationCode, workflowId, null, cancellationToken)
            .ConfigureAwait(false)
            ?? throw new WorkflowException(
                WorkflowErrorCodes.DefinitionNotFound,
                $"Published workflow '{workflowId}' was not found in application '{applicationCode}'.",
                404);
        return Results.Ok(WorkflowDefinitionResponse.From(record, applicationCode));
    }

    private static async Task<IResult> StartWorkflowAsync(
        string applicationCode,
        string workflowId,
        StartWorkflowRequest? request,
        HttpContext context,
        IWorkflowRuntime runtime,
        CancellationToken cancellationToken)
    {
        var principal = AdminIdentity.RequireBusinessPrincipalContext(context);
        if (request is null)
        {
            throw new WorkflowException(
                WorkflowErrorCodes.InvalidRequest,
                "The workflow start request body is required.",
                400);
        }

        var command = new WorkflowStartCommand(
            applicationCode,
            workflowId,
            request.Version,
            request.BusinessKey,
            request.TargetEntityId,
            request.TargetRecordId,
            request.Input,
            request.Context,
            principal,
            CorrelationId.GetOrCreate(context));
        var detail = await runtime.StartAsync(command, cancellationToken).ConfigureAwait(false);
        return Results.Ok(detail);
    }

    private static async Task<IResult> ResumeWorkflowAsync(
        Guid instanceId,
        HttpContext context,
        IWorkflowRuntime runtime,
        CancellationToken cancellationToken)
    {
        _ = AdminIdentity.RequireBusinessPrincipalContext(context);
        var detail = await runtime.ResumeAsync(instanceId, cancellationToken).ConfigureAwait(false);
        return Results.Ok(detail);
    }

    private static async Task<IResult> CancelWorkflowAsync(
        Guid instanceId,
        HttpContext context,
        IWorkflowRuntime runtime,
        CancellationToken cancellationToken)
    {
        var principal = AdminIdentity.RequireBusinessPrincipalContext(context);
        var detail = await runtime.CancelAsync(instanceId, principal, cancellationToken).ConfigureAwait(false);
        return Results.Ok(detail);
    }

    private static async Task<IResult> GetWorkflowInstanceAsync(
        Guid instanceId,
        HttpContext context,
        IWorkflowRuntime runtime,
        CancellationToken cancellationToken)
    {
        _ = AdminIdentity.RequireBusinessPrincipalContext(context);
        var detail = await runtime.GetInstanceAsync(instanceId, cancellationToken).ConfigureAwait(false);
        return Results.Ok(detail);
    }

    private static async Task<IResult> DeliverWorkflowEventAsync(
        Guid instanceId,
        DeliverWorkflowEventRequest? request,
        HttpContext context,
        IWorkflowRuntime runtime,
        CancellationToken cancellationToken)
    {
        _ = AdminIdentity.RequireBusinessPrincipalContext(context);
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

    private static async Task<IResult> ListWorkflowTasksAsync(
        string? status,
        HttpContext context,
        IWorkflowRuntime runtime,
        CancellationToken cancellationToken)
    {
        var principal = AdminIdentity.RequireBusinessPrincipalContext(context);
        var tasks = await runtime.ListTasksAsync(principal, status, cancellationToken).ConfigureAwait(false);
        return Results.Ok(tasks);
    }

    private static async Task<IResult> ClaimWorkflowTaskAsync(
        Guid taskId,
        HttpContext context,
        IWorkflowRuntime runtime,
        CancellationToken cancellationToken)
    {
        var principal = AdminIdentity.RequireBusinessPrincipalContext(context);
        var task = await runtime.ClaimTaskAsync(taskId, principal, cancellationToken).ConfigureAwait(false);
        return Results.Ok(task);
    }

    private static async Task<IResult> CompleteWorkflowTaskAsync(
        Guid taskId,
        CompleteWorkflowTaskRequest? request,
        HttpContext context,
        IWorkflowRuntime runtime,
        CancellationToken cancellationToken)
    {
        var principal = AdminIdentity.RequireBusinessPrincipalContext(context);
        var detail = await runtime
            .CompleteTaskAsync(taskId, principal, request?.Input, cancellationToken)
            .ConfigureAwait(false);
        return Results.Ok(detail);
    }

    private static async Task<IResult> RejectWorkflowTaskAsync(
        Guid taskId,
        RejectWorkflowTaskRequest? request,
        HttpContext context,
        IWorkflowRuntime runtime,
        CancellationToken cancellationToken)
    {
        var principal = AdminIdentity.RequireBusinessPrincipalContext(context);
        var detail = await runtime
            .RejectTaskAsync(taskId, principal, request?.Reason, cancellationToken)
            .ConfigureAwait(false);
        return Results.Ok(detail);
    }

    private static async Task<IResult> TransferWorkflowTaskAsync(
        Guid taskId,
        TransferWorkflowTaskRequest? request,
        HttpContext context,
        IWorkflowRuntime runtime,
        CancellationToken cancellationToken)
    {
        var principal = AdminIdentity.RequireBusinessPrincipalContext(context);
        if (request is null || request.ToPrincipalId == Guid.Empty)
        {
            throw new WorkflowException(
                WorkflowErrorCodes.InvalidRequest,
                "to_principal_id is required.",
                400);
        }

        var task = await runtime
            .TransferTaskAsync(taskId, principal, request.ToPrincipalId, cancellationToken)
            .ConfigureAwait(false);
        return Results.Ok(task);
    }

    private static async Task<IResult> ProcessDueTimersAsync(
        ProcessDueTimersRequest? request,
        HttpContext context,
        IWorkflowRuntime runtime,
        CancellationToken cancellationToken)
    {
        _ = AdminIdentity.RequireBusinessPrincipalContext(context);
        var now = request?.Now ?? DateTimeOffset.UtcNow;
        var processed = await runtime.ProcessDueTimersAsync(now, cancellationToken).ConfigureAwait(false);
        return Results.Ok(new ProcessDueTimersResponse(processed));
    }
}
