using System.Text.Json;
using System.Text.Json.Nodes;
using LowCodePlatform.Workflow.Contracts;
using LowCodePlatform.Workflow.Domain;
using LowCodePlatform.Workflow.UnitTests.TestSupport;
using Xunit;

namespace LowCodePlatform.Workflow.UnitTests.Domain;

public sealed class WorkflowDefinitionValidatorTests
{
    private static JsonObject LoadSampleObject() =>
        JsonNode.Parse(SchemaTestHelper.ReadRepoText("definitions/schemas/workflow/samples/valid-order-approval.json"))!.AsObject();

    private static WorkflowDefinitionDocument Parse(JsonObject node) =>
        JsonSerializer.Deserialize<WorkflowDefinitionDocument>(node.ToJsonString())!;

    private static JsonObject FindStep(JsonObject workflow, string stepId) =>
        workflow["steps"]!.AsArray()
            .Select(step => step!.AsObject())
            .Single(step => step["step_id"]!.GetValue<string>() == stepId);

    [Fact]
    public void Validate_ShouldAcceptValidSample()
    {
        var result = WorkflowDefinitionValidator.Validate(Parse(LoadSampleObject()));

        Assert.True(result.IsValid, string.Join("; ", result.Diagnostics.Select(d => d.Message)));
        Assert.Empty(result.Diagnostics);
        WorkflowDefinitionValidator.EnsureValid(Parse(LoadSampleObject()));
    }

    [Fact]
    public void Validate_ShouldRejectMissingEndStep()
    {
        var workflow = LoadSampleObject();
        var steps = workflow["steps"]!.AsArray();
        var endStep = FindStep(workflow, "done");
        steps.Remove(endStep);
        foreach (var step in steps.Select(s => s!.AsObject()))
        {
            var transitions = step["transitions"]!.AsArray();
            for (var index = transitions.Count - 1; index >= 0; index--)
            {
                if (transitions[index]!["to"]!.GetValue<string>() == "done")
                {
                    transitions.RemoveAt(index);
                }
            }
        }

        var result = WorkflowDefinitionValidator.Validate(Parse(workflow));

        Assert.False(result.IsValid);
        Assert.Contains(result.Diagnostics, d => d.Code == WorkflowErrorCodes.EndStepMissing);
    }

    [Fact]
    public void Validate_ShouldRejectDuplicateStepId()
    {
        var workflow = LoadSampleObject();
        FindStep(workflow, "done")["step_id"] = "approve_order";

        var result = WorkflowDefinitionValidator.Validate(Parse(workflow));

        Assert.False(result.IsValid);
        Assert.Contains(result.Diagnostics, d => d.Code == WorkflowErrorCodes.StepIdDuplicate);
    }

    [Fact]
    public void Validate_ShouldRejectTransitionToMissingStep()
    {
        var workflow = LoadSampleObject();
        FindStep(workflow, "approve_order")["transitions"]![0]!["to"] = "missing_step";

        var result = WorkflowDefinitionValidator.Validate(Parse(workflow));

        Assert.False(result.IsValid);
        Assert.Contains(result.Diagnostics, d => d.Code == WorkflowErrorCodes.TransitionTargetNotFound);
    }

    [Fact]
    public void Validate_ShouldRejectSelfTransition()
    {
        var workflow = LoadSampleObject();
        FindStep(workflow, "approve_order")["transitions"]!.AsArray().Add(new JsonObject { ["to"] = "approve_order" });

        var result = WorkflowDefinitionValidator.Validate(Parse(workflow));

        Assert.False(result.IsValid);
        Assert.Contains(result.Diagnostics, d => d.Code == WorkflowErrorCodes.TransitionInvalid);
    }

    [Fact]
    public void Validate_ShouldRejectMissingTaskConfigOnHumanTask()
    {
        var workflow = LoadSampleObject();
        FindStep(workflow, "manager_approval").Remove("task");

        var result = WorkflowDefinitionValidator.Validate(Parse(workflow));

        Assert.False(result.IsValid);
        Assert.Contains(result.Diagnostics, d => d.Code == WorkflowErrorCodes.StepConfigInvalid);
    }

    [Fact]
    public void Validate_ShouldRejectTimerWithoutDurationAndEventWaitWithoutEventName()
    {
        var timerWorkflow = LoadSampleObject();
        FindStep(timerWorkflow, "settlement_timer")["wait"] = new JsonObject();
        var timerResult = WorkflowDefinitionValidator.Validate(Parse(timerWorkflow));
        Assert.False(timerResult.IsValid);
        Assert.Contains(timerResult.Diagnostics, d => d.Code == WorkflowErrorCodes.StepConfigInvalid && d.Path == "$.steps[4].wait.duration_seconds");

        var eventWorkflow = LoadSampleObject();
        FindStep(eventWorkflow, "payment_event")["wait"] = new JsonObject { ["timeout_seconds"] = 60 };
        var eventResult = WorkflowDefinitionValidator.Validate(Parse(eventWorkflow));
        Assert.False(eventResult.IsValid);
        Assert.Contains(eventResult.Diagnostics, d => d.Code == WorkflowErrorCodes.StepConfigInvalid && d.Path == "$.steps[5].wait.event_name");
    }

