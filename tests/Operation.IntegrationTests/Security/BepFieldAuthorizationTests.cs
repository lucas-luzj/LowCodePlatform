using System.Text.Json;
using LowCodePlatform.Authorization.Contracts;
using LowCodePlatform.Operation.Application.Abstractions;
using LowCodePlatform.Operation.Contracts;
using LowCodePlatform.Operation.IntegrationTests.Support;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace LowCodePlatform.Operation.IntegrationTests.Security;

/// <summary>
/// P0 field authorization regression tests for BEP: read nodes must be authorized and clipped by
/// the principal's A3 field policies; compute/decision/input_mapping expressions must only use
/// compute-permitted fields and fail closed without leaking values.
/// </summary>
public sealed class BepFieldAuthorizationTests : OperationApiTestBase
{
    private const string SecretOrderNo = "SO-BEP-SECRET-001";

    private static JsonElement ParseJson(string json)
    {
        using var document = JsonDocument.Parse(json);
        return document.RootElement.Clone();
    }

    private static BepDefinitionDocument ParseBep(string json) =>
        JsonSerializer.Deserialize<BepDefinitionDocument>(json)
        ?? throw new InvalidOperationException("BEP JSON could not be deserialized.");

    private PrincipalContext OperatorPrincipal() => new(
        OperatorId,
        "sales.operator",
        "Sales Operator",
        DepartmentId,
        [SalesOperatorRole],
        [],
        IsActive: true,
        DepartmentMemberships: [new DepartmentMembership(DepartmentId, IsPrimary: true)]);

    private PrincipalContext OutsiderPrincipal() => new(
        DeniedPrincipalId,
        "sales.viewer",
        "Sales Viewer",
        DepartmentId,
        [ViewerRole],
        [],
        IsActive: true,
        DepartmentMemberships: [new DepartmentMembership(DepartmentId, IsPrimary: true)]);

    private async Task<T> WithBepServicesAsync<T>(Func<IServiceProvider, Task<T>> action)
    {
        await using var factory = new OperationApiFactory(
            Database.ConnectionString,
            DefaultApiKey,
            DefaultOperatorId);
        using var scope = factory.Services.CreateScope();
        return await action(scope.ServiceProvider);
    }

    private async Task RegisterAndPublishBepAsync(IServiceProvider services, string bepId, string definitionJson)
    {
        var repository = services.GetRequiredService<IBepDefinitionRepository>();
        var document = ParseBep(definitionJson);
        await repository.RegisterDraftAsync(SalesDemoApplication, document, DefaultOperatorId);
        await repository.PublishAsync(SalesDemoApplication, bepId, 1, DefaultOperatorId);
    }

    private async Task<BepInstanceResult> StartBepAsync(
        IServiceProvider services,
        string bepId,
        string? contextJson = null,
        PrincipalContext? principal = null)
    {
        var runtime = services.GetRequiredService<IBepRuntime>();
        var command = new BepStartCommand(
            SalesDemoApplication,
            bepId,
            null,
            null,
            contextJson is null ? null : ParseJson(contextJson),
            principal ?? OperatorPrincipal(),
            Guid.NewGuid().ToString("N"));
        return await runtime.StartAsync(command);
    }

    private async Task SaveSalesOrderPolicyAsync(
        IReadOnlyDictionary<string, FieldPolicyRule> fieldPolicies,
        RecordScopeAst? recordScope = null)
    {
        var policy = new EntityAccessPolicy(
            Id: Guid.NewGuid(),
            ApplicationId: ApplicationId,
            EntityCode: "sales_order",
            RoleCode: SalesOperatorRole,
            Effect: AuthorizationContractConstants.EffectPermit,
            RecordScope: recordScope ?? RecordScopeAst.All(),
            FieldPolicies: fieldPolicies,
            AllowAggregate: false,
            Priority: 100,
            IsActive: true);
        await Database.Policies.SavePolicyAsync(policy);
    }

