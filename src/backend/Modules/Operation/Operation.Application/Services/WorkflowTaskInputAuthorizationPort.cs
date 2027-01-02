using System.Text.Json;
using System.Text.Json.Nodes;
using LowCodePlatform.Authorization.Application.Abstractions;
using LowCodePlatform.Authorization.Contracts;
using LowCodePlatform.BusinessData.Application.Abstractions;
using LowCodePlatform.BusinessData.Contracts;
using LowCodePlatform.Operation.Application.Abstractions;
using LowCodePlatform.Operation.Contracts;

namespace LowCodePlatform.Operation.Application.Services;

/// <summary>
/// Resolves every entity_field binding against its exact published entity version and applies
/// the current A3 record-scope + field-write decision to the values actually supplied by the task.
/// Workflow-only values never enter the entity field authorization set.
/// </summary>
public sealed class WorkflowTaskInputAuthorizationPort : IWorkflowTaskInputAuthorizationPort
{
    private readonly IRecordIdentityResolver _identityResolver;
    private readonly IAuthorizationPdp _pdp;
    private readonly IRecordAuthorizationEvaluator _recordAuthorizationEvaluator;
    private readonly IFieldAccessEvaluator _fieldAccessEvaluator;
    private readonly IOperationTransactionRunner _transactions;

    public WorkflowTaskInputAuthorizationPort(
        IRecordIdentityResolver identityResolver,
        IAuthorizationPdp pdp,
        IRecordAuthorizationEvaluator recordAuthorizationEvaluator,
        IFieldAccessEvaluator fieldAccessEvaluator,
        IOperationTransactionRunner transactions)
    {
        _identityResolver = identityResolver ?? throw new ArgumentNullException(nameof(identityResolver));
        _pdp = pdp ?? throw new ArgumentNullException(nameof(pdp));
        _recordAuthorizationEvaluator = recordAuthorizationEvaluator ?? throw new ArgumentNullException(nameof(recordAuthorizationEvaluator));
        _fieldAccessEvaluator = fieldAccessEvaluator ?? throw new ArgumentNullException(nameof(fieldAccessEvaluator));
        _transactions = transactions ?? throw new ArgumentNullException(nameof(transactions));
    }

