using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using LowCodePlatform.Definition.Application.Schema;
using LowCodePlatform.Definition.Contracts;
using LowCodePlatform.Definition.Infrastructure.Hashing;
using LowCodePlatform.Definition.IntegrationTests.Repositories;
using Npgsql;
using Xunit;

namespace LowCodePlatform.Definition.IntegrationTests.Api;

public sealed class ManagementApiVersionAndLifecycleTests : ManagementApiTestBase
{
    private const string CustomerPath = "/api/v1/management/definitions/sales_demo/entity/customer";

    [PostgresFact]
    public async Task CreateVersion_RequiresIfMatchAndValidatesBaseVersion()
    {
        await CreateApplicationAsync();
        await CreateDefinitionAsync("sales_demo", "entity", ApiTestPayloads.CustomerDefinition());

        var v2Body = ApiTestPayloads.WrapVersion(ApiTestPayloads.CustomerDefinition(version: 2));

        var missing = await SendAsync(HttpMethod.Post, $"{CustomerPath}/versions", v2Body);
        await AssertErrorAsync(missing, 428, DiagnosticCode.PreconditionRequired);

        var malformedRequest = CreateRequest(HttpMethod.Post, $"{CustomerPath}/versions", v2Body);
        malformedRequest.Headers.TryAddWithoutValidation("If-Match", "not-a-version");
        var malformedResponse = await Client.SendAsync(malformedRequest);
        await AssertErrorAsync(malformedResponse, 428, DiagnosticCode.PreconditionRequired);

        var staleRequest = CreateRequest(HttpMethod.Post, $"{CustomerPath}/versions", v2Body);
        staleRequest.Headers.TryAddWithoutValidation("If-Match", "\"version-99\"");
        var staleResponse = await Client.SendAsync(staleRequest);
        await AssertErrorAsync(staleResponse, 409, DiagnosticCode.DefinitionVersionConflict);

        var versionsResponse = await SendAsync(HttpMethod.Get, $"{CustomerPath}/versions", authenticated: true);
        var versions = await ReadJsonAsync(versionsResponse);
        Assert.Equal(1, versions.GetArrayLength());
    }

    [PostgresFact]
    public async Task CreateVersion_WithMatchingIfMatch_CreatesNextDraftAndPreservesHistory()
    {
        await CreateApplicationAsync();
        var v1 = await CreateDefinitionAsync("sales_demo", "entity", ApiTestPayloads.CustomerDefinition());
        var v1Hash = v1.GetProperty("content_hash").GetString();
        var forgedOperator = Guid.Parse("99999999-9999-4999-8999-999999999999");

        var v2Definition = ApiTestPayloads.CustomerDefinition(
            version: 2,
            extraField: """, { "field_id": "name", "name": "客户名称", "type": "string", "required": false }""");
        var v2Request = CreateRequest(
            HttpMethod.Post,
            $"{CustomerPath}/versions",
            ApiTestPayloads.WrapVersion(v2Definition, forgedOperator.ToString("D")));
        v2Request.Headers.TryAddWithoutValidation("If-Match", "\"version-1\"");

        var v2Response = await Client.SendAsync(v2Request);
        Assert.Equal(HttpStatusCode.Created, v2Response.StatusCode);
        Assert.EndsWith("/versions/2", v2Response.Headers.Location?.OriginalString);
        var v2 = await ReadJsonAsync(v2Response);
        Assert.Equal(2, v2.GetProperty("definition_version").GetInt32());
        Assert.Equal(1, v2.GetProperty("base_version").GetInt32());
        Assert.Equal("draft", v2.GetProperty("status").GetString());
        Assert.Equal(DefaultOperatorId, v2.GetProperty("created_by").GetGuid());
        Assert.NotEqual(forgedOperator, v2.GetProperty("created_by").GetGuid());
        Assert.NotEqual(v1Hash, v2.GetProperty("content_hash").GetString());

        var currentResponse = await SendAsync(HttpMethod.Get, CustomerPath, authenticated: true);
        var current = await ReadJsonAsync(currentResponse);
        Assert.Equal(2, current.GetProperty("definition_version").GetInt32());

        var v1Response = await SendAsync(HttpMethod.Get, $"{CustomerPath}/versions/1", authenticated: true);
        var versionOne = await ReadJsonAsync(v1Response);
        Assert.Equal(1, versionOne.GetProperty("definition_version").GetInt32());
        Assert.Equal(v1Hash, versionOne.GetProperty("content_hash").GetString());

        var v3Request = CreateRequest(
            HttpMethod.Post,
            $"{CustomerPath}/versions",
            ApiTestPayloads.WrapVersion(ApiTestPayloads.CustomerDefinition(version: 3)));
        v3Request.Headers.TryAddWithoutValidation("If-Match", "\"2\"");
        var v3Response = await Client.SendAsync(v3Request);
        Assert.Equal(HttpStatusCode.Created, v3Response.StatusCode);
        var v3 = await ReadJsonAsync(v3Response);
        Assert.Equal(3, v3.GetProperty("definition_version").GetInt32());
        Assert.Equal(2, v3.GetProperty("base_version").GetInt32());

        var staleRequest = CreateRequest(
            HttpMethod.Post,
            $"{CustomerPath}/versions",
            ApiTestPayloads.WrapVersion(ApiTestPayloads.CustomerDefinition(version: 4)));
        staleRequest.Headers.TryAddWithoutValidation("If-Match", "\"version-1\"");
        var staleResponse = await Client.SendAsync(staleRequest);
        await AssertErrorAsync(staleResponse, 409, DiagnosticCode.DefinitionVersionConflict);

        var versionsResponse = await SendAsync(HttpMethod.Get, $"{CustomerPath}/versions", authenticated: true);
        var versions = await ReadJsonAsync(versionsResponse);
        Assert.Equal(3, versions.GetArrayLength());
        Assert.Equal(1, versions[0].GetProperty("definition_version").GetInt32());
        Assert.Equal(2, versions[1].GetProperty("definition_version").GetInt32());
        Assert.Equal(3, versions[2].GetProperty("definition_version").GetInt32());
    }

