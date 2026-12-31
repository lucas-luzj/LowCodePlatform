using LowCodePlatform.BusinessData.Contracts;
using LowCodePlatform.BusinessData.IntegrationTests.Support;
using Xunit;

namespace LowCodePlatform.BusinessData.IntegrationTests.Repositories;

public sealed class BusinessRecordRepositoryTests : IAsyncLifetime
{
    private readonly BusinessDataTestDatabase _database = new();
    private Guid _applicationId;
    private Guid _entityId;
    private Guid _customerEntityId;

    public async Task InitializeAsync()
    {
        await _database.InitializeAsync(GetType());
        _applicationId = await _database.CreateApplicationAsync();
        _entityId = await _database.CreateDefinitionAsync(_applicationId, "entity", "sales_order");
        _customerEntityId = await _database.CreateDefinitionAsync(_applicationId, "entity", "customer");
    }

    public Task DisposeAsync() => _database.DisposeAsync();

    [PostgresFact]
    public async Task InsertAndGet_RoundTripsSystemColumnsAndChineseJsonb()
    {
        var repository = _database.Records;
        var departmentId = Guid.NewGuid();
        var record = BusinessDataTestFactory.CreateRecord(
            _applicationId,
            _entityId,
            """{ "order_no": "SO-0001", "customer_name": "中文客户", "amount": "1250.50" }""",
            ownerUserId: BusinessDataTestFactory.OperatorId,
            ownerDepartmentId: departmentId);

        await _database.Transactions.ExecuteAsync(async (transaction, cancellationToken) =>
        {
            await repository.InsertAsync(record, transaction, cancellationToken);
            return true;
        });

        var loaded = await repository.GetAsync(new RecordIdentity(_applicationId, _entityId, record.Id));
        Assert.NotNull(loaded);
        Assert.Equal(record.Id, loaded!.Id);
        Assert.Equal(_applicationId, loaded.ApplicationId);
        Assert.Equal(_entityId, loaded.EntityId);
        Assert.Equal(1, loaded.DefinitionVersion);
        Assert.Equal(1, loaded.MappingVersion);
        Assert.Equal(departmentId, loaded.OwnerDepartmentId);
        Assert.Equal(BusinessDataTestFactory.OperatorId, loaded.OwnerUserId);
        Assert.Equal(BusinessDataTestFactory.OperatorId, loaded.CreatedBy);
        Assert.Equal(BusinessDataTestFactory.BaseTime, loaded.CreatedAt);
        Assert.Equal(1, loaded.Version);
        Assert.Equal("SO-0001", loaded.Data.GetProperty("order_no").GetString());
        Assert.Equal("中文客户", loaded.Data.GetProperty("customer_name").GetString());
        Assert.Equal("1250.50", loaded.Data.GetProperty("amount").GetString());
        Assert.Null(loaded.DeletedAt);
    }

    [PostgresFact]
    public async Task Get_UsesFullCompositeIdentity_CrossApplicationAndEntityAreIsolated()
    {
        var repository = _database.Records;
        var record = BusinessDataTestFactory.CreateRecord(_applicationId, _entityId, """{ "order_no": "SO-0002" }""");
        await _database.Transactions.ExecuteAsync(async (transaction, cancellationToken) =>
        {
            await repository.InsertAsync(record, transaction, cancellationToken);
            return true;
        });

        Assert.Null(await repository.GetAsync(new RecordIdentity(Guid.NewGuid(), _entityId, record.Id)));
        Assert.Null(await repository.GetAsync(new RecordIdentity(_applicationId, _customerEntityId, record.Id)));
        Assert.NotNull(await repository.GetAsync(new RecordIdentity(_applicationId, _entityId, record.Id)));
    }

    [PostgresFact]
    public async Task Update_UsesOptimisticLockAndIncrementsVersion()
    {
        var repository = _database.Records;
        var record = BusinessDataTestFactory.CreateRecord(_applicationId, _entityId, """{ "order_no": "SO-0003" }""");
        await _database.Transactions.ExecuteAsync(async (transaction, cancellationToken) =>
        {
            await repository.InsertAsync(record, transaction, cancellationToken);
            return true;
        });

        var modifiedAt = BusinessDataTestFactory.BaseTime.AddMinutes(5);
        var updated = BusinessDataTestFactory.CreateRecord(
            _applicationId,
            _entityId,
            """{ "order_no": "SO-0003", "note": "已更新" }""",
            recordId: record.Id);
        updated = updated with { ModifiedAt = modifiedAt, ModifiedBy = Guid.Parse("bbbbbbbb-1111-1111-1111-111111111111") };

        var firstUpdate = await _database.Transactions.ExecuteAsync(
            (transaction, cancellationToken) => repository.UpdateAsync(updated, expectedVersion: 1, transaction, cancellationToken));
        Assert.True(firstUpdate);

        var afterUpdate = await repository.GetAsync(new RecordIdentity(_applicationId, _entityId, record.Id));
        Assert.NotNull(afterUpdate);
        Assert.Equal(2, afterUpdate!.Version);
        Assert.Equal("已更新", afterUpdate.Data.GetProperty("note").GetString());
        Assert.Equal(modifiedAt, afterUpdate.ModifiedAt);
        Assert.Equal(Guid.Parse("bbbbbbbb-1111-1111-1111-111111111111"), afterUpdate.ModifiedBy);

        var staleUpdate = await _database.Transactions.ExecuteAsync(
            (transaction, cancellationToken) => repository.UpdateAsync(updated, expectedVersion: 1, transaction, cancellationToken));
        Assert.False(staleUpdate);
        var afterStale = await repository.GetAsync(new RecordIdentity(_applicationId, _entityId, record.Id));
        Assert.Equal(2, afterStale!.Version);
    }

