using System.Text.Json;
using System.Text.Json.Nodes;
using LowCodePlatform.Authorization.Contracts;
using LowCodePlatform.Operation.IntegrationTests.Support;
using Xunit;

namespace LowCodePlatform.Operation.IntegrationTests.Security;

/// <summary>
/// AUD-002 regression tests (real PostgreSQL): every Operation output path — first execution,
/// idempotency replay, persisted execution output and outbox payloads, create path — must apply
/// the caller's A3 read field policy, including the <c>usages</c> whitelist
/// (<c>compute</c> never implies <c>read</c>).
/// </summary>
public sealed class OperationOutputFieldAuthorizationTests : OperationApiTestBase
{
    private const string DeniedOrderNo = "SO-OUTPUT-NO-READ-001";
    private const string ReadableOrderNo = "SO-OUTPUT-READ-002";
    private const string MaskedOrderNo = "SO-OUTPUT-MASKED-003";

    [PostgresFact]
    public async Task Update_OutputOmitsFieldWithoutReadUsage_FirstExecution_Replay_Outbox()
    {
        var orderId = await CreateOrderAsync(DeniedOrderNo, "draft");
        await SaveSalesOrderPolicyAsync(new Dictionary<string, FieldPolicyRule>(StringComparer.Ordinal)
        {
            ["order_no"] = new(FieldPermissionLevel.Read, Usages: ["compute"])
        });

        using var response = await ExecuteOperationAsync(
            SubmitOperationId,
            BuildExecuteBody(orderId, "out-no-read-1", expectedVersion: 1));

        Assert.Equal(200, (int)response.StatusCode);
        var raw = await response.Content.ReadAsStringAsync();
        var body = await ReadJsonAsync(response);
        Assert.Equal("Succeeded", body.GetProperty("status").GetString());
        var data = body.GetProperty("output").GetProperty("data");
        Assert.False(data.TryGetProperty("order_no", out _));
        Assert.Equal("submitted", data.GetProperty("business_status").GetString());
        Assert.DoesNotContain(DeniedOrderNo, raw, StringComparison.Ordinal);

        // Returned events (projected event payloads) must be trimmed as well. The persisted
        // execution record and outbox row keep the raw server-side output envelope; replay always
        // re-projects it with the current caller's policy before returning.
        foreach (var emittedEvent in body.GetProperty("events").EnumerateArray())
        {
            Assert.DoesNotContain(DeniedOrderNo, emittedEvent.GetProperty("payload").GetRawText(), StringComparison.Ordinal);
            Assert.False(
                emittedEvent.GetProperty("payload").GetProperty("data").TryGetProperty("order_no", out _));
        }

        Assert.Equal(1, await Database.CountExecutionAsync());
        Assert.Equal(1, await Database.CountOutboxAsync());

        // Replay with the same principal/key re-projects under the current policy.
        using var replay = await ExecuteOperationAsync(
            SubmitOperationId,
            BuildExecuteBody(orderId, "out-no-read-1", expectedVersion: 1));
        Assert.Equal(200, (int)replay.StatusCode);
        var replayRaw = await replay.Content.ReadAsStringAsync();
        var replayBody = await ReadJsonAsync(replay);
        Assert.Equal("Succeeded", replayBody.GetProperty("status").GetString());
        Assert.True(replayBody.GetProperty("idempotency_replayed").GetBoolean());
        Assert.False(replayBody.GetProperty("output").GetProperty("data").TryGetProperty("order_no", out _));
        Assert.DoesNotContain(DeniedOrderNo, replayRaw, StringComparison.Ordinal);
    }

