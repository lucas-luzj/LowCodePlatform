using System.Text.Json;
using System.Text.Json.Nodes;
using LowCodePlatform.BusinessData.Application.Abstractions;
using LowCodePlatform.BusinessData.Contracts;
using LowCodePlatform.BusinessData.Domain.Validation;
using LowCodePlatform.Definition.Contracts;

namespace LowCodePlatform.BusinessData.Application.Services;

/// <summary>
/// Unified BusinessData runtime composing definition resolution, storage mapping resolution,
/// value validation, reference integrity, optimistic locking, delete policies and aggregate
/// (parent + one child level) transactional writes. All system metadata is derived from the
/// server-built <see cref="IBusinessExecutionContext"/>.
/// </summary>
public sealed class BusinessDataRuntime : IBusinessDataRuntime, IBusinessDataWritePort
{
    private const string ManyToMany = "many_to_many";
    private const string OneToMany = "one_to_many";
    private const string OneToOne = "one_to_one";
    private const string RestrictPolicy = "restrict";
    private const string CascadePolicy = "cascade";
    private const string SoftDeletePolicy = "soft_delete";
    private const string SetNullPolicy = "set_null";
    private const string ReferenceTypeId = "reference";
    private const string ChildrenPropertyName = "children";
    private const string TargetEntityIdProperty = "target_entity_id";

    private readonly IRecordIdentityResolver _identityResolver;
    private readonly IStorageMappingResolver _mappingResolver;
    private readonly IBusinessValueValidator _valueValidator;
    private readonly IBusinessRecordRepository _recordRepository;
    private readonly IRecordRelationRepository _relationRepository;
    private readonly IBusinessTransactionManager _transactionManager;
    private readonly TimeProvider _timeProvider;

    public BusinessDataRuntime(
        IRecordIdentityResolver identityResolver,
        IStorageMappingResolver mappingResolver,
        IBusinessValueValidator valueValidator,
        IBusinessRecordRepository recordRepository,
        IRecordRelationRepository relationRepository,
        IBusinessTransactionManager transactionManager,
        TimeProvider timeProvider)
    {
        _identityResolver = identityResolver ?? throw new ArgumentNullException(nameof(identityResolver));
        _mappingResolver = mappingResolver ?? throw new ArgumentNullException(nameof(mappingResolver));
        _valueValidator = valueValidator ?? throw new ArgumentNullException(nameof(valueValidator));
        _recordRepository = recordRepository ?? throw new ArgumentNullException(nameof(recordRepository));
        _relationRepository = relationRepository ?? throw new ArgumentNullException(nameof(relationRepository));
        _transactionManager = transactionManager ?? throw new ArgumentNullException(nameof(transactionManager));
        _timeProvider = timeProvider ?? throw new ArgumentNullException(nameof(timeProvider));
    }

    public async Task<BusinessRecordResult> CreateAsync(
        CreateRecordCommand command,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        ValidateContext(command.Context);
        var entity = await _identityResolver
            .ResolvePublishedEntityAsync(command.ApplicationCode, command.EntityCode, version: null, cancellationToken)
            .ConfigureAwait(false);
        var recordId = Guid.NewGuid();

        return await _transactionManager.ExecuteAsync(
            (transaction, token) => CreateInTransactionAsync(entity, command, recordId, transaction, token),
            cancellationToken).ConfigureAwait(false);
    }

    public async Task<BusinessRecordResult> CreateInTransactionAsync(
        ResolvedEntityDefinition entity,
        CreateRecordCommand command,
        Guid recordId,
        IBusinessDataTransactionScope transaction,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(entity);
        ArgumentNullException.ThrowIfNull(command);
        ArgumentNullException.ThrowIfNull(transaction);
        ValidateContext(command.Context);
        EnsureCommandEntity(command.ApplicationCode, command.EntityCode, entity);

        var mapping = await _mappingResolver
            .ResolveOrCompileAsync(entity, command.Context, cancellationToken, transaction)
            .ConfigureAwait(false);
        var validation = _valueValidator.Validate(
            entity.EntityRecord,
            command.Data,
            BusinessValidationMode.Create,
            out var normalizedData);
        if (!validation.Valid)
        {
            throw ValidationFailed(validation.Diagnostics);
        }

        normalizedData = NormalizeReferenceValues(entity.EntityRecord, normalizedData);
        await ValidateReferencesAsync(entity, normalizedData, transaction, prevalidated: null, cancellationToken)
            .ConfigureAwait(false);

        var now = _timeProvider.GetUtcNow();
        var childGroups = await PlanChildrenAsync(
            command, entity, command.Context, recordId, now, transaction, cancellationToken).ConfigureAwait(false);
        var mainRecord = new BusinessRecordEntity(
            Id: recordId,
            ApplicationId: entity.ApplicationDbId,
            EntityId: entity.EntityDbId,
            DefinitionVersion: entity.DefinitionVersion,
            MappingVersion: mapping.MappingVersion,
            OwnerDepartmentId: command.Context.CurrentDepartmentId,
            OwnerUserId: command.Context.PrincipalId,
            CreatedBy: command.Context.PrincipalId,
            CreatedAt: now,
            ModifiedBy: command.Context.PrincipalId,
            ModifiedAt: now,
            DeletedAt: null,
            DeletedBy: null,
            Version: 1,
            Data: normalizedData);

        await _recordRepository.InsertAsync(mainRecord, transaction, cancellationToken).ConfigureAwait(false);
        var childrenResults = new Dictionary<string, IReadOnlyList<BusinessRecordResult>>(StringComparer.Ordinal);
        foreach (var group in childGroups)
        {
            var groupResults = new List<BusinessRecordResult>(group.Records.Count);
            foreach (var child in group.Records)
            {
                await _recordRepository.InsertAsync(child, transaction, cancellationToken).ConfigureAwait(false);
                groupResults.Add(ToResult(group.EntityCode, child));
            }

            if (groupResults.Count > 0)
            {
                childrenResults[group.RelationshipCode] = groupResults;
            }
        }

        return ToResult(entity.EntityCode, mainRecord, childrenResults.Count == 0 ? null : childrenResults);
    }

