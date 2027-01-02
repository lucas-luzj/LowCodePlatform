using System.Text.Json;
using LowCodePlatform.Authorization.Contracts;
using LowCodePlatform.Ui.IntegrationTests.Support;
using Xunit;

namespace LowCodePlatform.Ui.IntegrationTests;

public sealed class ResourcePolicyApiTests : UiApiTestBase
{
    private string PoliciesPath(string? applicationCode = null) =>
        $"/api/v1/management/applications/{applicationCode ?? ApplicationCode}/resource-policies";

    private string PolicyPath(Guid policyId, string? applicationCode = null) =>
        $"{PoliciesPath(applicationCode)}/{policyId:D}";

    private string RevokePath(Guid policyId, string? applicationCode = null) =>
        $"{PolicyPath(policyId, applicationCode)}/revoke";

    [Fact]
    public async Task Get_EmptyApplication_ReturnsRevisionZeroAndEmptyList()
    {
        using var response = await SendAsync(HttpMethod.Get, PoliciesPath());

        Assert.Equal(200, (int)response.StatusCode);
        var body = await ReadJsonAsync(response);
        Assert.Equal(ApplicationId, body.GetProperty("application_id").GetGuid());
        Assert.Equal(0L, body.GetProperty("revision").GetInt64());
        Assert.Equal(0, body.GetProperty("policies").GetArrayLength());
    }

    [Fact]
    public async Task CreateListUpdateRevoke_FullLifecycle_IncrementsRevisionAndWritesAudit()
    {
        var departmentId = await Database.CreateDepartmentAsync("sales_dept", "销售部");

        // Create (revision 0 -> 1)
        Guid policyId;
        using (var createResponse = await SendAsync(
                   HttpMethod.Post,
                   PoliciesPath(),
                   $$"""
                   {
                     "resource_type": "page",
                     "resource_id": "sales_order_list",
                     "action": "read",
                     "effect": "permit",
                     "subject_type": "role",
                     "subject_id": "sales_user",
                     "department_scope": "global",
                     "department_id": null,
                     "expected_revision": 0
                   }
                   """))
        {
            Assert.Equal(201, (int)createResponse.StatusCode);
            var body = await ReadJsonAsync(createResponse);
            Assert.Equal(1L, body.GetProperty("revision").GetInt64());

            var policy = body.GetProperty("policy");
            AssertPolicySnakeCaseSchema(policy);
            policyId = policy.GetProperty("policy_id").GetGuid();
            Assert.Equal(ApplicationId, policy.GetProperty("application_id").GetGuid());
            Assert.Equal("page", policy.GetProperty("resource_type").GetString());
            Assert.Equal("sales_order_list", policy.GetProperty("resource_id").GetString());
            Assert.Equal("read", policy.GetProperty("action").GetString());
            Assert.Equal("permit", policy.GetProperty("effect").GetString());
            Assert.Equal("role", policy.GetProperty("subject_type").GetString());
            Assert.Equal("sales_user", policy.GetProperty("subject_id").GetString());
            Assert.Equal("global", policy.GetProperty("department_scope").GetString());
            Assert.Equal(JsonValueKind.Null, policy.GetProperty("department_id").ValueKind);
            Assert.Equal("active", policy.GetProperty("status").GetString());
            Assert.Equal(DefaultOperatorId, policy.GetProperty("created_by").GetGuid());
            Assert.Equal(DefaultOperatorId, policy.GetProperty("updated_by").GetGuid());

            Assert.Equal(
                $"/api/v1/management/applications/{ApplicationCode}/resource-policies/{policyId:D}",
                createResponse.Headers.Location?.ToString());
        }

        // List returns created policy and revision 1
        using (var listResponse = await SendAsync(HttpMethod.Get, PoliciesPath()))
        {
            Assert.Equal(200, (int)listResponse.StatusCode);
            var body = await ReadJsonAsync(listResponse);
            Assert.Equal(1L, body.GetProperty("revision").GetInt64());
            var policies = body.GetProperty("policies");
            Assert.Equal(1, policies.GetArrayLength());
            Assert.Equal(policyId, policies[0].GetProperty("policy_id").GetGuid());
        }

        // Update (revision 1 -> 2)
        using (var updateResponse = await SendAsync(
                   HttpMethod.Put,
                   PolicyPath(policyId),
                   $$"""
                   {
                     "effect": "deny",
                     "department_scope": "exact_department",
                     "department_id": "{{departmentId:D}}",
                     "status": "active",
                     "expected_revision": 1
                   }
                   """))
        {
            Assert.Equal(200, (int)updateResponse.StatusCode);
            var body = await ReadJsonAsync(updateResponse);
            Assert.Equal(2L, body.GetProperty("revision").GetInt64());
            var policy = body.GetProperty("policy");
            AssertPolicySnakeCaseSchema(policy);
            Assert.Equal("deny", policy.GetProperty("effect").GetString());
            Assert.Equal("exact_department", policy.GetProperty("department_scope").GetString());
            Assert.Equal(departmentId, policy.GetProperty("department_id").GetGuid());
            Assert.Equal("active", policy.GetProperty("status").GetString());
        }

        // Revoke (revision 2 -> 3)
        using (var revokeResponse = await SendAsync(
                   HttpMethod.Post,
                   RevokePath(policyId),
                   """{ "expected_revision": 2 }"""))
        {
            Assert.Equal(200, (int)revokeResponse.StatusCode);
            var body = await ReadJsonAsync(revokeResponse);
            Assert.Equal(3L, body.GetProperty("revision").GetInt64());
            var policy = body.GetProperty("policy");
            AssertPolicySnakeCaseSchema(policy);
            Assert.Equal("revoked", policy.GetProperty("status").GetString());
        }

        // Revoked policy remains in list with status = "revoked"
        using (var listAfterRevoke = await SendAsync(HttpMethod.Get, PoliciesPath()))
        {
            Assert.Equal(200, (int)listAfterRevoke.StatusCode);
            var body = await ReadJsonAsync(listAfterRevoke);
            Assert.Equal(3L, body.GetProperty("revision").GetInt64());
            var policies = body.GetProperty("policies");
            Assert.Equal(1, policies.GetArrayLength());
            Assert.Equal(policyId, policies[0].GetProperty("policy_id").GetGuid());
            Assert.Equal("revoked", policies[0].GetProperty("status").GetString());
        }

        Assert.Equal(3L, await Database.GetResourcePolicyRevisionAsync(ApplicationId));
        Assert.Equal(1L, await Database.CountAuditEventsAsync(AuthorizationContractConstants.AuditEventResourcePolicyCreated));
        Assert.Equal(1L, await Database.CountAuditEventsAsync(AuthorizationContractConstants.AuditEventResourcePolicyUpdated));
        Assert.Equal(1L, await Database.CountAuditEventsAsync(AuthorizationContractConstants.AuditEventResourcePolicyRevoked));
    }