    [PostgresFact]
    public async Task CreateVersion_BodyMismatchesPath_Returns422()
    {
        await CreateApplicationAsync();
        await CreateDefinitionAsync("sales_demo", "entity", ApiTestPayloads.CustomerDefinition());

        var wrongId = ApiTestPayloads.CustomerDefinition(version: 2).Replace(
            "\"definition_id\": \"customer\"",
            "\"definition_id\": \"other_customer\"",
            StringComparison.Ordinal);
        var wrongIdRequest = CreateRequest(
            HttpMethod.Post,
            $"{CustomerPath}/versions",
            ApiTestPayloads.WrapVersion(wrongId));
        wrongIdRequest.Headers.TryAddWithoutValidation("If-Match", "\"version-1\"");
        var wrongIdResponse = await Client.SendAsync(wrongIdRequest);
        await AssertErrorAsync(wrongIdResponse, 422, "DEFINITION_ID_MISMATCH");

        var wrongApplication = ApiTestPayloads.CustomerDefinition(version: 2, applicationId: "other_app");
        var wrongApplicationRequest = CreateRequest(
            HttpMethod.Post,
            $"{CustomerPath}/versions",
            ApiTestPayloads.WrapVersion(wrongApplication));
        wrongApplicationRequest.Headers.TryAddWithoutValidation("If-Match", "\"version-1\"");
        var wrongApplicationResponse = await Client.SendAsync(wrongApplicationRequest);
        var applicationResult = await AssertValidationFailureAsync(wrongApplicationResponse);
        Assert.Contains(
            applicationResult.GetProperty("diagnostics").EnumerateArray(),
            diagnostic => diagnostic.GetProperty("code").GetString() == DiagnosticCode.ApplicationContextMismatch);

        var wrongType = ApiTestPayloads.CustomerDefinition(version: 2).Replace(
            "\"definition_type\": \"entity\"",
            "\"definition_type\": \"relationship\"",
            StringComparison.Ordinal);
        var wrongTypeRequest = CreateRequest(
            HttpMethod.Post,
            $"{CustomerPath}/versions",
            ApiTestPayloads.WrapVersion(wrongType));
        wrongTypeRequest.Headers.TryAddWithoutValidation("If-Match", "\"version-1\"");
        var wrongTypeResponse = await Client.SendAsync(wrongTypeRequest);
        var typeResult = await AssertValidationFailureAsync(wrongTypeResponse);
        Assert.Contains(
            typeResult.GetProperty("diagnostics").EnumerateArray(),
            diagnostic => diagnostic.GetProperty("code").GetString() == DiagnosticCode.DefinitionTypeUnsupported);
    }

