using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using LowCodePlatform.Authorization.Application.Abstractions;
using LowCodePlatform.Authorization.Contracts;
using LowCodePlatform.Infrastructure.Ui;
using Npgsql;
using LowCodePlatform.Ui.IntegrationTests.Support;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Xunit;

namespace LowCodePlatform.Ui.IntegrationTests;

public sealed class UiDefinitionApiTests : UiApiTestBase
{
    private const string DesignerApiKey = "ui-designer-platform-admin-key";
    private const string DesignerRole = "platform_admin";
    private const string BusinessRole = "sales_user";

    [Fact]
    public async Task Get_WithoutAuthentication_Returns401()
    {
        using var response = await SendAsync(
            HttpMethod.Get,
            PagePath("sales_order_list"),
            apiKey: null);

        Assert.Equal(401, (int)response.StatusCode);
    }

    [Fact]
    public async Task Get_MissingDefinition_Returns404()
    {
        using var response = await SendAsync(HttpMethod.Get, PagePath("sales_order_list"));

        await AssertErrorAsync(response, 404, "UI_DEFINITION_NOT_FOUND");
    }

    [Fact]
    public async Task Publish_PublishedDefinition_RuntimeServesOnlyPublished_AndEditRevertsToDraft()
    {
        const string businessKey = "ui-business-principal-key-001";
        var designerKey = await SeedDesignerPrincipalAsync("sales_order_list");
        await Database.CreateBusinessPrincipalWithRoleAsync("ui.business", businessKey, BusinessRole);
        await GrantApplicationAccessAsync(ApplicationId, ApplicationCode, BusinessRole);
        await GrantPageActionAsync(ApplicationId, "sales_order_list", AuthorizationContractConstants.ActionRead, BusinessRole);
        var definition = ParseValidDefinition();

        using (var createResponse = await SendAsync(
                   HttpMethod.Put,
                   PagePath("sales_order_list"),
                   SaveBody(0, definition.ToJsonString()),
                   apiKey: designerKey))
        {
            Assert.Equal(201, (int)createResponse.StatusCode);
            var created = await ReadJsonAsync(createResponse);
            Assert.Equal("draft", created.GetProperty("status").GetString());
        }

        // Draft is not readable on the runtime surface.
        using (var draftResponse = await SendAsync(
                   HttpMethod.Get,
                   RuntimePagePath("sales_order_list"),
                   apiKey: businessKey))
        {
            await AssertErrorAsync(draftResponse, 404, "UI_DEFINITION_NOT_PUBLISHED");
        }

        // Explicit publish makes the exact revision readable.
        string publishedHash;
        using (var publishResponse = await SendAsync(
                   HttpMethod.Post,
                   PublishPath("sales_order_list"),
                   """{ "expected_revision": 1 }""",
                   apiKey: designerKey))
        {
            Assert.Equal(200, (int)publishResponse.StatusCode);
            var published = await ReadJsonAsync(publishResponse);
            Assert.Equal("published", published.GetProperty("status").GetString());
            Assert.Equal(1, published.GetProperty("revision").GetInt64());
            publishedHash = published.GetProperty("content_hash").GetString()!;
        }

        var uiStore = Services.GetRequiredService<UiDefinitionStore>();
        var immutableRevision1 = await uiStore.GetPublishedVersionAsync(ApplicationCode, "sales_order_list", 1);
        Assert.NotNull(immutableRevision1);
        Assert.Equal(publishedHash, immutableRevision1!.ContentHash);
        Assert.Equal("销售订单", immutableRevision1!.Content.GetProperty("title").GetString());

        await using (var connection = new NpgsqlConnection(Database.ConnectionString))
        {
            await connection.OpenAsync();
            await using var updateSnapshot = new NpgsqlCommand(
                """
                UPDATE ui.ui_definition_publication
                SET content_hash = @hash
                WHERE application_id = @application_id AND page_id = @page_id AND revision = 1
                """,
                connection);
            updateSnapshot.Parameters.AddWithValue("hash", "sha256:" + new string('f', 64));
            updateSnapshot.Parameters.AddWithValue("application_id", ApplicationId);
            updateSnapshot.Parameters.AddWithValue("page_id", "sales_order_list");
            await Assert.ThrowsAsync<PostgresException>(() => updateSnapshot.ExecuteNonQueryAsync());

            await using var deleteSnapshot = new NpgsqlCommand(
                """
                DELETE FROM ui.ui_definition_publication
                WHERE application_id = @application_id AND page_id = @page_id AND revision = 1
                """,
                connection);
            deleteSnapshot.Parameters.AddWithValue("application_id", ApplicationId);
            deleteSnapshot.Parameters.AddWithValue("page_id", "sales_order_list");
            await Assert.ThrowsAsync<PostgresException>(() => deleteSnapshot.ExecuteNonQueryAsync());
        }

        using (var runtimeResponse = await SendAsync(
                   HttpMethod.Get,
                   RuntimePagePath("sales_order_list"),
                   apiKey: businessKey))
        {
            Assert.Equal(200, (int)runtimeResponse.StatusCode);
            var fetched = await ReadJsonAsync(runtimeResponse);
            Assert.Equal("sales_order_list", fetched.GetProperty("page_id").GetString());
            Assert.Equal("published", fetched.GetProperty("status").GetString());
            Assert.Equal(1, fetched.GetProperty("revision").GetInt64());
            Assert.Equal(publishedHash, fetched.GetProperty("content_hash").GetString());
            Assert.True(JsonNode.DeepEquals(
                JsonNode.Parse(fetched.GetProperty("content").GetRawText()),
                definition));
        }

        // Editing a published definition immediately invalidates the runtime definition: the
        // transitional gate has no previous-version fallback.
        var updatedDefinition = ParseValidDefinition();
        updatedDefinition["title"] = "销售订单（修订）";
        updatedDefinition["version"] = 2;
        using (var updateResponse = await SendAsync(
                   HttpMethod.Put,
                   PagePath("sales_order_list"),
                   SaveBody(1, updatedDefinition.ToJsonString()),
                   apiKey: designerKey))
        {
            Assert.Equal(200, (int)updateResponse.StatusCode);
            var updated = await ReadJsonAsync(updateResponse);
            Assert.Equal(2, updated.GetProperty("revision").GetInt64());
            Assert.Equal("draft", updated.GetProperty("status").GetString());
        }

        var retainedRevision1 = await uiStore.GetPublishedVersionAsync(ApplicationCode, "sales_order_list", 1);
        Assert.NotNull(retainedRevision1);
        Assert.Equal(publishedHash, retainedRevision1!.ContentHash);
        Assert.Equal("销售订单", retainedRevision1!.Content.GetProperty("title").GetString());
        Assert.Null(await uiStore.GetPublishedVersionAsync(ApplicationCode, "sales_order_list", 2));

        using (var invalidatedResponse = await SendAsync(
                   HttpMethod.Get,
                   RuntimePagePath("sales_order_list"),
                   apiKey: businessKey))
        {
            await AssertErrorAsync(invalidatedResponse, 404, "UI_DEFINITION_NOT_PUBLISHED");
        }

        using (var republishResponse = await SendAsync(
                   HttpMethod.Post,
                   PublishPath("sales_order_list"),
                   """{ "expected_revision": 2 }""",
                   apiKey: designerKey))
        {
            Assert.Equal(200, (int)republishResponse.StatusCode);
            Assert.Equal("published", (await ReadJsonAsync(republishResponse)).GetProperty("status").GetString());
        }

        var immutableRevision2 = await uiStore.GetPublishedVersionAsync(ApplicationCode, "sales_order_list", 2);
        Assert.NotNull(immutableRevision2);
        Assert.Equal("published", immutableRevision2!.Status);
        Assert.Equal("销售订单（修订）", immutableRevision2!.Content.GetProperty("title").GetString());
        Assert.NotEqual(immutableRevision1!.ContentHash, immutableRevision2!.ContentHash);

        using (var runtimeAgain = await SendAsync(
                   HttpMethod.Get,
                   RuntimePagePath("sales_order_list"),
                   apiKey: businessKey))
        {
            Assert.Equal(200, (int)runtimeAgain.StatusCode);
            var fetched = await ReadJsonAsync(runtimeAgain);
            Assert.Equal(2, fetched.GetProperty("revision").GetInt64());
            Assert.Equal("销售订单（修订）", fetched.GetProperty("content").GetProperty("title").GetString());
        }
    }