    [Fact]
    public async Task Create_DuplicatePolicy_Returns409PolicyConflict()
    {
        const string payload = """
            {
              "resource_type": "application",
              "resource_id": "sales_demo",
              "action": "access",
              "effect": "permit",
              "subject_type": "role",
              "subject_id": "sales_user",
              "department_scope": "global",
              "department_id": null,
              "expected_revision": 0
            }
            """;

        using (var first = await SendAsync(HttpMethod.Post, PoliciesPath(), payload))
        {
            Assert.Equal(201, (int)first.StatusCode);
        }

        // Global scope uses NULL department_id; NULLS NOT DISTINCT must reject the duplicate when revision matches.
        const string duplicatePayload = """
            {
              "resource_type": "application",
              "resource_id": "sales_demo",
              "action": "access",
              "effect": "permit",
              "subject_type": "role",
              "subject_id": "sales_user",
              "department_scope": "global",
              "department_id": null,
              "expected_revision": 1
            }
            """;
        using (var duplicate = await SendAsync(HttpMethod.Post, PoliciesPath(), duplicatePayload))
        {
            await AssertErrorAsync(duplicate, 409, AuthorizationErrorCodes.PolicyConflict);
        }

        Assert.Equal(1L, await Database.CountResourcePoliciesAsync());
        Assert.Equal(1L, await Database.GetResourcePolicyRevisionAsync(ApplicationId));
    }

