using System.Text.Json;
using LowCodePlatform.Operation.Contracts;
using LowCodePlatform.Expressions.Engine.Parsing;
using LowCodePlatform.Workflow.Contracts;

namespace LowCodePlatform.Workflow.Domain;

public sealed record WorkflowValidationResult(bool IsValid, IReadOnlyList<WorkflowDiagnostic> Diagnostics)
{
    public static WorkflowValidationResult Ok() => new(true, []);
}

/// <summary>
/// Validates workflow definition integrity: identifier formats, unique step ids, required end
/// step, transition target existence, step configuration completeness, reachability and
/// restricted expression AST validity.
/// </summary>
public static class WorkflowDefinitionValidator
{
    private const string WorkflowIdPattern = "^[a-z][a-z0-9_]{0,149}$";
    private const string StepIdPattern = "^[a-z][a-z0-9_]{0,149}$";
    private const string OperationIdPattern = "^[a-z][a-z0-9_]{0,149}$";

    public static WorkflowValidationResult Validate(WorkflowDefinitionDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);

        var diagnostics = new List<WorkflowDiagnostic>();

        if (!Matches(document.WorkflowId, WorkflowIdPattern))
        {
            Add(diagnostics, WorkflowErrorCodes.DefinitionInvalid, "$.workflow_id", $"workflow_id must match {WorkflowIdPattern}.");
        }

        if (document.Version < 1)
        {
            Add(diagnostics, WorkflowErrorCodes.DefinitionInvalid, "$.version", "version must be >= 1.");
        }

        if (string.IsNullOrWhiteSpace(document.Name) || document.Name.Length > 200)
        {
            Add(diagnostics, WorkflowErrorCodes.DefinitionInvalid, "$.name", "name is required and must be at most 200 characters.");
        }

        var steps = document.Steps ?? [];
        if (steps.Count == 0)
        {
            Add(diagnostics, WorkflowErrorCodes.DefinitionInvalid, "$.steps", "workflow must declare at least one step.");
            return new WorkflowValidationResult(false, diagnostics);
        }

        var stepById = new Dictionary<string, WorkflowStep>(StringComparer.Ordinal);
        var index = 0;
        foreach (var step in steps)
        {
            var path = $"$.steps[{index}]";
            if (step is null || !Matches(step.StepId, StepIdPattern))
            {
                Add(diagnostics, WorkflowErrorCodes.DefinitionInvalid, path + ".step_id", $"step_id must match {StepIdPattern}.");
            }
            else if (!stepById.TryAdd(step.StepId, step))
            {
                Add(diagnostics, WorkflowErrorCodes.StepIdDuplicate, path + ".step_id", $"Duplicate step_id '{step.StepId}'.");
            }

            if (step is not null)
            {
                ValidateStep(step, path, diagnostics);
            }

            index++;
        }

        var incoming = stepById.Keys.ToDictionary(id => id, _ => 0, StringComparer.Ordinal);
        var outgoing = stepById.Keys.ToDictionary(id => id, _ => new List<string>(), StringComparer.Ordinal);

        index = 0;
        foreach (var step in steps)
        {
            if (step is null)
            {
                index++;
                continue;
            }

            var path = $"$.steps[{index}].transitions";
            var transitionIndex = 0;
            var seenTargets = new HashSet<string>(StringComparer.Ordinal);
            foreach (var transition in step.Transitions ?? [])
            {
                var transitionPath = $"{path}[{transitionIndex}]";
                if (string.IsNullOrEmpty(transition.To) || !stepById.ContainsKey(transition.To))
                {
                    Add(diagnostics, WorkflowErrorCodes.TransitionTargetNotFound, transitionPath + ".to", $"Transition target step '{transition.To}' does not exist.");
                }
                else
                {
                    if (string.Equals(transition.To, step.StepId, StringComparison.Ordinal))
                    {
                        Add(diagnostics, WorkflowErrorCodes.TransitionInvalid, transitionPath + ".to", $"Step '{step.StepId}' must not transition to itself.");
                    }

                    if (!seenTargets.Add(transition.To))
                    {
                        Add(diagnostics, WorkflowErrorCodes.TransitionInvalid, transitionPath + ".to", $"Duplicate transition target '{transition.To}' on step '{step.StepId}'.");
                    }

                    incoming[transition.To]++;
                    outgoing[step.StepId].Add(transition.To);
                }

                if (transition.When is { } when)
                {
                    ValidateExpression(when, transitionPath + ".when", diagnostics);
                }

                transitionIndex++;
            }

            index++;
        }