    [PostgresFact]
    public async Task SoftDelete_HidesRecordByDefaultAndRespectsExpectedVersion()
    {
        var repository = _database.Records;
        var record = BusinessDataTestFactory.CreateRecord(_applicationId, _entityId, """{ "order_no": "SO-0004" }""");
        await _database.Transactions.ExecuteAsync(async (transaction, cancellationToken) =>
        {
            await repository.InsertAsync(record, transaction, cancellationToken);
            return true;
        });

        var identity = new RecordIdentity(_applicationId, _entityId, record.Id);
        var deletedAt = BusinessDataTestFactory.BaseTime.AddHours(1);
        var deletedBy = Guid.NewGuid();

        var wrongVersion = await _database.Transactions.ExecuteAsync(
            (transaction, cancellationToken) => repository.SoftDeleteAsync(identity, 99, deletedBy, deletedAt, transaction, cancellationToken));
        Assert.False(wrongVersion);

        var deleted = await _database.Transactions.ExecuteAsync(
            (transaction, cancellationToken) => repository.SoftDeleteAsync(identity, 1, deletedBy, deletedAt, transaction, cancellationToken));
        Assert.True(deleted);

        Assert.Null(await repository.GetAsync(identity));
        var included = await repository.GetAsync(identity, includeDeleted: true);
        Assert.NotNull(included);
        Assert.Equal(deletedAt, included!.DeletedAt);
        Assert.Equal(deletedBy, included.DeletedBy);
        Assert.Equal(deletedAt, included.ModifiedAt);
        Assert.Equal(deletedBy, included.ModifiedBy);
        Assert.Equal(2, included.Version);

        var updateDeleted = await _database.Transactions.ExecuteAsync((transaction, cancellationToken) =>
            repository.UpdateAsync(record with { Version = 2 }, expectedVersion: 2, transaction, cancellationToken));
        Assert.False(updateDeleted);

        var secondDelete = await _database.Transactions.ExecuteAsync(
            (transaction, cancellationToken) => repository.SoftDeleteAsync(identity, 2, deletedBy, deletedAt, transaction, cancellationToken));
        Assert.False(secondDelete);
    }

    [PostgresFact]
    public async Task Insert_DuplicatePrimaryKey_ThrowsRecordUniqueConstraintViolation()
    {
        var repository = _database.Records;
        var record = BusinessDataTestFactory.CreateRecord(_applicationId, _entityId, """{ "order_no": "SO-0005" }""");
        await _database.Transactions.ExecuteAsync(async (transaction, cancellationToken) =>
        {
            await repository.InsertAsync(record, transaction, cancellationToken);
            return true;
        });

        var exception = await Assert.ThrowsAsync<BusinessDataException>(() => _database.Transactions.ExecuteAsync(async (transaction, cancellationToken) =>
        {
            await repository.InsertAsync(record with { }, transaction, cancellationToken);
            return true;
        }));

        Assert.Equal(409, exception.HttpStatusCode);
        Assert.Equal(BusinessDataErrorCodes.RecordUniqueConstraintViolation, exception.Code);
    }

