using System.Text.Json;
using LowCodePlatform.Authorization.Contracts;
using LowCodePlatform.Authorization.Infrastructure.Security;
using LowCodePlatform.Query.IntegrationTests.Api;
using Xunit;

namespace LowCodePlatform.Query.IntegrationTests.Acceptance;

/// <summary>
/// Shared three-role sales scenario (DOC-019 §2.12) used by the A-3 acceptance and security
/// suites. Every test method gets an isolated temporary database with the 8 sales-demo
/// definition files imported and published, three principals seeded in <c>auth.*</c>
/// (sales rep A / sales rep B / sales manager) and deterministic business records created
/// through the runtime REST API using each principal's own API key.
/// </summary>
public abstract class SalesScenarioTestBase : QueryApiTestBase
{
    protected const string SalesRepRole = "sales_rep";
    protected const string SalesManagerRole = "sales_manager";
    protected const string ApiKeyA = "sk-a3-sales-rep-a-test-key";
    protected const string ApiKeyB = "sk-a3-sales-rep-b-test-key";
    protected const string ApiKeyManager = "sk-a3-sales-manager-test-key";

    protected const string CustomerAddressA = "甲客户秘密地址";
    protected const string CustomerAddressB = "乙客户秘密地址";
    protected const string CustomerPhoneA = "13800138000";
    protected const string CustomerPhoneB = "13900139000";

    protected Guid ApplicationId { get; private set; }
    protected Guid DepartmentSalesId { get; private set; }
    protected Guid DepartmentOtherId { get; private set; }
    protected Guid PrincipalAId { get; private set; }
    protected Guid PrincipalBId { get; private set; }
    protected Guid PrincipalManagerId { get; private set; }
    protected Guid CustomerAId { get; private set; }
    protected Guid CustomerBId { get; private set; }
    protected Guid OrderA1Id { get; private set; }
    protected Guid OrderA2Id { get; private set; }
    protected Guid OrderB1Id { get; private set; }
    protected Guid OrderOtherId { get; private set; }

    protected override async Task OnInitializedAsync()
    {
        await SeedSalesDemoAsync();
        await SeedScenarioAsync();
    }