    [PostgresFact]
    public async Task Bep_Read_ClipsRestrictedFields_MasksMasked_AndAllowsPermittedCompute()
    {
        await SaveSalesOrderPolicyAsync(new Dictionary<string, FieldPolicyRule>(StringComparer.Ordinal)
        {
            ["order_no"] = new(FieldPermissionLevel.Hidden),
            ["customer_id"] = new(FieldPermissionLevel.WriteOnly),
            ["total_amount"] = new(FieldPermissionLevel.Masked, "full"),
            ["business_status"] = new(FieldPermissionLevel.Edit),
            ["order_date"] = new(FieldPermissionLevel.Read)
        });
        const string definition = """
            {
              "bep_id": "bep_read_clip_allowed_compute",
              "version": 1,
              "name": "read clip",
              "nodes": [
                {
                  "node_id": "n_read",
                  "type": "read",
                  "outputs": [ { "name": "order", "type": "object" } ],
                  "config": {
                    "entity_id": "sales_order",
                    "record_id": { "kind": "context_ref", "name": "target_record_id" }
                  }
                },
                {
                  "node_id": "n_compute",
                  "type": "compute",
                  "config": {
                    "assignments": [
                      {
                        "name": "is_draft",
                        "expression": {
                          "kind": "binary",
                          "op": "eq",
                          "left": { "kind": "field_ref", "field": "business_status" },
                          "right": { "kind": "literal", "value": "draft" }
                        }
                      }
                    ]
                  }
                },
                {
                  "node_id": "n_decision",
                  "type": "decision",
                  "config": { "condition": { "kind": "field_ref", "field": "is_draft" } }
                },
                { "node_id": "n_end", "type": "end" }
              ],
              "edges": [
                { "from": "n_read", "to": "n_compute" },
                { "from": "n_compute", "to": "n_decision" },
                { "from": "n_decision", "to": "n_end", "when": { "kind": "literal", "value": true } }
              ],
              "output_mapping": {
                "business_status": { "kind": "field_ref", "field": "business_status" },
                "is_draft": { "kind": "field_ref", "field": "is_draft" }
              }
            }
            """;
        var contextJson = $$"""{ "target_record_id": "{{OrderId:D}}" }""";

        await WithBepServicesAsync(async services =>
        {
            await RegisterAndPublishBepAsync(services, "bep_read_clip_allowed_compute", definition);
            var result = await StartBepAsync(services, "bep_read_clip_allowed_compute", contextJson);

            Assert.Equal("Succeeded", result.Status);
            Assert.Equal("draft", result.Output!.Value.GetProperty("business_status").GetString());
            Assert.True(result.Output!.Value.GetProperty("is_draft").GetBoolean());

            var readData = result.Nodes.Single(node => node.NodeId == "n_read").Output!.Value.GetProperty("data");
            Assert.False(readData.TryGetProperty("order_no", out _));
            Assert.False(readData.TryGetProperty("customer_id", out _));
            var maskedAmount = readData.GetProperty("total_amount").GetString()!;
            Assert.All(maskedAmount, character => Assert.Equal('*', character));
            Assert.Equal("draft", readData.GetProperty("business_status").GetString());
            Assert.Equal("2026-12-28", readData.GetProperty("order_date").GetString());

            var serialized = JsonSerializer.Serialize(result);
            Assert.DoesNotContain("SO-001", serialized, StringComparison.Ordinal);
            Assert.DoesNotContain(CustomerId.ToString("D"), serialized, StringComparison.Ordinal);
            return true;
        });
    }

