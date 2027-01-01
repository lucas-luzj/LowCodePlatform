using System.Text.Json;
using LowCodePlatform.BusinessData.Contracts;
using Xunit;

namespace LowCodePlatform.BusinessData.UnitTests.Runtime;

public sealed class BusinessDataRuntimeCreateTests
{
    [Fact]
    public async Task CreateAsync_PersistsRecordWithServerControlledMetadata()
    {
        var harness = RuntimeHarness.CreateSalesDemo();
        var now = harness.Time.GetUtcNow();

        var result = await harness.Runtime.CreateAsync(
            RuntimeTestData.CreateCommand(RuntimeTestData.CustomerEntityCode, RuntimeTestData.CustomerJson()));

        Assert.Equal(RuntimeTestData.ApplicationDbId, result.ApplicationId);
        Assert.Equal(RuntimeTestData.CustomerEntityId, result.EntityId);
        Assert.Equal(RuntimeTestData.CustomerEntityCode, result.EntityCode);
        Assert.Equal(1, result.Version);
        Assert.Equal("C0001", result.Data.GetProperty("customer_code").GetString());
        Assert.Equal("示例客户", result.Data.GetProperty("name").GetString());
        Assert.Equal(RuntimeTestData.PrincipalId, result.System.CreatedBy);
        Assert.Equal(RuntimeTestData.PrincipalId, result.System.ModifiedBy);
        Assert.Equal(RuntimeTestData.PrincipalId, result.System.OwnerUserId);
        Assert.Equal(RuntimeTestData.DepartmentId, result.System.OwnerDepartmentId);
        Assert.Equal(now, result.System.CreatedAt);
        Assert.Equal(now, result.System.ModifiedAt);
        Assert.Equal(1, result.System.DefinitionVersion);
        Assert.Equal(1, result.System.MappingVersion);
        Assert.Null(result.Children);

        var stored = Assert.Single(harness.Records.All);
        Assert.Equal(result.Id, stored.Id);
        Assert.Equal(1, stored.Version);
        Assert.Equal(RuntimeTestData.PrincipalId, stored.CreatedBy);
        Assert.Equal(RuntimeTestData.DepartmentId, stored.OwnerDepartmentId);
        Assert.Null(stored.DeletedAt);
        Assert.NotNull(harness.Transactions.LastTransaction);
        Assert.Same(harness.Transactions.LastTransaction, harness.StorageMappings.LastProvisioningScope);
        Assert.Same(harness.Transactions.LastTransaction, harness.Records.LastWriteScope);
    }

    [Fact]
    public async Task CreateAsync_UsesExecutionContextPrincipalAndDepartment()
    {
        var harness = RuntimeHarness.CreateSalesDemo();
        var principal = Guid.Parse("abababab-0000-0000-0000-000000000001");
        var department = Guid.Parse("abababab-0000-0000-0000-000000000002");

        var result = await harness.Runtime.CreateAsync(RuntimeTestData.CreateCommand(
            RuntimeTestData.CustomerEntityCode,
            RuntimeTestData.CustomerJson(),
            context: RuntimeTestData.Context(principal, department)));

        Assert.Equal(principal, result.System.CreatedBy);
        Assert.Equal(principal, result.System.ModifiedBy);
        Assert.Equal(principal, result.System.OwnerUserId);
        Assert.Equal(department, result.System.OwnerDepartmentId);

        var withoutDepartment = await harness.Runtime.CreateAsync(RuntimeTestData.CreateCommand(
            RuntimeTestData.CustomerEntityCode,
            RuntimeTestData.CustomerJson(code: "C0002"),
            context: RuntimeTestData.Context(principal, includeDepartment: false)));
        Assert.Null(withoutDepartment.System.OwnerDepartmentId);
    }

    [Fact]
    public async Task CreateAsync_EmptyPrincipal_ThrowsUnauthorized()
    {
        var harness = RuntimeHarness.CreateSalesDemo();
        var context = RuntimeTestData.Context(principalId: Guid.Empty);

        var exception = await Assert.ThrowsAsync<BusinessDataException>(() =>
            harness.Runtime.CreateAsync(RuntimeTestData.CreateCommand(
                RuntimeTestData.CustomerEntityCode,
                RuntimeTestData.CustomerJson(),
                context: context)));

        Assert.Equal(BusinessDataErrorCodes.Unauthorized, exception.Code);
        Assert.Equal(401, exception.HttpStatusCode);
        Assert.Empty(harness.Records.All);
    }

