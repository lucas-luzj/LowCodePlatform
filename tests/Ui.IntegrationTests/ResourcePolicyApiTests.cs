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
        Assert.Equal(1L, await Database.CountAuditEventsAsync("resource_policy.create"));
        Assert.Equal(1L, await Database.CountAuditEventsAsync("resource_policy.update"));
        Assert.Equal(1L, await Database.CountAuditEventsAsync("resource_policy.revoke"));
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
              "department_id": null
            }
            """;

        using (var first = await SendAsync(HttpMethod.Post, PoliciesPath(), payload))
        {
            Assert.Equal(201, (int)first.StatusCode);
        }

        // Global scope uses NULL department_id; NULLS NOT DISTINCT must reject the duplicate.
        using (var duplicate = await SendAsync(HttpMethod.Post, PoliciesPath(), payload))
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
                     "department_scope": "global"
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

        Assert.Equal(0L, await Database.CountAuditEventsAsync("resource_policy.update"));
        Assert.Equal(0L, await Database.CountAuditEventsAsync("resource_policy.revoke"));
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
                  "status": "active"
                }
                """);
            await AssertErrorAsync(updateResponse, 404, AuthorizationErrorCodes.PolicyNotFound);

            using var revokeResponse = await SendAsync(
                HttpMethod.Post,
                RevokePath(policyId),
                "{}");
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
                     "department_scope": "global"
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
                     "status": "active"
                   }
                   """))
        {
            await AssertErrorAsync(update, 404, "APPLICATION_NOT_FOUND");
        }

        using (var revoke = await SendAsync(HttpMethod.Post, RevokePath(policyId, "missing_app"), "{}"))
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
            await AssertErrorAsync(anon, 401, "UNAUTHORIZED");

            using var business = await SendAsync(method, path, json, apiKey: businessKey);
            await AssertErrorAsync(business, 403, AuthorizationErrorCodes.AdminPermissionRequired);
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
