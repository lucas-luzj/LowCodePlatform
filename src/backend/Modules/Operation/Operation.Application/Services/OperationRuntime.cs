using System.Text.Json;
using System.Text.Json.Nodes;
using LowCodePlatform.Authorization.Application.Abstractions;
using LowCodePlatform.Authorization.Contracts;
using LowCodePlatform.BusinessData.Application.Abstractions;
using LowCodePlatform.BusinessData.Contracts;
using LowCodePlatform.Definition.Contracts;
using LowCodePlatform.Operation.Application.Abstractions;
using LowCodePlatform.Operation.Application.Validation;
using LowCodePlatform.Operation.Contracts;
using LowCodePlatform.Operation.Domain.Operations;
using LowCodePlatform.Operation.Domain.Rules;

namespace LowCodePlatform.Operation.Application.Services;

/// <summary>
/// Synchronous single-aggregate operation runtime. Executes the fixed pipeline:
/// resolve published definition -> validate input -> idempotency policy validation ->
/// server-side authorization (deny returns 403 before any idempotency read) -> resolve target
/// entity -> compute request fingerprint -> principal-scoped idempotency lookup -> single
/// transaction (claim idempotency, lock record, concurrency check, preconditions, state
/// transitions, rules, effects, invariants, update business record, execution, idempotency,
/// audit, outbox) -> commit -> structured result.
/// </summary>
public sealed class OperationRuntime : IOperationRuntime
{
    private static readonly string[] PreEffectRulePhases =
    [
        OperationContractConstants.RulePhasePreCondition,
        OperationContractConstants.RulePhaseValidation,
        OperationContractConstants.RulePhaseDecision
    ];

    private static readonly string[] PostEffectRulePhases =
    [
        OperationContractConstants.RulePhaseInvariant,
        OperationContractConstants.RulePhasePostCondition
    ];

    private readonly IOperationDefinitionRepository _definitions;
    private readonly IOperationTransactionRunner _transactions;
    private readonly IAuthorizationPdp _pdp;
    private readonly IRecordAuthorizationEvaluator _recordAuthorizationEvaluator;
    private readonly IRecordIdentityResolver _identityResolver;
    private readonly IBusinessValueValidator _valueValidator;
    private readonly OperationDefinitionValidator _validator;
    private readonly OperationReplayOutputProjector _replayOutputProjector;
    private readonly IOperationFaultInjector _faultInjector;
    private readonly TimeProvider _timeProvider;

    public OperationRuntime(
        IOperationDefinitionRepository definitions,
        IOperationTransactionRunner transactions,
        IAuthorizationPdp pdp,
        IRecordAuthorizationEvaluator recordAuthorizationEvaluator,
        IRecordIdentityResolver identityResolver,
        IBusinessValueValidator valueValidator,
        OperationDefinitionValidator validator,
        OperationReplayOutputProjector replayOutputProjector,
        IOperationFaultInjector faultInjector,
        TimeProvider timeProvider)
    {
        _definitions = definitions ?? throw new ArgumentNullException(nameof(definitions));
        _transactions = transactions ?? throw new ArgumentNullException(nameof(transactions));
        _pdp = pdp ?? throw new ArgumentNullException(nameof(pdp));
        _recordAuthorizationEvaluator = recordAuthorizationEvaluator
            ?? throw new ArgumentNullException(nameof(recordAuthorizationEvaluator));
        _identityResolver = identityResolver ?? throw new ArgumentNullException(nameof(identityResolver));
        _valueValidator = valueValidator ?? throw new ArgumentNullException(nameof(valueValidator));
        _validator = validator ?? throw new ArgumentNullException(nameof(validator));
        _replayOutputProjector = replayOutputProjector
            ?? throw new ArgumentNullException(nameof(replayOutputProjector));
        _faultInjector = faultInjector ?? throw new ArgumentNullException(nameof(faultInjector));
        _timeProvider = timeProvider ?? throw new ArgumentNullException(nameof(timeProvider));
    }

    public async Task<OperationExecutionResult> ExecuteAsync(
        OperationExecuteCommand command,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        ArgumentNullException.ThrowIfNull(command.OperationRequest);
        ArgumentNullException.ThrowIfNull(command.Principal);

        var request = command.OperationRequest;
        var applicationCode = command.ApplicationCode?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(applicationCode) || string.IsNullOrWhiteSpace(request.OperationId))
        {
            throw new OperationException(
                OperationErrorCodes.InputInvalid,
                "application_code and operation_id are required.",
                400);
        }

        var correlationId = string.IsNullOrWhiteSpace(command.CorrelationId)
            ? Guid.NewGuid().ToString("N")
            : command.CorrelationId;

        // 1. Resolve the exact published operation definition.
        var definitionRecord = await _definitions
            .GetPublishedAsync(applicationCode, request.OperationId, request.OperationVersion, cancellationToken)
            .ConfigureAwait(false);
        if (definitionRecord is null)
        {
            var current = await _definitions
                .GetCurrentAsync(applicationCode, request.OperationId, cancellationToken)
                .ConfigureAwait(false);
            if (current is null)
            {
                throw new OperationException(
                    OperationErrorCodes.NotFound,
                    $"Operation '{request.OperationId}' was not found in application '{applicationCode}'.",
                    404);
            }

            throw new OperationException(
                OperationErrorCodes.NotPublished,
                $"Operation '{request.OperationId}' has no published version matching the request.",
                422);
        }

        var document = definitionRecord.Document
            ?? throw new OperationException(
                OperationErrorCodes.DefinitionInvalid,
                "Published operation definition content is missing.",
                422);
        var definition = OperationDefinitionParser.Parse(document);

        // 2. Validate input schema.
        var input = request.Input is { } inputElement
                    && inputElement.ValueKind is not (JsonValueKind.Undefined or JsonValueKind.Null)
            ? inputElement.Clone()
            : EmptyObject();
        _validator.ValidateInput(definition.InputSchema, input);

        // 3. Idempotency policy validation (required / length). No idempotency lookup here:
        //    authorization must be decided before any idempotency read.
        var idempotencyKey = string.IsNullOrWhiteSpace(request.IdempotencyKey)
            ? null
            : request.IdempotencyKey.Trim();
        if (idempotencyKey is { Length: > 200 })
        {
            throw new OperationException(
                OperationErrorCodes.InputInvalid,
                "idempotency_key must be at most 200 characters.",
                400);
        }

        if (definition.IdempotencyPolicy.Required && idempotencyKey is null)
        {
            throw new OperationException(
                OperationErrorCodes.InputInvalid,
                "idempotency_key is required by the operation idempotency policy.",
                400);
        }