    [PostgresFact]
    public async Task Bep_Resume_RefreshesReadAndInvalidatesDownstreamOutputsAfterPolicyTightens()
    {
        await SaveSalesOrderPolicyAsync(new Dictionary<string, FieldPolicyRule>(StringComparer.Ordinal)
        {
            ["business_status"] = new(FieldPermissionLevel.Edit)
        });
        const string definition = """
            {
              "bep_id": "bep_resume_policy_tightened",
              "version": 1,
              "name": "resume policy tightened",
              "nodes": [
                {
                  "node_id": "n_read",
                  "type": "read",
                  "outputs": [ { "name": "order", "type": "object" } ],
                  "config": {
                    "entity_id": "sales_order",
                    "record_id": { "kind": "context_ref", "name": "target_record_id" }
                  }
                },
                {
                  "node_id": "n_compute",
                  "type": "compute",
                  "config": {
                    "assignments": [
                      {
                        "name": "leaked_status",
                        "expression": { "kind": "field_ref", "field": "business_status" }
                      }
                    ]
                  }
                },
                { "node_id": "n_end", "type": "end" }
              ],
              "edges": [
                { "from": "n_read", "to": "n_compute" },
                { "from": "n_compute", "to": "n_end" }
              ],
              "output_mapping": {
                "business_status": { "kind": "field_ref", "field": "business_status" },
                "leaked_status": { "kind": "field_ref", "field": "leaked_status" }
              }
            }
            """;
        var contextJson = $"""{ "target_record_id": "{{OrderId:D}}" }""";

        await WithBepServicesAsync(async services =>
        {
            await RegisterAndPublishBepAsync(services, "bep_resume_policy_tightened", definition);
            var started = await StartBepAsync(services, "bep_resume_policy_tightened", contextJson);
            Assert.Equal("Succeeded", started.Status);
            Assert.Equal("draft", started.Output!.Value.GetProperty("business_status").GetString());

            await SaveSalesOrderPolicyAsync(new Dictionary<string, FieldPolicyRule>(StringComparer.Ordinal)
            {
                ["business_status"] = new(FieldPermissionLevel.Hidden)
            });
            await Database.ExecuteSqlAsync(
                $"UPDATE operation.bep_instance SET status = 'Running' WHERE id = '{started.InstanceId:D}'::uuid;");

            var runtime = services.GetRequiredService<IBepRuntime>();
            var resumed = await runtime.ResumeAsync(started.InstanceId, OperatorPrincipal());

            Assert.Equal("Failed", resumed.Status);
            Assert.Equal(OperationErrorCodes.FieldForbidden, resumed.Error!.Code);
            Assert.Null(resumed.Output);
            Assert.Null(resumed.Nodes.Single(node => node.NodeId == "n_compute").Output);
            Assert.Null(resumed.Nodes.Single(node => node.NodeId == "n_end").Output);
            var serialized = JsonSerializer.Serialize(resumed);
            Assert.DoesNotContain("draft", serialized, StringComparison.Ordinal);
            return true;
        });
    }

    [PostgresTheory]
    [InlineData(FieldPermissionLevel.Hidden)]
    [InlineData(FieldPermissionLevel.WriteOnly)]
    [InlineData(FieldPermissionLevel.Masked)]
    public async Task Bep_Compute_ReferencesRestrictedField_FailsClosedWithoutValueLeak(FieldPermissionLevel level)
    {
        var orderId = await CreateOrderAsync(SecretOrderNo, "draft");
        await SaveSalesOrderPolicyAsync(new Dictionary<string, FieldPolicyRule>(StringComparer.Ordinal)
        {
            ["order_no"] = new(level, level == FieldPermissionLevel.Masked ? "full" : null)
        });
        const string definition = """
            {
              "bep_id": "bep_compute_restricted_field",
              "version": 1,
              "name": "compute restricted",
              "nodes": [
                {
                  "node_id": "n_read",
                  "type": "read",
                  "outputs": [ { "name": "order", "type": "object" } ],
                  "config": {
                    "entity_id": "sales_order",
                    "record_id": { "kind": "context_ref", "name": "target_record_id" }
                  }
                },
                {
                  "node_id": "n_compute",
                  "type": "compute",
                  "config": {
                    "assignments": [
                      { "name": "leak", "expression": { "kind": "field_ref", "field": "order_no" } }
                    ]
                  }
                },
                { "node_id": "n_end", "type": "end" }
              ],
              "edges": [
                { "from": "n_read", "to": "n_compute" },
                { "from": "n_compute", "to": "n_end" }
              ]
            }
            """;
        var contextJson = $$"""{ "target_record_id": "{{orderId:D}}" }""";

        await WithBepServicesAsync(async services =>
        {
            await RegisterAndPublishBepAsync(services, "bep_compute_restricted_field", definition);
            var result = await StartBepAsync(services, "bep_compute_restricted_field", contextJson);

            Assert.Equal("Failed", result.Status);
            Assert.Equal(OperationErrorCodes.FieldForbidden, result.Error!.Code);
            Assert.Null(result.Output);
            var computeNode = result.Nodes.Single(node => node.NodeId == "n_compute");
            Assert.Equal(OperationErrorCodes.FieldForbidden, computeNode.ErrorCode);
            Assert.Contains("order_no", computeNode.ErrorMessage!, StringComparison.Ordinal);
            Assert.Null(computeNode.Output);

            var serialized = JsonSerializer.Serialize(result);
            Assert.DoesNotContain(SecretOrderNo, serialized, StringComparison.Ordinal);
            return true;
        });
    }