    public async Task<BusinessRecordResult> GetAsync(
        GetRecordQuery query,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        ValidateContext(query.Context);

        var entity = await _identityResolver
            .ResolvePublishedEntityAsync(query.ApplicationCode, query.EntityCode, version: null, cancellationToken)
            .ConfigureAwait(false);
        var record = await _recordRepository.GetAsync(
            new RecordIdentity(entity.ApplicationDbId, entity.EntityDbId, query.RecordId),
            includeDeleted: false,
            transaction: null,
            cancellationToken: cancellationToken).ConfigureAwait(false);

        if (record is null
            || record.DeletedAt is not null
            || record.ApplicationId != entity.ApplicationDbId
            || record.EntityId != entity.EntityDbId)
        {
            throw RecordNotFound(entity.EntityCode, query.RecordId);
        }

        // Interpret the record through the exact published definition version and mapping it was
        // bound to, never by falling back to the latest version and never by provisioning on read.
        var boundEntity = record.DefinitionVersion == entity.DefinitionVersion
            ? entity
            : await _identityResolver
                .ResolvePublishedEntityAsync(query.ApplicationCode, query.EntityCode, record.DefinitionVersion, cancellationToken)
                .ConfigureAwait(false);
        var mapping = await _mappingResolver
            .ResolveExistingAsync(boundEntity, cancellationToken)
            .ConfigureAwait(false);
        if (mapping is null)
        {
            throw BusinessDataException.NotFound(
                BusinessDataErrorCodes.StorageMappingNotFound,
                $"Storage mapping for entity '{boundEntity.EntityCode}' definition version {record.DefinitionVersion} was not found; the definition version has not been provisioned.");
        }

        if (mapping.MappingVersion != record.MappingVersion)
        {
            throw BusinessDataException.Unprocessable(
                BusinessDataErrorCodes.StorageMappingVersionMismatch,
                $"Record '{record.Id}' is bound to mapping version {record.MappingVersion} but definition version {record.DefinitionVersion} is provisioned as mapping version {mapping.MappingVersion}.");
        }

        return ToResult(boundEntity.EntityCode, record);
    }

    public async Task<BusinessRecordResult> UpdateAsync(
        UpdateRecordCommand command,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        ValidateContext(command.Context);
        var entity = await _identityResolver
            .ResolvePublishedEntityAsync(command.ApplicationCode, command.EntityCode, version: null, cancellationToken)
            .ConfigureAwait(false);

        return await _transactionManager.ExecuteAsync(
            (transaction, token) => UpdateInTransactionAsync(entity, command, transaction, token),
            cancellationToken).ConfigureAwait(false);
    }

    public async Task<BusinessRecordResult> UpdateInTransactionAsync(
        ResolvedEntityDefinition entity,
        UpdateRecordCommand command,
        IBusinessDataTransactionScope transaction,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(entity);
        ArgumentNullException.ThrowIfNull(command);
        ArgumentNullException.ThrowIfNull(transaction);
        ValidateContext(command.Context);
        EnsureCommandEntity(command.ApplicationCode, command.EntityCode, entity);

        var mapping = await _mappingResolver
            .ResolveOrCompileAsync(entity, command.Context, cancellationToken, transaction)
            .ConfigureAwait(false);
        var identity = new RecordIdentity(entity.ApplicationDbId, entity.EntityDbId, command.RecordId);
        var existing = await _recordRepository
            .GetAsync(identity, includeDeleted: false, transaction: transaction, cancellationToken: cancellationToken)
            .ConfigureAwait(false);
        if (existing is null || existing.DeletedAt is not null)
        {
            throw RecordNotFound(entity.EntityCode, command.RecordId);
        }

        if (existing.Version != command.ExpectedVersion)
        {
            throw VersionConflict(command.RecordId, existing.Version, command.ExpectedVersion);
        }

        var validation = _valueValidator.Validate(
            entity.EntityRecord,
            command.Data,
            BusinessValidationMode.Update,
            out var normalizedPatch);
        if (!validation.Valid)
        {
            throw ValidationFailed(validation.Diagnostics);
        }

        normalizedPatch = NormalizeReferenceValues(entity.EntityRecord, normalizedPatch);
        await ValidateReferencesAsync(entity, normalizedPatch, transaction, prevalidated: null, cancellationToken)
            .ConfigureAwait(false);

        var mergedData = MergePatch(existing.Data, normalizedPatch);
        var now = _timeProvider.GetUtcNow();
        var updated = existing with
        {
            DefinitionVersion = entity.DefinitionVersion,
            MappingVersion = mapping.MappingVersion,
            ModifiedBy = command.Context.PrincipalId,
            ModifiedAt = now,
            Version = existing.Version + 1,
            Data = mergedData
        };

        var applied = await _recordRepository
            .UpdateAsync(updated, command.ExpectedVersion, transaction, cancellationToken)
            .ConfigureAwait(false);
        if (!applied)
        {
            var current = await _recordRepository
                .GetAsync(identity, includeDeleted: true, transaction: transaction, cancellationToken: cancellationToken)
                .ConfigureAwait(false);
            if (current is null || current.DeletedAt is not null)
            {
                throw RecordNotFound(entity.EntityCode, command.RecordId);
            }

            throw VersionConflict(command.RecordId, current.Version, command.ExpectedVersion);
        }

        return ToResult(entity.EntityCode, updated);
    }

