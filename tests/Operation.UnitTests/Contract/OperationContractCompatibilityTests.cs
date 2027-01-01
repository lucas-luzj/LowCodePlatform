using System.Text.Json;
using LowCodePlatform.Operation.Contracts;
using LowCodePlatform.Operation.Domain.Bep;
using LowCodePlatform.Operation.Domain.Operations;
using LowCodePlatform.Operation.Domain.Rules;
using LowCodePlatform.Operation.UnitTests.TestSupport;
using Xunit;

namespace LowCodePlatform.Operation.UnitTests.Contract;

public sealed class OperationContractCompatibilityTests
{
    [Theory]
    [InlineData("definitions/schemas/operation/samples/valid-submit-sales-order.json")]
    [InlineData("definitions/schemas/operation/samples/valid-archive-customer.json")]
    public void ValidOperationSamples_ShouldParseAndTypeCheckAllExpressions(string relativePath)
    {
        var json = SchemaTestHelper.ReadRepoText(relativePath);
        var definition = OperationDefinitionParser.Parse(json);

        foreach (var precondition in definition.Preconditions)
        {
            Assert.Equal(RuleValueType.Bool, RuleTypeChecker.CheckBooleanOrThrow(precondition.Expression));
        }

        foreach (var invariant in definition.Invariants)
        {
            Assert.Equal(RuleValueType.Bool, RuleTypeChecker.CheckBooleanOrThrow(invariant.Expression));
        }

        foreach (var rule in definition.Rules)
        {
            Assert.Equal(RuleValueType.Bool, RuleTypeChecker.CheckBooleanOrThrow(rule.Expression));
        }

        foreach (var effect in definition.Effects)
        {
            RuleTypeChecker.CheckOrThrow(effect.Value);
        }
    }

    [Theory]
    [InlineData("definitions/schemas/operation/samples/invalid-missing-field.json")]
    [InlineData("definitions/schemas/operation/samples/invalid-unknown-field.json")]
    [InlineData("definitions/schemas/operation/samples/invalid-version.json")]
    [InlineData("definitions/schemas/operation/samples/invalid-type.json")]
    [InlineData("definitions/schemas/operation/samples/invalid-expression.json")]
    public void InvalidOperationSamples_ShouldBeRejectedByDomainParser(string relativePath)
    {
        var json = SchemaTestHelper.ReadRepoText(relativePath);

        var exception = Assert.Throws<OperationException>(() => OperationDefinitionParser.Parse(json));
        Assert.Contains(exception.Code, new[] { OperationErrorCodes.DefinitionInvalid, OperationErrorCodes.RuleInvalid });
    }

    [Fact]
    public void ContractRevision_ShouldMatchSchemaNamespaceConvention()
    {
        Assert.Equal("operation-contract/1.0.0", OperationContractConstants.ContractRevision);
        Assert.Equal("workflow-contract/1.0.0", LowCodePlatform.Workflow.Contracts.WorkflowContractConstants.ContractRevision);
        Assert.Equal("1.0.0", OperationContractConstants.SchemaVersion);
        Assert.Equal("1.0.0", LowCodePlatform.Workflow.Contracts.WorkflowContractConstants.SchemaVersion);
    }

    [Fact]
    public void ExecutionStatuses_ShouldSerializeAsExactWireStrings()
    {
        foreach (var status in OperationContractConstants.ExecutionStatuses)
        {
            var result = new OperationExecutionResult
            {
                ExecutionId = Guid.NewGuid(),
                Status = status,
                OperationId = "submit_sales_order",
                OperationVersion = 1,
                CorrelationId = "corr"
            };

            var json = JsonSerializer.Serialize(result);
            using var document = JsonDocument.Parse(json);
            Assert.Equal(status, document.RootElement.GetProperty("status").GetString());
        }
    }

    [Fact]
    public void FrozenWorkflowActionCodes_ShouldRemainStable()
    {
        Assert.Equal("OPERATION_WORKFLOW_ACCEPTED", OperationContractConstants.WorkflowAcceptedResultCode);
        Assert.Equal(409, OperationErrorCodes.GetDefaultHttpStatusCode(OperationErrorCodes.WorkflowTaskConflict));
        Assert.Equal(500, OperationErrorCodes.GetDefaultHttpStatusCode(OperationErrorCodes.ActionFailed));
    }

    [Theory]
    [InlineData("definitions/schemas/bep/samples/valid-order-bep.json")]
    [InlineData("definitions/schemas/bep/samples/valid-parallel-join-bep.json")]
    [InlineData("definitions/schemas/bep/samples/valid-explicit-loop-bep.json")]
    public void ValidBepSamples_ShouldValidateAndSort(string relativePath)
    {
        var definition = JsonSerializer.Deserialize<BepDefinitionDocument>(SchemaTestHelper.ReadRepoText(relativePath))!;

        var validation = BepGraphValidator.Validate(definition);
        Assert.True(validation.IsValid, string.Join("; ", validation.Diagnostics.Select(d => d.Message)));

        var order = BepTopologicalSorter.Sort(definition);
        Assert.Equal(definition.Nodes.Count, order.Count);
        Assert.Equal(order.Count, order.Distinct(StringComparer.Ordinal).Count());
    }
}
