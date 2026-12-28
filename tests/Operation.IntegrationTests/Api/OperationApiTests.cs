using System.Text.Json;
using LowCodePlatform.Operation.IntegrationTests.Support;
using Xunit;

namespace LowCodePlatform.Operation.IntegrationTests.Api;

public sealed class OperationApiTests : OperationApiTestBase
{
    [PostgresFact]
    public async Task Management_RegisterPublishGet_AndRejectDuplicatePublish()
    {
        var definition = BuildSubmitSalesOrderDefinition("api_roundtrip_operation");
        using (var register = await SendAsync(
                   HttpMethod.Post,
                   "/api/v1/management/operations",
                   $$"""{ "application_code": "{{SalesDemoApplication}}", "definition": {{definition}} }"""))
        {
            Assert.Equal(201, (int)register.StatusCode);
            var body = await ReadJsonAsync(register);
            Assert.Equal("api_roundtrip_operation", body.GetProperty("operation_id").GetString());
            Assert.Equal(1, body.GetProperty("version").GetInt32());
            Assert.Equal("draft", body.GetProperty("status").GetString());
            Assert.StartsWith("sha256:", body.GetProperty("content_hash").GetString());
        }

        using (var getDraft = await SendAsync(
                   HttpMethod.Get,
                   $"/api/v1/management/operations/{SalesDemoApplication}/api_roundtrip_operation"))
        {
            await AssertErrorAsync(getDraft, 404, "OPERATION_NOT_FOUND");
        }

        using (var publish = await SendAsync(
                   HttpMethod.Post,
                   $"/api/v1/management/operations/{SalesDemoApplication}/api_roundtrip_operation/publish"))
        {
            Assert.Equal(200, (int)publish.StatusCode);
            var body = await ReadJsonAsync(publish);
            Assert.Equal("published", body.GetProperty("status").GetString());
            Assert.Equal(JsonValueKind.String, body.GetProperty("published_at").ValueKind);
        }

        using (var publishAgain = await SendAsync(
                   HttpMethod.Post,
                   $"/api/v1/management/operations/{SalesDemoApplication}/api_roundtrip_operation/publish"))
        {
            await AssertErrorAsync(publishAgain, 409, "OPERATION_STATE_TRANSITION_INVALID");
        }

        using (var getPublished = await SendAsync(
                   HttpMethod.Get,
                   $"/api/v1/management/operations/{SalesDemoApplication}/api_roundtrip_operation"))
        {
            Assert.Equal(200, (int)getPublished.StatusCode);
            var body = await ReadJsonAsync(getPublished);
            Assert.Equal("api_roundtrip_operation", body.GetProperty("operation_id").GetString());
            Assert.Equal("published", body.GetProperty("status").GetString());
            Assert.Equal(1, body.GetProperty("version").GetInt32());
        }

        using (var getMissing = await SendAsync(
                   HttpMethod.Get,
                   $"/api/v1/management/operations/{SalesDemoApplication}/does_not_exist"))
        {
            await AssertErrorAsync(getMissing, 404, "OPERATION_NOT_FOUND");
        }
    }

    [PostgresFact]
    public async Task RuntimeExecute_WithAdminKey_Returns403()
    {
        using var response = await ExecuteOperationAsync(
            SubmitOperationId,
            BuildExecuteBody(OrderId, "admin-key-key"),
            DefaultApiKey);
        await AssertErrorAsync(response, 403, "AUTH_BOOTSTRAP_CREDENTIAL_FORBIDDEN");
    }

    [PostgresFact]
    public async Task RuntimeExecute_Unauthenticated_Returns401()
    {
        using var response = await ExecuteOperationAsync(
            SubmitOperationId,
            BuildExecuteBody(OrderId, "unauthenticated-key"),
            apiKey: null);
        Assert.Equal(401, (int)response.StatusCode);
    }

    [PostgresFact]
    public async Task RuntimeExecute_MissingIdempotencyKey_Returns400()
    {
        using var response = await ExecuteOperationAsync(
            SubmitOperationId,
            BuildExecuteBody(OrderId, idempotencyKey: null));
        await AssertErrorAsync(response, 400, "OPERATION_INPUT_INVALID");

        Assert.Equal(0, await Database.CountExecutionAsync());
        Assert.Equal(0, await Database.CountAuditAsync());
        Assert.Equal(0, await Database.CountOutboxAsync());
    }

    [PostgresFact]
    public async Task RuntimeExecute_UsingIfMatchHeader_WorksAsExpectedVersion()
    {
        using var response = await ExecuteOperationAsync(
            SubmitOperationId,
            BuildExecuteBody(OrderId, "if-match-key", expectedVersion: null),
            configure: request => request.Headers.TryAddWithoutValidation("If-Match", "\"1\""));
        Assert.Equal(200, (int)response.StatusCode);
        var body = await ReadJsonAsync(response);
        Assert.Equal("Succeeded", body.GetProperty("status").GetString());
        Assert.Equal(2, body.GetProperty("output").GetProperty("version").GetInt32());
    }
}