    [PostgresFact]
    public async Task ValidateEndpoint_ReturnsValidationResult_AndPublishRejectsInvalidDefinition()
    {
        await CreateApplicationAsync();
        await CreateDefinitionAsync("sales_demo", "entity", ApiTestPayloads.CustomerDefinition());

        var validResponse = await SendAsync(HttpMethod.Post, $"{CustomerPath}/validate");
        Assert.Equal(HttpStatusCode.OK, validResponse.StatusCode);
        var validResult = await ReadJsonAsync(validResponse);
        Assert.True(validResult.GetProperty("valid").GetBoolean());
        Assert.Equal(0, validResult.GetProperty("summary").GetProperty("errors").GetInt32());
        Assert.Equal(0, validResult.GetProperty("diagnostics").GetArrayLength());

        await InsertInvalidOrphanDefinitionAsync();

        var invalidPath = "/api/v1/management/definitions/sales_demo/entity/orphan_order";
        var invalidResponse = await SendAsync(HttpMethod.Post, $"{invalidPath}/validate");
        Assert.Equal(HttpStatusCode.OK, invalidResponse.StatusCode);
        var invalidResult = await ReadJsonAsync(invalidResponse);
        Assert.False(invalidResult.GetProperty("valid").GetBoolean());
        Assert.Contains(
            invalidResult.GetProperty("diagnostics").EnumerateArray(),
            diagnostic => diagnostic.GetProperty("code").GetString() == DiagnosticCode.ReferenceTargetEntityNotFound);

        var publishResponse = await SendAsync(HttpMethod.Post, $"{invalidPath}/publish");
        var publishResult = await AssertValidationFailureAsync(publishResponse);
        Assert.Contains(
            publishResult.GetProperty("diagnostics").EnumerateArray(),
            diagnostic => diagnostic.GetProperty("code").GetString() == DiagnosticCode.ReferenceTargetEntityNotFound);

        var afterPublish = await SendAsync(HttpMethod.Get, invalidPath, authenticated: true);
        var stored = await ReadJsonAsync(afterPublish);
        Assert.Equal("draft", stored.GetProperty("status").GetString());
    }

    [PostgresFact]
    public async Task Publish_ValidDefinition_TransitionsAndPublishedVersionIsImmutable()
    {
        await CreateApplicationAsync();
        var v1 = await CreateDefinitionAsync("sales_demo", "entity", ApiTestPayloads.CustomerDefinition());
        var v1Hash = v1.GetProperty("content_hash").GetString();

        var publishResponse = await SendAsync(HttpMethod.Post, $"{CustomerPath}/publish");
        Assert.Equal(HttpStatusCode.OK, publishResponse.StatusCode);
        var published = await ReadJsonAsync(publishResponse);
        Assert.Equal("published", published.GetProperty("status").GetString());
        Assert.NotEqual(JsonValueKind.Null, published.GetProperty("published_at").ValueKind);

        var republishResponse = await SendAsync(HttpMethod.Post, $"{CustomerPath}/publish");
        await AssertErrorAsync(republishResponse, 409, DiagnosticCode.DefinitionVersionImmutable);

        var v2Definition = ApiTestPayloads.CustomerDefinition(
            version: 2,
            extraField: """, { "field_id": "name", "name": "客户名称", "type": "string", "required": false }""");
        var v2Request = CreateRequest(
            HttpMethod.Post,
            $"{CustomerPath}/versions",
            ApiTestPayloads.WrapVersion(v2Definition));
        v2Request.Headers.TryAddWithoutValidation("If-Match", "\"version-1\"");
        var v2Response = await Client.SendAsync(v2Request);
        Assert.Equal(HttpStatusCode.Created, v2Response.StatusCode);
        var v2 = await ReadJsonAsync(v2Response);
        Assert.Equal(2, v2.GetProperty("definition_version").GetInt32());
        Assert.Equal("draft", v2.GetProperty("status").GetString());

        var publishedV1Response = await SendAsync(HttpMethod.Get, $"{CustomerPath}/versions/1", authenticated: true);
        var publishedV1 = await ReadJsonAsync(publishedV1Response);
        Assert.Equal("published", publishedV1.GetProperty("status").GetString());
        Assert.Equal(v1Hash, publishedV1.GetProperty("content_hash").GetString());

        var currentResponse = await SendAsync(HttpMethod.Get, CustomerPath, authenticated: true);
        var current = await ReadJsonAsync(currentResponse);
        Assert.Equal(2, current.GetProperty("definition_version").GetInt32());
        Assert.Equal("draft", current.GetProperty("status").GetString());

        var publishV2 = await SendAsync(HttpMethod.Post, $"{CustomerPath}/publish");
        Assert.Equal(HttpStatusCode.OK, publishV2.StatusCode);
        var publishedV2 = await ReadJsonAsync(publishV2);
        Assert.Equal(2, publishedV2.GetProperty("definition_version").GetInt32());
        Assert.Equal("published", publishedV2.GetProperty("status").GetString());
    }

