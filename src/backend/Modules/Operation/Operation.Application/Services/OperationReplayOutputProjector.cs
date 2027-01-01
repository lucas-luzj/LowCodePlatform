using System.Text.Json;
using System.Text.Json.Nodes;
using LowCodePlatform.Authorization.Application.Abstractions;
using LowCodePlatform.Authorization.Contracts;

namespace LowCodePlatform.Operation.Application.Services;

/// <summary>
/// Re-projects persisted operation output using the caller's current field read policy.
/// </summary>
public sealed class OperationReplayOutputProjector
{
    private static readonly HashSet<string> OutputProperties =
        new(["record_id", "version", "data", "deleted", "children"], StringComparer.Ordinal);

    private static readonly HashSet<string> EventPayloadProperties =
        new(["record_id", "version", "data", "operation_id", "operation_version"], StringComparer.Ordinal);

    private static readonly HashSet<string> AggregateProperties =
        new(["children", "relations", "related_entities", "related"], StringComparer.Ordinal);

    private readonly IFieldMasker _fieldMasker;
    private readonly IFieldAccessEvaluator _fieldAccessEvaluator;

    public OperationReplayOutputProjector(
        IFieldMasker fieldMasker,
        IFieldAccessEvaluator fieldAccessEvaluator)
    {
        _fieldMasker = fieldMasker ?? throw new ArgumentNullException(nameof(fieldMasker));
        _fieldAccessEvaluator = fieldAccessEvaluator
            ?? throw new ArgumentNullException(nameof(fieldAccessEvaluator));
    }

    public JsonElement ProjectOutput(
        JsonElement output,
        Guid expectedRecordId,
        IReadOnlyDictionary<string, FieldPolicyRule> fieldPolicies,
        IReadOnlyDictionary<string, IReadOnlyDictionary<string, FieldPolicyRule>>? childFieldPolicies = null)
    {
        ArgumentNullException.ThrowIfNull(fieldPolicies);
        var root = RequireObject(output, OutputProperties);
        if (root.ContainsKey("deleted"))
        {
            return ToJsonElement(ProjectDeleteEnvelope(root, expectedRecordId));
        }

        if (root.ContainsKey("children") && childFieldPolicies is null)
        {
            throw ProjectionFailure();
        }

        var projected = ProjectRecordEnvelope(root, expectedRecordId, fieldPolicies);
        if (root.TryGetPropertyValue("children", out var childrenNode))
        {
            projected["children"] = ProjectChildren(childrenNode, childFieldPolicies!);
        }

        return ToJsonElement(projected);
    }

    public JsonElement ProjectEventPayload(
        JsonElement payload,
        Guid expectedRecordId,
        string expectedOperationId,
        int expectedOperationVersion,
        IReadOnlyDictionary<string, FieldPolicyRule> fieldPolicies)
    {
        ArgumentNullException.ThrowIfNull(fieldPolicies);
        var root = RequireObject(payload, EventPayloadProperties);

        if (!root.TryGetPropertyValue("operation_id", out var operationIdNode)
            || operationIdNode is not JsonValue operationIdValue
            || !operationIdValue.TryGetValue<string>(out var operationId)
            || !string.Equals(operationId, expectedOperationId, StringComparison.Ordinal)
            || !root.TryGetPropertyValue("operation_version", out var operationVersionNode)
            || operationVersionNode is not JsonValue operationVersionValue
            || !operationVersionValue.TryGetValue<int>(out var operationVersion)
            || operationVersion != expectedOperationVersion)
        {
            throw ProjectionFailure();
        }

        var projected = ProjectRecordEnvelope(root, expectedRecordId, fieldPolicies);
        projected["operation_id"] = expectedOperationId;
        projected["operation_version"] = expectedOperationVersion;
        return ToJsonElement(projected);
    }

    private static JsonObject ProjectDeleteEnvelope(JsonObject root, Guid expectedRecordId)
    {
        if (root.ContainsKey("version") || root.ContainsKey("data") || root.ContainsKey("children")
            || !root.TryGetPropertyValue("record_id", out var recordIdNode)
            || recordIdNode is not JsonValue recordIdValue
            || !recordIdValue.TryGetValue<string>(out var recordIdText)
            || !Guid.TryParse(recordIdText, out var recordId)
            || recordId != expectedRecordId
            || !root.TryGetPropertyValue("deleted", out var deletedNode)
            || deletedNode is not JsonValue deletedValue
            || !deletedValue.TryGetValue<bool>(out var deleted)
            || !deleted)
        {
            throw ProjectionFailure();
        }

        return new JsonObject
        {
            ["record_id"] = expectedRecordId.ToString("D"),
            ["deleted"] = true
        };
    }

    private JsonObject ProjectChildren(
        JsonNode? childrenNode,
        IReadOnlyDictionary<string, IReadOnlyDictionary<string, FieldPolicyRule>> childFieldPolicies)
    {
        if (childrenNode is not JsonObject children)
        {
            throw ProjectionFailure();
        }

        var projectedChildren = new JsonObject();
        foreach (var (relationshipId, collectionNode) in children)
        {
            if (collectionNode is not JsonArray collection
                || !childFieldPolicies.TryGetValue(relationshipId, out var policies))
            {
                throw ProjectionFailure();
            }

            var projectedCollection = new JsonArray();
            foreach (var item in collection)
            {
                if (item is not JsonObject itemObject
                    || !itemObject.TryGetPropertyValue("record_id", out var recordIdNode)
                    || recordIdNode is not JsonValue recordIdValue
                    || !recordIdValue.TryGetValue<string>(out var recordIdText)
                    || !Guid.TryParse(recordIdText, out var childRecordId))
                {
                    throw ProjectionFailure();
                }

                if (itemObject.TryGetPropertyValue("deleted", out var deletedNode))
                {
                    if (itemObject.Count != 2
                        || deletedNode is not JsonValue deletedValue
                        || !deletedValue.TryGetValue<bool>(out var deleted)
                        || !deleted)
                    {
                        throw ProjectionFailure();
                    }

                    projectedCollection.Add(new JsonObject
                    {
                        ["record_id"] = childRecordId.ToString("D"),
                        ["deleted"] = true
                    });
                    continue;
                }

                projectedCollection.Add(ProjectRecordEnvelope(itemObject, childRecordId, policies));
            }

            projectedChildren[relationshipId] = projectedCollection;
        }

        return projectedChildren;
    }

