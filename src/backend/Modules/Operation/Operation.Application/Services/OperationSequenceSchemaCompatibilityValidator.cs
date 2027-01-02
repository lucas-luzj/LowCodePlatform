using System.Text.Json;
using System.Text.Json.Nodes;
using LowCodePlatform.Operation.Contracts;
using LowCodePlatform.Operation.Domain.Operations;

namespace LowCodePlatform.Operation.Application.Services;

/// <summary>
/// Performs fail-closed structural and JSON-type compatibility checks for sequence mappings
/// before any child Operation is executed. Runtime input validation remains authoritative.
/// </summary>
public static class OperationSequenceSchemaCompatibilityValidator
{
    public static void Validate(
        OperationDefinition parent,
        IReadOnlyList<OperationSequenceResolvedStep> steps)
    {
        ArgumentNullException.ThrowIfNull(parent);
        ArgumentNullException.ThrowIfNull(steps);
        if (steps.Count == 0)
            throw new OperationSequenceDefinitionException("An operation_sequence must contain at least one step.");

        var projectedSchemas = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        var requiresCompensation = string.Equals(
            parent.BusinessAction?.FailurePolicy,
            "compensate",
            StringComparison.Ordinal);

        foreach (var step in steps)
        {
            if (requiresCompensation && step.Binding.Compensation is null)
                throw new OperationSequenceDefinitionException(
                    $"Step '{step.Binding.StepId}' must declare compensation when failure_policy=compensate.");

            foreach (var mapping in step.Binding.InputMapping)
            {
                var sourceSchema = ResolveSourceSchema(mapping.Source, parent.InputSchema, projectedSchemas);
                ValidateObjectConstructibleTarget(step.Definition.InputSchema, mapping.TargetPointer, $"Step '{step.Binding.StepId}'");
                var targetSchema = ResolveSchemaPointer(step.Definition.InputSchema, mapping.TargetPointer);
                EnsureCompatible(sourceSchema, targetSchema, $"Step '{step.Binding.StepId}' input mapping '{mapping.TargetPointer}'");
            }
            ValidateRequiredInputFields(
                step.Definition.InputSchema,
                step.Binding.InputMapping,
                $"Step '{step.Binding.StepId}'");

            if (step.Binding.TargetMapping is { } targetMapping)
            {
                if (!string.Equals(targetMapping.EntityId, step.Definition.Target.EntityId, StringComparison.Ordinal))
                    throw new OperationSequenceDefinitionException(
                        $"Step '{step.Binding.StepId}' target_mapping.entity_id must match its pinned Operation target entity.");
                var recordIdSchema = ResolveSourceSchema(targetMapping.RecordId, parent.InputSchema, projectedSchemas);
                EnsureAllowedTypes(
                    recordIdSchema,
                    $"Step '{step.Binding.StepId}' target record mapping",
                    step.Definition.IsCreate ? "null" : "string");
            }
            else if (step.Definition.IsCreate)
            {
                throw new OperationSequenceDefinitionException(
                    $"Create step '{step.Binding.StepId}' must explicitly map a null target record id.");
            }
            else if (!string.Equals(parent.Target.EntityId, step.Definition.Target.EntityId, StringComparison.Ordinal))
            {
                throw new OperationSequenceDefinitionException(
                    $"Step '{step.Binding.StepId}' must explicitly map a target because its entity differs from the parent target.");
            }

            if (RequiresExpectedVersion(step.Definition) && step.Binding.ExpectedVersionMapping is null)
                throw new OperationSequenceDefinitionException(
                    $"Step '{step.Binding.StepId}' must map expected_version because its pinned Operation requires version concurrency.");

            if (step.Binding.ExpectedVersionMapping is { } expectedVersion)
            {
                var expectedVersionSchema = ResolveSourceSchema(expectedVersion, parent.InputSchema, projectedSchemas);
                if (RequiresExpectedVersion(step.Definition))
                    EnsureAllowedTypes(
                        expectedVersionSchema,
                        $"Step '{step.Binding.StepId}' expected_version mapping",
                        "integer");
                else
                    EnsureAllowedTypes(
                        expectedVersionSchema,
                        $"Step '{step.Binding.StepId}' expected_version mapping",
                        "integer",
                        "null");
            }

            var projected = BuildProjectedSchema(step);
            projectedSchemas.Add(step.Binding.StepId, projected);
        }

        // A step's compensation is only guaranteed to run after that step and its
        // predecessors have completed. Future step outputs are not guaranteed to exist
        // when an earlier step must be compensated.
        var compensationAvailableSchemas = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        foreach (var step in steps)
        {
            compensationAvailableSchemas.Add(
                step.Binding.StepId,
                projectedSchemas[step.Binding.StepId]);
            if (step.Binding.Compensation is not { } compensation || step.CompensationDefinition is null)
                continue;

            foreach (var mapping in compensation.InputMapping)
            {
                var sourceSchema = ResolveSourceSchema(mapping.Source, parent.InputSchema, compensationAvailableSchemas);
                ValidateObjectConstructibleTarget(
                    step.CompensationDefinition.InputSchema,
                    mapping.TargetPointer,
                    $"Step '{step.Binding.StepId}' compensation");
                var targetSchema = ResolveSchemaPointer(step.CompensationDefinition.InputSchema, mapping.TargetPointer);
                EnsureCompatible(sourceSchema, targetSchema, $"Step '{step.Binding.StepId}' compensation input mapping '{mapping.TargetPointer}'");
            }
            ValidateRequiredInputFields(
                step.CompensationDefinition.InputSchema,
                compensation.InputMapping,
                $"Step '{step.Binding.StepId}' compensation");

            if (step.Binding.TargetMapping is not null && compensation.TargetMapping is null)
                throw new OperationSequenceDefinitionException(
                    $"Step '{step.Binding.StepId}' compensation must explicitly map the target because the forward step overrides the parent target.");

            if (step.Definition.IsCreate
                && (compensation.TargetMapping is null
                    || !string.Equals(compensation.TargetMapping.RecordId.Kind, "step_output_ref", StringComparison.Ordinal)
                    || !string.Equals(compensation.TargetMapping.RecordId.StepId, step.Binding.StepId, StringComparison.Ordinal)))
                throw new OperationSequenceDefinitionException(
                    $"Compensation for create step '{step.Binding.StepId}' must map the created record id from that step's projected output.");

            if (step.Definition.IsCreate
                && !string.Equals(
                    step.CompensationDefinition.Target.EntityId,
                    step.Definition.Target.EntityId,
                    StringComparison.Ordinal))
                throw new OperationSequenceDefinitionException(
                    $"Compensation for create step '{step.Binding.StepId}' must target the same entity as the created record.");

            if (compensation.TargetMapping is { } targetMapping)
            {
                if (!string.Equals(targetMapping.EntityId, step.CompensationDefinition.Target.EntityId, StringComparison.Ordinal))
                    throw new OperationSequenceDefinitionException(
                        $"Step '{step.Binding.StepId}' compensation target entity does not match its pinned Operation target.");
                var recordIdSchema = ResolveSourceSchema(targetMapping.RecordId, parent.InputSchema, compensationAvailableSchemas);
                EnsureAllowedTypes(
                    recordIdSchema,
                    $"Step '{step.Binding.StepId}' compensation target record mapping",
                    step.CompensationDefinition.IsCreate ? "null" : "string");
            }
            else if (step.CompensationDefinition.IsCreate)
            {
                throw new OperationSequenceDefinitionException(
                    $"Create compensation for step '{step.Binding.StepId}' must explicitly map a null target record id.");
            }
            else if (!string.Equals(parent.Target.EntityId, step.CompensationDefinition.Target.EntityId, StringComparison.Ordinal))
            {
                throw new OperationSequenceDefinitionException(
                    $"Step '{step.Binding.StepId}' compensation must explicitly map a target because its entity differs from the parent target.");
            }

            if (RequiresExpectedVersion(step.CompensationDefinition)
                && compensation.ExpectedVersionMapping is null)
                throw new OperationSequenceDefinitionException(
                    $"Step '{step.Binding.StepId}' compensation must map expected_version because its pinned Operation requires version concurrency.");

            if (compensation.ExpectedVersionMapping is { } expectedVersion)
            {
                var expectedVersionSchema = ResolveSourceSchema(expectedVersion, parent.InputSchema, compensationAvailableSchemas);
                if (RequiresExpectedVersion(step.CompensationDefinition))
                    EnsureAllowedTypes(
                        expectedVersionSchema,
                        $"Step '{step.Binding.StepId}' compensation expected_version mapping",
                        "integer");
                else
                    EnsureAllowedTypes(
                        expectedVersionSchema,
                        $"Step '{step.Binding.StepId}' compensation expected_version mapping",
                        "integer",
                        "null");
            }
        }

        ValidateFinalOutput(parent.OutputSchema, steps[^1]);
    }