    [Fact]
    public async Task CreateAsync_AppliesDefaultsAndNormalizesDecimalsToStrings()
    {
        var harness = CreateMetricHarness();

        var result = await harness.Runtime.CreateAsync(RuntimeTestData.CreateCommand(
            "metric",
            """
            {
              "name": "指标",
              "amount": { "amount": 12.5, "currency": "CNY" },
              "qty": { "value": 2, "unit": "件" },
              "rate": 0.2500
            }
            """));

        Assert.Equal("draft", result.Data.GetProperty("status").GetString());
        Assert.Equal("12.5", result.Data.GetProperty("amount").GetProperty("amount").GetString());
        Assert.Equal(JsonValueKind.String, result.Data.GetProperty("amount").GetProperty("amount").ValueKind);
        Assert.Equal("2", result.Data.GetProperty("qty").GetProperty("value").GetString());
        Assert.Equal("0.2500", result.Data.GetProperty("rate").GetString());
        Assert.Equal(JsonValueKind.String, result.Data.GetProperty("rate").ValueKind);
    }

    [Fact]
    public async Task CreateAsync_SystemFieldWrite_IsRejectedWithSystemFieldWriteForbidden()
    {
        var harness = RuntimeHarness.CreateSalesDemo();

        var exception = await Assert.ThrowsAsync<BusinessDataException>(() =>
            harness.Runtime.CreateAsync(RuntimeTestData.CreateCommand(
                RuntimeTestData.CustomerEntityCode,
                """{ "customer_code": "C0001", "name": "示例客户", "created_by": "00000000-0000-0000-0000-000000000001" }""")));

        Assert.Equal(BusinessDataErrorCodes.SystemFieldWriteForbidden, exception.Code);
        Assert.Equal(422, exception.HttpStatusCode);
        Assert.Contains(exception.Diagnostics, diagnostic => diagnostic.Code == BusinessDataErrorCodes.SystemFieldWriteForbidden);
        Assert.Empty(harness.Records.All);
    }

    [Fact]
    public async Task CreateAsync_UnknownField_IsRejectedWithUnknownField()
    {
        var harness = RuntimeHarness.CreateSalesDemo();

        var exception = await Assert.ThrowsAsync<BusinessDataException>(() =>
            harness.Runtime.CreateAsync(RuntimeTestData.CreateCommand(
                RuntimeTestData.CustomerEntityCode,
                """{ "customer_code": "C0001", "name": "示例客户", "injected": "x" }""")));

        Assert.Equal(BusinessDataErrorCodes.UnknownField, exception.Code);
        Assert.Equal(422, exception.HttpStatusCode);
        Assert.Contains(exception.Diagnostics, diagnostic => diagnostic.Code == BusinessDataErrorCodes.UnknownField);
        Assert.Empty(harness.Records.All);
    }

    [Fact]
    public async Task CreateAsync_MissingRequiredField_IsRejectedWithFieldRequired()
    {
        var harness = RuntimeHarness.CreateSalesDemo();

        var exception = await Assert.ThrowsAsync<BusinessDataException>(() =>
            harness.Runtime.CreateAsync(RuntimeTestData.CreateCommand(
                RuntimeTestData.CustomerEntityCode,
                """{ "customer_code": "C0001" }""")));

        Assert.Equal(BusinessDataErrorCodes.FieldRequired, exception.Code);
        Assert.Equal(422, exception.HttpStatusCode);
        Assert.Contains(exception.Diagnostics, diagnostic => diagnostic.Path == "data.name");
        Assert.Empty(harness.Records.All);
    }

    [Fact]
    public async Task CreateAsync_ConstraintViolation_IsRejectedWithDiagnostics()
    {
        var harness = RuntimeHarness.CreateSalesDemo();

        var exception = await Assert.ThrowsAsync<BusinessDataException>(() =>
            harness.Runtime.CreateAsync(RuntimeTestData.CreateCommand(
                RuntimeTestData.CustomerEntityCode,
                """{ "customer_code": "", "name": "示例客户" }""")));

        Assert.Equal(BusinessDataErrorCodes.FieldValueOutOfRange, exception.Code);
        Assert.Equal(422, exception.HttpStatusCode);
        Assert.Contains(exception.Diagnostics, diagnostic => diagnostic.Path == "data.customer_code");
    }

