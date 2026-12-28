using System.Text.Json;
using System.Text.Json.Nodes;
using LowCodePlatform.Operation.IntegrationTests.Support;
using Xunit;

namespace LowCodePlatform.Operation.IntegrationTests.Rules;

public sealed class RuleOperationIntegrationTests : OperationApiTestBase
{
    [PostgresFact]
    public async Task B2_03_RulePhasesExecuteInOrderAndRuleVersionsRestoreFromAudit()
    {
        var definition = CreateBaseSubmitDefinition("phase_rules_operation");
        definition["rules"] = new JsonArray(
            Rule("pre_status_draft", 3, "pre_condition", Binary("eq", FieldRef("business_status"), Literal("draft"))),
            Rule("validation_confirm", 2, "validation", Binary("eq", InputRef("confirm"), Literal(true))),
            Rule("decision_not_cancelled", 5, "decision", Binary("ne", FieldRef("business_status"), Literal("cancelled"))),
            Rule("invariant_submitted", 7, "invariant", Binary("eq", FieldRef("business_status"), Literal("submitted"))),
            Rule("post_submitted", 11, "post_condition", Binary("eq", FieldRef("business_status"), Literal("submitted"))));
        await RegisterAndPublishAsync("phase_rules_operation", definition.ToJsonString());

        using (var response = await ExecuteOperationAsync(
                   "phase_rules_operation",
                   BuildExecuteBody(OrderId, "phase-rules-v1-key")))
        {
            Assert.Equal(200, (int)response.StatusCode);
            var body = await ReadJsonAsync(response);
            Assert.Equal("Succeeded", body.GetProperty("status").GetString());
            Assert.Equal(1, body.GetProperty("operation_version").GetInt32());
        }

        var auditV1 = Assert.Single(await Database.ListAuditsAsync());
        var restoredFromAudit = ParseRuleVersions(auditV1.RuleVersionsJson);
        Assert.Equal(5, restoredFromAudit.Count);
        AssertRuleVersion(restoredFromAudit, "pre_status_draft", 3, "pre_condition");
        AssertRuleVersion(restoredFromAudit, "validation_confirm", 2, "validation");
        AssertRuleVersion(restoredFromAudit, "decision_not_cancelled", 5, "decision");
        AssertRuleVersion(restoredFromAudit, "invariant_submitted", 7, "invariant");
        AssertRuleVersion(restoredFromAudit, "post_submitted", 11, "post_condition");

        var executionV1 = Assert.Single(await Database.ListExecutionsAsync());
        Assert.Equal(auditV1.RuleVersionsJson, executionV1.RuleVersionsJson);

        // Publish version 2 with different rule versions; v1 audit must remain unchanged.
        var definitionV2 = CreateBaseSubmitDefinition("phase_rules_operation", version: 2);
        definitionV2["rules"] = new JsonArray(
            Rule("pre_status_draft", 3, "pre_condition", Binary("eq", FieldRef("business_status"), Literal("draft"))),
            Rule("validation_confirm", 4, "validation", Binary("eq", InputRef("confirm"), Literal(true))),
            Rule("decision_not_cancelled", 5, "decision", Binary("ne", FieldRef("business_status"), Literal("cancelled"))),
            Rule("invariant_submitted", 12, "invariant", Binary("eq", FieldRef("business_status"), Literal("submitted"))),
            Rule("post_submitted", 13, "post_condition", Binary("eq", FieldRef("business_status"), Literal("submitted"))));
        await RegisterAndPublishAsync("phase_rules_operation", definitionV2.ToJsonString());

        var secondOrderId = await CreateOrderAsync("SO-PHASE-V2", "draft");
        using (var response = await ExecuteOperationAsync(
                   "phase_rules_operation",
                   BuildExecuteBody(secondOrderId, "phase-rules-v2-key")))
        {
            Assert.Equal(200, (int)response.StatusCode);
            var body = await ReadJsonAsync(response);
            Assert.Equal("Succeeded", body.GetProperty("status").GetString());
            Assert.Equal(2, body.GetProperty("operation_version").GetInt32());
        }

        var audits = await Database.ListAuditsAsync();
        Assert.Equal(2, audits.Count);
        var originalAudit = Assert.Single(audits, audit => audit.Id == auditV1.Id);
        Assert.Equal(auditV1.RuleVersionsJson, originalAudit.RuleVersionsJson);

        var v2Audit = Assert.Single(audits, audit => audit.Id != auditV1.Id);
        var restoredV2 = ParseRuleVersions(v2Audit.RuleVersionsJson);
        AssertRuleVersion(restoredV2, "validation_confirm", 4, "validation");
        AssertRuleVersion(restoredV2, "invariant_submitted", 12, "invariant");
        AssertRuleVersion(restoredV2, "post_submitted", 13, "post_condition");
    }

