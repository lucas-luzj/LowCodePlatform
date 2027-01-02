using System.Text.Json;
using System.Text.Json.Nodes;
using LowCodePlatform.Operation.Contracts;

namespace LowCodePlatform.Operation.Application.Services;

/// <summary>
/// Deterministic evaluator for the deliberately small Operation Sequence mapping language.
/// It performs JSON Pointer reads/writes only; it does not evaluate expressions or access IO.
/// </summary>
public static class OperationSequenceMappingEvaluator
{
    public static JsonElement BuildInput(
        JsonElement parentInput,
        IReadOnlyDictionary<string, JsonElement> completedStepOutputs,
        IReadOnlyList<OperationSequenceInputMapping> mappings)
    {
        if (parentInput.ValueKind != JsonValueKind.Object)
            throw new OperationSequenceMappingException("Sequence parent input must be a JSON object.");
        ArgumentNullException.ThrowIfNull(completedStepOutputs);
        ArgumentNullException.ThrowIfNull(mappings);

        var result = new JsonObject();
        var targetPaths = new List<IReadOnlyList<string>>();
        foreach (var mapping in mappings)
        {
            if (mapping is null || string.IsNullOrEmpty(mapping.TargetPointer))
                throw new OperationSequenceMappingException("Every input mapping requires a target JSON Pointer.");

            var targetPath = ParsePointer(mapping.TargetPointer);
            if (targetPath.Count == 0)
                throw new OperationSequenceMappingException("A mapping target cannot replace the entire step input.");
            if (targetPaths.Any(existing => PathsOverlap(existing, targetPath)))
                throw new OperationSequenceMappingException("Input mapping target pointers must not overlap.");

            targetPaths.Add(targetPath);
            var value = ResolveSource(mapping.Source, parentInput, completedStepOutputs);
            result = SetAtPointer(result, mapping.TargetPointer, value);
        }

        using var document = JsonDocument.Parse(result.ToJsonString());
        return document.RootElement.Clone();
    }

    public static JsonElement ProjectOutput(
        JsonElement childOutput,
        IReadOnlyList<OperationSequenceOutputProjection> projections)
    {
        var result = ProjectOutputBestEffort(childOutput, projections);
        if (!result.IsComplete)
            throw new OperationSequenceMappingException("Child Operation output is missing a declared projection source.");
        return result.Output;
    }

    public static OperationSequenceOutputProjectionResult ProjectOutputBestEffort(
        JsonElement childOutput,
        IReadOnlyList<OperationSequenceOutputProjection> projections)
    {
        if (childOutput.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null)
            throw new OperationSequenceMappingException("Child Operation output is missing.");
        ArgumentNullException.ThrowIfNull(projections);

        var result = new JsonObject();
        var keys = new HashSet<string>(StringComparer.Ordinal);
        var isComplete = true;
        foreach (var projection in projections)
        {
            if (projection is null || string.IsNullOrWhiteSpace(projection.OutputKey))
                throw new OperationSequenceMappingException("Output projection requires a non-empty output key.");
            if (!keys.Add(projection.OutputKey))
                throw new OperationSequenceMappingException("Duplicate output projection key.");
            if (!TryResolvePointer(childOutput, projection.SourcePointer, out var value))
            {
                isComplete = false;
                continue;
            }

            result.Add(projection.OutputKey, value);
        }

        var json = result.ToJsonString();
        if (System.Text.Encoding.UTF8.GetByteCount(json) > OperationContractConstants.OperationSequenceMaxOutputProjectionBytes)
            throw new OperationSequenceMappingException("Projected step output exceeds the 64 KiB limit.");
        using var document = JsonDocument.Parse(json);
        return new OperationSequenceOutputProjectionResult(document.RootElement.Clone(), isComplete);
    }

    public static JsonElement ResolveValueSource(
        JsonElement parentInput,
        IReadOnlyDictionary<string, JsonElement> completedStepOutputs,
        OperationSequenceValueSource source)
    {
        ArgumentNullException.ThrowIfNull(completedStepOutputs);
        ArgumentNullException.ThrowIfNull(source);
        var value = ResolveSource(source, parentInput, completedStepOutputs);
        using var document = JsonDocument.Parse(value?.ToJsonString() ?? "null");
        return document.RootElement.Clone();
    }

