using System.Text.Json;
using LowCodePlatform.BusinessData.Contracts;
using Xunit;

namespace LowCodePlatform.BusinessData.UnitTests.Runtime;

public sealed class BusinessDataRuntimeGetUpdateTests
{
    [Fact]
    public async Task GetAsync_ReturnsStoredRecordWithSystemMetadata()
    {
        var harness = RuntimeHarness.CreateSalesDemo();
        var created = await harness.Runtime.CreateAsync(
            RuntimeTestData.CreateCommand(RuntimeTestData.CustomerEntityCode, RuntimeTestData.CustomerJson()));

        var loaded = await harness.Runtime.GetAsync(RuntimeTestData.GetQuery(RuntimeTestData.CustomerEntityCode, created.Id));

        Assert.Equal(created.Id, loaded.Id);
        Assert.Equal(created.Version, loaded.Version);
        Assert.Equal(RuntimeTestData.CustomerEntityCode, loaded.EntityCode);
        Assert.Equal("C0001", loaded.Data.GetProperty("customer_code").GetString());
        Assert.Equal(created.System, loaded.System);
    }

    [Fact]
    public async Task GetAsync_UnknownRecord_ThrowsRecordNotFound()
    {
        var harness = RuntimeHarness.CreateSalesDemo();

        var exception = await Assert.ThrowsAsync<BusinessDataException>(() =>
            harness.Runtime.GetAsync(RuntimeTestData.GetQuery(RuntimeTestData.CustomerEntityCode, Guid.NewGuid())));

        Assert.Equal(BusinessDataErrorCodes.RecordNotFound, exception.Code);
        Assert.Equal(404, exception.HttpStatusCode);
    }

    [Fact]
    public async Task GetAsync_SoftDeletedRecord_ThrowsRecordNotFound()
    {
        var harness = RuntimeHarness.CreateSalesDemo();
        var recordId = Guid.NewGuid();
        harness.Records.Put(RuntimeTestData.Record(
            RuntimeTestData.ApplicationDbId,
            RuntimeTestData.CustomerEntityId,
            recordId,
            RuntimeTestData.CustomerJson(),
            deletedAt: harness.Time.GetUtcNow(),
            deletedBy: RuntimeTestData.PrincipalId));

        var exception = await Assert.ThrowsAsync<BusinessDataException>(() =>
            harness.Runtime.GetAsync(RuntimeTestData.GetQuery(RuntimeTestData.CustomerEntityCode, recordId)));

        Assert.Equal(BusinessDataErrorCodes.RecordNotFound, exception.Code);
        Assert.Equal(404, exception.HttpStatusCode);
    }

    [Fact]
    public async Task GetAsync_RecordBelongingToAnotherEntity_ThrowsRecordNotFound()
    {
        var harness = RuntimeHarness.CreateSalesDemo();
        var customerId = Guid.NewGuid();
        harness.Records.Put(RuntimeTestData.Record(
            RuntimeTestData.ApplicationDbId,
            RuntimeTestData.CustomerEntityId,
            customerId,
            RuntimeTestData.CustomerJson()));
        harness.Records.LeakAcrossIdentity = true;

        var exception = await Assert.ThrowsAsync<BusinessDataException>(() =>
            harness.Runtime.GetAsync(RuntimeTestData.GetQuery(RuntimeTestData.ProductEntityCode, customerId)));

        Assert.Equal(BusinessDataErrorCodes.RecordNotFound, exception.Code);
        Assert.Equal(404, exception.HttpStatusCode);
    }

    [Fact]
    public async Task GetAsync_UnknownApplication_ThrowsApplicationNotFound()
    {
        var harness = RuntimeHarness.CreateSalesDemo();

        var exception = await Assert.ThrowsAsync<BusinessDataException>(() =>
            harness.Runtime.GetAsync(RuntimeTestData.GetQuery(
                RuntimeTestData.CustomerEntityCode,
                Guid.NewGuid(),
                applicationCode: "missing_app")));

        Assert.Equal(BusinessDataErrorCodes.ApplicationNotFound, exception.Code);
        Assert.Equal(404, exception.HttpStatusCode);
    }

