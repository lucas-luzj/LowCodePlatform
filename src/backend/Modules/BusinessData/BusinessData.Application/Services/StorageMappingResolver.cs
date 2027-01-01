using LowCodePlatform.BusinessData.Application.Abstractions;
using LowCodePlatform.BusinessData.Contracts;
using LowCodePlatform.BusinessData.Domain.Storage;
using LowCodePlatform.Definition.Contracts;
using LowCodePlatform.Definition.Domain.FieldTypes;

namespace LowCodePlatform.BusinessData.Application.Services;

/// <summary>
/// Resolves the Storage Mapping bound to an entity definition version, compiling and persisting it
/// on first use. Compilation is deterministic; incompatible definition upgrades are rejected with
/// <see cref="BusinessDataErrorCodes.StorageMappingVersionMismatch"/>.
/// </summary>
public sealed class StorageMappingResolver : IStorageMappingResolver
{
    private readonly IStorageMappingRepository _mappings;
    private readonly IStorageMappingCompiler _compiler;
    private readonly IFieldTypeRegistry _fieldTypes;

    public StorageMappingResolver(
        IStorageMappingRepository mappings,
        IStorageMappingCompiler compiler,
        IFieldTypeRegistry fieldTypes)
    {
        _mappings = mappings ?? throw new ArgumentNullException(nameof(mappings));
        _compiler = compiler ?? throw new ArgumentNullException(nameof(compiler));
        _fieldTypes = fieldTypes ?? throw new ArgumentNullException(nameof(fieldTypes));
    }

    public async Task<StorageMapping?> ResolveExistingAsync(
        ResolvedEntityDefinition entity,
        CancellationToken cancellationToken = default,
        IBusinessDataTransactionScope? transaction = null)
    {
        ArgumentNullException.ThrowIfNull(entity);

        return await _mappings
            .GetByEntityAndDefinitionVersionAsync(entity.ApplicationDbId, entity.EntityDbId, entity.DefinitionVersion, cancellationToken, transaction)
            .ConfigureAwait(false);
    }

    public async Task<StorageMapping> ResolveOrCompileAsync(
        ResolvedEntityDefinition entity,
        IBusinessExecutionContext context,
        CancellationToken cancellationToken = default,
        IBusinessDataTransactionScope? transaction = null)
    {
        ArgumentNullException.ThrowIfNull(entity);
        ArgumentNullException.ThrowIfNull(context);

        if (transaction is not null)
        {
            await _mappings.AcquireProvisioningLockAsync(
                entity.ApplicationDbId,
                entity.EntityDbId,
                transaction,
                cancellationToken).ConfigureAwait(false);
        }

        var existing = await _mappings
            .GetByEntityAndDefinitionVersionAsync(entity.ApplicationDbId, entity.EntityDbId, entity.DefinitionVersion, cancellationToken, transaction)
            .ConfigureAwait(false);
        if (existing is not null)
        {
            return existing;
        }

        var previous = await _mappings
            .GetActiveByEntityAsync(entity.ApplicationDbId, entity.EntityDbId, cancellationToken, transaction)
            .ConfigureAwait(false);
        var mappingVersion = await _mappings
            .GetNextMappingVersionAsync(entity.ApplicationDbId, entity.EntityDbId, cancellationToken, transaction)
            .ConfigureAwait(false);

        var compilationContext = new StorageMappingCompilationContext(
            MappingId: Guid.NewGuid(),
            MappingVersion: mappingVersion,
            ApplicationDbId: entity.ApplicationDbId,
            EntityDbId: entity.EntityDbId,
            EntityDefinition: entity.EntityRecord,
            Relationships: entity.Relationships,
            FieldTypes: _fieldTypes);

        var result = _compiler.Compile(compilationContext);
        if (!result.Succeeded || result.Mapping is null)
        {
            throw BusinessDataException.Unprocessable(
                BusinessDataErrorCodes.StorageMappingInvalid,
                $"Storage mapping compilation failed for entity '{entity.EntityCode}' definition version {entity.DefinitionVersion}.",
                result.Diagnostics);
        }

        var compiled = result.Mapping;
        if (previous is not null)
        {
            var compatibility = StorageMappingCompatibilityChecker.Check(previous, compiled);
            if (!compatibility.Readable || !compatibility.Writable || compatibility.BreakingChanges.Count > 0)
            {
                var diagnostics = compatibility.BreakingChanges
                    .Select(change => new Diagnostic(
                        BusinessDataErrorCodes.StorageMappingVersionMismatch,
                        DiagnosticSeverity.Error,
                        entity.EntityCode,
                        "mapping",
                        $"Breaking storage mapping change: {change}."))
                    .ToList();
                throw BusinessDataException.Unprocessable(
                    BusinessDataErrorCodes.StorageMappingVersionMismatch,
                    $"Entity '{entity.EntityCode}' definition version {entity.DefinitionVersion} introduces breaking storage mapping changes.",
                    diagnostics);
            }
        }

        try
        {
            return await _mappings.SaveAsync(compiled, context.PrincipalId, cancellationToken, transaction).ConfigureAwait(false);
        }
        catch (BusinessDataException exception) when (transaction is null && exception.HttpStatusCode == 409)
        {
            var concurrent = await _mappings
                .GetByEntityAndDefinitionVersionAsync(entity.ApplicationDbId, entity.EntityDbId, entity.DefinitionVersion, cancellationToken, transaction)
                .ConfigureAwait(false);
            if (concurrent is not null)
            {
                return concurrent;
            }

            throw;
        }
    }
}