    private static JsonNode? ResolveSource(
        OperationSequenceValueSource? source,
        JsonElement parentInput,
        IReadOnlyDictionary<string, JsonElement> completedStepOutputs)
    {
        if (source is null)
            throw new OperationSequenceMappingException("Mapping source is required.");

        if (string.Equals(source.Kind, "literal", StringComparison.Ordinal))
        {
            if (source.Value is not { } literal)
                throw new OperationSequenceMappingException("Literal mapping value is missing.");
            return JsonNode.Parse(literal.GetRawText());
        }

        if (string.Equals(source.Kind, "input_ref", StringComparison.Ordinal))
            return ResolvePointer(parentInput, source.Pointer);

        if (string.Equals(source.Kind, "step_output_ref", StringComparison.Ordinal))
        {
            if (string.IsNullOrWhiteSpace(source.StepId)
                || !completedStepOutputs.TryGetValue(source.StepId, out var output))
                throw new OperationSequenceMappingException("Mapping references a step output that has not completed.");
            return ResolvePointer(output, source.Pointer);
        }

        throw new OperationSequenceMappingException("Unknown sequence mapping source kind.");
    }

    private static JsonNode? ResolvePointer(JsonElement root, string? pointer)
    {
        if (!TryResolvePointer(root, pointer, out var value))
            throw new OperationSequenceMappingException("JSON Pointer does not resolve to a value.");
        return value;
    }

    private static bool TryResolvePointer(JsonElement root, string? pointer, out JsonNode? value)
    {
        var tokens = ParsePointer(pointer);
        var current = JsonNode.Parse(root.GetRawText());
        foreach (var token in tokens)
        {
            if (current is JsonObject obj && obj.TryGetPropertyValue(token, out var property))
            {
                current = property;
                continue;
            }

            if (current is JsonArray array && TryGetArrayIndex(token, array.Count, out var index))
            {
                current = array[index];
                continue;
            }

            value = null;
            return false;
        }

        value = current?.DeepClone();
        return true;
    }

    private static JsonObject SetAtPointer(JsonObject root, string pointer, JsonNode? value)
    {
        var tokens = ParsePointer(pointer);
        if (tokens.Count == 0)
            throw new OperationSequenceMappingException("A mapping target cannot replace the entire step input.");

        JsonNode current = root;
        for (var index = 0; index < tokens.Count - 1; index++)
        {
            var token = tokens[index];
            if (current is JsonObject obj)
            {
                if (!obj.TryGetPropertyValue(token, out var child) || child is null)
                {
                    child = new JsonObject();
                    obj[token] = child;
                }
                current = child;
                continue;
            }

            if (current is JsonArray array && TryGetArrayIndex(token, array.Count, out var arrayIndex)
                && array[arrayIndex] is { } arrayChild)
            {
                current = arrayChild;
                continue;
            }

            throw new OperationSequenceMappingException("Mapping target traverses a missing or scalar JSON value.");
        }

        var finalToken = tokens[^1];
        if (current is JsonObject finalObject)
        {
            finalObject[finalToken] = value?.DeepClone();
            return root;
        }

        if (current is JsonArray finalArray && TryGetArrayIndex(finalToken, finalArray.Count, out var finalIndex))
        {
            finalArray[finalIndex] = value?.DeepClone();
            return root;
        }

        throw new OperationSequenceMappingException("Mapping target does not identify an existing object property or array item.");
    }

    private static bool PathsOverlap(IReadOnlyList<string> left, IReadOnlyList<string> right)
    {
        var commonLength = Math.Min(left.Count, right.Count);
        for (var index = 0; index < commonLength; index++)
        {
            if (!string.Equals(left[index], right[index], StringComparison.Ordinal))
                return false;
        }

        return true;
    }

    private static List<string> ParsePointer(string? pointer)
    {
        if (pointer is null)
            throw new OperationSequenceMappingException("JSON Pointer is required.");
        if (pointer.Length == 0)
            return [];
        if (pointer[0] != '/')
            throw new OperationSequenceMappingException("JSON Pointer must be empty or begin with '/'.");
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
                throw new OperationSequenceMappingException("JSON Pointer contains an invalid escape.");
            result.Append(token[++index] == '0' ? '~' : '/');
        }
        return result.ToString();
    }

    private static bool TryGetArrayIndex(string token, int count, out int index)
    {
        index = -1;
        return token.Length > 0
            && (token == "0" || token[0] != '0')
            && int.TryParse(token, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out index)
            && index >= 0
            && index < count;
    }
}

public sealed record OperationSequenceOutputProjectionResult(JsonElement Output, bool IsComplete);

public sealed class OperationSequenceMappingException : Exception
{
    public OperationSequenceMappingException(string message) : base(message) { }
}