    [PostgresFact]
    public async Task B2_01_TypeMismatchDiagnosedAtPublishAndNotCoercedAtRuntime()
    {
        // Compile/publish-time diagnosis: input_schema declares confirm as boolean.
        var badDefinition = CreateBaseSubmitDefinition("type_mismatch_operation");
        badDefinition["preconditions"] = new JsonArray(
            new JsonObject
            {
                ["precondition_id"] = "bad_compare",
                ["expression"] = Binary("eq", InputRef("confirm"), Literal("not-a-boolean")),
                ["message"] = "type mismatch"
            });

        using (var register = await SendAsync(
                   HttpMethod.Post,
                   "/api/v1/management/operations",
                   $$"""{ "application_code": "{{SalesDemoApplication}}", "definition": {{badDefinition.ToJsonString()}} }"""))
        {
            var body = await AssertErrorAsync(register, 422, "OPERATION_RULE_INVALID");
            Assert.True(body.TryGetProperty("diagnostics", out var diagnostics));
            Assert.Equal(JsonValueKind.Array, diagnostics.ValueKind);
            Assert.True(diagnostics.GetArrayLength() > 0);
        }

        using (var notPublished = await SendAsync(
                   HttpMethod.Get,
                   $"/api/v1/management/operations/{SalesDemoApplication}/type_mismatch_operation"))
        {
            await AssertErrorAsync(notPublished, 404, "OPERATION_NOT_FOUND");
        }

        // Runtime never silently coerces: a field with an unknown static type compared against a
        // number evaluates to Unknown, so the rule condition is not satisfied (Rejected).
        var runtimeDefinition = CreateBaseSubmitDefinition("runtime_type_operation");
        runtimeDefinition["rules"] = new JsonArray(
            Rule("status_gt_number", 1, "validation", Binary("gt", FieldRef("business_status"), Literal(1))));
        await RegisterAndPublishAsync("runtime_type_operation", runtimeDefinition.ToJsonString());

        using (var response = await ExecuteOperationAsync(
                   "runtime_type_operation",
                   BuildExecuteBody(OrderId, "runtime-type-key")))
        {
            Assert.Equal(200, (int)response.StatusCode);
            var body = await ReadJsonAsync(response);
            Assert.Equal("Rejected", body.GetProperty("status").GetString());
            Assert.Equal("OPERATION_PRECONDITION_FAILED", body.GetProperty("error").GetProperty("code").GetString());
        }

        var record = await Database.GetRecordStateAsync(OrderId);
        Assert.NotNull(record);
        Assert.Equal(1, record!.Version);
        Assert.Equal("draft", ReadBusinessStatus(record.DataJson));
        var audit = Assert.Single(await Database.ListAuditsAsync());
        Assert.Equal("Rejected", audit.Result);
        Assert.Equal(0, await Database.CountOutboxAsync());
    }

    [PostgresFact]
    public async Task B2_02_BudgetExceededReturns422AndRollsBack()
    {
        var definition = CreateBaseSubmitDefinition("budget_operation_b2");
        definition["idempotency_policy"] = new JsonObject { ["required"] = false };
        definition["concurrency_policy"] = new JsonObject { ["mode"] = "none" };
        definition["preconditions"] = new JsonArray();
        definition["invariants"] = new JsonArray();
        definition["rules"] = new JsonArray(
            Rule(
                "huge_expression",
                1,
                "validation",
                Binary("eq", BuildSumTree(9), Literal(0))));
        await RegisterAndPublishAsync("budget_operation_b2", definition.ToJsonString());

        using (var response = await ExecuteOperationAsync(
                   "budget_operation_b2",
                   BuildExecuteBody(OrderId, idempotencyKey: null, expectedVersion: null)))
        {
            await AssertErrorAsync(response, 422, "OPERATION_RULE_BUDGET_EXCEEDED");
        }

        var record = await Database.GetRecordStateAsync(OrderId);
        Assert.Equal(1, record!.Version);
        Assert.Equal("draft", ReadBusinessStatus(record.DataJson));
        Assert.Equal(0, await Database.CountExecutionAsync());
        Assert.Equal(0, await Database.CountIdempotencyAsync());
        Assert.Equal(0, await Database.CountAuditAsync());
        Assert.Equal(0, await Database.CountOutboxAsync());
    }