    [Fact]
    public async Task CreateAsync_ReferenceToExistingRecord_SucceedsAndNormalizesReferenceId()
    {
        var harness = RuntimeHarness.CreateSalesDemo();
        var customer = await harness.Runtime.CreateAsync(
            RuntimeTestData.CreateCommand(RuntimeTestData.CustomerEntityCode, RuntimeTestData.CustomerJson()));

        var order = await harness.Runtime.CreateAsync(RuntimeTestData.CreateCommand(
            RuntimeTestData.SalesOrderEntityCode,
            RuntimeTestData.SalesOrderJson(customer.Id).Replace(customer.Id.ToString("D"), customer.Id.ToString("D").ToUpperInvariant(), StringComparison.Ordinal)));

        Assert.Equal(customer.Id.ToString("D"), order.Data.GetProperty("customer_id").GetString());
    }

    [Fact]
    public async Task CreateAsync_ReferenceTargetMissing_IsRejectedAndNotPersisted()
    {
        var harness = RuntimeHarness.CreateSalesDemo();

        var exception = await Assert.ThrowsAsync<BusinessDataException>(() =>
            harness.Runtime.CreateAsync(RuntimeTestData.CreateCommand(
                RuntimeTestData.SalesOrderEntityCode,
                RuntimeTestData.SalesOrderJson(Guid.NewGuid()))));

        Assert.Equal(BusinessDataErrorCodes.ReferenceTargetNotFound, exception.Code);
        Assert.Equal(422, exception.HttpStatusCode);
        Assert.Contains(exception.Diagnostics, diagnostic =>
            diagnostic.Code == BusinessDataErrorCodes.ReferenceTargetNotFound && diagnostic.Path == "data.customer_id");
        Assert.Empty(harness.Records.All);
    }

    [Fact]
    public async Task CreateAsync_ReferenceToSoftDeletedRecord_IsRejected()
    {
        var harness = RuntimeHarness.CreateSalesDemo();
        var customerId = Guid.NewGuid();
        harness.Records.Put(RuntimeTestData.Record(
            RuntimeTestData.ApplicationDbId,
            RuntimeTestData.CustomerEntityId,
            customerId,
            RuntimeTestData.CustomerJson(),
            deletedAt: harness.Time.GetUtcNow(),
            deletedBy: RuntimeTestData.PrincipalId));

        var exception = await Assert.ThrowsAsync<BusinessDataException>(() =>
            harness.Runtime.CreateAsync(RuntimeTestData.CreateCommand(
                RuntimeTestData.SalesOrderEntityCode,
                RuntimeTestData.SalesOrderJson(customerId))));

        Assert.Equal(BusinessDataErrorCodes.ReferenceTargetNotFound, exception.Code);
        Assert.Equal(422, exception.HttpStatusCode);
    }

    [Fact]
    public async Task CreateAsync_ReferenceNotUuid_IsRejectedWithReferenceInvalid()
    {
        var harness = RuntimeHarness.CreateSalesDemo();

        var exception = await Assert.ThrowsAsync<BusinessDataException>(() =>
            harness.Runtime.CreateAsync(RuntimeTestData.CreateCommand(
                RuntimeTestData.SalesOrderEntityCode,
                """
                {
                  "order_no": "SO-001",
                  "customer_id": "not-a-uuid",
                  "order_date": "2026-12-27",
                  "business_status": "draft",
                  "total_amount": { "amount": "100.00", "currency": "CNY" }
                }
                """)));

        Assert.Equal(BusinessDataErrorCodes.ReferenceInvalid, exception.Code);
        Assert.Equal(422, exception.HttpStatusCode);
    }

    [Fact]
    public async Task CreateAsync_ReferenceToOtherApplicationRecord_IsRejected()
    {
        var harness = RuntimeHarness.CreateSalesDemo();
        var foreignCustomerId = Guid.NewGuid();
        harness.Records.Put(RuntimeTestData.Record(
            Guid.NewGuid(),
            RuntimeTestData.CustomerEntityId,
            foreignCustomerId,
            RuntimeTestData.CustomerJson()));
        harness.Records.LeakAcrossIdentity = true;

        var exception = await Assert.ThrowsAsync<BusinessDataException>(() =>
            harness.Runtime.CreateAsync(RuntimeTestData.CreateCommand(
                RuntimeTestData.SalesOrderEntityCode,
                RuntimeTestData.SalesOrderJson(foreignCustomerId))));

        Assert.Equal(BusinessDataErrorCodes.ReferenceTargetApplicationMismatch, exception.Code);
        Assert.Equal(422, exception.HttpStatusCode);
    }

