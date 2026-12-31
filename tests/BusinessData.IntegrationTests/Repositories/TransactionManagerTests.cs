using LowCodePlatform.BusinessData.Contracts;
using LowCodePlatform.BusinessData.IntegrationTests.Support;
using Xunit;

namespace LowCodePlatform.BusinessData.IntegrationTests.Repositories;

public sealed class TransactionManagerTests : IAsyncLifetime
{
    private readonly BusinessDataTestDatabase _database = new();
    private Guid _applicationId;
    private Guid _entityId;

    public async Task InitializeAsync()
    {
        await _database.InitializeAsync(GetType());
        _applicationId = await _database.CreateApplicationAsync();
        _entityId = await _database.CreateDefinitionAsync(_applicationId);
    }

    public Task DisposeAsync() => _database.DisposeAsync();

    [PostgresFact]
    public async Task ExecuteAsync_CommitsOnSuccess()
    {
        var record = BusinessDataTestFactory.CreateRecord(_applicationId, _entityId, """{ "order_no": "TX-1" }""");

        var committed = await _database.Transactions.ExecuteAsync(async (transaction, cancellationToken) =>
        {
            await _database.Records.InsertAsync(record, transaction, cancellationToken);
            return true;
        });

        Assert.True(committed);
        var loaded = await _database.Records.GetAsync(new RecordIdentity(_applicationId, _entityId, record.Id));
        Assert.NotNull(loaded);
        Assert.Equal("TX-1", loaded!.Data.GetProperty("order_no").GetString());
    }

    [PostgresFact]
    public async Task ExecuteAsync_RollsBackAndRethrowsOriginalException()
    {
        var record = BusinessDataTestFactory.CreateRecord(_applicationId, _entityId, """{ "order_no": "TX-2" }""");

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(() => _database.Transactions.ExecuteAsync<bool>(async (transaction, cancellationToken) =>
        {
            await _database.Records.InsertAsync(record, transaction, cancellationToken);
            throw new InvalidOperationException("simulated failure after insert");
        }));

        Assert.Equal("simulated failure after insert", exception.Message);
        Assert.Equal(0, await _database.CountRowsAsync("business_record"));
        Assert.Null(await _database.Records.GetAsync(new RecordIdentity(_applicationId, _entityId, record.Id)));
    }

    [PostgresFact]
    public async Task ExecuteAsync_SharesSingleTransactionAcrossRepositories_AndRollsBackBoth()
    {
        var customerEntityId = await _database.CreateDefinitionAsync(_applicationId, "entity", "customer");
        var relationshipId = await _database.CreateDefinitionAsync(_applicationId, "relationship", "order_tags");
        var source = BusinessDataTestFactory.CreateRecord(_applicationId, _entityId, """{ "order_no": "TX-3" }""");
        var target = BusinessDataTestFactory.CreateRecord(_applicationId, customerEntityId, """{ "customer_code": "C-3" }""");

        await Assert.ThrowsAsync<InvalidOperationException>(() => _database.Transactions.ExecuteAsync<bool>(async (transaction, cancellationToken) =>
        {
            await _database.Records.InsertAsync(source, transaction, cancellationToken);
            await _database.Records.InsertAsync(target, transaction, cancellationToken);
            await _database.Relations.InsertAsync(
                _applicationId,
                relationshipId,
                source.Id,
                target.Id,
                BusinessDataTestFactory.OperatorId,
                BusinessDataTestFactory.BaseTime,
                transaction,
                cancellationToken);

            // The relation is visible inside the ambient transaction before rollback.
            var relations = await _database.Relations.ListBySourceAsync(
                _applicationId,
                relationshipId,
                source.Id,
                transaction,
                cancellationToken);
            Assert.Single(relations);
            throw new InvalidOperationException("rollback everything");
        }));

        Assert.Equal(0, await _database.CountRowsAsync("business_record"));
        Assert.Equal(0, await _database.CountRowsAsync("record_relation"));
    }
}