    [Fact]
    public async Task GetAsync_MissingProvisionedMapping_ThrowsStorageMappingNotFoundWithoutWriting()
    {
        var harness = RuntimeHarness.CreateSalesDemo();
        var recordId = Guid.NewGuid();
        harness.Records.Put(RuntimeTestData.Record(
            RuntimeTestData.ApplicationDbId,
            RuntimeTestData.CustomerEntityId,
            recordId,
            RuntimeTestData.CustomerJson()));
        var compileCount = harness.Compiler.CompileCount;
        var saveCount = harness.StorageMappings.SaveCallCount;

        var exception = await Assert.ThrowsAsync<BusinessDataException>(() =>
            harness.Runtime.GetAsync(RuntimeTestData.GetQuery(RuntimeTestData.CustomerEntityCode, recordId)));

        Assert.Equal(BusinessDataErrorCodes.StorageMappingNotFound, exception.Code);
        Assert.Equal(404, exception.HttpStatusCode);
        Assert.Equal(compileCount, harness.Compiler.CompileCount);
        Assert.Equal(saveCount, harness.StorageMappings.SaveCallCount);
        Assert.Empty(harness.StorageMappings.All);
    }

    [Fact]
    public async Task GetAsync_RecordBoundToUnpublishedDefinitionVersion_ThrowsExplicitError()
    {
        var harness = RuntimeHarness.CreateSalesDemo();
        var recordId = Guid.NewGuid();
        harness.Records.Put(RuntimeTestData.Record(
            RuntimeTestData.ApplicationDbId,
            RuntimeTestData.CustomerEntityId,
            recordId,
            RuntimeTestData.CustomerJson(),
            definitionVersion: 2));

        var exception = await Assert.ThrowsAsync<BusinessDataException>(() =>
            harness.Runtime.GetAsync(RuntimeTestData.GetQuery(RuntimeTestData.CustomerEntityCode, recordId)));

        Assert.Equal(BusinessDataErrorCodes.EntityDefinitionNotFound, exception.Code);
        Assert.Equal(404, exception.HttpStatusCode);
        Assert.Equal(0, harness.Compiler.CompileCount);
    }

    [Fact]
    public async Task GetAsync_RecordBoundVersionMappingMismatch_ThrowsStorageMappingVersionMismatch()
    {
        var harness = RuntimeHarness.CreateSalesDemo();
        var created = await harness.Runtime.CreateAsync(
            RuntimeTestData.CreateCommand(RuntimeTestData.CustomerEntityCode, RuntimeTestData.CustomerJson()));
        var stored = Assert.Single(harness.Records.All, record => record.Id == created.Id);
        harness.Records.Put(stored with { MappingVersion = 7 });

        var exception = await Assert.ThrowsAsync<BusinessDataException>(() =>
            harness.Runtime.GetAsync(RuntimeTestData.GetQuery(RuntimeTestData.CustomerEntityCode, created.Id)));

        Assert.Equal(BusinessDataErrorCodes.StorageMappingVersionMismatch, exception.Code);
        Assert.Equal(422, exception.HttpStatusCode);
    }

    [Fact]
    public async Task UpdateAsync_MergesMissingNullAndValue_AndIncrementsVersion()
    {
        var harness = RuntimeHarness.CreateSalesDemo();
        var created = await harness.Runtime.CreateAsync(RuntimeTestData.CreateCommand(
            RuntimeTestData.CustomerEntityCode,
            """{ "customer_code": "C0001", "name": "原名称", "contact_phone": "13800000000", "address": "地址A" }"""));
        var createdAt = created.System.CreatedAt;
        harness.Time.Advance(TimeSpan.FromMinutes(5));
        var modifiedAt = harness.Time.GetUtcNow();
        var newPrincipal = Guid.Parse("cdcdcdcd-0000-0000-0000-000000000001");

        var updated = await harness.Runtime.UpdateAsync(RuntimeTestData.UpdateCommand(
            RuntimeTestData.CustomerEntityCode,
            created.Id,
            expectedVersion: 1,
            """{ "name": "新名称", "contact_phone": null }""",
            context: RuntimeTestData.Context(principalId: newPrincipal)));

        Assert.Equal(2, updated.Version);
        Assert.Equal("C0001", updated.Data.GetProperty("customer_code").GetString());
        Assert.Equal("新名称", updated.Data.GetProperty("name").GetString());
        Assert.Equal(JsonValueKind.Null, updated.Data.GetProperty("contact_phone").ValueKind);
        Assert.Equal("地址A", updated.Data.GetProperty("address").GetString());
        Assert.Equal(newPrincipal, updated.System.ModifiedBy);
        Assert.Equal(modifiedAt, updated.System.ModifiedAt);
        Assert.Equal(created.System.CreatedBy, updated.System.CreatedBy);
        Assert.Equal(createdAt, updated.System.CreatedAt);
        Assert.Equal(created.System.OwnerUserId, updated.System.OwnerUserId);
        Assert.Equal(created.System.OwnerDepartmentId, updated.System.OwnerDepartmentId);

        var stored = Assert.Single(harness.Records.All);
        Assert.Equal(2, stored.Version);
        Assert.Equal(newPrincipal, stored.ModifiedBy);
        Assert.Equal(modifiedAt, stored.ModifiedAt);
    }

