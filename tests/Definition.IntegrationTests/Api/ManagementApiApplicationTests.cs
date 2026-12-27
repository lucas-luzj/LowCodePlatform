using System.Net;
using System.Text.Json;
using LowCodePlatform.Definition.IntegrationTests.Repositories;
using Npgsql;
using Xunit;

namespace LowCodePlatform.Definition.IntegrationTests.Api;

public sealed class ManagementApiApplicationTests : ManagementApiTestBase
{
    [PostgresFact]
    public async Task CreateApplication_PersistsAndIgnoresClientCreatedBy()
    {
        var forgedOperator = Guid.Parse("99999999-9999-4999-8999-999999999999");
        var response = await SendAsync(
            HttpMethod.Post,
            "/api/v1/management/applications",
            $$"""
            {
              "application_code": "sales_demo",
              "display_name": "销售订单应用",
              "description": "演示应用",
              "created_by": "{{forgedOperator}}"
            }
            """);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.Equal(
            "/api/v1/management/applications/sales_demo",
            response.Headers.Location?.OriginalString);

        var created = await ReadJsonAsync(response);
        Assert.Equal("sales_demo", created.GetProperty("application_code").GetString());
        Assert.Equal("销售订单应用", created.GetProperty("display_name").GetString());
        Assert.Equal("演示应用", created.GetProperty("description").GetString());
        Assert.Equal("active", created.GetProperty("status").GetString());
        Assert.Equal(DefaultOperatorId, created.GetProperty("created_by").GetGuid());
        Assert.NotEqual(forgedOperator, created.GetProperty("created_by").GetGuid());
        Assert.Equal(JsonValueKind.Null, created.GetProperty("modified_by").ValueKind);

        var listResponse = await SendAsync(HttpMethod.Get, "/api/v1/management/applications", authenticated: false);
        Assert.Equal(HttpStatusCode.OK, listResponse.StatusCode);
        var list = await ReadJsonAsync(listResponse);
        Assert.Equal(1, list.GetArrayLength());
        Assert.Equal("sales_demo", list[0].GetProperty("application_code").GetString());

        var getResponse = await SendAsync(
            HttpMethod.Get,
            "/api/v1/management/applications/sales_demo",
            authenticated: false);
        Assert.Equal(HttpStatusCode.OK, getResponse.StatusCode);
        var fetched = await ReadJsonAsync(getResponse);
        Assert.Equal(created.GetProperty("id").GetGuid(), fetched.GetProperty("id").GetGuid());
    }

    [PostgresFact]
    public async Task CreateApplication_ForgedCreatedByAndModifiedBy_AreIgnoredAndServerOperatorPersisted()
    {
        var forgedCreatedBy = Guid.Parse("99999999-9999-4999-8999-999999999999");
        var forgedModifiedBy = Guid.Parse("88888888-8888-4888-8888-888888888888");
        var response = await SendAsync(
            HttpMethod.Post,
            "/api/v1/management/applications",
            $$"""
            {
              "application_code": "forged_audit_app",
              "display_name": "伪造审计应用",
              "created_by": "{{forgedCreatedBy}}",
              "modified_by": "{{forgedModifiedBy}}"
            }
            """);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var created = await ReadJsonAsync(response);
        Assert.Equal(DefaultOperatorId, created.GetProperty("created_by").GetGuid());
        Assert.NotEqual(forgedCreatedBy, created.GetProperty("created_by").GetGuid());
        Assert.Equal(JsonValueKind.Null, created.GetProperty("modified_by").ValueKind);

        await using var connection = await OpenConnectionAsync();
        await using var command = new NpgsqlCommand(
            """
            SELECT created_by, modified_by
            FROM definition.application
            WHERE application_code = @application_code
            """,
            connection);
        command.Parameters.AddWithValue("application_code", "forged_audit_app");
        await using var reader = await command.ExecuteReaderAsync();
        Assert.True(await reader.ReadAsync());
        Assert.Equal(DefaultOperatorId, reader.GetGuid(0));
        Assert.True(reader.IsDBNull(1));
    }

    [PostgresFact]
    public async Task CreateApplication_AcceptsHeaderApiKey()
    {
        var response = await SendAsync(
            HttpMethod.Post,
            "/api/v1/management/applications",
            """{ "application_code": "header_app", "display_name": "Header 应用" }""",
            bearer: false);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var created = await ReadJsonAsync(response);
        Assert.Equal(DefaultOperatorId, created.GetProperty("created_by").GetGuid());
    }

    [PostgresFact]
    public async Task CreateApplication_DuplicateCode_Returns409Conflict()
    {
        await CreateApplicationAsync("duplicate_app");

        var response = await SendAsync(
            HttpMethod.Post,
            "/api/v1/management/applications",
            """{ "application_code": "duplicate_app", "display_name": "重复应用" }""");

        await AssertErrorAsync(response, 409, "APPLICATION_ID_DUPLICATE");
    }

    [PostgresFact]
    public async Task CreateApplication_MissingRequiredFields_Returns400()
    {
        var response = await SendAsync(
            HttpMethod.Post,
            "/api/v1/management/applications",
            """{ "application_code": "incomplete_app" }""");

        await AssertErrorAsync(response, 400, "INVALID_REQUEST");
    }

    [PostgresFact]
    public async Task GetApplication_Missing_Returns404WithCorrelationId()
    {
        var request = CreateRequest(HttpMethod.Get, "/api/v1/management/applications/missing_app", authenticated: false);
        request.Headers.Add("X-Correlation-Id", "corr-app-404");

        var response = await Client.SendAsync(request);

        var body = await AssertErrorAsync(response, 404, "APPLICATION_NOT_FOUND");
        Assert.Equal("corr-app-404", body.GetProperty("correlation_id").GetString());
        Assert.Equal("corr-app-404", response.Headers.GetValues("X-Correlation-Id").Single());
    }
}