    public async Task DeleteAsync(
        DeleteRecordCommand command,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        ValidateContext(command.Context);
        var entity = await _identityResolver
            .ResolvePublishedEntityAsync(command.ApplicationCode, command.EntityCode, version: null, cancellationToken)
            .ConfigureAwait(false);

        await _transactionManager.ExecuteAsync(
            async (transaction, token) =>
            {
                await DeleteInTransactionAsync(entity, command, transaction, token).ConfigureAwait(false);
                return true;
            },
            cancellationToken).ConfigureAwait(false);
    }

    public async Task DeleteInTransactionAsync(
        ResolvedEntityDefinition entity,
        DeleteRecordCommand command,
        IBusinessDataTransactionScope transaction,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(entity);
        ArgumentNullException.ThrowIfNull(command);
        ArgumentNullException.ThrowIfNull(transaction);
        ValidateContext(command.Context);
        EnsureCommandEntity(command.ApplicationCode, command.EntityCode, entity);

        var identity = new RecordIdentity(entity.ApplicationDbId, entity.EntityDbId, command.RecordId);
        var existing = await _recordRepository
            .GetAsync(identity, includeDeleted: false, transaction: transaction, cancellationToken: cancellationToken)
            .ConfigureAwait(false);
        if (existing is null || existing.DeletedAt is not null)
        {
            throw RecordNotFound(entity.EntityCode, command.RecordId);
        }

        if (existing.Version != command.ExpectedVersion)
        {
            throw VersionConflict(command.RecordId, existing.Version, command.ExpectedVersion);
        }

        var now = _timeProvider.GetUtcNow();
        await ApplyDeletePoliciesAsync(entity, command.RecordId, command.Context, now, transaction, cancellationToken)
            .ConfigureAwait(false);
        var deleted = await _recordRepository.SoftDeleteAsync(
            identity,
            command.ExpectedVersion,
            command.Context.PrincipalId,
            now,
            transaction,
            cancellationToken).ConfigureAwait(false);
        if (deleted)
        {
            return;
        }

        var current = await _recordRepository
            .GetAsync(identity, includeDeleted: true, transaction: transaction, cancellationToken: cancellationToken)
            .ConfigureAwait(false);
        if (current is null || current.DeletedAt is not null)
        {
            throw RecordNotFound(entity.EntityCode, command.RecordId);
        }

        throw VersionConflict(command.RecordId, current.Version, command.ExpectedVersion);
    }

    public async Task<RecordRelationResult> CreateRelationAsync(
        CreateRelationCommand command,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        ValidateContext(command.Context);
        var relationship = await ResolveManyToManyRelationshipAsync(
            command.ApplicationCode, command.RelationshipCode, cancellationToken).ConfigureAwait(false);

        return await _transactionManager.ExecuteAsync(
            (transaction, token) => CreateRelationInTransactionAsync(relationship, command, transaction, token),
            cancellationToken).ConfigureAwait(false);
    }

    public async Task<RecordRelationResult> CreateRelationInTransactionAsync(
        ResolvedRelationshipDefinition relationship,
        CreateRelationCommand command,
        IBusinessDataTransactionScope transaction,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(relationship);
        ArgumentNullException.ThrowIfNull(command);
        ArgumentNullException.ThrowIfNull(transaction);
        ValidateContext(command.Context);
        EnsureCommandRelationship(command.ApplicationCode, command.RelationshipCode, relationship);
        await RequireSourceRecordAsync(relationship, command.SourceRecordId, cancellationToken, transaction)
            .ConfigureAwait(false);
        await RequireTargetRecordAsync(relationship, command.TargetRecordId, cancellationToken, transaction)
            .ConfigureAwait(false);

        return await _relationRepository.InsertAsync(
            relationship.ApplicationDbId,
            relationship.RelationshipDbId,
            command.SourceRecordId,
            command.TargetRecordId,
            command.Context.PrincipalId,
            _timeProvider.GetUtcNow(),
            transaction,
            cancellationToken).ConfigureAwait(false);
    }

    public async Task DeleteRelationAsync(
        DeleteRelationCommand command,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        ValidateContext(command.Context);
        var relationship = await ResolveManyToManyRelationshipAsync(
            command.ApplicationCode, command.RelationshipCode, cancellationToken).ConfigureAwait(false);

        await _transactionManager.ExecuteAsync(
            async (transaction, token) =>
            {
                await DeleteRelationInTransactionAsync(relationship, command, transaction, token).ConfigureAwait(false);
                return true;
            },
            cancellationToken).ConfigureAwait(false);
    }

    public async Task DeleteRelationInTransactionAsync(
        ResolvedRelationshipDefinition relationship,
        DeleteRelationCommand command,
        IBusinessDataTransactionScope transaction,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(relationship);
        ArgumentNullException.ThrowIfNull(command);
        ArgumentNullException.ThrowIfNull(transaction);
        ValidateContext(command.Context);
        EnsureCommandRelationship(command.ApplicationCode, command.RelationshipCode, relationship);
        await RequireSourceRecordAsync(relationship, command.SourceRecordId, cancellationToken, transaction)
            .ConfigureAwait(false);
        await RequireTargetRecordAsync(relationship, command.TargetRecordId, cancellationToken, transaction)
            .ConfigureAwait(false);

        var deleted = await _relationRepository.DeleteAsync(
            relationship.ApplicationDbId,
            relationship.RelationshipDbId,
            command.SourceRecordId,
            command.TargetRecordId,
            transaction,
            cancellationToken).ConfigureAwait(false);
        if (!deleted)
        {
            throw BusinessDataException.NotFound(
                BusinessDataErrorCodes.RelationshipNotFound,
                $"Relation for relationship '{relationship.RelationshipCode}' between '{command.SourceRecordId}' and '{command.TargetRecordId}' was not found.");
        }
    }

