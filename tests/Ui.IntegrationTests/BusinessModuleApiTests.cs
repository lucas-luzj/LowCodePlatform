using System.Text.Json;
using System.Text.Json.Nodes;
using LowCodePlatform.BusinessModule.Contracts;
using LowCodePlatform.BusinessModule.Infrastructure.Persistence;
using LowCodePlatform.Infrastructure.Ui;
using Microsoft.Extensions.DependencyInjection;
using LowCodePlatform.Ui.IntegrationTests.Support;
using Npgsql;
using Xunit;

namespace LowCodePlatform.Ui.IntegrationTests;

public sealed class BusinessModuleApiTests : UiApiTestBase
{
    private const string ModuleCode = "order_center";
    private const string BusinessApiKey = "ui-business-module-reader-key";
    private const string BusinessRole = "module_designer";

    private string DraftPath =>
        $"/api/v1/management/applications/{ApplicationCode}/business-modules/{ModuleCode}/versions/1/draft";

    [Fact]
    public async Task GetDraft_WithoutA3Permit_Returns403BeforeReadingDraft()
    {
        await SeedDraftAsync();
        await Database.CreateBusinessPrincipalWithRoleAsync(
            "module.reader.denied",
            BusinessApiKey,
            BusinessRole);

        using var response = await SendAsync(HttpMethod.Get, DraftPath, apiKey: BusinessApiKey);

        Assert.Equal(403, (int)response.StatusCode);
    }

    [Fact]
    public async Task GetDraft_WithExactA3Permit_ReturnsDraft()
    {
        var expected = await SeedDraftAsync();
        await Database.CreateBusinessPrincipalWithRoleAsync(
            "module.reader.allowed",
            BusinessApiKey,
            BusinessRole);
        await Database.CreateResourcePolicyAsync(
            ApplicationId,
            "business_module",
            ModuleCode,
            "read_draft",
            "permit",
            BusinessRole);

        using var response = await SendAsync(HttpMethod.Get, DraftPath, apiKey: BusinessApiKey);

        Assert.Equal(200, (int)response.StatusCode);
        var body = await ReadJsonAsync(response);
        Assert.Equal(ModuleCode, body.GetProperty("moduleCode").GetString());
        Assert.Equal(1, body.GetProperty("moduleVersion").GetInt32());
        Assert.Equal(expected, body.GetProperty("contentHash").GetString());
        Assert.Equal("value", body.GetProperty("content").GetProperty("some").GetString());
    }


    [Fact]
    public async Task SaveDraft_RequiresCreatePermitBeforePersistence()
    {
        await Database.CreateBusinessPrincipalWithRoleAsync(
            "module.writer.denied",
            BusinessApiKey,
            BusinessRole);
        var request = BuildDraftSaveRequest(includeUnpublishedReference: true);

        using var response = await SendAsync(HttpMethod.Post, DraftPath, request, apiKey: BusinessApiKey);

        Assert.Equal(403, (int)response.StatusCode);
        var repository = new PostgresBusinessModuleDraftRepository(Database.ConnectionString);
        Assert.Null(await repository.GetDraftAsync(ApplicationCode, ModuleCode, 1));
    }

    [Fact]
    public async Task SaveDraft_PersistsSchemaValidDraftBeforeUpstreamReferencesArePublished()
    {
        await Database.CreateBusinessPrincipalWithRoleAsync(
            "module.writer.allowed",
            BusinessApiKey,
            BusinessRole);
        await Database.CreateResourcePolicyAsync(
            ApplicationId,
            "business_module",
            ModuleCode,
            "create",
            "permit",
            BusinessRole);

        using var response = await SendAsync(
            HttpMethod.Post,
            DraftPath,
            BuildDraftSaveRequest(includeUnpublishedReference: true),
            apiKey: BusinessApiKey);

        Assert.Equal(200, (int)response.StatusCode);
        var body = await ReadJsonAsync(response);
        Assert.True(body.GetProperty("saved").GetBoolean());
        Assert.Equal(1, body.GetProperty("draft").GetProperty("draftRevision").GetInt64());

        var repository = new PostgresBusinessModuleDraftRepository(Database.ConnectionString);
        var saved = await repository.GetDraftAsync(ApplicationCode, ModuleCode, 1);
        Assert.NotNull(saved);
        Assert.Equal(1, saved!.DraftRevision);
        Assert.Equal(BusinessModuleContentHasher.Compute(saved.Content), saved.ContentHash);
    }