    [Fact]
    public async Task UpdateAsync_ValueReplacement_ReplacesExistingField()
    {
        var harness = RuntimeHarness.CreateSalesDemo();
        var created = await harness.Runtime.CreateAsync(RuntimeTestData.CreateCommand(
            RuntimeTestData.CustomerEntityCode,
            RuntimeTestData.CustomerJson(name: "原名称")));

        var updated = await harness.Runtime.UpdateAsync(RuntimeTestData.UpdateCommand(
            RuntimeTestData.CustomerEntityCode,
            created.Id,
            1,
            """{ "name": "新名称" }"""));

        Assert.Equal("新名称", updated.Data.GetProperty("name").GetString());
        Assert.Equal("C0001", updated.Data.GetProperty("customer_code").GetString());
    }

    [Fact]
    public async Task UpdateAsync_VersionMismatch_Throws409RecordVersionConflict()
    {
        var harness = RuntimeHarness.CreateSalesDemo();
        var created = await harness.Runtime.CreateAsync(RuntimeTestData.CreateCommand(
            RuntimeTestData.CustomerEntityCode,
            RuntimeTestData.CustomerJson()));

        var exception = await Assert.ThrowsAsync<BusinessDataException>(() =>
            harness.Runtime.UpdateAsync(RuntimeTestData.UpdateCommand(
                RuntimeTestData.CustomerEntityCode,
                created.Id,
                expectedVersion: 2,
                """{ "name": "新名称" }""")));

        Assert.Equal(BusinessDataErrorCodes.RecordVersionConflict, exception.Code);
        Assert.Equal(409, exception.HttpStatusCode);
        Assert.Equal(1, Assert.Single(harness.Records.All).Version);
    }

    [Fact]
    public async Task UpdateAsync_UnknownRecord_Throws404RecordNotFound()
    {
        var harness = RuntimeHarness.CreateSalesDemo();

        var exception = await Assert.ThrowsAsync<BusinessDataException>(() =>
            harness.Runtime.UpdateAsync(RuntimeTestData.UpdateCommand(
                RuntimeTestData.CustomerEntityCode,
                Guid.NewGuid(),
                expectedVersion: 1,
                """{ "name": "新名称" }""")));

        Assert.Equal(BusinessDataErrorCodes.RecordNotFound, exception.Code);
        Assert.Equal(404, exception.HttpStatusCode);
    }

    [Fact]
    public async Task UpdateAsync_ConcurrentVersionChangeBeforeWrite_Throws409RecordVersionConflict()
    {
        var harness = RuntimeHarness.CreateSalesDemo();
        var created = await harness.Runtime.CreateAsync(RuntimeTestData.CreateCommand(
            RuntimeTestData.CustomerEntityCode,
            RuntimeTestData.CustomerJson()));
        var stored = Assert.Single(harness.Records.All);
        harness.Records.BeforeUpdate = () => harness.Records.Put(stored with { Version = 2 });

        var exception = await Assert.ThrowsAsync<BusinessDataException>(() =>
            harness.Runtime.UpdateAsync(RuntimeTestData.UpdateCommand(
                RuntimeTestData.CustomerEntityCode,
                created.Id,
                expectedVersion: 1,
                """{ "name": "新名称" }""")));

        Assert.Equal(BusinessDataErrorCodes.RecordVersionConflict, exception.Code);
        Assert.Equal(409, exception.HttpStatusCode);
    }