    public async Task<IReadOnlyList<RecordRelationResult>> ListRelationsAsync(
        ListRelationsQuery query,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        ValidateContext(query.Context);

        var relationship = await ResolveManyToManyRelationshipAsync(query.ApplicationCode, query.RelationshipCode, cancellationToken)
            .ConfigureAwait(false);
        await RequireSourceRecordAsync(relationship, query.SourceRecordId, cancellationToken).ConfigureAwait(false);

        return await _relationRepository.ListBySourceAsync(
            relationship.ApplicationDbId,
            relationship.RelationshipDbId,
            query.SourceRecordId,
            transaction: null,
            cancellationToken: cancellationToken).ConfigureAwait(false);
    }

    private async Task<List<ChildGroup>> PlanChildrenAsync(
        CreateRecordCommand command,
        ResolvedEntityDefinition parentEntity,
        IBusinessExecutionContext context,
        Guid parentRecordId,
        DateTimeOffset now,
        IBusinessDataTransactionScope transaction,
        CancellationToken cancellationToken)
    {
        var groups = new List<ChildGroup>();
        if (command.Children is null || command.Children.Count == 0)
        {
            return groups;
        }

        var totalChildren = 0;
        foreach (var pair in command.Children)
        {
            totalChildren += pair.Value?.Count ?? 0;
        }

        if (totalChildren > BusinessDataContractConstants.MaxChildrenPerRequest)
        {
            throw BusinessDataException.PayloadTooLarge(
                $"Request contains {totalChildren} children, exceeding the maximum of {BusinessDataContractConstants.MaxChildrenPerRequest}.");
        }

        foreach (var (relationshipCode, items) in command.Children)
        {
            var relationship = await _identityResolver
                .ResolvePublishedRelationshipAsync(parentEntity.ApplicationCode, relationshipCode, cancellationToken)
                .ConfigureAwait(false);
            var isSupportedType = string.Equals(relationship.RelationshipType, OneToMany, StringComparison.Ordinal)
                || string.Equals(relationship.RelationshipType, OneToOne, StringComparison.Ordinal);
            if (!isSupportedType
                || relationship.SourceEntityDbId != parentEntity.EntityDbId
                || string.IsNullOrWhiteSpace(relationship.TargetFieldId))
            {
                throw BusinessDataException.Unprocessable(
                    BusinessDataErrorCodes.RelationshipCardinalityViolation,
                    $"Relationship '{relationshipCode}' cannot be used for aggregate children of entity '{parentEntity.EntityCode}'.");
            }

            var requestedChildCount = items?.Count ?? 0;
            if (string.Equals(relationship.RelationshipType, OneToOne, StringComparison.Ordinal)
                && requestedChildCount > 1)
            {
                throw BusinessDataException.Unprocessable(
                    BusinessDataErrorCodes.RelationshipCardinalityViolation,
                    $"Relationship '{relationshipCode}' is one_to_one and accepts at most one child record, but received {requestedChildCount}.");
            }

            var childEntity = await _identityResolver
                .ResolvePublishedEntityAsync(parentEntity.ApplicationCode, relationship.TargetEntityCode, version: null, cancellationToken)
                .ConfigureAwait(false);
            var childMapping = await _mappingResolver
                .ResolveOrCompileAsync(childEntity, context, cancellationToken, transaction)
                .ConfigureAwait(false);

            var records = new List<BusinessRecordEntity>();
            var itemList = items ?? [];
            for (var index = 0; index < itemList.Count; index++)
            {
                var element = itemList[index];
                var prefix = $"children.{relationshipCode}[{index}]";
                if (element.ValueKind != JsonValueKind.Object)
                {
                    throw ValidationFailed(
                    [
                        new Diagnostic(
                            BusinessDataErrorCodes.FieldValueInvalid,
                            DiagnosticSeverity.Error,
                            childEntity.EntityCode,
                            prefix,
                            "Child record must be a JSON object.")
                    ]);
                }

                if (element.TryGetProperty(ChildrenPropertyName, out _))
                {
                    throw ValidationFailed(
                    [
                        new Diagnostic(
                            BusinessDataErrorCodes.FieldValueInvalid,
                            DiagnosticSeverity.Error,
                            childEntity.EntityCode,
                            $"{prefix}.{ChildrenPropertyName}",
                            $"Nested children exceed MaxAggregateDepth ({BusinessDataContractConstants.MaxAggregateDepth}).")
                    ]);
                }

                var injected = InjectField(element, relationship.TargetFieldId, parentRecordId);
                var validation = _valueValidator.Validate(childEntity.EntityRecord, injected, BusinessValidationMode.Create, out var normalized);
                if (!validation.Valid)
                {
                    throw ValidationFailed(PrefixDiagnostics(validation.Diagnostics, prefix));
                }

                normalized = NormalizeReferenceValues(childEntity.EntityRecord, normalized);
                var prevalidated = new HashSet<(string FieldId, Guid RecordId)>
                {
                    (relationship.TargetFieldId, parentRecordId)
                };
                await ValidateReferencesAsync(childEntity, normalized, transaction, prevalidated, cancellationToken)
                    .ConfigureAwait(false);

                records.Add(new BusinessRecordEntity(
                    Id: Guid.NewGuid(),
                    ApplicationId: childEntity.ApplicationDbId,
                    EntityId: childEntity.EntityDbId,
                    DefinitionVersion: childEntity.DefinitionVersion,
                    MappingVersion: childMapping.MappingVersion,
                    OwnerDepartmentId: context.CurrentDepartmentId,
                    OwnerUserId: context.PrincipalId,
                    CreatedBy: context.PrincipalId,
                    CreatedAt: now,
                    ModifiedBy: context.PrincipalId,
                    ModifiedAt: now,
                    DeletedAt: null,
                    DeletedBy: null,
                    Version: 1,
                    Data: normalized));
            }

            groups.Add(new ChildGroup(relationshipCode, childEntity.EntityCode, records));
        }

        return groups;
    }