    [PostgresFact]
    public async Task B2_04_InvariantViolationReturnsRejectedAndRollsBack()
    {
        var definition = CreateBaseSubmitDefinition("invariant_operation");
        definition["invariants"] = new JsonArray(
            new JsonObject
            {
                ["invariant_id"] = "must_be_approved",
                ["expression"] = Binary("eq", FieldRef("business_status"), Literal("approved")),
                ["message"] = "订单必须为 approved"
            });
        await RegisterAndPublishAsync("invariant_operation", definition.ToJsonString());

        using (var response = await ExecuteOperationAsync(
                   "invariant_operation",
                   BuildExecuteBody(OrderId, "invariant-key")))
        {
            Assert.Equal(200, (int)response.StatusCode);
            var body = await ReadJsonAsync(response);
            Assert.Equal("Rejected", body.GetProperty("status").GetString());
            Assert.Equal("OPERATION_INVARIANT_VIOLATED", body.GetProperty("error").GetProperty("code").GetString());
            Assert.Equal(0, body.GetProperty("events").GetArrayLength());
        }

        var record = await Database.GetRecordStateAsync(OrderId);
        Assert.NotNull(record);
        Assert.Equal(1, record!.Version);
        Assert.Equal("draft", ReadBusinessStatus(record.DataJson));
        var execution = Assert.Single(await Database.ListExecutionsAsync());
        Assert.Equal("Rejected", execution.Status);
        Assert.Equal("OPERATION_INVARIANT_VIOLATED", execution.ResultCode);
        var audit = Assert.Single(await Database.ListAuditsAsync());
        Assert.Equal("Rejected", audit.Result);
        Assert.Equal(0, await Database.CountOutboxAsync());
    }

    [PostgresFact]
    public async Task B2_04_ConcurrentLegalTransitionWithVersionPolicy_OnlyOneSucceeds()
    {
        var definition = CreateBaseSubmitDefinition("concurrent_version_transition");
        definition["idempotency_policy"] = new JsonObject { ["required"] = false };
        await RegisterAndPublishAsync("concurrent_version_transition", definition.ToJsonString());

        var tasks = Enumerable.Range(0, 8)
            .Select(_ => ExecuteOperationAsync(
                "concurrent_version_transition",
                BuildExecuteBody(OrderId, idempotencyKey: null, expectedVersion: 1)))
            .ToArray();
        var responses = await Task.WhenAll(tasks);

        var succeeded = 0;
        var conflicts = 0;
        foreach (var response in responses)
        {
            using (response)
            {
                if ((int)response.StatusCode == 409)
                {
                    await AssertErrorAsync(response, 409, "OPERATION_CONCURRENCY_CONFLICT");
                    conflicts++;
                    continue;
                }

                Assert.Equal(200, (int)response.StatusCode);
                var body = await ReadJsonAsync(response);
                Assert.Equal("Succeeded", body.GetProperty("status").GetString());
                succeeded++;
            }
        }

        Assert.Equal(1, succeeded);
        Assert.Equal(7, conflicts);

        var record = await Database.GetRecordStateAsync(OrderId);
        Assert.Equal(2, record!.Version);
        Assert.Equal("submitted", ReadBusinessStatus(record.DataJson));
        Assert.Equal(1, await Database.CountExecutionAsync());
        Assert.Equal(1, await Database.CountAuditAsync());
        Assert.Equal(1, await Database.CountOutboxAsync());
    }