    [Fact]
    public async Task DraftWithoutReferences_CanValidateAndCompilePreview()
    {
        await Database.CreateBusinessPrincipalWithRoleAsync(
            "module.author.no_refs",
            BusinessApiKey,
            BusinessRole);
        await Database.CreateResourcePolicyAsync(
            ApplicationId,
            "business_module",
            ModuleCode,
            "create",
            "permit",
            BusinessRole);
        await Database.CreateResourcePolicyAsync(
            ApplicationId,
            "business_module",
            ModuleCode,
            "validate",
            "permit",
            BusinessRole);

        using (var save = await SendAsync(
                   HttpMethod.Post,
                   DraftPath,
                   BuildDraftSaveRequest(includeUnpublishedReference: false),
                   apiKey: BusinessApiKey))
        {
            Assert.Equal(200, (int)save.StatusCode);
        }

        await Database.CreateResourcePolicyAsync(
            ApplicationId,
            "business_module",
            ModuleCode,
            "edit_draft",
            "permit",
            BusinessRole);
        using (var update = await SendAsync(
                   HttpMethod.Post,
                   DraftPath,
                   BuildDraftSaveRequest(
                       includeUnpublishedReference: false,
                       expectedDraftRevision: 1,
                       draftRevision: 2),
                   apiKey: BusinessApiKey))
        {
            Assert.Equal(200, (int)update.StatusCode);
            Assert.Equal(2, (await ReadJsonAsync(update)).GetProperty("draft").GetProperty("draftRevision").GetInt64());
        }

        var content = BuildDraftContent(includeUnpublishedReference: false, draftRevision: 2);
        var validatePath = $"/api/v1/management/applications/{ApplicationCode}/business-modules/{ModuleCode}/versions/1/validate";
        var previewPath = $"/api/v1/management/applications/{ApplicationCode}/business-modules/{ModuleCode}/versions/1/compile-preview";
        using (var validation = await SendAsync(HttpMethod.Post, validatePath, content, apiKey: BusinessApiKey))
        {
            Assert.Equal(200, (int)validation.StatusCode);
            Assert.True((await ReadJsonAsync(validation)).GetProperty("isValid").GetBoolean());
        }

        using (var preview = await SendAsync(HttpMethod.Post, previewPath, content, apiKey: BusinessApiKey))
        {
            Assert.Equal(200, (int)preview.StatusCode);
            var result = await ReadJsonAsync(preview);
            Assert.True(result.GetProperty("isValid").GetBoolean());
            Assert.True(result.TryGetProperty("artifact", out var artifact) && artifact.ValueKind == JsonValueKind.Object);
        }
    }

