using LowCodePlatform.BusinessData.Contracts;
using LowCodePlatform.BusinessData.IntegrationTests.Support;
using Xunit;

namespace LowCodePlatform.BusinessData.IntegrationTests.Repositories;

public sealed class StorageIndexRepositoryTests : IAsyncLifetime
{
    private readonly BusinessDataTestDatabase _database = new();
    private Guid _applicationId;
    private Guid _entityId;
    private Guid _mappingId;

    public async Task InitializeAsync()
    {
        await _database.InitializeAsync(GetType());
        _applicationId = await _database.CreateApplicationAsync();
        _entityId = await _database.CreateDefinitionAsync(_applicationId);
        var mapping = BusinessDataTestFactory.CreateMapping(_applicationId, _entityId);
        await _database.StorageMappings.SaveAsync(mapping, BusinessDataTestFactory.OperatorId);
        _mappingId = mapping.MappingId;
    }

    public Task DisposeAsync() => _database.DisposeAsync();

    [PostgresFact]
    public async Task UpsertPlanAndUpdateStatus_RoundTripsIndexLifecycle()
    {
        var repository = _database.Indexes;
        var plan = new StorageIndexRecord(
            Id: Guid.Empty,
            ApplicationId: _applicationId,
            EntityId: _entityId,
            MappingId: _mappingId,
            IndexKey: "ix_sales_order_order_no",
            IndexName: "ix_br_sales_order_order_no",
            FieldIds: ["order_no"],
            IndexType: "btree",
            IsUnique: true,
            Status: StorageIndexStatus.Pending,
            DiagnosticCode: null,
            DiagnosticMessage: null,
            CreatedAt: BusinessDataTestFactory.BaseTime,
            AppliedAt: null);

        var inserted = await repository.UpsertPlanAsync(plan);
        Assert.NotEqual(Guid.Empty, inserted.Id);
        Assert.Equal("ix_sales_order_order_no", inserted.IndexKey);
        Assert.Equal(["order_no"], inserted.FieldIds.ToArray());
        Assert.True(inserted.IsUnique);
        Assert.Equal(StorageIndexStatus.Pending, inserted.Status);
        Assert.Equal(BusinessDataTestFactory.BaseTime, inserted.CreatedAt);
        Assert.Null(inserted.AppliedAt);

        var appliedAt = BusinessDataTestFactory.BaseTime.AddMinutes(3);
        var upserted = await repository.UpsertPlanAsync(plan with
        {
            Id = Guid.NewGuid(),
            Status = StorageIndexStatus.Active,
            AppliedAt = appliedAt
        });
        Assert.Equal(inserted.Id, upserted.Id);
        Assert.Equal(StorageIndexStatus.Active, upserted.Status);
        Assert.Equal(appliedAt, upserted.AppliedAt);
        Assert.Equal(1, await _database.CountRowsAsync("storage_index"));

        await repository.UpdateStatusAsync(
            inserted.Id,
            StorageIndexStatus.Failed,
            BusinessDataErrorCodes.IndexCreationFailed,
            "duplicate values detected",
            appliedAt: null);

        var listed = await repository.ListByEntityAsync(_applicationId, _entityId);
        var record = Assert.Single(listed);
        Assert.Equal(StorageIndexStatus.Failed, record.Status);
        Assert.Equal(BusinessDataErrorCodes.IndexCreationFailed, record.DiagnosticCode);
        Assert.Equal("duplicate values detected", record.DiagnosticMessage);
        Assert.Null(record.AppliedAt);
    }

    [PostgresFact]
    public async Task UpsertPlan_DuplicateIndexNameAcrossEntities_Returns409Conflict()
    {
        var repository = _database.Indexes;
        var otherEntityId = await _database.CreateDefinitionAsync(_applicationId, "entity", "sales_order_item");
        var otherMapping = BusinessDataTestFactory.CreateMapping(_applicationId, otherEntityId, "sales_order_item");
        await _database.StorageMappings.SaveAsync(otherMapping, BusinessDataTestFactory.OperatorId);

        await repository.UpsertPlanAsync(new StorageIndexRecord(
            Guid.Empty, _applicationId, _entityId, _mappingId,
            "ix_sales_order_order_no", "ix_br_shared_name", ["order_no"], "btree", true,
            StorageIndexStatus.Pending, null, null, BusinessDataTestFactory.BaseTime, null));

        var exception = await Assert.ThrowsAsync<BusinessDataException>(() => repository.UpsertPlanAsync(new StorageIndexRecord(
            Guid.Empty, _applicationId, otherEntityId, otherMapping.MappingId,
            "ix_sales_order_item_order_no", "ix_br_shared_name", ["order_no"], "btree", false,
            StorageIndexStatus.Pending, null, null, BusinessDataTestFactory.BaseTime, null)));

        Assert.Equal(409, exception.HttpStatusCode);
        Assert.Equal(BusinessDataErrorCodes.IndexCreationFailed, exception.Code);
    }

    [PostgresFact]
    public async Task UpdateStatus_MissingIndex_ReturnsNotFound()
    {
        var exception = await Assert.ThrowsAsync<BusinessDataException>(
            () => _database.Indexes.UpdateStatusAsync(Guid.NewGuid(), StorageIndexStatus.Failed, null, null, null));

        Assert.Equal(404, exception.HttpStatusCode);
        Assert.Equal(BusinessDataErrorCodes.StorageOperationFailed, exception.Code);
    }
}
