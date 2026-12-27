using System.Net;
using System.Text.Json;
using LowCodePlatform.Definition.Contracts;
using LowCodePlatform.Definition.Infrastructure.Hashing;
using LowCodePlatform.Definition.IntegrationTests.Repositories;
using Npgsql;
using Xunit;

namespace LowCodePlatform.Definition.IntegrationTests.Api;

public sealed class ManagementApiDefinitionTests : ManagementApiTestBase
{
    [PostgresFact]
    public async Task CreateAndReadDefinitions_PreservesContentAndMetadata()
    {
        await SeedValidApplicationPackageAsync();

        var getResponse = await SendAsync(
            HttpMethod.Get,
            "/api/v1/management/definitions/sales_demo/entity/customer",
            authenticated: false);
        Assert.Equal(HttpStatusCode.OK, getResponse.StatusCode);
        var customer = await ReadJsonAsync(getResponse);
        Assert.Equal("customer", customer.GetProperty("definition_id").GetString());
        Assert.Equal("entity", customer.GetProperty("definition_type").GetString());
        Assert.Equal(1, customer.GetProperty("definition_version").GetInt32());
        Assert.Equal("sales_demo", customer.GetProperty("application_id").GetString());
        Assert.Equal("draft", customer.GetProperty("status").GetString());
        Assert.StartsWith("sha256:", customer.GetProperty("content_hash").GetString());
        Assert.Equal(DefaultOperatorId, customer.GetProperty("created_by").GetGuid());

        var listResponse = await SendAsync(
            HttpMethod.Get,
            "/api/v1/management/definitions?applicationId=sales_demo",
            authenticated: false);
        Assert.Equal(HttpStatusCode.OK, listResponse.StatusCode);
        var all = await ReadJsonAsync(listResponse);
        Assert.Equal(4, all.GetArrayLength());

        var entityListResponse = await SendAsync(
            HttpMethod.Get,
            "/api/v1/management/definitions?applicationId=sales_demo&definitionType=entity",
            authenticated: false);
        var entities = await ReadJsonAsync(entityListResponse);
        Assert.Equal(2, entities.GetArrayLength());
        Assert.All(entities.EnumerateArray(), item => Assert.Equal("entity", item.GetProperty("definition_type").GetString()));

        var versionsResponse = await SendAsync(
            HttpMethod.Get,
            "/api/v1/management/definitions/sales_demo/entity/customer/versions",
            authenticated: false);
        Assert.Equal(HttpStatusCode.OK, versionsResponse.StatusCode);
        var versions = await ReadJsonAsync(versionsResponse);
        Assert.Equal(1, versions.GetArrayLength());

        var versionResponse = await SendAsync(
            HttpMethod.Get,
            "/api/v1/management/definitions/sales_demo/entity/customer/versions/1",
            authenticated: false);
        Assert.Equal(HttpStatusCode.OK, versionResponse.StatusCode);
        var versionOne = await ReadJsonAsync(versionResponse);
        Assert.Equal(customer.GetProperty("content_hash").GetString(), versionOne.GetProperty("content_hash").GetString());

        var missingVersion = await SendAsync(
            HttpMethod.Get,
            "/api/v1/management/definitions/sales_demo/entity/customer/versions/99",
            authenticated: false);
        await AssertErrorAsync(missingVersion, 404, DiagnosticCode.DefinitionNotFound);

        var missingDefinition = await SendAsync(
            HttpMethod.Get,
            "/api/v1/management/definitions/sales_demo/entity/missing_entity",
            authenticated: false);
        await AssertErrorAsync(missingDefinition, 404, DiagnosticCode.DefinitionNotFound);
    }

    [PostgresFact]
    public async Task ListDefinitions_MissingApplicationId_Returns400()
    {
        var response = await SendAsync(
            HttpMethod.Get,
            "/api/v1/management/definitions",
            authenticated: false);

        await AssertErrorAsync(response, 400, "INVALID_REQUEST");
    }