    [Fact]
    public async Task DraftWithExactPublishedUiDefinitionReference_CanValidateAndCompilePreview()
    {
        await Database.CreateBusinessPrincipalWithRoleAsync(
            "module.author.ui_reference",
            BusinessApiKey,
            BusinessRole);
        await Database.CreateResourcePolicyAsync(
            ApplicationId,
            "business_module",
            ModuleCode,
            "create",
            "permit",
            BusinessRole);
        await Database.CreateResourcePolicyAsync(
            ApplicationId,
            "business_module",
            ModuleCode,
            "validate",
            "permit",
            BusinessRole);

        var uiStore = Services.GetRequiredService<UiDefinitionStore>();
        var uiDefinition = ParseValidDefinition();
        using var uiDefinitionDocument = JsonDocument.Parse(uiDefinition.ToJsonString());
        var savedUi = await uiStore.SaveAsync(
            ApplicationCode,
            "sales_order_list",
            0,
            uiDefinitionDocument.RootElement,
            DefaultOperatorId);
        var publishedUi = await uiStore.PublishAsync(
            ApplicationCode,
            "sales_order_list",
            savedUi.Revision,
            DefaultOperatorId);

        const string placeholderHash = "sha256:aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";
        var content = (JsonObject)JsonNode.Parse(BuildDraftContent(includeUnpublishedReference: false))!;
        content["version_reference"] = new JsonArray(
            new JsonObject
            {
                ["target_type"] = "ui_definition",
                ["target_code"] = "sales_order_list",
                ["target_version"] = 1,
                ["target_artifact_hash"] = publishedUi.ContentHash,
                ["mapping_version"] = 1
            });
        content["content_hash"] = placeholderHash;
        var initialJson = content.ToJsonString();
        using (var initialDocument = JsonDocument.Parse(initialJson))
        {
            content["content_hash"] = BusinessModuleContentHasher.Compute(initialDocument.RootElement);
        }

        var finalContent = content.ToJsonString();
        using var finalDocument = JsonDocument.Parse(finalContent);
        var contentHash = BusinessModuleContentHasher.Compute(finalDocument.RootElement);
        var saveRequest = $$"""
            {
              "expected_draft_revision": 0,
              "content": {{finalContent}},
              "content_hash": "{{contentHash}}"
            }
            """;

        using (var save = await SendAsync(HttpMethod.Post, DraftPath, saveRequest, apiKey: BusinessApiKey))
        {
            Assert.Equal(200, (int)save.StatusCode);
        }

        var validatePath = $"/api/v1/management/applications/{ApplicationCode}/business-modules/{ModuleCode}/versions/1/validate";
        var previewPath = $"/api/v1/management/applications/{ApplicationCode}/business-modules/{ModuleCode}/versions/1/compile-preview";
        using (var validation = await SendAsync(HttpMethod.Post, validatePath, finalContent, apiKey: BusinessApiKey))
        {
            Assert.Equal(200, (int)validation.StatusCode);
            Assert.True((await ReadJsonAsync(validation)).GetProperty("isValid").GetBoolean());
        }

        using (var preview = await SendAsync(HttpMethod.Post, previewPath, finalContent, apiKey: BusinessApiKey))
        {
            Assert.Equal(200, (int)preview.StatusCode);
            Assert.True((await ReadJsonAsync(preview)).GetProperty("isValid").GetBoolean());
        }

        content["version_reference"]![0]!["target_version"] = 2;
        content["content_hash"] = placeholderHash;
        var wrongVersionJson = content.ToJsonString();
        using (var wrongVersionDocument = JsonDocument.Parse(wrongVersionJson))
        {
            content["content_hash"] = BusinessModuleContentHasher.Compute(wrongVersionDocument.RootElement);
        }

        var wrongVersionContent = content.ToJsonString();
        using (var wrongVersionValidation = await SendAsync(
                   HttpMethod.Post,
                   validatePath,
                   wrongVersionContent,
                   apiKey: BusinessApiKey))
        {
            Assert.Equal(200, (int)wrongVersionValidation.StatusCode);
            var result = await ReadJsonAsync(wrongVersionValidation);
            Assert.False(result.GetProperty("isValid").GetBoolean());
            Assert.Contains(
                result.GetProperty("diagnostics").EnumerateArray(),
                item => item.GetProperty("code").GetString() == BusinessModuleContractConstants.BindingUnresolvable);
        }
    }

    [Fact]
    public async Task ValidateDraft_RequiresValidatePermitNotReadDraftPermit()
    {
        await Database.CreateBusinessPrincipalWithRoleAsync(
            "module.reader.cannot_validate",
            BusinessApiKey,
            BusinessRole);
        await Database.CreateResourcePolicyAsync(
            ApplicationId,
            "business_module",
            ModuleCode,
            "read_draft",
            "permit",
            BusinessRole);

        var validatePath = $"/api/v1/management/applications/{ApplicationCode}/business-modules/{ModuleCode}/versions/1/validate";
        using var response = await SendAsync(
            HttpMethod.Post,
            validatePath,
            BuildDraftContent(includeUnpublishedReference: false),
            apiKey: BusinessApiKey);

        Assert.Equal(403, (int)response.StatusCode);
    }