    private async Task ApplyDeletePoliciesAsync(
        ResolvedEntityDefinition entity,
        Guid recordId,
        IBusinessExecutionContext context,
        DateTimeOffset now,
        IBusinessDataTransactionScope transaction,
        CancellationToken cancellationToken)
    {
        foreach (var relationshipRecord in entity.Relationships)
        {
            var parts = RelationshipDefinitionParser.TryParse(relationshipRecord);
            if (parts is null)
            {
                continue;
            }

            if (string.Equals(parts.RelationshipType, ManyToMany, StringComparison.Ordinal))
            {
                var resolvedRelationship = await _identityResolver
                    .ResolvePublishedRelationshipAsync(entity.ApplicationCode, relationshipRecord.DefinitionId, cancellationToken)
                    .ConfigureAwait(false);
                await ApplyManyToManyDeletePolicyAsync(entity, resolvedRelationship, recordId, transaction, cancellationToken)
                    .ConfigureAwait(false);
                continue;
            }

            if (!string.Equals(parts.SourceEntityCode, entity.EntityCode, StringComparison.Ordinal)
                || string.IsNullOrWhiteSpace(parts.TargetFieldId))
            {
                continue;
            }

            var targetEntity = string.Equals(parts.TargetEntityCode, entity.EntityCode, StringComparison.Ordinal)
                ? entity
                : await _identityResolver
                    .ResolvePublishedEntityAsync(entity.ApplicationCode, parts.TargetEntityCode, version: null, cancellationToken)
                    .ConfigureAwait(false);
            var referencingRecords = await _recordRepository
                .ListActiveByReferenceAsync(
                    entity.ApplicationDbId,
                    targetEntity.EntityDbId,
                    parts.TargetFieldId,
                    recordId,
                    transaction,
                    cancellationToken)
                .ConfigureAwait(false);
            if (referencingRecords.Count == 0)
            {
                continue;
            }

            switch (parts.DeletePolicy)
            {
                case RestrictPolicy:
                    throw DeleteRestricted(
                        $"Record '{recordId}' cannot be deleted because {referencingRecords.Count} '{targetEntity.EntityCode}' record(s) reference it through relationship '{relationshipRecord.DefinitionId}'.");

                case CascadePolicy:
                case SoftDeletePolicy:
                    foreach (var child in referencingRecords)
                    {
                        var deleted = await _recordRepository.SoftDeleteAsync(
                            new RecordIdentity(entity.ApplicationDbId, targetEntity.EntityDbId, child.Id),
                            child.Version,
                            context.PrincipalId,
                            now,
                            transaction,
                            cancellationToken).ConfigureAwait(false);
                        if (!deleted)
                        {
                            throw BusinessDataException.Conflict(
                                BusinessDataErrorCodes.RecordVersionConflict,
                                $"Referencing record '{child.Id}' was modified concurrently.");
                        }
                    }

                    break;

                case SetNullPolicy:
                    var targetField = EntityFieldSchemaReader.Read(targetEntity.EntityRecord)
                        .FirstOrDefault(field => string.Equals(field.FieldId, parts.TargetFieldId, StringComparison.Ordinal));
                    if (targetField is null || !targetField.Nullable)
                    {
                        throw DeleteRestricted(
                            $"Relationship '{relationshipRecord.DefinitionId}' uses delete_policy 'set_null' but field '{parts.TargetFieldId}' on entity '{targetEntity.EntityCode}' is not nullable.");
                    }

                    foreach (var child in referencingRecords)
                    {
                        var updatedChild = child with
                        {
                            Data = SetFieldToNull(child.Data, parts.TargetFieldId),
                            Version = child.Version + 1,
                            ModifiedBy = context.PrincipalId,
                            ModifiedAt = now
                        };
                        var updated = await _recordRepository.UpdateAsync(updatedChild, child.Version, transaction, cancellationToken)
                            .ConfigureAwait(false);
                        if (!updated)
                        {
                            throw BusinessDataException.Conflict(
                                BusinessDataErrorCodes.RecordVersionConflict,
                                $"Referencing record '{child.Id}' was modified concurrently.");
                        }
                    }

                    break;

                default:
                    throw DeleteRestricted(
                        $"Relationship '{relationshipRecord.DefinitionId}' declares unsupported delete_policy '{parts.DeletePolicy}'.");
            }
        }
    }

