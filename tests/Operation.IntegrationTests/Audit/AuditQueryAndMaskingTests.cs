using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using LowCodePlatform.Operation.Application.Abstractions;
using LowCodePlatform.Operation.Infrastructure.Persistence;
using LowCodePlatform.Operation.IntegrationTests.Acceptance;
using LowCodePlatform.Operation.IntegrationTests.Support;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace LowCodePlatform.Operation.IntegrationTests.Audit;

public sealed class AuditQueryAndMaskingTests : OperationApiTestBase
{
    [PostgresFact]
    public async Task B2_05_SensitiveFieldsMaskedRecursivelyAndRawValuesNeverPersisted()
    {
        var definition = CreateBaseSubmitDefinition("sensitive_operation");
        definition["input_schema"] = new JsonObject
        {
            ["type"] = "object",
            ["additionalProperties"] = false,
            ["required"] = new JsonArray("confirm"),
            ["properties"] = new JsonObject
            {
                ["confirm"] = new JsonObject { ["type"] = "boolean" },
                ["secret"] = new JsonObject { ["type"] = "string" },
                ["nested"] = new JsonObject { ["type"] = "object" },
                ["items"] = new JsonObject { ["type"] = "array" }
            }
        };
        definition["audit_policy"] = new JsonObject
        {
            ["strong"] = true,
            ["sensitive_fields"] = new JsonArray("customer_id", "total_amount", "secret")
        };
        await RegisterAndPublishAsync("sensitive_operation", definition.ToJsonString());

        const string input = """
            {
              "confirm": true,
              "secret": "raw-secret-123",
              "nested": { "secret": "nested-secret-456", "public": "ok" },
              "items": [ { "secret": "array-secret-789" } ]
            }
            """;
        using (var response = await ExecuteOperationAsync(
                   "sensitive_operation",
                   BuildExecuteBody(OrderId, "sensitive-key", inputJson: input)))
        {
            Assert.Equal(200, (int)response.StatusCode);
            Assert.Equal("Succeeded", (await ReadJsonAsync(response)).GetProperty("status").GetString());
        }

        var audit = Assert.Single(await Database.ListAuditsAsync());
        Assert.DoesNotContain("raw-secret-123", audit.PayloadJson, StringComparison.Ordinal);
        Assert.DoesNotContain("nested-secret-456", audit.PayloadJson, StringComparison.Ordinal);
        Assert.DoesNotContain("array-secret-789", audit.PayloadJson, StringComparison.Ordinal);
        Assert.DoesNotContain(CustomerId.ToString("D"), audit.PayloadJson, StringComparison.Ordinal);
        Assert.DoesNotContain("100.00", audit.PayloadJson, StringComparison.Ordinal);

        using (var payload = JsonDocument.Parse(audit.PayloadJson))
        {
            var root = payload.RootElement;
            var inputElement = root.GetProperty("input");
            Assert.Equal("***", inputElement.GetProperty("secret").GetString());
            Assert.Equal("***", inputElement.GetProperty("nested").GetProperty("secret").GetString());
            Assert.Equal("ok", inputElement.GetProperty("nested").GetProperty("public").GetString());
            Assert.Equal("***", inputElement.GetProperty("items")[0].GetProperty("secret").GetString());

            var after = root.GetProperty("record").GetProperty("after");
            Assert.Equal("***", after.GetProperty("customer_id").GetString());
            Assert.Equal("***", after.GetProperty("total_amount").GetString());
            Assert.Equal("submitted", after.GetProperty("business_status").GetString());

            var outputData = root.GetProperty("output").GetProperty("data");
            Assert.Equal("***", outputData.GetProperty("customer_id").GetString());
            Assert.Equal("***", outputData.GetProperty("total_amount").GetString());
        }

        // Business data itself is not masked; only the audit payload is redacted.
        var record = await Database.GetRecordStateAsync(OrderId);
        Assert.Contains(CustomerId.ToString("D"), record!.DataJson, StringComparison.Ordinal);
        Assert.Contains("100.00", record.DataJson, StringComparison.Ordinal);
    }

