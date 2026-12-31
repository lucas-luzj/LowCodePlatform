using System.Text.Json;
using System.Text.Json.Nodes;
using LowCodePlatform.Authorization.Contracts;
using LowCodePlatform.Operation.IntegrationTests.Support;
using Xunit;

namespace LowCodePlatform.Operation.IntegrationTests.Security;

/// <summary>
/// P0 field authorization regression tests: Operation expressions (preconditions, rules,
/// effects, invariants, post-effect rules) must only read fields permitted for compute and must
/// fail closed without leaking values or writing anything.
/// </summary>
public sealed class OperationFieldComputeAuthorizationTests : OperationApiTestBase
{
    private const string SecretOrderNo = "SO-SECRET-001";
    private const string SecretCustomerName = "SECRET-CUSTOMER-NAME";
    private const string SecretAddress = "SECRET-ADDRESS-001";

    [PostgresFact]
    public async Task Update_RuleReferencesHiddenField_403FieldForbidden_NoValueLeak_NoWritesOrAudit()
    {
        var orderId = await CreateOrderAsync(SecretOrderNo, "draft");
        await SavePolicyAsync("sales_order", new Dictionary<string, FieldPolicyRule>(StringComparer.Ordinal)
        {
            ["order_no"] = new(FieldPermissionLevel.Hidden)
        });
        var definition = BuildSubmitDefinitionWithRule("compute_hidden_rule", "order_no", SecretOrderNo);
        await RegisterAndPublishAsync("compute_hidden_rule", definition);

        using var response = await ExecuteOperationAsync(
            "compute_hidden_rule",
            BuildExecuteBody(orderId, "compute-hidden-rule", expectedVersion: 1));

        await AssertForbiddenWithoutLeakAsync(response, "order_no", SecretOrderNo);
        var record = await Database.GetRecordStateAsync(orderId);
        Assert.NotNull(record);
        Assert.Equal(1, record!.Version);
        Assert.Equal("draft", ReadBusinessStatus(record.DataJson));
        Assert.Equal(0, await Database.CountExecutionAsync());
        Assert.Equal(0, await Database.CountIdempotencyAsync());
        Assert.Equal(0, await Database.CountAuditAsync());
        Assert.Equal(0, await Database.CountOutboxAsync());
    }

    [PostgresFact]
    public async Task Update_EffectReferencesHiddenField_403FieldForbidden_NoValueLeak_NoWrites()
    {
        var orderId = await CreateOrderAsync(SecretOrderNo, "draft");
        await SavePolicyAsync("sales_order", new Dictionary<string, FieldPolicyRule>(StringComparer.Ordinal)
        {
            ["order_no"] = new(FieldPermissionLevel.Hidden)
        });
        var definition = CreateBaseSubmitDefinition("compute_hidden_effect");
        definition["effects"]!.AsArray().Add(new JsonObject
        {
            ["type"] = "set_field",
            ["field_id"] = "business_status",
            ["value"] = FieldRef("order_no")
        });
        await RegisterAndPublishAsync("compute_hidden_effect", definition.ToJsonString());

        using var response = await ExecuteOperationAsync(
            "compute_hidden_effect",
            BuildExecuteBody(orderId, "compute-hidden-effect", expectedVersion: 1));

        await AssertForbiddenWithoutLeakAsync(response, "order_no", SecretOrderNo);
        var record = await Database.GetRecordStateAsync(orderId);
        Assert.Equal(1, record!.Version);
        Assert.Equal("draft", ReadBusinessStatus(record.DataJson));
        Assert.Equal(0, await Database.CountExecutionAsync());
        Assert.Equal(0, await Database.CountAuditAsync());
        Assert.Equal(0, await Database.CountOutboxAsync());
    }