    public async Task ValidateAsync(
        string applicationCode,
        string authorizationAction,
        Guid applicationId,
        WorkflowTaskAuthorizationTarget taskTarget,
        JsonElement input,
        PrincipalContext principal,
        AuthorizationDecision? existingDecision = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(taskTarget);
        ArgumentNullException.ThrowIfNull(principal);
        if (string.IsNullOrWhiteSpace(applicationCode)
            || string.IsNullOrWhiteSpace(authorizationAction)
            || applicationId == Guid.Empty
            || taskTarget.ApplicationId != applicationId
            || input.ValueKind != JsonValueKind.Object)
        {
            throw AuthorizationException.Forbidden(
                AuthorizationErrorCodes.Forbidden,
                "Workflow task input authorization context is invalid.");
        }

        var schemaProperties = ReadSchemaProperties(taskTarget.TaskInputSchema);
        var bindings = taskTarget.InputPropertyBindings ?? [];
        var bindingByProperty = new Dictionary<string, OperationWorkflowTaskInputPropertyBinding>(StringComparer.Ordinal);
        foreach (var binding in bindings)
        {
            if (binding is null
                || string.IsNullOrWhiteSpace(binding.PropertyName)
                || !schemaProperties.Contains(binding.PropertyName)
                || !bindingByProperty.TryAdd(binding.PropertyName, binding))
            {
                throw AuthorizationException.Forbidden(
                    AuthorizationErrorCodes.Forbidden,
                    "Workflow task input property bindings are invalid.");
            }
        }

        if (bindingByProperty.Count != schemaProperties.Count
            || schemaProperties.Any(property => !bindingByProperty.ContainsKey(property)))
        {
            throw AuthorizationException.Forbidden(
                AuthorizationErrorCodes.Forbidden,
                "Every workflow task input property must have exactly one explicit binding.");
        }

        var suppliedProperties = input.EnumerateObject()
            .Select(property => property.Name)
            .ToHashSet(StringComparer.Ordinal);
        if (suppliedProperties.Any(property => !bindingByProperty.ContainsKey(property)))
        {
            throw AuthorizationException.Forbidden(
                AuthorizationErrorCodes.Forbidden,
                "Workflow task input contains an unbound property.");
        }

        var fieldsToWrite = new HashSet<string>(StringComparer.Ordinal);
        var boundFieldIds = new HashSet<string>(StringComparer.Ordinal);
        ResolvedEntityDefinition? resolvedEntity = null;
        foreach (var binding in bindings)
        {
            if (string.Equals(binding.Kind, "workflow_only", StringComparison.Ordinal))
            {
                if (binding.EntityId is not null
                    || binding.FieldId is not null
                    || binding.EntityDefinitionVersion is not null
                    || binding.Usage is not null)
                {
                    throw AuthorizationException.Forbidden(
                        AuthorizationErrorCodes.Forbidden,
                        "Workflow-only input bindings must not carry entity field metadata.");
                }
                continue;
            }

            if (!string.Equals(binding.Kind, "entity_field", StringComparison.Ordinal)
                || string.IsNullOrWhiteSpace(binding.EntityId)
                || string.IsNullOrWhiteSpace(binding.FieldId)
                || binding.EntityDefinitionVersion is not > 0
                || !string.Equals(binding.Usage, "write", StringComparison.Ordinal)
                || !string.Equals(binding.EntityId, taskTarget.TargetEntityId, StringComparison.Ordinal))
            {
                throw AuthorizationException.Forbidden(
                    AuthorizationErrorCodes.Forbidden,
                    "Entity-field input binding does not match the workflow task target or pinned write contract.");
            }

            ResolvedEntityDefinition entity;
            try
            {
                entity = await _identityResolver.ResolvePublishedEntityAsync(
                    applicationCode,
                    binding.EntityId!,
                    binding.EntityDefinitionVersion,
                    cancellationToken).ConfigureAwait(false);
            }
            catch (BusinessDataException exception) when (exception.HttpStatusCode is >= 400 and < 500)
            {
                throw AuthorizationException.PolicyInvalid(
                    "The entity-field input binding references an unavailable pinned entity definition.");
            }
            catch (BusinessDataException exception)
            {
                throw AuthorizationException.ServiceUnavailable(
                    "The pinned entity definition service is temporarily unavailable.",
                    exception);
            }

            if (entity.ApplicationDbId != applicationId
                || !string.Equals(entity.EntityCode, binding.EntityId, StringComparison.Ordinal)
                || entity.DefinitionVersion != binding.EntityDefinitionVersion
                || (resolvedEntity is not null
                    && (resolvedEntity.EntityDbId != entity.EntityDbId
                        || resolvedEntity.DefinitionVersion != entity.DefinitionVersion))
                || !EntityContainsWritableField(entity, binding.FieldId))
            {
                throw AuthorizationException.Forbidden(
                    AuthorizationErrorCodes.Forbidden,
                    "Pinned entity definition or field binding is unavailable.");
            }

            if (!boundFieldIds.Add(binding.FieldId))
            {
                throw AuthorizationException.Forbidden(
                    AuthorizationErrorCodes.Forbidden,
                    "Multiple workflow task input properties must not bind to the same entity field.");
            }

            resolvedEntity ??= entity;
            if (suppliedProperties.Contains(binding.PropertyName))
                fieldsToWrite.Add(binding.FieldId);
        }

        if (fieldsToWrite.Count == 0)
            return;

        if (resolvedEntity is null || taskTarget.TargetRecordId is not { } targetRecordId)
        {
            throw AuthorizationException.Forbidden(
                AuthorizationErrorCodes.Forbidden,
                "Entity-field task input requires an authorized target record.");
        }

        var decision = existingDecision ?? await _pdp.EvaluateAsync(
            new AuthorizationRequest(
                principal,
                applicationId,
                applicationCode,
                taskTarget.TargetEntityId!,
                authorizationAction),
            cancellationToken).ConfigureAwait(false);
        if (decision.Decision != AuthorizationDecisionType.Permit)
        {
            throw AuthorizationException.Forbidden(
                AuthorizationErrorCodes.Forbidden,
                "The principal is not authorized to write the workflow task's target entity.");
        }

        var entityDbId = resolvedEntity.EntityDbId;
        var snapshot = await _transactions.ExecuteAsync(
            (transaction, token) => transaction.GetRecordSnapshotAsync(
                applicationId,
                entityDbId,
                targetRecordId,
                token),
            cancellationToken).ConfigureAwait(false);
        if (snapshot is null)
        {
            throw AuthorizationException.ResourceMismatch("Workflow task target record is unavailable.");
        }
        if (snapshot.DefinitionVersion != resolvedEntity.DefinitionVersion)
        {
            throw AuthorizationException.PolicyInvalid(
                "The workflow task target record definition version does not match the pinned field binding.");
        }

        var recordDecision = _recordAuthorizationEvaluator.Evaluate(
            new RecordAuthorizationContext(
                principal,
                decision,
                new RecordAuthorizationResource(
                    snapshot.Id,
                    snapshot.OwnerDepartmentId,
                    snapshot.OwnerUserId,
                    snapshot.CreatedBy),
                fieldsToWrite));
        if (!recordDecision.Allowed)
        {
            throw AuthorizationException.Forbidden(
                recordDecision.DenyCode ?? AuthorizationErrorCodes.Forbidden,
                recordDecision.DenyMessage ?? "The principal is not authorized to write one or more workflow task fields.");
        }
    }

