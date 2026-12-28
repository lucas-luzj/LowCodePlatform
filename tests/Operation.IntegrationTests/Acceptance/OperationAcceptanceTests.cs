using System.Text.Json;
using System.Text.Json.Nodes;
using LowCodePlatform.Operation.IntegrationTests.Support;
using Xunit;

namespace LowCodePlatform.Operation.IntegrationTests.Acceptance;

public sealed class OperationAcceptanceTests : OperationApiTestBase
{
    [PostgresFact]
    public async Task B1_01_UnpublishedOperation_CannotBeExecuted()
    {
        var draftDefinition = BuildSubmitSalesOrderDefinition("unpublished_operation");
        using (var register = await SendAsync(
                   HttpMethod.Post,
                   "/api/v1/management/operations",
                   $$"""{ "application_code": "{{SalesDemoApplication}}", "definition": {{draftDefinition}} }"""))
        {
            Assert.Equal(201, (int)register.StatusCode);
        }

        using (var response = await ExecuteOperationAsync(
                   "unpublished_operation",
                   BuildExecuteBody(OrderId, "unpublished-key")))
        {
            await AssertErrorAsync(response, 422, "OPERATION_NOT_PUBLISHED");
        }

        using (var missing = await ExecuteOperationAsync(
                   "missing_operation",
                   BuildExecuteBody(OrderId, "missing-key")))
        {
            await AssertErrorAsync(missing, 404, "OPERATION_NOT_FOUND");
        }

        var record = await Database.GetRecordStateAsync(OrderId);
        Assert.NotNull(record);
        Assert.Equal(1, record!.Version);
        Assert.Equal("draft", ReadBusinessStatus(record.DataJson));
        Assert.Equal(0, await Database.CountExecutionAsync());
        Assert.Equal(0, await Database.CountAuditAsync());
        Assert.Equal(0, await Database.CountOutboxAsync());
    }

    [PostgresFact]
    public async Task B1_02_InvalidInput_RejectedWithNoBusinessChange()
    {
        using var response = await ExecuteOperationAsync(
            SubmitOperationId,
            BuildExecuteBody(OrderId, "invalid-input-key", inputJson: """{ "confirm": "not-a-boolean" }"""));
        await AssertErrorAsync(response, 422, "OPERATION_INPUT_INVALID");

        var record = await Database.GetRecordStateAsync(OrderId);
        Assert.NotNull(record);
        Assert.Equal(1, record!.Version);
        Assert.Equal("draft", ReadBusinessStatus(record.DataJson));
        Assert.Equal(0, await Database.CountExecutionAsync());
        Assert.Equal(0, await Database.CountIdempotencyAsync());
        Assert.Equal(0, await Database.CountAuditAsync());
        Assert.Equal(0, await Database.CountOutboxAsync());
    }

    [PostgresFact]
    public async Task B1_03_UnauthorizedPrincipal_RejectedWithNoPartialWrites()
    {
        using var response = await ExecuteOperationAsync(
            SubmitOperationId,
            BuildExecuteBody(OrderId, "denied-key"),
            DeniedApiKey);
        await AssertErrorAsync(response, 403, "OPERATION_FORBIDDEN");

        var record = await Database.GetRecordStateAsync(OrderId);
        Assert.NotNull(record);
        Assert.Equal(1, record!.Version);
        Assert.Equal("draft", ReadBusinessStatus(record.DataJson));
        Assert.Equal(0, await Database.CountExecutionAsync());
        Assert.Equal(0, await Database.CountIdempotencyAsync());
        Assert.Equal(0, await Database.CountAuditAsync());
        Assert.Equal(0, await Database.CountOutboxAsync());
    }