    [PostgresFact]
    public async Task Update_RuleReferencesWriteOnlyField_403FieldForbidden_NoValueLeak()
    {
        var orderId = await CreateOrderAsync(SecretOrderNo, "draft");
        await SavePolicyAsync("sales_order", new Dictionary<string, FieldPolicyRule>(StringComparer.Ordinal)
        {
            ["order_no"] = new(FieldPermissionLevel.WriteOnly)
        });
        var definition = BuildSubmitDefinitionWithRule("compute_writeonly_rule", "order_no", SecretOrderNo);
        await RegisterAndPublishAsync("compute_writeonly_rule", definition);

        using var response = await ExecuteOperationAsync(
            "compute_writeonly_rule",
            BuildExecuteBody(orderId, "compute-writeonly-rule", expectedVersion: 1));

        await AssertForbiddenWithoutLeakAsync(response, "order_no", SecretOrderNo);
        var record = await Database.GetRecordStateAsync(orderId);
        Assert.Equal(1, record!.Version);
        Assert.Equal(0, await Database.CountExecutionAsync());
        Assert.Equal(0, await Database.CountAuditAsync());
    }

    [PostgresFact]
    public async Task Update_RuleReferencesMaskedFieldAsComputeInput_403FieldForbidden_NoValueLeak()
    {
        var orderId = await CreateOrderAsync(SecretOrderNo, "draft");
        await SavePolicyAsync("sales_order", new Dictionary<string, FieldPolicyRule>(StringComparer.Ordinal)
        {
            ["order_no"] = new(FieldPermissionLevel.Masked, "full")
        });
        var definition = BuildSubmitDefinitionWithRule("compute_masked_rule", "order_no", SecretOrderNo);
        await RegisterAndPublishAsync("compute_masked_rule", definition);

        using var response = await ExecuteOperationAsync(
            "compute_masked_rule",
            BuildExecuteBody(orderId, "compute-masked-rule", expectedVersion: 1));

        await AssertForbiddenWithoutLeakAsync(response, "order_no", SecretOrderNo);
        var record = await Database.GetRecordStateAsync(orderId);
        Assert.Equal(1, record!.Version);
        Assert.Equal(0, await Database.CountExecutionAsync());
        Assert.Equal(0, await Database.CountAuditAsync());
    }

    [PostgresFact]
    public async Task Update_UsagesWhitelistReadWithoutCompute_403FieldForbidden()
    {
        var orderId = await CreateOrderAsync(SecretOrderNo, "draft");
        await SavePolicyAsync("sales_order", new Dictionary<string, FieldPolicyRule>(StringComparer.Ordinal)
        {
            ["order_no"] = new(
                FieldPermissionLevel.Read,
                null,
                [AuthorizationContractConstants.FieldUsageRead])
        });
        var definition = BuildSubmitDefinitionWithRule("compute_usage_missing", "order_no", SecretOrderNo);
        await RegisterAndPublishAsync("compute_usage_missing", definition);

        using var response = await ExecuteOperationAsync(
            "compute_usage_missing",
            BuildExecuteBody(orderId, "compute-usage-missing", expectedVersion: 1));

        await AssertForbiddenWithoutLeakAsync(response, "order_no", SecretOrderNo);
        Assert.Equal(0, await Database.CountExecutionAsync());
        Assert.Equal(0, await Database.CountAuditAsync());
    }

    [PostgresFact]
    public async Task Update_UsagesWhitelistComputeWithoutRead_AllowsCompute()
    {
        await SavePolicyAsync("sales_order", new Dictionary<string, FieldPolicyRule>(StringComparer.Ordinal)
        {
            ["order_no"] = new(
                FieldPermissionLevel.Read,
                null,
                [AuthorizationContractConstants.FieldUsageCompute])
        });
        var definition = BuildSubmitDefinitionWithRule("compute_usage_compute_only", "order_no", "SO-001");
        await RegisterAndPublishAsync("compute_usage_compute_only", definition);

        using var response = await ExecuteOperationAsync(
            "compute_usage_compute_only",
            BuildExecuteBody(OrderId, "compute-usage-compute-only", expectedVersion: 1));

        Assert.Equal(200, (int)response.StatusCode);
        var json = await ReadJsonAsync(response);
        Assert.Equal("Succeeded", json.GetProperty("status").GetString());
        var data = json.GetProperty("output").GetProperty("data");
        Assert.Equal("submitted", data.GetProperty("business_status").GetString());
        var record = await Database.GetRecordStateAsync(OrderId);
        Assert.Equal(2, record!.Version);
    }

