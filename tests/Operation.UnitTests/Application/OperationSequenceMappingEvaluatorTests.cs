using System.Text.Json;
using LowCodePlatform.Operation.Application.Services;
using LowCodePlatform.Operation.Contracts;
using Xunit;

namespace LowCodePlatform.Operation.UnitTests.Application;

public sealed class OperationSequenceMappingEvaluatorTests
{
    [Fact]
    public void BuildInput_MapsParentAndCompletedStepValuesWithoutChangingJsonTypes()
    {
        using var parent = JsonDocument.Parse("""{"customer":{"id":"c-1"},"count":3}""");
        using var previous = JsonDocument.Parse("""{"order":{"id":"o-9"}}""");
        var mappings = new[]
        {
            new OperationSequenceInputMapping
            {
                TargetPointer = "/customer_id",
                Source = new OperationSequenceValueSource { Kind = "input_ref", Pointer = "/customer/id" }
            },
            new OperationSequenceInputMapping
            {
                TargetPointer = "/order_id",
                Source = new OperationSequenceValueSource
                {
                    Kind = "step_output_ref", StepId = "create_order", Pointer = "/order/id"
                }
            },
            new OperationSequenceInputMapping
            {
                TargetPointer = "/quantity",
                Source = new OperationSequenceValueSource { Kind = "input_ref", Pointer = "/count" }
            }
        };

        var result = OperationSequenceMappingEvaluator.BuildInput(
            parent.RootElement,
            new Dictionary<string, JsonElement> { ["create_order"] = previous.RootElement },
            mappings);

        Assert.Equal("c-1", result.GetProperty("customer_id").GetString());
        Assert.Equal("o-9", result.GetProperty("order_id").GetString());
        Assert.Equal(3, result.GetProperty("quantity").GetInt32());
    }

    [Fact]
    public void BuildInput_RejectsReferenceToIncompleteStep()
    {
        using var parent = JsonDocument.Parse("{}");
        var mapping = new OperationSequenceInputMapping
        {
            TargetPointer = "/id",
            Source = new OperationSequenceValueSource
            {
                Kind = "step_output_ref", StepId = "not_done", Pointer = "/id"
            }
        };

        Assert.Throws<OperationSequenceMappingException>(() =>
            OperationSequenceMappingEvaluator.BuildInput(parent.RootElement,
                new Dictionary<string, JsonElement>(), [mapping]));
    }

    [Fact]
    public void BuildInput_RejectsDuplicateTargetsAndInvalidPointerEscapes()
    {
        using var parent = JsonDocument.Parse("""{"a":1}""");
        var duplicate = new[]
        {
            new OperationSequenceInputMapping
            {
                TargetPointer = "/x",
                Source = new OperationSequenceValueSource { Kind = "input_ref", Pointer = "/a" }
            },
            new OperationSequenceInputMapping
            {
                TargetPointer = "/x",
                Source = new OperationSequenceValueSource { Kind = "literal", Value = JsonDocument.Parse("2").RootElement }
            }
        };

        Assert.Throws<OperationSequenceMappingException>(() =>
            OperationSequenceMappingEvaluator.BuildInput(parent.RootElement,
                new Dictionary<string, JsonElement>(), duplicate));

        var overlapping = new[]
        {
            new OperationSequenceInputMapping
            {
                TargetPointer = "/profile",
                Source = new OperationSequenceValueSource
                {
                    Kind = "literal",
                    Value = JsonDocument.Parse("""{"id":"parent"}""").RootElement.Clone()
                }
            },
            new OperationSequenceInputMapping
            {
                TargetPointer = "/profile/id",
                Source = new OperationSequenceValueSource
                {
                    Kind = "literal",
                    Value = JsonDocument.Parse(""""child"""").RootElement.Clone()
                }
            }
        };
        Assert.Throws<OperationSequenceMappingException>(() =>
            OperationSequenceMappingEvaluator.BuildInput(parent.RootElement,
                new Dictionary<string, JsonElement>(), overlapping));

        var invalid = new OperationSequenceInputMapping
        {
            TargetPointer = "/x",
            Source = new OperationSequenceValueSource { Kind = "input_ref", Pointer = "/a~2b" }
        };
        Assert.Throws<OperationSequenceMappingException>(() =>
            OperationSequenceMappingEvaluator.BuildInput(parent.RootElement,
                new Dictionary<string, JsonElement>(), [invalid]));
    }

    [Fact]
    public void ProjectOutput_ExposesOnlyDeclaredProjectionKeys()
    {
        using var child = JsonDocument.Parse("""{"id":"r-1","secret":"do-not-return","meta":{"version":4}}""");
        var projected = OperationSequenceMappingEvaluator.ProjectOutput(child.RootElement,
        [
            new OperationSequenceOutputProjection { OutputKey = "record_id", SourcePointer = "/id" },
            new OperationSequenceOutputProjection { OutputKey = "version", SourcePointer = "/meta/version" }
        ]);

        Assert.Equal(2, projected.EnumerateObject().Count());
        Assert.Equal("r-1", projected.GetProperty("record_id").GetString());
        Assert.Equal(4, projected.GetProperty("version").GetInt32());
        Assert.False(projected.TryGetProperty("secret", out _));
    }

    [Fact]
    public void ProjectOutput_RejectsMissingSourceAndOversizedProjection()
    {
        using var child = JsonDocument.Parse("""{"id":"r-1"}""");
        Assert.Throws<OperationSequenceMappingException>(() =>
            OperationSequenceMappingEvaluator.ProjectOutput(child.RootElement,
                [new OperationSequenceOutputProjection { OutputKey = "missing", SourcePointer = "/absent" }]));

        var largeJson = "{\"payload\":\"" + new string('x', 65 * 1024) + "\"}";
        using var large = JsonDocument.Parse(largeJson);
        Assert.Throws<OperationSequenceMappingException>(() =>
            OperationSequenceMappingEvaluator.ProjectOutput(large.RootElement,
                [new OperationSequenceOutputProjection
                {
                    OutputKey = "payload",
                    SourcePointer = "/payload"
                }]));
    }
}