        // 4. Server-side authorization (fail closed). A deny must return 403 without touching
        //    the idempotency table (no replay, no existence leak).
        var applicationId = definitionRecord.ApplicationDbId;
        var action = string.IsNullOrWhiteSpace(definition.Authorization.Action)
            ? "execute"
            : definition.Authorization.Action;
        var authorizationRequest = new AuthorizationRequest(
            command.Principal,
            applicationId,
            applicationCode,
            definition.Target.EntityId,
            action);
        var authorizationDecision = await _pdp
            .EvaluateAsync(authorizationRequest, cancellationToken)
            .ConfigureAwait(false);
        if (authorizationDecision.Decision != AuthorizationDecisionType.Permit)
        {
            throw new OperationException(
                OperationErrorCodes.Forbidden,
                "The principal is not authorized to execute this operation.",
                403);
        }

        // 5. Resolve the target aggregate definition (published only).
        ResolvedEntityDefinition entity;
        try
        {
            entity = await _identityResolver
                .ResolvePublishedEntityAsync(applicationCode, definition.Target.EntityId, null, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (BusinessDataException exception) when (exception.HttpStatusCode == 404)
        {
            throw new OperationException(
                OperationErrorCodes.TargetNotFound,
                exception.Message,
                404,
                innerException: exception);
        }
        catch (BusinessDataException exception)
        {
            throw new OperationException(
                OperationErrorCodes.DefinitionInvalid,
                exception.Message,
                422,
                innerException: exception);
        }

        // 6. Compute the audit input hash and the frozen request fingerprint.
        var inputHash = OperationInputHasher.ComputeSha256Hex(input);
        var requestFingerprint = OperationInputHasher.ComputeRequestFingerprint(
            applicationId,
            definition.OperationId,
            definition.Version,
            command.Principal.PrincipalId,
            command.Principal.ActiveDepartmentId,
            request.TargetRecordId,
            request.ExpectedVersion,
            input);

        // 6b. Record-level authorization pre-check (non-locking) before any idempotency
        //     lookup/replay. Write permissions are intentionally checked only for a new
        //     execution, so a read-authorized replay is not denied by a later policy change.
        if (request.TargetRecordId is { } precheckRecordId)
        {
            var precheckSnapshot = await _transactions.ExecuteAsync(
                (tx, token) => tx.GetRecordSnapshotAsync(
                    applicationId,
                    entity.EntityDbId,
                    precheckRecordId,
                    token),
                cancellationToken).ConfigureAwait(false);
            if (precheckSnapshot is not null)
            {
                var precheckResult = EvaluateRecordAuthorization(
                    command.Principal,
                    authorizationDecision,
                    precheckSnapshot,
                    fieldsToWrite: null);
                if (!precheckResult.Allowed)
                {
                    throw BuildRecordAuthorizationException(precheckResult);
                }
            }
        }

        // 7. Principal-scoped idempotency lookup and decision (replay / conflict / in-progress).
        if (idempotencyKey is not null)
        {
            var existing = await _transactions.ExecuteAsync(
                (tx, token) => tx.FindIdempotencyByKeyAsync(
                    applicationId,
                    definition.OperationId,
                    definition.Version,
                    command.Principal.PrincipalId,
                    idempotencyKey,
                    token),
                cancellationToken).ConfigureAwait(false);
            if (existing is not null)
            {
                var decision = OperationIdempotencyEvaluator.Evaluate(
                    ToIdempotencySnapshot(existing),
                    definition.OperationId,
                    definition.Version,
                    idempotencyKey,
                    requestFingerprint);
                if (decision.IsConflict)
                {
                    throw new OperationException(decision.ErrorCode!, decision.Reason!, 409);
                }

                if (decision.Kind == IdempotencyDecisionKind.InProgress)
                {
                    return await ResolveExistingIdempotencyAsync(
                        applicationId,
                        entity,
                        idempotencyKey,
                        definition,
                        request,
                        command.Principal,
                        authorizationDecision,
                        requestFingerprint,
                        correlationId,
                        cancellationToken).ConfigureAwait(false);
                }

                if (decision.IsReplay)
                {
                    return await ResolveExistingIdempotencyAsync(
                        applicationId,
                        entity,
                        idempotencyKey,
                        definition,
                        request,
                        command.Principal,
                        authorizationDecision,
                        requestFingerprint,
                        correlationId,
                        cancellationToken).ConfigureAwait(false);
                }
            }
        }

        var ruleContext = BuildRuleContext(
            command.Principal,
            correlationId,
            definition.Target.EntityId,
            request.TargetRecordId,
            request.ExpectedVersion);
        var ruleVersions = BuildRuleVersions(definition);
        var executionId = Guid.NewGuid();
        var startedAt = _timeProvider.GetUtcNow();

        try
        {
            return await _transactions.ExecuteAsync(
                (tx, token) => ExecuteInTransactionAsync(
                    tx,
                    executionId,
                    startedAt,
                    definition,
                    request,
                    command.Principal,
                    applicationCode,
                    applicationId,
                    entity,
                    authorizationDecision,
                    input,
                    inputHash,
                    requestFingerprint,
                    idempotencyKey,
                    correlationId,
                    ruleContext,
                    ruleVersions,
                    token),
                cancellationToken).ConfigureAwait(false);
        }
        catch (IdempotencyClaimConflictException)
        {
            // A concurrent transaction won the unique index uq_operation_idempotency_principal.
            return await ResolveClaimConflictAsync(
                applicationId,
                idempotencyKey!,
                definition,
                request,
                command.Principal,
                entity,
                authorizationDecision,
                requestFingerprint,
                correlationId,
                cancellationToken).ConfigureAwait(false);
        }
        catch (OperationException)
        {
            throw;
        }
        catch (Exception exception)
        {
            throw new OperationException(
                OperationErrorCodes.Failed,
                "Operation execution failed due to an internal error.",
                500,
                innerException: exception);
        }
    }

    private async Task<OperationExecutionResult> ExecuteInTransactionAsync(
        IOperationTransaction tx,
        Guid executionId,
        DateTimeOffset startedAt,
        OperationDefinition definition,
        OperationRequest request,
        PrincipalContext principal,
        string applicationCode,
        Guid applicationId,
        ResolvedEntityDefinition entity,
        AuthorizationDecision authorizationDecision,
        JsonElement input,
        string inputHash,
        string requestFingerprint,
        string? idempotencyKey,
        string correlationId,
        IReadOnlyDictionary<string, RuleValue> ruleContext,
        JsonElement ruleVersions,
        CancellationToken cancellationToken)
    {
        var targetRecordId = request.TargetRecordId;

        var executionRecord = new OperationExecutionRecord(
            Id: executionId,
            ApplicationId: applicationId,
            OperationId: definition.OperationId,
            OperationVersion: definition.Version,
            PrincipalId: principal.PrincipalId,
            ActiveDepartmentId: principal.ActiveDepartmentId,
            TargetEntityId: definition.Target.EntityId,
            TargetRecordId: targetRecordId,
            IdempotencyKey: idempotencyKey,
            InputHash: inputHash,
            Status: OperationContractConstants.ExecutionStatusInProgress,
            ResultCode: null,
            ResultMessage: null,
            Output: null,
            CorrelationId: correlationId,
            StartedAt: startedAt,
            CompletedAt: null,
            RuleVersions: ruleVersions);
        await tx.InsertExecutionAsync(executionRecord, cancellationToken).ConfigureAwait(false);

        OperationIdempotencyRecord? idempotencyRecord = null;
        if (idempotencyKey is not null)
        {
            DateTimeOffset? expiresAt = definition.IdempotencyPolicy.RetentionSeconds is { } retention
                ? startedAt.AddSeconds(retention)
                : null;
            idempotencyRecord = new OperationIdempotencyRecord(
                Id: Guid.NewGuid(),
                ApplicationId: applicationId,
                OperationId: definition.OperationId,
                OperationVersion: definition.Version,
                PrincipalId: principal.PrincipalId,
                IdempotencyKey: idempotencyKey,
                InputHash: inputHash,
                ActiveDepartmentId: principal.ActiveDepartmentId,
                TargetRecordId: targetRecordId,
                ExpectedVersion: request.ExpectedVersion,
                RequestFingerprint: requestFingerprint,
                Status: OperationContractConstants.IdempotencyStatusInProgress,
                ExecutionId: executionId,
                CreatedAt: startedAt,
                UpdatedAt: startedAt,
                ExpiresAt: expiresAt);

            // Throws IdempotencyClaimConflictException on uq_operation_idempotency_principal violation.
            await tx.InsertIdempotencyAsync(idempotencyRecord, cancellationToken).ConfigureAwait(false);
        }

        if (targetRecordId is null)
        {
            throw new OperationException(
                OperationErrorCodes.TargetNotFound,
                "target_record_id is required to locate the target aggregate record.",
                404);
        }

        // Lock the target record FOR UPDATE inside the single transaction.
        var snapshot = await tx
            .LockRecordAsync(applicationId, entity.EntityDbId, targetRecordId.Value, cancellationToken)
            .ConfigureAwait(false);
        if (snapshot is null)
        {
            throw new OperationException(
                OperationErrorCodes.TargetNotFound,
                $"Target record '{targetRecordId.Value:D}' was not found.",
                404);
        }

        // Re-check record scope on the locked snapshot to close the TOCTOU window between the
        // non-locking pre-check and this transaction. A denial rolls back the whole transaction
        // (no execution / idempotency / audit / outbox rows persist).
        var lockedAuthorization = EvaluateRecordAuthorization(
            principal,
            authorizationDecision,
            snapshot,
            fieldsToWrite: null);
        if (!lockedAuthorization.Allowed)
        {
            throw BuildRecordAuthorizationException(lockedAuthorization);
        }

        // Concurrency check.
        var concurrencyMode = definition.ConcurrencyPolicy.Mode;
        var requiresVersion = string.Equals(concurrencyMode, OperationContractConstants.ConcurrencyModeVersion, StringComparison.Ordinal)
            || string.Equals(concurrencyMode, OperationContractConstants.ConcurrencyModeEtag, StringComparison.Ordinal);
        if (requiresVersion && request.ExpectedVersion is null)
        {
            throw new OperationException(
                OperationErrorCodes.ConcurrencyConflict,
                "expected_version is required by the operation concurrency policy.",
                409);
        }

        if (request.ExpectedVersion is { } expectedVersion && snapshot.Version != expectedVersion)
        {
            throw new OperationException(
                OperationErrorCodes.ConcurrencyConflict,
                $"Expected version {expectedVersion} does not match the current version {snapshot.Version}.",
                409);
        }

        // 6. Preconditions (business rejection, not technical failure).
        foreach (var precondition in definition.Preconditions)
        {
            var evaluation = new RuleEvaluationContext(snapshot.Data, input, ruleContext);
            if (!RuleEvaluator.EvaluateCondition(precondition.Expression, evaluation))
            {
                var message = string.IsNullOrWhiteSpace(precondition.Message)
                    ? $"Precondition '{precondition.PreconditionId}' failed."
                    : precondition.Message;
                return await CompleteRejectedAsync(
                    tx,
                    executionId,
                    definition,
                    principal,
                    applicationCode,
                    applicationId,
                    snapshot,
                    input,
                    inputHash,
                    idempotencyKey,
                    correlationId,
                    ruleVersions,
                    idempotencyRecord,
                    OperationErrorCodes.PreconditionFailed,
                    message,
                    cancellationToken).ConfigureAwait(false);
            }
        }

        // 7. State transition validation (from must match the current field value).
        if (definition.StateTransitions.Count > 0)
        {
            foreach (var group in definition.StateTransitions.GroupBy(static transition => transition.FieldId, StringComparer.Ordinal))
            {
                var currentValue = TryReadStringField(snapshot.Data, group.Key);
                if (!group.Any(transition => string.Equals(transition.From, currentValue, StringComparison.Ordinal)))
                {
                    var message = $"State transition for field '{group.Key}' from '{currentValue ?? "<missing>"}' is not allowed.";
                    return await CompleteRejectedAsync(
                        tx,
                        executionId,
                        definition,
                        principal,
                        applicationCode,
                        applicationId,
                        snapshot,
                        input,
                        inputHash,
                        idempotencyKey,
                        correlationId,
                        ruleVersions,
                        idempotencyRecord,
                        OperationErrorCodes.StateTransitionInvalid,
                        message,
                        cancellationToken).ConfigureAwait(false);
                }
            }
        }

        // 8. Rules before effects (pre_condition / validation / decision).
        foreach (var phase in PreEffectRulePhases)
        {
            foreach (var rule in definition.RulesInPhase(phase))
            {
                var evaluation = new RuleEvaluationContext(snapshot.Data, input, ruleContext);
                if (!RuleEvaluator.EvaluateCondition(rule.Expression, evaluation))
                {
                    return await CompleteRejectedAsync(
                        tx,
                        executionId,
                        definition,
                        principal,
                        applicationCode,
                        applicationId,
                        snapshot,
                        input,
                        inputHash,
                        idempotencyKey,
                        correlationId,
                        ruleVersions,
                        idempotencyRecord,
                        OperationErrorCodes.PreconditionFailed,
                        $"Rule '{rule.RuleId}' ({phase}) evaluated to false.",
                        cancellationToken).ConfigureAwait(false);
                }
            }
        }

        // 9. Effects (set_field expressions merged into a copy of the record data).
        var mutableData = JsonNode.Parse(snapshot.Data.GetRawText())!.AsObject();
        var changedFieldIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var effect in definition.Effects)
        {
            if (!string.Equals(effect.Type, OperationContractConstants.EffectTypeSetField, StringComparison.Ordinal))
            {
                throw new OperationException(
                    OperationErrorCodes.Unsupported,
                    $"Effect type '{effect.Type}' is not supported.",
                    501);
            }

            var fieldsForEffect = JsonElementFromNode(mutableData);
            var evaluation = new RuleEvaluationContext(fieldsForEffect, input, ruleContext);
            var value = RuleEvaluator.Evaluate(effect.Value, evaluation);
            mutableData[effect.FieldId] = RuleValueToJsonNode(value);
            changedFieldIds.Add(effect.FieldId);
        }

        // Field write-policy authorization on the fields actually modified, before any write.
        var fieldAuthorization = EvaluateRecordAuthorization(
            principal,
            authorizationDecision,
            snapshot,
            changedFieldIds);
        if (!fieldAuthorization.Allowed)
        {
            throw BuildRecordAuthorizationException(fieldAuthorization);
        }

        var updatedData = JsonElementFromNode(mutableData);

        // 10. Invariants (definition invariants + invariant/post_condition rules) on updated data.
        foreach (var invariant in definition.Invariants)
        {
            var evaluation = new RuleEvaluationContext(updatedData, input, ruleContext);
            if (!RuleEvaluator.EvaluateCondition(invariant.Expression, evaluation))
            {
                var message = string.IsNullOrWhiteSpace(invariant.Message)
                    ? $"Invariant '{invariant.InvariantId}' was violated."
                    : invariant.Message;
                return await CompleteRejectedAsync(
                    tx,
                    executionId,
                    definition,
                    principal,
                    applicationCode,
                    applicationId,
                    snapshot,
                    input,
                    inputHash,
                    idempotencyKey,
                    correlationId,
                    ruleVersions,
                    idempotencyRecord,
                    OperationErrorCodes.InvariantViolated,
                    message,
                    cancellationToken).ConfigureAwait(false);
            }
        }

        foreach (var phase in PostEffectRulePhases)
        {
            foreach (var rule in definition.RulesInPhase(phase))
            {
                var evaluation = new RuleEvaluationContext(updatedData, input, ruleContext);
                if (!RuleEvaluator.EvaluateCondition(rule.Expression, evaluation))
                {
                    return await CompleteRejectedAsync(
                        tx,
                        executionId,
                        definition,
                        principal,
                        applicationCode,
                        applicationId,
                        snapshot,
                        input,
                        inputHash,
                        idempotencyKey,
                        correlationId,
                        ruleVersions,
                        idempotencyRecord,
                        OperationErrorCodes.InvariantViolated,
                        $"Rule '{rule.RuleId}' ({phase}) evaluated to false.",
                        cancellationToken).ConfigureAwait(false);
                }
            }
        }

        // Validate the changed fields against the A-2 business value validator.
        var patch = BuildPatch(updatedData, changedFieldIds);
        var validation = _valueValidator.Validate(
            entity.EntityRecord,
            patch,
            BusinessValidationMode.Update,
            out var normalizedPatch);
        if (!validation.Valid)
        {
            var message = validation.Diagnostics.Count > 0
                ? validation.Diagnostics[0].Message
                : "Updated business data failed validation.";
            throw new OperationException(
                OperationErrorCodes.InvariantViolated,
                message,
                422,
                ConvertDiagnostics(validation.Diagnostics));
        }

        var finalData = MergePatch(snapshot.Data, normalizedPatch);

        // 11. Update business record inside the same transaction.
        var completedAt = _timeProvider.GetUtcNow();
        var updated = await tx.UpdateRecordAsync(
            snapshot.Id,
            applicationId,
            entity.EntityDbId,
            snapshot.Version,
            finalData,
            principal.PrincipalId,
            completedAt,
            cancellationToken).ConfigureAwait(false);
        if (!updated)
        {
            throw new OperationException(
                OperationErrorCodes.ConcurrencyConflict,
                "The target record was modified concurrently.",
                409);
        }

        var newVersion = snapshot.Version + 1;

        // Build and validate output.
        var outputObject = new JsonObject
        {
            ["record_id"] = snapshot.Id.ToString("D"),
            ["version"] = newVersion,
            ["data"] = JsonNode.Parse(finalData.GetRawText())
        };
        var output = JsonElementFromNode(outputObject);
        _validator.ValidateOutput(definition.OutputSchema, output);
        var projectedOutput = _replayOutputProjector.ProjectOutput(
            output,
            snapshot.Id,
            authorizationDecision.FieldPolicies);

        // Build domain events.
        var outboxRecords = new List<OperationOutboxRecord>();
        var projectedEvents = new List<OperationEmittedEvent>();
        foreach (var domainEvent in definition.DomainEvents)
        {
            var payloadObject = new JsonObject
            {
                ["record_id"] = snapshot.Id.ToString("D"),
                ["version"] = newVersion,
                ["data"] = JsonNode.Parse(finalData.GetRawText()),
                ["operation_id"] = definition.OperationId,
                ["operation_version"] = definition.Version
            };
            var payload = JsonElementFromNode(payloadObject);
            outboxRecords.Add(new OperationOutboxRecord(
                Id: Guid.NewGuid(),
                ExecutionId: executionId,
                ApplicationId: applicationId,
                EventType: domainEvent.EventType,
                AggregateType: definition.Target.EntityId,
                AggregateId: snapshot.Id,
                Payload: payload,
                CorrelationId: correlationId,
                CreatedAt: completedAt));
            projectedEvents.Add(new OperationEmittedEvent
            {
                EventType = domainEvent.EventType,
                Payload = _replayOutputProjector.ProjectEventPayload(
                    payload,
                    snapshot.Id,
                    definition.OperationId,
                    definition.Version,
                    authorizationDecision.FieldPolicies)
            });
        }

        // Write execution (Succeeded) and idempotency (Completed).
        await tx.UpdateExecutionAsync(
            executionId,
            OperationContractConstants.ExecutionStatusSucceeded,
            null,
            null,
            output,
            completedAt,
            cancellationToken).ConfigureAwait(false);
        if (idempotencyRecord is not null)
        {
            await tx.UpdateIdempotencyAsync(
                idempotencyRecord.Id,
                OperationContractConstants.IdempotencyStatusCompleted,
                completedAt,
                cancellationToken).ConfigureAwait(false);
        }

        // 12. Audit (strong audit failure rolls back everything).
        var auditId = Guid.NewGuid();
        var auditPayload = BuildAuditPayload(
            definition,
            input,
            output,
            snapshot.Data,
            finalData,
            null,
            null,
            idempotencyKey);
        var faultContext = new OperationFaultContext(
            executionId,
            applicationCode,
            definition.OperationId,
            definition.Version,
            snapshot.Id,
            principal.PrincipalId,
            OperationContractConstants.ExecutionStatusSucceeded);
        await WriteAuditAsync(
            tx,
            auditId,
            completedAt,
            executionId,
            applicationId,
            definition,
            principal,
            snapshot.Id,
            applicationCode,
            correlationId,
            inputHash,
            ruleVersions,
            auditPayload,
            OperationContractConstants.ExecutionStatusSucceeded,
            cancellationToken).ConfigureAwait(false);

        // 13. Outbox events inside the same transaction.
        await WriteOutboxAsync(tx, outboxRecords, faultContext, cancellationToken).ConfigureAwait(false);

        // 14. Fault injection before commit, then commit is performed by the transaction runner.
        await InvokeCommitAsync(faultContext, cancellationToken).ConfigureAwait(false);

        return new OperationExecutionResult
        {
            ExecutionId = executionId,
            Status = OperationContractConstants.ExecutionStatusSucceeded,
            OperationId = definition.OperationId,
            OperationVersion = definition.Version,
            Output = projectedOutput,
            Error = null,
            IdempotencyReplayed = false,
            CorrelationId = correlationId,
            AuditId = auditId,
            Events = projectedEvents,
            CompletedAt = completedAt
        };
    }

