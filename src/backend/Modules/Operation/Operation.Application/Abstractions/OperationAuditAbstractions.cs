namespace LowCodePlatform.Operation.Application.Abstractions;

/// <summary>
/// Filter and pagination criteria for read-only audit queries. All filters are optional and
/// combined with logical AND. Ordering is deterministic: newest audit record first.
/// </summary>
public sealed record OperationAuditQuery
{
    public string? ApplicationCode { get; init; }

    public Guid? ApplicationId { get; init; }

    public Guid? ExecutionId { get; init; }

    public string? TargetEntityId { get; init; }

    public Guid? TargetRecordId { get; init; }

    public Guid? PrincipalId { get; init; }

    public int Limit { get; init; } = 50;

    public int Offset { get; init; }
}

public sealed record OperationAuditPage(
    IReadOnlyList<OperationAuditRecord> Items,
    int Limit,
    int Offset,
    bool HasMore);

/// <summary>
/// Read-only query model over the append-only <c>operation.audit_event</c> table.
/// Implementations live in Operation.Infrastructure; the application layer never touches Npgsql.
/// </summary>
public interface IOperationAuditStore
{
    Task<OperationAuditPage> QueryAsync(
        OperationAuditQuery query,
        CancellationToken cancellationToken = default);
}
