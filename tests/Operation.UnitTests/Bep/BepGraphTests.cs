using System.Text.Json;
using LowCodePlatform.Operation.Contracts;
using LowCodePlatform.Operation.Domain.Bep;
using LowCodePlatform.Operation.UnitTests.TestSupport;
using Xunit;

namespace LowCodePlatform.Operation.UnitTests.Bep;

public sealed class BepGraphTests
{
    private static BepDefinitionDocument LoadSample(string relativePath) =>
        JsonSerializer.Deserialize<BepDefinitionDocument>(SchemaTestHelper.ReadRepoText(relativePath))!;

    private static BepDefinitionDocument Parse(string json) =>
        JsonSerializer.Deserialize<BepDefinitionDocument>(json)!;

    [Theory]
    [InlineData("definitions/schemas/bep/samples/valid-order-bep.json")]
    [InlineData("definitions/schemas/bep/samples/valid-parallel-join-bep.json")]
    [InlineData("definitions/schemas/bep/samples/valid-explicit-loop-bep.json")]
    public void Validate_ShouldAcceptValidSamples(string relativePath)
    {
        var result = BepGraphValidator.Validate(LoadSample(relativePath));

        Assert.True(result.IsValid, string.Join("; ", result.Diagnostics.Select(d => d.Message)));
        Assert.Empty(result.Diagnostics);
    }

    [Theory]
    [InlineData("definitions/schemas/bep/samples/invalid-unknown-node-type.json", BepErrorCodes.NodeTypeUnsupported)]
    [InlineData("definitions/schemas/bep/samples/invalid-join-without-policy.json", BepErrorCodes.JoinPolicyRequired)]
    [InlineData("definitions/schemas/bep/samples/invalid-read-missing-entity.json", BepErrorCodes.NodeConfigInvalid)]
    public void Validate_ShouldReportExpectedCodeForInvalidSamples(string relativePath, string expectedCode)
    {
        var result = BepGraphValidator.Validate(LoadSample(relativePath));

        Assert.False(result.IsValid);
        Assert.Contains(result.Diagnostics, d => d.Code == expectedCode);
    }

    [Fact]
    public void Validate_ShouldRejectDuplicateNodeIds()
    {
        var definition = Parse("""
        {
          "bep_id": "dup_plan",
          "version": 1,
          "name": "dup",
          "nodes": [
            { "node_id": "n_end", "type": "end" },
            { "node_id": "n_end", "type": "end" }
          ],
          "edges": []
        }
        """);

        var result = BepGraphValidator.Validate(definition);

        Assert.False(result.IsValid);
        Assert.Contains(result.Diagnostics, d => d.Code == BepErrorCodes.DuplicateNodeId);
    }

    [Fact]
    public void Validate_ShouldRejectDanglingEdge()
    {
        var definition = Parse("""
        {
          "bep_id": "dangling_plan",
          "version": 1,
          "name": "dangling",
          "nodes": [{ "node_id": "n_end", "type": "end" }],
          "edges": [{ "from": "n_end", "to": "n_missing" }]
        }
        """);

        var result = BepGraphValidator.Validate(definition);

        Assert.False(result.IsValid);
        Assert.Contains(result.Diagnostics, d => d.Code == BepErrorCodes.DanglingEdge);
    }

    [Fact]
    public void Validate_ShouldRejectUnreachableNode()
    {
        var definition = Parse("""
        {
          "bep_id": "unreachable_plan",
          "version": 1,
          "name": "unreachable",
          "nodes": [
            { "node_id": "n_start", "type": "end" },
            { "node_id": "n_orphan_a", "type": "parallel" },
            { "node_id": "n_orphan_b", "type": "parallel" }
          ],
          "edges": [
            { "from": "n_orphan_a", "to": "n_orphan_b" },
            { "from": "n_orphan_b", "to": "n_orphan_a" }
          ]
        }
        """);

        var result = BepGraphValidator.Validate(definition);

        Assert.False(result.IsValid);
        Assert.Contains(result.Diagnostics, d => d.Code == BepErrorCodes.UnreachableNode);
        Assert.Contains(result.Diagnostics, d => d.Message.Contains("n_orphan_a", StringComparison.Ordinal));
    }

