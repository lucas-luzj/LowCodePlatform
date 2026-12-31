using LowCodePlatform.BusinessData.Contracts;
using LowCodePlatform.BusinessData.IntegrationTests.Support;
using Npgsql;
using Xunit;

namespace LowCodePlatform.BusinessData.IntegrationTests.Repositories;

public sealed class StorageMappingRepositoryTests : IAsyncLifetime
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
    public async Task SaveAndRead_RoundTripsMappingAndTracksVersions()
    {
        var repository = _database.StorageMappings;
        Assert.Equal(1, await repository.GetNextMappingVersionAsync(_applicationId, _entityId));

        var first = BusinessDataTestFactory.CreateMapping(_applicationId, _entityId, mappingVersion: 1, definitionVersion: 1);
        var saved = await repository.SaveAsync(first, BusinessDataTestFactory.OperatorId);
        Assert.Equal(first.MappingHash, saved.MappingHash);
        Assert.Equal(2, await repository.GetNextMappingVersionAsync(_applicationId, _entityId));

        var loaded = await repository.GetByEntityAndDefinitionVersionAsync(_applicationId, _entityId, 1);
        Assert.NotNull(loaded);
        Assert.Equal(first.MappingId, loaded!.MappingId);
        Assert.Equal(first.MappingHash, loaded.MappingHash);
        Assert.Equal(StorageMappingStatus.Active, loaded.Status);
        Assert.True(loaded.Fields["order_no"].Unique);
        Assert.Equal(["ix_sales_order_order_no"], loaded.Indexes.Select(index => index.IndexKey).ToArray());

        var second = BusinessDataTestFactory.CreateMapping(_applicationId, _entityId, mappingVersion: 2, definitionVersion: 2);
        await repository.SaveAsync(second, BusinessDataTestFactory.OperatorId);

        var active = await repository.GetActiveByEntityAsync(_applicationId, _entityId);
        Assert.NotNull(active);
        Assert.Equal(second.MappingId, active!.MappingId);
        Assert.Equal(2, active.MappingVersion);

        await repository.DeprecateAsync(second.MappingId);
        var afterDeprecate = await repository.GetByEntityAndDefinitionVersionAsync(_applicationId, _entityId, 2);
        Assert.NotNull(afterDeprecate);
        Assert.Equal(StorageMappingStatus.Deprecated, afterDeprecate!.Status);

        var activeAfterDeprecate = await repository.GetActiveByEntityAsync(_applicationId, _entityId);
        Assert.NotNull(activeAfterDeprecate);
        Assert.Equal(first.MappingId, activeAfterDeprecate!.MappingId);
    }

    [PostgresFact]
    public async Task Save_DuplicateDefinitionVersion_Returns409Conflict()
    {
        var repository = _database.StorageMappings;
        var mapping = BusinessDataTestFactory.CreateMapping(_applicationId, _entityId);
        await repository.SaveAsync(mapping, BusinessDataTestFactory.OperatorId);

        var exception = await Assert.ThrowsAsync<BusinessDataException>(
            () => repository.SaveAsync(mapping with { MappingId = Guid.NewGuid() }, BusinessDataTestFactory.OperatorId));

        Assert.Equal(409, exception.HttpStatusCode);
        Assert.Equal(BusinessDataErrorCodes.StorageMappingVersionMismatch, exception.Code);
    }

    [PostgresFact]
    public async Task Deprecate_MissingMapping_ReturnsNotFound()
    {
        var exception = await Assert.ThrowsAsync<BusinessDataException>(
            () => _database.StorageMappings.DeprecateAsync(Guid.NewGuid()));

        Assert.Equal(404, exception.HttpStatusCode);
        Assert.Equal(BusinessDataErrorCodes.StorageMappingNotFound, exception.Code);
    }

    [PostgresFact]
    public async Task StorageMapping_RawSqlUpdateAndDelete_AreRejectedByImmutabilityTrigger()
    {
        var repository = _database.StorageMappings;
        var mapping = BusinessDataTestFactory.CreateMapping(_applicationId, _entityId);
        await repository.SaveAsync(mapping, BusinessDataTestFactory.OperatorId);

        var updateException = await Assert.ThrowsAsync<PostgresException>(() => _database.ExecuteSqlAsync(
            $"UPDATE business.storage_mapping SET mapping_hash = 'sha256:{new string('b', 64)}' WHERE id = '{mapping.MappingId}'"));
        Assert.StartsWith("23", updateException.SqlState, StringComparison.Ordinal);

        var deleteException = await Assert.ThrowsAsync<PostgresException>(() => _database.ExecuteSqlAsync(
            $"DELETE FROM business.storage_mapping WHERE id = '{mapping.MappingId}'"));
        Assert.StartsWith("23", deleteException.SqlState, StringComparison.Ordinal);

        var stillThere = await repository.GetByEntityAndDefinitionVersionAsync(_applicationId, _entityId, 1);
        Assert.NotNull(stillThere);
        Assert.Equal(mapping.MappingHash, stillThere!.MappingHash);
    }
}
