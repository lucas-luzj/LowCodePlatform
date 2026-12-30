using System.Text.Json;
using System.Text.Json.Serialization;
using LowCodePlatform.Api.Auth;
using LowCodePlatform.Api.Middleware;
using LowCodePlatform.Operation.Application.Abstractions;
using LowCodePlatform.Operation.Contracts;

namespace LowCodePlatform.Api.Endpoints;

public sealed record OutboxDispatchResponse(
    [property: JsonPropertyName("claimed")] int Claimed,
    [property: JsonPropertyName("succeeded")] int Succeeded,
    [property: JsonPropertyName("failed")] int Failed,
    [property: JsonPropertyName("dead_lettered")] int DeadLettered)
{
    public static OutboxDispatchResponse From(OutboxDispatchBatchResult result) => new(
        result.Claimed,
        result.Succeeded,
        result.Failed,
        result.DeadLettered);
}

public sealed record OutboxEventResponse(
    [property: JsonPropertyName("id")] Guid Id,
    [property: JsonPropertyName("execution_id")] Guid? ExecutionId,
    [property: JsonPropertyName("application_id")] Guid ApplicationId,
    [property: JsonPropertyName("event_type")] string EventType,
    [property: JsonPropertyName("aggregate_type")] string? AggregateType,
    [property: JsonPropertyName("aggregate_id")] Guid? AggregateId,
    [property: JsonPropertyName("payload")] JsonElement Payload,
    [property: JsonPropertyName("status")] string Status,
    [property: JsonPropertyName("attempt_count")] int AttemptCount,
    [property: JsonPropertyName("max_attempts")] int MaxAttempts,
    [property: JsonPropertyName("next_attempt_at")] DateTimeOffset NextAttemptAt,
    [property: JsonPropertyName("lease_owner")] string? LeaseOwner,
    [property: JsonPropertyName("lease_until")] DateTimeOffset? LeaseUntil,
    [property: JsonPropertyName("last_error")] string? LastError,
    [property: JsonPropertyName("correlation_id")] string? CorrelationId,
    [property: JsonPropertyName("created_at")] DateTimeOffset CreatedAt,
    [property: JsonPropertyName("published_at")] DateTimeOffset? PublishedAt)
{
    public static OutboxEventResponse From(OutboxEvent evt) => new(
        evt.Id,
        evt.ExecutionId,
        evt.ApplicationId,
        evt.EventType,
        evt.AggregateType,
        evt.AggregateId,
        evt.Payload,
        evt.Status,
        evt.AttemptCount,
        evt.MaxAttempts,
        evt.NextAttemptAt,
        evt.LeaseOwner,
        evt.LeaseUntil,
        evt.LastError,
        evt.CorrelationId,
        evt.CreatedAt,
        evt.PublishedAt);
}

public sealed record OutboxListResponse(
    [property: JsonPropertyName("items")] IReadOnlyList<OutboxEventResponse> Items,
    [property: JsonPropertyName("limit")] int Limit);

public static class OperationOutboxEndpoints
{
    private const string ManagementBasePath = "/api/v1/management/outbox";

    public static IEndpointRouteBuilder MapOperationOutboxEndpoints(this IEndpointRouteBuilder endpoints)
    {
        ArgumentNullException.ThrowIfNull(endpoints);

        var management = endpoints.MapGroup(ManagementBasePath).WithTags("Management - Outbox")
            .RequireAuthorization(PlatformAdminPolicy.Name);

        management.MapPost("/dispatch", DispatchOutboxAsync)
            .WithName("DispatchOutbox")
            .Produces<OutboxDispatchResponse>(StatusCodes.Status200OK)
            .Produces<ApiErrorResponse>(StatusCodes.Status400BadRequest)
            .Produces<ApiErrorResponse>(StatusCodes.Status401Unauthorized)
            .RequireAuthorization();

        management.MapGet("", ListOutboxAsync)
            .WithName("ListOutbox")
            .Produces<OutboxListResponse>(StatusCodes.Status200OK)
            .Produces<ApiErrorResponse>(StatusCodes.Status400BadRequest)
            .Produces<ApiErrorResponse>(StatusCodes.Status401Unauthorized)
            .RequireAuthorization();

        return endpoints;
    }