    [PostgresFact]
    public async Task B1_04_PreconditionFailure_ReturnsRejectedWithoutTechnicalFailure()
    {
        const string key = "precondition-key";
        using (var response = await ExecuteOperationAsync(
                   SubmitOperationId,
                   BuildExecuteBody(OrderId, key, inputJson: """{ "confirm": false }""")))
        {
            Assert.Equal(200, (int)response.StatusCode);
            var body = await ReadJsonAsync(response);
            Assert.Equal("Rejected", body.GetProperty("status").GetString());
            Assert.Equal("OPERATION_PRECONDITION_FAILED", body.GetProperty("error").GetProperty("code").GetString());
            Assert.False(body.GetProperty("idempotency_replayed").GetBoolean());
            Assert.NotEqual(JsonValueKind.Null, body.GetProperty("audit_id").ValueKind);
            Assert.Equal(0, body.GetProperty("events").GetArrayLength());
        }

        var record = await Database.GetRecordStateAsync(OrderId);
        Assert.NotNull(record);
        Assert.Equal(1, record!.Version);
        Assert.Equal("draft", ReadBusinessStatus(record.DataJson));

        var executions = await Database.ListExecutionsAsync();
        Assert.Single(executions);
        Assert.Equal("Rejected", executions[0].Status);
        Assert.Equal("OPERATION_PRECONDITION_FAILED", executions[0].ResultCode);

        var audits = await Database.ListAuditsAsync();
        Assert.Single(audits);
        Assert.Equal("Rejected", audits[0].Result);
        Assert.Equal(0, await Database.CountOutboxAsync());
        var idempotencyStatuses = await Database.ListIdempotencyStatusesAsync();
        Assert.Single(idempotencyStatuses);
        Assert.Equal("Completed", idempotencyStatuses[0]);

        // Replaying the same rejected key returns the stored Rejected result without new writes.
        using (var replay = await ExecuteOperationAsync(
                   SubmitOperationId,
                   BuildExecuteBody(OrderId, key, inputJson: """{ "confirm": false }""")))
        {
            Assert.Equal(200, (int)replay.StatusCode);
            var body = await ReadJsonAsync(replay);
            Assert.Equal("Rejected", body.GetProperty("status").GetString());
            Assert.True(body.GetProperty("idempotency_replayed").GetBoolean());
            Assert.Equal("OPERATION_PRECONDITION_FAILED", body.GetProperty("error").GetProperty("code").GetString());
        }

        Assert.Single(await Database.ListExecutionsAsync());
        Assert.Single(await Database.ListAuditsAsync());
    }

    [PostgresFact]
    public async Task B1_05_InvalidStateTransition_ReturnsRejected()
    {
        var submittedOrderId = await CreateOrderAsync("SO-SUBMITTED-001", "submitted");

        using var response = await ExecuteOperationAsync(
            SubmitOperationId,
            BuildExecuteBody(submittedOrderId, "invalid-transition-key"));
        Assert.Equal(200, (int)response.StatusCode);
        var body = await ReadJsonAsync(response);
        Assert.Equal("Rejected", body.GetProperty("status").GetString());
        Assert.Equal(
            "OPERATION_STATE_TRANSITION_INVALID",
            body.GetProperty("error").GetProperty("code").GetString());

        var record = await Database.GetRecordStateAsync(submittedOrderId);
        Assert.NotNull(record);
        Assert.Equal(1, record!.Version);
        Assert.Equal("submitted", ReadBusinessStatus(record.DataJson));

        var executions = await Database.ListExecutionsAsync();
        Assert.Single(executions);
        Assert.Equal("Rejected", executions[0].Status);
        Assert.Equal("OPERATION_STATE_TRANSITION_INVALID", executions[0].ResultCode);
        Assert.Single(await Database.ListAuditsAsync());
        Assert.Equal(0, await Database.CountOutboxAsync());
    }