    private async Task<OperationExecutionResult> CompleteRejectedAsync(
        IOperationTransaction tx,
        Guid executionId,
        OperationDefinition definition,
        PrincipalContext principal,
        string applicationCode,
        Guid applicationId,
        OperationRecordSnapshot snapshot,
        JsonElement input,
        string inputHash,
        string? idempotencyKey,
        string correlationId,
        JsonElement ruleVersions,
        OperationIdempotencyRecord? idempotencyRecord,
        string errorCode,
        string message,
        CancellationToken cancellationToken)
    {
        var completedAt = _timeProvider.GetUtcNow();
        await tx.UpdateExecutionAsync(
            executionId,
            OperationContractConstants.ExecutionStatusRejected,
            errorCode,
            message,
            null,
            completedAt,
            cancellationToken).ConfigureAwait(false);
        if (idempotencyRecord is not null)
        {
            await tx.UpdateIdempotencyAsync(
                idempotencyRecord.Id,
                OperationContractConstants.IdempotencyStatusCompleted,
                completedAt,
                cancellationToken).ConfigureAwait(false);
        }

        var auditId = Guid.NewGuid();
        var auditPayload = BuildAuditPayload(
            definition,
            input,
            null,
            snapshot.Data,
            null,
            errorCode,
            message,
            idempotencyKey);
        var faultContext = new OperationFaultContext(
            executionId,
            applicationCode,
            definition.OperationId,
            definition.Version,
            snapshot.Id,
            principal.PrincipalId,
            OperationContractConstants.ExecutionStatusRejected);
        await WriteAuditAsync(
            tx,
            auditId,
            completedAt,
            executionId,
            applicationId,
            definition,
            principal,
            snapshot.Id,
            applicationCode,
            correlationId,
            inputHash,
            ruleVersions,
            auditPayload,
            OperationContractConstants.ExecutionStatusRejected,
            cancellationToken).ConfigureAwait(false);

        await InvokeCommitAsync(faultContext, cancellationToken).ConfigureAwait(false);

        return new OperationExecutionResult
        {
            ExecutionId = executionId,
            Status = OperationContractConstants.ExecutionStatusRejected,
            OperationId = definition.OperationId,
            OperationVersion = definition.Version,
            Output = null,
            Error = new OperationExecutionError
            {
                Code = errorCode,
                Message = message
            },
            IdempotencyReplayed = false,
            CorrelationId = correlationId,
            AuditId = auditId,
            Events = [],
            CompletedAt = completedAt
        };
    }