    [Fact]
    public void Validate_ShouldRejectImplicitCycle()
    {
        var definition = Parse("""
        {
          "bep_id": "implicit_cycle_plan",
          "version": 1,
          "name": "cycle",
          "nodes": [
            { "node_id": "n_a", "type": "compute", "config": { "assignments": [{ "name": "x", "expression": { "kind": "literal", "value": 1 } }] } },
            { "node_id": "n_b", "type": "compute", "config": { "assignments": [{ "name": "y", "expression": { "kind": "literal", "value": 1 } }] } },
            { "node_id": "n_end", "type": "end" }
          ],
          "edges": [
            { "from": "n_a", "to": "n_b" },
            { "from": "n_b", "to": "n_a" },
            { "from": "n_b", "to": "n_end" }
          ]
        }
        """);

        var result = BepGraphValidator.Validate(definition);

        Assert.False(result.IsValid);
        Assert.Contains(result.Diagnostics, d => d.Code == BepErrorCodes.CycleNotAllowed);
    }

    [Fact]
    public void Validate_ShouldRejectExplicitLoopWithoutExitCondition()
    {
        var definition = Parse("""
        {
          "bep_id": "bad_loop_plan",
          "version": 1,
          "name": "bad loop",
          "nodes": [
            { "node_id": "n_a", "type": "compute", "config": { "assignments": [{ "name": "x", "expression": { "kind": "literal", "value": 1 } }] }, "loop": { "max_iterations": 3 } },
            { "node_id": "n_b", "type": "compute", "config": { "assignments": [{ "name": "y", "expression": { "kind": "literal", "value": 1 } }] }, "loop": { "max_iterations": 3, "exit_condition": { "kind": "literal", "value": true } } },
            { "node_id": "n_end", "type": "end" }
          ],
          "edges": [
            { "from": "n_a", "to": "n_b" },
            { "from": "n_b", "to": "n_a" },
            { "from": "n_b", "to": "n_end" }
          ]
        }
        """);

        var result = BepGraphValidator.Validate(definition);

        Assert.False(result.IsValid);
        Assert.Contains(result.Diagnostics, d => d.Code == BepErrorCodes.LoopDeclarationInvalid);
    }

    [Fact]
    public void Validate_ShouldRejectMissingEndNodeAndMissingEntry()
    {
        var noEnd = Parse("""
        {
          "bep_id": "no_end_plan",
          "version": 1,
          "name": "no end",
          "nodes": [{ "node_id": "n_start", "type": "parallel" }],
          "edges": []
        }
        """);
        Assert.Contains(BepGraphValidator.Validate(noEnd).Diagnostics, d => d.Code == BepErrorCodes.EndNodeMissing);

        var noEntry = Parse("""
        {
          "bep_id": "no_entry_plan",
          "version": 1,
          "name": "no entry",
          "nodes": [
            { "node_id": "n_a", "type": "compute", "config": { "assignments": [{ "name": "x", "expression": { "kind": "literal", "value": 1 } }] } },
            { "node_id": "n_b", "type": "compute", "config": { "assignments": [{ "name": "y", "expression": { "kind": "literal", "value": 1 } }] } }
          ],
          "edges": [
            { "from": "n_a", "to": "n_b" },
            { "from": "n_b", "to": "n_a" }
          ]
        }
        """);
        Assert.Contains(BepGraphValidator.Validate(noEntry).Diagnostics, d => d.Code == BepErrorCodes.EntryNodeMissing);
    }

