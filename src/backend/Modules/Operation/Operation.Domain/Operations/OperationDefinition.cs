using System.Text.Json;
using LowCodePlatform.Operation.Contracts;
using LowCodePlatform.Operation.Domain.Rules;

namespace LowCodePlatform.Operation.Domain.Operations;

public sealed record OperationConditionDefinition(string PreconditionId, RuleExpression Expression, string? Message);

public sealed record OperationInvariantDefinition(string InvariantId, RuleExpression Expression, string? Message);

public sealed record OperationRuleDefinition(string RuleId, int Version, string Phase, RuleExpression Expression);

public sealed record OperationEffectDefinition(string Type, string FieldId, RuleExpression Value);

public sealed record OperationChildCollectionDefinition(string RelationshipId, string InputField);

public sealed record OperationParentBindingDefinition(string RelationshipId, string InputField);

public sealed record OperationAuthorizationActionDefinition(string Action);

public sealed record OperationChildAuthorizationDefinition(
    string CreateAction,
    string UpdateAction,
    string DeleteAction);

public sealed record OperationAggregateMutationDefinition(
    string RelationshipId,
    string InputField,
    string Operation,
    string? IdField,
    string? ExpectedVersionField,
    OperationParentBindingDefinition? ParentBinding,
    string? DeleteMode,
    string? ItemOperationField);

/// <summary>
/// Validated domain model of an operation definition. Expressions are parsed into the restricted
/// typed AST; runtime execution records are separate and never stored inside this model.
/// </summary>
public sealed record OperationDefinition
{
    public string OperationId { get; init; } = string.Empty;

    public string OperationKind { get; init; } = OperationContractConstants.OperationKindUpdate;

    public string? SchemaVersion { get; init; }

    public IReadOnlyList<string> Capabilities { get; init; } = [];

    public OperationBusinessAction? BusinessAction { get; init; }

    public OperationWorkflowBinding? WorkflowBinding { get; init; }

    public IReadOnlyList<OperationChildCollectionDefinition> ChildCollections { get; init; } = [];

    public IReadOnlyList<OperationAggregateMutationDefinition> AggregateMutations { get; init; } = [];

    public OperationAuthorizationActionDefinition? ParentAuthorization { get; init; }

    public OperationChildAuthorizationDefinition? ChildAuthorization { get; init; }

    public OperationAuthorizationActionDefinition? RelationshipAuthorization { get; init; }

    public OperationParentBindingDefinition? ParentBinding { get; init; }

    public int Version { get; init; }

    public string Name { get; init; } = string.Empty;

    public string? Description { get; init; }

    public OperationTarget Target { get; init; } = new();

    public JsonElement InputSchema { get; init; }

    public JsonElement OutputSchema { get; init; }

    public IReadOnlyList<OperationConditionDefinition> Preconditions { get; init; } = [];

    public OperationAuthorizationPolicy Authorization { get; init; } = new();

    public IReadOnlyList<OperationInvariantDefinition> Invariants { get; init; } = [];

    public IReadOnlyList<OperationRuleDefinition> Rules { get; init; } = [];

    public IReadOnlyList<OperationStateTransition> StateTransitions { get; init; } = [];

    public OperationTransactionPolicy TransactionPolicy { get; init; } = new();

    public OperationConcurrencyPolicy ConcurrencyPolicy { get; init; } = new();

    public OperationIdempotencyPolicy IdempotencyPolicy { get; init; } = new();

    public IReadOnlyList<OperationEffectDefinition> Effects { get; init; } = [];

    public IReadOnlyList<OperationDomainEventDefinition> DomainEvents { get; init; } = [];

    public OperationAuditPolicy AuditPolicy { get; init; } = new();

    public OperationFailurePolicy FailurePolicy { get; init; } = new();

    public OperationCompensationPolicy CompensationPolicy { get; init; } = new();

    public IEnumerable<OperationRuleDefinition> RulesInPhase(string phase) =>
        Rules.Where(rule => string.Equals(rule.Phase, phase, StringComparison.Ordinal));

    public bool IsCreate => string.Equals(OperationKind, OperationContractConstants.OperationKindCreate, StringComparison.Ordinal);

    public bool IsDelete => string.Equals(OperationKind, OperationContractConstants.OperationKindDelete, StringComparison.Ordinal);
}