    [PostgresFact]
    public async Task B2_04_ConcurrentLegalTransitionWithoutVersionPolicy_OnlyOneSucceedsOthersRejected()
    {
        var definition = CreateBaseSubmitDefinition("concurrent_guard_transition");
        definition["idempotency_policy"] = new JsonObject { ["required"] = false };
        definition["concurrency_policy"] = new JsonObject { ["mode"] = "none" };
        await RegisterAndPublishAsync("concurrent_guard_transition", definition.ToJsonString());

        var tasks = Enumerable.Range(0, 8)
            .Select(_ => ExecuteOperationAsync(
                "concurrent_guard_transition",
                BuildExecuteBody(OrderId, idempotencyKey: null, expectedVersion: null)))
            .ToArray();
        var responses = await Task.WhenAll(tasks);

        var succeeded = 0;
        var rejected = 0;
        foreach (var response in responses)
        {
            using (response)
            {
                Assert.Equal(200, (int)response.StatusCode);
                var body = await ReadJsonAsync(response);
                var status = body.GetProperty("status").GetString();
                if (status == "Succeeded")
                {
                    succeeded++;
                }
                else
                {
                    Assert.Equal("Rejected", status);
                    Assert.Equal(
                        "OPERATION_STATE_TRANSITION_INVALID",
                        body.GetProperty("error").GetProperty("code").GetString());
                    rejected++;
                }
            }
        }

        Assert.Equal(1, succeeded);
        Assert.Equal(7, rejected);

        var record = await Database.GetRecordStateAsync(OrderId);
        Assert.Equal(2, record!.Version);
        Assert.Equal("submitted", ReadBusinessStatus(record.DataJson));
        Assert.Equal(1, await Database.CountOutboxAsync());
        var executions = await Database.ListExecutionsAsync();
        Assert.Equal(8, executions.Count);
        Assert.Equal(1, executions.Count(execution => execution.Status == "Succeeded"));
        Assert.Equal(7, executions.Count(execution => execution.Status == "Rejected"));
    }

    private static JsonObject Rule(string ruleId, int version, string phase, JsonObject expression) =>
        new()
        {
            ["rule_id"] = ruleId,
            ["version"] = version,
            ["phase"] = phase,
            ["expression"] = expression
        };

    private static JsonObject FieldRef(string field) => new() { ["kind"] = "field_ref", ["field"] = field };

    private static JsonObject InputRef(string path) => new() { ["kind"] = "input_ref", ["path"] = path };

    private static JsonObject Literal(object? value)
    {
        JsonNode? node = value switch
        {
            null => null,
            bool boolean => JsonValue.Create(boolean),
            int integer => JsonValue.Create(integer),
            long longValue => JsonValue.Create(longValue),
            decimal decimalValue => JsonValue.Create(decimalValue),
            string text => JsonValue.Create(text),
            _ => throw new ArgumentOutOfRangeException(nameof(value))
        };
        return new JsonObject { ["kind"] = "literal", ["value"] = node };
    }

    private static JsonObject Binary(string op, JsonObject left, JsonObject right) =>
        new()
        {
            ["kind"] = "binary",
            ["op"] = op,
            ["left"] = left,
            ["right"] = right
        };

    private static JsonObject BuildSumTree(int depth)
    {
        if (depth == 0)
        {
            return Literal(1);
        }

        return Binary("add", BuildSumTree(depth - 1), BuildSumTree(depth - 1));
    }

    private static Dictionary<string, (int Version, string Phase)> ParseRuleVersions(string json)
    {
        var result = new Dictionary<string, (int Version, string Phase)>(StringComparer.Ordinal);
        using var document = JsonDocument.Parse(json);
        foreach (var item in document.RootElement.EnumerateArray())
        {
            result[item.GetProperty("rule_id").GetString()!] = (
                item.GetProperty("version").GetInt32(),
                item.GetProperty("phase").GetString()!);
        }

        return result;
    }

    private static void AssertRuleVersion(
        Dictionary<string, (int Version, string Phase)> restored,
        string ruleId,
        int version,
        string phase)
    {
        Assert.True(restored.TryGetValue(ruleId, out var actual), $"Rule '{ruleId}' missing from audit rule_versions.");
        Assert.Equal(version, actual.Version);
        Assert.Equal(phase, actual.Phase);
    }

    private static string ReadBusinessStatus(string dataJson)
    {
        using var document = JsonDocument.Parse(dataJson);
        return document.RootElement.GetProperty("business_status").GetString() ?? string.Empty;
    }
}