    private JsonObject ProjectRecordEnvelope(
        JsonObject root,
        Guid expectedRecordId,
        IReadOnlyDictionary<string, FieldPolicyRule> fieldPolicies)
    {
        if (!root.TryGetPropertyValue("record_id", out var recordIdNode)
            || recordIdNode is not JsonValue recordIdValue
            || !recordIdValue.TryGetValue<string>(out var recordIdText)
            || !Guid.TryParse(recordIdText, out var recordId)
            || recordId != expectedRecordId
            || !root.TryGetPropertyValue("version", out var versionNode)
            || versionNode is not JsonValue versionValue
            || !versionValue.TryGetValue<long>(out var version))
        {
            throw ProjectionFailure();
        }

        if (!root.TryGetPropertyValue("data", out var dataNode)
            || dataNode is not JsonObject data)
        {
            throw ProjectionFailure();
        }

        var projectedData = new JsonObject();
        foreach (var (fieldId, valueNode) in data)
        {
            var policy = ResolvePolicy(fieldPolicies, fieldId);
            if (policy is not null && !Enum.IsDefined(policy.Level))
            {
                throw ProjectionFailure();
            }

            // Single authoritative A3 read decision (Hidden/WriteOnly/Masked/usages whitelist).
            if (!_fieldAccessEvaluator.IsFieldAllowed(fieldPolicies, fieldId, FieldAccessPurpose.Read))
            {
                continue;
            }

            if (policy?.Level == FieldPermissionLevel.Masked)
            {
                projectedData[fieldId] = valueNode is null
                    ? null
                    : ProjectMaskedValue(valueNode, policy.MaskStrategy);
                continue;
            }

            if (AggregateProperties.Contains(fieldId) || ContainsRelatedEntity(valueNode))
            {
                throw ProjectionFailure();
            }

            projectedData[fieldId] = valueNode?.DeepClone();
        }

        return new JsonObject
        {
            ["record_id"] = expectedRecordId.ToString("D"),
            ["version"] = version,
            ["data"] = projectedData
        };
    }

    private JsonValue ProjectMaskedValue(JsonNode value, string? maskStrategy)
    {
        try
        {
            var raw = value.GetValueKind() == JsonValueKind.String
                ? value.GetValue<string>() ?? string.Empty
                : value.ToJsonString();
            return JsonValue.Create(_fieldMasker.Mask(raw, maskStrategy))!;
        }
        catch (Exception exception) when (exception is not OperationReplayOutputProjectionException)
        {
            throw new OperationReplayOutputProjectionException(
                "A persisted field could not be safely masked.",
                exception);
        }
    }

    private static JsonObject RequireObject(JsonElement element, HashSet<string> allowedProperties)
    {
        if (element.ValueKind != JsonValueKind.Object)
        {
            throw ProjectionFailure();
        }

        JsonObject root;
        try
        {
            root = JsonNode.Parse(element.GetRawText()) as JsonObject ?? throw ProjectionFailure();
        }
        catch (OperationReplayOutputProjectionException)
        {
            throw;
        }
        catch (Exception exception)
        {
            throw new OperationReplayOutputProjectionException(
                "Persisted operation output cannot be safely projected.",
                exception);
        }

        if (root.Any(pair => !allowedProperties.Contains(pair.Key)))
        {
            throw ProjectionFailure();
        }

        return root;
    }

    private static FieldPolicyRule? ResolvePolicy(
        IReadOnlyDictionary<string, FieldPolicyRule> fieldPolicies,
        string fieldId)
    {
        if (fieldPolicies.TryGetValue(fieldId, out var rule))
        {
            return rule;
        }

        foreach (var (key, candidate) in fieldPolicies)
        {
            if (string.Equals(key, fieldId, StringComparison.Ordinal))
            {
                return candidate;
            }
        }

        return null;
    }

    private static bool ContainsRelatedEntity(JsonNode? node)
    {
        if (node is JsonArray array)
        {
            return array.Any(ContainsRelatedEntity);
        }

        if (node is not JsonObject obj)
        {
            return false;
        }

        var looksLikeRecord = obj.ContainsKey("data")
            && (obj.ContainsKey("record_id")
                || obj.ContainsKey("id")
                || obj.ContainsKey("entity_id")
                || obj.ContainsKey("entity_code")
                || obj.ContainsKey("version"));
        if (looksLikeRecord || obj.Any(pair => AggregateProperties.Contains(pair.Key)))
        {
            return true;
        }

        return obj.Any(pair => ContainsRelatedEntity(pair.Value));
    }

    private static JsonElement ToJsonElement(JsonNode node)
    {
        using var document = JsonDocument.Parse(node.ToJsonString());
        return document.RootElement.Clone();
    }

    private static OperationReplayOutputProjectionException ProjectionFailure() =>
        new("Persisted operation output cannot be safely projected.");
}

public sealed class OperationReplayOutputProjectionException : Exception
{
    public OperationReplayOutputProjectionException(string message)
        : base(message)
    {
    }

    public OperationReplayOutputProjectionException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}
