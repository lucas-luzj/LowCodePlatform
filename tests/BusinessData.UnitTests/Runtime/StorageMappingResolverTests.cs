using LowCodePlatform.BusinessData.Application.Abstractions;
using LowCodePlatform.BusinessData.Contracts;
using Xunit;

namespace LowCodePlatform.BusinessData.UnitTests.Runtime;

public sealed class StorageMappingResolverTests
{
    [Fact]
    public async Task ResolveOrCompileAsync_FirstCall_CompilesAndPersistsMapping()
    {
        var harness = RuntimeHarness.CreateSalesDemo();
        var entity = await harness.IdentityResolver.ResolvePublishedEntityAsync(
            RuntimeTestData.ApplicationCode,
            RuntimeTestData.SalesOrderEntityCode);

        var mapping = await harness.MappingResolver.ResolveOrCompileAsync(entity, RuntimeTestData.Context());

        Assert.Equal(1, harness.Compiler.CompileCount);
        Assert.Equal(1, harness.StorageMappings.SaveCallCount);
        Assert.Equal(1, mapping.MappingVersion);
        Assert.Equal(1, mapping.DefinitionVersion);
        Assert.Equal(RuntimeTestData.ApplicationDbId, mapping.ApplicationId);
        Assert.Equal(RuntimeTestData.SalesOrderEntityId, mapping.EntityId);
        Assert.Equal(RuntimeTestData.SalesOrderEntityCode, mapping.EntityCode);
        Assert.Equal(StorageMappingStatus.Active, mapping.Status);
        Assert.StartsWith("sha256:", mapping.MappingHash, StringComparison.Ordinal);
        Assert.Contains("order_no", mapping.Fields.Keys);
        Assert.Contains("customer_id", mapping.Fields.Keys);
        Assert.Single(harness.StorageMappings.All);
    }

    [Fact]
    public async Task ResolveOrCompileAsync_SecondCall_ReturnsExistingMappingWithoutRecompiling()
    {
        var harness = RuntimeHarness.CreateSalesDemo();
        var entity = await harness.IdentityResolver.ResolvePublishedEntityAsync(
            RuntimeTestData.ApplicationCode,
            RuntimeTestData.CustomerEntityCode);

        var first = await harness.MappingResolver.ResolveOrCompileAsync(entity, RuntimeTestData.Context());
        var second = await harness.MappingResolver.ResolveOrCompileAsync(entity, RuntimeTestData.Context());

        Assert.Equal(first.MappingId, second.MappingId);
        Assert.Equal(1, harness.Compiler.CompileCount);
        Assert.Equal(1, harness.StorageMappings.SaveCallCount);
    }

    [Fact]
    public async Task ResolveOrCompileAsync_CompatibleDefinitionUpgrade_CreatesNextMappingVersion()
    {
        var harness = CreateVersionedEntityHarness(
            version1Fields: """[{ "field_id": "name", "type": "string", "required": true }]""",
            version2Fields: """
            [
              { "field_id": "name", "type": "string", "required": true },
              { "field_id": "note", "type": "string", "required": false }
            ]
            """);
        var entityV1 = await harness.IdentityResolver.ResolvePublishedEntityAsync("versioned_app", "order", version: 1);
        var entityV2 = await harness.IdentityResolver.ResolvePublishedEntityAsync("versioned_app", "order", version: 2);

        var mappingV1 = await harness.MappingResolver.ResolveOrCompileAsync(entityV1, RuntimeTestData.Context());
        var mappingV2 = await harness.MappingResolver.ResolveOrCompileAsync(entityV2, RuntimeTestData.Context());

        Assert.Equal(1, mappingV1.MappingVersion);
        Assert.Equal(2, mappingV2.MappingVersion);
        Assert.Equal(2, mappingV2.DefinitionVersion);
        Assert.NotEqual(mappingV1.MappingId, mappingV2.MappingId);
        Assert.Equal(2, harness.StorageMappings.All.Count);
        Assert.Equal(2, harness.Compiler.CompileCount);
    }

    [Fact]
    public async Task ResolveOrCompileAsync_BreakingDefinitionUpgrade_Throws422AndDoesNotPersist()
    {
        var harness = CreateVersionedEntityHarness(
            version1Fields: """
            [
              { "field_id": "name", "type": "string", "required": true },
              { "field_id": "note", "type": "string", "required": false }
            ]
            """,
            version2Fields: """[{ "field_id": "name", "type": "string", "required": true }]""");
        var entityV1 = await harness.IdentityResolver.ResolvePublishedEntityAsync("versioned_app", "order", version: 1);
        var entityV2 = await harness.IdentityResolver.ResolvePublishedEntityAsync("versioned_app", "order", version: 2);
        await harness.MappingResolver.ResolveOrCompileAsync(entityV1, RuntimeTestData.Context());

        var exception = await Assert.ThrowsAsync<BusinessDataException>(() =>
            harness.MappingResolver.ResolveOrCompileAsync(entityV2, RuntimeTestData.Context()));

        Assert.Equal(BusinessDataErrorCodes.StorageMappingVersionMismatch, exception.Code);
        Assert.Equal(422, exception.HttpStatusCode);
        Assert.NotEmpty(exception.Diagnostics);
        Assert.All(exception.Diagnostics, diagnostic =>
            Assert.Equal(BusinessDataErrorCodes.StorageMappingVersionMismatch, diagnostic.Code));
        Assert.Contains(exception.Diagnostics, diagnostic => diagnostic.Message.Contains("field_removed:note", StringComparison.Ordinal));
        Assert.Single(harness.StorageMappings.All);
        Assert.Equal(1, harness.StorageMappings.SaveCallCount);
        Assert.Equal(2, harness.Compiler.CompileCount);
    }