    private async Task ApplyManyToManyDeletePolicyAsync(
        ResolvedEntityDefinition entity,
        ResolvedRelationshipDefinition relationship,
        Guid recordId,
        IBusinessTransaction transaction,
        CancellationToken cancellationToken)
    {
        var isSource = string.Equals(relationship.SourceEntityCode, entity.EntityCode, StringComparison.Ordinal);
        var isTarget = string.Equals(relationship.TargetEntityCode, entity.EntityCode, StringComparison.Ordinal);
        if (!isSource && !isTarget)
        {
            return;
        }

        var relations = new List<RecordRelationResult>();
        var seenIds = new HashSet<Guid>();
        var sourceRelations = await _relationRepository
            .ListBySourceAsync(entity.ApplicationDbId, relationship.RelationshipDbId, recordId, transaction, cancellationToken)
            .ConfigureAwait(false);
        foreach (var relation in sourceRelations)
        {
            if (seenIds.Add(relation.Id))
            {
                relations.Add(relation);
            }
        }

        var targetRelations = await _relationRepository
            .ListByTargetAsync(entity.ApplicationDbId, relationship.RelationshipDbId, recordId, transaction, cancellationToken)
            .ConfigureAwait(false);
        foreach (var relation in targetRelations)
        {
            if (seenIds.Add(relation.Id))
            {
                relations.Add(relation);
            }
        }

        if (relations.Count == 0)
        {
            return;
        }

        if (string.Equals(relationship.DeletePolicy, CascadePolicy, StringComparison.Ordinal)
            || string.Equals(relationship.DeletePolicy, SoftDeletePolicy, StringComparison.Ordinal))
        {
            foreach (var relation in relations)
            {
                await _relationRepository.DeleteAsync(
                    entity.ApplicationDbId,
                    relationship.RelationshipDbId,
                    relation.SourceRecordId,
                    relation.TargetRecordId,
                    transaction,
                    cancellationToken).ConfigureAwait(false);
            }

            return;
        }

        throw DeleteRestricted(
            $"Record '{recordId}' cannot be deleted because relationship '{relationship.RelationshipCode}' still has {relations.Count} many-to-many relation(s).");
    }

    private async Task<(ResolvedEntityDefinition Entity, StorageMapping Mapping)> ResolveEntityWithMappingAsync(
        string applicationCode,
        string entityCode,
        IBusinessExecutionContext context,
        CancellationToken cancellationToken)
    {
        var entity = await _identityResolver
            .ResolvePublishedEntityAsync(applicationCode, entityCode, version: null, cancellationToken)
            .ConfigureAwait(false);
        var mapping = await _mappingResolver
            .ResolveOrCompileAsync(entity, context, cancellationToken)
            .ConfigureAwait(false);
        return (entity, mapping);
    }

    private async Task<ResolvedRelationshipDefinition> ResolveManyToManyRelationshipAsync(
        string applicationCode,
        string relationshipCode,
        CancellationToken cancellationToken)
    {
        var relationship = await _identityResolver
            .ResolvePublishedRelationshipAsync(applicationCode, relationshipCode, cancellationToken)
            .ConfigureAwait(false);
        if (!string.Equals(relationship.RelationshipType, ManyToMany, StringComparison.Ordinal))
        {
            throw BusinessDataException.Unprocessable(
                BusinessDataErrorCodes.RelationshipCardinalityViolation,
                $"Relationship '{relationshipCode}' has type '{relationship.RelationshipType}'; record relations are only supported for many_to_many relationships.");
        }

        return relationship;
    }

    private async Task<BusinessRecordEntity> RequireSourceRecordAsync(
        ResolvedRelationshipDefinition relationship,
        Guid recordId,
        CancellationToken cancellationToken,
        IBusinessDataTransactionScope? transaction = null)
    {
        var record = await _recordRepository.GetAsync(
            new RecordIdentity(relationship.ApplicationDbId, relationship.SourceEntityDbId, recordId),
            includeDeleted: false,
            transaction,
            cancellationToken: cancellationToken).ConfigureAwait(false);
        if (record is null || record.DeletedAt is not null)
        {
            throw BusinessDataException.NotFound(
                BusinessDataErrorCodes.RecordNotFound,
                $"Source record '{recordId}' was not found for entity '{relationship.SourceEntityCode}'.");
        }

        if (record.ApplicationId != relationship.ApplicationDbId)
        {
            throw BusinessDataException.Unprocessable(
                BusinessDataErrorCodes.RecordApplicationMismatch,
                $"Source record '{recordId}' does not belong to application '{relationship.ApplicationCode}'.");
        }

        if (record.EntityId != relationship.SourceEntityDbId)
        {
            throw BusinessDataException.Unprocessable(
                BusinessDataErrorCodes.RecordEntityMismatch,
                $"Source record '{recordId}' does not belong to entity '{relationship.SourceEntityCode}'.");
        }

        return record;
    }

    private async Task<BusinessRecordEntity> RequireTargetRecordAsync(
        ResolvedRelationshipDefinition relationship,
        Guid recordId,
        CancellationToken cancellationToken,
        IBusinessDataTransactionScope? transaction = null)
    {
        var record = await _recordRepository.GetAsync(
            new RecordIdentity(relationship.ApplicationDbId, relationship.TargetEntityDbId, recordId),
            includeDeleted: false,
            transaction,
            cancellationToken: cancellationToken).ConfigureAwait(false);
        if (record is null || record.DeletedAt is not null)
        {
            throw BusinessDataException.NotFound(
                BusinessDataErrorCodes.ReferenceTargetNotFound,
                $"Target record '{recordId}' was not found for entity '{relationship.TargetEntityCode}'.");
        }

        if (record.ApplicationId != relationship.ApplicationDbId)
        {
            throw BusinessDataException.Unprocessable(
                BusinessDataErrorCodes.ReferenceTargetApplicationMismatch,
                $"Target record '{recordId}' does not belong to application '{relationship.ApplicationCode}'.");
        }

        if (record.EntityId != relationship.TargetEntityDbId)
        {
            throw BusinessDataException.Unprocessable(
                BusinessDataErrorCodes.ReferenceTargetEntityMismatch,
                $"Target record '{recordId}' does not belong to entity '{relationship.TargetEntityCode}'.");
        }

        return record;
    }