    [PostgresFact]
    public async Task CreateDefinition_RequestApplicationIdMismatch_Returns422WithContextMismatch()
    {
        await CreateApplicationAsync();

        var response = await SendAsync(
            HttpMethod.Post,
            "/api/v1/management/definitions",
            ApiTestPayloads.WrapDefinition("other_app", "entity", ApiTestPayloads.CustomerDefinition()));

        var result = await AssertValidationFailureAsync(response);
        Assert.Contains(
            result.GetProperty("diagnostics").EnumerateArray(),
            diagnostic => diagnostic.GetProperty("code").GetString() == DiagnosticCode.ApplicationContextMismatch);
    }

    [PostgresFact]
    public async Task CreateDefinition_InvalidSchema_Returns422WithSchemaDiagnostics()
    {
        await CreateApplicationAsync();

        var invalidDefinition = ApiTestPayloads.CustomerDefinition().Replace(
            "\"schema_version\": \"1.0.0\"",
            "\"schema_version\": \"9.9.9\"",
            StringComparison.Ordinal);

        var response = await SendAsync(
            HttpMethod.Post,
            "/api/v1/management/definitions",
            ApiTestPayloads.WrapDefinition("sales_demo", "entity", invalidDefinition));

        var result = await AssertValidationFailureAsync(response);
        Assert.Contains(
            result.GetProperty("diagnostics").EnumerateArray(),
            diagnostic => diagnostic.GetProperty("code").GetString() == DiagnosticCode.SchemaVersionUnsupported);
    }

    [PostgresFact]
    public async Task CreateDefinition_SemanticError_Returns422WithDiagnostics()
    {
        await CreateApplicationAsync();

        var response = await SendAsync(
            HttpMethod.Post,
            "/api/v1/management/definitions",
            ApiTestPayloads.WrapDefinition("sales_demo", "entity", ApiTestPayloads.OrphanReferenceEntityDefinition()));

        var result = await AssertValidationFailureAsync(response);
        Assert.Contains(
            result.GetProperty("diagnostics").EnumerateArray(),
            diagnostic => diagnostic.GetProperty("code").GetString() == DiagnosticCode.ReferenceTargetEntityNotFound);
    }

    [PostgresFact]
    public async Task CreateDefinition_Duplicate_Returns409Conflict()
    {
        await CreateApplicationAsync();
        await CreateDefinitionAsync("sales_demo", "entity", ApiTestPayloads.CustomerDefinition());

        var response = await SendAsync(
            HttpMethod.Post,
            "/api/v1/management/definitions",
            ApiTestPayloads.WrapDefinition("sales_demo", "entity", ApiTestPayloads.CustomerDefinition()));

        await AssertErrorAsync(response, 409, DiagnosticCode.DefinitionAlreadyExists);
    }

    [PostgresFact]
    public async Task CreateDefinition_UnknownApplication_Returns404()
    {
        var response = await SendAsync(
            HttpMethod.Post,
            "/api/v1/management/definitions",
            ApiTestPayloads.WrapDefinition("missing_app", "entity", ApiTestPayloads.CustomerDefinition(applicationId: "missing_app")));

        await AssertErrorAsync(response, 404, DiagnosticCode.ApplicationNotFound);
    }

    [PostgresFact]
    public async Task CreateDefinition_MissingWrapperFields_Returns400()
    {
        var response = await SendAsync(
            HttpMethod.Post,
            "/api/v1/management/definitions",
            """{ "application_id": "sales_demo" }""");

        await AssertErrorAsync(response, 400, "INVALID_REQUEST");
    }