    [Fact]
    public async Task Create_InvalidPayloads_Returns400Or422()
    {
        var departmentId = await Database.CreateDepartmentAsync("invalid_scope_dept", "校验部门");

        var cases = new List<(string Name, string Json)>
        {
            (
                "wildcard-resource-id",
                """
                {
                  "resource_type": "page",
                  "resource_id": "*",
                  "action": "read",
                  "effect": "permit",
                  "subject_type": "role",
                  "subject_id": "sales_user",
                  "department_scope": "global"
                }
                """
            ),
            (
                "wildcard-subject-id",
                """
                {
                  "resource_type": "page",
                  "resource_id": "sales_order_list",
                  "action": "read",
                  "effect": "permit",
                  "subject_type": "role",
                  "subject_id": "sales_*",
                  "department_scope": "global"
                }
                """
            ),
            (
                "invalid-action-application-read",
                """
                {
                  "resource_type": "application",
                  "resource_id": "sales_demo",
                  "action": "read",
                  "effect": "permit",
                  "subject_type": "role",
                  "subject_id": "sales_user",
                  "department_scope": "global"
                }
                """
            ),
            (
                "invalid-subject-type",
                """
                {
                  "resource_type": "application",
                  "resource_id": "sales_demo",
                  "action": "access",
                  "effect": "permit",
                  "subject_type": "user",
                  "subject_id": "alice",
                  "department_scope": "global"
                }
                """
            ),
            (
                "global-with-department-id",
                $$"""
                {
                  "resource_type": "application",
                  "resource_id": "sales_demo",
                  "action": "access",
                  "effect": "permit",
                  "subject_type": "role",
                  "subject_id": "sales_user",
                  "department_scope": "global",
                  "department_id": "{{departmentId:D}}"
                }
                """
            ),
            (
                "exact-department-with-null-department-id",
                """
                {
                  "resource_type": "application",
                  "resource_id": "sales_demo",
                  "action": "access",
                  "effect": "permit",
                  "subject_type": "role",
                  "subject_id": "sales_user",
                  "department_scope": "exact_department",
                  "department_id": null
                }
                """
            )
        };

        foreach (var (name, json) in cases)
        {
            using var response = await SendAsync(HttpMethod.Post, PoliciesPath(), json);
            var status = (int)response.StatusCode;
            var raw = await response.Content.ReadAsStringAsync();
            Assert.True(status is 400 or 422, $"Case '{name}' returned {status}: {raw}");
        }

        Assert.Equal(0L, await Database.CountResourcePoliciesAsync());
        Assert.Equal(0L, await Database.GetResourcePolicyRevisionAsync(ApplicationId));
    }

    [Fact]
    public async Task UpdateAndRevoke_StaleExpectedRevision_Returns409WithoutSideEffects()
    {
        Guid policyId;
        using (var create = await SendAsync(
                   HttpMethod.Post,
                   PoliciesPath(),
                   """
                   {
                     "resource_type": "page",
                     "resource_id": "sales_order_list",
                     "action": "read",
                     "effect": "permit",
                     "subject_type": "role",
                     "subject_id": "sales_user",
                     "department_scope": "global",
                     "expected_revision": 0
                   }
                   """))
        {
            Assert.Equal(201, (int)create.StatusCode);
            policyId = (await ReadJsonAsync(create)).GetProperty("policy").GetProperty("policy_id").GetGuid();
        }

        using (var staleUpdate = await SendAsync(
                   HttpMethod.Put,
                   PolicyPath(policyId),
                   """
                   {
                     "effect": "deny",
                     "department_scope": "global",
                     "department_id": null,
                     "status": "active",
                     "expected_revision": 99
                   }
                   """))
        {
            await AssertErrorAsync(staleUpdate, 409, AuthorizationErrorCodes.PolicyConflict);
        }

        using (var staleRevoke = await SendAsync(
                   HttpMethod.Post,
                   RevokePath(policyId),
                   """{ "expected_revision": 0 }"""))
        {
            await AssertErrorAsync(staleRevoke, 409, AuthorizationErrorCodes.PolicyConflict);
        }

        // Verify no mutation or audit side effects occurred.
        using (var list = await SendAsync(HttpMethod.Get, PoliciesPath()))
        {
            Assert.Equal(200, (int)list.StatusCode);
            var body = await ReadJsonAsync(list);
            Assert.Equal(1L, body.GetProperty("revision").GetInt64());
            var policy = body.GetProperty("policies")[0];
            Assert.Equal("permit", policy.GetProperty("effect").GetString());
            Assert.Equal("active", policy.GetProperty("status").GetString());
        }

        Assert.Equal(0L, await Database.CountAuditEventsAsync(AuthorizationContractConstants.AuditEventResourcePolicyUpdated));
        Assert.Equal(0L, await Database.CountAuditEventsAsync(AuthorizationContractConstants.AuditEventResourcePolicyRevoked));
    }