    [PostgresFact]
    public async Task Publish_ComputedEntity_PersistsSnapshotBoundToExactPublishedVersion()
    {
        await CreateApplicationAsync();
        await CreateDefinitionAsync(
            "sales_demo",
            DefinitionContractConstants.TypeEntity,
            ApiTestPayloads.CustomerDefinition());
        var samplePath = Path.Combine(
            JsonDefinitionSchemaValidator.FindRepositoryRoot(),
            "definitions",
            "schemas",
            "definition",
            "samples",
            "valid-computed-entity-1.1.0.json");
        var root = JsonNode.Parse(await File.ReadAllTextAsync(samplePath))!.AsObject();
        root["application_id"] = "sales_demo";
        await CreateDefinitionAsync(
            "sales_demo",
            DefinitionContractConstants.TypeEntity,
            root.ToJsonString());

        const string path = "/api/v1/management/definitions/sales_demo/entity/sales_order";
        var response = await SendAsync(HttpMethod.Post, path + "/publish");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        var snapshot = await DefinitionsRepository.GetComputedDefinitionSnapshotAsync(
            "sales_demo",
            "sales_order",
            1);
        Assert.NotNull(snapshot);
        Assert.Equal("sales_demo", snapshot!.ApplicationId);
        Assert.Equal("sales_order", snapshot.EntityId);
        Assert.Equal(1, snapshot.DefinitionVersion);
        Assert.Equal("1.0.0", snapshot.SchemaVersion);
        Assert.Equal("1.1.0", snapshot.Snapshot.GetProperty("definition_schema_version").GetString());
        Assert.Equal("sales_order", snapshot.Snapshot.GetProperty("entity_id").GetString());
        Assert.Equal(snapshot.SnapshotId.ToString("D"), snapshot.Snapshot.GetProperty("snapshot_id").GetString());
    }

    [PostgresFact]
    public async Task CreateVersion_ForgedAuditFieldsInWrapper_AreIgnoredAndServerOperatorPersisted()
    {
        await CreateApplicationAsync();
        await CreateDefinitionAsync("sales_demo", "entity", ApiTestPayloads.CustomerDefinition());
        var forgedCreatedBy = Guid.Parse("99999999-9999-4999-8999-999999999999");
        var forgedModifiedBy = Guid.Parse("88888888-8888-4888-8888-888888888888");
        var v2Definition = ApiTestPayloads.CustomerDefinition(
            version: 2,
            extraField: """, { "field_id": "name", "name": "客户名称", "type": "string", "required": false }""");

        var request = CreateRequest(
            HttpMethod.Post,
            $"{CustomerPath}/versions",
            ApiTestPayloads.WrapVersion(v2Definition, forgedCreatedBy.ToString("D"), forgedModifiedBy.ToString("D")));
        request.Headers.TryAddWithoutValidation("If-Match", "\"version-1\"");
        var response = await Client.SendAsync(request);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var v2 = await ReadJsonAsync(response);
        Assert.Equal(DefaultOperatorId, v2.GetProperty("created_by").GetGuid());
        Assert.NotEqual(forgedCreatedBy, v2.GetProperty("created_by").GetGuid());

        await using var connection = await OpenConnectionAsync();
        await using var command = new NpgsqlCommand(
            """
            SELECT d.created_by, d.modified_by, dv.created_by
            FROM definition.definition d
            JOIN definition.definition_version dv ON dv.definition_id = d.id
            JOIN definition.application a ON a.id = d.application_id
            WHERE a.application_code = @application_code
              AND d.definition_type = @definition_type
              AND d.definition_code = @definition_code
              AND dv.version = 2
            """,
            connection);
        command.Parameters.AddWithValue("application_code", "sales_demo");
        command.Parameters.AddWithValue("definition_type", "entity");
        command.Parameters.AddWithValue("definition_code", "customer");
        await using var reader = await command.ExecuteReaderAsync();
        Assert.True(await reader.ReadAsync());
        Assert.Equal(DefaultOperatorId, reader.GetGuid(0));
        Assert.Equal(DefaultOperatorId, reader.GetGuid(1));
        Assert.Equal(DefaultOperatorId, reader.GetGuid(2));
    }

