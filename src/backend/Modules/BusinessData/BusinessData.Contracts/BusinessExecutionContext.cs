namespace LowCodePlatform.BusinessData.Contracts;

/// <summary>
/// Server-constructed execution context passed to BusinessData Runtime (DOC-020 Section 15.1).
/// Never trust principal/department/initiator identifiers supplied directly by clients.
/// </summary>
public interface IBusinessExecutionContext
{
    Guid ExecutionId { get; }
    Guid PrincipalId { get; }
    Guid InitiatorId { get; }
    Guid? CurrentDepartmentId { get; }
    string Source { get; }
    string CorrelationId { get; }
    string ApplicationReleaseId { get; }
}

public sealed class BusinessExecutionContext : IBusinessExecutionContext
{
    public required Guid ExecutionId { get; init; }
    public required Guid PrincipalId { get; init; }
    public required Guid InitiatorId { get; init; }
    public Guid? CurrentDepartmentId { get; init; }
    public required string Source { get; init; }
    public required string CorrelationId { get; init; }
    public string ApplicationReleaseId { get; init; } = string.Empty;
}