    [Fact]
    public async Task Publish_RevisionMismatch_Returns409_WithCurrentRevision_AndStaysDraft()
    {
        var designerKey = await SeedDesignerPrincipalAsync("sales_order_list");
        using (var createResponse = await SendAsync(
                   HttpMethod.Put,
                   PagePath("sales_order_list"),
                   SaveBody(0, ParseValidDefinition().ToJsonString()),
                   apiKey: designerKey))
        {
            Assert.Equal(201, (int)createResponse.StatusCode);
        }

        using var publishResponse = await SendAsync(
            HttpMethod.Post,
            PublishPath("sales_order_list"),
            """{ "expected_revision": 5 }""",
            apiKey: designerKey);

        var body = await AssertErrorAsync(publishResponse, 409, "UI_REVISION_CONFLICT");
        Assert.Equal(1, body.GetProperty("current_revision").GetInt64());

        using var getResponse = await SendAsync(HttpMethod.Get, PagePath("sales_order_list"), apiKey: designerKey);
        Assert.Equal(200, (int)getResponse.StatusCode);
        Assert.Equal("draft", (await ReadJsonAsync(getResponse)).GetProperty("status").GetString());
    }

    [Fact]
    public async Task Publish_MissingPage_Returns404()
    {
        var designerKey = await SeedDesignerPrincipalAsync("sales_order_list");
        using var response = await SendAsync(
            HttpMethod.Post,
            PublishPath("sales_order_list"),
            """{ "expected_revision": 1 }""",
            apiKey: designerKey);

        await AssertErrorAsync(response, 404, "UI_DEFINITION_NOT_FOUND");
    }

    [Fact]
    public async Task Publish_InvalidStoredDefinition_Returns422_AndStaysDraft()
    {
        var designerKey = await SeedDesignerPrincipalAsync("sales_order_list");
        using (var createResponse = await SendAsync(
                   HttpMethod.Put,
                   PagePath("sales_order_list"),
                   SaveBody(0, ParseValidDefinition().ToJsonString()),
                   apiKey: designerKey))
        {
            Assert.Equal(201, (int)createResponse.StatusCode);
        }

        // Simulate a stored revision that no longer passes validation (e.g. validator change).
        await Database.ExecuteSqlAsync(
            "UPDATE ui.ui_definition SET content = '{\"schema_version\":\"1.0.0\"}'::jsonb WHERE page_id = 'sales_order_list'");

        using var publishResponse = await SendAsync(
            HttpMethod.Post,
            PublishPath("sales_order_list"),
            """{ "expected_revision": 1 }""",
            apiKey: designerKey);

        var body = await AssertErrorAsync(publishResponse, 422, "UI_DEFINITION_INVALID");
        Assert.True(body.GetProperty("diagnostics").GetArrayLength() > 0);

        using var getResponse = await SendAsync(HttpMethod.Get, PagePath("sales_order_list"), apiKey: designerKey);
        Assert.Equal("draft", (await ReadJsonAsync(getResponse)).GetProperty("status").GetString());
    }

    [Fact]
    public async Task Publish_ByBusinessPrincipal_Returns403AdminRequired_AndAnonymous401()
    {
        const string businessKey = "ui-business-principal-key-publish";
        var designerKey = await SeedDesignerPrincipalAsync("sales_order_list");
        await Database.CreateBusinessPrincipalAsync("ui.business.publish", businessKey);
        using (var createResponse = await SendAsync(
                   HttpMethod.Put,
                   PagePath("sales_order_list"),
                   SaveBody(0, ParseValidDefinition().ToJsonString()),
                   apiKey: designerKey))
        {
            Assert.Equal(201, (int)createResponse.StatusCode);
        }

        using (var businessResponse = await SendAsync(
                   HttpMethod.Post,
                   PublishPath("sales_order_list"),
                   """{ "expected_revision": 1 }""",
                   apiKey: businessKey))
        {
            await AssertErrorAsync(businessResponse, 403, "AUTH_ADMIN_PERMISSION_REQUIRED");
        }

        using (var anonymousResponse = await SendAsync(
                   HttpMethod.Post,
                   PublishPath("sales_order_list"),
                   """{ "expected_revision": 1 }""",
                   apiKey: null))
        {
            Assert.Equal(401, (int)anonymousResponse.StatusCode);
        }

        using (var invalidBody = await SendAsync(
                   HttpMethod.Post,
                   PublishPath("sales_order_list"),
                   """{ }""",
                   apiKey: designerKey))
        {
            await AssertErrorAsync(invalidBody, 400, "INVALID_REQUEST");
        }
    }

    [Fact]
    public async Task RuntimeGet_ArchivedApplication_IsUnavailableEvenWithValidPolicies()
    {
        const string businessKey = "ui-business-principal-key-archived";
        var designerKey = await SeedDesignerPrincipalAsync("archived_page");
        await Database.CreateBusinessPrincipalWithRoleAsync("ui.business.archived", businessKey, BusinessRole);
        await GrantApplicationAccessAsync(ApplicationId, ApplicationCode, BusinessRole);
        await GrantPageActionAsync(ApplicationId, "archived_page", AuthorizationContractConstants.ActionRead, BusinessRole);

        var definition = ParseValidDefinition();
        definition["page_id"] = "archived_page";
        using (var createResponse = await SendAsync(
                   HttpMethod.Put,
                   PagePath("archived_page"),
                   SaveBody(0, definition.ToJsonString()),
                   apiKey: designerKey))
        {
            Assert.Equal(201, (int)createResponse.StatusCode);
        }

        using (var publishResponse = await SendAsync(
                   HttpMethod.Post,
                   PublishPath("archived_page"),
                   """{ "expected_revision": 1 }""",
                   apiKey: designerKey))
        {
            Assert.Equal(200, (int)publishResponse.StatusCode);
        }

        await Database.ExecuteSqlAsync(
            "UPDATE definition.application SET status = 'archived' WHERE application_code = 'sales_demo'");

        using var response = await SendAsync(
            HttpMethod.Get,
            RuntimePagePath("archived_page"),
            apiKey: businessKey);
        await AssertErrorAsync(response, 404, "APPLICATION_NOT_FOUND");
    }