    private static async Task<IResult> DispatchOutboxAsync(
        HttpContext context,
        IOutboxDispatcher dispatcher,
        CancellationToken cancellationToken)
    {
        var query = context.Request.Query;
        var batchSize = ParseBatchSize(query);
        var requestedWorkerId = query["worker_id"].ToString();
        var workerId = string.IsNullOrWhiteSpace(requestedWorkerId)
            ? "manual-" + AdminIdentity.RequireOperatorId(context).ToString("N")
            : requestedWorkerId.Trim();
        if (workerId.Length > 100)
        {
            throw new OperationException(
                OperationErrorCodes.InputInvalid,
                "Query parameter 'worker_id' must be at most 100 characters.",
                400);
        }

        var result = await dispatcher.DispatchAsync(batchSize, workerId, cancellationToken).ConfigureAwait(false);
        return Results.Ok(OutboxDispatchResponse.From(result));
    }

    private static async Task<IResult> ListOutboxAsync(
        HttpContext context,
        IOperationOutboxStore outboxStore,
        CancellationToken cancellationToken)
    {
        var query = context.Request.Query;
        var rawStatus = query["status"].ToString();
        string? status = null;
        if (!string.IsNullOrWhiteSpace(rawStatus))
        {
            status = rawStatus.Trim();
            if (!OutboxStatuses.All.Contains(status))
            {
                throw new OperationException(
                    OperationErrorCodes.InputInvalid,
                    $"Query parameter 'status' must be one of: {string.Join(", ", OutboxStatuses.All)}.",
                    400);
            }
        }

        var limit = ParseLimit(query);
        var events = await outboxStore.ListAsync(status, limit, cancellationToken).ConfigureAwait(false);
        return Results.Ok(new OutboxListResponse(events.Select(OutboxEventResponse.From).ToList(), limit));
    }

    private static int ParseBatchSize(IQueryCollection query)
    {
        var raw = query["batch_size"].ToString();
        if (string.IsNullOrWhiteSpace(raw))
        {
            return 50;
        }

        if (!int.TryParse(raw, out var value) || value < 1)
        {
            throw new OperationException(
                OperationErrorCodes.InputInvalid,
                "Query parameter 'batch_size' must be a positive integer.",
                400);
        }

        return Math.Min(value, 500);
    }

    private static int ParseLimit(IQueryCollection query)
    {
        var raw = query["limit"].ToString();
        if (string.IsNullOrWhiteSpace(raw))
        {
            return 50;
        }

        if (!int.TryParse(raw, out var value) || value < 1)
        {
            throw new OperationException(
                OperationErrorCodes.InputInvalid,
                "Query parameter 'limit' must be a positive integer.",
                400);
        }

        return Math.Min(value, 500);
    }
}

/// <summary>
/// Optional background outbox poller. Registered only when
/// <c>Operation:Outbox:BackgroundEnabled=true</c>; disabled by default so tests and manual
/// dispatch endpoints remain deterministic.
/// </summary>
public sealed class OutboxDispatcherHostedService : BackgroundService
{
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly IConfiguration _configuration;
    private readonly ILogger<OutboxDispatcherHostedService> _logger;

    public OutboxDispatcherHostedService(
        IServiceScopeFactory scopeFactory,
        IConfiguration configuration,
        ILogger<OutboxDispatcherHostedService> logger)
    {
        _scopeFactory = scopeFactory;
        _configuration = configuration;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var batchSize = ReadPositiveInt("Operation:Outbox:BatchSize", 50);
        var intervalSeconds = ReadPositiveInt("Operation:Outbox:PollIntervalSeconds", 5);
        var workerId = "background-" + Environment.MachineName + "-" + Guid.NewGuid().ToString("N")[..8];
        if (workerId.Length > 100)
        {
            workerId = workerId[..100];
        }

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                using var scope = _scopeFactory.CreateScope();
                var dispatcher = scope.ServiceProvider.GetRequiredService<IOutboxDispatcher>();
                await dispatcher.DispatchAsync(batchSize, workerId, stoppingToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception exception)
            {
                _logger.LogError(exception, "Background outbox dispatch failed.");
            }

            try
            {
                await Task.Delay(TimeSpan.FromSeconds(intervalSeconds), stoppingToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }

    private int ReadPositiveInt(string key, int fallback)
    {
        var raw = _configuration[key];
        return int.TryParse(raw, out var value) && value > 0 ? value : fallback;
    }
}