    [PostgresFact]
    public async Task B1_06_ConcurrencyVersionMismatch_Returns409WithoutOverwrite()
    {
        using (var response = await ExecuteOperationAsync(
                   SubmitOperationId,
                   BuildExecuteBody(OrderId, "concurrency-key", expectedVersion: 2)))
        {
            await AssertErrorAsync(response, 409, "OPERATION_CONCURRENCY_CONFLICT");
        }

        using (var missingVersion = await ExecuteOperationAsync(
                   SubmitOperationId,
                   BuildExecuteBody(OrderId, "concurrency-key-missing", expectedVersion: null)))
        {
            await AssertErrorAsync(missingVersion, 409, "OPERATION_CONCURRENCY_CONFLICT");
        }

        var record = await Database.GetRecordStateAsync(OrderId);
        Assert.NotNull(record);
        Assert.Equal(1, record!.Version);
        Assert.Equal("draft", ReadBusinessStatus(record.DataJson));
        Assert.Equal(0, await Database.CountExecutionAsync());
        Assert.Equal(0, await Database.CountIdempotencyAsync());
        Assert.Equal(0, await Database.CountAuditAsync());
        Assert.Equal(0, await Database.CountOutboxAsync());
    }

    [PostgresFact]
    public async Task B1_07_SameKeySameInput_ReplaysAndProducesSingleEffect()
    {
        const string key = "idempotent-key-1";
        var body = BuildExecuteBody(OrderId, key, inputJson: """{ "confirm": true, "note": "first" }""");

        Guid firstExecutionId;
        Guid firstAuditId;
        using (var first = await ExecuteOperationAsync(SubmitOperationId, body))
        {
            Assert.Equal(200, (int)first.StatusCode);
            var json = await ReadJsonAsync(first);
            Assert.Equal("Succeeded", json.GetProperty("status").GetString());
            Assert.False(json.GetProperty("idempotency_replayed").GetBoolean());
            firstExecutionId = json.GetProperty("execution_id").GetGuid();
            firstAuditId = json.GetProperty("audit_id").GetGuid();

            var output = json.GetProperty("output");
            Assert.Equal(OrderId, output.GetProperty("record_id").GetGuid());
            Assert.Equal(2, output.GetProperty("version").GetInt32());
            Assert.Equal("submitted", output.GetProperty("data").GetProperty("business_status").GetString());

            var events = json.GetProperty("events");
            Assert.Equal(1, events.GetArrayLength());
            Assert.Equal("sales_order.submitted", events[0].GetProperty("event_type").GetString());
            Assert.Equal(OrderId, events[0].GetProperty("payload").GetProperty("record_id").GetGuid());
            Assert.Equal(2, events[0].GetProperty("payload").GetProperty("version").GetInt32());
        }

        var record = await Database.GetRecordStateAsync(OrderId);
        Assert.NotNull(record);
        Assert.Equal(2, record!.Version);
        Assert.Equal("submitted", ReadBusinessStatus(record.DataJson));
        Assert.Equal(1, await Database.CountExecutionAsync());
        Assert.Equal(1, await Database.CountIdempotencyAsync());
        Assert.Equal(1, await Database.CountAuditAsync());
        Assert.Equal(1, await Database.CountOutboxAsync());

        var execution = Assert.Single(await Database.ListExecutionsAsync());
        Assert.Equal("Succeeded", execution.Status);
        Assert.Equal(OperatorId, execution.PrincipalId);
        Assert.Equal(DepartmentId, execution.ActiveDepartmentId);
        Assert.Equal("sales_order", execution.TargetEntityId);
        Assert.Equal(OrderId, execution.TargetRecordId);
        Assert.Equal(64, execution.InputHash.Length);
        using (var ruleVersions = JsonDocument.Parse(execution.RuleVersionsJson))
        {
            Assert.Equal(JsonValueKind.Array, ruleVersions.RootElement.ValueKind);
            Assert.Equal("status_not_cancelled", ruleVersions.RootElement[0].GetProperty("rule_id").GetString());
            Assert.Equal(1, ruleVersions.RootElement[0].GetProperty("version").GetInt32());
        }

        var audit = Assert.Single(await Database.ListAuditsAsync());
        Assert.Equal(firstAuditId, audit.Id);
        Assert.Equal(firstExecutionId, audit.ExecutionId);
        Assert.Equal(OperatorId, audit.PrincipalId);
        Assert.Equal(DepartmentId, audit.ActiveDepartmentId);
        Assert.Equal("Succeeded", audit.Result);
        Assert.Equal("sales_order", audit.TargetEntityId);
        Assert.Equal(OrderId, audit.TargetRecordId);
        Assert.Equal(64, audit.InputHash.Length);
        Assert.Contains("status_not_cancelled", audit.RuleVersionsJson);
        using (var payload = JsonDocument.Parse(audit.PayloadJson))
        {
            var root = payload.RootElement;
            Assert.True(root.GetProperty("input").GetProperty("confirm").GetBoolean());
            var after = root.GetProperty("record").GetProperty("after");
            Assert.Equal("***", after.GetProperty("customer_id").GetString());
            Assert.Equal("***", after.GetProperty("total_amount").GetString());
            Assert.Equal("submitted", after.GetProperty("business_status").GetString());
        }

        var outbox = Assert.Single(await Database.ListOutboxAsync());
        Assert.Equal("sales_order.submitted", outbox.EventType);
        Assert.Equal("sales_order", outbox.AggregateType);
        Assert.Equal(OrderId, outbox.AggregateId);
        Assert.Equal("pending", outbox.Status);
        Assert.Equal(firstExecutionId, outbox.ExecutionId);

        // Second submission with the same key and same input replays the stored result.
        using (var second = await ExecuteOperationAsync(SubmitOperationId, body))
        {
            Assert.Equal(200, (int)second.StatusCode);
            var json = await ReadJsonAsync(second);
            Assert.Equal("Succeeded", json.GetProperty("status").GetString());
            Assert.True(json.GetProperty("idempotency_replayed").GetBoolean());
            Assert.Equal(firstExecutionId, json.GetProperty("execution_id").GetGuid());
            Assert.Equal(firstAuditId, json.GetProperty("audit_id").GetGuid());
            Assert.Equal(2, json.GetProperty("output").GetProperty("version").GetInt32());
            Assert.Equal(1, json.GetProperty("events").GetArrayLength());
        }

        Assert.Equal(1, await Database.CountExecutionAsync());
        Assert.Equal(1, await Database.CountIdempotencyAsync());
        Assert.Equal(1, await Database.CountAuditAsync());
        Assert.Equal(1, await Database.CountOutboxAsync());
        var finalRecord = await Database.GetRecordStateAsync(OrderId);
        Assert.Equal(2, finalRecord!.Version);
    }

