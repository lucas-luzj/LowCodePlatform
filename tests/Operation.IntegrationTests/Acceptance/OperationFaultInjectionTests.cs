using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using LowCodePlatform.Operation.Application.Abstractions;
using LowCodePlatform.Operation.IntegrationTests.Support;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace LowCodePlatform.Operation.IntegrationTests.Acceptance;

internal sealed class ThrowingFaultInjector : IOperationFaultInjector
{
    private readonly string _hook;

    public ThrowingFaultInjector(string hook)
    {
        _hook = hook;
    }

    public Task BeforeAuditAsync(OperationFaultContext context, CancellationToken cancellationToken = default) =>
        ThrowIf("audit");

    public Task BeforeOutboxAsync(OperationFaultContext context, CancellationToken cancellationToken = default) =>
        ThrowIf("outbox");

    public Task BeforeCommitAsync(OperationFaultContext context, CancellationToken cancellationToken = default) =>
        ThrowIf("commit");

    private Task ThrowIf(string hook)
    {
        if (string.Equals(_hook, hook, StringComparison.Ordinal))
        {
            throw new InvalidOperationException($"Injected fault at '{hook}'.");
        }

        return Task.CompletedTask;
    }
}

public sealed class OperationFaultInjectionTests : OperationApiTestBase
{
    [PostgresTheory]
    [InlineData("audit", 500, "OPERATION_AUDIT_FAILED")]
    [InlineData("outbox", 500, "OPERATION_OUTBOX_FAILED")]
    [InlineData("commit", 500, "OPERATION_FAILED")]
    public async Task B1_10_FaultInjection_RollsBackAllWrites(string hook, int expectedStatus, string expectedCode)
    {
        await using var factory = CreateFactory(services =>
            services.AddSingleton<IOperationFaultInjector>(new ThrowingFaultInjector(hook)));
        using var client = factory.CreateClient();

        using var request = new HttpRequestMessage(
            HttpMethod.Post,
            $"/api/v1/runtime/applications/{SalesDemoApplication}/operations/{SubmitOperationId}/execute");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", OperatorApiKey);
        request.Content = new StringContent(
            BuildExecuteBody(OrderId, $"fault-{hook}-key"),
            Encoding.UTF8,
            "application/json");

        using var response = await client.SendAsync(request);
        Assert.Equal(expectedStatus, (int)response.StatusCode);
        var text = await response.Content.ReadAsStringAsync();
        using var document = JsonDocument.Parse(text);
        Assert.Equal(expectedCode, document.RootElement.GetProperty("code").GetString());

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