    public async Task<JsonElement?> ProjectResultForReadAsync(
        string applicationCode,
        Guid applicationId,
        WorkflowTaskAuthorizationTarget taskTarget,
        JsonElement? result,
        PrincipalContext principal,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(taskTarget);
        ArgumentNullException.ThrowIfNull(principal);
        if (result is null || result.Value.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined)
            return result;
        if (result.Value.ValueKind != JsonValueKind.Object)
            return null;

        var bindings = taskTarget.InputPropertyBindings ?? [];
        var entityBindings = bindings
            .Where(binding => string.Equals(binding.Kind, "entity_field", StringComparison.Ordinal))
            .ToArray();
        if (entityBindings.Length == 0)
            return result;

        var output = JsonNode.Parse(result.Value.GetRawText()) as JsonObject;
        if (output is null)
            return null;

        var bindingNames = bindings
            .Where(binding => binding is not null && !string.IsNullOrWhiteSpace(binding.PropertyName))
            .Select(binding => binding.PropertyName!)
            .ToHashSet(StringComparer.Ordinal);
        foreach (var propertyName in output.Select(pair => pair.Key).ToArray())
        {
            if (!bindingNames.Contains(propertyName))
                output.Remove(propertyName);
        }

        void RedactEntityProperties()
        {
            foreach (var binding in entityBindings)
            {
                if (!string.IsNullOrWhiteSpace(binding.PropertyName))
                    output.Remove(binding.PropertyName);
            }
        }

        if (string.IsNullOrWhiteSpace(applicationCode)
            || applicationId == Guid.Empty
            || taskTarget.ApplicationId != applicationId
            || string.IsNullOrWhiteSpace(taskTarget.TargetEntityId)
            || taskTarget.TargetRecordId is not { } targetRecordId)
        {
            RedactEntityProperties();
            return ToJsonElement(output);
        }

        ResolvedEntityDefinition? resolvedEntity = null;
        var fieldIds = new HashSet<string>(StringComparer.Ordinal);
        var projectionBindings = new List<(string PropertyName, string FieldId)>();
        foreach (var binding in entityBindings)
        {
            var propertyName = binding.PropertyName;
            var entityId = binding.EntityId;
            var fieldId = binding.FieldId;
            if (string.IsNullOrWhiteSpace(propertyName)
                || string.IsNullOrWhiteSpace(entityId)
                || string.IsNullOrWhiteSpace(fieldId)
                || binding.EntityDefinitionVersion is not > 0
                || !string.Equals(binding.Usage, "write", StringComparison.Ordinal)
                || !string.Equals(entityId, taskTarget.TargetEntityId, StringComparison.Ordinal)
                || !fieldIds.Add(fieldId))
            {
                RedactEntityProperties();
                return ToJsonElement(output);
            }

            projectionBindings.Add((propertyName, fieldId));
            ResolvedEntityDefinition entity;
            try
            {
                entity = await _identityResolver.ResolvePublishedEntityAsync(
                    applicationCode,
                    entityId!,
                    binding.EntityDefinitionVersion,
                    cancellationToken).ConfigureAwait(false);
            }
            catch (BusinessDataException exception) when (exception.HttpStatusCode is >= 400 and < 500)
            {
                RedactEntityProperties();
                return ToJsonElement(output);
            }
            catch (BusinessDataException exception)
            {
                throw AuthorizationException.ServiceUnavailable(
                    "The pinned entity definition service is temporarily unavailable.",
                    exception);
            }

            if (entity.ApplicationDbId != applicationId
                || !string.Equals(entity.EntityCode, entityId, StringComparison.Ordinal)
                || entity.DefinitionVersion != binding.EntityDefinitionVersion
                || !EntityContainsField(entity, fieldId)
                || (resolvedEntity is not null
                    && (resolvedEntity.EntityDbId != entity.EntityDbId
                        || resolvedEntity.DefinitionVersion != entity.DefinitionVersion)))
            {
                RedactEntityProperties();
                return ToJsonElement(output);
            }

            resolvedEntity ??= entity;
        }

        if (resolvedEntity is null)
        {
            RedactEntityProperties();
            return ToJsonElement(output);
        }

        var decision = await _pdp.EvaluateAsync(
            new AuthorizationRequest(
                principal,
                applicationId,
                applicationCode,
                taskTarget.TargetEntityId,
                "read"),
            cancellationToken).ConfigureAwait(false);
        if (decision.Decision != AuthorizationDecisionType.Permit)
        {
            RedactEntityProperties();
            return ToJsonElement(output);
        }

        var snapshot = await _transactions.ExecuteAsync(
            (transaction, token) => transaction.GetRecordSnapshotAsync(
                applicationId,
                resolvedEntity.EntityDbId,
                targetRecordId,
                token),
            cancellationToken).ConfigureAwait(false);
        if (snapshot is null || snapshot.DefinitionVersion != resolvedEntity.DefinitionVersion)
        {
            RedactEntityProperties();
            return ToJsonElement(output);
        }

        var recordDecision = _recordAuthorizationEvaluator.Evaluate(
            new RecordAuthorizationContext(
                principal,
                decision,
                new RecordAuthorizationResource(
                    snapshot.Id,
                    snapshot.OwnerDepartmentId,
                    snapshot.OwnerUserId,
                    snapshot.CreatedBy),
                []));
        if (!recordDecision.Allowed)
        {
            RedactEntityProperties();
            return ToJsonElement(output);
        }

        var fieldValues = new JsonObject();
        foreach (var binding in projectionBindings)
        {
            if (output.TryGetPropertyValue(binding.PropertyName, out var value))
                fieldValues[binding.FieldId] = value?.DeepClone();
        }

        var projectedFields = _fieldAccessEvaluator.ProjectReadableData(
            decision.FieldPolicies,
            ToJsonElement(fieldValues));
        foreach (var binding in projectionBindings)
        {
            if (projectedFields.TryGetProperty(binding.FieldId, out var readableValue))
                output[binding.PropertyName] = JsonNode.Parse(readableValue.GetRawText());
            else
                output.Remove(binding.PropertyName);
        }

        return ToJsonElement(output);
    }