    private async Task SeedScenarioAsync()
    {
        ApplicationId = await GetApplicationDbIdAsync();

        DepartmentSalesId = await Database.CreateDepartmentAsync("dept_sales", "销售部");
        DepartmentOtherId = await Database.CreateDepartmentAsync("dept_other", "其他部门");

        await Database.CreateRoleAsync(SalesRepRole, "销售员");
        await Database.CreateRoleAsync(SalesManagerRole, "销售经理");

        PrincipalAId = await Database.CreatePrincipalAsync(
            "sales.rep.a",
            ApiKeyHasher.ComputeSha256Hex(ApiKeyA),
            isActive: true,
            departmentId: DepartmentSalesId,
            displayName: "销售员A");
        await Database.AssignRoleAsync(PrincipalAId, SalesRepRole);

        PrincipalBId = await Database.CreatePrincipalAsync(
            "sales.rep.b",
            ApiKeyHasher.ComputeSha256Hex(ApiKeyB),
            isActive: true,
            departmentId: DepartmentSalesId,
            displayName: "销售员B");
        await Database.AssignRoleAsync(PrincipalBId, SalesRepRole);

        PrincipalManagerId = await Database.CreatePrincipalAsync(
            "sales.manager",
            ApiKeyHasher.ComputeSha256Hex(ApiKeyManager),
            isActive: true,
            departmentId: DepartmentSalesId,
            displayName: "销售经理");
        // Membership manager attribute drives PrincipalContext.ManagedDepartmentIds;
        // the role is scoped to the sales department active context.
        await Database.UpsertMembershipAsync(PrincipalManagerId, DepartmentSalesId, isPrimary: true, isManager: true);
        await Database.AssignRoleAsync(PrincipalManagerId, SalesManagerRole, scopeDepartmentId: DepartmentSalesId);

        // During fixture creation, keep the sales-rep write policy broad enough for all
        // supplied customer/order fields. Query-specific read/mask/hidden semantics are applied
        // only after the data is persisted, so the fixture does not bypass production write rules.
        await SavePermitPolicyAsync(
            ApplicationId,
            "sales_order",
            SalesRepRole,
            recordScope: RecordScopeAst.OwnedBySelf(),
            allowAggregate: true);
        await SavePermitPolicyAsync(
            ApplicationId,
            "customer",
            SalesRepRole,
            recordScope: RecordScopeAst.OwnedBySelf(),
            allowAggregate: true);

        // Sales manager: records owned by managed departments only; aggregation allowed.
        await SavePermitPolicyAsync(
            ApplicationId,
            "sales_order",
            SalesManagerRole,
            recordScope: RecordScopeAst.ManagedDepartments(),
            allowAggregate: true);
        await SavePermitPolicyAsync(
            ApplicationId,
            "customer",
            SalesManagerRole,
            recordScope: RecordScopeAst.ManagedDepartments(),
            allowAggregate: true);
        await SavePermitPolicyAsync(
            ApplicationId,
            "product",
            SalesManagerRole,
            recordScope: RecordScopeAst.ManagedDepartments(),
            allowAggregate: true);
        await SavePermitPolicyAsync(
            ApplicationId,
            "sales_order_item",
            SalesManagerRole,
            recordScope: RecordScopeAst.ManagedDepartments(),
            allowAggregate: true);

        CustomerAId = await CreateRecordAsAsync(
            ApiKeyA,
            "customer",
            $$"""
            {
              "customer_code": "C-A-001",
              "name": "客户甲",
              "contact_phone": "{{CustomerPhoneA}}",
              "address": "{{CustomerAddressA}}"
            }
            """);
        CustomerBId = await CreateRecordAsAsync(
            ApiKeyB,
            "customer",
            $$"""
            {
              "customer_code": "C-B-001",
              "name": "客户乙",
              "contact_phone": "{{CustomerPhoneB}}",
              "address": "{{CustomerAddressB}}"
            }
            """);

        OrderA1Id = await CreateOrderAsAsync(ApiKeyA, "SO-A-001", CustomerAId, "approved", "100.00", "2026-01-10");
        OrderA2Id = await CreateOrderAsAsync(ApiKeyA, "SO-A-002", CustomerAId, "draft", "50.00", "2026-01-11");
        OrderB1Id = await CreateOrderAsAsync(ApiKeyB, "SO-B-001", CustomerBId, "approved", "999.00", "2026-01-12");
        OrderOtherId = await CreateOrderAsAsync(ApiKeyB, "SO-O-001", CustomerBId, "approved", "5000.00", "2026-01-13");

        // Department ownership drives the manager's managed_departments scope.
        await SetOwnerDepartmentAsync(CustomerAId, DepartmentSalesId);
        await SetOwnerDepartmentAsync(CustomerBId, DepartmentSalesId);
        await SetOwnerDepartmentAsync(OrderA1Id, DepartmentSalesId);
        await SetOwnerDepartmentAsync(OrderA2Id, DepartmentSalesId);
        await SetOwnerDepartmentAsync(OrderB1Id, DepartmentSalesId);
        await SetOwnerDepartmentAsync(OrderOtherId, DepartmentOtherId);

        // Apply the restrictive policies used by the query assertions only after all seed
        // records are created. Runtime record writes correctly reject Hidden/Masked fields;
        // moving setup data ahead of those policies preserves both write and query semantics.
        await SavePermitPolicyAsync(
            ApplicationId,
            "sales_order",
            SalesRepRole,
            recordScope: RecordScopeAst.OwnedBySelf(),
            fieldPolicies: new Dictionary<string, FieldPolicyRule>(StringComparer.Ordinal)
            {
                ["order_no"] = new(FieldPermissionLevel.Masked, "full")
            },
            allowAggregate: true);
        await SavePermitPolicyAsync(
            ApplicationId,
            "customer",
            SalesRepRole,
            recordScope: RecordScopeAst.OwnedBySelf(),
            fieldPolicies: new Dictionary<string, FieldPolicyRule>(StringComparer.Ordinal)
            {
                ["contact_phone"] = new(FieldPermissionLevel.Masked, "phone"),
                ["address"] = new(FieldPermissionLevel.Hidden)
            },
            allowAggregate: true);
    }

    protected async Task<Guid> CreateRecordAsAsync(string apiKey, string entityCode, string dataJson)
    {
        using var response = await SendAsync(
            HttpMethod.Post,
            $"/api/v1/runtime/applications/{SalesDemoApplication}/entities/{entityCode}/records",
            $$"""{ "data": {{dataJson}} }""",
            apiKey);
        Assert.Equal(201, (int)response.StatusCode);
        var body = await ReadJsonAsync(response);
        return body.GetProperty("id").GetGuid();
    }

    protected Task<Guid> CreateOrderAsAsync(
        string apiKey,
        string orderNo,
        Guid customerId,
        string status,
        string amount,
        string orderDate) =>
        CreateRecordAsAsync(
            apiKey,
            "sales_order",
            $$"""
            {
              "order_no": "{{orderNo}}",
              "customer_id": "{{customerId:D}}",
              "order_date": "{{orderDate}}",
              "business_status": "{{status}}",
              "total_amount": { "amount": "{{amount}}", "currency": "CNY" }
            }
            """);

    protected static IReadOnlyList<Guid> GetItemIds(JsonElement body)
    {
        Assert.Equal(JsonValueKind.Array, body.GetProperty("items").ValueKind);
        return body.GetProperty("items")
            .EnumerateArray()
            .Select(item => item.GetProperty("id").GetGuid())
            .ToArray();
    }

    protected static void AssertOrderIdSet(JsonElement body, params Guid[] expectedIds)
    {
        var actual = GetItemIds(body).OrderBy(static id => id).ToArray();
        var expected = expectedIds.OrderBy(static id => id).ToArray();
        Assert.Equal(expected, actual);
    }

    protected static async Task<(JsonElement Body, string Text)> ReadJsonAndTextAsync(HttpResponseMessage response)
    {
        var text = await response.Content.ReadAsStringAsync();
        using var document = JsonDocument.Parse(text);
        return (document.RootElement.Clone(), text);
    }
}