    private Task<OperationExecutionResult> ResolveExistingIdempotencyAsync(
        Guid applicationId,
        ResolvedEntityDefinition entity,
        string idempotencyKey,
        OperationDefinition definition,
        OperationRequest request,
        PrincipalContext principal,
        AuthorizationDecision authorizationDecision,
        string requestFingerprint,
        string correlationId,
        CancellationToken cancellationToken) =>
        _transactions.ExecuteAsync(
            (tx, token) => ResolveIdempotencyInTransactionAsync(
                tx,
                applicationId,
                entity,
                idempotencyKey,
                definition,
                request,
                principal,
                authorizationDecision,
                requestFingerprint,
                correlationId,
                missingRecordMessage: "The idempotency record for replay was not found.",
                token),
            cancellationToken);

    private Task<OperationExecutionResult> ResolveClaimConflictAsync(
        Guid applicationId,
        string idempotencyKey,
        OperationDefinition definition,
        OperationRequest request,
        PrincipalContext principal,
        ResolvedEntityDefinition entity,
        AuthorizationDecision authorizationDecision,
        string requestFingerprint,
        string correlationId,
        CancellationToken cancellationToken) =>
        _transactions.ExecuteAsync(
            (tx, token) => ResolveIdempotencyInTransactionAsync(
                tx,
                applicationId,
                entity,
                idempotencyKey,
                definition,
                request,
                principal,
                authorizationDecision,
                requestFingerprint,
                correlationId,
                missingRecordMessage: "The idempotency claim conflict could not be resolved.",
                token),
            cancellationToken);

