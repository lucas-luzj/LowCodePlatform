using System.Text.Json;
using LowCodePlatform.Authorization.Application.Services;
using LowCodePlatform.Authorization.Contracts;
using LowCodePlatform.Operation.Application.Services;
using Xunit;

namespace LowCodePlatform.Operation.UnitTests.Services;

public sealed class OperationReplayOutputProjectorTests
{
    private static readonly Guid RecordId = Guid.Parse("11111111-1111-4111-8111-111111111111");

    [Fact]
    public void ProjectOutput_CurrentReadPolicies_OmitsAndMasksSensitiveFields()
    {
        var projector = new OperationReplayOutputProjector(new DefaultFieldMasker());
        var policies = new Dictionary<string, FieldPolicyRule>(StringComparer.Ordinal)
        {
            ["hidden"] = new(FieldPermissionLevel.Hidden),
            ["write_only"] = new(FieldPermissionLevel.WriteOnly),
            ["masked"] = new(FieldPermissionLevel.Masked, DefaultFieldMasker.StrategyPhone),
            ["readable"] = new(FieldPermissionLevel.Read),
            ["editable"] = new(FieldPermissionLevel.Edit)
        };

        var projected = projector.ProjectOutput(
            Parse(
                $$"""
                {
                  "record_id": "{{RecordId:D}}",
                  "version": 2,
                  "data": {
                    "hidden": "secret",
                    "write_only": "secret",
                    "masked": "13800138000",
                    "readable": "read",
                    "editable": "edit",
                    "unruled": 42
                  }
                }
                """),
            RecordId,
            policies);

        var data = projected.GetProperty("data");
        Assert.False(data.TryGetProperty("hidden", out _));
        Assert.False(data.TryGetProperty("write_only", out _));
        Assert.Equal("138****8000", data.GetProperty("masked").GetString());
        Assert.Equal("read", data.GetProperty("readable").GetString());
        Assert.Equal("edit", data.GetProperty("editable").GetString());
        Assert.Equal(42, data.GetProperty("unruled").GetInt32());
    }

    [Fact]
    public void ProjectOutput_RelatedEntityEnvelope_FailsClosed()
    {
        var projector = new OperationReplayOutputProjector(new DefaultFieldMasker());
        var output = Parse(
            $$"""
            {
              "record_id": "{{RecordId:D}}",
              "version": 2,
              "data": {
                "customer": {
                  "record_id": "22222222-2222-4222-8222-222222222222",
                  "data": { "name": "Sensitive" }
                }
              }
            }
            """);

        Assert.Throws<OperationReplayOutputProjectionException>(
            () => projector.ProjectOutput(
                output,
                RecordId,
                new Dictionary<string, FieldPolicyRule>(StringComparer.Ordinal)));
    }

    [Fact]
    public void ProjectOutput_RecordIdentityMismatch_FailsClosed()
    {
        var projector = new OperationReplayOutputProjector(new DefaultFieldMasker());
        var output = Parse(
            """
            {
              "record_id": "22222222-2222-4222-8222-222222222222",
              "version": 2,
              "data": {}
            }
            """);

        Assert.Throws<OperationReplayOutputProjectionException>(
            () => projector.ProjectOutput(
                output,
                RecordId,
                new Dictionary<string, FieldPolicyRule>(StringComparer.Ordinal)));
    }

    [Fact]
    public void ProjectEventPayload_UsesTargetFieldPolicy()
    {
        var projector = new OperationReplayOutputProjector(new DefaultFieldMasker());
        var payload = Parse(
            $$"""
            {
              "record_id": "{{RecordId:D}}",
              "version": 2,
              "data": { "secret": "abcdef" },
              "operation_id": "submit",
              "operation_version": 1
            }
            """);

        var projected = projector.ProjectEventPayload(
            payload,
            RecordId,
            "submit",
            1,
            new Dictionary<string, FieldPolicyRule>(StringComparer.Ordinal)
            {
                ["secret"] = new(FieldPermissionLevel.Masked, DefaultFieldMasker.StrategyFull)
            });

        Assert.Equal("******", projected.GetProperty("data").GetProperty("secret").GetString());
    }

    private static JsonElement Parse(string json)
    {
        using var document = JsonDocument.Parse(json);
        return document.RootElement.Clone();
    }
}