    [PostgresFact]
    public async Task Bep_Decision_ReferencesHiddenField_FailsClosedWithoutValueLeak()
    {
        var orderId = await CreateOrderAsync(SecretOrderNo, "draft");
        await SaveSalesOrderPolicyAsync(new Dictionary<string, FieldPolicyRule>(StringComparer.Ordinal)
        {
            ["order_no"] = new(FieldPermissionLevel.Hidden)
        });
        const string definition = """
            {
              "bep_id": "bep_decision_hidden_field",
              "version": 1,
              "name": "decision hidden",
              "nodes": [
                {
                  "node_id": "n_read",
                  "type": "read",
                  "outputs": [ { "name": "order", "type": "object" } ],
                  "config": {
                    "entity_id": "sales_order",
                    "record_id": { "kind": "context_ref", "name": "target_record_id" }
                  }
                },
                {
                  "node_id": "n_decision",
                  "type": "decision",
                  "config": {
                    "condition": {
                      "kind": "binary",
                      "op": "eq",
                      "left": { "kind": "field_ref", "field": "order_no" },
                      "right": { "kind": "literal", "value": "SO-BEP-SECRET-001" }
                    }
                  }
                },
                { "node_id": "n_end", "type": "end" }
              ],
              "edges": [
                { "from": "n_read", "to": "n_decision" },
                { "from": "n_decision", "to": "n_end", "when": { "kind": "literal", "value": true } }
              ]
            }
            """;
        var contextJson = $$"""{ "target_record_id": "{{orderId:D}}" }""";

        await WithBepServicesAsync(async services =>
        {
            await RegisterAndPublishBepAsync(services, "bep_decision_hidden_field", definition);
            var result = await StartBepAsync(services, "bep_decision_hidden_field", contextJson);

            Assert.Equal("Failed", result.Status);
            Assert.Equal(OperationErrorCodes.FieldForbidden, result.Error!.Code);
            Assert.Null(result.Output);
            var decisionNode = result.Nodes.Single(node => node.NodeId == "n_decision");
            Assert.Equal(OperationErrorCodes.FieldForbidden, decisionNode.ErrorCode);
            Assert.Contains("order_no", decisionNode.ErrorMessage!, StringComparison.Ordinal);

            var serialized = JsonSerializer.Serialize(result);
            Assert.DoesNotContain(SecretOrderNo, serialized, StringComparison.Ordinal);
            return true;
        });
    }

    [PostgresFact]
    public async Task Bep_OperationInputMapping_ReferencesHiddenField_FailsClosedAndOperationNotExecuted()
    {
        var orderId = await CreateOrderAsync(SecretOrderNo, "draft");
        await SaveSalesOrderPolicyAsync(new Dictionary<string, FieldPolicyRule>(StringComparer.Ordinal)
        {
            ["order_no"] = new(FieldPermissionLevel.Hidden)
        });
        const string definition = """
            {
              "bep_id": "bep_input_mapping_hidden_field",
              "version": 1,
              "name": "input mapping hidden",
              "nodes": [
                {
                  "node_id": "n_read",
                  "type": "read",
                  "outputs": [ { "name": "order", "type": "object" } ],
                  "config": {
                    "entity_id": "sales_order",
                    "record_id": { "kind": "context_ref", "name": "target_record_id" }
                  }
                },
                {
                  "node_id": "n_op",
                  "type": "operation",
                  "config": {
                    "operation_id": "submit_sales_order",
                    "operation_version": 1,
                    "input_mapping": { "confirm": { "kind": "field_ref", "field": "order_no" } }
                  }
                },
                { "node_id": "n_end", "type": "end" }
              ],
              "edges": [
                { "from": "n_read", "to": "n_op" },
                { "from": "n_op", "to": "n_end" }
              ]
            }
            """;
        var contextJson = $$"""{ "target_record_id": "{{orderId:D}}", "expected_version": 1 }""";

        await WithBepServicesAsync(async services =>
        {
            await RegisterAndPublishBepAsync(services, "bep_input_mapping_hidden_field", definition);
            var result = await StartBepAsync(services, "bep_input_mapping_hidden_field", contextJson);

            Assert.Equal("Failed", result.Status);
            Assert.Equal(OperationErrorCodes.FieldForbidden, result.Error!.Code);
            Assert.Null(result.Output);
            var operationNode = result.Nodes.Single(node => node.NodeId == "n_op");
            Assert.Equal(OperationErrorCodes.FieldForbidden, operationNode.ErrorCode);
            Assert.Contains("order_no", operationNode.ErrorMessage!, StringComparison.Ordinal);

            var serialized = JsonSerializer.Serialize(result);
            Assert.DoesNotContain(SecretOrderNo, serialized, StringComparison.Ordinal);
            Assert.Equal(0, await Database.CountExecutionAsync());
            var record = await Database.GetRecordStateAsync(orderId);
            Assert.Equal(1, record!.Version);
            return true;
        });
    }