        if (stepById.Count > 0)
        {
            var endSteps = stepById.Values
                .Where(step => string.Equals(step.Type, WorkflowContractConstants.StepTypeEnd, StringComparison.Ordinal))
                .ToArray();
            if (endSteps.Length == 0)
            {
                Add(diagnostics, WorkflowErrorCodes.EndStepMissing, "$.steps", "workflow must contain at least one 'end' step.");
            }

            var entrySteps = stepById.Keys
                .Where(stepId => incoming[stepId] == 0)
                .OrderBy(stepId => stepId, StringComparer.Ordinal)
                .ToArray();
            if (entrySteps.Length == 0)
            {
                Add(diagnostics, WorkflowErrorCodes.DefinitionInvalid, "$.steps", "workflow must contain at least one entry step with no incoming transitions.");
            }
            else
            {
                var reachable = new HashSet<string>(StringComparer.Ordinal);
                var queue = new Queue<string>(entrySteps);
                foreach (var entry in entrySteps)
                {
                    reachable.Add(entry);
                }

                while (queue.Count > 0)
                {
                    var current = queue.Dequeue();
                    foreach (var next in outgoing[current])
                    {
                        if (reachable.Add(next))
                        {
                            queue.Enqueue(next);
                        }
                    }
                }

                foreach (var stepId in stepById.Keys.OrderBy(id => id, StringComparer.Ordinal))
                {
                    if (!reachable.Contains(stepId))
                    {
                        Add(diagnostics, WorkflowErrorCodes.DefinitionInvalid, "$.steps", $"Step '{stepId}' is unreachable from any entry step.");
                    }
                }
            }
        }