    [PostgresFact]
    public async Task CreateVersion_ConcurrentApiRequests_OneSucceedsAndOtherReturns409VersionConflict()
    {
        await CreateApplicationAsync();
        await CreateDefinitionAsync("sales_demo", "entity", ApiTestPayloads.CustomerDefinition());

        var requestA = CreateRequest(
            HttpMethod.Post,
            $"{CustomerPath}/versions",
            ApiTestPayloads.WrapVersion(ApiTestPayloads.CustomerDefinition(
                version: 2,
                extraField: """, { "field_id": "name_a", "name": "名称A", "type": "string", "required": false }""")));
        requestA.Headers.TryAddWithoutValidation("If-Match", "\"version-1\"");
        var requestB = CreateRequest(
            HttpMethod.Post,
            $"{CustomerPath}/versions",
            ApiTestPayloads.WrapVersion(ApiTestPayloads.CustomerDefinition(
                version: 2,
                extraField: """, { "field_id": "name_b", "name": "名称B", "type": "string", "required": false }""")));
        requestB.Headers.TryAddWithoutValidation("If-Match", "\"version-1\"");

        var responses = await Task.WhenAll(Client.SendAsync(requestA), Client.SendAsync(requestB));

        var createdResponse = Assert.Single(responses, response => response.StatusCode == HttpStatusCode.Created);
        var conflictResponse = Assert.Single(responses, response => response.StatusCode == HttpStatusCode.Conflict);
        var created = await ReadJsonAsync(createdResponse);
        Assert.Equal(2, created.GetProperty("definition_version").GetInt32());
        Assert.Equal(1, created.GetProperty("base_version").GetInt32());
        await AssertErrorAsync(conflictResponse, 409, DiagnosticCode.DefinitionVersionConflict);

        var versionsResponse = await SendAsync(HttpMethod.Get, $"{CustomerPath}/versions", authenticated: true);
        Assert.Equal(HttpStatusCode.OK, versionsResponse.StatusCode);
        var versions = await ReadJsonAsync(versionsResponse);
        Assert.Equal(2, versions.GetArrayLength());
        Assert.Equal(1, versions[0].GetProperty("definition_version").GetInt32());
        Assert.Equal(2, versions[1].GetProperty("definition_version").GetInt32());
        Assert.Equal(1, versions[1].GetProperty("base_version").GetInt32());

        var currentResponse = await SendAsync(HttpMethod.Get, CustomerPath, authenticated: true);
        var current = await ReadJsonAsync(currentResponse);
        Assert.Equal(2, current.GetProperty("definition_version").GetInt32());
    }