    [Fact]
    public async Task ResolveOrCompileAsync_ConcurrentSaveConflict_RetriesAndReturnsExistingMapping()
    {
        var harness = RuntimeHarness.CreateSalesDemo();
        var entity = await harness.IdentityResolver.ResolvePublishedEntityAsync(
            RuntimeTestData.ApplicationCode,
            RuntimeTestData.CustomerEntityCode);
        var winnerMappingId = Guid.Parse("dddddddd-0000-0000-0000-000000000001");
        harness.StorageMappings.ConflictOnNextSave = true;
        harness.StorageMappings.ConcurrentWinnerMappingId = winnerMappingId;

        var mapping = await harness.MappingResolver.ResolveOrCompileAsync(entity, RuntimeTestData.Context());

        Assert.Equal(winnerMappingId, mapping.MappingId);
        Assert.Equal(1, harness.StorageMappings.SaveCallCount);
        Assert.Single(harness.StorageMappings.All);
    }

    [Fact]
    public async Task ResolveOrCompileAsync_InvalidDefinition_ThrowsStorageMappingInvalid()
    {
        var harness = new RuntimeHarness();
        harness.Applications.Add(RuntimeTestData.Application(RuntimeTestData.ApplicationDbId, RuntimeTestData.ApplicationCode));
        harness.Definitions.Add(RuntimeTestData.EntityDefinition(
            RuntimeTestData.ApplicationDbId,
            RuntimeTestData.ApplicationCode,
            RuntimeTestData.CustomerEntityId,
            RuntimeTestData.CustomerEntityCode,
            """[{ "field_id": "name", "type": "unknown_type", "required": true }]"""));
        var entity = await harness.IdentityResolver.ResolvePublishedEntityAsync(
            RuntimeTestData.ApplicationCode,
            RuntimeTestData.CustomerEntityCode);

        var exception = await Assert.ThrowsAsync<BusinessDataException>(() =>
            harness.MappingResolver.ResolveOrCompileAsync(entity, RuntimeTestData.Context()));

        Assert.Equal(BusinessDataErrorCodes.StorageMappingInvalid, exception.Code);
        Assert.Equal(422, exception.HttpStatusCode);
        Assert.NotEmpty(exception.Diagnostics);
        Assert.Equal(0, harness.StorageMappings.SaveCallCount);
    }

    [Fact]
    public async Task ResolveExistingAsync_MissingMapping_ReturnsNullWithoutCompilingOrWriting()
    {
        var harness = RuntimeHarness.CreateSalesDemo();
        var entity = await harness.IdentityResolver.ResolvePublishedEntityAsync(
            RuntimeTestData.ApplicationCode,
            RuntimeTestData.SalesOrderEntityCode);

        var mapping = await harness.MappingResolver.ResolveExistingAsync(entity);

        Assert.Null(mapping);
        Assert.Equal(0, harness.Compiler.CompileCount);
        Assert.Equal(0, harness.StorageMappings.SaveCallCount);
        Assert.Empty(harness.StorageMappings.All);
    }

    [Fact]
    public async Task ResolveExistingAsync_ReturnsPersistedMappingWithoutCompilingOrWriting()
    {
        var harness = RuntimeHarness.CreateSalesDemo();
        var entity = await harness.IdentityResolver.ResolvePublishedEntityAsync(
            RuntimeTestData.ApplicationCode,
            RuntimeTestData.SalesOrderEntityCode);
        var provisioned = await harness.MappingResolver.ResolveOrCompileAsync(entity, RuntimeTestData.Context());
        var compileCount = harness.Compiler.CompileCount;
        var saveCount = harness.StorageMappings.SaveCallCount;

        var existing = await harness.MappingResolver.ResolveExistingAsync(entity);

        Assert.NotNull(existing);
        Assert.Equal(provisioned.MappingId, existing!.MappingId);
        Assert.Equal(compileCount, harness.Compiler.CompileCount);
        Assert.Equal(saveCount, harness.StorageMappings.SaveCallCount);
    }

    private static RuntimeHarness CreateVersionedEntityHarness(string version1Fields, string version2Fields)
    {
        var harness = new RuntimeHarness();
        var entityId = Guid.Parse("23232323-2323-2323-2323-232323232323");
        harness.Applications.Add(RuntimeTestData.Application(RuntimeTestData.ApplicationDbId, "versioned_app"));
        harness.Definitions.Add(RuntimeTestData.EntityDefinition(
            RuntimeTestData.ApplicationDbId,
            "versioned_app",
            entityId,
            "order",
            version1Fields,
            version: 1));
        harness.Definitions.Add(RuntimeTestData.EntityDefinition(
            RuntimeTestData.ApplicationDbId,
            "versioned_app",
            entityId,
            "order",
            version2Fields,
            version: 2));
        return harness;
    }
}
