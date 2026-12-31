using System.Text.Json;
using LowCodePlatform.Operation.IntegrationTests.Support;
using Xunit;

namespace LowCodePlatform.Operation.IntegrationTests.Security;

/// <summary>
/// AUD-003 regression tests (real PostgreSQL): a rejected state transition must never expose the
/// current (or target) field value in the API result, the persisted execution record or the audit
/// payload's result message, including on idempotency replay of historical rejected executions.
/// </summary>
public sealed class OperationStateTransitionMessageSecurityTests : OperationApiTestBase
{
    private const string ExpectedField = "business_status";
    private const string ExpectedMessage = "State transition is not allowed for field 'business_status'.";
    private const string ExpectedReplayMessage = "State transition is not allowed.";

    [PostgresFact]
    public async Task RejectedTransition_Response_Execution_Audit_DoNotLeakCurrentValue()
    {
        var orderId = await CreateOrderAsync("SO-ST-001", "approved");

        using var response = await ExecuteOperationAsync(
            SubmitOperationId,
            BuildExecuteBody(orderId, "st-leak-1", expectedVersion: 1));

        Assert.Equal(200, (int)response.StatusCode);
        var raw = await response.Content.ReadAsStringAsync();
        var body = await ReadJsonAsync(response);
        Assert.Equal("Rejected", body.GetProperty("status").GetString());
        var error = body.GetProperty("error");
        Assert.Equal("OPERATION_STATE_TRANSITION_INVALID", error.GetProperty("code").GetString());
        Assert.Equal(ExpectedMessage, error.GetProperty("message").GetString());
        Assert.DoesNotContain("approved", raw, StringComparison.Ordinal);
        Assert.DoesNotContain("<missing>", raw, StringComparison.Ordinal);
        Assert.False(body.TryGetProperty("stackTrace", out _));

        var execution = Assert.Single(await Database.ListExecutionsAsync());
        Assert.Equal("OPERATION_STATE_TRANSITION_INVALID", execution.ResultCode);
        Assert.Equal(ExpectedMessage, execution.ResultMessage);
        Assert.DoesNotContain("approved", execution.ResultMessage!, StringComparison.Ordinal);

        var audit = Assert.Single(await Database.ListAuditsAsync());
        using var payload = JsonDocument.Parse(audit.PayloadJson);
        Assert.Equal("OPERATION_STATE_TRANSITION_INVALID", payload.RootElement.GetProperty("result_code").GetString());
        Assert.Equal(ExpectedMessage, payload.RootElement.GetProperty("result_message").GetString());
        Assert.DoesNotContain("approved", payload.RootElement.GetProperty("result_message").GetString()!, StringComparison.Ordinal);

        // Replay of the rejected execution returns the canonical message, never the stored value.
        using var replay = await ExecuteOperationAsync(
            SubmitOperationId,
            BuildExecuteBody(orderId, "st-leak-1", expectedVersion: 1));
        Assert.Equal(200, (int)replay.StatusCode);
        var replayRaw = await replay.Content.ReadAsStringAsync();
        var replayBody = await ReadJsonAsync(replay);
        Assert.Equal("Rejected", replayBody.GetProperty("status").GetString());
        Assert.True(replayBody.GetProperty("idempotency_replayed").GetBoolean());
        Assert.Equal("OPERATION_STATE_TRANSITION_INVALID", replayBody.GetProperty("error").GetProperty("code").GetString());
        Assert.Equal(ExpectedReplayMessage, replayBody.GetProperty("error").GetProperty("message").GetString());
        Assert.DoesNotContain("approved", replayRaw, StringComparison.Ordinal);
    }