    [PostgresFact]
    public async Task CreateVersion_ContentPropertyOrderVariation_ProducesIdenticalContentHash()
    {
        await CreateApplicationAsync();
        const string orderedContent = """
            {
              "code": "Customer",
              "identity": { "strategy": "uuid" },
              "fields": [
                { "field_id": "customer_code", "name": "客户编码", "type": "string", "required": true }
              ]
            }
            """;
        const string reorderedContent = """
            {
              "fields": [
                { "required": true, "type": "string", "name": "客户编码", "field_id": "customer_code" }
              ],
              "identity": { "strategy": "uuid" },
              "code": "Customer"
            }
            """;
        var v1Json = $$"""
            {
              "definition_id": "customer",
              "definition_type": "entity",
              "schema_version": "1.0.0",
              "definition_version": 1,
              "application_id": "sales_demo",
              "name": "客户",
              "content": {{orderedContent}}
            }
            """;
        var v1 = await CreateDefinitionAsync("sales_demo", "entity", v1Json);
        var v1Hash = v1.GetProperty("content_hash").GetString();

        var v2Json = $$"""
            {
              "definition_id": "customer",
              "definition_type": "entity",
              "schema_version": "1.0.0",
              "definition_version": 2,
              "application_id": "sales_demo",
              "name": "客户",
              "content": {{reorderedContent}}
            }
            """;
        var v2Request = CreateRequest(
            HttpMethod.Post,
            "/api/v1/management/definitions/sales_demo/entity/customer/versions",
            ApiTestPayloads.WrapVersion(v2Json));
        v2Request.Headers.TryAddWithoutValidation("If-Match", "\"version-1\"");
        var v2Response = await Client.SendAsync(v2Request);

        Assert.Equal(HttpStatusCode.Created, v2Response.StatusCode);
        var v2 = await ReadJsonAsync(v2Response);
        Assert.Equal(v1Hash, v2.GetProperty("content_hash").GetString());

        var hasher = new CanonicalJsonHasher();
        using var orderedDocument = JsonDocument.Parse(orderedContent);
        using var reorderedDocument = JsonDocument.Parse(reorderedContent);
        Assert.Equal(
            hasher.Canonicalize(orderedDocument.RootElement),
            hasher.Canonicalize(reorderedDocument.RootElement));
        Assert.Equal(
            hasher.Canonicalize(orderedDocument.RootElement),
            hasher.Canonicalize(v2.GetProperty("content")));
    }