    [PostgresFact]
    public async Task Update_Replay_ReprojectsWithCurrentCallerPolicy()
    {
        var orderId = await CreateOrderAsync(ReadableOrderNo, "draft");
        await SaveSalesOrderPolicyAsync(new Dictionary<string, FieldPolicyRule>(StringComparer.Ordinal)
        {
            ["order_no"] = new(FieldPermissionLevel.Read, Usages: ["read"])
        });

        using (var first = await ExecuteOperationAsync(
                   SubmitOperationId,
                   BuildExecuteBody(orderId, "out-policy-change-1", expectedVersion: 1)))
        {
            Assert.Equal(200, (int)first.StatusCode);
            var json = await ReadJsonAsync(first);
            Assert.Equal("Succeeded", json.GetProperty("status").GetString());
            Assert.Equal(
                ReadableOrderNo,
                json.GetProperty("output").GetProperty("data").GetProperty("order_no").GetString());
        }

        // Tighten the policy: read is removed, compute remains.
        await SaveSalesOrderPolicyAsync(new Dictionary<string, FieldPolicyRule>(StringComparer.Ordinal)
        {
            ["order_no"] = new(FieldPermissionLevel.Read, Usages: ["compute"])
        });

        using var replay = await ExecuteOperationAsync(
            SubmitOperationId,
            BuildExecuteBody(orderId, "out-policy-change-1", expectedVersion: 1));
        Assert.Equal(200, (int)replay.StatusCode);
        var replayRaw = await replay.Content.ReadAsStringAsync();
        var replayBody = await ReadJsonAsync(replay);
        Assert.Equal("Succeeded", replayBody.GetProperty("status").GetString());
        Assert.True(replayBody.GetProperty("idempotency_replayed").GetBoolean());
        Assert.False(replayBody.GetProperty("output").GetProperty("data").TryGetProperty("order_no", out _));
        Assert.DoesNotContain(ReadableOrderNo, replayRaw, StringComparison.Ordinal);
        foreach (var emittedEvent in replayBody.GetProperty("events").EnumerateArray())
        {
            Assert.False(
                emittedEvent.GetProperty("payload").GetProperty("data").TryGetProperty("order_no", out _));
        }
    }

    [PostgresFact]
    public async Task Update_Replay_UsesCurrentPolicy_NotExecutionTimePolicy()
    {
        var orderId = await CreateOrderAsync(DeniedOrderNo, "draft");
        await SaveSalesOrderPolicyAsync(new Dictionary<string, FieldPolicyRule>(StringComparer.Ordinal)
        {
            ["order_no"] = new(FieldPermissionLevel.Read, Usages: ["compute"])
        });

        using (var first = await ExecuteOperationAsync(
                   SubmitOperationId,
                   BuildExecuteBody(orderId, "out-loosen-1", expectedVersion: 1)))
        {
            Assert.Equal(200, (int)first.StatusCode);
            var json = await ReadJsonAsync(first);
            Assert.False(json.GetProperty("output").GetProperty("data").TryGetProperty("order_no", out _));
        }

        // The persisted execution output is the raw server-side envelope; replay re-projects it
        // with the current caller's policy, so a caller who is now allowed to read sees the field.
        await SaveSalesOrderPolicyAsync(new Dictionary<string, FieldPolicyRule>(StringComparer.Ordinal)
        {
            ["order_no"] = new(FieldPermissionLevel.Read, Usages: ["read"])
        });

        using var replay = await ExecuteOperationAsync(
            SubmitOperationId,
            BuildExecuteBody(orderId, "out-loosen-1", expectedVersion: 1));
        Assert.Equal(200, (int)replay.StatusCode);
        var replayBody = await ReadJsonAsync(replay);
        Assert.True(replayBody.GetProperty("idempotency_replayed").GetBoolean());
        Assert.Equal(
            DeniedOrderNo,
            replayBody.GetProperty("output").GetProperty("data").GetProperty("order_no").GetString());
    }

