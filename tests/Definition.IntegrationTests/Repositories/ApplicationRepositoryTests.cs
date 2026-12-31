using LowCodePlatform.Definition.Contracts;
using Xunit;

namespace LowCodePlatform.Definition.IntegrationTests.Repositories;

public sealed class ApplicationRepositoryTests : IAsyncLifetime
{
    private readonly PostgresTestDatabase _database = new();

    public async Task InitializeAsync()
    {
        await _database.InitializeAsync(GetType());
        await _database.MigrationRunner.MigrateAsync();
    }

    public Task DisposeAsync() => _database.DisposeAsync();

    [PostgresFact]
    public async Task CreateAsync_PersistsAndCanBeQueried()
    {
        var createdBy = Guid.NewGuid();
        var repository = _database.Applications;

        var created = await repository.CreateAsync("sales_order_app", "销售订单应用", "销售订单演示应用", createdBy);

        Assert.NotEqual(Guid.Empty, created.Id);
        Assert.Equal("sales_order_app", created.ApplicationCode);
        Assert.Equal("销售订单应用", created.DisplayName);
        Assert.Equal("销售订单演示应用", created.Description);
        Assert.Equal("active", created.Status);
        Assert.Equal(createdBy, created.CreatedBy);
        Assert.Null(created.ModifiedBy);
        Assert.Equal(created.CreatedAt, created.ModifiedAt);

        var byCode = await repository.GetByCodeAsync("sales_order_app");
        Assert.NotNull(byCode);
        Assert.Equal(created.Id, byCode!.Id);

        var byId = await repository.GetByIdAsync(created.Id);
        Assert.NotNull(byId);
        Assert.Equal("sales_order_app", byId!.ApplicationCode);

        var list = await repository.ListAsync();
        Assert.Single(list);
        Assert.Equal(created.Id, list[0].Id);
    }

    [PostgresFact]
    public async Task CreateAsync_DuplicateCode_ThrowsApplicationIdDuplicateConflict()
    {
        var repository = _database.Applications;
        await repository.CreateAsync("duplicate_app", "第一次创建", null, null);

        var exception = await Assert.ThrowsAsync<DefinitionDomainException>(
            () => repository.CreateAsync("duplicate_app", "第二次创建", null, null));

        Assert.Equal(DiagnosticCode.ApplicationIdDuplicate, exception.Code);
        Assert.Equal(409, exception.HttpStatusCode);

        var list = await repository.ListAsync();
        Assert.Single(list);
    }

    [PostgresFact]
    public async Task GetByCodeAndId_ReturnNullWhenMissing()
    {
        var repository = _database.Applications;

        Assert.Null(await repository.GetByCodeAsync("missing_app"));
        Assert.Null(await repository.GetByIdAsync(Guid.NewGuid()));
        Assert.Empty(await repository.ListAsync());
    }
}