    private static bool EntityContainsField(ResolvedEntityDefinition entity, string fieldId)
    {
        var content = entity.EntityRecord.Document.Content;
        return content.ValueKind == JsonValueKind.Object
            && content.TryGetProperty("fields", out var fields)
            && fields.ValueKind == JsonValueKind.Array
            && fields.EnumerateArray().Any(field =>
                field.ValueKind == JsonValueKind.Object
                && field.TryGetProperty("field_id", out var id)
                && id.ValueKind == JsonValueKind.String
                && string.Equals(id.GetString(), fieldId, StringComparison.Ordinal));
    }

    private static JsonElement ToJsonElement(JsonNode node)
    {
        using var document = JsonDocument.Parse(node.ToJsonString());
        return document.RootElement.Clone();
    }

    private static HashSet<string> ReadSchemaProperties(JsonElement? inputSchema)
    {
        if (inputSchema is null)
            return new HashSet<string>(StringComparer.Ordinal);
        var schema = inputSchema.Value;
        if (schema.ValueKind != JsonValueKind.Object)
            throw AuthorizationException.Forbidden(
                AuthorizationErrorCodes.Forbidden,
                "Workflow task input schema is invalid.");
        if (!schema.TryGetProperty("properties", out var properties))
            return new HashSet<string>(StringComparer.Ordinal);
        if (properties.ValueKind != JsonValueKind.Object)
            throw AuthorizationException.Forbidden(
                AuthorizationErrorCodes.Forbidden,
                "Workflow task input schema properties are invalid.");
        return properties.EnumerateObject().Select(property => property.Name).ToHashSet(StringComparer.Ordinal);
    }

    private static bool EntityContainsWritableField(ResolvedEntityDefinition entity, string fieldId)
    {
        var content = entity.EntityRecord.Document.Content;
        if (content.ValueKind != JsonValueKind.Object
            || !content.TryGetProperty("fields", out var fields)
            || fields.ValueKind != JsonValueKind.Array)
            return false;

        foreach (var field in fields.EnumerateArray())
        {
            if (field.ValueKind != JsonValueKind.Object
                || !field.TryGetProperty("field_id", out var id)
                || id.ValueKind != JsonValueKind.String
                || !string.Equals(id.GetString(), fieldId, StringComparison.Ordinal))
                continue;

            if (field.TryGetProperty("readonly", out var readOnly)
                && readOnly.ValueKind == JsonValueKind.True)
                return false;
            if (field.TryGetProperty("computed", out _))
                return false;
            if (field.TryGetProperty("storage_hint", out var storageHint)
                && storageHint.ValueKind == JsonValueKind.Object
                && storageHint.TryGetProperty("strategy", out var strategy)
                && strategy.ValueKind == JsonValueKind.String
                && strategy.GetString() is "system_column" or "relation_table")
                return false;

            return true;
        }

        return false;
    }
}