    [PostgresFact]
    public async Task Update_LegacyRuleWithoutUsages_AllowsRuleCompute()
    {
        await SavePolicyAsync("sales_order", new Dictionary<string, FieldPolicyRule>(StringComparer.Ordinal)
        {
            ["order_no"] = new(FieldPermissionLevel.Read)
        });
        var definition = BuildSubmitDefinitionWithRule("compute_legacy_rule", "order_no", "SO-001");
        await RegisterAndPublishAsync("compute_legacy_rule", definition);

        using var response = await ExecuteOperationAsync(
            "compute_legacy_rule",
            BuildExecuteBody(OrderId, "compute-legacy-rule", expectedVersion: 1));

        Assert.Equal(200, (int)response.StatusCode);
        var json = await ReadJsonAsync(response);
        Assert.Equal("Succeeded", json.GetProperty("status").GetString());
        Assert.Equal("SO-001", json.GetProperty("output").GetProperty("data").GetProperty("order_no").GetString());
    }

    [PostgresFact]
    public async Task Update_MaskedFieldNotReferenced_ReadOutputStillMasked()
    {
        await SavePolicyAsync("sales_order", new Dictionary<string, FieldPolicyRule>(StringComparer.Ordinal)
        {
            ["order_no"] = new(FieldPermissionLevel.Masked, "full")
        });

        using var response = await ExecuteOperationAsync(
            SubmitOperationId,
            BuildExecuteBody(OrderId, "compute-masked-unreferenced", expectedVersion: 1));

        Assert.Equal(200, (int)response.StatusCode);
        var json = await ReadJsonAsync(response);
        Assert.Equal("Succeeded", json.GetProperty("status").GetString());
        var masked = json.GetProperty("output").GetProperty("data").GetProperty("order_no").GetString()!;
        Assert.NotEqual("SO-001", masked);
        Assert.All(masked, character => Assert.Equal('*', character));
    }

    [PostgresFact]
    public async Task Create_InvariantReferencesHiddenField_403FieldForbidden_NoValueLeak()
    {
        await SavePolicyAsync("customer", new Dictionary<string, FieldPolicyRule>(StringComparer.Ordinal)
        {
            ["address"] = new(FieldPermissionLevel.Hidden)
        });
        var definition = BuildCreateCustomerDefinition("compute_create_hidden");
        definition["invariants"] = new JsonArray(
            new JsonObject
            {
                ["invariant_id"] = "hidden_address_invariant",
                ["expression"] = Binary("eq", FieldRef("address"), Literal(SecretAddress)),
                ["message"] = "address must match"
            });
        await RegisterAndPublishAsync("compute_create_hidden", definition.ToJsonString());
        var beforeCount = await Database.CountBusinessRecordsAsync(SalesDemoApplication, "customer");

        using var response = await ExecuteOperationAsync(
            "compute_create_hidden",
            $$"""
            {
              "input": { "customer_code": "C-HIDDEN-1", "name": "Hidden Invariant", "address": "{{SecretAddress}}" },
              "idempotency_key": "compute-create-hidden"
            }
            """);

        await AssertForbiddenWithoutLeakAsync(response, "address", SecretAddress);
        Assert.Equal(beforeCount, await Database.CountBusinessRecordsAsync(SalesDemoApplication, "customer"));
        Assert.Equal(0, await Database.CountExecutionAsync());
        Assert.Equal(0, await Database.CountAuditAsync());
        Assert.Equal(0, await Database.CountOutboxAsync());
    }