    private static void ValidateObjectConstructibleTarget(
        JsonElement inputSchema,
        string targetPointer,
        string description)
    {
        var current = inputSchema;
        foreach (var token in ParsePointer(targetPointer))
        {
            if (GetTypes(current)?.Contains("array") == true)
                throw new OperationSequenceDefinitionException(
                    $"{description} mapping target '{targetPointer}' cannot address an array item; map the array value as a whole.");

            if (current.ValueKind != JsonValueKind.Object
                || !current.TryGetProperty("properties", out var properties)
                || properties.ValueKind != JsonValueKind.Object
                || !properties.TryGetProperty(token, out var propertySchema))
                throw new OperationSequenceDefinitionException(
                    $"{description} mapping target '{targetPointer}' is not constructible from an object input.");

            current = propertySchema;
        }
    }

    private static void ValidateRequiredInputFields(
        JsonElement inputSchema,
        IReadOnlyList<OperationSequenceInputMapping> mappings,
        string description)
    {
        var targetPaths = mappings
            .Select(mapping => (IReadOnlyList<string>)ParsePointer(mapping.TargetPointer))
            .ToArray();
        for (var left = 0; left < targetPaths.Length; left++)
        {
            for (var right = left + 1; right < targetPaths.Length; right++)
            {
                if (PathsOverlap(targetPaths[left], targetPaths[right]))
                    throw new OperationSequenceDefinitionException(
                        $"{description} contains overlapping input mapping target paths.");
            }
        }
        ValidateRequiredObjectProperties(inputSchema, [], targetPaths, description);
    }

