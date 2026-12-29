using System.Text.Json;
using System.Text.Json.Nodes;
using LowCodePlatform.Operation.Contracts;
using LowCodePlatform.Workflow.Contracts;

namespace LowCodePlatform.Workflow.Application.Services;

/// <summary>
/// Mutable view over the persisted workflow instance context JSONB. Server-owned metadata lives
/// under the reserved <c>_workflow</c> property; user context fields remain at the root.
/// </summary>
internal sealed class WorkflowContext
{
    public const string MetadataKey = "_workflow";

    private readonly JsonObject _root;

    public WorkflowContext(JsonElement? context)
    {
        if (context is { ValueKind: JsonValueKind.Object } element)
        {
            _root = JsonNode.Parse(element.GetRawText())?.AsObject() ?? new JsonObject();
        }
        else
        {
            _root = new JsonObject();
        }

        if (_root[MetadataKey] is not JsonObject)
        {
            _root[MetadataKey] = new JsonObject();
        }
    }

    private JsonObject Metadata => (JsonObject)_root[MetadataKey]!;

    public void Set(string key, string? value) => _root[key] = value is null ? null : JsonValue.Create(value);

    public void Set(string key, JsonNode? value) => _root[key] = value;

    public void MergeObject(JsonElement? value)
    {
        if (value is not { ValueKind: JsonValueKind.Object } element)
        {
            return;
        }

        foreach (var property in element.EnumerateObject())
        {
            if (string.Equals(property.Name, MetadataKey, StringComparison.Ordinal))
            {
                continue;
            }

            _root[property.Name] = JsonNode.Parse(property.Value.GetRawText());
        }
    }

    public JsonElement? GetInputElement()
    {
        if (_root.TryGetPropertyValue("input", out var input) && input is not null)
        {
            return ToElement(input);
        }

        return null;
    }

    public string? ApplicationCode =>
        Metadata.TryGetPropertyValue("application_code", out var value) && value is JsonValue jsonValue
        && jsonValue.TryGetValue<string>(out var code)
            ? code
            : null;

    public Guid? TargetRecordId
    {
        get
        {
            if (Metadata.TryGetPropertyValue("target_record_id", out var value)
                && value is JsonValue jsonValue
                && jsonValue.TryGetValue<string>(out var text)
                && Guid.TryParse(text, out var id))
            {
                return id;
            }

            return null;
        }
    }

    public string? PrincipalId =>
        Metadata.TryGetPropertyValue("principal_id", out var value) && value is JsonValue jsonValue
        && jsonValue.TryGetValue<string>(out var text)
            ? text
            : null;

    public string? StepPrincipalId =>
        Metadata.TryGetPropertyValue("step_principal_id", out var value) && value is JsonValue jsonValue
        && jsonValue.TryGetValue<string>(out var text)
            ? text
            : null;

    public string? CorrelationId =>
        Metadata.TryGetPropertyValue("correlation_id", out var value) && value is JsonValue jsonValue
        && jsonValue.TryGetValue<string>(out var text)
            ? text
            : null;

    public string? TargetEntityId =>
        Metadata.TryGetPropertyValue("target_entity_id", out var value) && value is JsonValue jsonValue
        && jsonValue.TryGetValue<string>(out var text)
            ? text
            : null;

    public void SetMetadata(string key, JsonNode? value) => Metadata[key] = value;

    public void RecordOperationExecution(string stepId, OperationExecutionResult result)
    {
        var map = EnsureObject(Metadata, "operation_executions");
        var entry = new JsonObject
        {
            ["execution_id"] = result.ExecutionId == Guid.Empty ? null : result.ExecutionId.ToString("D"),
            ["operation_id"] = result.OperationId,
            ["operation_version"] = result.OperationVersion,
            ["status"] = result.Status,
            ["audit_id"] = result.AuditId?.ToString("D"),
            ["correlation_id"] = result.CorrelationId,
            ["error_code"] = result.Error?.Code,
            ["error_message"] = result.Error?.Message,
            ["completed_at"] = result.CompletedAt?.ToString("O")
        };
        if (result.Output is { } output)
        {
            entry["output"] = JsonNode.Parse(output.GetRawText());
        }

        if (result.Events.Count > 0)
        {
            var events = new JsonArray();
            foreach (var emitted in result.Events)
            {
                events.Add(new JsonObject
                {
                    ["event_type"] = emitted.EventType,
                    ["payload"] = emitted.Payload is { } payload ? JsonNode.Parse(payload.GetRawText()) : null
                });
            }

            entry["events"] = events;
        }

        map[stepId] = entry;
    }

