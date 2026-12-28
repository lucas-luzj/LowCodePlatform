using System.Text.Json;
using System.Text.RegularExpressions;
using LowCodePlatform.Operation.Contracts;
using LowCodePlatform.Operation.Domain.Operations;
using LowCodePlatform.Operation.Domain.Rules;

namespace LowCodePlatform.Operation.Domain.Bep;

public sealed record BepValidationResult(bool IsValid, IReadOnlyList<OperationDiagnostic> Diagnostics)
{
    public static BepValidationResult Ok() => new(true, []);
}

/// <summary>
/// Static graph validator for BEP definitions: duplicate node ids, dangling edges, unreachable
/// nodes, implicit cycles (explicit loops require max_iterations and exit_condition), mandatory
/// join policy, port type compatibility and node configuration completeness.
/// </summary>
public static class BepGraphValidator
{
    private static readonly Regex NodeIdRegex = new(OperationDefinitionParser.OperationIdPattern, RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex EntityIdRegex = new(OperationDefinitionParser.EntityIdPattern, RegexOptions.Compiled | RegexOptions.CultureInvariant);

    public static BepValidationResult Validate(BepDefinitionDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);

        var diagnostics = new List<OperationDiagnostic>();

        if (!NodeIdRegex.IsMatch(document.BepId ?? string.Empty))
        {
            Add(diagnostics, BepErrorCodes.InvalidDefinition, "$.bep_id", "bep_id must match ^[a-z][a-z0-9_]{0,149}$.");
        }

        if (document.Version < 1)
        {
            Add(diagnostics, BepErrorCodes.InvalidDefinition, "$.version", "version must be >= 1.");
        }

        if (string.IsNullOrWhiteSpace(document.Name) || document.Name.Length > 200)
        {
            Add(diagnostics, BepErrorCodes.InvalidDefinition, "$.name", "name is required and must be at most 200 characters.");
        }

        var nodes = document.Nodes ?? [];
        if (nodes.Count == 0)
        {
            Add(diagnostics, BepErrorCodes.InvalidDefinition, "$.nodes", "BEP must declare at least one node.");
            return new BepValidationResult(false, diagnostics);
        }

        var nodeById = new Dictionary<string, BepNode>(StringComparer.Ordinal);
        var index = 0;
        foreach (var node in nodes)
        {
            var path = $"$.nodes[{index}]";
            if (node is null || string.IsNullOrEmpty(node.NodeId) || !NodeIdRegex.IsMatch(node.NodeId))
            {
                Add(diagnostics, BepErrorCodes.InvalidDefinition, path + ".node_id", "node_id must match ^[a-z][a-z0-9_]{0,149}$.");
            }
            else if (!nodeById.TryAdd(node.NodeId, node))
            {
                Add(diagnostics, BepErrorCodes.DuplicateNodeId, path + ".node_id", $"Duplicate node_id '{node.NodeId}'.");
            }

            if (node is not null)
            {
                ValidateNode(node, path, diagnostics);
            }

            index++;
        }

        var edges = document.Edges ?? [];
        var incoming = new Dictionary<string, int>(StringComparer.Ordinal);
        var outgoing = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        foreach (var nodeId in nodeById.Keys)
        {
            incoming[nodeId] = 0;
            outgoing[nodeId] = [];
        }

        index = 0;
        foreach (var edge in edges)
        {
            var path = $"$.edges[{index}]";
            if (edge is null
                || string.IsNullOrEmpty(edge.From)
                || string.IsNullOrEmpty(edge.To)
                || !nodeById.ContainsKey(edge.From)
                || !nodeById.ContainsKey(edge.To))
            {
                Add(diagnostics, BepErrorCodes.DanglingEdge, path, $"Edge '{edge?.From}' -> '{edge?.To}' references a missing node.");
                index++;
                continue;
            }

            incoming[edge.To]++;
            outgoing[edge.From].Add(edge.To);
            ValidateEdge(edge, nodeById, path, diagnostics);
            index++;
        }

        if (nodeById.Count > 0)
        {
            var hasEnd = nodeById.Values.Any(node => string.Equals(node.Type, OperationContractConstants.BepNodeTypeEnd, StringComparison.Ordinal));
            if (!hasEnd)
            {
                Add(diagnostics, BepErrorCodes.EndNodeMissing, "$.nodes", "BEP must contain at least one 'end' node.");
            }

            var entryNodes = nodeById.Keys
                .Where(nodeId => incoming.TryGetValue(nodeId, out var count) && count == 0)
                .OrderBy(nodeId => nodeId, StringComparer.Ordinal)
                .ToArray();
            if (entryNodes.Length == 0)
            {
                Add(diagnostics, BepErrorCodes.EntryNodeMissing, "$.nodes", "BEP must contain at least one entry node with no incoming edges.");
            }
            else
            {
                var reachable = new HashSet<string>(StringComparer.Ordinal);
                var queue = new Queue<string>(entryNodes);
                foreach (var entry in entryNodes)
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

                foreach (var nodeId in nodeById.Keys.OrderBy(id => id, StringComparer.Ordinal))
                {
                    if (!reachable.Contains(nodeId))
                    {
                        Add(diagnostics, BepErrorCodes.UnreachableNode, "$.nodes", $"Node '{nodeId}' is unreachable from any entry node.");
                    }
                }
            }

            var cycleNodes = BepGraphAnalysis.FindCycleNodes(nodeById.Keys, outgoing);
            foreach (var nodeId in cycleNodes.OrderBy(id => id, StringComparer.Ordinal))
            {
                var node = nodeById[nodeId];
                if (node.Loop is null)
                {
                    Add(diagnostics, BepErrorCodes.CycleNotAllowed, "$.nodes", $"Node '{nodeId}' participates in a cycle without an explicit loop declaration.");
                }
                else if (node.Loop.MaxIterations < 1 || node.Loop.ExitCondition is null)
                {
                    Add(diagnostics, BepErrorCodes.LoopDeclarationInvalid, "$.nodes", $"Node '{nodeId}' loop must declare max_iterations >= 1 and exit_condition.");
                }
            }
        }

        if (document.OutputMapping is { } outputMapping)
        {
            foreach (var (key, expression) in outputMapping.OrderBy(pair => pair.Key, StringComparer.Ordinal))
            {
                if (string.IsNullOrWhiteSpace(key))
                {
                    Add(diagnostics, BepErrorCodes.OutputMappingInvalid, "$.output_mapping", "output_mapping key must not be empty.");
                }

                ValidateExpression(expression, $"$.output_mapping.{key}", diagnostics);
            }
        }

        return new BepValidationResult(diagnostics.Count == 0, diagnostics);
    }