    private static void ValidateRequiredObjectProperties(
        JsonElement schema,
        IReadOnlyList<string> currentPath,
        IReadOnlyList<IReadOnlyList<string>> targetPaths,
        string description)
    {
        if (schema.ValueKind != JsonValueKind.Object)
            return;

        var requiredProperties = schema.TryGetProperty("required", out var required)
            && required.ValueKind == JsonValueKind.Array
                ? required.EnumerateArray()
                    .Where(item => item.ValueKind == JsonValueKind.String)
                    .Select(item => item.GetString()!)
                    .ToHashSet(StringComparer.Ordinal)
                : new HashSet<string>(StringComparer.Ordinal);

        foreach (var property in requiredProperties)
        {
            var requiredPath = currentPath.Append(property).ToArray();
            if (!targetPaths.Any(path => PathsEqual(path, requiredPath))
                && !targetPaths.Any(path => IsPathPrefix(requiredPath, path)))
            {
                throw new OperationSequenceDefinitionException(
                    $"{description} does not map required input property '{string.Join("/", requiredPath)}'.");
            }
        }

        var nestedProperties = targetPaths
            .Where(path => path.Count > currentPath.Count
                && path.Take(currentPath.Count).SequenceEqual(currentPath, StringComparer.Ordinal))
            .Select(path => path[currentPath.Count])
            .Distinct(StringComparer.Ordinal);
        foreach (var property in nestedProperties)
        {
            var childPath = currentPath.Append(property).ToArray();
            if (targetPaths.Any(path => PathsEqual(path, childPath)))
                continue;

            var childSchema = ResolveSchemaProperty(schema, property);
            if (GetTypes(childSchema)?.Contains("object") != true)
                throw new OperationSequenceDefinitionException(
                    $"{description} maps a nested path beneath non-object input property '{string.Join("/", childPath)}'.");

            ValidateRequiredObjectProperties(childSchema, childPath, targetPaths, description);
        }
    }