    [PostgresFact]
    public async Task Delete_RuleReferencesHiddenField_403FieldForbidden_NoValueLeak()
    {
        await SavePolicyAsync("customer", new Dictionary<string, FieldPolicyRule>(StringComparer.Ordinal)
        {
            ["name"] = new(FieldPermissionLevel.Hidden)
        });
        var definition = BuildDeleteCustomerDefinition("compute_delete_hidden");
        definition["rules"] = new JsonArray(
            new JsonObject
            {
                ["rule_id"] = "hidden_name_rule",
                ["version"] = 1,
                ["phase"] = "validation",
                ["expression"] = Binary("eq", FieldRef("name"), Literal("测试客户"))
            });
        await RegisterAndPublishAsync("compute_delete_hidden", definition.ToJsonString());

        using var response = await ExecuteOperationAsync(
            "compute_delete_hidden",
            $$"""
            {
              "input": {},
              "target_record_id": "{{CustomerId:D}}",
              "expected_version": 1,
              "idempotency_key": "compute-delete-hidden"
            }
            """);

        await AssertForbiddenWithoutLeakAsync(response, "name", "测试客户");
        var state = await Database.GetRecordStateAsync(CustomerId);
        Assert.NotNull(state);
        Assert.Equal(1, state!.Version);
        Assert.Null((await Database.GetRecordDeleteStateAsync(CustomerId))!.DeletedAt);
        Assert.Equal(0, await Database.CountExecutionAsync());
        Assert.Equal(0, await Database.CountAuditAsync());
    }

    private async Task SavePolicyAsync(
        string entityCode,
        IReadOnlyDictionary<string, FieldPolicyRule> fieldPolicies)
    {
        var policy = new EntityAccessPolicy(
            Id: Guid.NewGuid(),
            ApplicationId: ApplicationId,
            EntityCode: entityCode,
            RoleCode: SalesOperatorRole,
            Effect: AuthorizationContractConstants.EffectPermit,
            RecordScope: RecordScopeAst.All(),
            FieldPolicies: fieldPolicies,
            AllowAggregate: false,
            Priority: 100,
            IsActive: true);
        await Database.Policies.SavePolicyAsync(policy);
    }

    private static async Task AssertForbiddenWithoutLeakAsync(
        HttpResponseMessage response,
        string expectedField,
        params string[] forbiddenValues)
    {
        Assert.Equal(403, (int)response.StatusCode);
        var raw = await response.Content.ReadAsStringAsync();
        using var document = JsonDocument.Parse(raw);
        var root = document.RootElement;
        Assert.Equal("OPERATION_FIELD_FORBIDDEN", root.GetProperty("code").GetString());
        var message = root.GetProperty("message").GetString()!;
        Assert.Contains(expectedField, message, StringComparison.Ordinal);
        foreach (var forbiddenValue in forbiddenValues)
        {
            Assert.DoesNotContain(forbiddenValue, raw, StringComparison.Ordinal);
        }
    }

    private static string BuildSubmitDefinitionWithRule(
        string operationId,
        string field,
        string literalValue)
    {
        var definition = CreateBaseSubmitDefinition(operationId);
        definition["rules"]!.AsArray().Add(new JsonObject
        {
            ["rule_id"] = $"compute_{field}_rule",
            ["version"] = 1,
            ["phase"] = "validation",
            ["expression"] = Binary("eq", FieldRef(field), Literal(literalValue))
        });
        return definition.ToJsonString();
    }

    private static JsonObject FieldRef(string field) =>
        new() { ["kind"] = "field_ref", ["field"] = field };

    private static JsonObject InputRef(string path) =>
        new() { ["kind"] = "input_ref", ["path"] = path };

    private static JsonObject Literal(object? value) =>
        new() { ["kind"] = "literal", ["value"] = JsonSerializer.SerializeToNode(value) };

    private static JsonObject Binary(string op, JsonObject left, JsonObject right) =>
        new() { ["kind"] = "binary", ["op"] = op, ["left"] = left, ["right"] = right };

    private static JsonObject SetField(string field, JsonObject value) =>
        new() { ["type"] = "set_field", ["field_id"] = field, ["value"] = value };

    private static JsonObject FailurePolicy() =>
        new()
        {
            ["business_rejection"] = "Rejected",
            ["technical_failure"] = "Failed",
            ["outcome_unknown"] = "OutcomeUnknown",
            ["retry_on_unknown"] = false
        };

