using LowCodePlatform.Operation.Contracts;

namespace LowCodePlatform.Operation.Domain.Bep;

/// <summary>
/// Deterministic topological ordering of BEP nodes. Tie-breaking is always ordinal node_id order,
/// so the same definition always yields the same execution order. Graph cycles are rejected unless
/// every node on the cycle declares an explicit bounded loop; declared loop-back edges are removed
/// before ordering.
/// </summary>
public static class BepTopologicalSorter
{
    public static IReadOnlyList<string> Sort(BepDefinitionDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);

        var nodes = document.Nodes ?? [];
        var nodeById = new Dictionary<string, BepNode>(StringComparer.Ordinal);
        foreach (var node in nodes)
        {
            if (node is null || string.IsNullOrWhiteSpace(node.NodeId) || !nodeById.TryAdd(node.NodeId, node))
            {
                throw GraphError(BepErrorCodes.DuplicateNodeId, $"Duplicate or empty node_id '{node?.NodeId}'.");
            }
        }

        var adjacency = nodeById.Keys.ToDictionary(id => id, _ => new HashSet<string>(StringComparer.Ordinal), StringComparer.Ordinal);
        foreach (var edge in document.Edges ?? [])
        {
            if (edge is null
                || string.IsNullOrEmpty(edge.From)
                || string.IsNullOrEmpty(edge.To)
                || !adjacency.ContainsKey(edge.From)
                || !adjacency.ContainsKey(edge.To))
            {
                throw GraphError(BepErrorCodes.DanglingEdge, $"Edge '{edge?.From}' -> '{edge?.To}' references a missing node.");
            }

            adjacency[edge.From].Add(edge.To);
        }

        var sortedAdjacency = adjacency.ToDictionary(
            pair => pair.Key,
            pair => pair.Value.OrderBy(id => id, StringComparer.Ordinal).ToArray(),
            StringComparer.Ordinal);

        var cycleNodes = BepGraphAnalysis.FindCycleNodes(nodeById.Keys, sortedAdjacency.ToDictionary(pair => pair.Key, pair => pair.Value.ToList(), StringComparer.Ordinal));
        if (cycleNodes.Count > 0)
        {
            foreach (var nodeId in cycleNodes.OrderBy(id => id, StringComparer.Ordinal))
            {
                var loop = nodeById[nodeId].Loop;
                if (loop is null)
                {
                    throw GraphError(BepErrorCodes.CycleNotAllowed, $"Node '{nodeId}' participates in an implicit cycle.");
                }

                if (loop.MaxIterations < 1 || loop.ExitCondition is null)
                {
                    throw GraphError(BepErrorCodes.LoopDeclarationInvalid, $"Node '{nodeId}' loop must declare max_iterations >= 1 and exit_condition.");
                }
            }

            sortedAdjacency = RemoveBackEdges(sortedAdjacency, cycleNodes);
        }

        return KahnSort(nodeById.Keys, sortedAdjacency);
    }

    public static bool TrySort(BepDefinitionDocument document, out IReadOnlyList<string> order)
    {
        try
        {
            order = Sort(document);
            return true;
        }
        catch (OperationException)
        {
            order = [];
            return false;
        }
    }

    private static Dictionary<string, string[]> RemoveBackEdges(
        Dictionary<string, string[]> adjacency,
        HashSet<string> cycleNodes)
    {
        var state = new Dictionary<string, int>(StringComparer.Ordinal);
        var filtered = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        foreach (var nodeId in adjacency.Keys)
        {
            filtered[nodeId] = [];
        }

        void Visit(string node)
        {
            state[node] = 1;
            foreach (var next in adjacency[node])
            {
                if (!state.TryGetValue(next, out var nextState))
                {
                    filtered[node].Add(next);
                    Visit(next);
                }
                else if (nextState == 0)
                {
                    filtered[node].Add(next);
                    Visit(next);
                }
                else if (nextState == 1)
                {
                    // Back edge closing a cycle: allowed only because the cycle is explicitly declared.
                    if (!cycleNodes.Contains(node) && !cycleNodes.Contains(next))
                    {
                        throw GraphError(BepErrorCodes.CycleNotAllowed, $"Undeclared cycle edge '{node}' -> '{next}'.");
                    }
                }
                else
                {
                    filtered[node].Add(next);
                }
            }

            state[node] = 2;
        }

        var roots = adjacency.Keys
            .Where(nodeId => !adjacency.Values.Any(targets => targets.Contains(nodeId, StringComparer.Ordinal)))
            .OrderBy(id => id, StringComparer.Ordinal)
            .Concat(adjacency.Keys.OrderBy(id => id, StringComparer.Ordinal));

        foreach (var root in roots)
        {
            if (!state.ContainsKey(root))
            {
                Visit(root);
            }
        }

        return filtered.ToDictionary(pair => pair.Key, pair => pair.Value.ToArray(), StringComparer.Ordinal);
    }

    private static IReadOnlyList<string> KahnSort(IEnumerable<string> nodeIds, Dictionary<string, string[]> adjacency)
    {
        var inDegree = nodeIds.ToDictionary(id => id, _ => 0, StringComparer.Ordinal);
        foreach (var targets in adjacency.Values)
        {
            foreach (var target in targets)
            {
                inDegree[target]++;
            }
        }

        var ready = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var (nodeId, degree) in inDegree)
        {
            if (degree == 0)
            {
                ready.Add(nodeId);
            }
        }

        var order = new List<string>(inDegree.Count);
        while (ready.Count > 0)
        {
            var current = ready.Min!;
            ready.Remove(current);
            order.Add(current);

            foreach (var next in adjacency[current])
            {
                inDegree[next]--;
                if (inDegree[next] == 0)
                {
                    ready.Add(next);
                }
            }
        }

        if (order.Count != inDegree.Count)
        {
            throw GraphError(BepErrorCodes.TopologyInvalid, "Graph cannot be topologically ordered.");
        }

        return order;
    }

    private static OperationException GraphError(string code, string message) =>
        OperationException.WithDiagnostics(
            code,
            message,
            [new OperationDiagnostic(code, OperationDiagnosticSeverity.Error, "$", message)]);
}