    public static void EnsureValid(BepDefinitionDocument document)
    {
        var result = Validate(document);
        if (!result.IsValid)
        {
            throw OperationException.WithDiagnostics(
                BepErrorCodes.InvalidDefinition,
                $"BEP definition '{document?.BepId}' is invalid: {result.Diagnostics[0].Message}",
                result.Diagnostics);
        }
    }

    private static void ValidateNode(BepNode node, string path, List<OperationDiagnostic> diagnostics)
    {
        if (!OperationContractConstants.BepNodeTypes.Contains(node.Type))
        {
            Add(diagnostics, BepErrorCodes.NodeTypeUnsupported, path + ".type", $"Node type '{node.Type}' is not supported.");
            return;
        }

        ValidatePorts(node.Inputs, path + ".inputs", diagnostics);
        ValidatePorts(node.Outputs, path + ".outputs", diagnostics);

        if (node.Retry is { } retry)
        {
            if (retry.MaxAttempts < 1 || retry.BackoffSeconds is < 0)
            {
                Add(diagnostics, BepErrorCodes.RetryPolicyInvalid, path + ".retry", "retry.max_attempts must be >= 1 and backoff_seconds >= 0.");
            }
        }

        if (node.TimeoutSeconds is <= 0)
        {
            Add(diagnostics, BepErrorCodes.TimeoutInvalid, path + ".timeout_seconds", "timeout_seconds must be >= 1.");
        }

        if (node.Loop is { } loop)
        {
            if (loop.MaxIterations < 1)
            {
                Add(diagnostics, BepErrorCodes.LoopDeclarationInvalid, path + ".loop.max_iterations", "loop.max_iterations must be >= 1.");
            }

            if (loop.ExitCondition is null)
            {
                Add(diagnostics, BepErrorCodes.LoopDeclarationInvalid, path + ".loop.exit_condition", "loop.exit_condition is required.");
            }
            else
            {
                ValidateExpression(loop.ExitCondition.Value, path + ".loop.exit_condition", diagnostics);
            }
        }

        if (!string.Equals(node.Type, OperationContractConstants.BepNodeTypeJoin, StringComparison.Ordinal) && node.JoinPolicy is not null)
        {
            Add(diagnostics, BepErrorCodes.NodeConfigInvalid, path + ".join_policy", "join_policy is only allowed on join nodes.");
        }

        switch (node.Type)
        {
            case OperationContractConstants.BepNodeTypeRead:
                if (node.Config is null || string.IsNullOrWhiteSpace(node.Config.EntityId) || !EntityIdRegex.IsMatch(node.Config.EntityId))
                {
                    Add(diagnostics, BepErrorCodes.NodeConfigInvalid, path + ".config.entity_id", "read node requires a valid config.entity_id.");
                }

                if (node.Config?.RecordId is { } recordId)
                {
                    ValidateExpression(recordId, path + ".config.record_id", diagnostics);
                }

                break;

            case OperationContractConstants.BepNodeTypeCompute:
                if (node.Config?.Assignments is not { Count: > 0 })
                {
                    Add(diagnostics, BepErrorCodes.NodeConfigInvalid, path + ".config.assignments", "compute node requires at least one assignment.");
                }
                else
                {
                    var assignmentIndex = 0;
                    foreach (var assignment in node.Config.Assignments)
                    {
                        if (string.IsNullOrWhiteSpace(assignment.Name))
                        {
                            Add(diagnostics, BepErrorCodes.NodeConfigInvalid, $"{path}.config.assignments[{assignmentIndex}].name", "Assignment name is required.");
                        }

                        if (assignment.Expression is null)
                        {
                            Add(diagnostics, BepErrorCodes.NodeConfigInvalid, $"{path}.config.assignments[{assignmentIndex}].expression", "Assignment expression is required.");
                        }
                        else
                        {
                            ValidateExpression(assignment.Expression.Value, $"{path}.config.assignments[{assignmentIndex}].expression", diagnostics);
                        }

                        assignmentIndex++;
                    }
                }

                break;

            case OperationContractConstants.BepNodeTypeOperation:
                if (node.Config is null
                    || string.IsNullOrWhiteSpace(node.Config.OperationId)
                    || !NodeIdRegex.IsMatch(node.Config.OperationId))
                {
                    Add(diagnostics, BepErrorCodes.NodeConfigInvalid, path + ".config.operation_id", "operation node requires a valid config.operation_id.");
                }

                if (node.Config?.OperationVersion is <= 0)
                {
                    Add(diagnostics, BepErrorCodes.NodeConfigInvalid, path + ".config.operation_version", "operation_version must be >= 1.");
                }

                if (node.Config?.InputMapping is { } inputMapping)
                {
                    foreach (var (key, expression) in inputMapping.OrderBy(pair => pair.Key, StringComparer.Ordinal))
                    {
                        if (string.IsNullOrWhiteSpace(key))
                        {
                            Add(diagnostics, BepErrorCodes.NodeConfigInvalid, path + ".config.input_mapping", "input_mapping key must not be empty.");
                        }

                        ValidateExpression(expression, $"{path}.config.input_mapping.{key}", diagnostics);
                    }
                }

                break;

            case OperationContractConstants.BepNodeTypeDecision:
                if (node.Config?.Condition is null)
                {
                    Add(diagnostics, BepErrorCodes.NodeConfigInvalid, path + ".config.condition", "decision node requires config.condition.");
                }
                else
                {
                    ValidateExpression(node.Config.Condition.Value, path + ".config.condition", diagnostics);
                }

                break;

            case OperationContractConstants.BepNodeTypeJoin:
                if (!string.Equals(node.JoinPolicy, OperationContractConstants.BepJoinPolicyAll, StringComparison.Ordinal)
                    && !string.Equals(node.JoinPolicy, OperationContractConstants.BepJoinPolicyAny, StringComparison.Ordinal))
                {
                    Add(diagnostics, BepErrorCodes.JoinPolicyRequired, path + ".join_policy", "join node must explicitly declare join_policy 'all' or 'any'.");
                }

                break;

            case OperationContractConstants.BepNodeTypeParallel:
            case OperationContractConstants.BepNodeTypeEnd:
                break;
        }
    }

