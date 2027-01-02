using System.Net;
using System.Text.Json;
using LowCodePlatform.Definition.Contracts;
using Xunit;

namespace LowCodePlatform.Definition.IntegrationTests.Api;

public sealed class ManagementApiQueryDefinitionTests : ManagementApiTestBase
{
    [PostgresFact]
    public async Task QueryDefinition_ValidatesAndPublishesAgainstExactEntitySnapshot()
    {
        const string applicationId = "query_app";
        await CreateApplicationAsync(applicationId);

        var entity = await CreateDefinitionAsync(
            applicationId,
            DefinitionContractConstants.TypeEntity,
            ApiTestPayloads.CustomerDefinition(applicationId: applicationId));
        var entityHash = entity.GetProperty("content_hash").GetString();
        Assert.NotNull(entityHash);
        Assert.StartsWith("sha256:", entityHash);

        var entityValidation = await SendAsync(
            HttpMethod.Post,
            $"/api/v1/management/definitions/{applicationId}/entity/customer/validate");
        Assert.Equal(HttpStatusCode.OK, entityValidation.StatusCode);
        Assert.True((await ReadJsonAsync(entityValidation)).GetProperty("valid").GetBoolean());

        var entityPublish = await SendAsync(
            HttpMethod.Post,
            $"/api/v1/management/definitions/{applicationId}/entity/customer/publish");
        Assert.Equal(HttpStatusCode.OK, entityPublish.StatusCode);

        var queryJson = QueryDefinition(applicationId, "customer_list", entityHash!);
        var query = await CreateDefinitionAsync(applicationId, DefinitionContractConstants.TypeQueryDefinition, queryJson);
        Assert.Equal(DefinitionContractConstants.TypeQueryDefinition, query.GetProperty("definition_type").GetString());

        var queryValidation = await SendAsync(
            HttpMethod.Post,
            $"/api/v1/management/definitions/{applicationId}/query_definition/customer_list/validate");
        Assert.Equal(HttpStatusCode.OK, queryValidation.StatusCode);
        Assert.True((await ReadJsonAsync(queryValidation)).GetProperty("valid").GetBoolean());

        var queryPublish = await SendAsync(
            HttpMethod.Post,
            $"/api/v1/management/definitions/{applicationId}/query_definition/customer_list/publish");
        Assert.Equal(HttpStatusCode.OK, queryPublish.StatusCode);
        var published = await ReadJsonAsync(queryPublish);
        Assert.Equal("published", published.GetProperty("status").GetString());
        Assert.Equal(1, published.GetProperty("definition_version").GetInt32());
    }

    [PostgresFact]
    public async Task QueryDefinition_RejectsEntityHashMismatchAndUnknownFields()
    {
        const string applicationId = "query_validation_app";
        await CreateApplicationAsync(applicationId);

        var entity = await CreateDefinitionAsync(
            applicationId,
            DefinitionContractConstants.TypeEntity,
            ApiTestPayloads.CustomerDefinition(applicationId: applicationId));
        var entityHash = entity.GetProperty("content_hash").GetString()!;

        var entityValidation = await SendAsync(
            HttpMethod.Post,
            $"/api/v1/management/definitions/{applicationId}/entity/customer/validate");
        Assert.Equal(HttpStatusCode.OK, entityValidation.StatusCode);
        var entityPublish = await SendAsync(
            HttpMethod.Post,
            $"/api/v1/management/definitions/{applicationId}/entity/customer/publish");
        Assert.Equal(HttpStatusCode.OK, entityPublish.StatusCode);

        var badHashJson = QueryDefinition(applicationId, "bad_hash_query", "sha256:bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb");
        var badHashResponse = await SendAsync(
            HttpMethod.Post,
            "/api/v1/management/definitions",
            ApiTestPayloads.WrapDefinition(applicationId, DefinitionContractConstants.TypeQueryDefinition, badHashJson));
        var badHashResult = await AssertValidationFailureAsync(badHashResponse);
        Assert.Contains(
            badHashResult.GetProperty("diagnostics").EnumerateArray(),
            item => item.GetProperty("code").GetString() == DiagnosticCode.QueryEntityContentHashMismatch);

        var badFieldJson = QueryDefinition(applicationId, "bad_field_query", entityHash)
            .Replace("\"customer_code\"", "\"unknown_field\"", StringComparison.Ordinal);
        var badFieldResponse = await SendAsync(
            HttpMethod.Post,
            "/api/v1/management/definitions",
            ApiTestPayloads.WrapDefinition(applicationId, DefinitionContractConstants.TypeQueryDefinition, badFieldJson));
        var badFieldResult = await AssertValidationFailureAsync(badFieldResponse);
        Assert.Contains(
            badFieldResult.GetProperty("diagnostics").EnumerateArray(),
            item => item.GetProperty("code").GetString() == DiagnosticCode.QueryFieldReferenceNotFound);
    }

    private static string QueryDefinition(string applicationId, string queryId, string entityHash) =>
        $$"""
        {
          "definition_id": "{{queryId}}",
          "definition_type": "query",
          "schema_version": "1.0.0",
          "definition_version": 1,
          "application_id": "{{applicationId}}",
          "name": "客户列表",
          "content": {
            "entity": {
              "definition_id": "customer",
              "definition_version": 1,
              "content_hash": "{{entityHash}}"
            },
            "projection": ["customer_code"],
            "filter": {
              "operator": "and",
              "conditions": [
                {
                  "field_id": "customer_code",
                  "operator": "eq",
                  "parameter": "customer_code",
                  "required": false
                }
              ]
            },
            "sort": [
              { "field_id": "created_at", "direction": "desc" }
            ],
            "pagination": {
              "mode": "offset",
              "default_page_size": 20,
              "max_page_size": 100
            },
            "parameters": [
              { "name": "customer_code", "type": "string", "required": false }
            ],
            "compiler_version": "bqm-1.0.0",
            "runtime_version": "bqm-1.0.0"
          }
        }
        """;
}