    [Fact]
    public async Task ValidateAndCompilePreview_RejectUnpublishedReferencesWithoutPublishing()
    {
        await Database.CreateBusinessPrincipalWithRoleAsync(
            "module.validator",
            BusinessApiKey,
            BusinessRole);
        await Database.CreateResourcePolicyAsync(
            ApplicationId,
            "business_module",
            ModuleCode,
            "validate",
            "permit",
            BusinessRole);
        var content = BuildDraftContent(includeUnpublishedReference: true);
        var validatePath = $"/api/v1/management/applications/{ApplicationCode}/business-modules/{ModuleCode}/versions/1/validate";
        var previewPath = $"/api/v1/management/applications/{ApplicationCode}/business-modules/{ModuleCode}/versions/1/compile-preview";

        using (var validation = await SendAsync(HttpMethod.Post, validatePath, content, apiKey: BusinessApiKey))
        {
            Assert.Equal(200, (int)validation.StatusCode);
            var result = await ReadJsonAsync(validation);
            Assert.False(result.GetProperty("isValid").GetBoolean());
            Assert.Contains(
                result.GetProperty("diagnostics").EnumerateArray(),
                item => item.GetProperty("code").GetString() == BusinessModuleContractConstants.BindingUnresolvable);
        }

        using (var preview = await SendAsync(HttpMethod.Post, previewPath, content, apiKey: BusinessApiKey))
        {
            Assert.Equal(200, (int)preview.StatusCode);
            var result = await ReadJsonAsync(preview);
            Assert.False(result.GetProperty("isValid").GetBoolean());
            Assert.False(result.TryGetProperty("artifact", out var artifact) && artifact.ValueKind != JsonValueKind.Null);
        }

        var repository = new PostgresBusinessModuleDraftRepository(Database.ConnectionString);
        Assert.Null(await repository.GetDraftAsync(ApplicationCode, ModuleCode, 1));
    }

    [Fact]
    public async Task GetPublication_RequiresExactA3Permit_AndReturnsImmutableSnapshot()
    {
        var publicationId = await SeedPublicationAsync();
        await Database.CreateBusinessPrincipalWithRoleAsync(
            "module.publication.reader",
            BusinessApiKey,
            BusinessRole);

        var path = $"/api/v1/management/applications/{ApplicationCode}/business-modules/{ModuleCode}/publications/{publicationId:D}";
        using (var denied = await SendAsync(HttpMethod.Get, path, apiKey: BusinessApiKey))
        {
            Assert.Equal(403, (int)denied.StatusCode);
        }

        await Database.CreateResourcePolicyAsync(
            ApplicationId,
            "business_module",
            ModuleCode,
            "read_publication",
            "permit",
            BusinessRole);

        using (var permitted = await SendAsync(HttpMethod.Get, path, apiKey: BusinessApiKey))
        {
            Assert.Equal(200, (int)permitted.StatusCode);
            var body = await ReadJsonAsync(permitted);
            Assert.Equal(publicationId, body.GetProperty("publicationId").GetGuid());
            Assert.Equal(ApplicationCode, body.GetProperty("applicationCode").GetString());
            Assert.Equal(ModuleCode, body.GetProperty("moduleCode").GetString());
            Assert.Equal(1, body.GetProperty("moduleVersion").GetInt32());
        }

        await Database.CreateResourcePolicyAsync(
            ApplicationId,
            "application",
            ApplicationCode,
            "access",
            "permit",
            BusinessRole);
        var activationPath = $"/api/v1/management/applications/{ApplicationCode}/business-modules/{ModuleCode}/activate";
        const string activationBody = """
            {
              "publication_id": "{{publication_id}}",
              "expected_activation_revision": 0
            }
            """;
        using (var deniedActivation = await SendAsync(
                   HttpMethod.Post,
                   activationPath,
                   activationBody.Replace("{{publication_id}}", publicationId.ToString("D"), StringComparison.Ordinal),
                   apiKey: BusinessApiKey))
        {
            Assert.Equal(403, (int)deniedActivation.StatusCode);
        }

        await Database.CreateResourcePolicyAsync(
            ApplicationId,
            "business_module",
            ModuleCode,
            "activate",
            "permit",
            BusinessRole);
        var activationJson = $$"""
            {
              "publication_id": "{{publicationId:D}}",
              "expected_activation_revision": 0
            }
            """;
        using (var activationResponse = await SendAsync(
                   HttpMethod.Post,
                   activationPath,
                   activationJson,
                   apiKey: BusinessApiKey))
        {
            Assert.Equal(200, (int)activationResponse.StatusCode);
            var activation = await ReadJsonAsync(activationResponse);
            Assert.Equal(publicationId, activation.GetProperty("publicationId").GetGuid());
            Assert.Equal(1, activation.GetProperty("activationRevision").GetInt64());
        }

        using (var staleActivation = await SendAsync(
                   HttpMethod.Post,
                   activationPath,
                   activationJson,
                   apiKey: BusinessApiKey))
        {
            Assert.Equal(409, (int)staleActivation.StatusCode);
        }

        var runtimePath = $"/api/v1/runtime/applications/{ApplicationCode}/business-modules/{ModuleCode}";
        using var runtime = await SendAsync(HttpMethod.Get, runtimePath, apiKey: BusinessApiKey);
        Assert.Equal(200, (int)runtime.StatusCode);
        var runtimeBody = await ReadJsonAsync(runtime);
        Assert.Equal(publicationId, runtimeBody.GetProperty("publication").GetProperty("publicationId").GetGuid());
        Assert.Equal(1, runtimeBody.GetProperty("activation").GetProperty("activationRevision").GetInt64());
    }