    [Fact]
    public async Task Mutations_MissingExpectedRevision_Return400InvalidRequest()
    {
        var policyId = Guid.NewGuid();
        using (var create = await SendAsync(
                   HttpMethod.Post,
                   PoliciesPath(),
                   """
                   {
                     "resource_type": "application",
                     "resource_id": "sales_demo",
                     "action": "access",
                     "effect": "permit",
                     "subject_type": "role",
                     "subject_id": "sales_user",
                     "department_scope": "global"
                   }
                   """))
        {
            await AssertErrorAsync(create, 400, "INVALID_REQUEST");
        }

        using (var update = await SendAsync(
                   HttpMethod.Put,
                   PolicyPath(policyId),
                   """
                   {
                     "effect": "deny",
                     "department_scope": "global",
                     "department_id": null,
                     "status": "active"
                   }
                   """))
        {
            await AssertErrorAsync(update, 400, "INVALID_REQUEST");
        }

        using (var revoke = await SendAsync(HttpMethod.Post, RevokePath(policyId), "{}"))
        {
            await AssertErrorAsync(revoke, 400, "INVALID_REQUEST");
        }
    }

    [Fact]
    public async Task UpdateAndRevoke_MissingOrCrossAppPolicy_Returns404PolicyNotFound()
    {
        var otherAppId = await Database.SeedApplicationAsync("other_policy_app", "其他策略应用");
        var otherPolicyId = await Database.CreateResourcePolicyAsync(
            otherAppId,
            AuthorizationContractConstants.ResourceTypeApplication,
            "other_policy_app",
            AuthorizationContractConstants.ActionAccess,
            AuthorizationContractConstants.EffectPermit,
            "sales_user");
        var missingPolicyId = Guid.NewGuid();

        foreach (var policyId in new[] { missingPolicyId, otherPolicyId })
        {
            using var updateResponse = await SendAsync(
                HttpMethod.Put,
                PolicyPath(policyId),
                """
                {
                  "effect": "deny",
                  "department_scope": "global",
                  "department_id": null,
                  "status": "active",
                  "expected_revision": 0
                }
                """);
            await AssertErrorAsync(updateResponse, 404, AuthorizationErrorCodes.PolicyNotFound);

            using var revokeResponse = await SendAsync(
                HttpMethod.Post,
                RevokePath(policyId),
                """{ "expected_revision": 0 }""");
            await AssertErrorAsync(revokeResponse, 404, AuthorizationErrorCodes.PolicyNotFound);
        }
    }

    [Fact]
    public async Task UnknownApplication_Returns404ApplicationNotFound()
    {
        var policyId = Guid.NewGuid();

        using (var list = await SendAsync(HttpMethod.Get, PoliciesPath("missing_app")))
        {
            await AssertErrorAsync(list, 404, "APPLICATION_NOT_FOUND");
        }

        using (var create = await SendAsync(
                   HttpMethod.Post,
                   PoliciesPath("missing_app"),
                   """
                   {
                     "resource_type": "application",
                     "resource_id": "missing_app",
                     "action": "access",
                     "effect": "permit",
                     "subject_type": "role",
                     "subject_id": "sales_user",
                     "department_scope": "global",
                     "expected_revision": 0
                   }
                   """))
        {
            await AssertErrorAsync(create, 404, "APPLICATION_NOT_FOUND");
        }

        using (var update = await SendAsync(
                   HttpMethod.Put,
                   PolicyPath(policyId, "missing_app"),
                   """
                   {
                     "effect": "deny",
                     "department_scope": "global",
                     "department_id": null,
                     "status": "active",
                     "expected_revision": 0
                   }
                   """))
        {
            await AssertErrorAsync(update, 404, "APPLICATION_NOT_FOUND");
        }

        using (var revoke = await SendAsync(
                   HttpMethod.Post,
                   RevokePath(policyId, "missing_app"),
                   """{ "expected_revision": 0 }"""))
        {
            await AssertErrorAsync(revoke, 404, "APPLICATION_NOT_FOUND");
        }
    }