    [PostgresFact]
    public async Task B2_05_AuditQueryStoreAndApi_FilterAndPaginate()
    {
        Guid execution1;
        using (var response = await ExecuteOperationAsync(
                   SubmitOperationId,
                   BuildExecuteBody(OrderId, "audit-query-key-1")))
        {
            Assert.Equal(200, (int)response.StatusCode);
            execution1 = (await ReadJsonAsync(response)).GetProperty("execution_id").GetGuid();
        }

        var secondOrderId = await CreateOrderAsync("SO-AUDIT-002", "draft");
        Guid execution2;
        using (var response = await ExecuteOperationAsync(
                   SubmitOperationId,
                   BuildExecuteBody(secondOrderId, "audit-query-key-2"),
                   RuntimeWriterApiKey))
        {
            Assert.Equal(200, (int)response.StatusCode);
            execution2 = (await ReadJsonAsync(response)).GetProperty("execution_id").GetGuid();
        }

        var store = new PostgresOperationAuditStore(Database.ConnectionString);

        var allPage = await store.QueryAsync(new OperationAuditQuery
        {
            ApplicationCode = SalesDemoApplication,
            Limit = 10
        });
        Assert.Equal(2, allPage.Items.Count);
        Assert.False(allPage.HasMore);

        var firstPage = await store.QueryAsync(new OperationAuditQuery
        {
            ApplicationCode = SalesDemoApplication,
            Limit = 1,
            Offset = 0
        });
        Assert.Single(firstPage.Items);
        Assert.True(firstPage.HasMore);

        var secondPage = await store.QueryAsync(new OperationAuditQuery
        {
            ApplicationCode = SalesDemoApplication,
            Limit = 1,
            Offset = 1
        });
        Assert.Single(secondPage.Items);
        Assert.False(secondPage.HasMore);
        Assert.NotEqual(firstPage.Items[0].Id, secondPage.Items[0].Id);

        var byExecution = await store.QueryAsync(new OperationAuditQuery { ExecutionId = execution1 });
        var executionAudit = Assert.Single(byExecution.Items);
        Assert.Equal(execution1, executionAudit.ExecutionId);
        Assert.Equal(ApplicationId, executionAudit.ApplicationId);
        Assert.Equal(SubmitOperationId, executionAudit.OperationId);
        Assert.Equal(1, executionAudit.OperationVersion);
        Assert.Equal(OperatorId, executionAudit.PrincipalId);
        Assert.Equal(DepartmentId, executionAudit.ActiveDepartmentId);
        Assert.Equal("sales_order", executionAudit.TargetEntityId);
        Assert.Equal(OrderId, executionAudit.TargetRecordId);
        Assert.Equal("sales_order.submit", executionAudit.Action);
        Assert.Equal("Succeeded", executionAudit.Result);
        Assert.False(string.IsNullOrWhiteSpace(executionAudit.CorrelationId));
        Assert.Equal(64, executionAudit.InputHash.Length);
        Assert.Equal(JsonValueKind.Array, executionAudit.RuleVersions.ValueKind);
        Assert.Contains("status_not_cancelled", executionAudit.RuleVersions.GetRawText(), StringComparison.Ordinal);
        Assert.Equal(JsonValueKind.Object, executionAudit.Payload.ValueKind);

        var byTargetRecord = await store.QueryAsync(new OperationAuditQuery { TargetRecordId = OrderId });
        Assert.Equal(execution1, Assert.Single(byTargetRecord.Items).ExecutionId);

        var byTargetEntity = await store.QueryAsync(new OperationAuditQuery { TargetEntityId = "sales_order" });
        Assert.Equal(2, byTargetEntity.Items.Count);

        var byPrincipal = await store.QueryAsync(new OperationAuditQuery { PrincipalId = RuntimeWriterId });
        Assert.Equal(execution2, Assert.Single(byPrincipal.Items).ExecutionId);

        var byApplicationId = await store.QueryAsync(new OperationAuditQuery { ApplicationId = ApplicationId });
        Assert.Equal(2, byApplicationId.Items.Count);

        var unknownApp = await store.QueryAsync(new OperationAuditQuery { ApplicationCode = "unknown_app" });
        Assert.Empty(unknownApp.Items);

        // HTTP query endpoint (authenticated management credential).
        using (var response = await SendAsync(
                   HttpMethod.Get,
                   $"/api/v1/management/operations/audit?application_code={SalesDemoApplication}&limit=1"))
        {
            Assert.Equal(200, (int)response.StatusCode);
            var body = await ReadJsonAsync(response);
            Assert.Equal(1, body.GetProperty("limit").GetInt32());
            Assert.Equal(0, body.GetProperty("offset").GetInt32());
            Assert.True(body.GetProperty("has_more").GetBoolean());
            var item = body.GetProperty("items")[0];
            Assert.Contains(item.GetProperty("execution_id").GetGuid(), new[] { execution1, execution2 });
            Assert.Equal(ApplicationId, item.GetProperty("application_id").GetGuid());
            Assert.Equal(SubmitOperationId, item.GetProperty("operation_id").GetString());
            Assert.Equal(1, item.GetProperty("operation_version").GetInt32());
            Assert.Equal(DepartmentId, item.GetProperty("active_department_id").GetGuid());
            Assert.Equal("sales_order", item.GetProperty("target_entity_id").GetString());
            Assert.Equal("sales_order.submit", item.GetProperty("action").GetString());
            Assert.Equal("Succeeded", item.GetProperty("result").GetString());
            Assert.False(string.IsNullOrWhiteSpace(item.GetProperty("correlation_id").GetString()));
            Assert.Equal(64, item.GetProperty("input_hash").GetString()!.Length);
            Assert.Equal(JsonValueKind.Array, item.GetProperty("rule_versions").ValueKind);
            Assert.Equal(JsonValueKind.Object, item.GetProperty("payload").ValueKind);
            Assert.Equal(JsonValueKind.String, item.GetProperty("occurred_at").ValueKind);
        }

        using (var response = await SendAsync(
                   HttpMethod.Get,
                   $"/api/v1/management/operations/audit?execution_id={execution1:D}"))
        {
            Assert.Equal(200, (int)response.StatusCode);
            var body = await ReadJsonAsync(response);
            var item = Assert.Single(body.GetProperty("items").EnumerateArray());
            Assert.Equal(execution1, item.GetProperty("execution_id").GetGuid());
            Assert.Equal(OperatorId, item.GetProperty("principal_id").GetGuid());
            Assert.Equal(OrderId, item.GetProperty("target_record_id").GetGuid());
            Assert.False(body.GetProperty("has_more").GetBoolean());
        }

        using (var response = await SendAsync(
                   HttpMethod.Get,
                   $"/api/v1/management/operations/audit?target_record_id={OrderId:D}&principal_id={OperatorId:D}"))
        {
            Assert.Equal(200, (int)response.StatusCode);
            var body = await ReadJsonAsync(response);
            Assert.Single(body.GetProperty("items").EnumerateArray());
        }

        using (var response = await SendAsync(
                   HttpMethod.Get,
                   $"/api/v1/management/operations/audit?application_code={SalesDemoApplication}&limit=10&offset=1",
                   OperatorApiKey))
        {
            Assert.Equal(200, (int)response.StatusCode);
            var body = await ReadJsonAsync(response);
            Assert.Single(body.GetProperty("items").EnumerateArray());
            Assert.False(body.GetProperty("has_more").GetBoolean());
        }

        using (var response = await SendAsync(
                   HttpMethod.Get,
                   "/api/v1/management/operations/audit",
                   apiKey: null))
        {
            Assert.Equal(401, (int)response.StatusCode);
        }

        using (var response = await SendAsync(
                   HttpMethod.Get,
                   "/api/v1/management/operations/audit?execution_id=not-a-guid"))
        {
            await AssertErrorAsync(response, 400, "OPERATION_INPUT_INVALID");
        }

        using (var response = await SendAsync(
                   HttpMethod.Get,
                   "/api/v1/management/operations/audit?limit=0"))
        {
            await AssertErrorAsync(response, 400, "OPERATION_INPUT_INVALID");
        }
    }