        return new WorkflowValidationResult(diagnostics.Count == 0, diagnostics);
    }

    public static void EnsureValid(WorkflowDefinitionDocument document)
    {
        var result = Validate(document);
        if (!result.IsValid)
        {
            throw WorkflowException.WithDiagnostics(
                WorkflowErrorCodes.DefinitionInvalid,
                $"Workflow definition '{document?.WorkflowId}' is invalid: {result.Diagnostics[0].Message}",
                result.Diagnostics);
        }
    }

    private static void ValidateStep(WorkflowStep step, string path, List<WorkflowDiagnostic> diagnostics)
    {
        if (!WorkflowContractConstants.StepTypes.Contains(step.Type))
        {
            Add(diagnostics, WorkflowErrorCodes.DefinitionInvalid, path + ".type", $"Step type '{step.Type}' is not supported.");
            return;
        }

        switch (step.Type)
        {
            case WorkflowContractConstants.StepTypeOperation:
                if (!Matches(step.OperationId, OperationIdPattern))
                {
                    Add(diagnostics, WorkflowErrorCodes.StepConfigInvalid, path + ".operation_id", "operation step requires a valid operation_id.");
                }

                if (step.OperationVersion is <= 0)
                {
                    Add(diagnostics, WorkflowErrorCodes.StepConfigInvalid, path + ".operation_version", "operation_version must be >= 1.");
                }

                if (step.InputMapping is { } inputMapping)
                {
                    foreach (var (key, expression) in inputMapping.OrderBy(pair => pair.Key, StringComparer.Ordinal))
                    {
                        if (string.IsNullOrWhiteSpace(key))
                        {
                            Add(diagnostics, WorkflowErrorCodes.StepConfigInvalid, path + ".input_mapping", "input_mapping key must not be empty.");
                        }

                        ValidateExpression(expression, $"{path}.input_mapping.{key}", diagnostics);
                    }
                }

                break;

            case WorkflowContractConstants.StepTypeHumanTask:
                if (step.Task is null)
                {
                    Add(diagnostics, WorkflowErrorCodes.StepConfigInvalid, path + ".task", "human_task step requires task configuration.");
                    break;
                }

                if (string.IsNullOrWhiteSpace(step.Task.Title) || step.Task.Title.Length > 300)
                {
                    Add(diagnostics, WorkflowErrorCodes.StepConfigInvalid, path + ".task.title", "task.title is required and must be at most 300 characters.");
                }

                if (step.Task.DueSeconds is <= 0)
                {
                    Add(diagnostics, WorkflowErrorCodes.StepConfigInvalid, path + ".task.due_seconds", "task.due_seconds must be >= 1.");
                }

                if (step.Task.Priority is < 0 or > 1000)
                {
                    Add(diagnostics, WorkflowErrorCodes.StepConfigInvalid, path + ".task.priority", "task.priority must be between 0 and 1000.");
                }

                if (step.Task.InputSchema is { } inputSchema && inputSchema.ValueKind != JsonValueKind.Object)
                {
                    Add(diagnostics, WorkflowErrorCodes.StepConfigInvalid, path + ".task.input_schema", "task.input_schema must be a JSON Schema object.");
                }
                ValidateTaskInputPropertyBindings(step.Task, path + ".task", diagnostics);

                break;

            case WorkflowContractConstants.StepTypeTimer:
                if (step.Wait is null || step.Wait.DurationSeconds is not { } duration || duration < 1)
                {
                    Add(diagnostics, WorkflowErrorCodes.StepConfigInvalid, path + ".wait.duration_seconds", "timer step requires wait.duration_seconds >= 1.");
                }

                if (step.Wait?.EventName is not null)
                {
                    Add(diagnostics, WorkflowErrorCodes.StepConfigInvalid, path + ".wait.event_name", "timer step must not declare wait.event_name.");
                }

                break;

            case WorkflowContractConstants.StepTypeEventWait:
                if (step.Wait is null || string.IsNullOrWhiteSpace(step.Wait.EventName))
                {
                    Add(diagnostics, WorkflowErrorCodes.StepConfigInvalid, path + ".wait.event_name", "event_wait step requires wait.event_name.");
                }

                if (step.Wait?.TimeoutSeconds is <= 0)
                {
                    Add(diagnostics, WorkflowErrorCodes.StepConfigInvalid, path + ".wait.timeout_seconds", "wait.timeout_seconds must be >= 1.");
                }

                if (step.Wait?.DurationSeconds is not null)
                {
                    Add(diagnostics, WorkflowErrorCodes.StepConfigInvalid, path + ".wait.duration_seconds", "event_wait step must not declare wait.duration_seconds.");
                }

                break;

            case WorkflowContractConstants.StepTypeEnd:
                if (step.Transitions is { Count: > 0 })
                {
                    Add(diagnostics, WorkflowErrorCodes.StepConfigInvalid, path + ".transitions", "end step must not declare transitions.");
                }

                break;
        }
    }

    private static void ValidateTaskInputPropertyBindings(
        WorkflowTaskDefinition task,
        string path,
        List<WorkflowDiagnostic> diagnostics)
    {
        var bindings = task.InputPropertyBindings ?? [];
        var schemaProperties = new HashSet<string>(StringComparer.Ordinal);

        if (task.InputSchema is { } schema)
        {
            if (schema.ValueKind != JsonValueKind.Object)
                return;
            if (schema.TryGetProperty("properties", out var properties))
            {
                if (properties.ValueKind != JsonValueKind.Object)
                {
                    Add(diagnostics, WorkflowErrorCodes.StepConfigInvalid, path + ".input_schema.properties", "input_schema.properties must be an object.");
                    return;
                }
                foreach (var property in properties.EnumerateObject())
                    schemaProperties.Add(property.Name);
            }

            if (bindings.Count > 0
                && (!schema.TryGetProperty("additionalProperties", out var additionalProperties)
                    || additionalProperties.ValueKind != JsonValueKind.False))
            {
                Add(diagnostics, WorkflowErrorCodes.StepConfigInvalid, path + ".input_schema.additionalProperties", "task input schemas with property bindings must set additionalProperties=false.");
            }
        }
        else if (bindings.Count > 0)
        {
            Add(diagnostics, WorkflowErrorCodes.StepConfigInvalid, path + ".input_property_bindings", "input_property_bindings requires input_schema.");
        }

        var seen = new HashSet<string>(StringComparer.Ordinal);
        var index = 0;
        foreach (var binding in bindings)
        {
            var bindingPath = $"{path}.input_property_bindings[{index}]";
            if (binding is null || !Matches(binding.PropertyName, "^[a-z][a-z0-9_]{0,149}$"))
            {
                Add(diagnostics, WorkflowErrorCodes.StepConfigInvalid, bindingPath + ".property_name", "property_name must be a valid input property identifier.");
                index++;
                continue;
            }

            if (!seen.Add(binding.PropertyName))
                Add(diagnostics, WorkflowErrorCodes.StepConfigInvalid, bindingPath + ".property_name", $"Duplicate input property binding '{binding.PropertyName}'.");
            if (!schemaProperties.Contains(binding.PropertyName))
                Add(diagnostics, WorkflowErrorCodes.StepConfigInvalid, bindingPath + ".property_name", $"Binding '{binding.PropertyName}' does not exist in task.input_schema.properties.");

            if (string.Equals(binding.Kind, "workflow_only", StringComparison.Ordinal))
            {
                if (binding.EntityId is not null
                    || binding.FieldId is not null
                    || binding.EntityDefinitionVersion is not null
                    || binding.Usage is not null)
                {
                    Add(diagnostics, WorkflowErrorCodes.StepConfigInvalid, bindingPath, "workflow_only bindings must not declare entity field metadata.");
                }
            }
            else if (string.Equals(binding.Kind, "entity_field", StringComparison.Ordinal))
            {
                if (!Matches(binding.EntityId, OperationIdPattern)
                    || !Matches(binding.FieldId, "^[a-z][a-z0-9_]{0,149}$")
                    || binding.EntityDefinitionVersion is not > 0
                    || !string.Equals(binding.Usage, "write", StringComparison.Ordinal))
                {
                    Add(diagnostics, WorkflowErrorCodes.StepConfigInvalid, bindingPath, "entity_field bindings require entity_id, field_id, positive entity_definition_version, and usage='write'.");
                }
            }
            else
            {
                Add(diagnostics, WorkflowErrorCodes.StepConfigInvalid, bindingPath + ".kind", "Binding kind must be workflow_only or entity_field.");
            }

            index++;
        }

        foreach (var propertyName in schemaProperties)
        {
            if (!seen.Contains(propertyName))
                Add(diagnostics, WorkflowErrorCodes.StepConfigInvalid, path + ".input_property_bindings", $"Task input property '{propertyName}' has no explicit binding.");
        }
    }

    private static void ValidateExpression(JsonElement element, string path, List<WorkflowDiagnostic> diagnostics)
    {
        try
        {
            _ = new LegacyOperationV1ExpressionParser().Parse(element, maxDepth: OperationContractConstants.MaxExpressionDepth);
        }
        catch (ExpressionParseException exception) when (exception.Code == ExpressionParseDiagnosticCodes.InvalidExpression)
        {
            Add(diagnostics, WorkflowErrorCodes.ExpressionInvalid, path, exception.Message);
        }
    }

    private static bool Matches(string? value, string pattern) =>
        !string.IsNullOrEmpty(value) && System.Text.RegularExpressions.Regex.IsMatch(
            value,
            pattern,
            System.Text.RegularExpressions.RegexOptions.CultureInvariant);

    private static void Add(List<WorkflowDiagnostic> diagnostics, string code, string path, string message) =>
        diagnostics.Add(new WorkflowDiagnostic(code, WorkflowDiagnosticSeverity.Error, path, message));
}
