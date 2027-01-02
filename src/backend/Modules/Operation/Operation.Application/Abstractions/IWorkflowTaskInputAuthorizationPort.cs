using System.Text.Json;
using LowCodePlatform.Authorization.Contracts;

namespace LowCodePlatform.Operation.Application.Abstractions;

/// <summary>
/// Validates a Workflow task's frozen input-property bindings and applies current A3
/// record/field write authorization. An existing decision may be supplied at acceptance;
/// consumers pass null to force a fresh PDP evaluation.
/// </summary>
public interface IWorkflowTaskInputAuthorizationPort
{
    Task ValidateAsync(
        string applicationCode,
        string authorizationAction,
        Guid applicationId,
        WorkflowTaskAuthorizationTarget taskTarget,
        JsonElement input,
        PrincipalContext principal,
        AuthorizationDecision? existingDecision = null,
        CancellationToken cancellationToken = default);

    Task<JsonElement?> ProjectResultForReadAsync(
        string applicationCode,
        Guid applicationId,
        WorkflowTaskAuthorizationTarget taskTarget,
        JsonElement? result,
        PrincipalContext principal,
        CancellationToken cancellationToken = default);
}