    private static JsonObject BuildCreateCustomerDefinition(string operationId) =>
        new()
        {
            ["operation_id"] = operationId,
            ["operation_kind"] = "create",
            ["version"] = 1,
            ["name"] = "创建客户",
            ["description"] = null,
            ["target"] = new JsonObject { ["entity_id"] = "customer" },
            ["input_schema"] = new JsonObject
            {
                ["type"] = "object",
                ["additionalProperties"] = false,
                ["required"] = new JsonArray("customer_code", "name"),
                ["properties"] = new JsonObject
                {
                    ["customer_code"] = new JsonObject { ["type"] = "string" },
                    ["name"] = new JsonObject { ["type"] = "string" },
                    ["contact_phone"] = new JsonObject { ["type"] = "string" },
                    ["address"] = new JsonObject { ["type"] = "string" }
                }
            },
            ["output_schema"] = new JsonObject
            {
                ["type"] = "object",
                ["additionalProperties"] = false,
                ["required"] = new JsonArray("record_id", "version", "data"),
                ["properties"] = new JsonObject
                {
                    ["record_id"] = new JsonObject { ["type"] = "string" },
                    ["version"] = new JsonObject { ["type"] = "integer" },
                    ["data"] = new JsonObject { ["type"] = "object" }
                }
            },
            ["preconditions"] = new JsonArray(),
            ["authorization"] = new JsonObject { ["action"] = "customer.write" },
            ["invariants"] = new JsonArray(),
            ["rules"] = new JsonArray(),
            ["state_transitions"] = new JsonArray(),
            ["transaction_policy"] = new JsonObject { ["mode"] = "single_transaction" },
            ["concurrency_policy"] = new JsonObject { ["mode"] = "none" },
            ["idempotency_policy"] = new JsonObject { ["required"] = false, ["retention_seconds"] = 86400 },
            ["effects"] = new JsonArray
            {
                SetField("customer_code", InputRef("customer_code")),
                SetField("name", InputRef("name"))
            },
            ["domain_events"] = new JsonArray
            {
                new JsonObject
                {
                    ["event_type"] = "customer.created",
                    ["payload_schema"] = new JsonObject { ["type"] = "object" }
                }
            },
            ["audit_policy"] = new JsonObject { ["strong"] = true, ["sensitive_fields"] = new JsonArray() },
            ["failure_policy"] = FailurePolicy(),
            ["compensation_policy"] = new JsonObject { ["mode"] = "none" }
        };

    private static JsonObject BuildDeleteCustomerDefinition(string operationId) =>
        new()
        {
            ["operation_id"] = operationId,
            ["operation_kind"] = "delete",
            ["version"] = 1,
            ["name"] = "删除客户",
            ["description"] = null,
            ["target"] = new JsonObject { ["entity_id"] = "customer" },
            ["input_schema"] = new JsonObject { ["type"] = "object", ["additionalProperties"] = false },
            ["output_schema"] = new JsonObject
            {
                ["type"] = "object",
                ["additionalProperties"] = false,
                ["required"] = new JsonArray("record_id", "deleted"),
                ["properties"] = new JsonObject
                {
                    ["record_id"] = new JsonObject { ["type"] = "string" },
                    ["deleted"] = new JsonObject { ["type"] = "boolean" }
                }
            },
            ["preconditions"] = new JsonArray(),
            ["authorization"] = new JsonObject { ["action"] = "customer.delete" },
            ["invariants"] = new JsonArray(),
            ["rules"] = new JsonArray(),
            ["state_transitions"] = new JsonArray(),
            ["transaction_policy"] = new JsonObject { ["mode"] = "single_transaction" },
            ["concurrency_policy"] = new JsonObject { ["mode"] = "version", ["field_id"] = "version" },
            ["idempotency_policy"] = new JsonObject { ["required"] = false, ["retention_seconds"] = 86400 },
            ["effects"] = new JsonArray(),
            ["domain_events"] = new JsonArray
            {
                new JsonObject
                {
                    ["event_type"] = "customer.deleted",
                    ["payload_schema"] = new JsonObject { ["type"] = "object" }
                }
            },
            ["audit_policy"] = new JsonObject { ["strong"] = true, ["sensitive_fields"] = new JsonArray() },
            ["failure_policy"] = FailurePolicy(),
            ["compensation_policy"] = new JsonObject { ["mode"] = "none" }
        };

    private static string ReadBusinessStatus(string dataJson)
    {
        using var document = JsonDocument.Parse(dataJson);
        return document.RootElement.GetProperty("business_status").GetString() ?? string.Empty;
    }
}
