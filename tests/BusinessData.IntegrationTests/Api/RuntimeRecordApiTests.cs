using System.Text.Json;
using LowCodePlatform.BusinessData.Contracts;
using LowCodePlatform.BusinessData.IntegrationTests.Support;
using Xunit;

namespace LowCodePlatform.BusinessData.IntegrationTests.Api;

public sealed class RuntimeRecordApiTests : RuntimeApiTestBase
{
    protected override Task OnInitializedAsync() => SeedSalesDemoAsync();

    [PostgresFact]
    public async Task CreateAndGetRecord_Returns201WithLocationAndETag_AndServerSystemMetadata()
    {
        var createResponse = await SendAsync(
            HttpMethod.Post,
            RecordPath("sales_demo", "customer"),
            """{ "data": { "customer_code": "C0001", "name": "示例客户" } }""");

        Assert.Equal(201, (int)createResponse.StatusCode);
        Assert.Equal("\"1\"", createResponse.Headers.ETag?.Tag);

        var created = await ReadJsonAsync(createResponse);
        var recordId = created.GetProperty("id").GetGuid();
        Assert.Equal(1, created.GetProperty("version").GetInt64());
        Assert.Equal("customer", created.GetProperty("entity_code").GetString());
        Assert.Equal(
            $"/api/v1/runtime/applications/sales_demo/entities/customer/records/{recordId:D}",
            createResponse.Headers.Location?.ToString());

        var system = created.GetProperty("system");
        Assert.Equal(DefaultOperatorId, system.GetProperty("created_by").GetGuid());
        Assert.Equal(DefaultOperatorId, system.GetProperty("modified_by").GetGuid());
        Assert.Equal(DefaultOperatorId, system.GetProperty("owner_user_id").GetGuid());
        Assert.False(system.TryGetProperty("owner_department_id", out _));
        Assert.Equal(1, system.GetProperty("definition_version").GetInt32());
        Assert.Equal(1, system.GetProperty("mapping_version").GetInt32());
        Assert.Equal("C0001", created.GetProperty("data").GetProperty("customer_code").GetString());
        Assert.Equal("示例客户", created.GetProperty("data").GetProperty("name").GetString());

        var getResponse = await SendAsync(
            HttpMethod.Get,
            $"{RecordPath("sales_demo", "customer")}/{recordId:D}");

        Assert.Equal(200, (int)getResponse.StatusCode);
        Assert.Equal("\"1\"", getResponse.Headers.ETag?.Tag);
        var fetched = await ReadJsonAsync(getResponse);
        Assert.Equal(recordId, fetched.GetProperty("id").GetGuid());
        Assert.Equal("示例客户", fetched.GetProperty("data").GetProperty("name").GetString());
        Assert.Equal(DefaultOperatorId, fetched.GetProperty("system").GetProperty("created_by").GetGuid());
    }

    [PostgresFact]
    public async Task CreateRecord_IgnoresClientIdentityHeaders_AndRejectsSystemFieldWrites()
    {
        var createResponse = await SendAsync(
            HttpMethod.Post,
            RecordPath("sales_demo", "customer"),
            """{ "data": { "customer_code": "C0002", "name": "伪造身份测试" } }""",
            configure: request =>
            {
                request.Headers.Add("X-User-Id", "99999999-9999-4999-8999-999999999999");
                request.Headers.Add("X-Operator-Id", "99999999-9999-4999-8999-999999999999");
                request.Headers.Add("X-Department-Id", "88888888-8888-4888-8888-888888888888");
            });

        Assert.Equal(201, (int)createResponse.StatusCode);
        var created = await ReadJsonAsync(createResponse);
        var system = created.GetProperty("system");
        Assert.Equal(DefaultOperatorId, system.GetProperty("created_by").GetGuid());
        Assert.Equal(DefaultOperatorId, system.GetProperty("modified_by").GetGuid());
        Assert.Equal(DefaultOperatorId, system.GetProperty("owner_user_id").GetGuid());
        Assert.False(system.TryGetProperty("owner_department_id", out _));

        var forgedResponse = await SendAsync(
            HttpMethod.Post,
            RecordPath("sales_demo", "customer"),
            """{ "data": { "customer_code": "C0003", "name": "伪造系统字段", "created_by": "99999999-9999-4999-8999-999999999999" } }""");

        var error = await AssertErrorAsync(
            forgedResponse,
            422,
            BusinessDataErrorCodes.SystemFieldWriteForbidden);
        var diagnostics = error.GetProperty("diagnostics");
        Assert.Equal(JsonValueKind.Array, diagnostics.ValueKind);
        Assert.True(diagnostics.GetArrayLength() > 0);
        var diagnostic = diagnostics[0];
        Assert.Equal(BusinessDataErrorCodes.SystemFieldWriteForbidden, diagnostic.GetProperty("code").GetString());
        Assert.Equal("error", diagnostic.GetProperty("severity").GetString());
        Assert.Equal("customer", diagnostic.GetProperty("definition_id").GetString());
        Assert.Equal("data.created_by", diagnostic.GetProperty("path").GetString());
        Assert.False(string.IsNullOrWhiteSpace(diagnostic.GetProperty("message").GetString()));
    }