    [Fact]
    public async Task UpdateAsync_RecordDeletedBeforeWrite_Throws404RecordNotFound()
    {
        var harness = RuntimeHarness.CreateSalesDemo();
        var created = await harness.Runtime.CreateAsync(RuntimeTestData.CreateCommand(
            RuntimeTestData.CustomerEntityCode,
            RuntimeTestData.CustomerJson()));
        var stored = Assert.Single(harness.Records.All);
        harness.Records.BeforeUpdate = () => harness.Records.Put(stored with
        {
            Version = 2,
            DeletedAt = harness.Time.GetUtcNow(),
            DeletedBy = RuntimeTestData.PrincipalId
        });

        var exception = await Assert.ThrowsAsync<BusinessDataException>(() =>
            harness.Runtime.UpdateAsync(RuntimeTestData.UpdateCommand(
                RuntimeTestData.CustomerEntityCode,
                created.Id,
                expectedVersion: 1,
                """{ "name": "新名称" }""")));

        Assert.Equal(BusinessDataErrorCodes.RecordNotFound, exception.Code);
        Assert.Equal(404, exception.HttpStatusCode);
    }

    [Fact]
    public async Task UpdateAsync_ReadonlyFieldChange_ThrowsFieldReadOnly()
    {
        var harness = RuntimeHarness.CreateSalesDemo();
        var customer = await harness.Runtime.CreateAsync(
            RuntimeTestData.CreateCommand(RuntimeTestData.CustomerEntityCode, RuntimeTestData.CustomerJson()));
        var order = await harness.Runtime.CreateAsync(RuntimeTestData.CreateCommand(
            RuntimeTestData.SalesOrderEntityCode,
            RuntimeTestData.SalesOrderJson(customer.Id)));

        var exception = await Assert.ThrowsAsync<BusinessDataException>(() =>
            harness.Runtime.UpdateAsync(RuntimeTestData.UpdateCommand(
                RuntimeTestData.SalesOrderEntityCode,
                order.Id,
                expectedVersion: 1,
                """{ "total_amount": { "amount": "200.00", "currency": "CNY" } }""")));

        Assert.Equal(BusinessDataErrorCodes.FieldReadOnly, exception.Code);
        Assert.Equal(422, exception.HttpStatusCode);
        Assert.Equal(1, Assert.Single(harness.Records.All, record => record.Id == order.Id).Version);
    }

    [Fact]
    public async Task UpdateAsync_SystemFieldWrite_ThrowsSystemFieldWriteForbidden()
    {
        var harness = RuntimeHarness.CreateSalesDemo();
        var created = await harness.Runtime.CreateAsync(RuntimeTestData.CreateCommand(
            RuntimeTestData.CustomerEntityCode,
            RuntimeTestData.CustomerJson()));

        var exception = await Assert.ThrowsAsync<BusinessDataException>(() =>
            harness.Runtime.UpdateAsync(RuntimeTestData.UpdateCommand(
                RuntimeTestData.CustomerEntityCode,
                created.Id,
                1,
                """{ "modified_by": "00000000-0000-0000-0000-000000000001" }""")));

        Assert.Equal(BusinessDataErrorCodes.SystemFieldWriteForbidden, exception.Code);
        Assert.Equal(422, exception.HttpStatusCode);
    }

    [Fact]
    public async Task UpdateAsync_NullOnRequiredField_ThrowsFieldNullNotAllowed()
    {
        var harness = RuntimeHarness.CreateSalesDemo();
        var created = await harness.Runtime.CreateAsync(RuntimeTestData.CreateCommand(
            RuntimeTestData.CustomerEntityCode,
            RuntimeTestData.CustomerJson()));

        var exception = await Assert.ThrowsAsync<BusinessDataException>(() =>
            harness.Runtime.UpdateAsync(RuntimeTestData.UpdateCommand(
                RuntimeTestData.CustomerEntityCode,
                created.Id,
                1,
                """{ "name": null }""")));

        Assert.Equal(BusinessDataErrorCodes.FieldNullNotAllowed, exception.Code);
        Assert.Equal(422, exception.HttpStatusCode);
    }