    [PostgresFact]
    public async Task PublishedVersion_ApiModificationAndDeletionAttempts_AreRejectedAndStateUnchanged()
    {
        await CreateApplicationAsync();
        var created = await CreateDefinitionAsync("sales_demo", "entity", ApiTestPayloads.CustomerDefinition());
        var createdHash = created.GetProperty("content_hash").GetString();

        var publishResponse = await SendAsync(HttpMethod.Post, $"{CustomerPath}/publish");
        Assert.Equal(HttpStatusCode.OK, publishResponse.StatusCode);
        var published = await ReadJsonAsync(publishResponse);
        Assert.Equal("published", published.GetProperty("status").GetString());
        var publishedAt = published.GetProperty("published_at").GetDateTimeOffset();
        var hasher = new CanonicalJsonHasher();
        var publishedCanonical = hasher.Canonicalize(published.GetProperty("content"));

        var versionRecord = await DefinitionsRepository.GetAsync("sales_demo", "entity", "customer", 1);
        Assert.NotNull(versionRecord);

        var apiAttempts = new[]
        {
            (HttpMethod.Put, CustomerPath),
            (HttpMethod.Patch, CustomerPath),
            (HttpMethod.Delete, CustomerPath),
            (HttpMethod.Put, $"{CustomerPath}/versions/1"),
            (HttpMethod.Patch, $"{CustomerPath}/versions/1"),
            (HttpMethod.Delete, $"{CustomerPath}/versions/1")
        };
        foreach (var (method, path) in apiAttempts)
        {
            var attempt = await SendAsync(method, path, """{ "content": { "fields": [] } }""");
            Assert.True(
                (int)attempt.StatusCode is 404 or 405,
                $"{method} {path} must not be supported but returned {(int)attempt.StatusCode}.");
        }

        await using (var connection = await OpenConnectionAsync())
        {
            await using (var updateCommand = new NpgsqlCommand(
                """
                UPDATE definition.definition_version
                SET content = '{"tampered":true}'::jsonb,
                    content_hash = 'sha256:0000000000000000000000000000000000000000000000000000000000000000'
                WHERE id = @version_id
                """,
                connection))
            {
                updateCommand.Parameters.AddWithValue("version_id", versionRecord!.Id);
                var exception = await Assert.ThrowsAsync<PostgresException>(() => updateCommand.ExecuteNonQueryAsync());
                Assert.Equal("23000", exception.SqlState);
            }

            await using (var deleteCommand = new NpgsqlCommand(
                "DELETE FROM definition.definition_version WHERE id = @version_id",
                connection))
            {
                deleteCommand.Parameters.AddWithValue("version_id", versionRecord!.Id);
                var exception = await Assert.ThrowsAsync<PostgresException>(() => deleteCommand.ExecuteNonQueryAsync());
                Assert.Equal("23000", exception.SqlState);
            }
        }

        var currentResponse = await SendAsync(HttpMethod.Get, CustomerPath, authenticated: true);
        Assert.Equal(HttpStatusCode.OK, currentResponse.StatusCode);
        var current = await ReadJsonAsync(currentResponse);
        Assert.Equal("published", current.GetProperty("status").GetString());
        Assert.Equal(createdHash, current.GetProperty("content_hash").GetString());
        Assert.Equal(publishedAt, current.GetProperty("published_at").GetDateTimeOffset());
        Assert.Equal(publishedCanonical, hasher.Canonicalize(current.GetProperty("content")));

        var versionsResponse = await SendAsync(HttpMethod.Get, $"{CustomerPath}/versions", authenticated: true);
        var versions = await ReadJsonAsync(versionsResponse);
        Assert.Equal(1, versions.GetArrayLength());
        Assert.Equal("published", versions[0].GetProperty("status").GetString());
        Assert.Equal(createdHash, versions[0].GetProperty("content_hash").GetString());
        Assert.Equal(publishedCanonical, hasher.Canonicalize(versions[0].GetProperty("content")));
    }

    private async Task InsertInvalidOrphanDefinitionAsync()
    {
        using var contentDocument = JsonDocument.Parse(
            """
            {
              "code": "OrphanOrder",
              "identity": { "strategy": "uuid" },
              "fields": [
                {
                  "field_id": "missing_id",
                  "name": "缺失引用",
                  "type": "reference",
                  "required": true,
                  "type_config": { "target_entity_id": "missing_entity" }
                }
              ]
            }
            """);

        var document = new DefinitionDocument
        {
            DefinitionId = "orphan_order",
            DefinitionType = DefinitionContractConstants.TypeEntity,
            SchemaVersion = DefinitionContractConstants.CurrentSchemaVersion,
            DefinitionVersion = 1,
            ApplicationId = "sales_demo",
            Name = "孤立订单",
            Content = contentDocument.RootElement.Clone()
        };

        var hasher = new CanonicalJsonHasher();
        await DefinitionsRepository.CreateAsync(document, hasher.ComputeSha256(document.Content), null);
    }
}