    private async Task ValidateReferencesAsync(
        ResolvedEntityDefinition entity,
        JsonElement data,
        IBusinessDataTransactionScope? transaction,
        IReadOnlySet<(string FieldId, Guid RecordId)>? prevalidated,
        CancellationToken cancellationToken)
    {
        if (data.ValueKind != JsonValueKind.Object)
        {
            return;
        }

        foreach (var field in EntityFieldSchemaReader.Read(entity.EntityRecord))
        {
            if (!string.Equals(field.LogicalType, ReferenceTypeId, StringComparison.Ordinal))
            {
                continue;
            }

            if (!data.TryGetProperty(field.FieldId, out var value) || value.ValueKind == JsonValueKind.Null)
            {
                continue;
            }

            if (value.ValueKind != JsonValueKind.String)
            {
                throw ReferenceError(
                    BusinessDataErrorCodes.ReferenceInvalid,
                    entity.EntityCode,
                    field.FieldId,
                    $"Reference field '{field.FieldId}' must be a UUID string.");
            }

            var text = value.GetString();
            if (text is null || !Guid.TryParse(text, out var targetRecordId))
            {
                throw ReferenceError(
                    BusinessDataErrorCodes.ReferenceInvalid,
                    entity.EntityCode,
                    field.FieldId,
                    $"Reference field '{field.FieldId}' value is not a valid UUID.");
            }

            if (prevalidated is not null && prevalidated.Contains((field.FieldId, targetRecordId)))
            {
                continue;
            }

            var targetEntityCode = ReadTargetEntityId(field);
            if (string.IsNullOrWhiteSpace(targetEntityCode))
            {
                throw ReferenceError(
                    BusinessDataErrorCodes.ReferenceInvalid,
                    entity.EntityCode,
                    field.FieldId,
                    $"Reference field '{field.FieldId}' does not declare type_config.target_entity_id.");
            }

            var targetEntity = await _identityResolver
                .ResolvePublishedEntityAsync(entity.ApplicationCode, targetEntityCode, version: null, cancellationToken)
                .ConfigureAwait(false);
            var targetRecord = await _recordRepository.GetAsync(
                new RecordIdentity(entity.ApplicationDbId, targetEntity.EntityDbId, targetRecordId),
                includeDeleted: false,
                transaction: transaction,
                cancellationToken: cancellationToken).ConfigureAwait(false);
            if (targetRecord is null || targetRecord.DeletedAt is not null)
            {
                throw ReferenceError(
                    BusinessDataErrorCodes.ReferenceTargetNotFound,
                    entity.EntityCode,
                    field.FieldId,
                    $"Reference field '{field.FieldId}' points to record '{targetRecordId}' which was not found in entity '{targetEntity.EntityCode}'.");
            }

            if (targetRecord.ApplicationId != entity.ApplicationDbId)
            {
                throw ReferenceError(
                    BusinessDataErrorCodes.ReferenceTargetApplicationMismatch,
                    entity.EntityCode,
                    field.FieldId,
                    $"Reference field '{field.FieldId}' points to a record that belongs to another application.");
            }

            if (targetRecord.EntityId != targetEntity.EntityDbId)
            {
                throw ReferenceError(
                    BusinessDataErrorCodes.ReferenceTargetEntityMismatch,
                    entity.EntityCode,
                    field.FieldId,
                    $"Reference field '{field.FieldId}' points to a record that belongs to another entity.");
            }
        }
    }

    private static string? ReadTargetEntityId(EntityFieldSchema field)
    {
        if (field.TypeConfig is not { } config || config.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        return config.TryGetProperty(TargetEntityIdProperty, out var property) && property.ValueKind == JsonValueKind.String
            ? property.GetString()
            : null;
    }

    private static void EnsureCommandEntity(
        string applicationCode,
        string entityCode,
        ResolvedEntityDefinition entity)
    {
        if (!string.Equals(applicationCode, entity.ApplicationCode, StringComparison.Ordinal))
        {
            throw BusinessDataException.Unprocessable(
                BusinessDataErrorCodes.RecordApplicationMismatch,
                "The resolved entity does not belong to the requested application.");
        }

        if (!string.Equals(entityCode, entity.EntityCode, StringComparison.Ordinal))
        {
            throw BusinessDataException.Unprocessable(
                BusinessDataErrorCodes.RecordEntityMismatch,
                "The resolved entity does not match the requested entity.");
        }
    }

    private static void EnsureCommandRelationship(
        string applicationCode,
        string relationshipCode,
        ResolvedRelationshipDefinition relationship)
    {
        if (!string.Equals(applicationCode, relationship.ApplicationCode, StringComparison.Ordinal)
            || !string.Equals(relationshipCode, relationship.RelationshipCode, StringComparison.Ordinal))
        {
            throw BusinessDataException.Unprocessable(
                BusinessDataErrorCodes.RelationshipCardinalityViolation,
                "The resolved relationship does not match the requested application and relationship.");
        }

        if (!string.Equals(relationship.RelationshipType, ManyToMany, StringComparison.Ordinal))
        {
            throw BusinessDataException.Unprocessable(
                BusinessDataErrorCodes.RelationshipCardinalityViolation,
                $"Relationship '{relationship.RelationshipCode}' is not many_to_many.");
        }
    }

    private static void ValidateContext(IBusinessExecutionContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (context.PrincipalId == Guid.Empty)
        {
            throw new BusinessDataException(
                BusinessDataErrorCodes.Unauthorized,
                "Execution context principal is required.",
                httpStatusCode: 401);
        }
    }

    private static BusinessDataException ValidationFailed(IReadOnlyList<Diagnostic> diagnostics)
    {
        var errors = diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error).ToList();
        if (errors.Count == 0)
        {
            errors = diagnostics.ToList();
        }

        var code = errors.Count > 0 ? errors[0].Code : BusinessDataErrorCodes.FieldValueInvalid;
        var message = errors.Count > 0 ? errors[0].Message : "Business data failed validation.";
        return BusinessDataException.Unprocessable(code, message, errors);
    }

