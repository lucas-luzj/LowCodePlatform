using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using LowCodePlatform.Operation.Application.Abstractions;
using LowCodePlatform.Operation.IntegrationTests.Support;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace LowCodePlatform.Operation.IntegrationTests.Outbox;

internal sealed class FixedOutboxHandler : IOutboxDeliveryHandler
{
    private readonly OutboxDeliveryResult _result;

    public FixedOutboxHandler(OutboxDeliveryResult result)
    {
        _result = result;
    }

    public Task<OutboxDeliveryResult> DeliverAsync(OutboxEvent evt, CancellationToken cancellationToken = default) =>
        Task.FromResult(_result);
}

public sealed class OutboxManagementApiTests : OperationApiTestBase
{
    [PostgresFact]
    public async Task B2_06_ManagementOutboxEndpoints_DispatchAndList()
    {
        using (var execute = await ExecuteOperationAsync(
                   SubmitOperationId,
                   BuildExecuteBody(OrderId, "management-outbox-key")))
        {
            Assert.Equal(200, (int)execute.StatusCode);
            Assert.Equal("Succeeded", (await ReadJsonAsync(execute)).GetProperty("status").GetString());
        }

        var outboxRow = Assert.Single(await Database.ListOutboxAsync());

        using (var dispatch = await SendAsync(
                   HttpMethod.Post,
                   "/api/v1/management/outbox/dispatch?batch_size=50"))
        {
            Assert.Equal(200, (int)dispatch.StatusCode);
            var body = await ReadJsonAsync(dispatch);
            Assert.Equal(1, body.GetProperty("claimed").GetInt32());
            Assert.Equal(0, body.GetProperty("succeeded").GetInt32());
            Assert.Equal(1, body.GetProperty("failed").GetInt32());
            Assert.Equal(0, body.GetProperty("dead_lettered").GetInt32());
        }

        // The default composite router has no consumer registered for sales_order.submitted,
        // so the event stays retryable instead of being silently acknowledged.
        using (var list = await SendAsync(
                   HttpMethod.Get,
                   "/api/v1/management/outbox?status=failed&limit=10"))
        {
            Assert.Equal(200, (int)list.StatusCode);
            var body = await ReadJsonAsync(list);
            Assert.Equal(10, body.GetProperty("limit").GetInt32());
            var item = Assert.Single(body.GetProperty("items").EnumerateArray());
            Assert.Equal(outboxRow.Id, item.GetProperty("id").GetGuid());
            Assert.Equal("failed", item.GetProperty("status").GetString());
            Assert.Equal(1, item.GetProperty("attempt_count").GetInt32());
            Assert.Equal(5, item.GetProperty("max_attempts").GetInt32());
            Assert.Equal(JsonValueKind.Null, item.GetProperty("published_at").ValueKind);
            Assert.Equal(JsonValueKind.String, item.GetProperty("last_error").ValueKind);
            Assert.Equal(JsonValueKind.Null, item.GetProperty("lease_owner").ValueKind);
            Assert.Equal("sales_order.submitted", item.GetProperty("event_type").GetString());
            Assert.Equal("sales_order", item.GetProperty("aggregate_type").GetString());
            Assert.Equal(OrderId, item.GetProperty("aggregate_id").GetGuid());
            Assert.Equal(outboxRow.ExecutionId, item.GetProperty("execution_id").GetGuid());
            Assert.Equal(OrderId, item.GetProperty("payload").GetProperty("record_id").GetGuid());
        }

        using (var listAll = await SendAsync(HttpMethod.Get, "/api/v1/management/outbox"))
        {
            Assert.Equal(200, (int)listAll.StatusCode);
            Assert.Single((await ReadJsonAsync(listAll)).GetProperty("items").EnumerateArray());
        }

        using (var emptyStatus = await SendAsync(HttpMethod.Get, "/api/v1/management/outbox?status=dead_letter"))
        {
            Assert.Equal(200, (int)emptyStatus.StatusCode);
            Assert.Empty((await ReadJsonAsync(emptyStatus)).GetProperty("items").EnumerateArray());
        }

        using (var unauthenticatedList = await SendAsync(
                   HttpMethod.Get,
                   "/api/v1/management/outbox",
                   apiKey: null))
        {
            Assert.Equal(401, (int)unauthenticatedList.StatusCode);
        }

        using (var unauthenticatedDispatch = await SendAsync(
                   HttpMethod.Post,
                   "/api/v1/management/outbox/dispatch",
                   apiKey: null))
        {
            Assert.Equal(401, (int)unauthenticatedDispatch.StatusCode);
        }

        using (var invalidStatus = await SendAsync(HttpMethod.Get, "/api/v1/management/outbox?status=bogus"))
        {
            await AssertErrorAsync(invalidStatus, 400, "OPERATION_INPUT_INVALID");
        }

        using (var invalidBatch = await SendAsync(HttpMethod.Post, "/api/v1/management/outbox/dispatch?batch_size=0"))
        {
            await AssertErrorAsync(invalidBatch, 400, "OPERATION_INPUT_INVALID");
        }

        using (var secondDispatch = await SendAsync(HttpMethod.Post, "/api/v1/management/outbox/dispatch"))
        {
            Assert.Equal(200, (int)secondDispatch.StatusCode);
            var body = await ReadJsonAsync(secondDispatch);
            Assert.Equal(0, body.GetProperty("claimed").GetInt32());
        }
    }