    private static bool PathsOverlap(IReadOnlyList<string> left, IReadOnlyList<string> right)
    {
        var commonLength = Math.Min(left.Count, right.Count);
        return left.Take(commonLength).SequenceEqual(right.Take(commonLength), StringComparer.Ordinal);
    }

    private static bool PathsEqual(IReadOnlyList<string> left, IReadOnlyList<string> right) =>
        left.Count == right.Count && left.SequenceEqual(right, StringComparer.Ordinal);

    private static bool IsPathPrefix(IReadOnlyList<string> prefix, IReadOnlyList<string> path) =>
        prefix.Count < path.Count
        && prefix.SequenceEqual(path.Take(prefix.Count), StringComparer.Ordinal);

    private static JsonElement BuildProjectedSchema(OperationSequenceResolvedStep step)
    {
        var properties = new JsonObject();
        var required = new JsonArray();
        foreach (var projection in step.Binding.OutputProjection)
        {
            var source = ResolveGuaranteedSourceSchemaPointer(step.Definition.OutputSchema, projection.SourcePointer);
            properties.Add(projection.OutputKey, JsonNode.Parse(source.GetRawText()));
            required.Add(JsonValue.Create(projection.OutputKey));
        }

        var schema = new JsonObject
        {
            ["type"] = "object",
            ["properties"] = properties,
            ["required"] = required,
            ["additionalProperties"] = false
        };
        using var document = JsonDocument.Parse(schema.ToJsonString());
        return document.RootElement.Clone();
    }

    private static void ValidateFinalOutput(JsonElement parentOutputSchema, OperationSequenceResolvedStep finalStep)
    {
        var parentTypes = GetTypes(parentOutputSchema);
        if (parentTypes is null || !parentTypes.Contains("object"))
            throw new OperationSequenceDefinitionException("The parent OutputSchema must accept an object produced by the final step projection.");

        var projected = BuildProjectedSchema(finalStep);
        var keys = projected.GetProperty("properties");
        var required = new HashSet<string>(StringComparer.Ordinal);
        if (parentOutputSchema.TryGetProperty("required", out var requiredElement)
            && requiredElement.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in requiredElement.EnumerateArray())
            {
                if (item.ValueKind == JsonValueKind.String && item.GetString() is { } key)
                    required.Add(key);
            }
        }

        foreach (var property in keys.EnumerateObject())
        {
            var target = ResolveSchemaProperty(parentOutputSchema, property.Name);
            EnsureCompatible(property.Value, target, $"Final sequence output '{property.Name}'");
        }

