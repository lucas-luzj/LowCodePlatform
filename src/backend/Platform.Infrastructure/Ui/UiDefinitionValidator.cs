using System.Text.Json;
using Json.Schema;

namespace LowCodePlatform.Infrastructure.Ui;

/// <summary>
/// Offline validator for UI Definition documents. Combines JSON Schema Draft 2020-12 validation
/// against <c>definitions/schemas/ui/ui-definition.schema.json</c> with semantic checks:
/// forbidden executable/SQL fields, Page/View/layout reference integrity, command bindings,
/// data bindings and layout structural limits (duplicate node ids, cycles, depth, node count).
/// </summary>
public sealed class UiDefinitionValidator
{
    private const int MaxLayoutDepth = 32;
    private const int MaxLayoutNodes = 2000;
    private const string RootPath = "$";

    private static readonly HashSet<string> ForbiddenPropertyNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "script",
        "scripts",
        "eval",
        "js",
        "javascript",
        "source_code",
        "sourcecode",
        "raw_code",
        "sql",
        "raw_sql",
        "statement",
        "template",
        "vue",
        "typescript",
        "html",
        "function",
        "onclick",
        "onload",
        "onerror"
    };

    private static readonly HashSet<string> SqlPropertyNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "sql",
        "raw_sql",
        "statement"
    };

    private readonly JsonSchema _schema;

    private UiDefinitionValidator(JsonSchema schema)
    {
        _schema = schema;
    }

    public static UiDefinitionValidator CreateDefault()
    {
        var schemaPath = FindSchemaPath();
        var schemaText = File.ReadAllText(schemaPath);
        return new UiDefinitionValidator(JsonSchema.FromText(schemaText));
    }

    public UiValidationResult Validate(JsonElement definition)
    {
        var diagnostics = new List<UiDiagnostic>();
        if (definition.ValueKind != JsonValueKind.Object)
        {
            diagnostics.Add(new UiDiagnostic(
                "error",
                UiDiagnosticCodes.SchemaValidationFailed,
                RootPath,
                "UI Definition must be a JSON object."));
            return new UiValidationResult(false, diagnostics);
        }

        var declaredViews = CollectViewIds(definition, diagnostics);
        var layoutResult = CollectLayoutNodes(definition, declaredViews, diagnostics);
        if (!layoutResult.HasStructuralLimitError)
        {
            EvaluateSchema(definition, diagnostics);
        }

        ScanForbiddenFields(definition, RootPath, diagnostics, 0);
        CollectInteractionData(definition, declaredViews, layoutResult, diagnostics);
        ValidateBindings(definition, diagnostics);

        foreach (var viewId in declaredViews)
        {
            if (!layoutResult.ReferencedViews.Contains(viewId))
            {
                diagnostics.Add(new UiDiagnostic(
                    "warning",
                    UiDiagnosticCodes.UnreferencedView,
                    "$.views",
                    $"View '{viewId}' is declared but not referenced by any layout component.",
                    viewId));
            }
        }

        foreach (var interactionId in layoutResult.DeclaredInteractions)
        {
            if (!layoutResult.ReferencedInteractions.Contains(interactionId))
            {
                diagnostics.Add(new UiDiagnostic(
                    "warning",
                    UiDiagnosticCodes.UnreferencedInteraction,
                    "$.interactions",
                    $"Interaction '{interactionId}' is declared but not referenced by any component.",
                    interactionId));
            }
        }

        var valid = !diagnostics.Any(static d => d.IsError);
        if (valid)
        {
            diagnostics.Add(new UiDiagnostic(
                "info",
                UiDiagnosticCodes.DefinitionValid,
                RootPath,
                "UI Definition passed schema and semantic validation."));
        }

        return new UiValidationResult(valid, diagnostics);
    }

    private void EvaluateSchema(JsonElement definition, List<UiDiagnostic> diagnostics)
    {
        var options = new EvaluationOptions
        {
            OutputFormat = OutputFormat.Hierarchical,
            RequireFormatValidation = false,
            ValidateAgainstMetaSchema = false
        };
        options.SchemaRegistry.Fetch = static uri => throw new InvalidOperationException(
            $"Offline schema resolution failed: no schema is registered for '{uri}'.");

        var results = _schema.Evaluate(definition, options);
        if (results.IsValid)
        {
            return;
        }

        var seen = new HashSet<string>(StringComparer.Ordinal);
        CollectErrors(results, diagnostics, seen);
        if (diagnostics.Count == 0)
        {
            diagnostics.Add(new UiDiagnostic(
                "error",
                UiDiagnosticCodes.SchemaValidationFailed,
                RootPath,
                "UI Definition failed schema validation."));
        }
    }

    private static void CollectErrors(EvaluationResults result, List<UiDiagnostic> diagnostics, HashSet<string> seen)
    {
        if (result.IsValid)
        {
            return;
        }

        if (result.Errors is { Count: > 0 })
        {
            var rawPath = result.InstanceLocation?.ToString() ?? string.Empty;
            var path = string.IsNullOrEmpty(rawPath) ? RootPath : rawPath;
            foreach (var error in result.Errors)
            {
                var message = string.IsNullOrWhiteSpace(error.Value)
                    ? $"Schema keyword '{error.Key}' failed."
                    : error.Value;
                var dedupeKey = string.Concat(path, "\u001f", error.Key, "\u001f", message);
                if (seen.Add(dedupeKey))
                {
                    diagnostics.Add(new UiDiagnostic(
                        "error",
                        UiDiagnosticCodes.SchemaValidationFailed,
                        path,
                        message));
                }
            }
        }

        if (result.Details is { Count: > 0 })
        {
            foreach (var detail in result.Details)
            {
                if (detail is null || detail.IsValid)
                {
                    continue;
                }

                CollectErrors(detail, diagnostics, seen);
            }
        }
    }

    private static void ScanForbiddenFields(
        JsonElement element,
        string path,
        List<UiDiagnostic> diagnostics,
        int depth)
    {
        if (depth > 512)
        {
            return;
        }

        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                foreach (var property in element.EnumerateObject())
                {
                    var childPath = $"{path}.{property.Name}";
                    if (ForbiddenPropertyNames.Contains(property.Name))
                    {
                        diagnostics.Add(new UiDiagnostic(
                            "error",
                            UiDiagnosticCodes.ForbiddenField,
                            childPath,
                            $"Field '{property.Name}' is forbidden: UI Definitions must not contain executable source or SQL fields."));
                        if (SqlPropertyNames.Contains(property.Name))
                        {
                            diagnostics.Add(new UiDiagnostic(
                                "error",
                                UiDiagnosticCodes.RawSqlBinding,
                                childPath,
                                $"Field '{property.Name}' is forbidden: raw SQL data bindings are not allowed."));
                        }
                    }

                    ScanForbiddenFields(property.Value, childPath, diagnostics, depth + 1);
                }

                break;
            case JsonValueKind.Array:
                var index = 0;
                foreach (var item in element.EnumerateArray())
                {
                    ScanForbiddenFields(item, $"{path}[{index}]", diagnostics, depth + 1);
                    index++;
                }

                break;
        }
    }

    private static HashSet<string> CollectViewIds(JsonElement definition, List<UiDiagnostic> diagnostics)
    {
        var viewIds = new HashSet<string>(StringComparer.Ordinal);
        if (!definition.TryGetProperty("views", out var views) || views.ValueKind != JsonValueKind.Array)
        {
            return viewIds;
        }

        var index = 0;
        foreach (var view in views.EnumerateArray())
        {
            if (view.ValueKind == JsonValueKind.Object
                && view.TryGetProperty("view_id", out var viewIdElement)
                && viewIdElement.ValueKind == JsonValueKind.String)
            {
                var viewId = viewIdElement.GetString();
                if (!string.IsNullOrEmpty(viewId) && !viewIds.Add(viewId))
                {
                    diagnostics.Add(new UiDiagnostic(
                        "error",
                        UiDiagnosticCodes.DuplicateViewId,
                        $"$.views[{index}].view_id",
                        $"Duplicate view_id '{viewId}'.",
                        viewId));
                }
            }

            index++;
        }

        return viewIds;
    }

    private static LayoutScanResult CollectLayoutNodes(
        JsonElement definition,
        HashSet<string> declaredViews,
        List<UiDiagnostic> diagnostics)
    {
        var result = new LayoutScanResult();
        var allNodeIds = new HashSet<string>(StringComparer.Ordinal);
        var state = new LayoutScanState(allNodeIds, declaredViews, result, diagnostics);

        if (definition.TryGetProperty("layout", out var pageLayout) && pageLayout.ValueKind == JsonValueKind.Object)
        {
            WalkLayoutNode(pageLayout, "$.layout", 1, new HashSet<string>(StringComparer.Ordinal), state);
        }

        if (definition.TryGetProperty("views", out var views) && views.ValueKind == JsonValueKind.Array)
        {
            var index = 0;
            foreach (var view in views.EnumerateArray())
            {
                if (view.ValueKind == JsonValueKind.Object
                    && view.TryGetProperty("layout", out var viewLayout)
                    && viewLayout.ValueKind == JsonValueKind.Object)
                {
                    WalkLayoutNode(viewLayout, $"$.views[{index}].layout", 1, new HashSet<string>(StringComparer.Ordinal), state);
                }

                index++;
            }
        }

        result.AllNodeIds = allNodeIds;
        return result;
    }

    private static void WalkLayoutNode(
        JsonElement node,
        string path,
        int depth,
        HashSet<string> ancestors,
        LayoutScanState state)
    {
        if (node.ValueKind != JsonValueKind.Object)
        {
            return;
        }

        state.NodeCount++;
        if (state.NodeCount > MaxLayoutNodes && !state.TooLargeReported)
        {
            state.TooLargeReported = true;
            state.Result.HasStructuralLimitError = true;
            state.Diagnostics.Add(new UiDiagnostic(
                "error",
                UiDiagnosticCodes.LayoutTooLarge,
                path,
                $"Layout contains more than {MaxLayoutNodes} nodes."));
        }

        if (depth > MaxLayoutDepth)
        {
            if (!state.TooDeepReported)
            {
                state.TooDeepReported = true;
                state.Result.HasStructuralLimitError = true;
                state.Diagnostics.Add(new UiDiagnostic(
                    "error",
                    UiDiagnosticCodes.LayoutTooDeep,
                    path,
                    $"Layout nesting depth exceeds the maximum of {MaxLayoutDepth}."));
            }

            return;
        }

        string? nodeId = null;
        if (node.TryGetProperty("id", out var idElement) && idElement.ValueKind == JsonValueKind.String)
        {
            nodeId = idElement.GetString();
        }

        var addedToAncestors = false;
        if (!string.IsNullOrEmpty(nodeId))
        {
            if (ancestors.Contains(nodeId))
            {
                state.Diagnostics.Add(new UiDiagnostic(
                    "error",
                    UiDiagnosticCodes.LayoutCycle,
                    $"{path}.id",
                    $"Layout node '{nodeId}' forms a cycle in the ancestor chain.",
                    nodeId));
            }
            else if (!state.AllNodeIds.Add(nodeId))
            {
                state.Diagnostics.Add(new UiDiagnostic(
                    "error",
                    UiDiagnosticCodes.DuplicateNodeId,
                    $"{path}.id",
                    $"Duplicate layout node id '{nodeId}'.",
                    nodeId));
            }

            addedToAncestors = ancestors.Add(nodeId);
        }

        var nodeType = node.TryGetProperty("type", out var typeElement) && typeElement.ValueKind == JsonValueKind.String
            ? typeElement.GetString()
            : null;

        if (string.Equals(nodeType, "component", StringComparison.Ordinal))
        {
            if (node.TryGetProperty("component", out var component) && component.ValueKind == JsonValueKind.Object)
            {
                ValidateComponentReference(component, $"{path}.component", nodeId, depth, state);
            }
            else
            {
                state.Diagnostics.Add(new UiDiagnostic(
                    "error",
                    UiDiagnosticCodes.ComponentReferenceInvalid,
                    $"{path}.component",
                    "Component layout node requires a component reference.",
                    nodeId));
            }
        }

        if (node.TryGetProperty("children", out var children) && children.ValueKind == JsonValueKind.Array)
        {
            WalkChildren(children, $"{path}.children", depth + 1, ancestors, state);
        }

        if (addedToAncestors && nodeId is not null)
        {
            ancestors.Remove(nodeId);
        }
    }

    private static void WalkChildren(
        JsonElement children,
        string path,
        int depth,
        HashSet<string> ancestors,
        LayoutScanState state)
    {
        var index = 0;
        foreach (var child in children.EnumerateArray())
        {
            WalkLayoutNode(child, $"{path}[{index}]", depth, ancestors, state);
            index++;
        }
    }

    private static void ValidateComponentReference(
        JsonElement component,
        string path,
        string? nodeId,
        int depth,
        LayoutScanState state)
    {
        var componentId = component.TryGetProperty("component_id", out var componentIdElement)
            && componentIdElement.ValueKind == JsonValueKind.String
            ? componentIdElement.GetString()
            : null;
        var version = component.TryGetProperty("version", out var versionElement)
            && versionElement.ValueKind == JsonValueKind.String
            ? versionElement.GetString()
            : null;
        if (string.IsNullOrWhiteSpace(componentId) || string.IsNullOrWhiteSpace(version))
        {
            state.Diagnostics.Add(new UiDiagnostic(
                "error",
                UiDiagnosticCodes.ComponentReferenceInvalid,
                path,
                "Component reference must declare component_id and version.",
                nodeId));
        }

        if (component.TryGetProperty("props", out var props) && props.ValueKind == JsonValueKind.Object)
        {
            if (props.TryGetProperty("view_id", out var viewIdElement) && viewIdElement.ValueKind == JsonValueKind.String)
            {
                var viewId = viewIdElement.GetString();
                if (!string.IsNullOrEmpty(viewId))
                {
                    state.Result.ReferencedViews.Add(viewId);
                    if (!state.DeclaredViews.Contains(viewId))
                    {
                        state.Diagnostics.Add(new UiDiagnostic(
                            "error",
                            UiDiagnosticCodes.ViewReferenceNotFound,
                            $"{path}.props.view_id",
                            $"Referenced view '{viewId}' is not declared in views.",
                            nodeId));
                    }
                }
            }

            if (props.TryGetProperty("interaction_id", out var interactionElement)
                && interactionElement.ValueKind == JsonValueKind.String)
            {
                var interactionId = interactionElement.GetString();
                if (!string.IsNullOrEmpty(interactionId))
                {
                    state.Result.ReferencedInteractions.Add(interactionId);
                }
            }
        }

        if (component.TryGetProperty("children", out var children) && children.ValueKind == JsonValueKind.Array)
        {
            WalkChildren(children, $"{path}.children", depth + 1, new HashSet<string>(StringComparer.Ordinal), state);
        }
    }

    private static void CollectInteractionData(
        JsonElement definition,
        HashSet<string> declaredViews,
        LayoutScanResult layoutResult,
        List<UiDiagnostic> diagnostics)
    {
        if (!definition.TryGetProperty("interactions", out var interactions)
            || interactions.ValueKind != JsonValueKind.Array)
        {
            foreach (var referenced in layoutResult.ReferencedInteractions)
            {
                if (!layoutResult.DeclaredInteractions.Contains(referenced))
                {
                    diagnostics.Add(new UiDiagnostic(
                        "error",
                        UiDiagnosticCodes.InteractionReferenceNotFound,
                        "$.interactions",
                        $"Referenced interaction '{referenced}' is not declared."));
                }
            }

            return;
        }

        var index = 0;
        foreach (var interaction in interactions.EnumerateArray())
        {
            if (interaction.ValueKind != JsonValueKind.Object)
            {
                index++;
                continue;
            }

            var interactionId = interaction.TryGetProperty("interaction_id", out var idElement)
                && idElement.ValueKind == JsonValueKind.String
                ? idElement.GetString()
                : null;
            if (!string.IsNullOrEmpty(interactionId) && !layoutResult.DeclaredInteractions.Add(interactionId))
            {
                diagnostics.Add(new UiDiagnostic(
                    "error",
                    UiDiagnosticCodes.DuplicateInteractionId,
                    $"$.interactions[{index}].interaction_id",
                    $"Duplicate interaction_id '{interactionId}'.",
                    interactionId));
            }

            if (interaction.TryGetProperty("trigger", out var trigger)
                && trigger.ValueKind == JsonValueKind.Object
                && trigger.TryGetProperty("source_node_id", out var sourceElement)
                && sourceElement.ValueKind == JsonValueKind.String)
            {
                var sourceNodeId = sourceElement.GetString();
                if (!string.IsNullOrEmpty(sourceNodeId) && !layoutResult.AllNodeIds.Contains(sourceNodeId))
                {
                    diagnostics.Add(new UiDiagnostic(
                        "error",
                        UiDiagnosticCodes.TriggerSourceNotFound,
                        $"$.interactions[{index}].trigger.source_node_id",
                        $"Trigger source node '{sourceNodeId}' does not exist in the layout.",
                        interactionId));
                }
            }

            if (interaction.TryGetProperty("action", out var action) && action.ValueKind == JsonValueKind.Object)
            {
                ValidateAction(action, $"$.interactions[{index}].action", interactionId, declaredViews, diagnostics);
            }

            index++;
        }

        foreach (var referenced in layoutResult.ReferencedInteractions)
        {
            if (!layoutResult.DeclaredInteractions.Contains(referenced))
            {
                diagnostics.Add(new UiDiagnostic(
                    "error",
                    UiDiagnosticCodes.InteractionReferenceNotFound,
                    "$.interactions",
                    $"Referenced interaction '{referenced}' is not declared."));
            }
        }
    }

    private static void ValidateAction(
        JsonElement action,
        string path,
        string? interactionId,
        HashSet<string> declaredViews,
        List<UiDiagnostic> diagnostics)
    {
        var type = action.TryGetProperty("type", out var typeElement) && typeElement.ValueKind == JsonValueKind.String
            ? typeElement.GetString()
            : null;

        switch (type)
        {
            case "command":
                if (!action.TryGetProperty("command", out var command) || command.ValueKind != JsonValueKind.Object)
                {
                    diagnostics.Add(new UiDiagnostic(
                        "error",
                        UiDiagnosticCodes.CommandOperationReferenceMissing,
                        $"{path}.command",
                        "Command action requires a command binding with operation_id and operation_version.",
                        interactionId));
                    break;
                }

                var hasOperationId = command.TryGetProperty("operation_id", out var operationIdElement)
                    && operationIdElement.ValueKind == JsonValueKind.String
                    && !string.IsNullOrWhiteSpace(operationIdElement.GetString());
                var hasOperationVersion = command.TryGetProperty("operation_version", out var versionElement)
                    && versionElement.ValueKind == JsonValueKind.Number
                    && versionElement.TryGetInt64(out var version)
                    && version >= 1;
                if (!hasOperationId || !hasOperationVersion)
                {
                    diagnostics.Add(new UiDiagnostic(
                        "error",
                        UiDiagnosticCodes.CommandOperationReferenceMissing,
                        $"{path}.command",
                        "Command binding must reference a formal Operation via operation_id and a positive integer operation_version.",
                        interactionId));
                }

                break;
            case "composition":
                if (action.TryGetProperty("steps", out var steps) && steps.ValueKind == JsonValueKind.Array)
                {
                    var stepIndex = 0;
                    foreach (var step in steps.EnumerateArray())
                    {
                        if (step.ValueKind == JsonValueKind.Object)
                        {
                            ValidateAction(step, $"{path}.steps[{stepIndex}]", interactionId, declaredViews, diagnostics);
                        }

                        stepIndex++;
                    }
                }

                break;
            case "navigation":
                if (action.TryGetProperty("target", out var target) && target.ValueKind == JsonValueKind.Object
                    && target.TryGetProperty("view_id", out var viewIdElement)
                    && viewIdElement.ValueKind == JsonValueKind.String)
                {
                    var viewId = viewIdElement.GetString();
                    if (!string.IsNullOrEmpty(viewId) && !declaredViews.Contains(viewId))
                    {
                        diagnostics.Add(new UiDiagnostic(
                            "error",
                            UiDiagnosticCodes.ViewReferenceNotFound,
                            $"{path}.target.view_id",
                            $"Navigation target view '{viewId}' is not declared in views.",
                            interactionId));
                    }
                }

                break;
        }
    }

    private static void ValidateBindings(JsonElement definition, List<UiDiagnostic> diagnostics)
    {
        if (!definition.TryGetProperty("views", out var views) || views.ValueKind != JsonValueKind.Array)
        {
            return;
        }

        var index = 0;
        foreach (var view in views.EnumerateArray())
        {
            if (view.ValueKind == JsonValueKind.Object
                && view.TryGetProperty("data_source", out var dataSource)
                && dataSource.ValueKind == JsonValueKind.Object)
            {
                ValidateDataSource(dataSource, $"$.views[{index}].data_source", diagnostics);
            }

            index++;
        }
    }

    private static void ValidateDataSource(JsonElement dataSource, string path, List<UiDiagnostic> diagnostics)
    {
        if (!dataSource.TryGetProperty("source", out var source) || source.ValueKind != JsonValueKind.Object)
        {
            diagnostics.Add(new UiDiagnostic(
                "error",
                UiDiagnosticCodes.BindingReferenceIncomplete,
                $"{path}.source",
                "Data binding requires a source object."));
            return;
        }

        foreach (var property in source.EnumerateObject())
        {
            if (SqlPropertyNames.Contains(property.Name))
            {
                diagnostics.Add(new UiDiagnostic(
                    "error",
                    UiDiagnosticCodes.RawSqlBinding,
                    $"{path}.source.{property.Name}",
                    "Data bindings must reference a BQM query or read-only resource; raw SQL is forbidden."));
            }
        }

        var type = source.TryGetProperty("type", out var typeElement) && typeElement.ValueKind == JsonValueKind.String
            ? typeElement.GetString()
            : null;

        if (string.Equals(type, "bqm_query", StringComparison.Ordinal))
        {
            var hasQueryId = source.TryGetProperty("query_id", out var queryIdElement)
                && queryIdElement.ValueKind == JsonValueKind.String
                && !string.IsNullOrWhiteSpace(queryIdElement.GetString());
            var hasQueryVersion = source.TryGetProperty("query_version", out var versionElement)
                && versionElement.ValueKind == JsonValueKind.Number
                && versionElement.TryGetInt64(out var version)
                && version >= 1;
            if (!hasQueryId || !hasQueryVersion)
            {
                diagnostics.Add(new UiDiagnostic(
                    "error",
                    UiDiagnosticCodes.BindingReferenceIncomplete,
                    $"{path}.source",
                    "bqm_query data binding requires query_id and a positive integer query_version."));
            }

            return;
        }

        if (string.Equals(type, "readonly_resource", StringComparison.Ordinal))
        {
            var hasResourceId = source.TryGetProperty("resource_id", out var resourceElement)
                && resourceElement.ValueKind == JsonValueKind.String
                && !string.IsNullOrWhiteSpace(resourceElement.GetString());
            if (!hasResourceId)
            {
                diagnostics.Add(new UiDiagnostic(
                    "error",
                    UiDiagnosticCodes.BindingReferenceIncomplete,
                    $"{path}.source",
                    "readonly_resource data binding requires resource_id."));
            }

            return;
        }

        diagnostics.Add(new UiDiagnostic(
            "error",
            UiDiagnosticCodes.RawSqlBinding,
            $"{path}.source.type",
            $"Unsupported data binding source type '{type ?? "<missing>"}'; only bqm_query and readonly_resource are allowed."));
    }

    private static string FindSchemaPath()
    {
        foreach (var start in new[] { AppContext.BaseDirectory, Directory.GetCurrentDirectory() })
        {
            if (string.IsNullOrWhiteSpace(start))
            {
                continue;
            }

            var directory = new DirectoryInfo(start);
            while (directory is not null)
            {
                var candidate = Path.Combine(
                    directory.FullName,
                    "definitions",
                    "schemas",
                    "ui",
                    "ui-definition.schema.json");
                if (File.Exists(candidate))
                {
                    return candidate;
                }

                directory = directory.Parent;
            }
        }

        throw new InvalidOperationException(
            "Unable to locate 'definitions/schemas/ui/ui-definition.schema.json' from the application base directory or current directory.");
    }

    private sealed class LayoutScanResult
    {
        public bool HasStructuralLimitError { get; set; }

        public HashSet<string> AllNodeIds { get; set; } = new(StringComparer.Ordinal);

        public HashSet<string> ReferencedViews { get; } = new(StringComparer.Ordinal);

        public HashSet<string> ReferencedInteractions { get; } = new(StringComparer.Ordinal);

        public HashSet<string> DeclaredInteractions { get; } = new(StringComparer.Ordinal);
    }

    private sealed class LayoutScanState
    {
        public LayoutScanState(
            HashSet<string> allNodeIds,
            HashSet<string> declaredViews,
            LayoutScanResult result,
            List<UiDiagnostic> diagnostics)
        {
            AllNodeIds = allNodeIds;
            DeclaredViews = declaredViews;
            Result = result;
            Diagnostics = diagnostics;
        }

        public HashSet<string> AllNodeIds { get; }

        public HashSet<string> DeclaredViews { get; }

        public LayoutScanResult Result { get; }

        public List<UiDiagnostic> Diagnostics { get; }

        public int NodeCount { get; set; }

        public bool TooDeepReported { get; set; }

        public bool TooLargeReported { get; set; }
    }
}