    [Fact]
    public async Task GetPublicationHistory_RequiresReadHistoryPermitAndReturnsBoundedExactSnapshots()
    {
        var publicationId = await SeedPublicationAsync();
        await Database.CreateBusinessPrincipalWithRoleAsync(
            "module.history.reader",
            BusinessApiKey,
            BusinessRole);

        var path = $"/api/v1/management/applications/{ApplicationCode}/business-modules/{ModuleCode}/history";
        using (var denied = await SendAsync(HttpMethod.Get, path, apiKey: BusinessApiKey))
        {
            Assert.Equal(403, (int)denied.StatusCode);
        }

        await Database.CreateResourcePolicyAsync(
            ApplicationId,
            "business_module",
            ModuleCode,
            "read_history",
            "permit",
            BusinessRole);

        using (var permitted = await SendAsync(HttpMethod.Get, path, apiKey: BusinessApiKey))
        {
            Assert.Equal(200, (int)permitted.StatusCode);
            var history = await ReadJsonAsync(permitted);
            var publication = Assert.Single(history.EnumerateArray());
            Assert.Equal(publicationId, publication.GetProperty("publicationId").GetGuid());
            Assert.Equal(ApplicationCode, publication.GetProperty("applicationCode").GetString());
            Assert.Equal(ModuleCode, publication.GetProperty("moduleCode").GetString());
            Assert.Equal(1, publication.GetProperty("moduleVersion").GetInt32());
        }

        using var invalidLimit = await SendAsync(
            HttpMethod.Get,
            path + "?limit=" + (BusinessModuleContractConstants.MaxPublicationHistoryItems + 1),
            apiKey: BusinessApiKey);
        Assert.Equal(400, (int)invalidLimit.StatusCode);
    }

    [Fact]
    public async Task GetPublication_RequiresReadPublicationPermitAndEnforcesModuleScope()
    {
        var publicationId = await SeedPublicationAsync();
        await Database.CreateBusinessPrincipalWithRoleAsync(
            "module.publication.reader",
            BusinessApiKey,
            BusinessRole);

        var path = $"/api/v1/management/applications/{ApplicationCode}/business-modules/{ModuleCode}/publications/{publicationId:D}";
        using (var denied = await SendAsync(HttpMethod.Get, path, apiKey: BusinessApiKey))
        {
            Assert.Equal(403, (int)denied.StatusCode);
        }

        await Database.CreateResourcePolicyAsync(
            ApplicationId,
            "business_module",
            ModuleCode,
            "read_publication",
            "permit",
            BusinessRole);

        using (var permitted = await SendAsync(HttpMethod.Get, path, apiKey: BusinessApiKey))
        {
            Assert.Equal(200, (int)permitted.StatusCode);
            var publication = await ReadJsonAsync(permitted);
            Assert.Equal(publicationId, publication.GetProperty("publicationId").GetGuid());
            Assert.Equal(ModuleCode, publication.GetProperty("moduleCode").GetString());
        }

        await Database.CreateResourcePolicyAsync(
            ApplicationId,
            "business_module",
            "different_module",
            "read_publication",
            "permit",
            BusinessRole);
        var crossModulePath = $"/api/v1/management/applications/{ApplicationCode}/business-modules/different_module/publications/{publicationId:D}";
        using var crossModule = await SendAsync(HttpMethod.Get, crossModulePath, apiKey: BusinessApiKey);
        Assert.Equal(404, (int)crossModule.StatusCode);
    }