    private async Task<OperationExecutionResult> ResolveIdempotencyInTransactionAsync(
        IOperationTransaction tx,
        Guid applicationId,
        ResolvedEntityDefinition entity,
        string idempotencyKey,
        OperationDefinition definition,
        OperationRequest request,
        PrincipalContext principal,
        AuthorizationDecision authorizationDecision,
        string requestFingerprint,
        string correlationId,
        string missingRecordMessage,
        CancellationToken cancellationToken)
    {
        var existing = await FindOwnedIdempotencyAsync(
            tx,
            applicationId,
            definition,
            principal.PrincipalId,
            idempotencyKey,
            missingRecordMessage,
            cancellationToken).ConfigureAwait(false);
        var initialDecision = EvaluateIdempotency(
            existing,
            definition,
            idempotencyKey,
            requestFingerprint);
        if (initialDecision.IsConflict)
        {
            throw new OperationException(initialDecision.ErrorCode!, initialDecision.Reason!, 409);
        }

        if (request.TargetRecordId is not { } targetRecordId
            || existing.TargetRecordId != targetRecordId)
        {
            throw new OperationException(
                OperationErrorCodes.TargetNotFound,
                "target_record_id is missing or does not identify the replay target.",
                404);
        }

        var snapshot = await tx
            .LockRecordAsync(applicationId, entity.EntityDbId, targetRecordId, cancellationToken)
            .ConfigureAwait(false)
            ?? throw new OperationException(
                OperationErrorCodes.TargetNotFound,
                $"Target record '{targetRecordId:D}' was not found.",
                404);

        var lockedAuthorization = EvaluateRecordAuthorization(
            principal,
            authorizationDecision,
            snapshot,
            fieldsToWrite: null);
        if (!lockedAuthorization.Allowed)
        {
            throw BuildRecordAuthorizationException(lockedAuthorization);
        }

        // Re-read after the target lock: if this transaction followed a concurrent winner,
        // the idempotency status may have changed while it waited for the record lock.
        existing = await FindOwnedIdempotencyAsync(
            tx,
            applicationId,
            definition,
            principal.PrincipalId,
            idempotencyKey,
            missingRecordMessage,
            cancellationToken).ConfigureAwait(false);
        var finalDecision = EvaluateIdempotency(
            existing,
            definition,
            idempotencyKey,
            requestFingerprint);
        if (finalDecision.IsConflict)
        {
            throw new OperationException(finalDecision.ErrorCode!, finalDecision.Reason!, 409);
        }

        if (existing.TargetRecordId != targetRecordId)
        {
            throw new OperationException(
                OperationErrorCodes.TargetNotFound,
                "The idempotency record no longer identifies the locked target.",
                404);
        }

        if (finalDecision.Kind == IdempotencyDecisionKind.InProgress)
        {
            return BuildInProgressResult(existing.ExecutionId, definition, correlationId);
        }

        return await LoadReplayResultAsync(
            tx,
            existing,
            applicationId,
            entity,
            principal,
            authorizationDecision,
            targetRecordId,
            definition,
            correlationId,
            cancellationToken).ConfigureAwait(false);
    }