    [Fact]
    public async Task RuntimeGet_WithoutApplicationAccess_Returns403ApplicationAccessDenied_EvenWithPageRead()
    {
        const string businessKey = "ui-business-principal-key-no-app";
        var designerKey = await SeedDesignerPrincipalAsync("sales_order_list");
        await Database.CreateBusinessPrincipalWithRoleAsync("ui.business.noapp", businessKey, BusinessRole);
        // Deliberately grant page.read WITHOUT application.access.
        await GrantPageActionAsync(ApplicationId, "sales_order_list", AuthorizationContractConstants.ActionRead, BusinessRole);

        var definition = ParseValidDefinition();
        using (var createResponse = await SendAsync(
                   HttpMethod.Put,
                   PagePath("sales_order_list"),
                   SaveBody(0, definition.ToJsonString()),
                   apiKey: designerKey))
        {
            Assert.Equal(201, (int)createResponse.StatusCode);
        }

        using (var publishResponse = await SendAsync(
                   HttpMethod.Post,
                   PublishPath("sales_order_list"),
                   """{ "expected_revision": 1 }""",
                   apiKey: designerKey))
        {
            Assert.Equal(200, (int)publishResponse.StatusCode);
        }

        foreach (var pageId in new[] { "sales_order_list", "missing_page" })
        {
            using var response = await SendAsync(
                HttpMethod.Get,
                RuntimePagePath(pageId),
                apiKey: businessKey);
            await AssertErrorAsync(response, 403, AuthorizationErrorCodes.ApplicationAccessDenied);
            var raw = await response.Content.ReadAsStringAsync();
            Assert.DoesNotContain("content_hash", raw, StringComparison.Ordinal);
            Assert.DoesNotContain("schema_version", raw, StringComparison.Ordinal);
            Assert.DoesNotContain("销售订单", raw, StringComparison.Ordinal);
        }

        // Management read stays platform-admin only.
        using var managementResponse = await SendAsync(
            HttpMethod.Get,
            PagePath("sales_order_list"),
            apiKey: businessKey);
        await AssertErrorAsync(managementResponse, 403, AuthorizationErrorCodes.AdminPermissionRequired);
    }