    [PostgresFact]
    public async Task UniqueExpressionIndex_RejectsActiveDuplicates_ButAllowsRebuildAfterSoftDelete()
    {
        await _database.ExecuteSqlAsync(
            $"""
             CREATE UNIQUE INDEX uq_test_record_order_no
             ON business.business_record ((data ->> 'order_no'))
             WHERE application_id = '{_applicationId}' AND entity_id = '{_entityId}' AND deleted_at IS NULL
             """);

        var repository = _database.Records;
        var first = BusinessDataTestFactory.CreateRecord(_applicationId, _entityId, """{ "order_no": "DUP-1" }""");
        var second = BusinessDataTestFactory.CreateRecord(_applicationId, _entityId, """{ "order_no": "DUP-1" }""");
        await _database.Transactions.ExecuteAsync(async (transaction, cancellationToken) =>
        {
            await repository.InsertAsync(first, transaction, cancellationToken);
            return true;
        });

        var conflict = await Assert.ThrowsAsync<BusinessDataException>(() => _database.Transactions.ExecuteAsync(async (transaction, cancellationToken) =>
        {
            await repository.InsertAsync(second, transaction, cancellationToken);
            return true;
        }));
        Assert.Equal(BusinessDataErrorCodes.RecordUniqueConstraintViolation, conflict.Code);

        await _database.Transactions.ExecuteAsync((transaction, cancellationToken) =>
            repository.SoftDeleteAsync(
                new RecordIdentity(_applicationId, _entityId, first.Id),
                1,
                BusinessDataTestFactory.OperatorId,
                BusinessDataTestFactory.BaseTime.AddMinutes(1),
                transaction,
                cancellationToken));

        var rebuilt = await _database.Transactions.ExecuteAsync(async (transaction, cancellationToken) =>
        {
            await repository.InsertAsync(second, transaction, cancellationToken);
            return true;
        });
        Assert.True(rebuilt);
    }

    [PostgresFact]
    public async Task ReferenceQueries_CountAndListOnlyActiveRecords()
    {
        var repository = _database.Records;
        var targetRecordId = Guid.NewGuid();
        var orderEntityId = await _database.CreateDefinitionAsync(_applicationId, "entity", "sales_order_item");

        var activeOne = BusinessDataTestFactory.CreateRecord(
            _applicationId,
            orderEntityId,
            $$"""{ "customer_id": "{{targetRecordId:D}}" }""",
            createdAt: BusinessDataTestFactory.BaseTime);
        var activeTwo = BusinessDataTestFactory.CreateRecord(
            _applicationId,
            orderEntityId,
            $$"""{ "customer_id": "{{targetRecordId:D}}" }""",
            createdAt: BusinessDataTestFactory.BaseTime.AddSeconds(1));
        var deleted = BusinessDataTestFactory.CreateRecord(
            _applicationId,
            orderEntityId,
            $$"""{ "customer_id": "{{targetRecordId:D}}" }""",
            createdAt: BusinessDataTestFactory.BaseTime.AddSeconds(2));
        var otherReference = BusinessDataTestFactory.CreateRecord(
            _applicationId,
            orderEntityId,
            $$"""{ "product_id": "{{targetRecordId:D}}" }""",
            createdAt: BusinessDataTestFactory.BaseTime.AddSeconds(3));

        await _database.Transactions.ExecuteAsync(async (transaction, cancellationToken) =>
        {
            await repository.InsertAsync(activeOne, transaction, cancellationToken);
            await repository.InsertAsync(activeTwo, transaction, cancellationToken);
            await repository.InsertAsync(deleted, transaction, cancellationToken);
            await repository.InsertAsync(otherReference, transaction, cancellationToken);
            return true;
        });
        await _database.Transactions.ExecuteAsync((transaction, cancellationToken) =>
            repository.SoftDeleteAsync(
                new RecordIdentity(_applicationId, orderEntityId, deleted.Id),
                1,
                BusinessDataTestFactory.OperatorId,
                BusinessDataTestFactory.BaseTime.AddMinutes(1),
                transaction,
                cancellationToken));

        var count = await repository.CountActiveReferencesAsync(_applicationId, orderEntityId, "customer_id", targetRecordId);
        Assert.Equal(2, count);

        var list = await repository.ListActiveByReferenceAsync(_applicationId, orderEntityId, "customer_id", targetRecordId);
        Assert.Equal([activeOne.Id, activeTwo.Id], list.Select(item => item.Id).ToArray());

        Assert.Equal(1, await repository.CountActiveReferencesAsync(_applicationId, orderEntityId, "product_id", targetRecordId));
        Assert.Equal(0, await repository.CountActiveReferencesAsync(_applicationId, _entityId, "customer_id", targetRecordId));
    }

    [PostgresTheory]
    [InlineData("customer_id; DROP TABLE business.business_record")]
    [InlineData("data->>'customer_id'")]
    [InlineData("Customer_Id")]
    [InlineData("1abc")]
    [InlineData("")]
    public async Task ReferenceQueries_RejectInvalidFieldIdWithoutTouchingDatabase(string fieldId)
    {
        var repository = _database.Records;

        var countException = await Assert.ThrowsAsync<BusinessDataException>(
            () => repository.CountActiveReferencesAsync(_applicationId, _entityId, fieldId, Guid.NewGuid()));
        Assert.Equal(BusinessDataErrorCodes.ReferenceInvalid, countException.Code);
        Assert.Equal(400, countException.HttpStatusCode);

        var listException = await Assert.ThrowsAsync<BusinessDataException>(
            () => repository.ListActiveByReferenceAsync(_applicationId, _entityId, fieldId, Guid.NewGuid()));
        Assert.Equal(BusinessDataErrorCodes.ReferenceInvalid, listException.Code);
    }
}