    private static void ValidatePorts(IReadOnlyList<BepPort>? ports, string path, List<OperationDiagnostic> diagnostics)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var index = 0;
        foreach (var port in ports ?? [])
        {
            if (string.IsNullOrWhiteSpace(port.Name) || !seen.Add(port.Name))
            {
                Add(diagnostics, BepErrorCodes.NodeConfigInvalid, $"{path}[{index}].name", "Port name must be non-empty and unique within a node.");
            }

            if (!OperationContractConstants.BepPortTypes.Contains(port.Type))
            {
                Add(diagnostics, BepErrorCodes.NodeConfigInvalid, $"{path}[{index}].type", $"Port type '{port.Type}' is not supported.");
            }

            index++;
        }
    }

    private static void ValidateEdge(BepEdge edge, IReadOnlyDictionary<string, BepNode> nodeById, string path, List<OperationDiagnostic> diagnostics)
    {
        if (edge.When is { } when)
        {
            ValidateExpression(when, path + ".when", diagnostics);
        }

        var source = nodeById[edge.From];
        var target = nodeById[edge.To];

        BepPort? fromPort = null;
        if (edge.FromPort is not null)
        {
            fromPort = source.Outputs?.FirstOrDefault(port => string.Equals(port.Name, edge.FromPort, StringComparison.Ordinal));
            if (fromPort is null)
            {
                Add(diagnostics, BepErrorCodes.PortNotFound, path + ".from_port", $"Source node '{edge.From}' has no output port '{edge.FromPort}'.");
            }
        }

        BepPort? toPort = null;
        if (edge.ToPort is not null)
        {
            toPort = target.Inputs?.FirstOrDefault(port => string.Equals(port.Name, edge.ToPort, StringComparison.Ordinal));
            if (toPort is null)
            {
                Add(diagnostics, BepErrorCodes.PortNotFound, path + ".to_port", $"Target node '{edge.To}' has no input port '{edge.ToPort}'.");
            }
        }

        if (fromPort is not null && toPort is not null && !PortTypesCompatible(fromPort.Type, toPort.Type))
        {
            Add(
                diagnostics,
                BepErrorCodes.PortTypeMismatch,
                path,
                $"Port type mismatch: '{edge.From}.{fromPort.Name}' ({fromPort.Type}) is not compatible with '{edge.To}.{toPort.Name}' ({toPort.Type}).");
        }
    }

    private static void ValidateExpression(JsonElement element, string path, List<OperationDiagnostic> diagnostics)
    {
        try
        {
            RuleExpressionParser.Parse(element);
        }
        catch (OperationException exception) when (exception.Code == OperationErrorCodes.RuleInvalid)
        {
            Add(diagnostics, OperationErrorCodes.RuleInvalid, path, exception.Message);
        }
    }

    private static bool PortTypesCompatible(string from, string to)
    {
        if (string.Equals(from, to, StringComparison.Ordinal))
        {
            return true;
        }

        if (string.Equals(from, OperationContractConstants.BepPortTypeAny, StringComparison.Ordinal)
            || string.Equals(to, OperationContractConstants.BepPortTypeAny, StringComparison.Ordinal))
        {
            return true;
        }

        return IsNumeric(from) && IsNumeric(to);
    }

    private static bool IsNumeric(string type) =>
        type is OperationContractConstants.BepPortTypeNumber or OperationContractConstants.BepPortTypeDecimal;

    private static void Add(List<OperationDiagnostic> diagnostics, string code, string path, string message) =>
        diagnostics.Add(new OperationDiagnostic(code, OperationDiagnosticSeverity.Error, path, message));
}