    [PostgresFact]
    public async Task Bep_Read_UnauthorizedPrincipal_FailsClosedWithoutData()
    {
        await SaveSalesOrderPolicyAsync(new Dictionary<string, FieldPolicyRule>(StringComparer.Ordinal));
        const string definition = """
            {
              "bep_id": "bep_read_unauthorized",
              "version": 1,
              "name": "read unauthorized",
              "nodes": [
                {
                  "node_id": "n_read",
                  "type": "read",
                  "outputs": [ { "name": "order", "type": "object" } ],
                  "config": {
                    "entity_id": "sales_order",
                    "record_id": { "kind": "context_ref", "name": "target_record_id" }
                  }
                },
                { "node_id": "n_end", "type": "end" }
              ],
              "edges": [ { "from": "n_read", "to": "n_end" } ]
            }
            """;
        var contextJson = $$"""{ "target_record_id": "{{OrderId:D}}" }""";

        await WithBepServicesAsync(async services =>
        {
            await RegisterAndPublishBepAsync(services, "bep_read_unauthorized", definition);
            var result = await StartBepAsync(services, "bep_read_unauthorized", contextJson, OutsiderPrincipal());

            Assert.Equal("Failed", result.Status);
            Assert.Equal(BepRuntimeErrorCodes.Forbidden, result.Error!.Code);
            Assert.Null(result.Output);
            var readNode = result.Nodes.Single(node => node.NodeId == "n_read");
            Assert.Equal(BepRuntimeErrorCodes.Forbidden, readNode.ErrorCode);
            Assert.Null(readNode.Output);

            var serialized = JsonSerializer.Serialize(result);
            Assert.DoesNotContain("SO-001", serialized, StringComparison.Ordinal);
            return true;
        });
    }

    [PostgresFact]
    public async Task Bep_Read_RecordOutsideScope_FailsClosedWithoutData()
    {
        await SaveSalesOrderPolicyAsync(
            new Dictionary<string, FieldPolicyRule>(StringComparer.Ordinal),
            RecordScopeAst.CurrentDepartment());
        var otherDepartmentId = await Database.CreateDepartmentAsync("dept_bep_scope_other", "其他部门");
        await Database.SetRecordOwnerDepartmentAsync(OrderId, otherDepartmentId);
        const string definition = """
            {
              "bep_id": "bep_read_scope_denied",
              "version": 1,
              "name": "read scope denied",
              "nodes": [
                {
                  "node_id": "n_read",
                  "type": "read",
                  "outputs": [ { "name": "order", "type": "object" } ],
                  "config": {
                    "entity_id": "sales_order",
                    "record_id": { "kind": "context_ref", "name": "target_record_id" }
                  }
                },
                { "node_id": "n_end", "type": "end" }
              ],
              "edges": [ { "from": "n_read", "to": "n_end" } ]
            }
            """;
        var contextJson = $$"""{ "target_record_id": "{{OrderId:D}}" }""";

        await WithBepServicesAsync(async services =>
        {
            await RegisterAndPublishBepAsync(services, "bep_read_scope_denied", definition);
            var result = await StartBepAsync(services, "bep_read_scope_denied", contextJson);

            Assert.Equal("Failed", result.Status);
            Assert.Equal(BepRuntimeErrorCodes.Forbidden, result.Error!.Code);
            Assert.Null(result.Output);
            var readNode = result.Nodes.Single(node => node.NodeId == "n_read");
            Assert.Equal(BepRuntimeErrorCodes.Forbidden, readNode.ErrorCode);
            Assert.Null(readNode.Output);

            var serialized = JsonSerializer.Serialize(result);
            Assert.DoesNotContain("SO-001", serialized, StringComparison.Ordinal);
            return true;
        });
    }
}