    [PostgresFact]
    public async Task Update_MaskedField_RequiresReadUsageForMaskedOutput()
    {
        // Seed an explicit write-only grant before creating fixture records. Tests in this
        // class share a PostgreSQL database, so a policy left by another test must not decide
        // whether fixture setup can write order_no. This is the setup policy, not the policy
        // being tested below.
        await SaveSalesOrderPolicyAsync(new Dictionary<string, FieldPolicyRule>(StringComparer.Ordinal)
        {
            ["order_no"] = new(FieldPermissionLevel.Edit, Usages: ["write"])
        });

        var deniedOrderId = await CreateOrderAsync(MaskedOrderNo, "draft");
        var allowedOrderId = await CreateOrderAsync(ReadableOrderNo, "draft");

        // Now apply the policy under test: compute is not a grant to read the masked output.
        await SaveSalesOrderPolicyAsync(new Dictionary<string, FieldPolicyRule>(StringComparer.Ordinal)
        {
            ["order_no"] = new(FieldPermissionLevel.Masked, "full", ["compute"])
        });

        using (var denied = await ExecuteOperationAsync(
                   SubmitOperationId,
                   BuildExecuteBody(deniedOrderId, "out-masked-denied-1", expectedVersion: 1)))
        {
            Assert.Equal(200, (int)denied.StatusCode);
            var raw = await denied.Content.ReadAsStringAsync();
            var json = await ReadJsonAsync(denied);
            Assert.Equal("Succeeded", json.GetProperty("status").GetString());
            Assert.False(json.GetProperty("output").GetProperty("data").TryGetProperty("order_no", out _));
            Assert.DoesNotContain(MaskedOrderNo, raw, StringComparison.Ordinal);
        }

        await SaveSalesOrderPolicyAsync(new Dictionary<string, FieldPolicyRule>(StringComparer.Ordinal)
        {
            ["order_no"] = new(FieldPermissionLevel.Masked, "full", ["read"])
        });

        using (var allowed = await ExecuteOperationAsync(
                   SubmitOperationId,
                   BuildExecuteBody(allowedOrderId, "out-masked-allowed-1", expectedVersion: 1)))
        {
            Assert.Equal(200, (int)allowed.StatusCode);
            var json = await ReadJsonAsync(allowed);
            Assert.Equal("Succeeded", json.GetProperty("status").GetString());
            var masked = json.GetProperty("output").GetProperty("data").GetProperty("order_no").GetString()!;
            Assert.Equal(new string('*', ReadableOrderNo.Length), masked);
        }
    }

    [PostgresFact]
    public async Task Create_OutputOmitsFieldWithoutReadUsage()
    {
        await SavePolicyAsync("customer", new Dictionary<string, FieldPolicyRule>(StringComparer.Ordinal)
        {
            // Write is allowed (Edit + write usage) but read is not in the whitelist.
            ["contact_phone"] = new(FieldPermissionLevel.Edit, Usages: ["compute", "write"])
        });
        await RegisterAndPublishAsync("create_customer_output", BuildCreateCustomerDefinition("create_customer_output").ToJsonString());

        using var response = await ExecuteOperationAsync(
            "create_customer_output",
            """
            {
              "input": {
                "customer_code": "C-OUT-001",
                "name": "Output Customer",
                "contact_phone": "13800138000"
              },
              "idempotency_key": "create-output-1"
            }
            """);

        var raw = await response.Content.ReadAsStringAsync();
        Assert.True((int)response.StatusCode == 200, raw);
        var json = await ReadJsonAsync(response);
        Assert.Equal("Succeeded", json.GetProperty("status").GetString());
        var data = json.GetProperty("output").GetProperty("data");
        Assert.False(data.TryGetProperty("contact_phone", out _));
        Assert.Equal("Output Customer", data.GetProperty("name").GetString());
        Assert.DoesNotContain("13800138000", raw, StringComparison.Ordinal);
    }

    [PostgresFact]
    public async Task Execute_WithoutRecordAccess_Returns403WithoutRecordData()
    {
        using var response = await ExecuteOperationAsync(
            SubmitOperationId,
            BuildExecuteBody(OrderId, "out-denied-principal-1", expectedVersion: 1),
            DeniedApiKey);

        await AssertErrorAsync(response, 403, "OPERATION_FORBIDDEN");
        var raw = await response.Content.ReadAsStringAsync();
        Assert.DoesNotContain("SO-001", raw, StringComparison.Ordinal);
    }

    private Task SaveSalesOrderPolicyAsync(IReadOnlyDictionary<string, FieldPolicyRule> fieldPolicies) =>
        SavePolicyAsync("sales_order", fieldPolicies);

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
                SetField("name", InputRef("name")),
                SetField("contact_phone", InputRef("contact_phone"))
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
            ["failure_policy"] = new JsonObject
            {
                ["business_rejection"] = "Rejected",
                ["technical_failure"] = "Failed",
                ["outcome_unknown"] = "OutcomeUnknown",
                ["retry_on_unknown"] = false
            },
            ["compensation_policy"] = new JsonObject { ["mode"] = "none" }
        };

    private static JsonObject InputRef(string path) =>
        new() { ["kind"] = "input_ref", ["path"] = path };

    private static JsonObject SetField(string field, JsonObject value) =>
        new() { ["type"] = "set_field", ["field_id"] = field, ["value"] = value };
}