    [Fact]
    public async Task Anonymous_Returns401_AndBusinessPrincipal_Returns403AdminRequired()
    {
        const string businessKey = "resource-policy-business-key";
        await Database.CreateBusinessPrincipalWithRoleAsync("policy.business", businessKey, "sales_user");
        var policyId = Guid.NewGuid();

        var routes = new (HttpMethod Method, string Path, string? Json)[]
        {
            (HttpMethod.Get, PoliciesPath(), null),
            (HttpMethod.Post, PoliciesPath(), "{}"),
            (HttpMethod.Put, PolicyPath(policyId), "{}"),
            (HttpMethod.Post, RevokePath(policyId), "{}")
        };

        foreach (var (method, path, json) in routes)
        {
            using var anon = await SendAsync(method, path, json, apiKey: null);
            await AssertErrorAsync(anon, 401, "AUTH_UNAUTHORIZED");

            using var business = await SendAsync(method, path, json, apiKey: businessKey);
            await AssertErrorAsync(business, 403, AuthorizationErrorCodes.AdminPermissionRequired);
        }
    }

    [Fact]
    public async Task RuntimeDiscoverApplications_RequiresDiscoverActionIndependentlyFromAccess()
    {
        const string accessOnlyKey = "discover-access-only-key";
        const string discoverKey = "discover-allowed-key";
        var hiddenAppId = await Database.SeedApplicationAsync("hidden_app", "隐藏应用");
        await Database.CreateBusinessPrincipalWithRoleAsync("user.access_only", accessOnlyKey, "access_only_role");
        await Database.CreateBusinessPrincipalWithRoleAsync("user.discover", discoverKey, "discover_role");

        // access_only_role has application.access on sales_demo, NOT discover.
        await Database.CreateResourcePolicyAsync(
            ApplicationId,
            AuthorizationContractConstants.ResourceTypeApplication,
            ApplicationCode,
            AuthorizationContractConstants.ActionAccess,
            AuthorizationContractConstants.EffectPermit,
            "access_only_role");

        // discover_role has application.discover on sales_demo only (not hidden_app).
        await Database.CreateResourcePolicyAsync(
            ApplicationId,
            AuthorizationContractConstants.ResourceTypeApplication,
            ApplicationCode,
            AuthorizationContractConstants.ActionDiscover,
            AuthorizationContractConstants.EffectPermit,
            "discover_role");

        // Bootstrap admin key is rejected on runtime discovery endpoint.
        using (var bootstrap = await SendAsync(HttpMethod.Get, "/api/v1/runtime/applications"))
        {
            await AssertErrorAsync(bootstrap, 403, AuthorizationErrorCodes.BootstrapCredentialForbidden);
        }

        // Anonymous is rejected with 401 AUTH_UNAUTHORIZED.
        using (var anon = await SendAsync(HttpMethod.Get, "/api/v1/runtime/applications", apiKey: null))
        {
            await AssertErrorAsync(anon, 401, AuthorizationErrorCodes.Unauthorized);
        }

        // application.access does NOT grant application.discover.
        using (var accessOnly = await SendAsync(HttpMethod.Get, "/api/v1/runtime/applications", apiKey: accessOnlyKey))
        {
            Assert.Equal(200, (int)accessOnly.StatusCode);
            var body = await ReadJsonAsync(accessOnly);
            Assert.Equal(0, body.GetArrayLength());
        }

        // discover_role sees only sales_demo, never hidden_app, and payload omits internal id.
        using (var discovered = await SendAsync(HttpMethod.Get, "/api/v1/runtime/applications", apiKey: discoverKey))
        {
            Assert.Equal(200, (int)discovered.StatusCode);
            var body = await ReadJsonAsync(discovered);
            Assert.Equal(1, body.GetArrayLength());
            Assert.Equal(ApplicationCode, body[0].GetProperty("application_code").GetString());
            Assert.False(body[0].TryGetProperty("id", out _));
            Assert.NotEqual(hiddenAppId, ApplicationId);
        }
    }