    [PostgresFact]
    public async Task B1_08_SameKeyDifferentInput_Returns409Conflict()
    {
        const string key = "idempotent-key-conflict";
        using (var first = await ExecuteOperationAsync(
                   SubmitOperationId,
                   BuildExecuteBody(OrderId, key, inputJson: """{ "confirm": true, "note": "one" }""")))
        {
            Assert.Equal(200, (int)first.StatusCode);
            Assert.Equal("Succeeded", (await ReadJsonAsync(first)).GetProperty("status").GetString());
        }

        using (var second = await ExecuteOperationAsync(
                   SubmitOperationId,
                   BuildExecuteBody(OrderId, key, inputJson: """{ "confirm": true, "note": "two" }""")))
        {
            await AssertErrorAsync(second, 409, "OPERATION_IDEMPOTENCY_CONFLICT");
        }

        Assert.Equal(1, await Database.CountExecutionAsync());
        Assert.Equal(1, await Database.CountIdempotencyAsync());
        Assert.Equal(1, await Database.CountAuditAsync());
        Assert.Equal(1, await Database.CountOutboxAsync());
        var record = await Database.GetRecordStateAsync(OrderId);
        Assert.Equal(2, record!.Version);
        Assert.Equal("submitted", ReadBusinessStatus(record.DataJson));
    }

