using System.Text.Json;
using LowCodePlatform.Definition.Application.Import;
using LowCodePlatform.Definition.Application.Schema;
using LowCodePlatform.Definition.Application.Validation;
using LowCodePlatform.Definition.Contracts;
using LowCodePlatform.Definition.Domain.FieldTypes;
using LowCodePlatform.Definition.Infrastructure.Hashing;
using LowCodePlatform.Definition.IntegrationTests.Repositories;
using Npgsql;
using Xunit;

namespace LowCodePlatform.Definition.IntegrationTests.Import;

public sealed class PackageImportIntegrationTests : PackageImportTestBase
{
    private const string ImportPath = "/api/v1/management/packages/import";

    [PostgresFact]
    public async Task ImportSalesDemoPackage_ThroughApi_ImportsAllEightFilesAndPreservesContentHash()
    {
        var files = LoadSalesDemoPackageFiles();
        Assert.Equal(8, files.Count);
        var rawDocuments = files.Select(File.ReadAllText).ToList();
        var hasher = new CanonicalJsonHasher();

        var response = await SendAsync(HttpMethod.Post, ImportPath, BuildJsonArray(rawDocuments));

        Assert.Equal(201, (int)response.StatusCode);
        var body = await ReadJsonAsync(response);
        Assert.True(body.GetProperty("validation").GetProperty("valid").GetBoolean());
        Assert.Equal(0, body.GetProperty("validation").GetProperty("summary").GetProperty("errors").GetInt32());

        var application = body.GetProperty("application");
        Assert.Equal("sales_demo", application.GetProperty("application_code").GetString());
        Assert.Equal("销售管理系统", application.GetProperty("display_name").GetString());
        Assert.Equal(DefaultOperatorId, application.GetProperty("created_by").GetGuid());

        var imported = body.GetProperty("definitions");
        Assert.Equal(8, imported.GetArrayLength());

        var expectedHashes = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var raw in rawDocuments)
        {
            using var parsed = JsonDocument.Parse(raw);
            var root = parsed.RootElement;
            var definitionId = root.GetProperty("definition_id").GetString()!;
            var definitionType = root.GetProperty("definition_type").GetString()!;
            var expectedHash = hasher.ComputeSha256(root.GetProperty("content"));
            expectedHashes[$"{definitionType}:{definitionId}"] = expectedHash;

            var stored = imported.EnumerateArray().Single(item =>
                item.GetProperty("definition_id").GetString() == definitionId
                && item.GetProperty("definition_type").GetString() == definitionType);
            Assert.Equal(expectedHash, stored.GetProperty("content_hash").GetString());
            Assert.Equal("sales_demo", stored.GetProperty("application_id").GetString());
            Assert.Equal(1, stored.GetProperty("definition_version").GetInt32());
            Assert.Equal(DefinitionLifecycleStatus.Draft, stored.GetProperty("status").GetString());
            Assert.Equal(DefaultOperatorId, stored.GetProperty("created_by").GetGuid());
        }

        // Re-read through the existing read API and confirm semantic content consistency.
        var listResponse = await SendAsync(
            HttpMethod.Get,
            "/api/v1/management/definitions?applicationId=sales_demo",
            authenticated: false);
        Assert.Equal(200, (int)listResponse.StatusCode);
        var listed = await ReadJsonAsync(listResponse);
        Assert.Equal(8, listed.GetArrayLength());

        foreach (var raw in rawDocuments)
        {
            using var parsed = JsonDocument.Parse(raw);
            var root = parsed.RootElement;
            var definitionId = root.GetProperty("definition_id").GetString()!;
            var definitionType = root.GetProperty("definition_type").GetString()!;
            var expectedHash = expectedHashes[$"{definitionType}:{definitionId}"];

            var getResponse = await SendAsync(
                HttpMethod.Get,
                $"/api/v1/management/definitions/sales_demo/{definitionType}/{definitionId}",
                authenticated: false);
            Assert.Equal(200, (int)getResponse.StatusCode);
            var stored = await ReadJsonAsync(getResponse);
            var storedContent = stored.GetProperty("content");
            Assert.Equal(
                hasher.Canonicalize(root.GetProperty("content")),
                hasher.Canonicalize(storedContent));
            Assert.Equal(expectedHash, stored.GetProperty("content_hash").GetString());
            Assert.Equal(expectedHash, hasher.ComputeSha256(storedContent));
        }