    [PostgresFact]
    public async Task RejectedTransition_Replay_HistoricalLegacyMessage_IsSanitized()
    {
        const string legacyMessage =
            "State transition for field 'business_status' from 'approved' is not allowed.";
        var orderId = await CreateOrderAsync("SO-ST-LEGACY-001", "approved");

        using (var first = await ExecuteOperationAsync(
                   SubmitOperationId,
                   BuildExecuteBody(orderId, "st-legacy-1", expectedVersion: 1)))
        {
            Assert.Equal(200, (int)first.StatusCode);
            var body = await ReadJsonAsync(first);
            Assert.Equal("Rejected", body.GetProperty("status").GetString());
        }

        // Simulate a historical execution row persisted before the fix: its stored message still
        // contains the current field value.
        var legacySqlLiteral = legacyMessage.Replace("'", "''", StringComparison.Ordinal);
        await Database.ExecuteSqlAsync(
            $"UPDATE operation.execution SET result_message = '{legacySqlLiteral}' WHERE status = 'Rejected'");

        using var replay = await ExecuteOperationAsync(
            SubmitOperationId,
            BuildExecuteBody(orderId, "st-legacy-1", expectedVersion: 1));
        Assert.Equal(200, (int)replay.StatusCode);
        var replayRaw = await replay.Content.ReadAsStringAsync();
        var replayBody = await ReadJsonAsync(replay);
        Assert.Equal("Rejected", replayBody.GetProperty("status").GetString());
        Assert.True(replayBody.GetProperty("idempotency_replayed").GetBoolean());
        Assert.Equal("OPERATION_STATE_TRANSITION_INVALID", replayBody.GetProperty("error").GetProperty("code").GetString());
        Assert.Equal(ExpectedReplayMessage, replayBody.GetProperty("error").GetProperty("message").GetString());
        Assert.DoesNotContain("approved", replayRaw, StringComparison.Ordinal);
    }

    [PostgresFact]
    public async Task RejectedTransition_NumericCurrentValue_DoesNotLeakOrEmitMissingMarker()
    {
        var orderId = await CreateOrderAsync("SO-ST-NUM-001", "draft");
        await SetRawBusinessStatusAsync(orderId, "12345");

        using var response = await ExecuteOperationAsync(
            SubmitOperationId,
            BuildExecuteBody(orderId, "st-number-1", expectedVersion: 1));

        Assert.Equal(200, (int)response.StatusCode);
        var raw = await response.Content.ReadAsStringAsync();
        var body = await ReadJsonAsync(response);
        Assert.Equal("Rejected", body.GetProperty("status").GetString());
        Assert.Equal(ExpectedMessage, body.GetProperty("error").GetProperty("message").GetString());
        Assert.DoesNotContain("12345", raw, StringComparison.Ordinal);
        Assert.DoesNotContain("<missing>", raw, StringComparison.Ordinal);

        var execution = Assert.Single(await Database.ListExecutionsAsync());
        Assert.Equal(ExpectedMessage, execution.ResultMessage);
        Assert.DoesNotContain("12345", execution.ResultMessage!, StringComparison.Ordinal);

        var audit = Assert.Single(await Database.ListAuditsAsync());
        using var payload = JsonDocument.Parse(audit.PayloadJson);
        var resultMessage = payload.RootElement.GetProperty("result_message").GetString()!;
        Assert.Equal(ExpectedMessage, resultMessage);
        Assert.DoesNotContain("12345", resultMessage, StringComparison.Ordinal);
    }