    private static async Task<OperationIdempotencyRecord> FindOwnedIdempotencyAsync(
        IOperationTransaction tx,
        Guid applicationId,
        OperationDefinition definition,
        Guid principalId,
        string idempotencyKey,
        string missingRecordMessage,
        CancellationToken cancellationToken) =>
        await tx.FindIdempotencyByKeyAsync(
            applicationId,
            definition.OperationId,
            definition.Version,
            principalId,
            idempotencyKey,
            cancellationToken).ConfigureAwait(false)
        ?? throw new OperationException(OperationErrorCodes.Failed, missingRecordMessage, 500);

    private static IdempotencyDecision EvaluateIdempotency(
        OperationIdempotencyRecord existing,
        OperationDefinition definition,
        string idempotencyKey,
        string requestFingerprint) =>
        OperationIdempotencyEvaluator.Evaluate(
            ToIdempotencySnapshot(existing),
            definition.OperationId,
            definition.Version,
            idempotencyKey,
            requestFingerprint);

    private async Task<OperationExecutionResult> LoadReplayResultAsync(
        IOperationTransaction tx,
        OperationIdempotencyRecord idempotency,
        Guid applicationId,
        ResolvedEntityDefinition entity,
        PrincipalContext principal,
        AuthorizationDecision authorizationDecision,
        Guid targetRecordId,
        OperationDefinition definition,
        string correlationId,
        CancellationToken cancellationToken)
    {
        var execution = await tx.GetExecutionAsync(idempotency.ExecutionId, cancellationToken).ConfigureAwait(false)
            ?? throw new OperationException(
                OperationErrorCodes.Failed,
                "The execution record for idempotency replay was not found.",
                500);
        if (execution.ApplicationId != applicationId
            || execution.PrincipalId != principal.PrincipalId
            || execution.OperationId != definition.OperationId
            || execution.OperationVersion != definition.Version
            || execution.TargetEntityId != definition.Target.EntityId
            || execution.TargetRecordId != targetRecordId
            || idempotency.ApplicationId != applicationId
            || idempotency.TargetRecordId != targetRecordId
            || entity.EntityDbId == Guid.Empty)
        {
            throw UnsafeReplayException();
        }

        JsonElement? projectedOutput;
        try
        {
            if (execution.Output is { } output)
            {
                if (execution.Status != OperationContractConstants.ExecutionStatusSucceeded)
                {
                    throw new OperationReplayOutputProjectionException(
                        "A non-successful execution unexpectedly contains output.");
                }

                projectedOutput = _replayOutputProjector.ProjectOutput(
                    output,
                    targetRecordId,
                    authorizationDecision.FieldPolicies);
            }
            else
            {
                if (execution.Status == OperationContractConstants.ExecutionStatusSucceeded)
                {
                    throw new OperationReplayOutputProjectionException(
                        "A successful execution is missing output.");
                }

                projectedOutput = null;
            }
        }
        catch (Exception exception) when (exception is OperationReplayOutputProjectionException)
        {
            throw UnsafeReplayException(exception);
        }

        var storedEvents = await tx.ListOutboxEventsAsync(execution.Id, cancellationToken).ConfigureAwait(false);
        var events = new List<OperationEmittedEvent>(storedEvents.Count);
        try
        {
            foreach (var storedEvent in storedEvents)
            {
                if (storedEvent.Payload is not { } payload)
                {
                    throw new OperationReplayOutputProjectionException(
                        "A persisted operation event is missing its payload.");
                }

                events.Add(new OperationEmittedEvent
                {
                    EventType = storedEvent.EventType,
                    Payload = _replayOutputProjector.ProjectEventPayload(
                        payload,
                        targetRecordId,
                        definition.OperationId,
                        definition.Version,
                        authorizationDecision.FieldPolicies)
                });
            }
        }
        catch (Exception exception) when (exception is OperationReplayOutputProjectionException)
        {
            throw UnsafeReplayException(exception);
        }

        var auditId = await tx.GetAuditIdForExecutionAsync(execution.Id, cancellationToken).ConfigureAwait(false);

        OperationExecutionError? error = null;
        if (!string.IsNullOrEmpty(execution.ResultCode))
        {
            error = new OperationExecutionError
            {
                Code = execution.ResultCode,
                Message = execution.ResultMessage ?? string.Empty
            };
        }

        return new OperationExecutionResult
        {
            ExecutionId = execution.Id,
            Status = execution.Status,
            OperationId = execution.OperationId,
            OperationVersion = execution.OperationVersion,
            Output = projectedOutput,
            Error = error,
            IdempotencyReplayed = true,
            CorrelationId = correlationId,
            AuditId = auditId,
            Events = events,
            CompletedAt = execution.CompletedAt
        };
    }