        foreach (var requiredKey in required)
        {
            if (!keys.TryGetProperty(requiredKey, out _))
                throw new OperationSequenceDefinitionException(
                    $"The final step output projection does not provide required parent output property '{requiredKey}'.");
        }
    }

    private static JsonElement ResolveSourceSchema(
        OperationSequenceValueSource? source,
        JsonElement parentInputSchema,
        IReadOnlyDictionary<string, JsonElement> projectedSchemas)
    {
        if (source is null)
            throw new OperationSequenceDefinitionException("A sequence mapping source is required.");

        if (string.Equals(source.Kind, "input_ref", StringComparison.Ordinal))
            return ResolveGuaranteedSourceSchemaPointer(parentInputSchema, source.Pointer);

        if (string.Equals(source.Kind, "step_output_ref", StringComparison.Ordinal))
        {
            if (string.IsNullOrWhiteSpace(source.StepId)
                || !projectedSchemas.TryGetValue(source.StepId, out var projected))
                throw new OperationSequenceDefinitionException("A sequence mapping references an unavailable projected step output.");
            return ResolveGuaranteedSourceSchemaPointer(projected, source.Pointer);
        }

        if (string.Equals(source.Kind, "literal", StringComparison.Ordinal) && source.Value is { } literal)
            return InferLiteralSchema(literal);

        throw new OperationSequenceDefinitionException("A sequence mapping source kind is unsupported.");
    }

    private static JsonElement ResolveGuaranteedSourceSchemaPointer(JsonElement rootSchema, string? pointer)
    {
        var current = rootSchema;
        foreach (var token in ParsePointer(pointer))
        {
            if (current.ValueKind != JsonValueKind.Object)
                throw new OperationSequenceDefinitionException($"JSON Pointer '{pointer}' traverses a non-object schema.");
            if (current.TryGetProperty("$ref", out _))
                throw new OperationSequenceDefinitionException("Schema references are not supported in sequence mapping paths.");

            if (current.TryGetProperty("properties", out var properties)
                && properties.ValueKind == JsonValueKind.Object
                && properties.TryGetProperty(token, out var propertySchema))
            {
                var isRequired = current.TryGetProperty("required", out var required)
                    && required.ValueKind == JsonValueKind.Array
                    && required.EnumerateArray().Any(item =>
                        item.ValueKind == JsonValueKind.String
                        && string.Equals(item.GetString(), token, StringComparison.Ordinal));
                if (!isRequired)
                    throw new OperationSequenceDefinitionException(
                        $"JSON Pointer '{pointer}' addresses property '{token}' which the source schema does not guarantee to exist.");
                current = propertySchema;
                continue;
            }

            if (current.TryGetProperty("items", out var items)
                && items.ValueKind == JsonValueKind.Object
                && IsArrayIndex(token))
            {
                var index = int.Parse(token, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture);
                if (!current.TryGetProperty("minItems", out var minimumItems)
                    || !minimumItems.TryGetInt32(out var minimum)
                    || minimum <= index)
                    throw new OperationSequenceDefinitionException(
                        $"JSON Pointer '{pointer}' addresses an array item that the source schema does not guarantee to exist.");
                current = items;
                continue;
            }

            throw new OperationSequenceDefinitionException($"JSON Pointer '{pointer}' does not resolve in the published source schema.");
        }

        if (current.ValueKind == JsonValueKind.Object && current.TryGetProperty("$ref", out _))
            throw new OperationSequenceDefinitionException("Schema references are not supported in sequence mapping paths.");
        return current.Clone();
    }

    private static JsonElement ResolveSchemaPointer(JsonElement rootSchema, string? pointer)
    {
        var current = rootSchema;
        foreach (var token in ParsePointer(pointer))
        {
            if (current.ValueKind != JsonValueKind.Object)
                throw new OperationSequenceDefinitionException($"JSON Pointer '{pointer}' traverses a non-object schema.");
            if (current.TryGetProperty("$ref", out _))
                throw new OperationSequenceDefinitionException("Schema references are not supported in sequence mapping paths.");

            if (current.TryGetProperty("properties", out var properties)
                && properties.ValueKind == JsonValueKind.Object
                && properties.TryGetProperty(token, out var propertySchema))
            {
                current = propertySchema;
                continue;
            }

            if (current.TryGetProperty("items", out var items)
                && items.ValueKind == JsonValueKind.Object
                && IsArrayIndex(token))
            {
                var index = int.Parse(token, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture);
                if (!current.TryGetProperty("minItems", out var minimumItems)
                    || !minimumItems.TryGetInt32(out var minimum)
                    || minimum <= index)
                    throw new OperationSequenceDefinitionException(
                        $"JSON Pointer '{pointer}' addresses an array item that the source schema does not guarantee to exist.");
                current = items;
                continue;
            }

            throw new OperationSequenceDefinitionException($"JSON Pointer '{pointer}' does not resolve in the published schema.");
        }

        if (current.ValueKind == JsonValueKind.Object && current.TryGetProperty("$ref", out _))
            throw new OperationSequenceDefinitionException("Schema references are not supported in sequence mapping paths.");
        return current.Clone();
    }

    private static JsonElement ResolveSchemaProperty(JsonElement objectSchema, string propertyName)
    {
        if (objectSchema.ValueKind == JsonValueKind.Object
            && objectSchema.TryGetProperty("properties", out var properties)
            && properties.ValueKind == JsonValueKind.Object
            && properties.TryGetProperty(propertyName, out var property))
            return property.Clone();

        if (objectSchema.ValueKind == JsonValueKind.Object
            && objectSchema.TryGetProperty("additionalProperties", out var additional))
        {
            if (additional.ValueKind == JsonValueKind.True)
            {
                using var anySchema = JsonDocument.Parse("{}");
                return anySchema.RootElement.Clone();
            }
            if (additional.ValueKind == JsonValueKind.Object)
                return additional.Clone();
        }

        throw new OperationSequenceDefinitionException(
            $"The parent OutputSchema does not allow final projection property '{propertyName}'.");
    }

    private static JsonElement InferLiteralSchema(JsonElement literal)
    {
        var schema = InferLiteralSchemaNode(literal);
        using var document = JsonDocument.Parse(schema.ToJsonString());
        return document.RootElement.Clone();
    }

    private static JsonNode InferLiteralSchemaNode(JsonElement literal)
    {
        switch (literal.ValueKind)
        {
            case JsonValueKind.Object:
            {
                var properties = new JsonObject();
                var required = new JsonArray();
                foreach (var property in literal.EnumerateObject())
                {
                    properties[property.Name] = InferLiteralSchemaNode(property.Value);
                    required.Add(JsonValue.Create(property.Name));
                }
                return new JsonObject
                {
                    ["type"] = "object",
                    ["properties"] = properties,
                    ["required"] = required,
                    ["additionalProperties"] = false
                };
            }
            case JsonValueKind.Array:
            {
                var items = literal.EnumerateArray().Select(InferLiteralSchemaNode).ToArray();
                var schema = new JsonObject { ["type"] = "array" };
                if (items.Length == 0)
                {
                    schema["maxItems"] = 0;
                    return schema;
                }

                JsonNode itemSchema;
                if (items.All(item => string.Equals(item.ToJsonString(), items[0].ToJsonString(), StringComparison.Ordinal)))
                {
                    itemSchema = items[0];
                }
                else if (items.All(item => item is JsonObject obj
                    && obj.Count == 1
                    && obj["type"] is JsonValue))
                {
                    var types = items
                        .Select(item => ((JsonObject)item)["type"]!.GetValue<string>())
                        .Distinct(StringComparer.Ordinal)
                        .ToArray();
                    itemSchema = new JsonObject
                    {
                        ["type"] = new JsonArray(types.Select(type => (JsonNode?)JsonValue.Create(type)).ToArray())
                    };
                }
                else
                {
                    throw new OperationSequenceDefinitionException(
                        "A heterogeneous object/array literal cannot be proven compatible with the target schema.");
                }

                schema["items"] = itemSchema;
                schema["minItems"] = items.Length;
                schema["maxItems"] = items.Length;
                return schema;
            }
            case JsonValueKind.String:
                return new JsonObject { ["type"] = "string" };
            case JsonValueKind.Number:
                return new JsonObject { ["type"] = literal.TryGetInt64(out _) ? "integer" : "number" };
            case JsonValueKind.True:
            case JsonValueKind.False:
                return new JsonObject { ["type"] = "boolean" };
            case JsonValueKind.Null:
                return new JsonObject { ["type"] = "null" };
            default:
                throw new OperationSequenceDefinitionException("A literal mapping value is invalid.");
        }
    }

    private static void EnsureCompatible(JsonElement source, JsonElement target, string description)
    {
        var sourceTypes = GetTypes(source);
        var targetTypes = GetTypes(target);
        if (targetTypes is null)
            return;
        if (sourceTypes is null)
            throw new OperationSequenceDefinitionException($"{description} has an unknown source type and cannot be proven compatible.");

        foreach (var sourceType in sourceTypes)
        {
            var compatible = targetTypes.Contains(sourceType)
                || (string.Equals(sourceType, "integer", StringComparison.Ordinal) && targetTypes.Contains("number"));
            if (!compatible)
                throw new OperationSequenceDefinitionException($"{description} has incompatible source and target JSON types.");
        }

        if (sourceTypes.Contains("object") && targetTypes.Contains("object"))
            EnsureObjectCompatible(source, target, description);
        if (sourceTypes.Contains("array") && targetTypes.Contains("array"))
            EnsureArrayCompatible(source, target, description);
    }

    private static void EnsureObjectCompatible(JsonElement source, JsonElement target, string description)
    {
        var sourceProperties = GetProperties(source);
        var targetProperties = GetProperties(target);
        var targetRequired = GetRequired(target);
        var sourceRequired = GetRequired(source);

        foreach (var requiredProperty in targetRequired)
        {
            if (!sourceRequired.Contains(requiredProperty)
                || sourceProperties is null
                || !sourceProperties.Value.TryGetProperty(requiredProperty, out _))
                throw new OperationSequenceDefinitionException(
                    $"{description} does not guarantee required nested property '{requiredProperty}' with a known schema.");
        }

        if (sourceProperties is not null)
        {
            foreach (var sourceProperty in sourceProperties.Value.EnumerateObject())
            {
                if (targetProperties is not null
                    && targetProperties.Value.TryGetProperty(sourceProperty.Name, out var targetProperty))
                {
                    EnsureCompatible(
                        sourceProperty.Value,
                        targetProperty,
                        description + "." + sourceProperty.Name);
                    continue;
                }

                var additional = GetAdditionalProperties(target);
                if (additional is { ValueKind: JsonValueKind.True })
                    continue;
                if (additional is { ValueKind: JsonValueKind.Object } additionalSchema)
                {
                    EnsureCompatible(sourceProperty.Value, additionalSchema, description + "." + sourceProperty.Name);
                    continue;
                }

                throw new OperationSequenceDefinitionException(
                    $"{description} may produce property '{sourceProperty.Name}' which the target schema does not allow.");
            }
        }

        var sourceAdditional = GetAdditionalProperties(source);
        var targetAdditional = GetAdditionalProperties(target);
        var sourceCanProduceAdditional = sourceAdditional is null
            or { ValueKind: JsonValueKind.True or JsonValueKind.Object };
        if (sourceCanProduceAdditional && targetAdditional is { ValueKind: JsonValueKind.False })
            throw new OperationSequenceDefinitionException(
                $"{description} may produce additional object properties which the target schema forbids.");
        if (sourceAdditional is null or { ValueKind: JsonValueKind.True }
            && targetAdditional is { ValueKind: JsonValueKind.Object })
            throw new OperationSequenceDefinitionException(
                $"{description} has unconstrained additional properties but the target schema constrains them.");
        if (sourceAdditional is { ValueKind: JsonValueKind.Object } sourceAdditionalSchema
            && targetAdditional is { ValueKind: JsonValueKind.Object } targetAdditionalSchema)
            EnsureCompatible(sourceAdditionalSchema, targetAdditionalSchema, description + " additionalProperties");
    }

    private static void EnsureArrayCompatible(JsonElement source, JsonElement target, string description)
    {
        if (target.TryGetProperty("minItems", out var targetMin)
            && targetMin.TryGetInt32(out var targetMinimum)
            && targetMinimum > 0
            && (!source.TryGetProperty("minItems", out var sourceMin)
                || !sourceMin.TryGetInt32(out var sourceMinimum)
                || sourceMinimum < targetMinimum))
            throw new OperationSequenceDefinitionException($"{description} does not guarantee the minimum number of items required by the target schema.");

        if (target.TryGetProperty("maxItems", out var targetMax)
            && targetMax.TryGetInt32(out var targetMaximum)
            && (!source.TryGetProperty("maxItems", out var sourceMax)
                || !sourceMax.TryGetInt32(out var sourceMaximum)
                || sourceMaximum > targetMaximum))
            throw new OperationSequenceDefinitionException($"{description} does not guarantee the maximum item count required by the target schema.");

        if (source.TryGetProperty("maxItems", out var emptyMaximum)
            && emptyMaximum.TryGetInt32(out var maxItems)
            && maxItems == 0)
            return;
        if (!target.TryGetProperty("items", out var targetItems))
            return;
        if (!source.TryGetProperty("items", out var sourceItems))
            throw new OperationSequenceDefinitionException($"{description} has no provable source item schema.");
        EnsureCompatible(sourceItems, targetItems, description + "[]");
    }

    private static JsonElement? GetProperties(JsonElement schema) =>
        schema.ValueKind == JsonValueKind.Object
        && schema.TryGetProperty("properties", out var properties)
        && properties.ValueKind == JsonValueKind.Object
            ? properties
            : null;

    private static HashSet<string> GetRequired(JsonElement schema)
    {
        if (schema.ValueKind != JsonValueKind.Object
            || !schema.TryGetProperty("required", out var required)
            || required.ValueKind != JsonValueKind.Array)
            return new HashSet<string>(StringComparer.Ordinal);
        return required.EnumerateArray()
            .Where(item => item.ValueKind == JsonValueKind.String)
            .Select(item => item.GetString()!)
            .ToHashSet(StringComparer.Ordinal);
    }

    private static JsonElement? GetAdditionalProperties(JsonElement schema) =>
        schema.ValueKind == JsonValueKind.Object
        && schema.TryGetProperty("additionalProperties", out var additional)
            ? additional
            : null;

    private static bool RequiresExpectedVersion(OperationDefinition definition) =>
        string.Equals(definition.ConcurrencyPolicy.Mode, OperationContractConstants.ConcurrencyModeVersion, StringComparison.Ordinal)
        || string.Equals(definition.ConcurrencyPolicy.Mode, OperationContractConstants.ConcurrencyModeEtag, StringComparison.Ordinal);

    private static void EnsureAllowedTypes(JsonElement source, string description, params string[] allowedTypes)
    {
        var allowed = allowedTypes.ToHashSet(StringComparer.Ordinal);
        var sourceTypes = GetTypes(source);
        if (sourceTypes is null || sourceTypes.Any(type => !allowed.Contains(type)))
            throw new OperationSequenceDefinitionException($"{description} has an unsupported JSON type.");
    }

    private static HashSet<string>? GetTypes(JsonElement schema)
    {
        if (schema.ValueKind != JsonValueKind.Object)
            return null;
        if (schema.TryGetProperty("type", out var type))
        {
            if (type.ValueKind == JsonValueKind.String)
                return [type.GetString()!];
            if (type.ValueKind == JsonValueKind.Array)
                return type.EnumerateArray()
                    .Where(item => item.ValueKind == JsonValueKind.String)
                    .Select(item => item.GetString()!)
                    .ToHashSet(StringComparer.Ordinal);
            return null;
        }

        if (schema.TryGetProperty("properties", out _))
            return ["object"];
        if (schema.TryGetProperty("items", out _))
            return ["array"];
        return null;
    }

    private static List<string> ParsePointer(string? pointer)
    {
        if (pointer is null)
            throw new OperationSequenceDefinitionException("A schema JSON Pointer is required.");
        if (pointer.Length == 0)
            return [];
        if (pointer[0] != '/')
            throw new OperationSequenceDefinitionException("A schema JSON Pointer must be empty or begin with '/'.");
        return pointer[1..].Split('/').Select(DecodeToken).ToList();
    }

    private static string DecodeToken(string token)
    {
        var result = new System.Text.StringBuilder(token.Length);
        for (var index = 0; index < token.Length; index++)
        {
            if (token[index] != '~')
            {
                result.Append(token[index]);
                continue;
            }

            if (index + 1 >= token.Length || token[index + 1] is not ('0' or '1'))
                throw new OperationSequenceDefinitionException("A schema JSON Pointer contains an invalid escape.");
            result.Append(token[++index] == '0' ? '~' : '/');
        }
        return result.ToString();
    }

    private static bool IsArrayIndex(string token) =>
        token.Length > 0
        && (token == "0" || token[0] != '0')
        && int.TryParse(token, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var index)
        && index >= 0;
}