    [PostgresFact]
    public async Task LegacyCreateRecord_RequiresApplicationAccessAndFieldWritePermission()
    {
        await ExecuteSqlAsync(
            """
            DELETE FROM auth.resource_policy
            WHERE resource_type = 'application'
              AND resource_id = 'sales_demo'
              AND action = 'access';
            UPDATE auth.resource_policy_revision
            SET revision = revision + 1, updated_at = now()
            WHERE application_id = (
                SELECT id FROM definition.application WHERE application_code = 'sales_demo'
            );
            """);

        var beforeDeniedAppWrite = await CountRowsAsync("business_record");
        using (var noApplicationAccess = await SendAsync(
                   HttpMethod.Post,
                   RecordPath("sales_demo", "customer"),
                   """{ "data": { "customer_code": "LEGACY-AUTH-APP", "name": "不允许创建" } }"""))
        {
            await AssertErrorAsync(
                noApplicationAccess,
                403,
                LowCodePlatform.Authorization.Contracts.AuthorizationErrorCodes.ApplicationAccessDenied);
        }
        Assert.Equal(beforeDeniedAppWrite, await CountRowsAsync("business_record"));

        await SeedRuntimeReadAuthorizationAsync("sales_demo", ["customer"]);
        await ExecuteSqlAsync(
            """
            UPDATE auth.resource_policy_revision
            SET revision = revision + 1, updated_at = now()
            WHERE application_id = (
                SELECT id FROM definition.application WHERE application_code = 'sales_demo'
            );
            UPDATE auth.access_policy
            SET field_policies_json = '{"name":{"level":"Read"}}'::jsonb
            WHERE entity_code = 'customer'
              AND role_code = 'runtime_tester';
            """);

        var beforeDeniedFieldWrite = await CountRowsAsync("business_record");
        using var deniedFieldWrite = await SendAsync(
            HttpMethod.Post,
            RecordPath("sales_demo", "customer"),
            """{ "data": { "customer_code": "LEGACY-AUTH-FIELD", "name": "字段不可写" } }""");
        await AssertErrorAsync(
            deniedFieldWrite,
            403,
            "OPERATION_FIELD_FORBIDDEN");
        Assert.Equal(beforeDeniedFieldWrite, await CountRowsAsync("business_record"));
    }

    [PostgresFact]
    public async Task LegacyUpdateRecord_EnforcesRecordScopeBeforeMutation()
    {
        var created = await CreateCustomerAsync("LEGACY-SCOPE-001", "范围写入测试");
        var recordId = created.GetProperty("id").GetGuid();

        await ExecuteSqlAsync(
            $$"""
            UPDATE auth.access_policy
            SET record_scope_json = '{"kind":"created_by_self"}'::jsonb
            WHERE entity_code = 'customer'
              AND role_code = 'runtime_tester';

            UPDATE business.business_record
            SET created_by = '99999999-9999-4999-8999-999999999999'
            WHERE id = '{{recordId:D}}';
            """);

        using var response = await SendAsync(
            HttpMethod.Patch,
            $"{RecordPath("sales_demo", "customer")}/{recordId:D}",
            """{ "data": { "name": "越权修改" } }""",
            configure: request => request.Headers.TryAddWithoutValidation("If-Match", "\"1\""));
        await AssertErrorAsync(response, 403, "OPERATION_FORBIDDEN");
    }

