using System.Text.Json;
using LowCodePlatform.Operation.Contracts;
using LowCodePlatform.Operation.Domain.Rules;

namespace LowCodePlatform.Operation.Domain.Operations;

public sealed record OperationConditionDefinition(string PreconditionId, RuleExpression Expression, string? Message);

public sealed record OperationInvariantDefinition(string InvariantId, RuleExpression Expression, string? Message);

public sealed record OperationRuleDefinition(string RuleId, int Version, string Phase, RuleExpression Expression);

public sealed record OperationEffectDefinition(string Type, string FieldId, RuleExpression Value);

/// <summary>
/// Validated domain model of an operation definition. Expressions are parsed into the restricted
/// typed AST; runtime execution records are separate and never stored inside this model.
/// </summary>
public sealed record OperationDefinition
{
    public string OperationId { get; init; } = string.Empty;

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
}