    [PostgresFact]
    public async Task B1_09_ConcurrentSameIdempotencyKey_OnlyOneExecutes()
    {
        const string key = "idempotent-key-concurrent";
        var body = BuildExecuteBody(OrderId, key, inputJson: """{ "confirm": true }""");

        var tasks = Enumerable.Range(0, 20)
            .Select(_ => ExecuteOperationAsync(SubmitOperationId, body))
            .ToArray();
        var responses = await Task.WhenAll(tasks);

        var executionIds = new HashSet<Guid>();
        var nonReplayed = 0;
        foreach (var response in responses)
        {
            using (response)
            {
                Assert.Equal(200, (int)response.StatusCode);
                var json = await ReadJsonAsync(response);
                var status = json.GetProperty("status").GetString();
                Assert.Contains(status, new[] { "Succeeded", "InProgress" });
                if (status == "Succeeded")
                {
                    executionIds.Add(json.GetProperty("execution_id").GetGuid());
                }

                if (!json.GetProperty("idempotency_replayed").GetBoolean())
                {
                    nonReplayed++;
                }
            }
        }

        Assert.Single(executionIds);
        Assert.Equal(1, nonReplayed);

        var executions = await Database.ListExecutionsAsync();
        var execution = Assert.Single(executions);
        Assert.Equal("Succeeded", execution.Status);
        Assert.Equal(1, await Database.CountIdempotencyAsync());
        Assert.Equal("Completed", Assert.Single(await Database.ListIdempotencyStatusesAsync()));
        Assert.Equal(1, await Database.CountAuditAsync());
        Assert.Equal(1, await Database.CountOutboxAsync());

        var record = await Database.GetRecordStateAsync(OrderId);
        Assert.Equal(2, record!.Version);
        Assert.Equal("submitted", ReadBusinessStatus(record.DataJson));
    }

    [PostgresFact]
    public async Task RuleBudgetExceeded_Returns422AndRollsBack()
    {
        var definition = CreateBaseSubmitDefinition("budget_operation");
        definition["idempotency_policy"] = new JsonObject { ["required"] = false };
        definition["concurrency_policy"] = new JsonObject { ["mode"] = "none" };
        definition["preconditions"] = new JsonArray();
        definition["invariants"] = new JsonArray();
        definition["rules"] = new JsonArray
        {
            new JsonObject
            {
                ["rule_id"] = "huge_expression",
                ["version"] = 1,
                ["phase"] = "validation",
                ["expression"] = new JsonObject
                {
                    ["kind"] = "binary",
                    ["op"] = "eq",
                    ["left"] = BuildSumTree(9),
                    ["right"] = new JsonObject { ["kind"] = "literal", ["value"] = 0 }
                }
            }
        };

        await RegisterAndPublishAsync("budget_operation", definition.ToJsonString());

        using var response = await ExecuteOperationAsync(
            "budget_operation",
            BuildExecuteBody(OrderId, idempotencyKey: null, expectedVersion: null));
        await AssertErrorAsync(response, 422, "OPERATION_RULE_BUDGET_EXCEEDED");

        var record = await Database.GetRecordStateAsync(OrderId);
        Assert.Equal(1, record!.Version);
        Assert.Equal("draft", ReadBusinessStatus(record.DataJson));
        Assert.Equal(0, await Database.CountExecutionAsync());
        Assert.Equal(0, await Database.CountAuditAsync());
        Assert.Equal(0, await Database.CountOutboxAsync());
    }

    private static JsonNode BuildSumTree(int depth)
    {
        if (depth == 0)
        {
            return new JsonObject { ["kind"] = "literal", ["value"] = 1 };
        }

        return new JsonObject
        {
            ["kind"] = "binary",
            ["op"] = "add",
            ["left"] = BuildSumTree(depth - 1),
            ["right"] = BuildSumTree(depth - 1)
        };
    }

    private static string ReadBusinessStatus(string dataJson)
    {
        using var document = JsonDocument.Parse(dataJson);
        return document.RootElement.GetProperty("business_status").GetString() ?? string.Empty;
    }
}
