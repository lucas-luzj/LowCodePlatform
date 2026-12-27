using LowCodePlatform.BusinessData.Application.Abstractions;
using LowCodePlatform.BusinessData.Application.Mapping;
using LowCodePlatform.BusinessData.Application.Services;
using LowCodePlatform.BusinessData.Application.Validation;
using LowCodePlatform.BusinessData.Contracts;
using LowCodePlatform.BusinessData.UnitTests.Mapping;
using LowCodePlatform.BusinessData.UnitTests.Runtime.Fakes;
using LowCodePlatform.Definition.Contracts;
using LowCodePlatform.Definition.Domain.FieldTypes;

namespace LowCodePlatform.BusinessData.UnitTests.Runtime;

internal sealed class CountingStorageMappingCompiler : IStorageMappingCompiler
{
    private readonly IStorageMappingCompiler _inner;

    public CountingStorageMappingCompiler(IStorageMappingCompiler inner) => _inner = inner;

    public int CompileCount { get; private set; }

    public StorageMappingCompilationResult Compile(StorageMappingCompilationContext context)
    {
        CompileCount++;
        return _inner.Compile(context);
    }
}

internal sealed class RuntimeHarness
{
    public InMemoryApplicationRepository Applications { get; } = new();

    public InMemoryDefinitionRepository Definitions { get; } = new();

    public InMemoryStorageMappingRepository StorageMappings { get; } = new();

    public InMemoryBusinessRecordRepository Records { get; } = new();

    public InMemoryRecordRelationRepository Relations { get; } = new();

    public InMemoryTransactionManager Transactions { get; } = new();

    public FakeTimeProvider Time { get; } = new();

    public IFieldTypeRegistry FieldTypes { get; } = DefaultFieldTypeRegistry.Create();

    public CountingStorageMappingCompiler Compiler { get; }

    public RecordIdentityResolver IdentityResolver { get; }

    public StorageMappingResolver MappingResolver { get; }

    public BusinessValueValidator ValueValidator { get; }

    public BusinessDataRuntime Runtime { get; }

    public RuntimeHarness()
    {
        Compiler = new CountingStorageMappingCompiler(new StorageMappingCompiler());
        IdentityResolver = new RecordIdentityResolver(Applications, Definitions);
        MappingResolver = new StorageMappingResolver(StorageMappings, Compiler, FieldTypes);
        ValueValidator = new BusinessValueValidator(FieldTypes);
        Runtime = new BusinessDataRuntime(IdentityResolver, MappingResolver, ValueValidator, Records, Relations, Transactions, Time);
        Transactions.Register(() => Records.TakeSnapshot());
        Transactions.Register(() => Relations.TakeSnapshot());
    }

    public static RuntimeHarness CreateSalesDemo()
    {
        var harness = new RuntimeHarness();
        harness.Applications.Add(new ApplicationRecord(
            Id: SalesDemoMappingFixture.ApplicationDbId,
            ApplicationCode: SalesDemoMappingFixture.ApplicationCode,
            DisplayName: "销售管理系统",
            Description: null,
            Status: "active",
            CreatedAt: DateTimeOffset.UnixEpoch,
            CreatedBy: null,
            ModifiedAt: DateTimeOffset.UnixEpoch,
            ModifiedBy: null));
        foreach (var entityCode in SalesDemoMappingFixture.EntityCodes)
        {
            harness.Definitions.Add(SalesDemoMappingFixture.LoadEntity(entityCode));
        }

        foreach (var relationship in SalesDemoMappingFixture.LoadRelationships())
        {
            harness.Definitions.Add(relationship);
        }

        return harness;
    }
}
