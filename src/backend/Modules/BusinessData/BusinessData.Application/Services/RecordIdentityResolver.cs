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
        var entityRecord = await ResolvePublishedEntityRecordAsync(
            applicationCode,
            entityCode,
            version,
            cancellationToken).ConfigureAwait(false);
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
            .GetLatestPublishedAsync(applicationCode, DefinitionContractConstants.TypeRelationship, relationshipCode, cancellationToken)
            .ConfigureAwait(false);
        if (relationship is null)
        {
            throw BusinessDataException.NotFound(
                BusinessDataErrorCodes.RelationshipNotFound,
                $"Relationship definition '{relationshipCode}' was not found or has no published version in application '{applicationCode}'.");
        }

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
        if (application is null
            || !string.Equals(application.Status, "active", StringComparison.Ordinal))
        {
            // Archived applications are unavailable to every published runtime consumer.
            // Return the same not-found shape as an unknown application to avoid exposing
            // application lifecycle state through runtime definition resolution.
            throw BusinessDataException.NotFound(
                BusinessDataErrorCodes.ApplicationNotFound,
                $"Application '{applicationCode}' was not found.");
        }

        return application;
    }

    private async Task<StoredDefinitionRecord> ResolvePublishedEntityRecordAsync(
        string applicationCode,
        string entityCode,
        int? version,
        CancellationToken cancellationToken)
    {
        if (version.HasValue)
        {
            var published = await _definitions
                .GetPublishedAsync(applicationCode, DefinitionContractConstants.TypeEntity, entityCode, version.Value, cancellationToken)
                .ConfigureAwait(false);
            if (published is not null)
            {
                return published;
            }

            var requested = await _definitions
                .GetAsync(applicationCode, DefinitionContractConstants.TypeEntity, entityCode, version.Value, cancellationToken)
                .ConfigureAwait(false);
            if (requested is null)
            {
                throw BusinessDataException.NotFound(
                    BusinessDataErrorCodes.EntityDefinitionNotFound,
                    $"Entity definition '{entityCode}' version {version.Value} was not found in application '{applicationCode}'.");
            }

            EnsurePublished(requested, entityCode);
            return requested;
        }

        var latestPublished = await _definitions
            .GetLatestPublishedAsync(applicationCode, DefinitionContractConstants.TypeEntity, entityCode, cancellationToken)
            .ConfigureAwait(false);
        if (latestPublished is null)
        {
            throw BusinessDataException.NotFound(
                BusinessDataErrorCodes.EntityDefinitionNotFound,
                $"Entity definition '{entityCode}' has no published version in application '{applicationCode}'.");
        }

        return latestPublished;
    }

    private async Task<StoredDefinitionRecord> GetPublishedEntityRecordAsync(
        ApplicationRecord application,
        string entityCode,
        CancellationToken cancellationToken)
    {
        var entityRecord = await _definitions
            .GetLatestPublishedAsync(application.ApplicationCode, DefinitionContractConstants.TypeEntity, entityCode, cancellationToken)
            .ConfigureAwait(false);
        if (entityRecord is null)
        {
            throw BusinessDataException.NotFound(
                BusinessDataErrorCodes.EntityDefinitionNotFound,
                $"Entity definition '{entityCode}' has no published version in application '{application.ApplicationCode}'.");
        }

        return entityRecord;
    }

    private async Task<IReadOnlyList<StoredDefinitionRecord>> ListPublishedRelationshipsAsync(
        string applicationCode,
        CancellationToken cancellationToken) =>
        await _definitions
            .ListLatestPublishedAsync(applicationCode, DefinitionContractConstants.TypeRelationship, cancellationToken)
            .ConfigureAwait(false);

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
