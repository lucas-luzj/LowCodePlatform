using System.Text.Json;

namespace LowCodePlatform.Operation.Application.Abstractions;

/// <summary>
/// Protects task completion input before it is placed in the durable Outbox payload.
/// </summary>
public interface IWorkflowTaskInputProtector
{
    string Protect(JsonElement input, Guid applicationId, Guid operationExecutionId);
    JsonElement Unprotect(string protectedPayload, Guid applicationId, Guid operationExecutionId);
}