    [PostgresFact]
    public async Task GetRecord_RequiresApplicationAndEntityAuthorizationBeforeReturningData()
    {
        var created = await CreateCustomerAsync("AUTH-001", "受保护客户");
        var recordId = created.GetProperty("id").GetGuid();
        var path = $"{RecordPath("sales_demo", "customer")}/{recordId:D}";

        await ExecuteSqlAsync(
            """
            DELETE FROM auth.resource_policy
            WHERE resource_type = 'application'
              AND resource_id = 'sales_demo'
              AND action = 'access';

            -- Direct SQL fixture mutations must advance the authoritative application
            -- policy revision, exactly as the policy-management service does.
            UPDATE auth.resource_policy_revision
            SET revision = revision + 1, updated_at = now()
            WHERE application_id = (
                SELECT id FROM definition.application WHERE application_code = 'sales_demo'
            );
            """);
        using (var noApplicationAccess = await SendAsync(HttpMethod.Get, path))
        {
            await AssertErrorAsync(
                noApplicationAccess,
                403,
                LowCodePlatform.Authorization.Contracts.AuthorizationErrorCodes.ApplicationAccessDenied);
        }

        await ExecuteSqlAsync(
            """
            INSERT INTO auth.resource_policy
                (id, application_id, resource_type, resource_id, action, effect,
                 subject_type, subject_id, department_scope, department_id, status)
            SELECT gen_random_uuid(), app.id, 'application', app.application_code, 'access', 'permit',
                   'role', 'runtime_tester', 'global', NULL, 'active'
            FROM definition.application app
            WHERE app.application_code = 'sales_demo'
            ON CONFLICT DO NOTHING;
            UPDATE auth.resource_policy_revision
            SET revision = revision + 1, updated_at = now()
            WHERE application_id = (
                SELECT id FROM definition.application WHERE application_code = 'sales_demo'
            );
            """);
        await ExecuteSqlAsync(
            $$"""
            -- The shared integration principal may carry more than one role from prior
            -- fixture setup. Deny every assigned role so the test isolates entity PDP
            -- enforcement instead of depending on a fixture's incidental role set.
            INSERT INTO auth.access_policy
                (id, application_id, entity_code, role_code, effect, record_scope_json,
                 field_policies_json, allow_aggregate, priority, is_active)
            SELECT gen_random_uuid(), app.id, 'customer', role.code, 'deny',
                   '{"kind":"all"}'::jsonb, '{}'::jsonb, FALSE, 100, TRUE
            FROM definition.application app
            CROSS JOIN auth.principal_role principal_role
            JOIN auth.role role ON role.id = principal_role.role_id
            WHERE app.application_code = 'sales_demo'
              AND principal_role.principal_id = '{{DefaultOperatorId:D}}'
            ON CONFLICT (application_id, entity_code, role_code)
            DO UPDATE SET effect = 'deny',
                          record_scope_json = '{"kind":"all"}'::jsonb,
                          field_policies_json = '{}'::jsonb,
                          is_active = TRUE;
            """);

        using var noEntityAccess = await SendAsync(HttpMethod.Get, path);
        await AssertErrorAsync(
            noEntityAccess,
            403,
            LowCodePlatform.Authorization.Contracts.AuthorizationErrorCodes.Forbidden);
    }

    [PostgresFact]
    public async Task GetRecord_AppliesRecordFieldPoliciesBeforeReturningData()
    {
        using var createResponse = await SendAsync(
            HttpMethod.Post,
            RecordPath("sales_demo", "customer"),
            """{ "data": { "customer_code": "AUTH-002", "name": "字段权限客户", "contact_phone": "13800138000" } }""");
        Assert.Equal(201, (int)createResponse.StatusCode);
        var created = await ReadJsonAsync(createResponse);
        var recordId = created.GetProperty("id").GetGuid();

        await ExecuteSqlAsync(
            """
            UPDATE auth.access_policy
            SET field_policies_json =
                '{"name":{"level":"Hidden"},"contact_phone":{"level":"Masked","mask_strategy":"phone"}}'::jsonb
            WHERE entity_code = 'customer'
              AND role_code = 'runtime_tester';
            """);

        using var response = await SendAsync(
            HttpMethod.Get,
            $"{RecordPath("sales_demo", "customer")}/{recordId:D}");
        Assert.Equal(200, (int)response.StatusCode);
        var body = await ReadJsonAsync(response);
        var data = body.GetProperty("data");
        Assert.False(data.TryGetProperty("name", out _));
        Assert.Equal("138****8000", data.GetProperty("contact_phone").GetString());
    }