    private static OperationException UnsafeReplayException(Exception? innerException = null) =>
        new(
            OperationErrorCodes.Failed,
            "The historical operation result could not be safely projected.",
            500,
            innerException: innerException);

    private static OperationExecutionResult BuildInProgressResult(
        Guid executionId,
        OperationDefinition definition,
        string correlationId) =>
        new()
        {
            ExecutionId = executionId,
            Status = OperationContractConstants.ExecutionStatusInProgress,
            OperationId = definition.OperationId,
            OperationVersion = definition.Version,
            Output = null,
            Error = new OperationExecutionError
            {
                Code = OperationErrorCodes.IdempotencyInProgress,
                Message = "An execution with this idempotency key is still in progress."
            },
            IdempotencyReplayed = false,
            CorrelationId = correlationId,
            AuditId = null,
            Events = [],
            CompletedAt = null
        };

    private async Task WriteAuditAsync(
        IOperationTransaction tx,
        Guid auditId,
        DateTimeOffset occurredAt,
        Guid executionId,
        Guid applicationId,
        OperationDefinition definition,
        PrincipalContext principal,
        Guid targetRecordId,
        string applicationCode,
        string correlationId,
        string inputHash,
        JsonElement ruleVersions,
        JsonElement payload,
        string resultStatus,
        CancellationToken cancellationToken)
    {
        var faultContext = new OperationFaultContext(
            executionId,
            applicationCode,
            definition.OperationId,
            definition.Version,
            targetRecordId,
            principal.PrincipalId,
            resultStatus);
        try
        {
            await _faultInjector.BeforeAuditAsync(faultContext, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            throw new OperationException(
                OperationErrorCodes.AuditFailed,
                "Audit write failed before persisting the audit record.",
                500,
                innerException: exception);
        }

        try
        {
            var action = string.IsNullOrWhiteSpace(definition.Authorization.Action)
                ? "execute"
                : definition.Authorization.Action;
            var record = new OperationAuditRecord(
                Id: auditId,
                OccurredAt: occurredAt,
                ExecutionId: executionId,
                ApplicationId: applicationId,
                OperationId: definition.OperationId,
                OperationVersion: definition.Version,
                PrincipalId: principal.PrincipalId,
                ActiveDepartmentId: principal.ActiveDepartmentId,
                TargetEntityId: definition.Target.EntityId,
                TargetRecordId: targetRecordId,
                Action: action,
                Result: resultStatus,
                CorrelationId: correlationId,
                InputHash: inputHash,
                RuleVersions: ruleVersions,
                Payload: payload);
            await tx.InsertAuditAsync(record, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            throw new OperationException(
                OperationErrorCodes.AuditFailed,
                "Failed to persist the audit record.",
                500,
                innerException: exception);
        }
    }

    private async Task WriteOutboxAsync(
        IOperationTransaction tx,
        IReadOnlyList<OperationOutboxRecord> records,
        OperationFaultContext faultContext,
        CancellationToken cancellationToken)
    {
        if (records.Count == 0)
        {
            return;
        }

        try
        {
            await _faultInjector.BeforeOutboxAsync(faultContext, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            throw new OperationException(
                OperationErrorCodes.OutboxFailed,
                "Outbox write failed before persisting events.",
                500,
                innerException: exception);
        }

        foreach (var record in records)
        {
            try
            {
                await tx.InsertOutboxAsync(record, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception exception)
            {
                throw new OperationException(
                    OperationErrorCodes.OutboxFailed,
                    "Failed to persist the outbox event.",
                    500,
                    innerException: exception);
            }
        }
    }

    private async Task InvokeCommitAsync(OperationFaultContext faultContext, CancellationToken cancellationToken)
    {
        try
        {
            await _faultInjector.BeforeCommitAsync(faultContext, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            throw new OperationException(
                OperationErrorCodes.Failed,
                "Operation execution failed before commit.",
                500,
                innerException: exception);
        }
    }

    private static IdempotencyRecordSnapshot ToIdempotencySnapshot(OperationIdempotencyRecord record) =>
        new(
            record.OperationId,
            record.OperationVersion,
            record.IdempotencyKey,
            record.InputHash,
            record.Status,
            record.ExecutionId,
            record.PrincipalId,
            record.ActiveDepartmentId,
            record.TargetRecordId,
            record.ExpectedVersion,
            record.RequestFingerprint);

    private static IReadOnlyDictionary<string, RuleValue> BuildRuleContext(
        PrincipalContext principal,
        string correlationId,
        string targetEntityId,
        Guid? targetRecordId,
        int? expectedVersion)
    {
        var context = new Dictionary<string, RuleValue>(StringComparer.Ordinal)
        {
            [RuleContextFields.PrincipalId] = RuleValue.FromString(principal.PrincipalId.ToString("D")),
            [RuleContextFields.ActiveDepartmentId] = principal.ActiveDepartmentId is { } departmentId
                ? RuleValue.FromString(departmentId.ToString("D"))
                : RuleValue.Null,
            [RuleContextFields.CorrelationId] = RuleValue.FromString(correlationId),
            [RuleContextFields.Source] = RuleValue.FromString("operation"),
            [RuleContextFields.TargetEntityId] = RuleValue.FromString(targetEntityId),
            [RuleContextFields.TargetRecordId] = targetRecordId is { } recordId
                ? RuleValue.FromString(recordId.ToString("D"))
                : RuleValue.Null,
            [RuleContextFields.ExpectedVersion] = expectedVersion is { } version
                ? RuleValue.FromNumber(version)
                : RuleValue.Null
        };
        return context;
    }

    private static JsonElement BuildRuleVersions(OperationDefinition definition)
    {
        var array = new JsonArray();
        foreach (var rule in definition.Rules)
        {
            array.Add(new JsonObject
            {
                ["rule_id"] = rule.RuleId,
                ["version"] = rule.Version,
                ["phase"] = rule.Phase
            });
        }

        return JsonElementFromNode(array);
    }

    private static string? TryReadStringField(JsonElement data, string fieldId)
    {
        if (data.ValueKind == JsonValueKind.Object
            && data.TryGetProperty(fieldId, out var value)
            && value.ValueKind == JsonValueKind.String)
        {
            return value.GetString();
        }

        return null;
    }

    private static JsonElement BuildPatch(JsonElement after, IReadOnlySet<string> changedFieldIds)
    {
        var patch = new JsonObject();
        if (after.ValueKind == JsonValueKind.Object)
        {
            foreach (var fieldId in changedFieldIds)
            {
                if (after.TryGetProperty(fieldId, out var value))
                {
                    patch[fieldId] = JsonNode.Parse(value.GetRawText());
                }
            }
        }

        return JsonElementFromNode(patch);
    }

    private static JsonElement MergePatch(JsonElement before, JsonElement patch)
    {
        var merged = new JsonObject();
        if (before.ValueKind == JsonValueKind.Object)
        {
            foreach (var property in before.EnumerateObject())
            {
                merged[property.Name] = JsonNode.Parse(property.Value.GetRawText());
            }
        }

        if (patch.ValueKind == JsonValueKind.Object)
        {
            foreach (var property in patch.EnumerateObject())
            {
                merged[property.Name] = JsonNode.Parse(property.Value.GetRawText());
            }
        }

        return JsonElementFromNode(merged);
    }

    private static JsonElement BuildAuditPayload(
        OperationDefinition definition,
        JsonElement input,
        JsonElement? output,
        JsonElement? recordBefore,
        JsonElement? recordAfter,
        string? resultCode,
        string? resultMessage,
        string? idempotencyKey)
    {
        var payload = new JsonObject
        {
            ["input"] = JsonNode.Parse(input.GetRawText()),
            ["record"] = new JsonObject
            {
                ["before"] = recordBefore is { } before ? JsonNode.Parse(before.GetRawText()) : null,
                ["after"] = recordAfter is { } after ? JsonNode.Parse(after.GetRawText()) : null
            },
            ["result_code"] = resultCode is null ? null : JsonValue.Create(resultCode),
            ["result_message"] = resultMessage is null ? null : JsonValue.Create(resultMessage),
            ["idempotency_key"] = idempotencyKey is null ? null : JsonValue.Create(idempotencyKey)
        };
        if (output is { } outputElement)
        {
            payload["output"] = JsonNode.Parse(outputElement.GetRawText());
        }

        MaskSensitiveFields(payload, definition.AuditPolicy.SensitiveFields);
        return JsonElementFromNode(payload);
    }

    private static void MaskSensitiveFields(JsonNode? node, IReadOnlyList<string> sensitiveFields)
    {
        if (node is null || sensitiveFields.Count == 0)
        {
            return;
        }

        var sensitive = new HashSet<string>(sensitiveFields, StringComparer.Ordinal);
        MaskNode(node, sensitive);
    }

    private static void MaskNode(JsonNode node, HashSet<string> sensitive)
    {
        switch (node)
        {
            case JsonObject obj:
                foreach (var key in obj.Select(static pair => pair.Key).ToList())
                {
                    if (sensitive.Contains(key))
                    {
                        obj[key] = "***";
                    }
                    else
                    {
                        MaskNodeOrNull(obj[key], sensitive);
                    }
                }

                break;

            case JsonArray array:
                foreach (var item in array)
                {
                    MaskNodeOrNull(item, sensitive);
                }

                break;
        }
    }

    private static void MaskNodeOrNull(JsonNode? node, HashSet<string> sensitive)
    {
        if (node is not null)
        {
            MaskNode(node, sensitive);
        }
    }

    private RecordAuthorizationResult EvaluateRecordAuthorization(
        PrincipalContext principal,
        AuthorizationDecision decision,
        OperationRecordSnapshot snapshot,
        IReadOnlyCollection<string>? fieldsToWrite) =>
        _recordAuthorizationEvaluator.Evaluate(new RecordAuthorizationContext(
            principal,
            decision,
            new RecordAuthorizationResource(
                snapshot.Id,
                snapshot.OwnerDepartmentId,
                snapshot.OwnerUserId,
                snapshot.CreatedBy),
            fieldsToWrite));

    private static IReadOnlyCollection<string> CollectDeclaredEffectFields(OperationDefinition definition) =>
        definition.Effects
            .Select(static effect => effect.FieldId)
            .Where(static fieldId => !string.IsNullOrWhiteSpace(fieldId))
            .Distinct(StringComparer.Ordinal)
            .ToArray();

    private static OperationException BuildRecordAuthorizationException(RecordAuthorizationResult result)
    {
        var fieldDenied = result.DeniedFields.Count > 0
            || string.Equals(result.DenyCode, OperationErrorCodes.FieldForbidden, StringComparison.Ordinal);
        var code = fieldDenied ? OperationErrorCodes.FieldForbidden : OperationErrorCodes.Forbidden;
        var message = string.IsNullOrWhiteSpace(result.DenyMessage)
            ? (fieldDenied
                ? "The principal is not authorized to write one or more target fields."
                : "The principal is not authorized to access the target record.")
            : result.DenyMessage;
        return new OperationException(code, message, 403);
    }

    private static JsonNode? RuleValueToJsonNode(RuleValue value) => value.Kind switch
    {
        RuleValueKind.Null => null,
        RuleValueKind.Bool => JsonValue.Create(value.BoolValue),
        RuleValueKind.Number => JsonValue.Create(value.NumberValue),
        RuleValueKind.String => JsonValue.Create(value.StringValue ?? string.Empty),
        RuleValueKind.List => new JsonArray(value.ListValue.Select(RuleValueToJsonNode).ToArray()),
        _ => throw new OperationException(
            OperationErrorCodes.RuleEvaluationFailed,
            "Effect expression did not produce a concrete value.",
            422)
    };

    private static JsonElement JsonElementFromNode(JsonNode node)
    {
        using var document = JsonDocument.Parse(node.ToJsonString());
        return document.RootElement.Clone();
    }

    private static JsonElement EmptyObject()
    {
        using var document = JsonDocument.Parse("{}");
        return document.RootElement.Clone();
    }

    private static IReadOnlyList<OperationDiagnostic> ConvertDiagnostics(IReadOnlyList<Diagnostic> diagnostics) =>
        diagnostics
            .Select(static diagnostic => new OperationDiagnostic(
                diagnostic.Code,
                diagnostic.Severity switch
                {
                    DiagnosticSeverity.Warning => OperationDiagnosticSeverity.Warning,
                    DiagnosticSeverity.Info => OperationDiagnosticSeverity.Info,
                    _ => OperationDiagnosticSeverity.Error
                },
                diagnostic.Path,
                diagnostic.Message))
            .ToList();
}