    [PostgresFact]
    public async Task CreateAndReadDefinition_ChineseNameDescriptionAndContent_RoundTripsThroughJsonb()
    {
        await CreateApplicationAsync();
        const string definitionJson = """
            {
              "definition_id": "chinese_customer",
              "definition_type": "entity",
              "schema_version": "1.0.0",
              "definition_version": 1,
              "application_id": "sales_demo",
              "name": "客户档案（中文）",
              "description": "客户主数据定义，包含中文描述、全角标点：，。！？",
              "content": {
                "code": "ChineseCustomer",
                "identity": { "strategy": "uuid" },
                "fields": [
                  {
                    "field_id": "customer_name",
                    "name": "客户名称",
                    "description": "客户的中文名称，用于展示与检索",
                    "type": "string",
                    "required": true
                  }
                ]
              }
            }
            """;
        const string expectedName = "客户档案（中文）";
        const string expectedDescription = "客户主数据定义，包含中文描述、全角标点：，。！？";
        const string expectedFieldName = "客户名称";
        const string expectedFieldDescription = "客户的中文名称，用于展示与检索";

        var response = await SendAsync(
            HttpMethod.Post,
            "/api/v1/management/definitions",
            ApiTestPayloads.WrapDefinition("sales_demo", "entity", definitionJson));
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var created = await ReadJsonAsync(response);

        var hasher = new CanonicalJsonHasher();
        using var originalDocument = JsonDocument.Parse(definitionJson);
        var expectedContent = originalDocument.RootElement.GetProperty("content");
        var expectedHash = hasher.ComputeSha256(expectedContent);
        Assert.Equal(expectedHash, created.GetProperty("content_hash").GetString());
        Assert.Equal(expectedName, created.GetProperty("name").GetString());
        Assert.Equal(expectedDescription, created.GetProperty("description").GetString());
        Assert.Equal(expectedFieldName, created.GetProperty("content").GetProperty("fields")[0].GetProperty("name").GetString());
        Assert.Equal(
            expectedFieldDescription,
            created.GetProperty("content").GetProperty("fields")[0].GetProperty("description").GetString());

        var fetchedResponse = await SendAsync(
            HttpMethod.Get,
            "/api/v1/management/definitions/sales_demo/entity/chinese_customer",
            authenticated: false);
        Assert.Equal(HttpStatusCode.OK, fetchedResponse.StatusCode);
        var fetched = await ReadJsonAsync(fetchedResponse);
        Assert.Equal(expectedName, fetched.GetProperty("name").GetString());
        Assert.Equal(expectedDescription, fetched.GetProperty("description").GetString());
        Assert.Equal(expectedHash, fetched.GetProperty("content_hash").GetString());
        Assert.Equal(hasher.Canonicalize(expectedContent), hasher.Canonicalize(fetched.GetProperty("content")));
        Assert.Equal(expectedHash, hasher.ComputeSha256(fetched.GetProperty("content")));
        Assert.Equal(expectedFieldName, fetched.GetProperty("content").GetProperty("fields")[0].GetProperty("name").GetString());
        Assert.Equal(
            expectedFieldDescription,
            fetched.GetProperty("content").GetProperty("fields")[0].GetProperty("description").GetString());

        var versionResponse = await SendAsync(
            HttpMethod.Get,
            "/api/v1/management/definitions/sales_demo/entity/chinese_customer/versions/1",
            authenticated: false);
        Assert.Equal(HttpStatusCode.OK, versionResponse.StatusCode);
        var version = await ReadJsonAsync(versionResponse);
        Assert.Equal(expectedName, version.GetProperty("name").GetString());
        Assert.Equal(expectedDescription, version.GetProperty("description").GetString());
        Assert.Equal(expectedHash, version.GetProperty("content_hash").GetString());
        Assert.Equal(hasher.Canonicalize(expectedContent), hasher.Canonicalize(version.GetProperty("content")));

        await using var connection = await OpenConnectionAsync();
        await using var command = new NpgsqlCommand(
            """
            SELECT dv.content::text, dv.content_hash
            FROM definition.definition_version dv
            JOIN definition.definition d ON d.id = dv.definition_id
            JOIN definition.application a ON a.id = d.application_id
            WHERE a.application_code = @application_code
              AND d.definition_type = @definition_type
              AND d.definition_code = @definition_code
              AND dv.version = 1
            """,
            connection);
        command.Parameters.AddWithValue("application_code", "sales_demo");
        command.Parameters.AddWithValue("definition_type", "entity");
        command.Parameters.AddWithValue("definition_code", "chinese_customer");
        await using var reader = await command.ExecuteReaderAsync();
        Assert.True(await reader.ReadAsync());
        var storedJson = reader.GetString(0);
        Assert.Contains(expectedName, storedJson, StringComparison.Ordinal);
        Assert.Contains(expectedFieldName, storedJson, StringComparison.Ordinal);
        Assert.Contains(expectedFieldDescription, storedJson, StringComparison.Ordinal);
        Assert.Equal(expectedHash, reader.GetString(1));
        using var storedDocument = JsonDocument.Parse(storedJson);
        Assert.Equal(expectedHash, hasher.ComputeSha256(storedDocument.RootElement.GetProperty("content")));
        Assert.Equal(
            hasher.Canonicalize(expectedContent),
            hasher.Canonicalize(storedDocument.RootElement.GetProperty("content")));
    }

