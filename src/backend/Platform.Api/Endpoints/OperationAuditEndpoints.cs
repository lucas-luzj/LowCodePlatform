using System.Text.Json;
using System.Text.Json.Serialization;
using LowCodePlatform.Api.Auth;
using LowCodePlatform.Api.Middleware;
using LowCodePlatform.Operation.Application.Abstractions;
using LowCodePlatform.Operation.Contracts;

namespace LowCodePlatform.Api.Endpoints;

public sealed record OperationAuditItemResponse(
    [property: JsonPropertyName("id")] Guid Id,
    [property: JsonPropertyName("occurred_at")] DateTimeOffset OccurredAt,
    [property: JsonPropertyName("execution_id")] Guid ExecutionId,
    [property: JsonPropertyName("application_id")] Guid ApplicationId,
    [property: JsonPropertyName("operation_id")] string OperationId,
    [property: JsonPropertyName("operation_version")] int OperationVersion,
    [property: JsonPropertyName("principal_id")] Guid PrincipalId,
    [property: JsonPropertyName("active_department_id")] Guid? ActiveDepartmentId,
    [property: JsonPropertyName("target_entity_id")] string? TargetEntityId,
    [property: JsonPropertyName("target_record_id")] Guid? TargetRecordId,
    [property: JsonPropertyName("action")] string Action,
    [property: JsonPropertyName("result")] string Result,
    [property: JsonPropertyName("correlation_id")] string CorrelationId,
    [property: JsonPropertyName("input_hash")] string InputHash,
    [property: JsonPropertyName("rule_versions")] JsonElement RuleVersions,
    [property: JsonPropertyName("payload")] JsonElement Payload)
{
    public static OperationAuditItemResponse From(OperationAuditRecord record) => new(
        record.Id,
        record.OccurredAt,
        record.ExecutionId,
        record.ApplicationId,
        record.OperationId,
        record.OperationVersion,
        record.PrincipalId,
        record.ActiveDepartmentId,
        record.TargetEntityId,
        record.TargetRecordId,
        record.Action,
        record.Result,
        record.CorrelationId,
        record.InputHash,
        record.RuleVersions,
        record.Payload);
}

public sealed record OperationAuditListResponse(
    [property: JsonPropertyName("items")] IReadOnlyList<OperationAuditItemResponse> Items,
    [property: JsonPropertyName("limit")] int Limit,
    [property: JsonPropertyName("offset")] int Offset,
    [property: JsonPropertyName("has_more")] bool HasMore)
{
    public static OperationAuditListResponse From(OperationAuditPage page) => new(
        page.Items.Select(OperationAuditItemResponse.From).ToList(),
        page.Limit,
        page.Offset,
        page.HasMore);
}

public static class OperationAuditEndpoints
{
    private const string ManagementBasePath = "/api/v1/management/operations";

    public static IEndpointRouteBuilder MapOperationAuditEndpoints(this IEndpointRouteBuilder endpoints)
    {
        ArgumentNullException.ThrowIfNull(endpoints);

        var management = endpoints.MapGroup(ManagementBasePath).WithTags("Management - Operation Audit")
            .RequireAuthorization(PlatformAdminPolicy.Name);

        management.MapGet("/audit", QueryAuditAsync)
            .WithName("QueryOperationAudit")
            .Produces<OperationAuditListResponse>(StatusCodes.Status200OK)
            .Produces<ApiErrorResponse>(StatusCodes.Status400BadRequest)
            .Produces<ApiErrorResponse>(StatusCodes.Status401Unauthorized)
            .RequireAuthorization();

        return endpoints;
    }

    private static async Task<IResult> QueryAuditAsync(
        HttpContext context,
        IOperationAuditStore auditStore,
        CancellationToken cancellationToken)
    {
        var query = context.Request.Query;
        var applicationCode = GetOptionalValue(query, "application_code");
        var executionId = ParseOptionalGuid(query, "execution_id");
        var targetEntityId = GetOptionalValue(query, "target_entity_id");
        var targetRecordId = ParseOptionalGuid(query, "target_record_id");
        var principalId = ParseOptionalGuid(query, "principal_id");
        var limit = ParseLimit(query);
        var offset = ParseOffset(query);

        var page = await auditStore
            .QueryAsync(
                new OperationAuditQuery
                {
                    ApplicationCode = applicationCode,
                    ExecutionId = executionId,
                    TargetEntityId = targetEntityId,
                    TargetRecordId = targetRecordId,
                    PrincipalId = principalId,
                    Limit = limit,
                    Offset = offset
                },
                cancellationToken)
            .ConfigureAwait(false);

        return Results.Ok(OperationAuditListResponse.From(page));
    }

    private static string? GetOptionalValue(IQueryCollection query, string name)
    {
        var value = query[name].ToString();
        return string.IsNullOrWhiteSpace(value) ? null : value.Trim();
    }

    private static Guid? ParseOptionalGuid(IQueryCollection query, string name)
    {
        var raw = GetOptionalValue(query, name);
        if (raw is null)
        {
            return null;
        }

        if (!Guid.TryParse(raw, out var value) || value == Guid.Empty)
        {
            throw new OperationException(
                OperationErrorCodes.InputInvalid,
                $"Query parameter '{name}' must be a valid non-empty UUID.",
                400);
        }

        return value;
    }

    private static int ParseLimit(IQueryCollection query)
    {
        var raw = GetOptionalValue(query, "limit");
        if (raw is null)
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

    private static int ParseOffset(IQueryCollection query)
    {
        var raw = GetOptionalValue(query, "offset");
        if (raw is null)
        {
            return 0;
        }

        if (!int.TryParse(raw, out var value) || value < 0)
        {
            throw new OperationException(
                OperationErrorCodes.InputInvalid,
                "Query parameter 'offset' must be a non-negative integer.",
                400);
        }

        return value;
    }
}