    [PostgresFact]
    public async Task GetRecord_EnforcesRecordScopeBeforeReturningData()
    {
        var created = await CreateCustomerAsync("AUTH-003", "范围权限客户");
        var recordId = created.GetProperty("id").GetGuid();

        await ExecuteSqlAsync(
            $$"""
            UPDATE auth.access_policy
            SET record_scope_json = '{"kind":"created_by_self"}'::jsonb
            WHERE entity_code = 'customer'
              AND role_code = 'runtime_tester';

            UPDATE business.business_record
            SET created_by = '99999999-9999-4999-8999-999999999999'
            WHERE id = '{{recordId:D}}';
            """);

        using var response = await SendAsync(
            HttpMethod.Get,
            $"{RecordPath("sales_demo", "customer")}/{recordId:D}");
        await AssertErrorAsync(
            response,
            403,
            "OPERATION_FORBIDDEN");
    }

    [PostgresFact]
    public async Task GetRecord_WhenMissing_Returns404WithEmptyDiagnosticsArray()
    {
        var response = await SendAsync(
            HttpMethod.Get,
            $"{RecordPath("sales_demo", "customer")}/{Guid.NewGuid():D}");

        var error = await AssertErrorAsync(response, 404, BusinessDataErrorCodes.RecordNotFound);
        var diagnostics = error.GetProperty("diagnostics");
        Assert.Equal(JsonValueKind.Array, diagnostics.ValueKind);
        Assert.Equal(0, diagnostics.GetArrayLength());
    }

    [PostgresFact]
    public async Task UpdateRecord_RequiresIfMatch_SupportsQuotedAndUnquotedVersions_AndReturns409OnConflict()
    {
        var created = await CreateCustomerAsync("C0004", "原名称");
        var recordId = created.GetProperty("id").GetGuid();
        var path = $"{RecordPath("sales_demo", "customer")}/{recordId:D}";

        var missingHeader = await SendAsync(
            HttpMethod.Patch,
            path,
            """{ "data": { "name": "缺少版本" } }""");
        await AssertErrorAsync(missingHeader, 428, BusinessDataErrorCodes.PreconditionRequired);

        var malformedHeader = await SendAsync(
            HttpMethod.Patch,
            path,
            """{ "data": { "name": "非法版本" } }""",
            configure: request => request.Headers.TryAddWithoutValidation("If-Match", "not-a-number"));
        await AssertErrorAsync(malformedHeader, 428, BusinessDataErrorCodes.PreconditionRequired);

        var updateResponse = await SendAsync(
            HttpMethod.Patch,
            path,
            """{ "data": { "name": "修改后的名称" } }""",
            configure: request => request.Headers.TryAddWithoutValidation("If-Match", "\"1\""));
        Assert.Equal(200, (int)updateResponse.StatusCode);
        Assert.Equal("\"2\"", updateResponse.Headers.ETag?.Tag);

        var updated = await ReadJsonAsync(updateResponse);
        Assert.Equal(2, updated.GetProperty("version").GetInt64());
        Assert.Equal("修改后的名称", updated.GetProperty("data").GetProperty("name").GetString());
        Assert.Equal("C0004", updated.GetProperty("data").GetProperty("customer_code").GetString());
        Assert.Equal(DefaultOperatorId, updated.GetProperty("system").GetProperty("modified_by").GetGuid());

        var staleResponse = await SendAsync(
            HttpMethod.Patch,
            path,
            """{ "data": { "name": "并发修改" } }""",
            configure: request => request.Headers.TryAddWithoutValidation("If-Match", "1"));
        var staleError = await AssertErrorAsync(staleResponse, 409, BusinessDataErrorCodes.RecordVersionConflict);
        Assert.Equal(0, staleError.GetProperty("diagnostics").GetArrayLength());

        var secondUpdate = await SendAsync(
            HttpMethod.Patch,
            path,
            """{ "data": { "name": "再次修改" } }""",
            configure: request => request.Headers.TryAddWithoutValidation("If-Match", "2"));
        Assert.Equal(200, (int)secondUpdate.StatusCode);
        Assert.Equal("\"3\"", secondUpdate.Headers.ETag?.Tag);

        var getResponse = await SendAsync(HttpMethod.Get, path);
        Assert.Equal(200, (int)getResponse.StatusCode);
        Assert.Equal("\"3\"", getResponse.Headers.ETag?.Tag);
        var fetched = await ReadJsonAsync(getResponse);
        Assert.Equal(3, fetched.GetProperty("version").GetInt64());
        Assert.Equal("再次修改", fetched.GetProperty("data").GetProperty("name").GetString());
    }