    [PostgresFact]
    public async Task CreateAndReadDefinition_HighPrecisionDecimalStringDefaults_AreNotConvertedToFloatingPoint()
    {
        await CreateApplicationAsync();
        const string highPrecisionDefault = "12345678901234567890.123456789012345678";
        const string maxIntegerDefault = "99999999999999999999999999999999999999";
        var definitionJson = $$"""
            {
              "definition_id": "decimal_precision_entity",
              "definition_type": "entity",
              "schema_version": "1.0.0",
              "definition_version": 1,
              "application_id": "sales_demo",
              "name": "高精度十进制实体",
              "content": {
                "code": "DecimalPrecisionEntity",
                "identity": { "strategy": "uuid" },
                "fields": [
                  {
                    "field_id": "high_precision_amount",
                    "name": "高精度金额",
                    "type": "decimal",
                    "required": false,
                    "type_config": { "precision": 38, "scale": 18 },
                    "default": "{{highPrecisionDefault}}"
                  },
                  {
                    "field_id": "max_integer_amount",
                    "name": "最大整数金额",
                    "type": "decimal",
                    "required": false,
                    "type_config": { "precision": 38, "scale": 0 },
                    "default": "{{maxIntegerDefault}}"
                  }
                ]
              }
            }
            """;

        var response = await SendAsync(
            HttpMethod.Post,
            "/api/v1/management/definitions",
            ApiTestPayloads.WrapDefinition("sales_demo", "entity", definitionJson));
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var created = await ReadJsonAsync(response);

        var hasher = new CanonicalJsonHasher();
        using var originalDocument = JsonDocument.Parse(definitionJson);
        var expectedHash = hasher.ComputeSha256(originalDocument.RootElement.GetProperty("content"));
        Assert.Equal(expectedHash, created.GetProperty("content_hash").GetString());
        AssertDecimalDefaultString(created, 0, highPrecisionDefault);
        AssertDecimalDefaultString(created, 1, maxIntegerDefault);

        var fetchedResponse = await SendAsync(
            HttpMethod.Get,
            "/api/v1/management/definitions/sales_demo/entity/decimal_precision_entity",
            authenticated: false);
        Assert.Equal(HttpStatusCode.OK, fetchedResponse.StatusCode);
        var fetched = await ReadJsonAsync(fetchedResponse);
        Assert.Equal(expectedHash, fetched.GetProperty("content_hash").GetString());
        Assert.Equal(expectedHash, hasher.ComputeSha256(fetched.GetProperty("content")));
        AssertDecimalDefaultString(fetched, 0, highPrecisionDefault);
        AssertDecimalDefaultString(fetched, 1, maxIntegerDefault);

        await using var connection = await OpenConnectionAsync();
        await using var command = new NpgsqlCommand(
            """
            SELECT (dv.content #> '{content,fields,0,default}')::text,
                   (dv.content #> '{content,fields,1,default}')::text,
                   jsonb_typeof(dv.content #> '{content,fields,0,default}'),
                   jsonb_typeof(dv.content #> '{content,fields,1,default}'),
                   dv.content_hash
            FROM definition.definition_version dv
            JOIN definition.definition d ON d.id = dv.definition_id
            JOIN definition.application a ON a.id = d.application_id
            WHERE a.application_code = @application_code
              AND d.definition_type = @definition_type
              AND d.definition_code = @definition_code
              AND dv.version = 1
            """,
            connection);
        command.Parameters.AddWithValue("application_code", "sales_demo");
        command.Parameters.AddWithValue("definition_type", "entity");
        command.Parameters.AddWithValue("definition_code", "decimal_precision_entity");
        await using var reader = await command.ExecuteReaderAsync();
        Assert.True(await reader.ReadAsync());

        using var firstDefault = JsonDocument.Parse(reader.GetString(0));
        using var secondDefault = JsonDocument.Parse(reader.GetString(1));
        Assert.Equal(JsonValueKind.String, firstDefault.RootElement.ValueKind);
        Assert.Equal(JsonValueKind.String, secondDefault.RootElement.ValueKind);
        Assert.Equal(highPrecisionDefault, firstDefault.RootElement.GetString());
        Assert.Equal(maxIntegerDefault, secondDefault.RootElement.GetString());
        Assert.Equal("string", reader.GetString(2));
        Assert.Equal("string", reader.GetString(3));
        Assert.Equal(expectedHash, reader.GetString(4));
    }