    [PostgresFact]
    public async Task RejectedTransition_SensitiveIdentifierCurrentValue_DoesNotLeak()
    {
        const string identifier = "TOKEN-9f3a-7c2e";
        var orderId = await CreateOrderAsync("SO-ST-ID-001", "draft");
        await SetRawBusinessStatusAsync(orderId, $"\"{identifier}\"");

        using var response = await ExecuteOperationAsync(
            SubmitOperationId,
            BuildExecuteBody(orderId, "st-identifier-1", expectedVersion: 1));

        Assert.Equal(200, (int)response.StatusCode);
        var raw = await response.Content.ReadAsStringAsync();
        var body = await ReadJsonAsync(response);
        Assert.Equal("Rejected", body.GetProperty("status").GetString());
        Assert.Equal(ExpectedMessage, body.GetProperty("error").GetProperty("message").GetString());
        Assert.DoesNotContain(identifier, raw, StringComparison.Ordinal);

        var execution = Assert.Single(await Database.ListExecutionsAsync());
        Assert.Equal(ExpectedMessage, execution.ResultMessage);
        Assert.DoesNotContain(identifier, execution.ResultMessage!, StringComparison.Ordinal);

        var audit = Assert.Single(await Database.ListAuditsAsync());
        using var payload = JsonDocument.Parse(audit.PayloadJson);
        var resultMessage = payload.RootElement.GetProperty("result_message").GetString()!;
        Assert.Equal(ExpectedMessage, resultMessage);
        Assert.DoesNotContain(identifier, resultMessage, StringComparison.Ordinal);
    }

    [PostgresFact]
    public async Task RejectedTransition_TargetInputValue_DoesNotLeak()
    {
        const string targetSentinel = "TARGET-INPUT-SENTINEL-5d1b";
        var orderId = await CreateOrderAsync("SO-ST-INPUT-001", "approved");

        using var response = await ExecuteOperationAsync(
            SubmitOperationId,
            BuildExecuteBody(
                orderId,
                "st-target-input-1",
                expectedVersion: 1,
                inputJson: $$"""{ "confirm": true, "note": "{{targetSentinel}}" }"""));

        Assert.Equal(200, (int)response.StatusCode);
        var raw = await response.Content.ReadAsStringAsync();
        var body = await ReadJsonAsync(response);
        Assert.Equal("Rejected", body.GetProperty("status").GetString());
        Assert.Equal(ExpectedMessage, body.GetProperty("error").GetProperty("message").GetString());
        Assert.DoesNotContain(targetSentinel, raw, StringComparison.Ordinal);
        Assert.DoesNotContain("approved", raw, StringComparison.Ordinal);

        var execution = Assert.Single(await Database.ListExecutionsAsync());
        Assert.Equal(ExpectedMessage, execution.ResultMessage);
        Assert.DoesNotContain(targetSentinel, execution.ResultMessage!, StringComparison.Ordinal);

        var audit = Assert.Single(await Database.ListAuditsAsync());
        using var payload = JsonDocument.Parse(audit.PayloadJson);
        var resultMessage = payload.RootElement.GetProperty("result_message").GetString()!;
        Assert.Equal(ExpectedMessage, resultMessage);
        Assert.DoesNotContain(targetSentinel, resultMessage, StringComparison.Ordinal);
    }

    [PostgresFact]
    public async Task AllowedTransition_StillSucceeds()
    {
        using var response = await ExecuteOperationAsync(
            SubmitOperationId,
            BuildExecuteBody(OrderId, "st-allowed-1", expectedVersion: 1));

        Assert.Equal(200, (int)response.StatusCode);
        var body = await ReadJsonAsync(response);
        Assert.Equal("Succeeded", body.GetProperty("status").GetString());
        Assert.Equal(
            "submitted",
            body.GetProperty("output").GetProperty("data").GetProperty("business_status").GetString());

        var record = await Database.GetRecordStateAsync(OrderId);
        Assert.NotNull(record);
        Assert.Equal(2, record!.Version);
        using (var document = JsonDocument.Parse(record.DataJson))
        {
            Assert.Equal("submitted", document.RootElement.GetProperty("business_status").GetString());
        }
    }

    private Task SetRawBusinessStatusAsync(Guid recordId, string jsonLiteral) =>
        Database.ExecuteSqlAsync(
            $"UPDATE business.business_record SET data = jsonb_set(data, '{{business_status}}', '{jsonLiteral}'::jsonb) WHERE id = '{recordId:D}'::uuid");
}