    [PostgresFact]
    public async Task B2_08_StrongAuditFailureRollsBackBusinessTransaction()
    {
        await using var factory = CreateFactory(services =>
            services.AddSingleton<IOperationFaultInjector>(new ThrowingFaultInjector("audit")));
        using var client = factory.CreateClient();

        using var request = new HttpRequestMessage(
            HttpMethod.Post,
            $"/api/v1/runtime/applications/{SalesDemoApplication}/operations/{SubmitOperationId}/execute");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", OperatorApiKey);
        request.Content = new StringContent(
            BuildExecuteBody(OrderId, "strong-audit-fault-key"),
            Encoding.UTF8,
            "application/json");

        using var response = await client.SendAsync(request);
        Assert.Equal(500, (int)response.StatusCode);
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal("OPERATION_AUDIT_FAILED", document.RootElement.GetProperty("code").GetString());

        var record = await Database.GetRecordStateAsync(OrderId);
        Assert.NotNull(record);
        Assert.Equal(1, record!.Version);
        using (var data = JsonDocument.Parse(record.DataJson))
        {
            Assert.Equal("draft", data.RootElement.GetProperty("business_status").GetString());
        }

        Assert.Equal(0, await Database.CountExecutionAsync());
        Assert.Equal(0, await Database.CountIdempotencyAsync());
        Assert.Equal(0, await Database.CountAuditAsync());
        Assert.Equal(0, await Database.CountOutboxAsync());
    }
}
