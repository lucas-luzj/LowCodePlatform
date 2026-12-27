using LowCodePlatform.BusinessData.Application.Abstractions;
using LowCodePlatform.BusinessData.Contracts;
using LowCodePlatform.Definition.Application.Abstractions;
using LowCodePlatform.Definition.Contracts;

namespace LowCodePlatform.BusinessData.Application.Services;

/// <summary>
/// Resolves application/entity/relationship codes into the stable database UUIDs owned by the
/// A-1 Definition module. Only <c>published</c> definitions are accepted by the runtime.
/// </summary>
public sealed class RecordIdentityResolver : IRecordIdentityResolver
{
    private readonly IApplicationRepository _applications;
    private readonly IDefinitionRepository _definitions;
    private readonly IDefinitionIdentityLookup? _identityLookup;

    public RecordIdentityResolver(
        IApplicationRepository applications,
        IDefinitionRepository definitions,
        IDefinitionIdentityLookup? identityLookup = null)
    {
        _applications = applications ?? throw new ArgumentNullException(nameof(applications));
        _definitions = definitions ?? throw new ArgumentNullException(nameof(definitions));
        _identityLookup = identityLookup;
    }

    public async Task<ResolvedEntityDefinition> ResolvePublishedEntityAsync(
        string applicationCode,
        string entityCode,
        int? version = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(applicationCode);
        ArgumentException.ThrowIfNullOrWhiteSpace(entityCode);

        var application = await GetApplicationAsync(applicationCode, cancellationToken).ConfigureAwait(false);
        var entityRecord = await _definitions
            .GetAsync(applicationCode, DefinitionContractConstants.TypeEntity, entityCode, version, cancellationToken)
            .ConfigureAwait(false);
        if (entityRecord is null)
        {
            throw BusinessDataException.NotFound(
                BusinessDataErrorCodes.EntityDefinitionNotFound,
                $"Entity definition '{entityCode}' was not found in application '{applicationCode}'.");
        }

        EnsurePublished(entityRecord, entityCode);
        var entityDbId = await ResolveDefinitionMasterIdAsync(
            applicationCode,
            DefinitionContractConstants.TypeEntity,
            entityCode,
            entityRecord,
            cancellationToken).ConfigureAwait(false);

        var publishedRelationships = await ListPublishedRelationshipsAsync(applicationCode, cancellationToken)
            .ConfigureAwait(false);
        var involvingRelationships = new List<StoredDefinitionRecord>();
        foreach (var relationship in publishedRelationships)
        {
            var parts = RelationshipDefinitionParser.TryParse(relationship);
            if (parts is null)
            {
                continue;
            }

            if (string.Equals(parts.SourceEntityCode, entityCode, StringComparison.Ordinal)
                || string.Equals(parts.TargetEntityCode, entityCode, StringComparison.Ordinal))
            {
                involvingRelationships.Add(relationship);
            }
        }

        return new ResolvedEntityDefinition(
            ApplicationDbId: application.Id,
            ApplicationCode: application.ApplicationCode,
            EntityDbId: entityDbId,
            EntityCode: entityRecord.DefinitionId,
            DefinitionVersion: entityRecord.Version,
            Status: entityRecord.Status,
            EntityRecord: entityRecord,
            Relationships: involvingRelationships);
    }

