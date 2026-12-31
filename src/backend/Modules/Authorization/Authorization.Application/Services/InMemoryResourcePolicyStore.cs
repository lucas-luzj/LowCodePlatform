using LowCodePlatform.Authorization.Application.Abstractions;
using LowCodePlatform.Authorization.Contracts;
using LowCodePlatform.Authorization.Domain;

namespace LowCodePlatform.Authorization.Application.Services;

/// <summary>
/// Thread-safe in-memory implementation of <see cref="IResourcePolicyStore"/> for unit tests.
/// Enforces strict validation, unique policy keys, optimistic revision concurrency, and soft revocation.
/// </summary>
public sealed class InMemoryResourcePolicyStore : IResourcePolicyStore
{
    private readonly object _gate = new();
    private readonly Dictionary<Guid, ResourcePolicy> _policies = [];
    private readonly Dictionary<Guid, long> _revisions = [];

    public Task<long> GetPolicyRevisionAsync(
        Guid applicationId,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        lock (_gate)
        {
            return Task.FromResult(_revisions.GetValueOrDefault(applicationId, 0L));
        }
    }

    public Task<(long Revision, IReadOnlyList<ResourcePolicy> Policies)> ListActivePoliciesAsync(
        Guid applicationId,
        string resourceType,
        string resourceId,
        string action,
        IReadOnlyCollection<string> roleCodes,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(roleCodes);

        var roleSet = new HashSet<string>(
            roleCodes.Where(r => !string.IsNullOrWhiteSpace(r)),
            StringComparer.Ordinal);

        lock (_gate)
        {
            var revision = _revisions.GetValueOrDefault(applicationId, 0L);
            if (roleSet.Count == 0)
            {
                return Task.FromResult<(long, IReadOnlyList<ResourcePolicy>)>((revision, []));
            }

            var matched = _policies.Values
                .Where(p => p.ApplicationId == applicationId
                    && string.Equals(p.Status, AuthorizationContractConstants.PolicyStatusActive, StringComparison.Ordinal)
                    && string.Equals(p.SubjectType, AuthorizationContractConstants.SubjectTypeRole, StringComparison.Ordinal)
                    && string.Equals(p.ResourceType, resourceType, StringComparison.Ordinal)
                    && string.Equals(p.ResourceId, resourceId, StringComparison.Ordinal)
                    && string.Equals(p.Action, action, StringComparison.Ordinal)
                    && roleSet.Contains(p.SubjectId))
                .OrderBy(p => p.CreatedAt)
                .ThenBy(p => p.Id)
                .ToArray();

            return Task.FromResult<(long, IReadOnlyList<ResourcePolicy>)>((revision, matched));
        }
    }

    public Task<ResourcePolicyListResult> ListPoliciesByApplicationAsync(
        Guid applicationId,
        string? resourceType = null,
        string? resourceId = null,
        string? status = null,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        lock (_gate)
        {
            var revision = _revisions.GetValueOrDefault(applicationId, 0L);
            var policies = _policies.Values
                .Where(p => p.ApplicationId == applicationId
                    && (resourceType is null || string.Equals(p.ResourceType, resourceType, StringComparison.Ordinal))
                    && (resourceId is null || string.Equals(p.ResourceId, resourceId, StringComparison.Ordinal))
                    && (status is null || string.Equals(p.Status, status, StringComparison.Ordinal)))
                .OrderBy(p => p.CreatedAt)
                .ThenBy(p => p.Id)
                .ToArray();

            return Task.FromResult(new ResourcePolicyListResult(applicationId, revision, policies));
        }
    }

    public Task<ResourcePolicy?> GetByIdAsync(
        Guid applicationId,
        Guid policyId,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        lock (_gate)
        {
            if (_policies.TryGetValue(policyId, out var policy) && policy.ApplicationId == applicationId)
            {
                return Task.FromResult<ResourcePolicy?>(policy);
            }

            return Task.FromResult<ResourcePolicy?>(null);
        }
    }

    public Task<ResourcePolicyMutationResult> CreatePolicyAsync(
        CreateResourcePolicyCommand command,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        cancellationToken.ThrowIfCancellationRequested();

        if (command.ExpectedRevision < 0)
        {
            throw AuthorizationException.PolicyInvalid("ExpectedRevision must be non-negative.");
        }

        if (!ResourceAuthorizationRegistry.ValidatePolicyFields(
                command.ApplicationId,
                command.ResourceType,
                command.ResourceId,
                command.Action,
                command.Effect,
                command.SubjectType,
                command.SubjectId,
                command.DepartmentScope,
                command.DepartmentId,
                AuthorizationContractConstants.PolicyStatusActive,
                out var errorMessage))
        {
            throw AuthorizationException.PolicyInvalid(errorMessage ?? "Invalid resource policy.");
        }

        lock (_gate)
        {
            var currentRevision = _revisions.GetValueOrDefault(command.ApplicationId, 0L);
            EnsureExpectedRevision(command.ExpectedRevision, currentRevision);

            if (HasDuplicateKey(
                    excludePolicyId: null,
                    command.ApplicationId,
                    command.ResourceType,
                    command.ResourceId,
                    command.Action,
                    command.Effect,
                    command.SubjectType,
                    command.SubjectId,
                    command.DepartmentScope,
                    command.DepartmentId))
            {
                throw AuthorizationException.PolicyConflict("A resource policy with the same key already exists.");
            }

            var now = DateTimeOffset.UtcNow;
            var policy = new ResourcePolicy(
                Id: Guid.NewGuid(),
                ApplicationId: command.ApplicationId,
                ResourceType: command.ResourceType,
                ResourceId: command.ResourceId,
                Action: command.Action,
                Effect: command.Effect,
                SubjectType: command.SubjectType,
                SubjectId: command.SubjectId,
                DepartmentScope: command.DepartmentScope,
                DepartmentId: command.DepartmentId,
                Status: AuthorizationContractConstants.PolicyStatusActive,
                CreatedAt: now,
                CreatedBy: command.ActorId,
                UpdatedAt: now,
                UpdatedBy: command.ActorId);

            var nextRevision = currentRevision + 1;
            _policies[policy.Id] = policy;
            _revisions[command.ApplicationId] = nextRevision;

            return Task.FromResult(new ResourcePolicyMutationResult(policy, nextRevision));
        }
    }