    public void RecordOriginalFailure(string stepId, OperationExecutionResult result, DateTimeOffset failedAt)
    {
        var map = EnsureObject(Metadata, "original_failures");
        map[stepId] = new JsonObject
        {
            ["operation_id"] = result.OperationId,
            ["operation_version"] = result.OperationVersion,
            ["execution_id"] = result.ExecutionId == Guid.Empty ? null : result.ExecutionId.ToString("D"),
            ["status"] = result.Status,
            ["error_code"] = result.Error?.Code,
            ["error_message"] = result.Error?.Message,
            ["failed_at"] = failedAt.ToString("O")
        };
    }

    public void RecordCompensation(
        string stepId,
        string compensationOperationId,
        OperationExecutionResult result,
        DateTimeOffset attemptedAt)
    {
        var map = EnsureObject(Metadata, "compensations");
        var entry = new JsonObject
        {
            ["operation_id"] = compensationOperationId,
            ["operation_version"] = result.OperationVersion,
            ["execution_id"] = result.ExecutionId == Guid.Empty ? null : result.ExecutionId.ToString("D"),
            ["status"] = result.Status,
            ["error_code"] = result.Error?.Code,
            ["error_message"] = result.Error?.Message,
            ["attempted_at"] = attemptedAt.ToString("O")
        };
        if (result.Output is { } output)
        {
            entry["output"] = JsonNode.Parse(output.GetRawText());
        }

        map[stepId] = entry;
    }

    public void RecordTaskResult(string stepId, JsonElement? result)
    {
        var map = EnsureObject(Metadata, "task_results");
        map[stepId] = result is { } value ? JsonNode.Parse(value.GetRawText()) : null;
    }

    public void RecordEvent(string stepId, string eventId, JsonElement? payload, DateTimeOffset receivedAt)
    {
        var map = EnsureObject(Metadata, "events");
        map[stepId] = new JsonObject
        {
            ["event_id"] = eventId,
            ["payload"] = payload is { } value ? JsonNode.Parse(value.GetRawText()) : null,
            ["received_at"] = receivedAt.ToString("O")
        };
    }

    public void RecordMigration(
        int fromVersion,
        int toVersion,
        string approvedBy,
        string? approvalNote,
        DateTimeOffset migratedAt)
    {
        var migrations = Metadata["migrations"] as JsonArray;
        if (migrations is null)
        {
            migrations = new JsonArray();
            Metadata["migrations"] = migrations;
        }

        migrations.Add(new JsonObject
        {
            ["from_version"] = fromVersion,
            ["to_version"] = toVersion,
            ["approved_by"] = approvedBy,
            ["approval_note"] = approvalNote,
            ["migrated_at"] = migratedAt.ToString("O")
        });
    }

    public void RecordCancellation(Guid principalId, DateTimeOffset cancelledAt)
    {
        SetMetadata("cancellation", new JsonObject
        {
            ["cancelled_by"] = principalId.ToString("D"),
            ["cancelled_at"] = cancelledAt.ToString("O"),
            ["side_effect_policy"] = "completed_operations_are_not_rolled_back"
        });
    }

    public JsonElement ToElement() => ToElement(_root);

    private static JsonObject EnsureObject(JsonObject parent, string key)
    {
        if (parent[key] is JsonObject existing)
        {
            return existing;
        }

        var created = new JsonObject();
        parent[key] = created;
        return created;
    }

    private static JsonElement ToElement(JsonNode? node)
    {
        using var document = JsonDocument.Parse(node is null ? "null" : node.ToJsonString());
        return document.RootElement.Clone();
    }
}