    [Fact]
    public async Task RuntimeGet_WithAppAccessButNoPageRead_Returns403PageAccessDenied_WithoutExistenceLeak()
    {
        const string businessKey = "ui-business-principal-key-no-page-read";
        var designerKey = await SeedDesignerPrincipalAsync("published_page", "draft_page");
        await Database.CreateBusinessPrincipalWithRoleAsync("ui.business.nopage", businessKey, BusinessRole);
        await GrantApplicationAccessAsync(ApplicationId, ApplicationCode, BusinessRole);

        var publishedDefinition = ParseValidDefinition();
        publishedDefinition["page_id"] = "published_page";
        using (var createPublished = await SendAsync(
                   HttpMethod.Put,
                   PagePath("published_page"),
                   SaveBody(0, publishedDefinition.ToJsonString()),
                   apiKey: designerKey))
        {
            Assert.Equal(201, (int)createPublished.StatusCode);
        }

        using (var publishPublished = await SendAsync(
                   HttpMethod.Post,
                   PublishPath("published_page"),
                   """{ "expected_revision": 1 }""",
                   apiKey: designerKey))
        {
            Assert.Equal(200, (int)publishPublished.StatusCode);
        }

        using (var createDraft = await SendAsync(
                   HttpMethod.Put,
                   PagePath("draft_page"),
                   SaveBody(0, BuildMinimalDefinition("draft_page", "core.text")),
                   apiKey: designerKey))
        {
            Assert.Equal(201, (int)createDraft.StatusCode);
        }

        foreach (var pageId in new[] { "published_page", "draft_page", "missing_page" })
        {
            using var response = await SendAsync(
                HttpMethod.Get,
                RuntimePagePath(pageId),
                apiKey: businessKey);
            await AssertErrorAsync(response, 403, AuthorizationErrorCodes.PageAccessDenied);
            var raw = await response.Content.ReadAsStringAsync();
            Assert.DoesNotContain("content_hash", raw, StringComparison.Ordinal);
            Assert.DoesNotContain("schema_version", raw, StringComparison.Ordinal);
            Assert.DoesNotContain("销售订单", raw, StringComparison.Ordinal);
            Assert.DoesNotContain("详情页", raw, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task RuntimeGet_CrossApplicationDeniedWithoutContent()
    {
        const string businessKey = "ui-business-principal-key-cross";
        var otherAppId = await Database.SeedApplicationAsync("other_app", "其他应用");
        var designerKey = await SeedDesignerPrincipalAsync("sales_order_list");
        await GrantDesignerAccessAsync(otherAppId, "other_app", DesignerRole, "other_page");

        await Database.CreateBusinessPrincipalWithRoleAsync("ui.business.cross", businessKey, BusinessRole);
        await GrantApplicationAccessAsync(ApplicationId, ApplicationCode, BusinessRole);
        await GrantPageActionAsync(ApplicationId, "sales_order_list", AuthorizationContractConstants.ActionRead, BusinessRole);
        // Deliberately grant page.read on other_app/other_page WITHOUT application.access on other_app.
        await GrantPageActionAsync(otherAppId, "other_page", AuthorizationContractConstants.ActionRead, BusinessRole);

        var definition = ParseValidDefinition();
        using (var createOwn = await SendAsync(
                   HttpMethod.Put,
                   PagePath("sales_order_list"),
                   SaveBody(0, definition.ToJsonString()),
                   apiKey: designerKey))
        {
            Assert.Equal(201, (int)createOwn.StatusCode);
        }

        using (var publishOwn = await SendAsync(
                   HttpMethod.Post,
                   PublishPath("sales_order_list"),
                   """{ "expected_revision": 1 }""",
                   apiKey: designerKey))
        {
            Assert.Equal(200, (int)publishOwn.StatusCode);
        }

        var otherDefinition = ParseValidDefinition();
        otherDefinition["application_id"] = "other_app";
        otherDefinition["page_id"] = "other_page";
        using (var createOther = await SendAsync(
                   HttpMethod.Put,
                   "/api/v1/management/applications/other_app/ui-definitions/other_page",
                   SaveBody(0, otherDefinition.ToJsonString()),
                   apiKey: designerKey))
        {
            Assert.Equal(201, (int)createOther.StatusCode);
        }

        using (var publishOther = await SendAsync(
                   HttpMethod.Post,
                   "/api/v1/management/applications/other_app/ui-definitions/other_page/publish",
                   """{ "expected_revision": 1 }""",
                   apiKey: designerKey))
        {
            Assert.Equal(200, (int)publishOther.StatusCode);
        }

        using (var allowed = await SendAsync(
                   HttpMethod.Get,
                   RuntimePagePath("sales_order_list"),
                   apiKey: businessKey))
        {
            Assert.Equal(200, (int)allowed.StatusCode);
        }

        using (var denied = await SendAsync(
                   HttpMethod.Get,
                   "/api/v1/runtime/applications/other_app/ui-definitions/other_page",
                   apiKey: businessKey))
        {
            await AssertErrorAsync(denied, 403, AuthorizationErrorCodes.ApplicationAccessDenied);
            var raw = await denied.Content.ReadAsStringAsync();
            Assert.DoesNotContain("content_hash", raw, StringComparison.Ordinal);
            Assert.DoesNotContain("schema_version", raw, StringComparison.Ordinal);
            Assert.DoesNotContain("销售订单", raw, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task RuntimeGet_MultiRoleDenyOverridesPermit()
    {
        const string businessKey = "ui-business-principal-key-multirole";
        const string permitRole = "role_permit";
        const string denyRole = "role_deny";

        var designerKey = await SeedDesignerPrincipalAsync("sales_order_list");
        var principalId = await Database.CreateBusinessPrincipalAsync("ui.business.multirole", businessKey);
        await Database.CreateRoleAsync(permitRole);
        await Database.CreateRoleAsync(denyRole);
        await Database.AssignRoleAsync(principalId, permitRole);
        await Database.AssignRoleAsync(principalId, denyRole);

        var appPermitId = await Database.CreateResourcePolicyAsync(
            ApplicationId,
            AuthorizationContractConstants.ResourceTypeApplication,
            ApplicationCode,
            AuthorizationContractConstants.ActionAccess,
            AuthorizationContractConstants.EffectPermit,
            permitRole);
        var pagePermitId = await Database.CreateResourcePolicyAsync(
            ApplicationId,
            AuthorizationContractConstants.ResourceTypePage,
            "sales_order_list",
            AuthorizationContractConstants.ActionRead,
            AuthorizationContractConstants.EffectPermit,
            permitRole);
        var pageDenyId = await Database.CreateResourcePolicyAsync(
            ApplicationId,
            AuthorizationContractConstants.ResourceTypePage,
            "sales_order_list",
            AuthorizationContractConstants.ActionRead,
            AuthorizationContractConstants.EffectDeny,
            denyRole);

        using (var createResponse = await SendAsync(
                   HttpMethod.Put,
                   PagePath("sales_order_list"),
                   SaveBody(0, ParseValidDefinition().ToJsonString()),
                   apiKey: designerKey))
        {
            Assert.Equal(201, (int)createResponse.StatusCode);
        }

        using (var publishResponse = await SendAsync(
                   HttpMethod.Post,
                   PublishPath("sales_order_list"),
                   """{ "expected_revision": 1 }""",
                   apiKey: designerKey))
        {
            Assert.Equal(200, (int)publishResponse.StatusCode);
        }

        using (var pageDenied = await SendAsync(
                   HttpMethod.Get,
                   RuntimePagePath("sales_order_list"),
                   apiKey: businessKey))
        {
            await AssertErrorAsync(pageDenied, 403, AuthorizationErrorCodes.PageAccessDenied);
            var raw = await pageDenied.Content.ReadAsStringAsync();
            Assert.DoesNotContain(appPermitId.ToString("D"), raw, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(pagePermitId.ToString("D"), raw, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(pageDenyId.ToString("D"), raw, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("销售订单", raw, StringComparison.Ordinal);
        }

        // Application-level deny also overrides permit.
        var appDenyId = await Database.CreateResourcePolicyAsync(
            ApplicationId,
            AuthorizationContractConstants.ResourceTypeApplication,
            ApplicationCode,
            AuthorizationContractConstants.ActionAccess,
            AuthorizationContractConstants.EffectDeny,
            denyRole);

        using (var appDenied = await SendAsync(
                   HttpMethod.Get,
                   RuntimePagePath("sales_order_list"),
                   apiKey: businessKey))
        {
            await AssertErrorAsync(appDenied, 403, AuthorizationErrorCodes.ApplicationAccessDenied);
            var raw = await appDenied.Content.ReadAsStringAsync();
            Assert.DoesNotContain(appDenyId.ToString("D"), raw, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(appPermitId.ToString("D"), raw, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("销售订单", raw, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task RuntimeGet_ExactDepartmentScope_AllowsMatchingAndDeniesOther()
    {
        const string businessKey = "ui-business-principal-key-dept";
        var deptA = await Database.CreateDepartmentAsync("dept_a", "部门A");
        var deptB = await Database.CreateDepartmentAsync("dept_b", "部门B");
        var designerKey = await SeedDesignerPrincipalAsync("sales_order_list");

        var principalId = await Database.CreateBusinessPrincipalAsync("ui.business.dept", businessKey);
        await Database.CreateRoleAsync(BusinessRole);
        await Database.AssignRoleAsync(principalId, BusinessRole, scopeDepartmentId: null);
        await Database.AddDepartmentMembershipAsync(principalId, deptA, isPrimary: true);
        await Database.AddDepartmentMembershipAsync(principalId, deptB, isPrimary: false);

        await GrantApplicationAccessAsync(ApplicationId, ApplicationCode, BusinessRole);
        await Database.CreateResourcePolicyAsync(
            ApplicationId,
            AuthorizationContractConstants.ResourceTypePage,
            "sales_order_list",
            AuthorizationContractConstants.ActionRead,
            AuthorizationContractConstants.EffectPermit,
            BusinessRole,
            departmentScope: AuthorizationContractConstants.DepartmentScopeExactDepartment,
            departmentId: deptA);

        using (var createResponse = await SendAsync(
                   HttpMethod.Put,
                   PagePath("sales_order_list"),
                   SaveBody(0, ParseValidDefinition().ToJsonString()),
                   apiKey: designerKey))
        {
            Assert.Equal(201, (int)createResponse.StatusCode);
        }

        using (var publishResponse = await SendAsync(
                   HttpMethod.Post,
                   PublishPath("sales_order_list"),
                   """{ "expected_revision": 1 }""",
                   apiKey: designerKey))
        {
            Assert.Equal(200, (int)publishResponse.StatusCode);
        }

        using (var allowed = await SendWithDepartmentAsync(
                   HttpMethod.Get,
                   RuntimePagePath("sales_order_list"),
                   businessKey,
                   deptA))
        {
            Assert.Equal(200, (int)allowed.StatusCode);
        }

        using (var denied = await SendWithDepartmentAsync(
                   HttpMethod.Get,
                   RuntimePagePath("sales_order_list"),
                   businessKey,
                   deptB))
        {
            await AssertErrorAsync(denied, 403, AuthorizationErrorCodes.PageAccessDenied);
            var raw = await denied.Content.ReadAsStringAsync();
            Assert.DoesNotContain("content_hash", raw, StringComparison.Ordinal);
            Assert.DoesNotContain("销售订单", raw, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task RuntimeGet_PolicyRevocation_InvalidatesCacheImmediately()
    {
        const string businessKey = "ui-business-principal-key-revoke";
        var designerKey = await SeedDesignerPrincipalAsync("sales_order_list");
        await Database.CreateBusinessPrincipalWithRoleAsync("ui.business.revoke", businessKey, BusinessRole);
        await GrantApplicationAccessAsync(ApplicationId, ApplicationCode, BusinessRole);

        // Create the page.read policy via the management HTTP API so we capture its policy_id.
        long currentRevision;
        using (var listBefore = await SendAsync(
                   HttpMethod.Get,
                   $"/api/v1/management/applications/{ApplicationCode}/resource-policies"))
        {
            Assert.Equal(200, (int)listBefore.StatusCode);
            currentRevision = (await ReadJsonAsync(listBefore)).GetProperty("revision").GetInt64();
        }

        Guid pageReadPolicyId;
        long afterCreateRevision;
        using (var createPolicy = await SendAsync(
                   HttpMethod.Post,
                   $"/api/v1/management/applications/{ApplicationCode}/resource-policies",
                   $$"""
                   {
                     "resource_type": "page",
                     "resource_id": "sales_order_list",
                     "action": "read",
                     "effect": "permit",
                     "subject_type": "role",
                     "subject_id": "{{BusinessRole}}",
                     "department_scope": "global",
                     "department_id": null,
                     "expected_revision": {{currentRevision}}
                   }
                   """))
        {
            Assert.Equal(201, (int)createPolicy.StatusCode);
            var created = await ReadJsonAsync(createPolicy);
            pageReadPolicyId = created.GetProperty("policy").GetProperty("policy_id").GetGuid();
            afterCreateRevision = created.GetProperty("revision").GetInt64();
        }

        using (var createPage = await SendAsync(
                   HttpMethod.Put,
                   PagePath("sales_order_list"),
                   SaveBody(0, ParseValidDefinition().ToJsonString()),
                   apiKey: designerKey))
        {
            Assert.Equal(201, (int)createPage.StatusCode);
        }

        using (var publishPage = await SendAsync(
                   HttpMethod.Post,
                   PublishPath("sales_order_list"),
                   """{ "expected_revision": 1 }""",
                   apiKey: designerKey))
        {
            Assert.Equal(200, (int)publishPage.StatusCode);
        }

        // Warm the authorization cache with a permitted read.
        using (var allowed = await SendAsync(
                   HttpMethod.Get,
                   RuntimePagePath("sales_order_list"),
                   apiKey: businessKey))
        {
            Assert.Equal(200, (int)allowed.StatusCode);
        }

        // Revoke page.read via management HTTP API.
        using (var revokeResponse = await SendAsync(
                   HttpMethod.Post,
                   $"/api/v1/management/applications/{ApplicationCode}/resource-policies/{pageReadPolicyId:D}/revoke",
                   $$"""{ "expected_revision": {{afterCreateRevision}} }"""))
        {
            Assert.Equal(200, (int)revokeResponse.StatusCode);
            var revoked = await ReadJsonAsync(revokeResponse);
            Assert.Equal("revoked", revoked.GetProperty("policy").GetProperty("status").GetString());
        }

        // Next runtime read must immediately reflect the revocation.
        using (var denied = await SendAsync(
                   HttpMethod.Get,
                   RuntimePagePath("sales_order_list"),
                   apiKey: businessKey))
        {
            await AssertErrorAsync(denied, 403, AuthorizationErrorCodes.PageAccessDenied);
        }
    }

    [Fact]
    public async Task RuntimeGet_StoreUnavailable_Returns503ServiceUnavailable()
    {
        const string businessKey = "ui-business-principal-key-outage";
        await Database.CreateBusinessPrincipalWithRoleAsync("ui.business.outage", businessKey, BusinessRole);

        using var outageFactory = new UiApiFactory(
            Database.ConnectionString,
            DefaultApiKey,
            DefaultOperatorId,
            services =>
            {
                services.RemoveAll<IResourcePolicyStore>();
                services.AddScoped<IResourcePolicyStore>(_ => new ThrowingResourcePolicyStore());
            });
        using var outageClient = outageFactory.CreateClient();

        using var response = await SendWithAsync(
            outageClient,
            HttpMethod.Get,
            RuntimePagePath("sales_order_list"),
            apiKey: businessKey);

        await AssertErrorAsync(response, 503, AuthorizationErrorCodes.ServiceUnavailable);
    }

    [Fact]
    public async Task RuntimeGet_WithoutAuthentication_Returns401()
    {
        using var response = await SendAsync(
            HttpMethod.Get,
            RuntimePagePath("sales_order_list"),
            apiKey: null);

        Assert.Equal(401, (int)response.StatusCode);
    }

    [Fact]
    public async Task RuntimeGet_BootstrapAdminKey_Returns403BootstrapForbidden()
    {
        using var response = await SendAsync(HttpMethod.Get, RuntimePagePath("sales_order_list"));

        await AssertErrorAsync(response, 403, "AUTH_BOOTSTRAP_CREDENTIAL_FORBIDDEN");
    }

    [Fact]
    public async Task RuntimeGet_UnknownApplication_Returns404ApplicationNotFound()
    {
        const string businessKey = "ui-business-principal-key-unknown-app";
        await Database.CreateBusinessPrincipalAsync("ui.business.unknown", businessKey);

        using var response = await SendAsync(
            HttpMethod.Get,
            "/api/v1/runtime/applications/no_such_app/ui-definitions/sales_order_list",
            apiKey: businessKey);

        await AssertErrorAsync(response, 404, "APPLICATION_NOT_FOUND");
    }

    [Fact]
    public async Task ManagementPutAndPublish_BootstrapAdmin_DeniedApplicationAccessDenied()
    {
        using (var putResponse = await SendAsync(
                   HttpMethod.Put,
                   PagePath("sales_order_list"),
                   SaveBody(0, ParseValidDefinition().ToJsonString()),
                   apiKey: DefaultApiKey))
        {
            await AssertErrorAsync(putResponse, 403, AuthorizationErrorCodes.ApplicationAccessDenied);
        }

        using (var publishResponse = await SendAsync(
                   HttpMethod.Post,
                   PublishPath("sales_order_list"),
                   """{ "expected_revision": 1 }""",
                   apiKey: DefaultApiKey))
        {
            await AssertErrorAsync(publishResponse, 403, AuthorizationErrorCodes.ApplicationAccessDenied);
        }

        Assert.Equal(0, await Database.CountUiDefinitionsAsync());
    }

    [Fact]
    public async Task ManagementPutAndPublish_PlatformAdminMissingPagePolicy_DeniedPageAccessDenied()
    {
        await Database.CreateBusinessPrincipalWithRoleAsync("ui.designer.nopage", DesignerApiKey, DesignerRole);
        await GrantApplicationAccessAsync(ApplicationId, ApplicationCode, DesignerRole);

        using (var putResponse = await SendAsync(
                   HttpMethod.Put,
                   PagePath("sales_order_list"),
                   SaveBody(0, ParseValidDefinition().ToJsonString()),
                   apiKey: DesignerApiKey))
        {
            await AssertErrorAsync(putResponse, 403, AuthorizationErrorCodes.PageAccessDenied);
        }

        using (var publishResponse = await SendAsync(
                   HttpMethod.Post,
                   PublishPath("sales_order_list"),
                   """{ "expected_revision": 1 }""",
                   apiKey: DesignerApiKey))
        {
            await AssertErrorAsync(publishResponse, 403, AuthorizationErrorCodes.PageAccessDenied);
        }

        Assert.Equal(0, await Database.CountUiDefinitionsAsync());
    }

    private string PublishPath(string pageId) =>
        $"/api/v1/management/applications/{ApplicationCode}/ui-definitions/{pageId}/publish";

    private async Task<string> SeedDesignerPrincipalAsync(params string[] pageIds)
    {
        await Database.CreateBusinessPrincipalWithRoleAsync("ui.designer", DesignerApiKey, DesignerRole);
        await GrantDesignerAccessAsync(ApplicationId, ApplicationCode, DesignerRole, pageIds);
        return DesignerApiKey;
    }

    private async Task GrantDesignerAccessAsync(
        Guid applicationId,
        string applicationCode,
        string roleCode,
        params string[] pageIds)
    {
        await GrantApplicationAccessAsync(applicationId, applicationCode, roleCode);
        foreach (var pageId in pageIds)
        {
            await GrantPageActionAsync(applicationId, pageId, AuthorizationContractConstants.ActionDesign, roleCode);
            await GrantPageActionAsync(applicationId, pageId, AuthorizationContractConstants.ActionPublish, roleCode);
        }
    }

    private Task<Guid> GrantApplicationAccessAsync(Guid applicationId, string applicationCode, string roleCode) =>
        Database.CreateResourcePolicyAsync(
            applicationId,
            AuthorizationContractConstants.ResourceTypeApplication,
            applicationCode,
            AuthorizationContractConstants.ActionAccess,
            AuthorizationContractConstants.EffectPermit,
            roleCode);

    private Task<Guid> GrantPageActionAsync(Guid applicationId, string pageId, string action, string roleCode) =>
        Database.CreateResourcePolicyAsync(
            applicationId,
            AuthorizationContractConstants.ResourceTypePage,
            pageId,
            action,
            AuthorizationContractConstants.EffectPermit,
            roleCode);

    private Task<HttpResponseMessage> SendWithDepartmentAsync(
        HttpMethod method,
        string path,
        string apiKey,
        Guid departmentId)
    {
        var request = new HttpRequestMessage(method, path);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);
        request.Headers.Add("X-Active-Department-Id", departmentId.ToString("D"));
        return Client.SendAsync(request);
    }

    private static async Task<HttpResponseMessage> SendWithAsync(
        HttpClient client,
        HttpMethod method,
        string path,
        string? json = null,
        string? apiKey = DefaultApiKey)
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

        return await client.SendAsync(request);
    }

    private sealed class ThrowingResourcePolicyStore : IResourcePolicyStore
    {
        private static InvalidOperationException Outage() => new("Simulated resource policy store outage.");

        public Task<long> GetPolicyRevisionAsync(Guid applicationId, CancellationToken cancellationToken = default) =>
            throw Outage();

        public Task<(long Revision, IReadOnlyList<ResourcePolicy> Policies)> ListActivePoliciesAsync(
            Guid applicationId,
            string resourceType,
            string resourceId,
            string action,
            IReadOnlyCollection<string> roleCodes,
            CancellationToken cancellationToken = default) =>
            throw Outage();

        public Task<ResourcePolicyListResult> ListPoliciesByApplicationAsync(
            Guid applicationId,
            string? resourceType = null,
            string? resourceId = null,
            string? status = null,
            CancellationToken cancellationToken = default) =>
            throw Outage();

        public Task<ResourcePolicy?> GetByIdAsync(Guid applicationId, Guid policyId, CancellationToken cancellationToken = default) =>
            throw Outage();

        public Task<ResourcePolicyMutationResult> CreatePolicyAsync(CreateResourcePolicyCommand command, CancellationToken cancellationToken = default) =>
            throw Outage();

        public Task<ResourcePolicyMutationResult> UpdatePolicyAsync(UpdateResourcePolicyCommand command, CancellationToken cancellationToken = default) =>
            throw Outage();

        public Task<ResourcePolicyMutationResult> RevokePolicyAsync(RevokeResourcePolicyCommand command, CancellationToken cancellationToken = default) =>
            throw Outage();
    }

    [Fact]
    public async Task Put_Create_WithBaseRevisionZero_ReturnsRevision1_AndGetReturnsSameContent()
    {
        var designerKey = await SeedDesignerPrincipalAsync("sales_order_list");
        var definition = ParseValidDefinition();
        var definitionJson = definition.ToJsonString();

        using var createResponse = await SendAsync(
            HttpMethod.Put,
            PagePath("sales_order_list"),
            SaveBody(0, definitionJson),
            apiKey: designerKey);

        Assert.Equal(201, (int)createResponse.StatusCode);
        var created = await ReadJsonAsync(createResponse);
        Assert.Equal("sales_order_list", created.GetProperty("page_id").GetString());
        Assert.Equal(1, created.GetProperty("revision").GetInt64());
        Assert.Equal("draft", created.GetProperty("status").GetString());
        Assert.Equal("1.0.0", created.GetProperty("schema_version").GetString());
        var hash = created.GetProperty("content_hash").GetString();
        Assert.NotNull(hash);
        Assert.StartsWith("sha256:", hash, StringComparison.Ordinal);
        Assert.Equal(71, hash!.Length);

        using var getResponse = await SendAsync(HttpMethod.Get, PagePath("sales_order_list"), apiKey: designerKey);
        Assert.Equal(200, (int)getResponse.StatusCode);
        var fetched = await ReadJsonAsync(getResponse);
        Assert.Equal(1, fetched.GetProperty("revision").GetInt64());
        Assert.Equal(hash, fetched.GetProperty("content_hash").GetString());
        Assert.True(JsonNode.DeepEquals(
            JsonNode.Parse(fetched.GetProperty("content").GetRawText()),
            definition));

        Assert.Equal(1, await Database.CountUiDefinitionsAsync());
    }

    [Fact]
    public async Task Put_Update_WithMatchingBaseRevision_ReturnsRevision2()
    {
        var designerKey = await SeedDesignerPrincipalAsync("sales_order_list");
        using (var createResponse = await SendAsync(
                   HttpMethod.Put,
                   PagePath("sales_order_list"),
                   SaveBody(0, ParseValidDefinition().ToJsonString()),
                   apiKey: designerKey))
        {
            Assert.Equal(201, (int)createResponse.StatusCode);
        }

        var updatedDefinition = ParseValidDefinition();
        updatedDefinition["title"] = "销售订单（修订）";
        updatedDefinition["version"] = 2;

        using var updateResponse = await SendAsync(
            HttpMethod.Put,
            PagePath("sales_order_list"),
            SaveBody(1, updatedDefinition.ToJsonString()),
            apiKey: designerKey);

        Assert.Equal(200, (int)updateResponse.StatusCode);
        var updated = await ReadJsonAsync(updateResponse);
        Assert.Equal(2, updated.GetProperty("revision").GetInt64());
        Assert.Equal("销售订单（修订）", updated.GetProperty("content").GetProperty("title").GetString());

        using var getResponse = await SendAsync(HttpMethod.Get, PagePath("sales_order_list"), apiKey: designerKey);
        var fetched = await ReadJsonAsync(getResponse);
        Assert.Equal(2, fetched.GetProperty("revision").GetInt64());
        Assert.Equal("销售订单（修订）", fetched.GetProperty("content").GetProperty("title").GetString());
    }

    [Fact]
    public async Task Put_StaleBaseRevision_Returns409_AndDoesNotOverwrite()
    {
        var designerKey = await SeedDesignerPrincipalAsync("sales_order_list");
        using (var createResponse = await SendAsync(
                   HttpMethod.Put,
                   PagePath("sales_order_list"),
                   SaveBody(0, ParseValidDefinition().ToJsonString()),
                   apiKey: designerKey))
        {
            Assert.Equal(201, (int)createResponse.StatusCode);
        }

        var secondVersion = ParseValidDefinition();
        secondVersion["title"] = "第二版标题";
        using (var secondResponse = await SendAsync(
                   HttpMethod.Put,
                   PagePath("sales_order_list"),
                   SaveBody(1, secondVersion.ToJsonString()),
                   apiKey: designerKey))
        {
            Assert.Equal(200, (int)secondResponse.StatusCode);
        }

        var staleDefinition = ParseValidDefinition();
        staleDefinition["title"] = "过期覆盖尝试";
        using var conflictResponse = await SendAsync(
            HttpMethod.Put,
            PagePath("sales_order_list"),
            SaveBody(1, staleDefinition.ToJsonString()),
            apiKey: designerKey);

        var conflict = await AssertErrorAsync(conflictResponse, 409, "UI_REVISION_CONFLICT");
        Assert.Equal(2, conflict.GetProperty("current_revision").GetInt64());

        using var getResponse = await SendAsync(HttpMethod.Get, PagePath("sales_order_list"), apiKey: designerKey);
        var fetched = await ReadJsonAsync(getResponse);
        Assert.Equal(2, fetched.GetProperty("revision").GetInt64());
        Assert.Equal("第二版标题", fetched.GetProperty("content").GetProperty("title").GetString());

        // base_revision=0 against an existing page is also a conflict, not a silent overwrite.
        using var createAgainResponse = await SendAsync(
            HttpMethod.Put,
            PagePath("sales_order_list"),
            SaveBody(0, ParseValidDefinition().ToJsonString()),
            apiKey: designerKey);
        var createAgain = await AssertErrorAsync(createAgainResponse, 409, "UI_REVISION_CONFLICT");
        Assert.Equal(2, createAgain.GetProperty("current_revision").GetInt64());
    }

    [Fact]
    public async Task InvalidDefinitions_Return422WithErrorDiagnostics_AndAreNotPersisted()
    {
        var designerKey = await SeedDesignerPrincipalAsync("sales_order_list");
        var cases = new List<(string Name, string DefinitionJson)>
        {
            ("missing-required", BuildMissingRequired()),
            ("unknown-field", BuildUnknownField()),
            ("script-field", LoadSample("ui-definition.invalid-raw-script.json")),
            ("sql-binding", LoadSample("ui-definition.invalid-sql-binding.json")),
            ("command-missing-version", LoadSample("ui-definition.invalid-command-missing-version.json")),
            ("duplicate-view", LoadSample("ui-definition.invalid-duplicate-view.json")),
            ("unknown-action", LoadSample("ui-definition.invalid-action.json")),
            ("duplicate-node-id", BuildDuplicateNodeId()),
            ("too-deep", BuildTooDeepLayout())
        };

        foreach (var (name, definitionJson) in cases)
        {
            using var response = await SendAsync(
                HttpMethod.Put,
                PagePath("sales_order_list"),
                SaveBody(0, definitionJson),
                apiKey: designerKey);

            var statusCode = (int)response.StatusCode;
            var rawBody = await response.Content.ReadAsStringAsync();
            Assert.True(statusCode == 422, $"Case '{name}' returned {statusCode}: {rawBody}");
            using var document = JsonDocument.Parse(rawBody);
            var body = document.RootElement;
            Assert.Equal("UI_DEFINITION_INVALID", body.GetProperty("code").GetString());
            Assert.True(
                body.TryGetProperty("diagnostics", out var diagnosticsElement),
                $"Case '{name}' must include diagnostics.");
            Assert.True(diagnosticsElement.GetArrayLength() > 0, $"Case '{name}' must include diagnostics.");
            var hasError = diagnosticsElement
                .EnumerateArray()
                .Any(d => d.GetProperty("severity").GetString() == "error");
            Assert.True(hasError, $"Case '{name}' must include at least one error diagnostic.");
            foreach (var diagnostic in diagnosticsElement.EnumerateArray())
            {
                Assert.False(string.IsNullOrWhiteSpace(diagnostic.GetProperty("code").GetString()));
                Assert.False(string.IsNullOrWhiteSpace(diagnostic.GetProperty("message").GetString()));
                Assert.False(string.IsNullOrWhiteSpace(diagnostic.GetProperty("path").GetString()));
            }
        }

        Assert.Equal(0, await Database.CountUiDefinitionsAsync());
        using var getResponse = await SendAsync(HttpMethod.Get, PagePath("sales_order_list"), apiKey: designerKey);
        await AssertErrorAsync(getResponse, 404, "UI_DEFINITION_NOT_FOUND");
    }

    [Fact]
    public async Task Validate_DoesNotPersist_AndReportsErrorWarningInfoLevels()
    {
        using (var validResponse = await SendAsync(
                   HttpMethod.Post,
                   $"{PagePath("sales_order_list")}/validate",
                   DefinitionBody(ParseValidDefinition().ToJsonString())))
        {
            Assert.Equal(200, (int)validResponse.StatusCode);
            var body = await ReadJsonAsync(validResponse);
            Assert.True(body.GetProperty("valid").GetBoolean());
            var diagnostics = body.GetProperty("diagnostics").EnumerateArray().ToList();
            Assert.Contains(diagnostics, d => d.GetProperty("severity").GetString() == "info");
            Assert.DoesNotContain(diagnostics, d => d.GetProperty("severity").GetString() == "error");
        }

        var missingTitle = ParseValidDefinition();
        missingTitle.Remove("title");
        using (var invalidResponse = await SendAsync(
                   HttpMethod.Post,
                   $"{PagePath("sales_order_list")}/validate",
                   DefinitionBody(missingTitle.ToJsonString())))
        {
            Assert.Equal(200, (int)invalidResponse.StatusCode);
            var body = await ReadJsonAsync(invalidResponse);
            Assert.False(body.GetProperty("valid").GetBoolean());
            Assert.Contains(
                body.GetProperty("diagnostics").EnumerateArray(),
                d => d.GetProperty("severity").GetString() == "error");
        }

        // A declared view that is not referenced by the layout yields a warning while remaining valid.
        var unreferencedView = ParseValidDefinition();
        unreferencedView["layout"] = new JsonObject
        {
            ["type"] = "stack",
            ["children"] = new JsonArray()
        };
        using (var warningResponse = await SendAsync(
                   HttpMethod.Post,
                   $"{PagePath("sales_order_list")}/validate",
                   DefinitionBody(unreferencedView.ToJsonString())))
        {
            Assert.Equal(200, (int)warningResponse.StatusCode);
            var body = await ReadJsonAsync(warningResponse);
            Assert.True(body.GetProperty("valid").GetBoolean());
            Assert.Contains(
                body.GetProperty("diagnostics").EnumerateArray(),
                d => d.GetProperty("severity").GetString() == "warning");
        }

        Assert.Equal(0, await Database.CountUiDefinitionsAsync());
        using var getResponse = await SendAsync(HttpMethod.Get, PagePath("sales_order_list"));
        await AssertErrorAsync(getResponse, 404, "UI_DEFINITION_NOT_FOUND");
    }

    [Fact]
    public async Task Preview_ValidDefinition_ReturnsValidationOnlyWarning_WithoutBusinessSideEffects()
    {
        using var response = await SendAsync(
            HttpMethod.Post,
            $"{PagePath("sales_order_list")}/preview",
            DefinitionBody(ParseValidDefinition().ToJsonString()));

        Assert.Equal(200, (int)response.StatusCode);
        var body = await ReadJsonAsync(response);
        Assert.True(body.GetProperty("valid").GetBoolean());
        Assert.False(body.GetProperty("preview").GetBoolean());
        Assert.False(body.GetProperty("mock").GetBoolean());
        Assert.Contains(
            body.GetProperty("diagnostics").EnumerateArray(),
            diagnostic => diagnostic.GetProperty("code").GetString() == "UI_PREVIEW_NOT_COMPILED"
                && diagnostic.GetProperty("severity").GetString() == "warning");
        Assert.Equal("sales_order_list", body.GetProperty("page_id").GetString());
        Assert.Equal(1, body.GetProperty("revision").GetInt64());
        Assert.Equal("1.0", body.GetProperty("plan_version").GetString());
        Assert.True(body.TryGetProperty("definition", out var definition));
        Assert.Equal("sales_order_list", definition.GetProperty("page_id").GetString());

        Assert.Equal(0, await Database.CountUiDefinitionsAsync());
        Assert.Equal(0, await Database.CountBusinessRecordsAsync());
        Assert.Equal(0, await Database.CountOperationExecutionsAsync());
    }

    [Fact]
    public async Task Preview_InvalidDefinition_Returns422WithDiagnostics()
    {
        var invalid = ParseValidDefinition();
        invalid.Remove("title");

        using var response = await SendAsync(
            HttpMethod.Post,
            $"{PagePath("sales_order_list")}/preview",
            DefinitionBody(invalid.ToJsonString()));

        var body = await AssertErrorAsync(response, 422, "UI_DEFINITION_INVALID");
        Assert.Contains(
            body.GetProperty("diagnostics").EnumerateArray(),
            d => d.GetProperty("severity").GetString() == "error");
        Assert.Equal(0, await Database.CountUiDefinitionsAsync());
    }

    [Fact]
    public async Task List_ReturnsStoredPages()
    {
        var designerKey = await SeedDesignerPrincipalAsync("sales_order_list", "sales_order_detail");
        using (var pageOne = await SendAsync(
                   HttpMethod.Put,
                   PagePath("sales_order_list"),
                   SaveBody(0, ParseValidDefinition().ToJsonString()),
                   apiKey: designerKey))
        {
            Assert.Equal(201, (int)pageOne.StatusCode);
        }

        using (var pageTwo = await SendAsync(
                   HttpMethod.Put,
                   PagePath("sales_order_detail"),
                   SaveBody(0, BuildMinimalDefinition("sales_order_detail", "core.text")),
                   apiKey: designerKey))
        {
            Assert.Equal(201, (int)pageTwo.StatusCode);
        }

        using var listResponse = await SendAsync(HttpMethod.Get, ListPath, apiKey: designerKey);
        Assert.Equal(200, (int)listResponse.StatusCode);
        var items = (await ReadJsonAsync(listResponse)).EnumerateArray().ToList();
        Assert.Equal(2, items.Count);
        Assert.Equal("sales_order_detail", items[0].GetProperty("page_id").GetString());
        Assert.Equal("sales_order_list", items[1].GetProperty("page_id").GetString());
        foreach (var item in items)
        {
            Assert.Equal(1, item.GetProperty("revision").GetInt64());
            Assert.Equal("draft", item.GetProperty("status").GetString());
            Assert.True(item.TryGetProperty("updated_at", out _));
        }
    }

    [Fact]
    public async Task ContentHash_IsStable_ForSameContentRegardlessOfFormatting()
    {
        var designerKey = await SeedDesignerPrincipalAsync("sales_order_list");
        var compact = ParseValidDefinition().ToJsonString();
        using var firstResponse = await SendAsync(
            HttpMethod.Put,
            PagePath("sales_order_list"),
            SaveBody(0, compact),
            apiKey: designerKey);
        Assert.Equal(201, (int)firstResponse.StatusCode);
        var first = await ReadJsonAsync(firstResponse);
        var firstHash = first.GetProperty("content_hash").GetString();

        var pretty = ParseValidDefinition().ToJsonString(new JsonSerializerOptions { WriteIndented = true });
        using var secondResponse = await SendAsync(
            HttpMethod.Put,
            PagePath("sales_order_list"),
            SaveBody(1, pretty),
            apiKey: designerKey);
        Assert.Equal(200, (int)secondResponse.StatusCode);
        var second = await ReadJsonAsync(secondResponse);
        var secondHash = second.GetProperty("content_hash").GetString();

        Assert.Equal(2, second.GetProperty("revision").GetInt64());
        Assert.Equal(firstHash, secondHash);
    }

    [Fact]
    public async Task FindComponentReferences_ReportsAffectedPages()
    {
        var designerKey = await SeedDesignerPrincipalAsync("sales_order_list", "sales_order_detail");
        using (var pageOne = await SendAsync(
                   HttpMethod.Put,
                   PagePath("sales_order_list"),
                   SaveBody(0, ParseValidDefinition().ToJsonString()),
                   apiKey: designerKey))
        {
            Assert.Equal(201, (int)pageOne.StatusCode);
        }

        using (var pageTwo = await SendAsync(
                   HttpMethod.Put,
                   PagePath("sales_order_detail"),
                   SaveBody(0, BuildMinimalDefinition("sales_order_detail", "core.text")),
                   apiKey: designerKey))
        {
            Assert.Equal(201, (int)pageTwo.StatusCode);
        }

        var store = Services.GetRequiredService<UiDefinitionStore>();
        var storedPage = await store.GetAsync(ApplicationCode, "sales_order_list");
        Assert.NotNull(storedPage);
        Assert.Contains("data.data_list", storedPage!.Content.GetRawText(), StringComparison.Ordinal);
        var dataListRefs = await store.FindComponentReferencesAsync("data.data_list");
        Assert.True(dataListRefs.Count == 1, $"Expected 1 reference, got {dataListRefs.Count}.");
        Assert.Equal("sales_order_list", dataListRefs[0].PageId);
        Assert.Equal(1, dataListRefs[0].Revision);

        var textRefs = await store.FindComponentReferencesAsync("core.text");
        Assert.Equal(2, textRefs.Count);
        Assert.Contains(textRefs, r => r.PageId == "sales_order_list");
        Assert.Contains(textRefs, r => r.PageId == "sales_order_detail");

        var unknownRefs = await store.FindComponentReferencesAsync("core.unknown");
        Assert.Empty(unknownRefs);
    }

    [Fact]
    public async Task Put_MissingApplication_Returns404()
    {
        var designerKey = await SeedDesignerPrincipalAsync();
        using var response = await SendAsync(
            HttpMethod.Put,
            "/api/v1/management/applications/missing_app/ui-definitions/sales_order_list",
            SaveBody(0, ParseValidDefinition().ToJsonString()),
            apiKey: designerKey);

        await AssertErrorAsync(response, 404, "APPLICATION_NOT_FOUND");
    }

    [Fact]
    public async Task Put_MissingOrInvalidBody_Returns400()
    {
        using (var missingBaseRevision = await SendAsync(
                   HttpMethod.Put,
                   PagePath("sales_order_list"),
                   DefinitionBody(ParseValidDefinition().ToJsonString())))
        {
            await AssertErrorAsync(missingBaseRevision, 400, "INVALID_REQUEST");
        }

        using (var negativeBaseRevision = await SendAsync(
                   HttpMethod.Put,
                   PagePath("sales_order_list"),
                   SaveBody(-1, ParseValidDefinition().ToJsonString())))
        {
            await AssertErrorAsync(negativeBaseRevision, 400, "INVALID_REQUEST");
        }

        using (var nonObjectDefinition = await SendAsync(
                   HttpMethod.Put,
                   PagePath("sales_order_list"),
                   SaveBody(0, "[]")))
        {
            await AssertErrorAsync(nonObjectDefinition, 400, "INVALID_REQUEST");
        }
    }

    private static string BuildMissingRequired()
    {
        var node = ParseValidDefinition();
        node.Remove("title");
        return node.ToJsonString();
    }

    private static string BuildUnknownField()
    {
        var node = ParseValidDefinition();
        node["extra_setting"] = true;
        return node.ToJsonString();
    }

    private static string BuildDuplicateNodeId()
    {
        var node = ParseValidDefinition();
        var children = node["layout"]!.AsObject()["children"]!.AsArray();
        var firstChild = children[0]!;
        children.Add(JsonNode.Parse(firstChild.ToJsonString()));
        return node.ToJsonString();
    }

    private static string BuildTooDeepLayout()
    {
        var node = ParseValidDefinition();
        node["layout"] = BuildNestedStack(34);
        return node.ToJsonString();
    }

    private static JsonObject BuildNestedStack(int nestedLevels)
    {
        var root = new JsonObject
        {
            ["type"] = "stack",
            ["children"] = new JsonArray()
        };
        var current = root;
        for (var i = 0; i < nestedLevels; i++)
        {
            var child = new JsonObject
            {
                ["type"] = "stack",
                ["children"] = new JsonArray()
            };
            current["children"]!.AsArray().Add(child);
            current = child;
        }

        return root;
    }

    private static string BuildMinimalDefinition(string pageId, string componentId)
    {
        var definition = new JsonObject
        {
            ["schema_version"] = "1.0.0",
            ["application_id"] = ApplicationCode,
            ["page_id"] = pageId,
            ["title"] = "详情页",
            ["version"] = 1,
            ["route"] = new JsonObject { ["path"] = "/detail" },
            ["views"] = new JsonArray
            {
                new JsonObject
                {
                    ["view_id"] = "detail_view",
                    ["layout"] = new JsonObject
                    {
                        ["type"] = "stack",
                        ["children"] = new JsonArray
                        {
                            new JsonObject
                            {
                                ["id"] = "detail_text",
                                ["type"] = "component",
                                ["component"] = new JsonObject
                                {
                                    ["component_id"] = componentId,
                                    ["version"] = "1.0.0",
                                    ["props"] = new JsonObject { ["text"] = "详情" }
                                }
                            }
                        }
                    }
                }
            },
            ["layout"] = new JsonObject
            {
                ["type"] = "stack",
                ["children"] = new JsonArray
                {
                    new JsonObject
                    {
                        ["id"] = "detail_slot",
                        ["type"] = "component",
                        ["component"] = new JsonObject
                        {
                            ["component_id"] = "core.container",
                            ["version"] = "1.0.0",
                            ["props"] = new JsonObject { ["view_id"] = "detail_view" }
                        }
                    }
                }
            }
        };
        return definition.ToJsonString();
    }
}
