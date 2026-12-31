using System.Text.Json;
using LowCodePlatform.Authorization.Application.Services;
using LowCodePlatform.Authorization.Contracts;
using LowCodePlatform.Operation.Application.Services;
using Xunit;

namespace LowCodePlatform.Operation.UnitTests.Services;

public sealed class OperationReplayOutputProjectorTests
{
    private static readonly Guid RecordId = Guid.Parse("11111111-1111-4111-8111-111111111111");

    private static OperationReplayOutputProjector CreateProjector()
    {
        var masker = new DefaultFieldMasker();
        return new OperationReplayOutputProjector(masker, new DefaultFieldAccessEvaluator(masker));
    }

    [Fact]
    public void ProjectOutput_CurrentReadPolicies_OmitsAndMasksSensitiveFields()
    {
        var projector = CreateProjector();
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
    public void ProjectOutput_UsagesWhitelistWithoutRead_OmitsField_ReadAllowsField()
    {
        var projector = CreateProjector();
        var policies = new Dictionary<string, FieldPolicyRule>(StringComparer.Ordinal)
        {
            ["compute_only"] = new(FieldPermissionLevel.Read, Usages: ["compute"]),
            ["filter_only"] = new(FieldPermissionLevel.Edit, Usages: ["filter"]),
            ["read_only"] = new(FieldPermissionLevel.Read, Usages: ["read"]),
            ["read_and_compute"] = new(FieldPermissionLevel.Read, Usages: ["read", "compute"])
        };

        var projected = projector.ProjectOutput(
            Parse(
                $$"""
                {
                  "record_id": "{{RecordId:D}}",
                  "version": 1,
                  "data": {
                    "compute_only": "a",
                    "filter_only": "b",
                    "read_only": "c",
                    "read_and_compute": "d"
                  }
                }
                """),
            RecordId,
            policies);

        var data = projected.GetProperty("data");
        Assert.False(data.TryGetProperty("compute_only", out _));
        Assert.False(data.TryGetProperty("filter_only", out _));
        Assert.Equal("c", data.GetProperty("read_only").GetString());
        Assert.Equal("d", data.GetProperty("read_and_compute").GetString());
    }

    [Fact]
    public void ProjectOutput_MaskedField_RequiresReadUsage()
    {
        var projector = CreateProjector();
        var policies = new Dictionary<string, FieldPolicyRule>(StringComparer.Ordinal)
        {
            ["masked_read_denied"] = new(FieldPermissionLevel.Masked, DefaultFieldMasker.StrategyPhone, ["compute"]),
            ["masked_read_allowed"] = new(FieldPermissionLevel.Masked, DefaultFieldMasker.StrategyPhone, ["read"])
        };

        var projected = projector.ProjectOutput(
            Parse(
                $$"""
                {
                  "record_id": "{{RecordId:D}}",
                  "version": 1,
                  "data": {
                    "masked_read_denied": "13800138000",
                    "masked_read_allowed": "13800138000"
                  }
                }
                """),
            RecordId,
            policies);

        var data = projected.GetProperty("data");
        Assert.False(data.TryGetProperty("masked_read_denied", out _));
        Assert.Equal("138****8000", data.GetProperty("masked_read_allowed").GetString());
    }

    [Fact]
    public void ProjectOutput_HiddenAndWriteOnly_RemainOmittedEvenWithReadUsage()
    {
        var projector = CreateProjector();
        var policies = new Dictionary<string, FieldPolicyRule>(StringComparer.Ordinal)
        {
            ["hidden"] = new(FieldPermissionLevel.Hidden, Usages: ["read"]),
            ["write_only"] = new(FieldPermissionLevel.WriteOnly, Usages: ["read"])
        };

        var projected = projector.ProjectOutput(
            Parse(
                $$"""
                {
                  "record_id": "{{RecordId:D}}",
                  "version": 1,
                  "data": { "hidden": "x", "write_only": "y", "visible": "z" }
                }
                """),
            RecordId,
            policies);

        var data = projected.GetProperty("data");
        Assert.False(data.TryGetProperty("hidden", out _));
        Assert.False(data.TryGetProperty("write_only", out _));
        Assert.Equal("z", data.GetProperty("visible").GetString());
    }

    [Fact]
    public void ProjectOutput_UndefinedPermissionLevel_FailsClosed()
    {
        var projector = CreateProjector();
        var policies = new Dictionary<string, FieldPolicyRule>(StringComparer.Ordinal)
        {
            ["broken"] = new((FieldPermissionLevel)99)
        };

        Assert.Throws<OperationReplayOutputProjectionException>(
            () => projector.ProjectOutput(
                Parse(
                    $$"""
                    {
                      "record_id": "{{RecordId:D}}",
                      "version": 1,
                      "data": { "broken": "x" }
                    }
                    """),
                RecordId,
                policies));
    }

    [Fact]
    public void ProjectOutput_NullFieldPolicies_FailsClosed()
    {
        var projector = CreateProjector();
        var output = Parse(
            $$"""
            {
              "record_id": "{{RecordId:D}}",
              "version": 1,
              "data": { "order_no": "SO-1" }
            }
            """);

        Assert.Throws<ArgumentNullException>(() => projector.ProjectOutput(output, RecordId, null!));
    }

    [Fact]
    public void ProjectOutput_SamePersistedOutput_DifferentCallerPolicies_ProjectsIndependently()
    {
        var projector = CreateProjector();
        var persisted = Parse(
            $$"""
            {
              "record_id": "{{RecordId:D}}",
              "version": 3,
              "data": { "order_no": "SO-1", "name": "n" }
            }
            """);

        var callerWithRead = new Dictionary<string, FieldPolicyRule>(StringComparer.Ordinal)
        {
            ["order_no"] = new(FieldPermissionLevel.Read, Usages: ["read"])
        };
        var callerWithoutRead = new Dictionary<string, FieldPolicyRule>(StringComparer.Ordinal)
        {
            ["order_no"] = new(FieldPermissionLevel.Read, Usages: ["compute"])
        };

        var first = projector.ProjectOutput(persisted, RecordId, callerWithRead);
        var second = projector.ProjectOutput(persisted, RecordId, callerWithoutRead);

        Assert.Equal("SO-1", first.GetProperty("data").GetProperty("order_no").GetString());
        Assert.False(second.GetProperty("data").TryGetProperty("order_no", out _));
        Assert.Equal("n", second.GetProperty("data").GetProperty("name").GetString());
    }

    [Fact]
    public void ProjectEventPayload_UsagesWhitelistWithoutRead_OmitsField()
    {
        var projector = CreateProjector();
        var payload = Parse(
            $$"""
            {
              "record_id": "{{RecordId:D}}",
              "version": 2,
              "data": { "compute_only": "a", "readable": "b" },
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
                ["compute_only"] = new(FieldPermissionLevel.Read, Usages: ["compute"]),
                ["readable"] = new(FieldPermissionLevel.Read, Usages: ["read"])
            });

        var data = projected.GetProperty("data");
        Assert.False(data.TryGetProperty("compute_only", out _));
        Assert.Equal("b", data.GetProperty("readable").GetString());
    }

    [Fact]
    public void ProjectOutput_Children_ApplyChildEntityReadPolicies()
    {
        var projector = CreateProjector();
        var childId = Guid.Parse("33333333-3333-4333-8333-333333333333");
        var output = Parse(
            $$"""
            {
              "record_id": "{{RecordId:D}}",
              "version": 1,
              "data": { "status": "draft" },
              "children": {
                "order_items": [
                  {
                    "record_id": "{{childId:D}}",
                    "version": 1,
                    "data": { "price": 10, "internal_note": "secret" }
                  }
                ]
              }
            }
            """);

        var childPolicies = new Dictionary<string, IReadOnlyDictionary<string, FieldPolicyRule>>(StringComparer.Ordinal)
        {
            ["order_items"] = new Dictionary<string, FieldPolicyRule>(StringComparer.Ordinal)
            {
                ["internal_note"] = new(FieldPermissionLevel.Read, Usages: ["compute"]),
                ["price"] = new(FieldPermissionLevel.Read, Usages: ["read"])
            }
        };

        var projected = projector.ProjectOutput(
            output,
            RecordId,
            new Dictionary<string, FieldPolicyRule>(StringComparer.Ordinal),
            childPolicies);

        var childData = projected.GetProperty("children").GetProperty("order_items")[0].GetProperty("data");
        Assert.False(childData.TryGetProperty("internal_note", out _));
        Assert.Equal(10, childData.GetProperty("price").GetInt32());
    }

    [Fact]
    public void ProjectOutput_RelatedEntityEnvelope_FailsClosed()
    {
        var projector = CreateProjector();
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
        var projector = CreateProjector();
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
        var projector = CreateProjector();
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