    private static BusinessDataException ReferenceError(string code, string entityCode, string fieldId, string message) =>
        BusinessDataException.Unprocessable(
            code,
            message,
            [new Diagnostic(code, DiagnosticSeverity.Error, entityCode, $"data.{fieldId}", message)]);

    private static BusinessDataException RecordNotFound(string entityCode, Guid recordId) =>
        BusinessDataException.NotFound(
            BusinessDataErrorCodes.RecordNotFound,
            $"Record '{recordId}' was not found for entity '{entityCode}'.");

    private static BusinessDataException VersionConflict(Guid recordId, long currentVersion, long expectedVersion) =>
        BusinessDataException.Conflict(
            BusinessDataErrorCodes.RecordVersionConflict,
            $"Record '{recordId}' is at version {currentVersion} but expected version {expectedVersion}.");

    private static BusinessDataException DeleteRestricted(string message) =>
        BusinessDataException.Conflict(BusinessDataErrorCodes.RecordDeleteRestricted, message);

    private static IReadOnlyList<Diagnostic> PrefixDiagnostics(IReadOnlyList<Diagnostic> diagnostics, string prefix)
    {
        var prefixed = new List<Diagnostic>(diagnostics.Count);
        foreach (var diagnostic in diagnostics)
        {
            var path = string.IsNullOrEmpty(diagnostic.Path) ? prefix : $"{prefix}.{diagnostic.Path}";
            prefixed.Add(diagnostic with { Path = path });
        }

        return prefixed;
    }

    private static JsonElement InjectField(JsonElement data, string fieldId, Guid value)
    {
        var node = JsonNode.Parse(data.GetRawText())!.AsObject();
        node[fieldId] = value.ToString("D");
        return JsonSerializer.SerializeToElement(node);
    }

    private static JsonElement SetFieldToNull(JsonElement data, string fieldId)
    {
        var node = data.ValueKind == JsonValueKind.Object
            ? JsonNode.Parse(data.GetRawText())!.AsObject()
            : new JsonObject();
        node[fieldId] = null;
        return JsonSerializer.SerializeToElement(node);
    }

    private static JsonElement MergePatch(JsonElement existing, JsonElement patch)
    {
        var merged = new JsonObject();
        if (existing.ValueKind == JsonValueKind.Object)
        {
            foreach (var property in existing.EnumerateObject())
            {
                merged[property.Name] = JsonNode.Parse(property.Value.GetRawText());
            }
        }

        if (patch.ValueKind == JsonValueKind.Object)
        {
            foreach (var property in patch.EnumerateObject())
            {
                merged[property.Name] = property.Value.ValueKind == JsonValueKind.Null
                    ? null
                    : JsonNode.Parse(property.Value.GetRawText());
            }
        }

        return JsonSerializer.SerializeToElement(merged);
    }

    private static JsonElement NormalizeReferenceValues(StoredDefinitionRecord entityDefinition, JsonElement data)
    {
        if (data.ValueKind != JsonValueKind.Object)
        {
            return data;
        }

        var referenceFieldIds = EntityFieldSchemaReader.Read(entityDefinition)
            .Where(field => string.Equals(field.LogicalType, ReferenceTypeId, StringComparison.Ordinal))
            .Select(field => field.FieldId)
            .ToHashSet(StringComparer.Ordinal);
        if (referenceFieldIds.Count == 0)
        {
            return data;
        }

        JsonObject? node = null;
        foreach (var fieldId in referenceFieldIds)
        {
            if (!data.TryGetProperty(fieldId, out var value) || value.ValueKind != JsonValueKind.String)
            {
                continue;
            }

            var text = value.GetString();
            if (text is null || !Guid.TryParse(text, out var guid))
            {
                continue;
            }

            var canonical = guid.ToString("D");
            if (string.Equals(text, canonical, StringComparison.Ordinal))
            {
                continue;
            }

            node ??= JsonNode.Parse(data.GetRawText())!.AsObject();
            node[fieldId] = canonical;
        }

        return node is null ? data : JsonSerializer.SerializeToElement(node);
    }

    private static BusinessRecordResult ToResult(
        string entityCode,
        BusinessRecordEntity record,
        IReadOnlyDictionary<string, IReadOnlyList<BusinessRecordResult>>? children = null) =>
        new(
            Id: record.Id,
            ApplicationId: record.ApplicationId,
            EntityId: record.EntityId,
            EntityCode: entityCode,
            Version: record.Version,
            Data: record.Data,
            System: new RecordSystemMetadata(
                OwnerDepartmentId: record.OwnerDepartmentId,
                OwnerUserId: record.OwnerUserId,
                CreatedBy: record.CreatedBy,
                CreatedAt: record.CreatedAt,
                ModifiedBy: record.ModifiedBy,
                ModifiedAt: record.ModifiedAt,
                DefinitionVersion: record.DefinitionVersion,
                MappingVersion: record.MappingVersion),
            Children: children);

    private sealed record ChildGroup(string RelationshipCode, string EntityCode, List<BusinessRecordEntity> Records);
}
