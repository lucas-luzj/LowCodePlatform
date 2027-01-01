using System.Text.Json;
using LowCodePlatform.Operation.Contracts;
using LowCodePlatform.Workflow.Application.Services;
using LowCodePlatform.Workflow.Contracts;
using Xunit;

namespace LowCodePlatform.Workflow.UnitTests.Application;

public sealed class WorkflowExpressionEvaluatorTests
{
    private static JsonElement Parse(string json)
    {
        using var document = JsonDocument.Parse(json);
        return document.RootElement.Clone();
    }

    [Fact]
    public void BuildOperationInput_ShouldEvaluateInputMappingAgainstContext()
    {
        var step = new WorkflowStep
        {
            StepId = "submit_order",
            Type = WorkflowContractConstants.StepTypeOperation,
            OperationId = "submit_sales_order",
            InputMapping = new Dictionary<string, JsonElement>(StringComparer.Ordinal)
            {
                ["amount"] = Parse("""{"kind":"field_ref","field":"credit_limit"}"""),
                ["confirm"] = Parse("""{"kind":"input_ref","path":"confirm"}""")
            }
        };

        var context = Parse("""{"credit_limit": 500, "input": {"confirm": true}}""");
        var result = WorkflowExpressionEvaluator.BuildOperationInput(step, context, Parse("""{"confirm": true}"""));

        Assert.Equal(500m, result.GetProperty("amount").GetDecimal());
        Assert.True(result.GetProperty("confirm").GetBoolean());
    }

    [Fact]
    public void BuildOperationInput_ShouldForwardFallbackInputWithoutMapping()
    {
        var step = new WorkflowStep
        {
            StepId = "submit_order",
            Type = WorkflowContractConstants.StepTypeOperation,
            OperationId = "submit_sales_order"
        };

        var fallback = Parse("""{"confirm": true}""");
        var result = WorkflowExpressionEvaluator.BuildOperationInput(step, Parse("{}"), fallback);

        Assert.True(result.GetProperty("confirm").GetBoolean());
    }

    [Fact]
    public void BuildOperationInput_ShouldResolveNestedInputAndWorkflowMetadataThroughSharedEngine()
    {
        var step = new WorkflowStep
        {
            StepId = "submit_order",
            Type = WorkflowContractConstants.StepTypeOperation,
            OperationId = "submit_sales_order",
            InputMapping = new Dictionary<string, JsonElement>(StringComparer.Ordinal)
            {
                ["confirm"] = Parse("""{"kind":"input_ref","path":"details.confirm"}"""),
                ["principal_id"] = Parse("""{"kind":"context_ref","name":"principal_id"}""")
            }
        };

        const string principalId = "22222222-2222-4222-8222-222222222222";
        var context = JsonSerializer.SerializeToElement(new { _workflow = new { principal_id = principalId } });
        var fallback = Parse("""{"details":{"confirm":true}}""");

        var result = WorkflowExpressionEvaluator.BuildOperationInput(step, context, fallback);

        Assert.True(result.GetProperty("confirm").GetBoolean());
        Assert.Equal(principalId, result.GetProperty("principal_id").GetString());
    }

    [Fact]
    public void BuildOperationInput_ShouldMapEngineEvaluationFailuresToWorkflowErrors()
    {
        var step = new WorkflowStep
        {
            StepId = "submit_order",
            Type = WorkflowContractConstants.StepTypeOperation,
            OperationId = "submit_sales_order",
            InputMapping = new Dictionary<string, JsonElement>(StringComparer.Ordinal)
            {
                ["amount"] = Parse(
                    """{"kind":"binary","op":"div","left":{"kind":"literal","value":1},"right":{"kind":"literal","value":0}}""")
            }
        };

        var exception = Assert.Throws<OperationException>(() =>
            WorkflowExpressionEvaluator.BuildOperationInput(step, Parse("{}"), Parse("{}")));

        Assert.Equal(OperationErrorCodes.RuleEvaluationFailed, exception.Code);
        Assert.Equal(422, exception.HttpStatusCode);
        Assert.NotEmpty(exception.Diagnostics);
    }

    [Fact]
    public void SelectTransition_ShouldPickFirstMatchingConditionalAndRespectConditionalOnly()
    {
        var step = new WorkflowStep
        {
            StepId = "review",
            Type = WorkflowContractConstants.StepTypeHumanTask,
            Transitions =
            [
                new WorkflowTransition
                {
                    To = "approved",
                    When = Parse("""{"kind":"binary","op":"eq","left":{"kind":"field_ref","field":"decision"},"right":{"kind":"literal","value":"approved"}}""")
                },
                new WorkflowTransition
                {
                    To = "rejected",
                    When = Parse("""{"kind":"binary","op":"eq","left":{"kind":"field_ref","field":"decision"},"right":{"kind":"literal","value":"rejected"}}""")
                }
            ]
        };

        var approvedContext = Parse("""{"decision":"approved"}""");
        var approved = WorkflowExpressionEvaluator.SelectTransition(step, approvedContext, null, conditionalOnly: false);
        Assert.NotNull(approved);
        Assert.Equal("approved", approved!.To);

        var unmatched = WorkflowExpressionEvaluator.SelectTransition(step, Parse("""{"decision":"other"}"""), null, conditionalOnly: true);
        Assert.Null(unmatched);

        var unconditionalStep = step with
        {
            Transitions = [new WorkflowTransition { To = "done" }]
        };
        Assert.Null(WorkflowExpressionEvaluator.SelectTransition(unconditionalStep, Parse("{}"), null, conditionalOnly: true));
        Assert.Equal("done", WorkflowExpressionEvaluator.SelectTransition(unconditionalStep, Parse("{}"), null, conditionalOnly: false)!.To);
    }

    [Fact]
    public void TaskInputValidator_ShouldValidateAgainstSchemaAndRejectInvalidInput()
    {
        var schema = Parse("""
            {
              "type": "object",
              "additionalProperties": false,
              "required": ["decision"],
              "properties": { "decision": { "type": "string", "enum": ["approved", "rejected"] } }
            }
            """);

        WorkflowTaskInputValidator.Validate(schema, Parse("""{"decision":"approved"}"""));

        var exception = Assert.Throws<WorkflowException>(() =>
            WorkflowTaskInputValidator.Validate(schema, Parse("""{"decision":"maybe"}""")));
        Assert.Equal(WorkflowErrorCodes.TaskInputInvalid, exception.Code);
        Assert.Equal(422, exception.HttpStatusCode);
        Assert.NotEmpty(exception.Diagnostics);
    }

    [Fact]
    public void WorkflowStep_ShouldRoundTripCompensationOperationId()
    {
        var step = new WorkflowStep
        {
            StepId = "charge",
            Type = WorkflowContractConstants.StepTypeOperation,
            OperationId = "charge_order",
            CompensationOperationId = "refund_order"
        };

        var json = JsonSerializer.Serialize(step);
        var roundTrip = JsonSerializer.Deserialize<WorkflowStep>(json)!;

        Assert.Contains("compensation_operation_id", json, StringComparison.Ordinal);
        Assert.Equal("refund_order", roundTrip.CompensationOperationId);
    }
}