    private async Task<Guid> SeedPublicationAsync()
    {
        using var contentDocument = JsonDocument.Parse("{}");
        var contentHash = BusinessModuleContentHasher.Compute(contentDocument.RootElement);
        var artifactHash = "sha256:" + new string('a', 64);
        var moduleId = Guid.NewGuid();
        var moduleVersionId = Guid.NewGuid();

        await using (var connection = new NpgsqlConnection(Database.ConnectionString))
        {
            await connection.OpenAsync();
            await using var transaction = await connection.BeginTransactionAsync();
            await using (var moduleInsert = new NpgsqlCommand(
                """
                INSERT INTO business_module.module (id, application_code, module_code, current_version)
                VALUES (@module_id, @application_code, @module_code, 1)
                """,
                connection,
                transaction))
            {
                moduleInsert.Parameters.AddWithValue("module_id", moduleId);
                moduleInsert.Parameters.AddWithValue("application_code", ApplicationCode);
                moduleInsert.Parameters.AddWithValue("module_code", ModuleCode);
                await moduleInsert.ExecuteNonQueryAsync();
            }

            await using (var versionInsert = new NpgsqlCommand(
                """
                INSERT INTO business_module.module_version
                    (id, module_id, module_version, status, draft_revision, content, content_hash)
                VALUES (@version_id, @module_id, 1, 'Ready', 1, '{}'::jsonb, @content_hash)
                """,
                connection,
                transaction))
            {
                versionInsert.Parameters.AddWithValue("version_id", moduleVersionId);
                versionInsert.Parameters.AddWithValue("module_id", moduleId);
                versionInsert.Parameters.AddWithValue("content_hash", contentHash);
                await versionInsert.ExecuteNonQueryAsync();
            }
            await transaction.CommitAsync();
        }

        var publicationId = Guid.NewGuid();
        using var snapshot = JsonDocument.Parse(
            $$"""
            {
              "schema_version": "1.1.0",
              "application_code": "{{ApplicationCode}}",
              "module_code": "{{ModuleCode}}",
              "module_version": 1,
              "content_hash": "{{contentHash}}"
            }
            """);
        var repository = new PostgresBusinessModulePublicationRepository(Database.ConnectionString);
        await repository.PublishAsync(new BusinessModulePublicationWriteRequest(
            publicationId,
            ApplicationCode,
            ModuleCode,
            1,
            1,
            BusinessModuleContractConstants.SchemaVersion,
            BusinessModuleContractConstants.CompilerVersion,
            contentHash,
            artifactHash,
            snapshot.RootElement,
            null));
        return publicationId;
    }

    private string BuildDraftSaveRequest(
        bool includeUnpublishedReference,
        long expectedDraftRevision = 0,
        int draftRevision = 1)
    {
        var content = BuildDraftContent(includeUnpublishedReference, draftRevision);
        using var document = JsonDocument.Parse(content);
        var hash = BusinessModuleContentHasher.Compute(document.RootElement);
        return $$"""
            {
              "expected_draft_revision": {{expectedDraftRevision}},
              "content": {{content}},
              "content_hash": "{{hash}}"
            }
            """;
    }

    private string BuildDraftContent(bool includeUnpublishedReference, int draftRevision = 1)
    {
        const string placeholder = "sha256:aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";
        var references = includeUnpublishedReference
            ? """[{"target_type":"entity","target_code":"missing_customer","target_version":1,"mapping_version":1,"target_artifact_hash":"sha256:aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa"}]"""
            : "[]";
        var json = $$"""
            {
              "schema_version": "1.1.0",
              "application_code": "{{ApplicationCode}}",
              "module_code": "{{ModuleCode}}",
              "name": "订单中心",
              "module_version": 1,
              "status": "Draft",
              "draft_revision": {{draftRevision}},
              "version_reference": {{references}},
              "content_hash": "{{placeholder}}",
              "updated_at": "2027-01-01T00:00:00Z"
            }
            """;
        using var document = JsonDocument.Parse(json);
        var hash = BusinessModuleContentHasher.Compute(document.RootElement);
        return json.Replace(
            $"\"content_hash\": \"{placeholder}\"",
            $"\"content_hash\": \"{hash}\"",
            StringComparison.Ordinal);
    }

    private async Task<string> SeedDraftAsync()
    {
        using var document = JsonDocument.Parse("""{"some":"value"}""");
        var hash = BusinessModuleContentHasher.Compute(document.RootElement);
        var repository = new PostgresBusinessModuleDraftRepository(Database.ConnectionString);
        await repository.SaveDraftAsync(new BusinessModuleDraftWriteRequest(
            ApplicationCode,
            ModuleCode,
            1,
            0,
            document.RootElement,
            hash));
        return hash;
    }
}