    [Fact]
    public async Task ManagementUpdateApplication_RequiresApplicationAdminWithoutBootstrapBypass()
    {
        const string adminKey = "app-admin-principal-key";
        await Database.CreateBusinessPrincipalWithRoleAsync("admin.app", adminKey, AuthorizationContractConstants.PlatformAdminRole);
        var path = $"/api/v1/management/applications/{ApplicationCode}";
        const string body = """{ "display_name": "新名称", "description": "已更新", "status": "archived" }""";

        // Bootstrap admin cannot bypass application.admin.
        using (var bootstrap = await SendAsync(HttpMethod.Put, path, body))
        {
            await AssertErrorAsync(bootstrap, 403, AuthorizationErrorCodes.ApplicationAccessDenied);
        }

        // Platform admin without application.admin policy is denied.
        using (var denied = await SendAsync(HttpMethod.Put, path, body, apiKey: adminKey))
        {
            await AssertErrorAsync(denied, 403, AuthorizationErrorCodes.ApplicationAccessDenied);
        }

        // Grant application.admin explicitly; update succeeds.
        await Database.CreateResourcePolicyAsync(
            ApplicationId,
            AuthorizationContractConstants.ResourceTypeApplication,
            ApplicationCode,
            AuthorizationContractConstants.ActionAdmin,
            AuthorizationContractConstants.EffectPermit,
            AuthorizationContractConstants.PlatformAdminRole);

        using (var permitted = await SendAsync(HttpMethod.Put, path, body, apiKey: adminKey))
        {
            Assert.Equal(200, (int)permitted.StatusCode);
            var json = await ReadJsonAsync(permitted);
            Assert.Equal("新名称", json.GetProperty("display_name").GetString());
            Assert.Equal("archived", json.GetProperty("status").GetString());
        }
    }

    [Fact]
    public async Task RuntimePageInteractAuthorize_RequiresAccessAndInteractIndependentlyFromRead()
    {
        const string adminKey = "interact-admin-key";
        const string readerKey = "interact-reader-key";
        const string interactorKey = "interact-allowed-key";
        await Database.CreateBusinessPrincipalWithRoleAsync("interact.admin", adminKey, AuthorizationContractConstants.PlatformAdminRole);
        await Database.CreateBusinessPrincipalWithRoleAsync("interact.reader", readerKey, "reader_only");
        await Database.CreateBusinessPrincipalWithRoleAsync("interact.user", interactorKey, "interactor_role");

        // Admin policies to create and publish the page.
        foreach (var (type, id, action) in new[]
                 {
                     (AuthorizationContractConstants.ResourceTypeApplication, ApplicationCode, AuthorizationContractConstants.ActionAccess),
                     (AuthorizationContractConstants.ResourceTypePage, "interact_page", AuthorizationContractConstants.ActionDesign),
                     (AuthorizationContractConstants.ResourceTypePage, "interact_page", AuthorizationContractConstants.ActionPublish),
                     (AuthorizationContractConstants.ResourceTypeApplication, ApplicationCode, AuthorizationContractConstants.ActionAccess),
                 }.Distinct())
        {
            await Database.CreateResourcePolicyAsync(ApplicationId, type, id, action, AuthorizationContractConstants.EffectPermit, AuthorizationContractConstants.PlatformAdminRole);
        }

        // reader_only has access + read, NOT interact.
        await Database.CreateResourcePolicyAsync(ApplicationId, AuthorizationContractConstants.ResourceTypeApplication, ApplicationCode, AuthorizationContractConstants.ActionAccess, AuthorizationContractConstants.EffectPermit, "reader_only");
        await Database.CreateResourcePolicyAsync(ApplicationId, AuthorizationContractConstants.ResourceTypePage, "interact_page", AuthorizationContractConstants.ActionRead, AuthorizationContractConstants.EffectPermit, "reader_only");

        // interactor_role has access + interact.
        await Database.CreateResourcePolicyAsync(ApplicationId, AuthorizationContractConstants.ResourceTypeApplication, ApplicationCode, AuthorizationContractConstants.ActionAccess, AuthorizationContractConstants.EffectPermit, "interactor_role");
        await Database.CreateResourcePolicyAsync(ApplicationId, AuthorizationContractConstants.ResourceTypePage, "interact_page", AuthorizationContractConstants.ActionInteract, AuthorizationContractConstants.EffectPermit, "interactor_role");

        var authorizePath = $"/api/v1/runtime/applications/{ApplicationCode}/ui-definitions/interact_page/interact/authorize";

        // Unpublished page: reader_only is denied with 403 PAGE_ACCESS_DENIED (no existence leak); interactor gets 404 UI_DEFINITION_NOT_PUBLISHED.
        using (var readDenied = await SendAsync(HttpMethod.Post, authorizePath, apiKey: readerKey))
        {
            await AssertErrorAsync(readDenied, 403, AuthorizationErrorCodes.PageAccessDenied);
        }

        using (var unpublished = await SendAsync(HttpMethod.Post, authorizePath, apiKey: interactorKey))
        {
            await AssertErrorAsync(unpublished, 404, "UI_DEFINITION_NOT_PUBLISHED");
        }

        // Save and publish page using the canonical valid UI definition sample.
        var validDefinition = ParseValidDefinition();
        validDefinition["page_id"] = "interact_page";
        using (var save = await SendAsync(HttpMethod.Put, PagePath("interact_page"), SaveBody(0, validDefinition.ToJsonString()), apiKey: adminKey))
        {
            Assert.Equal(201, (int)save.StatusCode);
        }

        using (var publish = await SendAsync(HttpMethod.Post, $"{PagePath("interact_page")}/publish", """{ "expected_revision": 1 }""", apiKey: adminKey))
        {
            Assert.Equal(200, (int)publish.StatusCode);
        }

        // Published page: interactor succeeds; reader_only is still denied 403 PAGE_ACCESS_DENIED.
        using (var allowed = await SendAsync(HttpMethod.Post, authorizePath, apiKey: interactorKey))
        {
            Assert.Equal(200, (int)allowed.StatusCode);
            var json = await ReadJsonAsync(allowed);
            Assert.True(json.GetProperty("permitted").GetBoolean());
            Assert.Equal("interact", json.GetProperty("action").GetString());
        }

        using (var stillDenied = await SendAsync(HttpMethod.Post, authorizePath, apiKey: readerKey))
        {
            await AssertErrorAsync(stillDenied, 403, AuthorizationErrorCodes.PageAccessDenied);
        }
    }