    public async Task<ResolvedRelationshipDefinition> ResolvePublishedRelationshipAsync(
        string applicationCode,
        string relationshipCode,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(applicationCode);
        ArgumentException.ThrowIfNullOrWhiteSpace(relationshipCode);

        var application = await GetApplicationAsync(applicationCode, cancellationToken).ConfigureAwait(false);
        var relationship = await _definitions
            .GetAsync(applicationCode, DefinitionContractConstants.TypeRelationship, relationshipCode, version: null, cancellationToken)
            .ConfigureAwait(false);
        if (relationship is null)
        {
            throw BusinessDataException.NotFound(
                BusinessDataErrorCodes.RelationshipNotFound,
                $"Relationship definition '{relationshipCode}' was not found in application '{applicationCode}'.");
        }

        EnsurePublished(relationship, relationshipCode);

        var parts = RelationshipDefinitionParser.TryParse(relationship);
        if (parts is null)
        {
            throw BusinessDataException.Unprocessable(
                BusinessDataErrorCodes.RelationshipCardinalityViolation,
                $"Relationship definition '{relationshipCode}' is missing relationship_type, source.entity_id or target.entity_id.");
        }

        var sourceEntity = await GetPublishedEntityRecordAsync(application, parts.SourceEntityCode, cancellationToken)
            .ConfigureAwait(false);
        var targetEntity = await GetPublishedEntityRecordAsync(application, parts.TargetEntityCode, cancellationToken)
            .ConfigureAwait(false);
        var relationshipDbId = await ResolveDefinitionMasterIdAsync(
            application.ApplicationCode,
            DefinitionContractConstants.TypeRelationship,
            relationshipCode,
            relationship,
            cancellationToken).ConfigureAwait(false);
        var sourceEntityDbId = await ResolveDefinitionMasterIdAsync(
            application.ApplicationCode,
            DefinitionContractConstants.TypeEntity,
            parts.SourceEntityCode,
            sourceEntity,
            cancellationToken).ConfigureAwait(false);
        var targetEntityDbId = await ResolveDefinitionMasterIdAsync(
            application.ApplicationCode,
            DefinitionContractConstants.TypeEntity,
            parts.TargetEntityCode,
            targetEntity,
            cancellationToken).ConfigureAwait(false);

        return new ResolvedRelationshipDefinition(
            ApplicationDbId: application.Id,
            ApplicationCode: application.ApplicationCode,
            RelationshipDbId: relationshipDbId,
            RelationshipCode: relationship.DefinitionId,
            DefinitionVersion: relationship.Version,
            Status: relationship.Status,
            RelationshipType: parts.RelationshipType,
            SourceEntityCode: parts.SourceEntityCode,
            SourceEntityDbId: sourceEntityDbId,
            TargetEntityCode: parts.TargetEntityCode,
            TargetEntityDbId: targetEntityDbId,
            TargetFieldId: parts.TargetFieldId,
            Ownership: parts.Ownership,
            DeletePolicy: parts.DeletePolicy,
            RelationshipRecord: relationship);
    }

    private async Task<Guid> ResolveDefinitionMasterIdAsync(
        string applicationCode,
        string definitionType,
        string definitionCode,
        StoredDefinitionRecord record,
        CancellationToken cancellationToken)
    {
        if (_identityLookup is not null)
        {
            var masterId = await _identityLookup
                .GetDefinitionMasterIdAsync(applicationCode, definitionType, definitionCode, cancellationToken)
                .ConfigureAwait(false);
            if (masterId.HasValue)
            {
                return masterId.Value;
            }
        }

        return record.Id;
    }

    private async Task<ApplicationRecord> GetApplicationAsync(string applicationCode, CancellationToken cancellationToken)
    {
        var application = await _applications.GetByCodeAsync(applicationCode, cancellationToken).ConfigureAwait(false);
        if (application is null)
        {
            throw BusinessDataException.NotFound(
                BusinessDataErrorCodes.ApplicationNotFound,
                $"Application '{applicationCode}' was not found.");
        }

        return application;
    }

    private async Task<StoredDefinitionRecord> GetPublishedEntityRecordAsync(
        ApplicationRecord application,
        string entityCode,
        CancellationToken cancellationToken)
    {
        var entityRecord = await _definitions
            .GetAsync(application.ApplicationCode, DefinitionContractConstants.TypeEntity, entityCode, version: null, cancellationToken)
            .ConfigureAwait(false);
        if (entityRecord is null)
        {
            throw BusinessDataException.NotFound(
                BusinessDataErrorCodes.EntityDefinitionNotFound,
                $"Entity definition '{entityCode}' was not found in application '{application.ApplicationCode}'.");
        }

        EnsurePublished(entityRecord, entityCode);
        return entityRecord;
    }

    private async Task<IReadOnlyList<StoredDefinitionRecord>> ListPublishedRelationshipsAsync(
        string applicationCode,
        CancellationToken cancellationToken)
    {
        var records = await _definitions
            .ListAsync(applicationCode, DefinitionContractConstants.TypeRelationship, cancellationToken)
            .ConfigureAwait(false);
        var published = new List<StoredDefinitionRecord>();
        foreach (var record in records)
        {
            if (string.Equals(record.Status, DefinitionLifecycleStatus.Published, StringComparison.Ordinal))
            {
                published.Add(record);
            }
        }

        return published;
    }

    private static void EnsurePublished(StoredDefinitionRecord record, string definitionCode)
    {
        if (!string.Equals(record.Status, DefinitionLifecycleStatus.Published, StringComparison.Ordinal))
        {
            throw BusinessDataException.Unprocessable(
                BusinessDataErrorCodes.EntityDefinitionNotPublished,
                $"Definition '{definitionCode}' is in status '{record.Status}' and is not available to the runtime.");
        }
    }
}