        var applicationResponse = await SendAsync(
            HttpMethod.Get,
            "/api/v1/management/applications/sales_demo",
            authenticated: false);
        Assert.Equal(200, (int)applicationResponse.StatusCode);
    }

    [PostgresFact]
    public async Task ImportSalesDemoPackage_FromDirectory_PersistsAllDefinitions()
    {
        var importer = new DefinitionPackageImporter(
            JsonDefinitionSchemaValidator.CreateDefault(),
            DefinitionValidationPipeline.CreateDefault(),
            new CanonicalJsonHasher(),
            Definitions,
            DefaultFieldTypeRegistry.Create());

        var result = await importer.ImportDirectoryAsync(SalesDemoPackageDirectory(), DefaultOperatorId);

        Assert.True(result.Succeeded);
        Assert.True(result.Validation.Valid);
        Assert.NotNull(result.Application);
        Assert.Equal("sales_demo", result.Application!.ApplicationCode);
        Assert.Equal("销售管理系统", result.Application.DisplayName);
        Assert.Equal(8, result.Definitions.Count);
        Assert.All(result.Definitions, record =>
        {
            Assert.Equal(1, record.Version);
            Assert.Null(record.BaseVersion);
            Assert.Equal(DefinitionLifecycleStatus.Draft, record.Status);
            Assert.Equal(DefaultOperatorId, record.CreatedBy);
            Assert.StartsWith("sha256:", record.ContentHash, StringComparison.Ordinal);
        });

        var hasher = new CanonicalJsonHasher();
        var stored = await Definitions.ListAsync("sales_demo");
        Assert.Equal(8, stored.Count);
        foreach (var record in stored)
        {
            Assert.Equal(hasher.ComputeSha256(record.Document.Content), record.ContentHash);
        }

        Assert.NotNull(await Applications.GetByCodeAsync("sales_demo"));
    }

    [PostgresFact]
    public async Task ImportPackage_BrokenRelationship_Returns422AndPersistsNothing()
    {
        var files = LoadSalesDemoPackageFiles();
        var rawDocuments = new List<string>(files.Count);
        var mutated = false;
        foreach (var file in files)
        {
            var raw = File.ReadAllText(file);
            if (Path.GetFileName(file) == "customer-orders.json")
            {
                Assert.Contains("\"entity_id\": \"sales_order\"", raw, StringComparison.Ordinal);
                raw = raw.Replace(
                    "\"entity_id\": \"sales_order\"",
                    "\"entity_id\": \"missing_entity\"",
                    StringComparison.Ordinal);
                mutated = true;
            }

            rawDocuments.Add(raw);
        }

        Assert.True(mutated);

        var response = await SendAsync(HttpMethod.Post, ImportPath, BuildJsonArray(rawDocuments));

        Assert.Equal(422, (int)response.StatusCode);
        var result = await ReadJsonAsync(response);
        Assert.False(result.GetProperty("valid").GetBoolean());
        Assert.True(result.GetProperty("summary").GetProperty("errors").GetInt32() > 0);
        Assert.Contains(
            result.GetProperty("diagnostics").EnumerateArray(),
            diagnostic => diagnostic.GetProperty("code").GetString() == DiagnosticCode.RelationshipTargetEntityNotFound);

        await AssertDatabaseIsEmptyAsync();

        var applicationResponse = await SendAsync(
            HttpMethod.Get,
            "/api/v1/management/applications/sales_demo",
            authenticated: false);
        Assert.Equal(404, (int)applicationResponse.StatusCode);
    }

    [PostgresFact]
    public async Task ImportPackage_DuplicateRelationshipUniqueConstraint_RollsBackEverything()
    {
        var package = BuildDuplicateRelationshipPackage();

        var response = await SendAsync(HttpMethod.Post, ImportPath, BuildJsonArray(package));

        Assert.Equal(409, (int)response.StatusCode);
        var error = await ReadJsonAsync(response);
        Assert.Equal(DiagnosticCode.DefinitionAlreadyExists, error.GetProperty("code").GetString());

        await AssertDatabaseIsEmptyAsync();
    }

    [PostgresFact]
    public async Task ImportPackage_WithoutApplicationDefinition_Returns422AndPersistsNothing()
    {
        var files = LoadSalesDemoPackageFiles();
        var rawDocuments = files
            .Where(file => Path.GetFileName(file) != "application.json")
            .Select(File.ReadAllText)
            .ToList();
        Assert.Equal(7, rawDocuments.Count);

        var response = await SendAsync(HttpMethod.Post, ImportPath, BuildJsonArray(rawDocuments));

        Assert.Equal(422, (int)response.StatusCode);
        var result = await ReadJsonAsync(response);
        Assert.False(result.GetProperty("valid").GetBoolean());
        Assert.Contains(
            result.GetProperty("diagnostics").EnumerateArray(),
            diagnostic => diagnostic.GetProperty("code").GetString() == DiagnosticCode.ApplicationNotFound);

        await AssertDatabaseIsEmptyAsync();
    }

    [PostgresFact]
    public async Task ImportPackage_RequiresAuthentication()
    {
        var package = BuildDuplicateRelationshipPackage();

        var response = await SendAsync(
            HttpMethod.Post,
            ImportPath,
            BuildJsonArray(package),
            authenticated: false);

        Assert.Equal(401, (int)response.StatusCode);
        var error = await ReadJsonAsync(response);
        Assert.Equal(DiagnosticCode.Unauthorized, error.GetProperty("code").GetString());
        await AssertDatabaseIsEmptyAsync();
    }

    [PostgresFact]
    public async Task ImportSalesDemoPackage_Twice_Returns409AndPreservesExistingRecords()
    {
        var files = LoadSalesDemoPackageFiles();
        Assert.Equal(8, files.Count);
        var rawDocuments = files.Select(File.ReadAllText).ToList();
        var packageJson = BuildJsonArray(rawDocuments);

        var firstResponse = await SendAsync(HttpMethod.Post, ImportPath, packageJson);
        Assert.Equal(201, (int)firstResponse.StatusCode);
        var firstBody = await ReadJsonAsync(firstResponse);
        var originalApplication = firstBody.GetProperty("application");
        var originalDefinitions = firstBody.GetProperty("definitions");
        Assert.Equal(8, originalDefinitions.GetArrayLength());

        var beforeSnapshot = await ReadDatabaseSnapshotAsync();

        var secondResponse = await SendAsync(HttpMethod.Post, ImportPath, packageJson);
        Assert.Equal(409, (int)secondResponse.StatusCode);
        var error = await ReadJsonAsync(secondResponse);
        Assert.Equal(DiagnosticCode.DefinitionAlreadyExists, error.GetProperty("code").GetString());
        Assert.False(string.IsNullOrWhiteSpace(error.GetProperty("message").GetString()));
        Assert.False(string.IsNullOrWhiteSpace(error.GetProperty("correlation_id").GetString()));

        var afterSnapshot = await ReadDatabaseSnapshotAsync();
        Assert.Equal(beforeSnapshot, afterSnapshot);
        Assert.Equal(1L, await CountRowsAsync("SELECT count(*) FROM definition.application"));
        Assert.Equal(8L, await CountRowsAsync("SELECT count(*) FROM definition.definition"));
        Assert.Equal(8L, await CountRowsAsync("SELECT count(*) FROM definition.definition_version"));

        var applicationResponse = await SendAsync(
            HttpMethod.Get,
            "/api/v1/management/applications/sales_demo",
            authenticated: false);
        Assert.Equal(200, (int)applicationResponse.StatusCode);
        var application = await ReadJsonAsync(applicationResponse);
        Assert.Equal(originalApplication.GetProperty("id").GetGuid(), application.GetProperty("id").GetGuid());
        Assert.Equal(originalApplication.GetProperty("display_name").GetString(), application.GetProperty("display_name").GetString());
        Assert.Equal(originalApplication.GetProperty("created_by").GetGuid(), application.GetProperty("created_by").GetGuid());

        var listResponse = await SendAsync(
            HttpMethod.Get,
            "/api/v1/management/definitions?applicationId=sales_demo",
            authenticated: false);
        Assert.Equal(200, (int)listResponse.StatusCode);
        var listed = await ReadJsonAsync(listResponse);
        Assert.Equal(8, listed.GetArrayLength());

        var originalHashes = originalDefinitions
            .EnumerateArray()
            .ToDictionary(
                item => item.GetProperty("definition_type").GetString() + ":" + item.GetProperty("definition_id").GetString(),
                item => item.GetProperty("content_hash").GetString()!,
                StringComparer.Ordinal);
        foreach (var item in listed.EnumerateArray())
        {
            var key = item.GetProperty("definition_type").GetString() + ":" + item.GetProperty("definition_id").GetString();
            Assert.Equal(originalHashes[key], item.GetProperty("content_hash").GetString());
            Assert.Equal(1, item.GetProperty("definition_version").GetInt32());
            Assert.Equal(DefinitionLifecycleStatus.Draft, item.GetProperty("status").GetString());
        }
    }

    private async Task<List<string>> ReadDatabaseSnapshotAsync()
    {
        var snapshot = new List<string>();
        await using var connection = await OpenConnectionAsync();

        await using (var applicationCommand = new NpgsqlCommand(
            """
            SELECT id::text, application_code, display_name, coalesce(description, '<null>'), status,
                   created_at::text, coalesce(created_by::text, '<null>'),
                   modified_at::text, coalesce(modified_by::text, '<null>')
            FROM definition.application
            ORDER BY application_code
            """,
            connection))
        await using (var reader = await applicationCommand.ExecuteReaderAsync())
        {
            while (await reader.ReadAsync())
            {
                snapshot.Add(
                    $"application|{reader.GetString(0)}|{reader.GetString(1)}|{reader.GetString(2)}|" +
                    $"{reader.GetString(3)}|{reader.GetString(4)}|{reader.GetString(5)}|{reader.GetString(6)}|" +
                    $"{reader.GetString(7)}|{reader.GetString(8)}");
            }
        }

        await using (var definitionCommand = new NpgsqlCommand(
            """
            SELECT d.id::text, a.application_code, d.definition_type, d.definition_code,
                   d.current_version::text, coalesce(d.created_by::text, '<null>'),
                   dv.id::text, dv.version::text, coalesce(dv.base_version::text, '<null>'),
                   dv.status, dv.content_hash, dv.content::text,
                   coalesce(dv.created_by::text, '<null>'), dv.created_at::text
            FROM definition.definition d
            JOIN definition.application a ON a.id = d.application_id
            JOIN definition.definition_version dv ON dv.definition_id = d.id
            ORDER BY a.application_code, d.definition_type, d.definition_code, dv.version
            """,
            connection))
        await using (var reader = await definitionCommand.ExecuteReaderAsync())
        {
            while (await reader.ReadAsync())
            {
                snapshot.Add(
                    $"definition|{reader.GetString(0)}|{reader.GetString(1)}|{reader.GetString(2)}|" +
                    $"{reader.GetString(3)}|{reader.GetString(4)}|{reader.GetString(5)}|{reader.GetString(6)}|" +
                    $"{reader.GetString(7)}|{reader.GetString(8)}|{reader.GetString(9)}|{reader.GetString(10)}|" +
                    $"{reader.GetString(11)}|{reader.GetString(12)}|{reader.GetString(13)}");
            }
        }

        return snapshot;
    }

    private static IReadOnlyList<string> BuildDuplicateRelationshipPackage()
    {
        const string application = """
            {
              "definition_id": "conflict_app",
              "definition_type": "application",
              "schema_version": "1.0.0",
              "definition_version": 1,
              "application_id": "conflict_app",
              "name": "冲突测试应用",
              "content": {
                "code": "conflict_app",
                "display_name": "冲突测试应用",
                "settings": {
                  "default_currency": "CNY",
                  "timezone": "Asia/Shanghai",
                  "default_language": "zh-CN"
                },
                "definition_references": {
                  "entities": ["entity_a", "entity_b"],
                  "relationships": ["dup_rel"]
                }
              }
            }
            """;

        const string entityA = """
            {
              "definition_id": "entity_a",
              "definition_type": "entity",
              "schema_version": "1.0.0",
              "definition_version": 1,
              "application_id": "conflict_app",
              "name": "实体A",
              "content": {
                "code": "EntityA",
                "identity": { "strategy": "uuid" },
                "fields": [
                  { "field_id": "name", "name": "名称", "type": "string", "required": true }
                ]
              }
            }
            """;

        const string entityB = """
            {
              "definition_id": "entity_b",
              "definition_type": "entity",
              "schema_version": "1.0.0",
              "definition_version": 1,
              "application_id": "conflict_app",
              "name": "实体B",
              "content": {
                "code": "EntityB",
                "identity": { "strategy": "uuid" },
                "fields": [
                  {
                    "field_id": "a_id",
                    "name": "A引用",
                    "type": "reference",
                    "required": true,
                    "type_config": { "target_entity_id": "entity_a" }
                  }
                ]
              }
            }
            """;

        const string relationship = """
            {
              "definition_id": "dup_rel",
              "definition_type": "relationship",
              "schema_version": "1.0.0",
              "definition_version": 1,
              "application_id": "conflict_app",
              "name": "重复关系",
              "content": {
                "relationship_type": "one_to_many",
                "source": { "entity_id": "entity_a" },
                "target": { "entity_id": "entity_b" },
                "mapping": { "source_key": "id", "target_field_id": "a_id" },
                "ownership": "independent",
                "lifecycle": { "delete_policy": "restrict" }
              }
            }
            """;

        return [application, entityA, entityB, relationship, relationship];
    }
}