    [Fact]
    public void Validate_ShouldRejectOperationStepWithoutOperationId()
    {
        var workflow = LoadSampleObject();
        FindStep(workflow, "submit_order").Remove("operation_id");

        var result = WorkflowDefinitionValidator.Validate(Parse(workflow));

        Assert.False(result.IsValid);
        Assert.Contains(result.Diagnostics, d => d.Code == WorkflowErrorCodes.StepConfigInvalid && d.Path == "$.steps[0].operation_id");
    }

    [Fact]
    public void Validate_ShouldRejectEndStepWithTransitions()
    {
        var workflow = LoadSampleObject();
        FindStep(workflow, "done")["transitions"]!.AsArray().Add(new JsonObject { ["to"] = "submit_order" });

        var result = WorkflowDefinitionValidator.Validate(Parse(workflow));

        Assert.False(result.IsValid);
        Assert.Contains(result.Diagnostics, d => d.Code == WorkflowErrorCodes.StepConfigInvalid);
    }

    [Fact]
    public void Validate_ShouldRejectTaskInputPropertyWithoutBinding()
    {
        var workflow = LoadSampleObject();
        FindStep(workflow, "manager_approval")["task"]!["input_property_bindings"] =
            new JsonArray(new JsonObject { ["property_name"] = "decision", ["kind"] = "workflow_only" });

        var result = WorkflowDefinitionValidator.Validate(Parse(workflow));

        Assert.False(result.IsValid);
        Assert.Contains(result.Diagnostics, d => d.Message.Contains("has no explicit binding", StringComparison.Ordinal));
    }

    [Fact]
    public void Validate_ShouldRejectEntityFieldBindingWithoutPinnedWriteMetadata()
    {
        var workflow = LoadSampleObject();
        FindStep(workflow, "manager_approval")["task"]!["input_property_bindings"] = new JsonArray(
            new JsonObject
            {
                ["property_name"] = "decision",
                ["kind"] = "entity_field",
                ["entity_id"] = "customer",
                ["field_id"] = "credit_status",
                ["entity_definition_version"] = 1
            },
            new JsonObject { ["property_name"] = "comment", ["kind"] = "workflow_only" });

        var result = WorkflowDefinitionValidator.Validate(Parse(workflow));

        Assert.False(result.IsValid);
        Assert.Contains(result.Diagnostics, d => d.Message.Contains("usage='write'", StringComparison.Ordinal));
    }

    [Fact]
    public void Validate_ShouldRejectDuplicateTaskInputBindings()
    {
        var workflow = LoadSampleObject();
        FindStep(workflow, "manager_approval")["task"]!["input_property_bindings"] = new JsonArray(
            new JsonObject { ["property_name"] = "decision", ["kind"] = "workflow_only" },
            new JsonObject { ["property_name"] = "decision", ["kind"] = "workflow_only" },
            new JsonObject { ["property_name"] = "comment", ["kind"] = "workflow_only" });

        var result = WorkflowDefinitionValidator.Validate(Parse(workflow));

        Assert.False(result.IsValid);
        Assert.Contains(result.Diagnostics, d => d.Message.Contains("Duplicate input property binding", StringComparison.Ordinal));
    }

    [Fact]
    public void Validate_ShouldRejectIllegalWhenExpression()
    {
        var workflow = LoadSampleObject();
        FindStep(workflow, "manager_approval")["transitions"]![0]!["when"] = new JsonObject
        {
            ["kind"] = "call",
            ["function"] = "eval",
            ["args"] = new JsonArray(new JsonObject { ["kind"] = "literal", ["value"] = "x" })
        };

        var result = WorkflowDefinitionValidator.Validate(Parse(workflow));

        Assert.False(result.IsValid);
        Assert.Contains(result.Diagnostics, d => d.Code == WorkflowErrorCodes.ExpressionInvalid);
    }

    [Fact]
    public void Validate_ShouldRejectUnreachableStep()
    {
        var workflow = LoadSampleObject();
        workflow["steps"]!.AsArray().Add(new JsonObject
        {
            ["step_id"] = "orphan_a",
            ["type"] = "operation",
            ["operation_id"] = "archive_customer",
            ["transitions"] = new JsonArray(new JsonObject { ["to"] = "orphan_b" })
        });
        workflow["steps"]!.AsArray().Add(new JsonObject
        {
            ["step_id"] = "orphan_b",
            ["type"] = "operation",
            ["operation_id"] = "archive_customer",
            ["transitions"] = new JsonArray(new JsonObject { ["to"] = "orphan_a" })
        });

        var result = WorkflowDefinitionValidator.Validate(Parse(workflow));

        Assert.False(result.IsValid);
        Assert.Contains(result.Diagnostics, d => d.Message.Contains("unreachable", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void EnsureValid_ShouldThrowWorkflowExceptionWithDiagnostics()
    {
        var workflow = LoadSampleObject();
        FindStep(workflow, "submit_order").Remove("operation_id");

        var exception = Assert.Throws<WorkflowException>(() => WorkflowDefinitionValidator.EnsureValid(Parse(workflow)));
        Assert.Equal(WorkflowErrorCodes.DefinitionInvalid, exception.Code);
        Assert.NotEmpty(exception.Diagnostics);
    }
}
