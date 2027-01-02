using System.Text.Json;
using LowCodePlatform.Operation.Application.Services;
using LowCodePlatform.Operation.Contracts;
using Xunit;

namespace LowCodePlatform.Operation.UnitTests.Services;

public sealed class OperationSequenceMappingEvaluatorTests
{
    [Fact]
    public void BuildInput_MapsParentAndCompletedStepValues_WithoutChangingJsonTypes()
    {
        using var parent = JsonDocument.Parse("""{"customer":{"id":17},"enabled":true}""");
        using var previous = JsonDocument.Parse("""{"record_id":"r-9","amount":12.5}""");
        var mappings = new[]
        {
            new OperationSequenceInputMapping
            {
                TargetPointer = "/customer_id",
                Source = new OperationSequenceValueSource { Kind = "input_ref", Pointer = "/customer/id" }
            },
            new OperationSequenceInputMapping
            {
                TargetPointer = "/previous_record",
                Source = new OperationSequenceValueSource { Kind = "step_output_ref", StepId = "create", Pointer = "/record_id" }
            },
            new OperationSequenceInputMapping
            {
                TargetPointer = "/enabled",
                Source = new OperationSequenceValueSource { Kind = "input_ref", Pointer = "/enabled" }
            }
        };

        var result = OperationSequenceMappingEvaluator.BuildInput(
            parent.RootElement,
            new Dictionary<string, JsonElement> { ["create"] = previous.RootElement },
            mappings);

        Assert.Equal(17, result.GetProperty("customer_id").GetInt32());
        Assert.Equal("r-9", result.GetProperty("previous_record").GetString());
        Assert.True(result.GetProperty("enabled").GetBoolean());
    }

    [Fact]
    public void BuildInput_RejectsReferenceToStepThatHasNotCompleted()
    {
        using var parent = JsonDocument.Parse("{}");
        var mapping = new OperationSequenceInputMapping
        {
            TargetPointer = "/id",
            Source = new OperationSequenceValueSource { Kind = "step_output_ref", StepId = "later", Pointer = "/id" }
        };

        Assert.Throws<OperationSequenceMappingException>(() =>
            OperationSequenceMappingEvaluator.BuildInput(
                parent.RootElement,
                new Dictionary<string, JsonElement>(),
                new[] { mapping }));
    }

    [Fact]
    public void BuildInput_RejectsDuplicateTargetPointers()
    {
        using var parent = JsonDocument.Parse("""{"id":1}""");
        var mapping = new OperationSequenceInputMapping
        {
            TargetPointer = "/id",
            Source = new OperationSequenceValueSource { Kind = "input_ref", Pointer = "/id" }
        };

        Assert.Throws<OperationSequenceMappingException>(() =>
            OperationSequenceMappingEvaluator.BuildInput(
                parent.RootElement,
                new Dictionary<string, JsonElement>(),
                new[] { mapping, mapping }));
    }

    [Fact]
    public void BuildInput_RejectsOverlappingTargetPointers()
    {
        using var parent = JsonDocument.Parse("""{"id":"x","name":"n"}""");
        var mappings = new[]
        {
            new OperationSequenceInputMapping
            {
                TargetPointer = "/customer",
                Source = new OperationSequenceValueSource { Kind = "input_ref", Pointer = "/id" }
            },
            new OperationSequenceInputMapping
            {
                TargetPointer = "/customer/id",
                Source = new OperationSequenceValueSource { Kind = "input_ref", Pointer = "/name" }
            }
        };

        Assert.Throws<OperationSequenceMappingException>(() =>
            OperationSequenceMappingEvaluator.BuildInput(
                parent.RootElement,
                new Dictionary<string, JsonElement>(),
                mappings));
    }

    [Fact]
    public void ProjectOutput_OnlyExposesDeclaredProjectionKeys()
    {
        using var child = JsonDocument.Parse("""{"id":"c-1","secret":"private","nested":{"status":"ok"}}""");
        var projected = OperationSequenceMappingEvaluator.ProjectOutput(
            child.RootElement,
            new[]
            {
                new OperationSequenceOutputProjection { OutputKey = "child_id", SourcePointer = "/id" },
                new OperationSequenceOutputProjection { OutputKey = "status", SourcePointer = "/nested/status" }
            });

        Assert.Equal("c-1", projected.GetProperty("child_id").GetString());
        Assert.Equal("ok", projected.GetProperty("status").GetString());
        Assert.False(projected.TryGetProperty("secret", out _));
    }

    [Fact]
    public void ProjectOutput_RejectsInvalidPointerEscape()
    {
        using var child = JsonDocument.Parse("""{"a":1}""");

        Assert.Throws<OperationSequenceMappingException>(() =>
            OperationSequenceMappingEvaluator.ProjectOutput(
                child.RootElement,
                new[] { new OperationSequenceOutputProjection { OutputKey = "value", SourcePointer = "/a~2b" } }));
    }
}
