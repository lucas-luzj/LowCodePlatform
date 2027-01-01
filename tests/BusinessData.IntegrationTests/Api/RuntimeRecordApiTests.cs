using System.Text.Json;
using LowCodePlatform.Authorization.Contracts;
using LowCodePlatform.BusinessData.Contracts;
using LowCodePlatform.BusinessData.IntegrationTests.Support;
using Xunit;

namespace LowCodePlatform.BusinessData.IntegrationTests.Api;

public sealed class RuntimeRecordApiTests : RuntimeApiTestBase
{
    protected override Task OnInitializedAsync() => SeedSalesDemoAsync();

    [PostgresFact]
    public async Task LegacyRecordCreateUpdateDeleteEndpoints_ArePermanentlyDisabled()
    {
        var created = await CreateCustomerAsync("LEGACY-001", "只读测试客户");
        var id = created.GetProperty("id").GetGuid();
        var path = $"{RecordPath("sales_demo", "customer")}/{id:D}";
        var before = await CountRowsAsync("business_record");
        using (var create = await SendAsync(HttpMethod.Post, RecordPath("sales_demo", "customer"),
                   """{ "data": { "customer_code": "LEGACY-002", "name": "禁止创建" } }"""))
        {
            var error = await AssertErrorAsync(create, 403, "LEGACY_WRITE_DISABLED");
            Assert.Contains(
                "/api/v1/runtime/applications/{applicationCode}/operations/{operationId}/execute",
                error.GetProperty("message").GetString());
        }
        using (var update = await SendAsync(HttpMethod.Patch, path,
                   """{ "data": { "name": "禁止修改" } }""",
                   configure: request => request.Headers.TryAddWithoutValidation("If-Match", "\"1\"")))
            await AssertErrorAsync(update, 403, "LEGACY_WRITE_DISABLED");
        using (var delete = await SendAsync(HttpMethod.Delete, path))
            await AssertErrorAsync(delete, 403, "LEGACY_WRITE_DISABLED");
        Assert.Equal(before, await CountRowsAsync("business_record"));
        using var get = await SendAsync(HttpMethod.Get, path);
        Assert.Equal(200, (int)get.StatusCode);
        Assert.Equal("只读测试客户", (await ReadJsonAsync(get)).GetProperty("data").GetProperty("name").GetString());
    }

    [PostgresFact]
    public async Task GetRecord_RequiresApplicationAndEntityAuthorizationBeforeReturningData()
    {
        var created = await CreateCustomerAsync("AUTH-001", "受保护客户");
        var path = $"{RecordPath("sales_demo", "customer")}/{created.GetProperty("id").GetGuid():D}";
        await ExecuteSqlAsync(
            """
            DELETE FROM auth.resource_policy
            WHERE resource_type = 'application' AND resource_id = 'sales_demo' AND action = 'access';
            UPDATE auth.resource_policy_revision SET revision = revision + 1, updated_at = now()
            WHERE application_id = (SELECT id FROM definition.application WHERE application_code = 'sales_demo');
            """);
        using (var deniedApp = await SendAsync(HttpMethod.Get, path))
            await AssertErrorAsync(deniedApp, 403, AuthorizationErrorCodes.ApplicationAccessDenied);
        await ExecuteSqlAsync(
            """
            INSERT INTO auth.resource_policy
                (id, application_id, resource_type, resource_id, action, effect,
                 subject_type, subject_id, department_scope, department_id, status)
            SELECT gen_random_uuid(), app.id, 'application', app.application_code, 'access', 'permit',
                   'role', 'runtime_tester', 'global', NULL, 'active'
            FROM definition.application app WHERE app.application_code = 'sales_demo'
            ON CONFLICT DO NOTHING;
            UPDATE auth.resource_policy_revision SET revision = revision + 1, updated_at = now()
            WHERE application_id = (SELECT id FROM definition.application WHERE application_code = 'sales_demo');
            """);
        await ExecuteSqlAsync(
            $$"""
            INSERT INTO auth.access_policy
                (id, application_id, entity_code, role_code, effect, record_scope_json,
                 field_policies_json, allow_aggregate, priority, is_active)
            SELECT gen_random_uuid(), app.id, 'customer', role.code, 'deny',
                   '{"kind":"all"}'::jsonb, '{}'::jsonb, FALSE, 100, TRUE
            FROM definition.application app
            CROSS JOIN auth.principal_role principal_role
            JOIN auth.role role ON role.id = principal_role.role_id
            WHERE app.application_code = 'sales_demo' AND principal_role.principal_id = '{{DefaultOperatorId:D}}'
            ON CONFLICT (application_id, entity_code, role_code)
            DO UPDATE SET effect='deny', record_scope_json='{"kind":"all"}'::jsonb,
                          field_policies_json='{}'::jsonb, is_active=TRUE;
            """);
        using var deniedEntity = await SendAsync(HttpMethod.Get, path);
        await AssertErrorAsync(deniedEntity, 403, AuthorizationErrorCodes.Forbidden);
    }

    [PostgresFact]
    public async Task GetRecord_AppliesRecordFieldPoliciesBeforeReturningData()
    {
        var id = await SeedBusinessRecordAsync("sales_demo", "customer",
            """{ "customer_code": "AUTH-002", "name": "字段权限客户", "contact_phone": "13800138000" }""");
        await ExecuteSqlAsync(
            """
            UPDATE auth.access_policy
            SET field_policies_json='{"name":{"level":"Hidden"},"contact_phone":{"level":"Masked","mask_strategy":"phone"}}'::jsonb
            WHERE entity_code='customer' AND role_code='runtime_tester';
            """);
        using var response = await SendAsync(HttpMethod.Get, $"{RecordPath("sales_demo", "customer")}/{id:D}");
        Assert.Equal(200, (int)response.StatusCode);
        var data = (await ReadJsonAsync(response)).GetProperty("data");
        Assert.False(data.TryGetProperty("name", out _));
        Assert.Equal("138****8000", data.GetProperty("contact_phone").GetString());
    }

    [PostgresFact]
    public async Task GetRecord_EnforcesRecordScopeBeforeReturningData()
    {
        var created = await CreateCustomerAsync("AUTH-003", "范围权限客户");
        var id = created.GetProperty("id").GetGuid();
        await ExecuteSqlAsync(
            $$"""
            UPDATE auth.access_policy SET record_scope_json='{"kind":"created_by_self"}'::jsonb
            WHERE entity_code='customer' AND role_code='runtime_tester';
            UPDATE business.business_record SET created_by='99999999-9999-4999-8999-999999999999'
            WHERE id='{{id:D}}';
            """);
        using var response = await SendAsync(HttpMethod.Get, $"{RecordPath("sales_demo", "customer")}/{id:D}");
        await AssertErrorAsync(response, 403, "OPERATION_FORBIDDEN");
    }

    [PostgresFact]
    public async Task GetRecord_WhenMissing_Returns404WithEmptyDiagnosticsArray()
    {
        using var response = await SendAsync(HttpMethod.Get, $"{RecordPath("sales_demo", "customer")}/{Guid.NewGuid():D}");
        var error = await AssertErrorAsync(response, 404, BusinessDataErrorCodes.RecordNotFound);
        Assert.Equal(JsonValueKind.Array, error.GetProperty("diagnostics").ValueKind);
        Assert.Equal(0, error.GetProperty("diagnostics").GetArrayLength());
    }
}