    [Fact]
    public async Task CreateAsync_ReferenceToOtherEntityRecord_IsRejected()
    {
        var harness = RuntimeHarness.CreateSalesDemo();
        var productId = Guid.NewGuid();
        harness.Records.Put(RuntimeTestData.Record(
            RuntimeTestData.ApplicationDbId,
            RuntimeTestData.ProductEntityId,
            productId,
            RuntimeTestData.ProductJson()));
        harness.Records.LeakAcrossIdentity = true;

        var exception = await Assert.ThrowsAsync<BusinessDataException>(() =>
            harness.Runtime.CreateAsync(RuntimeTestData.CreateCommand(
                RuntimeTestData.SalesOrderEntityCode,
                RuntimeTestData.SalesOrderJson(productId))));

        Assert.Equal(BusinessDataErrorCodes.ReferenceTargetEntityMismatch, exception.Code);
        Assert.Equal(422, exception.HttpStatusCode);
    }

    [Fact]
    public async Task CreateAsync_UnknownApplication_ThrowsApplicationNotFound()
    {
        var harness = RuntimeHarness.CreateSalesDemo();

        var exception = await Assert.ThrowsAsync<BusinessDataException>(() =>
            harness.Runtime.CreateAsync(RuntimeTestData.CreateCommand(
                RuntimeTestData.CustomerEntityCode,
                RuntimeTestData.CustomerJson(),
                applicationCode: "missing_app")));

        Assert.Equal(BusinessDataErrorCodes.ApplicationNotFound, exception.Code);
        Assert.Equal(404, exception.HttpStatusCode);
    }

    [Fact]
    public async Task CreateAsync_DraftOnlyEntity_HasNoPublishedVersionAndThrowsNotFound()
    {
        var harness = new RuntimeHarness();
        harness.Applications.Add(RuntimeTestData.Application(RuntimeTestData.ApplicationDbId, RuntimeTestData.ApplicationCode));
        harness.Definitions.Add(RuntimeTestData.EntityDefinition(
            RuntimeTestData.ApplicationDbId,
            RuntimeTestData.ApplicationCode,
            RuntimeTestData.CustomerEntityId,
            RuntimeTestData.CustomerEntityCode,
            """[{ "field_id": "name", "type": "string", "required": true }]""",
            status: "draft"));

        var exception = await Assert.ThrowsAsync<BusinessDataException>(() =>
            harness.Runtime.CreateAsync(RuntimeTestData.CreateCommand(
                RuntimeTestData.CustomerEntityCode,
                """{ "name": "x" }""")));

        Assert.Equal(BusinessDataErrorCodes.EntityDefinitionNotFound, exception.Code);
        Assert.Equal(404, exception.HttpStatusCode);
        Assert.Equal(0, harness.Compiler.CompileCount);
        Assert.Empty(harness.Records.All);
    }

    private static RuntimeHarness CreateMetricHarness()
    {
        var harness = new RuntimeHarness();
        harness.Applications.Add(RuntimeTestData.Application(RuntimeTestData.ApplicationDbId, RuntimeTestData.ApplicationCode));
        harness.Definitions.Add(RuntimeTestData.EntityDefinition(
            RuntimeTestData.ApplicationDbId,
            RuntimeTestData.ApplicationCode,
            Guid.Parse("31313131-3131-3131-3131-313131313131"),
            "metric",
            """
            [
              { "field_id": "name", "type": "string", "required": true },
              {
                "field_id": "status",
                "type": "enum",
                "required": false,
                "default": "draft",
                "type_config": { "values": ["draft", "submitted"] }
              },
              {
                "field_id": "amount",
                "type": "money",
                "required": true,
                "type_config": { "currency": "CNY", "precision": 18, "scale": 2, "rounding": "half_up" }
              },
              {
                "field_id": "qty",
                "type": "quantity",
                "required": true,
                "type_config": { "precision": 18, "scale": 4, "unit": "件" }
              },
              {
                "field_id": "rate",
                "type": "decimal",
                "required": true,
                "type_config": { "precision": 18, "scale": 4 }
              }
            ]
            """));
        return harness;
    }
}