    [Fact]
    public async Task BusinessModuleResourcePolicy_CreatePublishAndActivateDeny_AreAccepted()
    {
        using (var publish = await SendAsync(
                   HttpMethod.Post,
                   PoliciesPath(),
                   """
                   {
                     "resource_type": "business_module",
                     "resource_id": "sales_order",
                     "action": "publish",
                     "effect": "permit",
                     "subject_type": "role",
                     "subject_id": "sales_manager",
                     "department_scope": "global",
                     "department_id": null,
                     "expected_revision": 0
                   }
                   """))
        {
            Assert.Equal(201, (int)publish.StatusCode);
            var body = await ReadJsonAsync(publish);
            var policy = body.GetProperty("policy");
            Assert.Equal("business_module", policy.GetProperty("resource_type").GetString());
            Assert.Equal("sales_order", policy.GetProperty("resource_id").GetString());
            Assert.Equal("publish", policy.GetProperty("action").GetString());
        }

        using (var denyActivate = await SendAsync(
                   HttpMethod.Post,
                   PoliciesPath(),
                   """
                   {
                     "resource_type": "business_module",
                     "resource_id": "sales_order",
                     "action": "activate",
                     "effect": "deny",
                     "subject_type": "role",
                     "subject_id": "sales_manager",
                     "department_scope": "global",
                     "department_id": null,
                     "expected_revision": 1
                   }
                   """))
        {
            Assert.Equal(201, (int)denyActivate.StatusCode);
            var body = await ReadJsonAsync(denyActivate);
            Assert.Equal("deny", body.GetProperty("policy").GetProperty("effect").GetString());
            Assert.Equal(2L, body.GetProperty("revision").GetInt64());
        }

        using (var unknown = await SendAsync(
                   HttpMethod.Post,
                   PoliciesPath(),
                   """
                   {
                     "resource_type": "business_module",
                     "resource_id": "sales_order",
                     "action": "delete",
                     "effect": "permit",
                     "subject_type": "role",
                     "subject_id": "sales_manager",
                     "department_scope": "global",
                     "department_id": null,
                     "expected_revision": 2
                   }
                   """))
        {
            var status = (int)unknown.StatusCode;
            Assert.True(status is 400 or 422, $"Unknown BusinessModule action unexpectedly returned {status}.");
        }
    }

    private static void AssertPolicySnakeCaseSchema(JsonElement policy)
    {
        var requiredProperties = new[]
        {
            "policy_id",
            "application_id",
            "resource_type",
            "resource_id",
            "action",
            "effect",
            "subject_type",
            "subject_id",
            "department_scope",
            "department_id",
            "status",
            "created_at",
            "created_by",
            "updated_at",
            "updated_by"
        };

        foreach (var name in requiredProperties)
        {
            Assert.True(policy.TryGetProperty(name, out _), $"Expected snake_case property '{name}' in policy payload.");
        }
    }
}