    [PostgresFact]
    public async Task B2_12_DeadLetterEvent_IsRetrievableForManualHandlingViaApi()
    {
        await using var factory = CreateFactory(services =>
            services.AddSingleton<IOutboxDeliveryHandler>(
                new FixedOutboxHandler(OutboxDeliveryResult.NonRetryable("poison-event"))));
        using var client = factory.CreateClient();

        using (var executeResponse = await SendWithClientAsync(
                   client,
                   HttpMethod.Post,
                   $"/api/v1/runtime/applications/{SalesDemoApplication}/operations/{SubmitOperationId}/execute",
                   OperatorApiKey,
                   BuildExecuteBody(OrderId, "api-dead-letter-key")))
        {
            Assert.Equal(200, (int)executeResponse.StatusCode);
            Assert.Equal("Succeeded", (await ReadJsonAsync(executeResponse)).GetProperty("status").GetString());
        }

        using (var dispatch = await SendWithClientAsync(
                   client,
                   HttpMethod.Post,
                   "/api/v1/management/outbox/dispatch?batch_size=10&worker_id=api-worker",
                   DefaultApiKey))
        {
            Assert.Equal(200, (int)dispatch.StatusCode);
            var body = await ReadJsonAsync(dispatch);
            Assert.Equal(1, body.GetProperty("claimed").GetInt32());
            Assert.Equal(0, body.GetProperty("succeeded").GetInt32());
            Assert.Equal(0, body.GetProperty("failed").GetInt32());
            Assert.Equal(1, body.GetProperty("dead_lettered").GetInt32());
        }

        using (var list = await SendWithClientAsync(
                   client,
                   HttpMethod.Get,
                   "/api/v1/management/outbox?status=dead_letter&limit=10",
                   DefaultApiKey))
        {
            Assert.Equal(200, (int)list.StatusCode);
            var body = await ReadJsonAsync(list);
            var item = Assert.Single(body.GetProperty("items").EnumerateArray());
            Assert.Equal("dead_letter", item.GetProperty("status").GetString());
            Assert.Equal(1, item.GetProperty("attempt_count").GetInt32());
            Assert.Equal("poison-event", item.GetProperty("last_error").GetString());
            Assert.Equal(JsonValueKind.Null, item.GetProperty("published_at").ValueKind);
            Assert.Equal(JsonValueKind.Null, item.GetProperty("lease_owner").ValueKind);
        }

        using (var redispatch = await SendWithClientAsync(
                   client,
                   HttpMethod.Post,
                   "/api/v1/management/outbox/dispatch?batch_size=10",
                   DefaultApiKey))
        {
            Assert.Equal(200, (int)redispatch.StatusCode);
            var body = await ReadJsonAsync(redispatch);
            Assert.Equal(0, body.GetProperty("claimed").GetInt32());
            Assert.Equal(0, body.GetProperty("dead_lettered").GetInt32());
        }
    }

    private static Task<HttpResponseMessage> SendWithClientAsync(
        HttpClient client,
        HttpMethod method,
        string path,
        string? apiKey,
        string? json = null)
    {
        var request = new HttpRequestMessage(method, path);
        if (apiKey is not null)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);
        }

        if (json is not null)
        {
            request.Content = new StringContent(json, Encoding.UTF8, "application/json");
        }

        return client.SendAsync(request);
    }
}
