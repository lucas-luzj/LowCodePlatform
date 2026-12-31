using LowCodePlatform.BusinessData.Contracts;
using LowCodePlatform.BusinessData.IntegrationTests.Support;
using Xunit;

namespace LowCodePlatform.BusinessData.IntegrationTests.Repositories;

public sealed class RecordRelationRepositoryTests : IAsyncLifetime
{
    private readonly BusinessDataTestDatabase _database = new();
    private Guid _applicationId;
    private Guid _orderEntityId;
    private Guid _customerEntityId;
    private Guid _relationshipId;
    private Guid _sourceRecordId;
    private Guid _targetRecordId;

    public async Task InitializeAsync()
    {
        await _database.InitializeAsync(GetType());
        _applicationId = await _database.CreateApplicationAsync();
        _orderEntityId = await _database.CreateDefinitionAsync(_applicationId, "entity", "sales_order");
        _customerEntityId = await _database.CreateDefinitionAsync(_applicationId, "entity", "customer");
        _relationshipId = await _database.CreateDefinitionAsync(_applicationId, "relationship", "order_tags");
        _sourceRecordId = Guid.NewGuid();
        _targetRecordId = Guid.NewGuid();

        var source = BusinessDataTestFactory.CreateRecord(_applicationId, _orderEntityId, """{ "order_no": "SO-1" }""", recordId: _sourceRecordId);
        var target = BusinessDataTestFactory.CreateRecord(_applicationId, _customerEntityId, """{ "customer_code": "C-1" }""", recordId: _targetRecordId);
        await _database.Transactions.ExecuteAsync(async (transaction, cancellationToken) =>
        {
            await _database.Records.InsertAsync(source, transaction, cancellationToken);
            await _database.Records.InsertAsync(target, transaction, cancellationToken);
            return true;
        });
    }

    public Task DisposeAsync() => _database.DisposeAsync();

    [PostgresFact]
    public async Task InsertListDelete_RoundTripsManyToManyRelation()
    {
        var repository = _database.Relations;
        var createdAt = BusinessDataTestFactory.BaseTime;

        var inserted = await _database.Transactions.ExecuteAsync((transaction, cancellationToken) =>
            repository.InsertAsync(
                _applicationId,
                _relationshipId,
                _sourceRecordId,
                _targetRecordId,
                BusinessDataTestFactory.OperatorId,
                createdAt,
                transaction,
                cancellationToken));

        Assert.NotEqual(Guid.Empty, inserted.Id);
        Assert.Equal(_applicationId, inserted.ApplicationId);
        Assert.Equal(_relationshipId, inserted.RelationshipId);
        Assert.Equal(_sourceRecordId, inserted.SourceRecordId);
        Assert.Equal(_targetRecordId, inserted.TargetRecordId);
        Assert.Equal(createdAt, inserted.CreatedAt);
        Assert.Equal(BusinessDataTestFactory.OperatorId, inserted.CreatedBy);

        var bySource = await repository.ListBySourceAsync(_applicationId, _relationshipId, _sourceRecordId);
        Assert.Single(bySource);
        Assert.Equal(inserted.Id, bySource[0].Id);

        var byTarget = await repository.ListByTargetAsync(_applicationId, _relationshipId, _targetRecordId);
        Assert.Single(byTarget);
        Assert.Equal(inserted.Id, byTarget[0].Id);

        Assert.Empty(await repository.ListBySourceAsync(_applicationId, _relationshipId, Guid.NewGuid()));

        var deleted = await _database.Transactions.ExecuteAsync((transaction, cancellationToken) =>
            repository.DeleteAsync(
                _applicationId,
                _relationshipId,
                _sourceRecordId,
                _targetRecordId,
                transaction,
                cancellationToken));
        Assert.True(deleted);
        Assert.Empty(await repository.ListBySourceAsync(_applicationId, _relationshipId, _sourceRecordId));

        var deletedAgain = await _database.Transactions.ExecuteAsync((transaction, cancellationToken) =>
            repository.DeleteAsync(
                _applicationId,
                _relationshipId,
                _sourceRecordId,
                _targetRecordId,
                transaction,
                cancellationToken));
        Assert.False(deletedAgain);
    }

    [PostgresFact]
    public async Task Insert_DuplicateRelation_ThrowsRelationshipDuplicateConflict()
    {
        var repository = _database.Relations;
        var createdAt = BusinessDataTestFactory.BaseTime;
        await _database.Transactions.ExecuteAsync((transaction, cancellationToken) =>
            repository.InsertAsync(
                _applicationId,
                _relationshipId,
                _sourceRecordId,
                _targetRecordId,
                BusinessDataTestFactory.OperatorId,
                createdAt,
                transaction,
                cancellationToken));

        var exception = await Assert.ThrowsAsync<BusinessDataException>(() => _database.Transactions.ExecuteAsync((transaction, cancellationToken) =>
            repository.InsertAsync(
                _applicationId,
                _relationshipId,
                _sourceRecordId,
                _targetRecordId,
                BusinessDataTestFactory.OperatorId,
                createdAt,
                transaction,
                cancellationToken)));

        Assert.Equal(409, exception.HttpStatusCode);
        Assert.Equal(BusinessDataErrorCodes.RelationshipDuplicate, exception.Code);
        Assert.Equal(1, await _database.CountRowsAsync("record_relation"));
    }
}