    [PostgresFact]
    public async Task CreateDefinition_ForgedAuditFields_AreIgnoredInWrapperAndRejectedInsideDocument()
    {
        await CreateApplicationAsync();
        var forgedCreatedBy = Guid.Parse("99999999-9999-4999-8999-999999999999");
        var forgedModifiedBy = Guid.Parse("88888888-8888-4888-8888-888888888888");
        var wrapperJson = $$"""
            {
              "application_id": "sales_demo",
              "definition_type": "entity",
              "created_by": "{{forgedCreatedBy}}",
              "modified_by": "{{forgedModifiedBy}}",
              "definition": {{ApiTestPayloads.CustomerDefinition()}}
            }
            """;

        var response = await SendAsync(HttpMethod.Post, "/api/v1/management/definitions", wrapperJson);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var created = await ReadJsonAsync(response);
        Assert.Equal(DefaultOperatorId, created.GetProperty("created_by").GetGuid());
        Assert.NotEqual(forgedCreatedBy, created.GetProperty("created_by").GetGuid());

        {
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
                  AND dv.version = 1
                """,
                connection);
            command.Parameters.AddWithValue("application_code", "sales_demo");
            command.Parameters.AddWithValue("definition_type", "entity");
            command.Parameters.AddWithValue("definition_code", "customer");
            await using var reader = await command.ExecuteReaderAsync();
            Assert.True(await reader.ReadAsync());
            Assert.Equal(DefaultOperatorId, reader.GetGuid(0));
            Assert.True(reader.IsDBNull(1));
            Assert.Equal(DefaultOperatorId, reader.GetGuid(2));
        }

        var forgedDocument = """
            {
              "definition_id": "forged_audit_entity",
              "definition_type": "entity",
              "schema_version": "1.0.0",
              "definition_version": 1,
              "application_id": "sales_demo",
              "name": "伪造审计字段实体",
              "created_by": "99999999-9999-4999-8999-999999999999",
              "modified_by": "88888888-8888-4888-8888-888888888888",
              "content": {
                "code": "ForgedAuditEntity",
                "identity": { "strategy": "uuid" },
                "fields": [
                  { "field_id": "name", "name": "名称", "type": "string", "required": true }
                ]
              }
            }
            """;
        var forgedResponse = await SendAsync(
            HttpMethod.Post,
            "/api/v1/management/definitions",
            ApiTestPayloads.WrapDefinition("sales_demo", "entity", forgedDocument));
        var validation = await AssertValidationFailureAsync(forgedResponse);
        Assert.Contains(
            validation.GetProperty("diagnostics").EnumerateArray(),
            diagnostic => diagnostic.GetProperty("code").GetString() == DiagnosticCode.SchemaValidationFailed
                && (diagnostic.GetProperty("path").GetString() == "/created_by"
                    || diagnostic.GetProperty("message").GetString()!.Contains("created_by", StringComparison.Ordinal)));

        var missingResponse = await SendAsync(
            HttpMethod.Get,
            "/api/v1/management/definitions/sales_demo/entity/forged_audit_entity",
            authenticated: false);
        await AssertErrorAsync(missingResponse, 404, DiagnosticCode.DefinitionNotFound);
    }

    private static void AssertDecimalDefaultString(JsonElement definition, int fieldIndex, string expected)
    {
        var defaultElement = definition
            .GetProperty("content")
            .GetProperty("fields")[fieldIndex]
            .GetProperty("default");
        Assert.Equal(JsonValueKind.String, defaultElement.ValueKind);
        Assert.Equal(expected, defaultElement.GetString());
    }
}
