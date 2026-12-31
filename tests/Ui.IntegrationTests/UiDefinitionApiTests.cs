using System.Text.Json;
using System.Text.Json.Nodes;
using LowCodePlatform.Infrastructure.Ui;
using LowCodePlatform.Ui.IntegrationTests.Support;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace LowCodePlatform.Ui.IntegrationTests;

public sealed class UiDefinitionApiTests : UiApiTestBase
{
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
    public async Task RuntimeGet_BusinessPrincipal_ReturnsSavedDefinition_ManagementStaysAdminOnly()
    {
        const string businessKey = "ui-business-principal-key-001";
        await Database.CreateBusinessPrincipalAsync("ui.business", businessKey);
        var definition = ParseValidDefinition();

        using (var createResponse = await SendAsync(
                   HttpMethod.Put,
                   PagePath("sales_order_list"),
                   SaveBody(0, definition.ToJsonString())))
        {
            Assert.Equal(201, (int)createResponse.StatusCode);
        }

        using (var runtimeResponse = await SendAsync(
                   HttpMethod.Get,
                   RuntimePagePath("sales_order_list"),
                   apiKey: businessKey))
        {
            Assert.Equal(200, (int)runtimeResponse.StatusCode);
            var fetched = await ReadJsonAsync(runtimeResponse);
            Assert.Equal("sales_order_list", fetched.GetProperty("page_id").GetString());
            Assert.Equal(1, fetched.GetProperty("revision").GetInt64());
            Assert.True(JsonNode.DeepEquals(
                JsonNode.Parse(fetched.GetProperty("content").GetRawText()),
                definition));
        }

        using (var managementResponse = await SendAsync(
                   HttpMethod.Get,
                   PagePath("sales_order_list"),
                   apiKey: businessKey))
        {
            await AssertErrorAsync(managementResponse, 403, "AUTH_ADMIN_PERMISSION_REQUIRED");
        }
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
    public async Task RuntimeGet_MissingDefinition_Returns404()
    {
        const string businessKey = "ui-business-principal-key-002";
        await Database.CreateBusinessPrincipalAsync("ui.business2", businessKey);

        using var response = await SendAsync(
            HttpMethod.Get,
            RuntimePagePath("sales_order_list"),
            apiKey: businessKey);

        await AssertErrorAsync(response, 404, "UI_DEFINITION_NOT_FOUND");
    }

    [Fact]
    public async Task Put_Create_WithBaseRevisionZero_ReturnsRevision1_AndGetReturnsSameContent()
    {
        var definition = ParseValidDefinition();
        var definitionJson = definition.ToJsonString();

        using var createResponse = await SendAsync(
            HttpMethod.Put,
            PagePath("sales_order_list"),
            SaveBody(0, definitionJson));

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

        using var getResponse = await SendAsync(HttpMethod.Get, PagePath("sales_order_list"));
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
        using (var createResponse = await SendAsync(
                   HttpMethod.Put,
                   PagePath("sales_order_list"),
                   SaveBody(0, ParseValidDefinition().ToJsonString())))
        {
            Assert.Equal(201, (int)createResponse.StatusCode);
        }

        var updatedDefinition = ParseValidDefinition();
        updatedDefinition["title"] = "销售订单（修订）";
        updatedDefinition["version"] = 2;

        using var updateResponse = await SendAsync(
            HttpMethod.Put,
            PagePath("sales_order_list"),
            SaveBody(1, updatedDefinition.ToJsonString()));

        Assert.Equal(200, (int)updateResponse.StatusCode);
        var updated = await ReadJsonAsync(updateResponse);
        Assert.Equal(2, updated.GetProperty("revision").GetInt64());
        Assert.Equal("销售订单（修订）", updated.GetProperty("content").GetProperty("title").GetString());

        using var getResponse = await SendAsync(HttpMethod.Get, PagePath("sales_order_list"));
        var fetched = await ReadJsonAsync(getResponse);
        Assert.Equal(2, fetched.GetProperty("revision").GetInt64());
        Assert.Equal("销售订单（修订）", fetched.GetProperty("content").GetProperty("title").GetString());
    }

    [Fact]
    public async Task Put_StaleBaseRevision_Returns409_AndDoesNotOverwrite()
    {
        using (var createResponse = await SendAsync(
                   HttpMethod.Put,
                   PagePath("sales_order_list"),
                   SaveBody(0, ParseValidDefinition().ToJsonString())))
        {
            Assert.Equal(201, (int)createResponse.StatusCode);
        }

        var secondVersion = ParseValidDefinition();
        secondVersion["title"] = "第二版标题";
        using (var secondResponse = await SendAsync(
                   HttpMethod.Put,
                   PagePath("sales_order_list"),
                   SaveBody(1, secondVersion.ToJsonString())))
        {
            Assert.Equal(200, (int)secondResponse.StatusCode);
        }

        var staleDefinition = ParseValidDefinition();
        staleDefinition["title"] = "过期覆盖尝试";
        using var conflictResponse = await SendAsync(
            HttpMethod.Put,
            PagePath("sales_order_list"),
            SaveBody(1, staleDefinition.ToJsonString()));

        var conflict = await AssertErrorAsync(conflictResponse, 409, "UI_REVISION_CONFLICT");
        Assert.Equal(2, conflict.GetProperty("current_revision").GetInt64());

        using var getResponse = await SendAsync(HttpMethod.Get, PagePath("sales_order_list"));
        var fetched = await ReadJsonAsync(getResponse);
        Assert.Equal(2, fetched.GetProperty("revision").GetInt64());
        Assert.Equal("第二版标题", fetched.GetProperty("content").GetProperty("title").GetString());

        // base_revision=0 against an existing page is also a conflict, not a silent overwrite.
        using var createAgainResponse = await SendAsync(
            HttpMethod.Put,
            PagePath("sales_order_list"),
            SaveBody(0, ParseValidDefinition().ToJsonString()));
        var createAgain = await AssertErrorAsync(createAgainResponse, 409, "UI_REVISION_CONFLICT");
        Assert.Equal(2, createAgain.GetProperty("current_revision").GetInt64());
    }

    [Fact]
    public async Task InvalidDefinitions_Return422WithErrorDiagnostics_AndAreNotPersisted()
    {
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
                SaveBody(0, definitionJson));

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
        using var getResponse = await SendAsync(HttpMethod.Get, PagePath("sales_order_list"));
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
    public async Task Preview_ValidDefinition_ReturnsMockPreview_WithoutBusinessSideEffects()
    {
        using var response = await SendAsync(
            HttpMethod.Post,
            $"{PagePath("sales_order_list")}/preview",
            DefinitionBody(ParseValidDefinition().ToJsonString()));

        Assert.Equal(200, (int)response.StatusCode);
        var body = await ReadJsonAsync(response);
        Assert.True(body.GetProperty("preview").GetBoolean());
        Assert.True(body.GetProperty("mock").GetBoolean());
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
        using (var pageOne = await SendAsync(
                   HttpMethod.Put,
                   PagePath("sales_order_list"),
                   SaveBody(0, ParseValidDefinition().ToJsonString())))
        {
            Assert.Equal(201, (int)pageOne.StatusCode);
        }

        using (var pageTwo = await SendAsync(
                   HttpMethod.Put,
                   PagePath("sales_order_detail"),
                   SaveBody(0, BuildMinimalDefinition("sales_order_detail", "core.text"))))
        {
            Assert.Equal(201, (int)pageTwo.StatusCode);
        }

        using var listResponse = await SendAsync(HttpMethod.Get, ListPath);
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
        var compact = ParseValidDefinition().ToJsonString();
        using var firstResponse = await SendAsync(
            HttpMethod.Put,
            PagePath("sales_order_list"),
            SaveBody(0, compact));
        Assert.Equal(201, (int)firstResponse.StatusCode);
        var first = await ReadJsonAsync(firstResponse);
        var firstHash = first.GetProperty("content_hash").GetString();

        var pretty = ParseValidDefinition().ToJsonString(new JsonSerializerOptions { WriteIndented = true });
        using var secondResponse = await SendAsync(
            HttpMethod.Put,
            PagePath("sales_order_list"),
            SaveBody(1, pretty));
        Assert.Equal(200, (int)secondResponse.StatusCode);
        var second = await ReadJsonAsync(secondResponse);
        var secondHash = second.GetProperty("content_hash").GetString();

        Assert.Equal(2, second.GetProperty("revision").GetInt64());
        Assert.Equal(firstHash, secondHash);
    }

    [Fact]
    public async Task FindComponentReferences_ReportsAffectedPages()
    {
        using (var pageOne = await SendAsync(
                   HttpMethod.Put,
                   PagePath("sales_order_list"),
                   SaveBody(0, ParseValidDefinition().ToJsonString())))
        {
            Assert.Equal(201, (int)pageOne.StatusCode);
        }

        using (var pageTwo = await SendAsync(
                   HttpMethod.Put,
                   PagePath("sales_order_detail"),
                   SaveBody(0, BuildMinimalDefinition("sales_order_detail", "core.text"))))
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
        using var response = await SendAsync(
            HttpMethod.Put,
            "/api/v1/management/applications/missing_app/ui-definitions/sales_order_list",
            SaveBody(0, ParseValidDefinition().ToJsonString()));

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