    [Fact]
    public async Task UpdateAsync_ChangedReferenceTargetMissing_IsRejected()
    {
        var harness = RuntimeHarness.CreateSalesDemo();
        var customer = await harness.Runtime.CreateAsync(
            RuntimeTestData.CreateCommand(RuntimeTestData.CustomerEntityCode, RuntimeTestData.CustomerJson()));
        var order = await harness.Runtime.CreateAsync(RuntimeTestData.CreateCommand(
            RuntimeTestData.SalesOrderEntityCode,
            RuntimeTestData.SalesOrderJson(customer.Id)));

        var exception = await Assert.ThrowsAsync<BusinessDataException>(() =>
            harness.Runtime.UpdateAsync(RuntimeTestData.UpdateCommand(
                RuntimeTestData.SalesOrderEntityCode,
                order.Id,
                expectedVersion: 1,
                $$"""{ "customer_id": "{{Guid.NewGuid():D}}" }""")));

        Assert.Equal(BusinessDataErrorCodes.ReferenceTargetNotFound, exception.Code);
        Assert.Equal(422, exception.HttpStatusCode);
        var stored = Assert.Single(harness.Records.All, record => record.Id == order.Id);
        Assert.Equal(1, stored.Version);
        Assert.Equal(customer.Id.ToString("D"), stored.Data.GetProperty("customer_id").GetString());
    }

    [Fact]
    public async Task UpdateAsync_ChangedReference_SucceedsAndNormalizesReferenceId()
    {
        var harness = RuntimeHarness.CreateSalesDemo();
        var firstCustomer = await harness.Runtime.CreateAsync(
            RuntimeTestData.CreateCommand(RuntimeTestData.CustomerEntityCode, RuntimeTestData.CustomerJson(code: "C0001")));
        var secondCustomer = await harness.Runtime.CreateAsync(
            RuntimeTestData.CreateCommand(RuntimeTestData.CustomerEntityCode, RuntimeTestData.CustomerJson(code: "C0002")));
        var order = await harness.Runtime.CreateAsync(RuntimeTestData.CreateCommand(
            RuntimeTestData.SalesOrderEntityCode,
            RuntimeTestData.SalesOrderJson(firstCustomer.Id)));

        var updated = await harness.Runtime.UpdateAsync(RuntimeTestData.UpdateCommand(
            RuntimeTestData.SalesOrderEntityCode,
            order.Id,
            1,
            $$"""{ "customer_id": "{{secondCustomer.Id.ToString("D").ToUpperInvariant()}}" }"""));

        Assert.Equal(2, updated.Version);
        Assert.Equal(secondCustomer.Id.ToString("D"), updated.Data.GetProperty("customer_id").GetString());
    }

    [Fact]
    public async Task UpdateAsync_UnchangedReference_IsNotRevalidated()
    {
        var harness = RuntimeHarness.CreateSalesDemo();
        var customer = await harness.Runtime.CreateAsync(
            RuntimeTestData.CreateCommand(RuntimeTestData.CustomerEntityCode, RuntimeTestData.CustomerJson()));
        var order = await harness.Runtime.CreateAsync(RuntimeTestData.CreateCommand(
            RuntimeTestData.SalesOrderEntityCode,
            RuntimeTestData.SalesOrderJson(customer.Id)));

        // Simulate a previously referenced target that is no longer active; a patch that does not
        // touch customer_id must not re-validate the existing reference.
        var storedCustomer = Assert.Single(harness.Records.All, record => record.Id == customer.Id);
        harness.Records.Put(storedCustomer with
        {
            Version = 2,
            DeletedAt = harness.Time.GetUtcNow(),
            DeletedBy = RuntimeTestData.PrincipalId
        });

        var updated = await harness.Runtime.UpdateAsync(RuntimeTestData.UpdateCommand(
            RuntimeTestData.SalesOrderEntityCode,
            order.Id,
            1,
            """{ "business_status": "submitted" }"""));

        Assert.Equal(2, updated.Version);
        Assert.Equal("submitted", updated.Data.GetProperty("business_status").GetString());
        Assert.Equal(customer.Id.ToString("D"), updated.Data.GetProperty("customer_id").GetString());
    }
}