    [Fact]
    public void Validate_ShouldCheckPortExistenceAndTypeCompatibility()
    {
        var portMissing = Parse("""
        {
          "bep_id": "port_plan",
          "version": 1,
          "name": "ports",
          "nodes": [
            { "node_id": "n_read", "type": "read", "outputs": [{ "name": "order", "type": "object" }], "config": { "entity_id": "SalesOrder" } },
            { "node_id": "n_end", "type": "end", "inputs": [{ "name": "result", "type": "object" }] }
          ],
          "edges": [
            { "from": "n_read", "to": "n_end", "from_port": "missing_port" }
          ]
        }
        """);
        Assert.Contains(BepGraphValidator.Validate(portMissing).Diagnostics, d => d.Code == BepErrorCodes.PortNotFound);

        var typeMismatch = Parse("""
        {
          "bep_id": "port_type_plan",
          "version": 1,
          "name": "port types",
          "nodes": [
            { "node_id": "n_read", "type": "read", "outputs": [{ "name": "order", "type": "string" }], "config": { "entity_id": "SalesOrder" } },
            { "node_id": "n_end", "type": "end", "inputs": [{ "name": "result", "type": "object" }] }
          ],
          "edges": [
            { "from": "n_read", "to": "n_end", "from_port": "order", "to_port": "result" }
          ]
        }
        """);
        Assert.Contains(BepGraphValidator.Validate(typeMismatch).Diagnostics, d => d.Code == BepErrorCodes.PortTypeMismatch);

        var numericCompatible = Parse("""
        {
          "bep_id": "port_numeric_plan",
          "version": 1,
          "name": "port numeric",
          "nodes": [
            { "node_id": "n_read", "type": "read", "outputs": [{ "name": "amount", "type": "number" }], "config": { "entity_id": "SalesOrder" } },
            { "node_id": "n_end", "type": "end", "inputs": [{ "name": "result", "type": "decimal" }] }
          ],
          "edges": [
            { "from": "n_read", "to": "n_end", "from_port": "amount", "to_port": "result" }
          ]
        }
        """);
        Assert.True(BepGraphValidator.Validate(numericCompatible).IsValid);
    }

    [Fact]
    public void EnsureValid_ShouldThrowWithStructuredDiagnostics()
    {
        var definition = Parse("""
        {
          "bep_id": "invalid_plan",
          "version": 1,
          "name": "invalid",
          "nodes": [{ "node_id": "n_join", "type": "join" }, { "node_id": "n_end", "type": "end" }],
          "edges": [{ "from": "n_join", "to": "n_end" }]
        }
        """);

        var exception = Assert.Throws<OperationException>(() => BepGraphValidator.EnsureValid(definition));
        Assert.Equal(BepErrorCodes.InvalidDefinition, exception.Code);
        Assert.Contains(exception.Diagnostics, d => d.Code == BepErrorCodes.JoinPolicyRequired);
    }

    [Fact]
    public void TopologicalSorter_ShouldProduceDeterministicOrder()
    {
        var orderSample = BepTopologicalSorter.Sort(LoadSample("definitions/schemas/bep/samples/valid-order-bep.json"));
        Assert.Equal(new[] { "n_read_order", "n_check_credit", "n_submit_order", "n_end" }, orderSample);

        var parallelSample = BepTopologicalSorter.Sort(LoadSample("definitions/schemas/bep/samples/valid-parallel-join-bep.json"));
        Assert.Equal(new[] { "n_read", "n_split", "n_amount", "n_tax", "n_join", "n_end" }, parallelSample);

        var loopSample = BepTopologicalSorter.Sort(LoadSample("definitions/schemas/bep/samples/valid-explicit-loop-bep.json"));
        Assert.Equal(new[] { "n_read", "n_prepare", "n_verify", "n_end" }, loopSample);

        var again = BepTopologicalSorter.Sort(LoadSample("definitions/schemas/bep/samples/valid-parallel-join-bep.json"));
        Assert.Equal(parallelSample, again);
    }

    [Fact]
    public void TopologicalSorter_ShouldRejectImplicitCycleAndDanglingEdge()
    {
        var cycle = Parse("""
        {
          "bep_id": "cycle_plan",
          "version": 1,
          "name": "cycle",
          "nodes": [
            { "node_id": "n_a", "type": "parallel" },
            { "node_id": "n_b", "type": "parallel" }
          ],
          "edges": [
            { "from": "n_a", "to": "n_b" },
            { "from": "n_b", "to": "n_a" }
          ]
        }
        """);

        Assert.False(BepTopologicalSorter.TrySort(cycle, out var order));
        Assert.Empty(order);
        var exception = Assert.Throws<OperationException>(() => BepTopologicalSorter.Sort(cycle));
        Assert.Equal(BepErrorCodes.CycleNotAllowed, exception.Code);

        var dangling = Parse("""
        {
          "bep_id": "dangling_plan",
          "version": 1,
          "name": "dangling",
          "nodes": [{ "node_id": "n_a", "type": "end" }],
          "edges": [{ "from": "n_a", "to": "n_missing" }]
        }
        """);
        var danglingException = Assert.Throws<OperationException>(() => BepTopologicalSorter.Sort(dangling));
        Assert.Equal(BepErrorCodes.DanglingEdge, danglingException.Code);
    }
}