    [PostgresFact]
    public async Task UpdateRecord_ValidationFailure_Returns422WithDiagnosticsEnvelope()
    {
        var created = await CreateCustomerAsync("C0005", "校验测试");
        var recordId = created.GetProperty("id").GetGuid();

        var response = await SendAsync(
            HttpMethod.Patch,
            $"{RecordPath("sales_demo", "customer")}/{recordId:D}",
            """{ "data": { "unknown_field": "x" } }""",
            configure: request => request.Headers.TryAddWithoutValidation("If-Match", "\"1\""));

        var error = await AssertErrorAsync(response, 422, BusinessDataErrorCodes.UnknownField);
        var diagnostics = error.GetProperty("diagnostics");
        Assert.Equal(JsonValueKind.Array, diagnostics.ValueKind);
        Assert.True(diagnostics.GetArrayLength() > 0);
        var diagnostic = diagnostics[0];
        Assert.Equal(BusinessDataErrorCodes.UnknownField, diagnostic.GetProperty("code").GetString());
        Assert.Equal("error", diagnostic.GetProperty("severity").GetString());
        Assert.Equal("customer", diagnostic.GetProperty("definition_id").GetString());
        Assert.Equal("data.unknown_field", diagnostic.GetProperty("path").GetString());
    }

    [PostgresFact]
    public async Task DeleteRecord_RequiresIfMatch_SoftDeletesAndHidesRecord()
    {
        var created = await CreateCustomerAsync("C0006", "待删除客户");
        var recordId = created.GetProperty("id").GetGuid();
        var path = $"{RecordPath("sales_demo", "customer")}/{recordId:D}";

        var missingHeader = await SendAsync(HttpMethod.Delete, path);
        await AssertErrorAsync(missingHeader, 428, BusinessDataErrorCodes.PreconditionRequired);

        var malformedHeader = await SendAsync(
            HttpMethod.Delete,
            path,
            configure: request => request.Headers.TryAddWithoutValidation("If-Match", "\"abc\""));
        await AssertErrorAsync(malformedHeader, 428, BusinessDataErrorCodes.PreconditionRequired);

        var staleVersion = await SendAsync(
            HttpMethod.Delete,
            path,
            configure: request => request.Headers.TryAddWithoutValidation("If-Match", "\"9\""));
        await AssertErrorAsync(staleVersion, 409, BusinessDataErrorCodes.RecordVersionConflict);

        var deleteResponse = await SendAsync(
            HttpMethod.Delete,
            path,
            configure: request => request.Headers.TryAddWithoutValidation("If-Match", "\"1\""));
        Assert.Equal(204, (int)deleteResponse.StatusCode);
        Assert.Equal(string.Empty, await deleteResponse.Content.ReadAsStringAsync());

        var getResponse = await SendAsync(HttpMethod.Get, path);
        await AssertErrorAsync(getResponse, 404, BusinessDataErrorCodes.RecordNotFound);

        var deleteAgain = await SendAsync(
            HttpMethod.Delete,
            path,
            configure: request => request.Headers.TryAddWithoutValidation("If-Match", "\"1\""));
        await AssertErrorAsync(deleteAgain, 404, BusinessDataErrorCodes.RecordNotFound);
    }

    [PostgresFact]
    public async Task OversizedBody_Returns413RequestSizeExceeded_ForCreateAndUpdate()
    {
        var padding = new string('a', BusinessDataContractConstants.MaxRequestBytes + 1024);
        var oversizedCreateBody =
            $$"""{ "data": { "customer_code": "C0007", "name": "超大请求", "address": "{{padding}}" } }""";

        var createResponse = await SendAsync(
            HttpMethod.Post,
            RecordPath("sales_demo", "customer"),
            oversizedCreateBody);
        var createError = await AssertErrorAsync(
            createResponse,
            413,
            BusinessDataErrorCodes.RequestSizeExceeded);
        Assert.Equal(JsonValueKind.Array, createError.GetProperty("diagnostics").ValueKind);

        var created = await CreateCustomerAsync("C0008", "正常大小");
        var recordId = created.GetProperty("id").GetGuid();
        var oversizedUpdateBody =
            $$"""{ "data": { "address": "{{padding}}" } }""";
        var updateResponse = await SendAsync(
            HttpMethod.Patch,
            $"{RecordPath("sales_demo", "customer")}/{recordId:D}",
            oversizedUpdateBody,
            configure: request => request.Headers.TryAddWithoutValidation("If-Match", "\"1\""));
        await AssertErrorAsync(updateResponse, 413, BusinessDataErrorCodes.RequestSizeExceeded);
    }
}