internal static class BepGraphAnalysis
{
    /// <summary>Returns all nodes that belong to at least one directed cycle (including self loops).</summary>
    public static HashSet<string> FindCycleNodes(IEnumerable<string> nodeIds, IReadOnlyDictionary<string, List<string>> outgoing)
    {
        var nodes = nodeIds.OrderBy(id => id, StringComparer.Ordinal).ToArray();
        var indexByNode = new Dictionary<string, int>(StringComparer.Ordinal);
        var lowLink = new Dictionary<string, int>(StringComparer.Ordinal);
        var onStack = new HashSet<string>(StringComparer.Ordinal);
        var stack = new Stack<string>();
        var cycleNodes = new HashSet<string>(StringComparer.Ordinal);
        var counter = 0;

        void StrongConnect(string node)
        {
            indexByNode[node] = counter;
            lowLink[node] = counter;
            counter++;
            stack.Push(node);
            onStack.Add(node);

            foreach (var next in outgoing[node].OrderBy(id => id, StringComparer.Ordinal))
            {
                if (!indexByNode.ContainsKey(next))
                {
                    StrongConnect(next);
                    lowLink[node] = Math.Min(lowLink[node], lowLink[next]);
                }
                else if (onStack.Contains(next))
                {
                    lowLink[node] = Math.Min(lowLink[node], indexByNode[next]);
                }
            }

            if (lowLink[node] == indexByNode[node])
            {
                var component = new List<string>();
                string current;
                do
                {
                    current = stack.Pop();
                    onStack.Remove(current);
                    component.Add(current);
                }
                while (!string.Equals(current, node, StringComparison.Ordinal));

                if (component.Count > 1)
                {
                    foreach (var member in component)
                    {
                        cycleNodes.Add(member);
                    }
                }
                else if (outgoing[node].Contains(node, StringComparer.Ordinal))
                {
                    cycleNodes.Add(node);
                }
            }
        }

        foreach (var node in nodes)
        {
            if (!indexByNode.ContainsKey(node))
            {
                StrongConnect(node);
            }
        }

        return cycleNodes;
    }
}