    public Task<ResourcePolicyMutationResult> UpdatePolicyAsync(
        UpdateResourcePolicyCommand command,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        cancellationToken.ThrowIfCancellationRequested();

        if (command.ExpectedRevision < 0)
        {
            throw AuthorizationException.PolicyInvalid("ExpectedRevision must be non-negative.");
        }

        lock (_gate)
        {
            if (!_policies.TryGetValue(command.PolicyId, out var existing)
                || existing.ApplicationId != command.ApplicationId)
            {
                throw AuthorizationException.PolicyNotFound(
                    $"Resource policy '{command.PolicyId}' was not found in application '{command.ApplicationId}'.");
            }

            if (!ResourceAuthorizationRegistry.ValidatePolicyFields(
                    existing.ApplicationId,
                    existing.ResourceType,
                    existing.ResourceId,
                    existing.Action,
                    command.Effect,
                    existing.SubjectType,
                    existing.SubjectId,
                    command.DepartmentScope,
                    command.DepartmentId,
                    command.Status,
                    out var errorMessage))
            {
                throw AuthorizationException.PolicyInvalid(errorMessage ?? "Invalid resource policy update.");
            }

            var currentRevision = _revisions.GetValueOrDefault(command.ApplicationId, 0L);
            EnsureExpectedRevision(command.ExpectedRevision, currentRevision);

            if (HasDuplicateKey(
                    excludePolicyId: existing.Id,
                    existing.ApplicationId,
                    existing.ResourceType,
                    existing.ResourceId,
                    existing.Action,
                    command.Effect,
                    existing.SubjectType,
                    existing.SubjectId,
                    command.DepartmentScope,
                    command.DepartmentId))
            {
                throw AuthorizationException.PolicyConflict("A resource policy with the same key already exists.");
            }

            var updated = existing with
            {
                Effect = command.Effect,
                DepartmentScope = command.DepartmentScope,
                DepartmentId = command.DepartmentId,
                Status = command.Status,
                UpdatedAt = DateTimeOffset.UtcNow,
                UpdatedBy = command.ActorId
            };

            var nextRevision = currentRevision + 1;
            _policies[updated.Id] = updated;
            _revisions[command.ApplicationId] = nextRevision;

            return Task.FromResult(new ResourcePolicyMutationResult(updated, nextRevision));
        }
    }

    public Task<ResourcePolicyMutationResult> RevokePolicyAsync(
        RevokeResourcePolicyCommand command,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        cancellationToken.ThrowIfCancellationRequested();

        if (command.ExpectedRevision < 0)
        {
            throw AuthorizationException.PolicyInvalid("ExpectedRevision must be non-negative.");
        }

        lock (_gate)
        {
            if (!_policies.TryGetValue(command.PolicyId, out var existing)
                || existing.ApplicationId != command.ApplicationId)
            {
                throw AuthorizationException.PolicyNotFound(
                    $"Resource policy '{command.PolicyId}' was not found in application '{command.ApplicationId}'.");
            }

            var currentRevision = _revisions.GetValueOrDefault(command.ApplicationId, 0L);
            EnsureExpectedRevision(command.ExpectedRevision, currentRevision);

            var revoked = existing with
            {
                Status = AuthorizationContractConstants.PolicyStatusRevoked,
                UpdatedAt = DateTimeOffset.UtcNow,
                UpdatedBy = command.ActorId
            };

            var nextRevision = currentRevision + 1;
            _policies[revoked.Id] = revoked;
            _revisions[command.ApplicationId] = nextRevision;

            return Task.FromResult(new ResourcePolicyMutationResult(revoked, nextRevision));
        }
    }

    private static void EnsureExpectedRevision(long expectedRevision, long currentRevision)
    {
        if (expectedRevision < 0)
        {
            throw AuthorizationException.PolicyInvalid("ExpectedRevision must be non-negative.");
        }

        if (expectedRevision != currentRevision)
        {
            throw AuthorizationException.PolicyConflict(
                $"Policy revision mismatch: expected {expectedRevision}, actual {currentRevision}.");
        }
    }

    private bool HasDuplicateKey(
        Guid? excludePolicyId,
        Guid applicationId,
        string resourceType,
        string resourceId,
        string action,
        string effect,
        string subjectType,
        string subjectId,
        string departmentScope,
        Guid? departmentId)
    {
        return _policies.Values.Any(p =>
            (excludePolicyId is null || p.Id != excludePolicyId.Value)
            && p.ApplicationId == applicationId
            && string.Equals(p.ResourceType, resourceType, StringComparison.Ordinal)
            && string.Equals(p.ResourceId, resourceId, StringComparison.Ordinal)
            && string.Equals(p.Action, action, StringComparison.Ordinal)
            && string.Equals(p.Effect, effect, StringComparison.Ordinal)
            && string.Equals(p.SubjectType, subjectType, StringComparison.Ordinal)
            && string.Equals(p.SubjectId, subjectId, StringComparison.Ordinal)
            && string.Equals(p.DepartmentScope, departmentScope, StringComparison.Ordinal)
            && p.DepartmentId == departmentId);
    }
}
