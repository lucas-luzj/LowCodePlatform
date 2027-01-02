using System.Text.Json;
using System.Text.Json.Nodes;
using LowCodePlatform.Authorization.Application.Abstractions;
using LowCodePlatform.Authorization.Contracts;
using LowCodePlatform.BusinessData.Application.Abstractions;
using LowCodePlatform.BusinessData.Contracts;
using LowCodePlatform.Definition.Application.Abstractions;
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

    private const string StateTransitionReplayMessage = "State transition is not allowed.";

    private readonly IOperationDefinitionRepository _definitions;
    private readonly IApplicationRepository _applications;
    private readonly IOperationTransactionRunner _transactions;
    private readonly IAuthorizationPdp _pdp;
    private readonly IApplicationAccessEvaluator _applicationAccessEvaluator;
    private readonly IRecordAuthorizationEvaluator _recordAuthorizationEvaluator;
    private readonly IFieldAccessEvaluator _fieldAccessEvaluator;
    private readonly IRecordIdentityResolver _identityResolver;
    private readonly IBusinessDataWritePort _businessDataWritePort;
    private readonly IWorkflowActionPort _workflowActionPort;
    private readonly IWorkflowTaskInputAuthorizationPort? _workflowTaskInputAuthorizationPort;
    private readonly IWorkflowTaskInputProtector? _workflowTaskInputProtector;
    private readonly IBepDefinitionRepository _bepDefinitions;
    private readonly OperationDefinitionValidator _validator;
    private readonly OperationReplayOutputProjector _replayOutputProjector;
    private readonly IOperationFaultInjector _faultInjector;
    private readonly TimeProvider _timeProvider;

    public OperationRuntime(
        IOperationDefinitionRepository definitions,
        IApplicationRepository applications,
        IOperationTransactionRunner transactions,
        IAuthorizationPdp pdp,
        IApplicationAccessEvaluator applicationAccessEvaluator,
        IRecordAuthorizationEvaluator recordAuthorizationEvaluator,
        IFieldAccessEvaluator fieldAccessEvaluator,
        IRecordIdentityResolver identityResolver,
        IBusinessDataWritePort businessDataWritePort,
        IWorkflowActionPort workflowActionPort,
        IBepDefinitionRepository bepDefinitions,
        OperationDefinitionValidator validator,
        OperationReplayOutputProjector replayOutputProjector,
        IOperationFaultInjector faultInjector,
        TimeProvider timeProvider,
        IWorkflowTaskInputAuthorizationPort? workflowTaskInputAuthorizationPort = null,
        IWorkflowTaskInputProtector? workflowTaskInputProtector = null)
    {
        _definitions = definitions ?? throw new ArgumentNullException(nameof(definitions));
        _applications = applications ?? throw new ArgumentNullException(nameof(applications));
        _transactions = transactions ?? throw new ArgumentNullException(nameof(transactions));
        _pdp = pdp ?? throw new ArgumentNullException(nameof(pdp));
        _applicationAccessEvaluator = applicationAccessEvaluator
            ?? throw new ArgumentNullException(nameof(applicationAccessEvaluator));
        _recordAuthorizationEvaluator = recordAuthorizationEvaluator
            ?? throw new ArgumentNullException(nameof(recordAuthorizationEvaluator));
        _fieldAccessEvaluator = fieldAccessEvaluator
            ?? throw new ArgumentNullException(nameof(fieldAccessEvaluator));
        _identityResolver = identityResolver ?? throw new ArgumentNullException(nameof(identityResolver));
        _businessDataWritePort = businessDataWritePort
            ?? throw new ArgumentNullException(nameof(businessDataWritePort));
        _workflowActionPort = workflowActionPort ?? throw new ArgumentNullException(nameof(workflowActionPort));
        _workflowTaskInputAuthorizationPort = workflowTaskInputAuthorizationPort;
        _workflowTaskInputProtector = workflowTaskInputProtector;
        _bepDefinitions = bepDefinitions ?? throw new ArgumentNullException(nameof(bepDefinitions));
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

        // Application existence, lifecycle and access are checked before resolving the
        // operation definition, preventing archived/unauthorized callers from probing it.
        var application = await _applications.GetByCodeAsync(applicationCode, cancellationToken).ConfigureAwait(false);
        if (application is null || !string.Equals(application.Status, "active", StringComparison.Ordinal))
        {
            throw new OperationException(OperationErrorCodes.NotFound, "The application was not found.", 404);
        }

        var applicationDecision = await _applicationAccessEvaluator.EvaluateAsync(
            command.Principal,
            application.Id,
            application.ApplicationCode,
            cancellationToken).ConfigureAwait(false);
        if (!applicationDecision.Allowed)
        {
            var unavailable = string.Equals(
                applicationDecision.ReasonCode,
                AuthorizationErrorCodes.ServiceUnavailable,
                StringComparison.Ordinal);
            throw new OperationException(
                unavailable ? AuthorizationErrorCodes.ServiceUnavailable : AuthorizationErrorCodes.ApplicationAccessDenied,
                unavailable
                    ? "Authorization service is temporarily unavailable."
                    : "The principal is not authorized to access this application.",
                unavailable ? 503 : 403);
        }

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

        // Workflow actions and Business Action bindings use dedicated durable asynchronous
        // acceptance paths; they must never fall through synchronous CRUD. operation_sequence
        // is finalized by the durable step-receipt executor in the Business Action outbox consumer.
        if (definition.OperationKind is not (
            OperationContractConstants.OperationKindUpdate
            or OperationContractConstants.OperationKindCreate
            or OperationContractConstants.OperationKindDelete
            or OperationContractConstants.OperationKindChildUpdate
            or OperationContractConstants.OperationKindChildDelete
            or OperationContractConstants.OperationKindReplaceChildCollection
            or OperationContractConstants.OperationKindWorkflowStart
            or OperationContractConstants.OperationKindWorkflowTaskAction
            or OperationContractConstants.OperationKindBusinessAction))
        {
            throw new OperationException(
                OperationErrorCodes.Unsupported,
                "This operation kind is not enabled by the current runtime composition.",
                501);
        }

        // 2. Validate input schema.
        var input = request.Input is { } inputElement
                    && inputElement.ValueKind is not (JsonValueKind.Undefined or JsonValueKind.Null)
            ? inputElement.Clone()
            : EmptyObject();
        _validator.ValidateInput(definition.InputSchema, input);

        if (definition.IsCreate && request.TargetRecordId is not null)
        {
            throw new OperationException(
                OperationErrorCodes.InputInvalid,
                "target_record_id must not be provided for create operations.",
                400);
        }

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
        if (applicationId != application.Id)
        {
            throw new OperationException(OperationErrorCodes.NotFound, "The application was not found.", 404);
        }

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
        catch (BusinessDataException exception)
        {
            throw BusinessDataOperationExceptionMapper.Map(exception);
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

        if (string.Equals(definition.OperationKind, OperationContractConstants.OperationKindBusinessAction, StringComparison.Ordinal))
        {
            return await ExecuteBusinessActionAsync(
                definition,
                request,
                command.Principal,
                applicationCode,
                applicationId,
                entity,
                authorizationDecision,
                input,
                inputHash,
                correlationId,
                idempotencyKey,
                cancellationToken).ConfigureAwait(false);
        }

        if (definition.OperationKind is OperationContractConstants.OperationKindWorkflowStart
            or OperationContractConstants.OperationKindWorkflowTaskAction)
        {
            return await ExecuteWorkflowActionAsync(
                definition,
                request,
                command.Principal,
                applicationCode,
                applicationId,
                entity,
                authorizationDecision,
                input,
                inputHash,
                correlationId,
                idempotencyKey,
                cancellationToken).ConfigureAwait(false);
        }

        // 6b. Record-level authorization pre-check (non-locking) before any idempotency
        //     lookup/replay. Write permissions are intentionally checked only for a new
        //     execution, so a read-authorized replay is not denied by a later policy change.
        if (!definition.IsCreate && request.TargetRecordId is { } precheckRecordId)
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
        var newRecordId = definition.IsCreate ? Guid.NewGuid() : (Guid?)null;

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
                    newRecordId,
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
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationException)
        {
            throw;
        }
        catch (BusinessDataException exception)
        {
            throw BusinessDataOperationExceptionMapper.Map(exception);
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
        Guid? newRecordId,
        CancellationToken cancellationToken)
    {
        var targetRecordId = definition.IsCreate ? newRecordId : request.TargetRecordId;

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

        if (definition.IsCreate)
        {
            return await ExecuteCreateInTransactionAsync(
                tx,
                executionId,
                startedAt,
                definition,
                request,
                principal,
                applicationCode,
                applicationId,
                entity,
                authorizationDecision,
                input,
                inputHash,
                idempotencyKey,
                correlationId,
                ruleContext,
                ruleVersions,
                newRecordId ?? throw new OperationException(OperationErrorCodes.Failed, "Create record id was not allocated.", 500),
                idempotencyRecord,
                cancellationToken).ConfigureAwait(false);
        }

        if (definition.IsDelete)
        {
            return await ExecuteDeleteInTransactionAsync(
                tx,
                executionId,
                startedAt,
                definition,
                request,
                principal,
                applicationCode,
                applicationId,
                entity,
                authorizationDecision,
                input,
                inputHash,
                idempotencyKey,
                correlationId,
                ruleContext,
                ruleVersions,
                idempotencyRecord,
                cancellationToken).ConfigureAwait(false);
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

        if (string.Equals(definition.OperationKind, OperationContractConstants.OperationKindChildUpdate, StringComparison.Ordinal))
        {
            return await ExecuteChildUpdateInTransactionAsync(
                tx,
                executionId,
                startedAt,
                definition,
                request,
                principal,
                applicationCode,
                applicationId,
                entity,
                snapshot,
                input,
                inputHash,
                idempotencyKey,
                correlationId,
                ruleVersions,
                idempotencyRecord,
                cancellationToken).ConfigureAwait(false);
        }

        if (string.Equals(definition.OperationKind, OperationContractConstants.OperationKindReplaceChildCollection, StringComparison.Ordinal))
        {
            return await ExecuteReplaceChildCollectionInTransactionAsync(
                tx,
                executionId,
                startedAt,
                definition,
                request,
                principal,
                applicationCode,
                applicationId,
                entity,
                snapshot,
                input,
                inputHash,
                idempotencyKey,
                correlationId,
                ruleVersions,
                idempotencyRecord,
                cancellationToken).ConfigureAwait(false);
        }

        if (string.Equals(definition.OperationKind, OperationContractConstants.OperationKindChildDelete, StringComparison.Ordinal))
        {
            return await ExecuteChildDeleteInTransactionAsync(
                tx,
                executionId,
                startedAt,
                definition,
                request,
                principal,
                applicationCode,
                applicationId,
                entity,
                snapshot,
                input,
                inputHash,
                idempotencyKey,
                correlationId,
                ruleVersions,
                idempotencyRecord,
                cancellationToken).ConfigureAwait(false);
        }

        // Expression contexts never receive raw snapshot values: only fields the principal is
        // allowed to use for computation are visible. Referencing a denied field fails closed.
        var computeSnapshot = BuildComputeView(snapshot.Data, authorizationDecision.FieldPolicies);

        // 6. Preconditions (business rejection, not technical failure).
        foreach (var precondition in definition.Preconditions)
        {
            EnsureComputeReferencesAllowed(authorizationDecision.FieldPolicies, precondition.Expression);
            var evaluation = new RuleEvaluationContext(computeSnapshot, input, ruleContext);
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
                    // AUD-003: never include the current (or target) field value in the rejection
                    // message; it flows into the execution record, audit payload and API result.
                    var message = $"State transition is not allowed for field '{group.Key}'.";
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
                EnsureComputeReferencesAllowed(authorizationDecision.FieldPolicies, rule.Expression);
                var evaluation = new RuleEvaluationContext(computeSnapshot, input, ruleContext);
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

            EnsureComputeReferencesAllowed(authorizationDecision.FieldPolicies, effect.Value);
            var fieldsForEffect = BuildComputeView(JsonElementFromNode(mutableData), authorizationDecision.FieldPolicies);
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
        var computeUpdatedData = BuildComputeView(updatedData, authorizationDecision.FieldPolicies);

        // 10. Invariants (definition invariants + invariant/post_condition rules) on updated data.
        foreach (var invariant in definition.Invariants)
        {
            EnsureComputeReferencesAllowed(authorizationDecision.FieldPolicies, invariant.Expression);
            var evaluation = new RuleEvaluationContext(computeUpdatedData, input, ruleContext);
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
                EnsureComputeReferencesAllowed(authorizationDecision.FieldPolicies, rule.Expression);
                var evaluation = new RuleEvaluationContext(computeUpdatedData, input, ruleContext);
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

        var patch = BuildPatch(updatedData, changedFieldIds);

        // 11. Delegate normalization, reference validation, mapping binding and the physical
        // update to BusinessData while reusing this exact Operation transaction.
        var businessContext = BuildBusinessContext(executionId, principal, correlationId);
        var updated = await UpdateBusinessRecordInTransactionAsync(
            entity,
            new UpdateRecordCommand(
                applicationCode,
                entity.EntityCode,
                snapshot.Id,
                snapshot.Version,
                patch,
                businessContext),
            tx,
            cancellationToken).ConfigureAwait(false);
        var finalData = updated.Data;
        var newVersion = updated.Version;
        var completedAt = _timeProvider.GetUtcNow();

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

    private (string ErrorCode, string Message)? EvaluateActionRules(
        OperationDefinition definition,
        PrincipalContext principal,
        AuthorizationDecision authorizationDecision,
        string correlationId,
        Guid? targetRecordId,
        int? expectedVersion,
        JsonElement? targetData,
        JsonElement input)
    {
        var rawSnapshot = targetData ?? EmptyObject();
        var computeSnapshot = BuildComputeView(rawSnapshot, authorizationDecision.FieldPolicies);
        var ruleContext = BuildRuleContext(
            principal,
            correlationId,
            definition.Target.EntityId,
            targetRecordId,
            expectedVersion);

        foreach (var precondition in definition.Preconditions)
        {
            EnsureComputeReferencesAllowed(authorizationDecision.FieldPolicies, precondition.Expression);
            var evaluation = new RuleEvaluationContext(computeSnapshot, input, ruleContext);
            if (!RuleEvaluator.EvaluateCondition(precondition.Expression, evaluation))
            {
                var message = string.IsNullOrWhiteSpace(precondition.Message)
                    ? $"Precondition '{precondition.PreconditionId}' failed."
                    : precondition.Message;
                return (OperationErrorCodes.PreconditionFailed, message);
            }
        }

        foreach (var phase in PreEffectRulePhases)
        {
            foreach (var rule in definition.RulesInPhase(phase))
            {
                EnsureComputeReferencesAllowed(authorizationDecision.FieldPolicies, rule.Expression);
                var evaluation = new RuleEvaluationContext(computeSnapshot, input, ruleContext);
                if (!RuleEvaluator.EvaluateCondition(rule.Expression, evaluation))
                    return (OperationErrorCodes.RuleEvaluationFailed, $"Rule '{rule.RuleId}' failed.");
            }
        }

        foreach (var invariant in definition.Invariants)
        {
            EnsureComputeReferencesAllowed(authorizationDecision.FieldPolicies, invariant.Expression);
            var evaluation = new RuleEvaluationContext(computeSnapshot, input, ruleContext);
            if (!RuleEvaluator.EvaluateCondition(invariant.Expression, evaluation))
            {
                var message = string.IsNullOrWhiteSpace(invariant.Message)
                    ? $"Invariant '{invariant.InvariantId}' failed."
                    : invariant.Message;
                return (OperationErrorCodes.InvariantViolated, message);
            }
        }

        foreach (var phase in PostEffectRulePhases)
        {
            foreach (var rule in definition.RulesInPhase(phase))
            {
                EnsureComputeReferencesAllowed(authorizationDecision.FieldPolicies, rule.Expression);
                var evaluation = new RuleEvaluationContext(computeSnapshot, input, ruleContext);
                if (!RuleEvaluator.EvaluateCondition(rule.Expression, evaluation))
                    return (OperationErrorCodes.RuleEvaluationFailed, $"Rule '{rule.RuleId}' failed.");
            }
        }

        return null;
    }

    private async Task<OperationExecutionResult> CompleteAcceptedActionRejectedAsync(
        IOperationTransaction tx,
        Guid executionId,
        DateTimeOffset startedAt,
        OperationDefinition definition,
        OperationRequest request,
        PrincipalContext principal,
        string applicationCode,
        Guid applicationId,
        Guid? targetRecordId,
        JsonElement? targetData,
        JsonElement input,
        string inputHash,
        string? idempotencyKey,
        string requestFingerprint,
        string correlationId,
        JsonElement ruleVersions,
        string errorCode,
        string message,
        CancellationToken cancellationToken)
    {
        var completedAt = _timeProvider.GetUtcNow();
        var execution = new OperationExecutionRecord(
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
            Status: OperationContractConstants.ExecutionStatusRejected,
            ResultCode: errorCode,
            ResultMessage: message,
            Output: null,
            CorrelationId: correlationId,
            StartedAt: startedAt,
            CompletedAt: completedAt,
            RuleVersions: ruleVersions);
        await tx.InsertExecutionAsync(execution, cancellationToken).ConfigureAwait(false);

        if (idempotencyKey is not null)
        {
            DateTimeOffset? expiresAt = definition.IdempotencyPolicy.RetentionSeconds is { } retention
                ? startedAt.AddSeconds(retention)
                : null;
            var idempotency = new OperationIdempotencyRecord(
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
                Status: OperationContractConstants.IdempotencyStatusCompleted,
                ExecutionId: executionId,
                CreatedAt: startedAt,
                UpdatedAt: completedAt,
                ExpiresAt: expiresAt);
            await tx.InsertIdempotencyAsync(idempotency, cancellationToken).ConfigureAwait(false);
        }

        var auditId = Guid.NewGuid();
        var auditPayload = BuildAuditPayload(
            definition,
            input,
            null,
            targetData,
            targetData,
            errorCode,
            message,
            idempotencyKey);
        var faultContext = new OperationFaultContext(
            executionId,
            applicationCode,
            definition.OperationId,
            definition.Version,
            targetRecordId,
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
            targetRecordId,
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
            Error = new OperationExecutionError { Code = errorCode, Message = message },
            IdempotencyReplayed = false,
            CorrelationId = correlationId,
            AuditId = auditId,
            Events = [],
            CompletedAt = completedAt
        };
    }

    private async Task<OperationExecutionResult> ExecuteBusinessActionAsync(
        OperationDefinition definition,
        OperationRequest request,
        PrincipalContext principal,
        string applicationCode,
        Guid applicationId,
        ResolvedEntityDefinition entity,
        AuthorizationDecision authorizationDecision,
        JsonElement input,
        string inputHash,
        string correlationId,
        string? idempotencyKey,
        CancellationToken cancellationToken)
    {
        var action = definition.BusinessAction;
        var binding = action?.ActionBinding;
        if (action is null || binding is null)
        {
            throw new OperationException(
                OperationErrorCodes.DefinitionInvalid,
                "business_action requires an action_binding.",
                422);
        }

        var isBepBinding = string.Equals(binding.Type, "bep", StringComparison.Ordinal);
        var isSequenceBinding = string.Equals(binding.Type, "operation_sequence", StringComparison.Ordinal);
        if (!isBepBinding && !isSequenceBinding)
        {
            throw new OperationException(
                OperationErrorCodes.Unsupported,
                "The Business Action binding type is not enabled by this runtime.",
                501);
        }

        var supportedFailurePolicy = isBepBinding
            ? action.FailurePolicy is null or "fail"
            : action.FailurePolicy is "fail" or "reject" or "compensate";
        if ((isBepBinding && string.IsNullOrWhiteSpace(binding.BepId))
            || (isSequenceBinding && (binding.Steps is null || binding.Steps.Count is < 1 or > OperationContractConstants.OperationSequenceMaxSteps))
            || !definition.Capabilities.Contains("business_action", StringComparer.Ordinal)
            || definition.Effects.Count > 0
            || definition.StateTransitions.Count > 0
            || definition.DomainEvents.Count > 0
            || definition.AggregateMutations.Count > 0
            || definition.ChildCollections.Count > 0
            || (isBepBinding
                && !string.Equals(definition.CompensationPolicy.Mode, OperationContractConstants.CompensationModeNone, StringComparison.Ordinal))
            || !supportedFailurePolicy)
        {
            throw new OperationException(
                OperationErrorCodes.Unsupported,
                "This Business Action runtime slice requires a supported binding without parent-side effects, state transitions, custom domain events or top-level compensation.",
                501);
        }

        if (input.ValueKind == JsonValueKind.Object
            && input.TryGetProperty("business_key", out var businessKey)
            && businessKey.ValueKind is not (JsonValueKind.String or JsonValueKind.Null))
        {
            throw new OperationException(
                OperationErrorCodes.InputInvalid,
                "Business Action business_key must be a string or null.",
                400);
        }

        var targetRecordId = request.TargetRecordId;
        if (targetRecordId is { } precheckRecordId)
        {
            var precheckSnapshot = await _transactions.ExecuteAsync(
                (tx, token) => tx.GetRecordSnapshotAsync(
                    applicationId,
                    entity.EntityDbId,
                    precheckRecordId,
                    token),
                cancellationToken).ConfigureAwait(false);
            if (precheckSnapshot is null)
            {
                throw new OperationException(
                    OperationErrorCodes.TargetNotFound,
                    "The Business Action target record was not found.",
                    404);
            }

            var precheckAuthorization = EvaluateRecordAuthorization(
                principal,
                authorizationDecision,
                precheckSnapshot,
                fieldsToWrite: null);
            if (!precheckAuthorization.Allowed)
                throw BuildRecordAuthorizationException(precheckAuthorization);
        }

        var requestFingerprint = OperationInputHasher.ComputeRequestFingerprint(
            applicationId,
            definition.OperationId,
            definition.Version,
            principal.PrincipalId,
            principal.ActiveDepartmentId,
            targetRecordId,
            request.ExpectedVersion,
            input);

        if (idempotencyKey is not null)
        {
            var existing = await _transactions.ExecuteAsync(
                (tx, token) => tx.FindIdempotencyByKeyAsync(
                    applicationId,
                    definition.OperationId,
                    definition.Version,
                    principal.PrincipalId,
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
                if (decision.IsConflict || existing.TargetRecordId != targetRecordId)
                {
                    throw new OperationException(
                        OperationErrorCodes.IdempotencyConflict,
                        "The idempotency key is already bound to a different Business Action request.",
                        409);
                }

                if (decision.Kind == IdempotencyDecisionKind.InProgress)
                    return BuildInProgressResult(existing.ExecutionId, definition, correlationId);

                if (decision.IsReplay)
                {
                    return await LoadAsyncActionReplayAsync(
                        existing,
                        definition,
                        principal,
                        applicationId,
                        targetRecordId,
                        OperationContractConstants.BusinessActionAcceptedResultCode,
                        correlationId,
                        cancellationToken).ConfigureAwait(false);
                }
            }
        }

        BepDefinitionRecord? bepDefinition = null;
        if (isBepBinding)
        {
            bepDefinition = await _bepDefinitions.GetPublishedAsync(
                applicationCode,
                binding.BepId!,
                binding.BepVersion,
                cancellationToken).ConfigureAwait(false);
            if (bepDefinition is null
                || bepDefinition.Document is null
                || bepDefinition.Version < 1
                || !string.Equals(bepDefinition.BepId, binding.BepId, StringComparison.Ordinal)
                || bepDefinition.ApplicationDbId != applicationId)
            {
                throw new OperationException(
                    OperationErrorCodes.NotPublished,
                    "The Business Action's pinned published BEP version is unavailable.",
                    422);
            }
        }

        var requiresRecordVersion = string.Equals(
            definition.ConcurrencyPolicy.Mode,
            OperationContractConstants.ConcurrencyModeVersion,
            StringComparison.Ordinal)
            || string.Equals(
                definition.ConcurrencyPolicy.Mode,
                OperationContractConstants.ConcurrencyModeEtag,
                StringComparison.Ordinal);
        if (request.ExpectedVersion is not null && targetRecordId is null)
        {
            throw new OperationException(
                OperationErrorCodes.ConcurrencyConflict,
                "expected_version requires an associated business record.",
                409);
        }

        if (requiresRecordVersion && request.ExpectedVersion is null)
        {
            throw new OperationException(
                OperationErrorCodes.ConcurrencyConflict,
                "This Workflow action requires expected_version for an associated business record.",
                409);
        }

        var startedAt = _timeProvider.GetUtcNow();
        var executionId = Guid.NewGuid();
        var ruleVersions = BuildRuleVersions(definition);
        var contextNode = new JsonObject
        {
            ["target_entity_id"] = definition.Target.EntityId,
            ["operation_execution_id"] = executionId.ToString("D")
        };
        if (targetRecordId is { } recordId)
            contextNode["target_record_id"] = recordId.ToString("D");

        var payloadNode = new JsonObject
        {
            ["application_code"] = applicationCode,
            ["input"] = JsonNode.Parse(input.GetRawText()),
            ["context"] = contextNode,
            ["operation_execution_id"] = executionId.ToString("D"),
            ["correlation_id"] = correlationId
        };
        if (bepDefinition is not null)
        {
            payloadNode["bep_id"] = bepDefinition.BepId;
            payloadNode["bep_version"] = bepDefinition.Version;
        }
        if (input.ValueKind == JsonValueKind.Object
            && input.TryGetProperty("business_key", out var inputBusinessKey)
            && inputBusinessKey.ValueKind == JsonValueKind.String)
        {
            payloadNode["business_key"] = inputBusinessKey.GetString();
        }

        var payload = JsonElementFromNode(payloadNode);
        var emittedEvent = new OperationEmittedEvent
        {
            EventType = OperationContractConstants.BusinessActionExecuteRequestedEvent,
            Payload = payload
        };

        try
        {
            return await _transactions.ExecuteAsync(
                async (tx, token) =>
                {
                    OperationRecordSnapshot? targetSnapshot = null;
                    if (targetRecordId is { } recordId)
                    {
                        targetSnapshot = await tx.LockRecordAsync(
                            applicationId,
                            entity.EntityDbId,
                            recordId,
                            token).ConfigureAwait(false);
                        if (targetSnapshot is null)
                        {
                            throw new OperationException(
                                OperationErrorCodes.TargetNotFound,
                                "The Business Action target record was not found.",
                                404);
                        }

                        if (request.ExpectedVersion is { } expectedRecordVersion
                            && targetSnapshot.Version != expectedRecordVersion)
                        {
                            throw new OperationException(
                                OperationErrorCodes.ConcurrencyConflict,
                                $"Expected version {expectedRecordVersion} does not match the current version {targetSnapshot.Version}.",
                                409);
                        }

                        var recordAuthorization = EvaluateRecordAuthorization(
                            principal,
                            authorizationDecision,
                            targetSnapshot,
                            fieldsToWrite: null);
                        if (!recordAuthorization.Allowed)
                            throw BuildRecordAuthorizationException(recordAuthorization);

                        if (request.ExpectedVersion is { } expectedVersion
                            && targetSnapshot.Version != expectedVersion)
                        {
                            throw new OperationException(
                                OperationErrorCodes.ConcurrencyConflict,
                                "The Business Action target record version has changed.",
                                409);
                        }
                    }

                    var ruleRejection = EvaluateActionRules(
                        definition,
                        principal,
                        authorizationDecision,
                        correlationId,
                        targetRecordId,
                        request.ExpectedVersion,
                        targetSnapshot?.Data,
                        input);
                    if (ruleRejection is { } rejection)
                    {
                        return await CompleteAcceptedActionRejectedAsync(
                            tx,
                            executionId,
                            startedAt,
                            definition,
                            request,
                            principal,
                            applicationCode,
                            applicationId,
                            targetRecordId,
                            targetSnapshot?.Data,
                            input,
                            inputHash,
                            idempotencyKey,
                            requestFingerprint,
                            correlationId,
                            ruleVersions,
                            rejection.ErrorCode,
                            rejection.Message,
                            token).ConfigureAwait(false);
                    }

                    var execution = new OperationExecutionRecord(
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
                        Status: OperationContractConstants.ExecutionStatusAccepted,
                        ResultCode: OperationContractConstants.BusinessActionAcceptedResultCode,
                        ResultMessage: "Business Action accepted.",
                        Output: null,
                        CorrelationId: correlationId,
                        StartedAt: startedAt,
                        CompletedAt: null,
                        RuleVersions: ruleVersions);
                    await tx.InsertExecutionAsync(execution, token).ConfigureAwait(false);

                    if (idempotencyKey is not null)
                    {
                        DateTimeOffset? expiresAt = definition.IdempotencyPolicy.RetentionSeconds is { } retention
                            ? startedAt.AddSeconds(retention)
                            : null;
                        var idempotency = new OperationIdempotencyRecord(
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
                            Status: OperationContractConstants.IdempotencyStatusCompleted,
                            ExecutionId: executionId,
                            CreatedAt: startedAt,
                            UpdatedAt: startedAt,
                            ExpiresAt: expiresAt);
                        await tx.InsertIdempotencyAsync(idempotency, token).ConfigureAwait(false);
                    }

                    var auditId = Guid.NewGuid();
                    var auditPayload = BuildAuditPayload(
                        definition,
                        input,
                        null,
                        targetSnapshot?.Data,
                        targetSnapshot?.Data,
                        null,
                        null,
                        idempotencyKey);
                    var faultContext = new OperationFaultContext(
                        executionId,
                        applicationCode,
                        definition.OperationId,
                        definition.Version,
                        targetRecordId,
                        principal.PrincipalId,
                        OperationContractConstants.ExecutionStatusAccepted);
                    await WriteAuditAsync(
                        tx,
                        auditId,
                        startedAt,
                        executionId,
                        applicationId,
                        definition,
                        principal,
                        targetRecordId,
                        applicationCode,
                        correlationId,
                        inputHash,
                        ruleVersions,
                        auditPayload,
                        OperationContractConstants.ExecutionStatusAccepted,
                        token).ConfigureAwait(false);
                    var outboxRecord = new OperationOutboxRecord(
                        Guid.NewGuid(),
                        executionId,
                        applicationId,
                        OperationContractConstants.BusinessActionExecuteRequestedEvent,
                        "business_action",
                        executionId,
                        payload,
                        correlationId,
                        startedAt);
                    await WriteOutboxAsync(tx, [outboxRecord], faultContext, token).ConfigureAwait(false);
                    await InvokeCommitAsync(faultContext, token).ConfigureAwait(false);

                    return new OperationExecutionResult
                    {
                        ExecutionId = executionId,
                        Status = OperationContractConstants.ExecutionStatusAccepted,
                        OperationId = definition.OperationId,
                        OperationVersion = definition.Version,
                        Output = null,
                        Error = null,
                        IdempotencyReplayed = false,
                        CorrelationId = correlationId,
                        AuditId = auditId,
                        Events = [emittedEvent],
                        CompletedAt = null
                    };
                },
                cancellationToken).ConfigureAwait(false);
        }
        catch (IdempotencyClaimConflictException)
        {
            if (idempotencyKey is null)
                throw;

            var existing = await _transactions.ExecuteAsync(
                (tx, token) => tx.FindIdempotencyByKeyAsync(
                    applicationId,
                    definition.OperationId,
                    definition.Version,
                    principal.PrincipalId,
                    idempotencyKey,
                    token),
                cancellationToken).ConfigureAwait(false)
                ?? throw new OperationException(
                    OperationErrorCodes.Failed,
                    "The Business Action idempotency claim could not be resolved.",
                    500);

            var decision = OperationIdempotencyEvaluator.Evaluate(
                ToIdempotencySnapshot(existing),
                definition.OperationId,
                definition.Version,
                idempotencyKey,
                requestFingerprint);
            if (decision.IsConflict || existing.TargetRecordId != targetRecordId)
            {
                throw new OperationException(
                    OperationErrorCodes.IdempotencyConflict,
                    "The idempotency key is already bound to a different Business Action request.",
                    409);
            }

            if (decision.Kind == IdempotencyDecisionKind.InProgress)
                return BuildInProgressResult(existing.ExecutionId, definition, correlationId);

            return await LoadAsyncActionReplayAsync(
                existing,
                definition,
                principal,
                applicationId,
                targetRecordId,
                OperationContractConstants.BusinessActionAcceptedResultCode,
                correlationId,
                cancellationToken).ConfigureAwait(false);
        }
    }

    private async Task<OperationExecutionResult> ExecuteWorkflowActionAsync(
        OperationDefinition definition,
        OperationRequest request,
        PrincipalContext principal,
        string applicationCode,
        Guid applicationId,
        ResolvedEntityDefinition entity,
        AuthorizationDecision authorizationDecision,
        JsonElement input,
        string inputHash,
        string correlationId,
        string? idempotencyKey,
        CancellationToken cancellationToken)
    {
        if (definition.WorkflowBinding is null
            || !definition.Capabilities.Contains("workflow_actions", StringComparer.Ordinal)
            || definition.Effects.Count > 0
            || definition.StateTransitions.Count > 0
            || definition.DomainEvents.Count > 0
            || !string.Equals(definition.CompensationPolicy.Mode, OperationContractConstants.CompensationModeNone, StringComparison.Ordinal)
            || definition.AggregateMutations.Count > 0
            || definition.ChildCollections.Count > 0)
        {
            throw new OperationException(
                OperationErrorCodes.Unsupported,
                "Workflow action definitions with effects, state transitions, child mutations or custom domain events are not enabled by this acceptance pipeline.",
                501);
        }

        var isStart = string.Equals(
            definition.OperationKind,
            OperationContractConstants.OperationKindWorkflowStart,
            StringComparison.Ordinal);
        var binding = definition.WorkflowBinding;
        Guid? targetRecordId = request.TargetRecordId;
        WorkflowTaskAuthorizationTarget? taskTarget = null;
        var taskExpectedVersion = (int?)null;
        JsonElement? taskInputForCompletion = null;

        if (isStart
            && input.ValueKind == JsonValueKind.Object
            && input.TryGetProperty("business_key", out var startBusinessKey)
            && startBusinessKey.ValueKind is not (JsonValueKind.String or JsonValueKind.Null))
        {
            throw new OperationException(
                OperationErrorCodes.InputInvalid,
                "Workflow start business_key must be a string or null.",
                400);
        }

        if (!isStart)
        {
            if (input.ValueKind != JsonValueKind.Object
                || !input.TryGetProperty("task_id", out var taskIdElement)
                || taskIdElement.ValueKind != JsonValueKind.String
                || !Guid.TryParse(taskIdElement.GetString(), out var taskId)
                || taskId == Guid.Empty
                || !input.TryGetProperty("expected_version", out var expectedVersionElement)
                || expectedVersionElement.ValueKind != JsonValueKind.Number
                || !expectedVersionElement.TryGetInt32(out var parsedExpectedVersion)
                || parsedExpectedVersion < 1)
            {
                throw new OperationException(
                    OperationErrorCodes.InputInvalid,
                    "workflow_task_action requires task_id and a positive expected_version in input.",
                    400);
            }

            taskExpectedVersion = parsedExpectedVersion;
            taskTarget = await _workflowActionPort.ResolveTaskTargetAsync(
                applicationId,
                taskId,
                principal,
                cancellationToken).ConfigureAwait(false);
            if (taskTarget is null
                || taskTarget.ApplicationId != applicationId
                || !string.Equals(taskTarget.WorkflowId, binding.WorkflowId, StringComparison.Ordinal)
                || (binding.WorkflowVersion is { } requestedWorkflowVersion
                    && requestedWorkflowVersion != taskTarget.WorkflowVersion)
                || (taskTarget.TargetEntityId is not null
                    && !string.Equals(taskTarget.TargetEntityId, definition.Target.EntityId, StringComparison.Ordinal)))
            {
                throw new OperationException(
                    OperationErrorCodes.TargetNotFound,
                    "The workflow task target is unavailable or does not match the pinned operation binding.",
                    404);
            }

            targetRecordId = taskTarget.TargetRecordId;
            if (request.TargetRecordId is { } requestedRecordId && requestedRecordId != targetRecordId)
            {
                throw new OperationException(
                    OperationErrorCodes.TargetNotFound,
                    "target_record_id does not match the workflow task's associated record.",
                    404);
            }

            if (targetRecordId is not null && taskTarget.TargetEntityId is null)
            {
                throw new OperationException(
                    OperationErrorCodes.TargetNotFound,
                    "The workflow task's associated record entity is unavailable.",
                    404);
            }

            if (string.Equals(binding.Action, "complete", StringComparison.Ordinal))
            {
                JsonElement taskInput;
                if (input.TryGetProperty("input", out var suppliedTaskInput)
                    && suppliedTaskInput.ValueKind is not (JsonValueKind.Null or JsonValueKind.Undefined))
                {
                    if (suppliedTaskInput.ValueKind != JsonValueKind.Object)
                    {
                        throw new OperationException(
                            OperationErrorCodes.InputInvalid,
                            "Workflow task input must be a JSON object.",
                            400);
                    }

                    taskInput = suppliedTaskInput.Clone();
                }
                else
                {
                    taskInput = EmptyObject();
                }

                if (taskTarget.TaskInputSchema is { } taskInputSchema
                    && taskInputSchema.ValueKind is not (JsonValueKind.Null or JsonValueKind.Undefined))
                {
                    _validator.ValidateInput(taskInputSchema, taskInput);
                }
                else if (taskInput.EnumerateObject().Any())
                {
                    throw new OperationException(
                        OperationErrorCodes.InputInvalid,
                        "The pinned Workflow task has no input schema for non-empty completion input.",
                        422);
                }

                taskInputForCompletion = taskInput;

                if (_workflowTaskInputAuthorizationPort is not null)
                {
                    await _workflowTaskInputAuthorizationPort.ValidateAsync(
                        applicationCode,
                        definition.Authorization.Action,
                        applicationId,
                        taskTarget,
                        taskInput,
                        principal,
                        authorizationDecision,
                        cancellationToken).ConfigureAwait(false);
                }
                else if ((taskTarget.InputPropertyBindings ?? []).Any(binding =>
                    string.Equals(binding.Kind, "entity_field", StringComparison.Ordinal)))
                {
                    throw AuthorizationException.Forbidden(
                        AuthorizationErrorCodes.Forbidden,
                        "Workflow task entity-field authorization is unavailable.");
                }
            }
            else if (input.TryGetProperty("input", out _))
            {
                throw new OperationException(
                    OperationErrorCodes.InputInvalid,
                    "Only Workflow task complete actions may supply task input.",
                    400);
            }

            if (string.Equals(binding.Action, "reject", StringComparison.Ordinal))
            {
                if (input.TryGetProperty("reason", out var taskReason)
                    && taskReason.ValueKind is not (JsonValueKind.String or JsonValueKind.Null))
                {
                    throw new OperationException(
                        OperationErrorCodes.InputInvalid,
                        "Workflow task rejection reason must be a string or null.",
                        400);
                }
            }
            else if (input.TryGetProperty("reason", out _))
            {
                throw new OperationException(
                    OperationErrorCodes.InputInvalid,
                    "Only Workflow task reject actions may supply a reason.",
                    400);
            }

            if (string.Equals(binding.Action, "transfer", StringComparison.Ordinal))
            {
                if (!input.TryGetProperty("to_principal_id", out var transferTarget)
                    || transferTarget.ValueKind != JsonValueKind.String
                    || !Guid.TryParse(transferTarget.GetString(), out var transferPrincipalId)
                    || transferPrincipalId == Guid.Empty)
                {
                    throw new OperationException(
                        OperationErrorCodes.InputInvalid,
                        "Workflow task transfer requires a valid to_principal_id.",
                        400);
                }
            }
            else if (input.TryGetProperty("to_principal_id", out _))
            {
                throw new OperationException(
                    OperationErrorCodes.InputInvalid,
                    "Only Workflow task transfer actions may supply to_principal_id.",
                    400);
            }
        }

        var requiresRecordVersion = string.Equals(
            definition.ConcurrencyPolicy.Mode,
            OperationContractConstants.ConcurrencyModeVersion,
            StringComparison.Ordinal)
            || string.Equals(
                definition.ConcurrencyPolicy.Mode,
                OperationContractConstants.ConcurrencyModeEtag,
                StringComparison.Ordinal);
        if (request.ExpectedVersion is not null && targetRecordId is null)
        {
            throw new OperationException(
                OperationErrorCodes.ConcurrencyConflict,
                "expected_version requires an associated business record.",
                409);
        }

        if (requiresRecordVersion && request.ExpectedVersion is null)
        {
            throw new OperationException(
                OperationErrorCodes.ConcurrencyConflict,
                "This Workflow action requires expected_version for an associated business record.",
                409);
        }

        if (targetRecordId is { } precheckTargetRecordId)
        {
            var precheckSnapshot = await _transactions.ExecuteAsync(
                (tx, token) => tx.GetRecordSnapshotAsync(
                    applicationId,
                    entity.EntityDbId,
                    precheckTargetRecordId,
                    token),
                cancellationToken).ConfigureAwait(false);
            if (precheckSnapshot is null)
            {
                throw new OperationException(
                    OperationErrorCodes.TargetNotFound,
                    "The workflow action's associated business record was not found.",
                    404);
            }

            var precheckAuthorization = EvaluateRecordAuthorization(
                principal,
                authorizationDecision,
                precheckSnapshot,
                fieldsToWrite: null);
            if (!precheckAuthorization.Allowed)
            {
                throw BuildRecordAuthorizationException(precheckAuthorization);
            }
        }

        var requestFingerprint = OperationInputHasher.ComputeRequestFingerprint(
            applicationId,
            definition.OperationId,
            definition.Version,
            principal.PrincipalId,
            principal.ActiveDepartmentId,
            targetRecordId,
            request.ExpectedVersion,
            input);

        if (idempotencyKey is not null)
        {
            var existing = await _transactions.ExecuteAsync(
                (tx, token) => tx.FindIdempotencyByKeyAsync(
                    applicationId,
                    definition.OperationId,
                    definition.Version,
                    principal.PrincipalId,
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
                if (decision.IsConflict || existing.TargetRecordId != targetRecordId)
                {
                    throw new OperationException(
                        OperationErrorCodes.IdempotencyConflict,
                        "The idempotency key is already bound to a different workflow action request.",
                        409);
                }

                if (decision.Kind == IdempotencyDecisionKind.InProgress)
                {
                    return BuildInProgressResult(existing.ExecutionId, definition, correlationId);
                }

                if (decision.IsReplay)
                {
                    return await LoadAsyncActionReplayAsync(
                        existing,
                        definition,
                        principal,
                        applicationId,
                        targetRecordId,
                        OperationContractConstants.WorkflowAcceptedResultCode,
                        correlationId,
                        cancellationToken).ConfigureAwait(false);
                }
            }
        }

        int workflowVersion;
        if (isStart)
        {
            var resolvedVersion = await _workflowActionPort.ResolvePublishedWorkflowVersionAsync(
                applicationId,
                applicationCode,
                binding.WorkflowId,
                binding.WorkflowVersion,
                cancellationToken).ConfigureAwait(false);
            if (resolvedVersion is not { } version || version < 1)
            {
                throw new OperationException(
                    OperationErrorCodes.NotPublished,
                    "The pinned published Workflow version is unavailable.",
                    422);
            }

            workflowVersion = version;
        }
        else
        {
            workflowVersion = taskTarget!.WorkflowVersion;
            if (taskTarget.TaskVersion != taskExpectedVersion)
            {
                throw new OperationException(
                    OperationErrorCodes.WorkflowTaskConflict,
                    "The Workflow task version has changed.",
                    409);
            }
        }

        var startedAt = _timeProvider.GetUtcNow();
        var executionId = Guid.NewGuid();
        var ruleVersions = BuildRuleVersions(definition);
        var eventType = isStart
            ? OperationContractConstants.WorkflowStartRequestedEvent
            : OperationContractConstants.WorkflowTaskActionRequestedEvent;
        var eventPayloadNode = isStart
            ? BuildWorkflowStartEventPayload(
                applicationCode,
                binding.WorkflowId,
                workflowVersion,
                definition.Target.EntityId,
                targetRecordId,
                input,
                executionId,
                idempotencyKey,
                correlationId)
            : BuildWorkflowTaskActionEventPayload(
                applicationCode,
                binding.WorkflowId,
                workflowVersion,
                binding.Action!,
                input,
                taskInputForCompletion is { } completedTaskInput
                    ? (_workflowTaskInputProtector
                        ?? throw new OperationException(
                            OperationErrorCodes.Unsupported,
                            "Workflow task input encryption is not configured.",
                            503)).Protect(completedTaskInput, applicationId, executionId)
                    : null,
                executionId,
                correlationId);
        var eventPayload = JsonElementFromNode(eventPayloadNode);
        var emittedEvent = new OperationEmittedEvent
        {
            EventType = eventType,
            Payload = eventPayload
        };

        try
        {
            return await _transactions.ExecuteAsync(
                async (tx, token) =>
                {
                    OperationRecordSnapshot? targetSnapshot = null;
                    if (targetRecordId is { } recordId)
                    {
                        targetSnapshot = await tx.LockRecordAsync(
                            applicationId,
                            entity.EntityDbId,
                            recordId,
                            token).ConfigureAwait(false);
                        if (targetSnapshot is null)
                        {
                            throw new OperationException(
                                OperationErrorCodes.TargetNotFound,
                                "The workflow action's associated business record was not found.",
                                404);
                        }

                        var recordAuthorization = EvaluateRecordAuthorization(
                            principal,
                            authorizationDecision,
                            targetSnapshot,
                            fieldsToWrite: null);
                        if (!recordAuthorization.Allowed)
                        {
                            throw BuildRecordAuthorizationException(recordAuthorization);
                        }

                        if (request.ExpectedVersion is { } expectedRecordVersion
                            && targetSnapshot.Version != expectedRecordVersion)
                        {
                            throw new OperationException(
                                OperationErrorCodes.ConcurrencyConflict,
                                "The workflow action target record version has changed.",
                                409);
                        }
                    }

                    var ruleRejection = EvaluateActionRules(
                        definition,
                        principal,
                        authorizationDecision,
                        correlationId,
                        targetRecordId,
                        request.ExpectedVersion,
                        targetSnapshot?.Data,
                        input);
                    if (ruleRejection is { } rejection)
                    {
                        return await CompleteAcceptedActionRejectedAsync(
                            tx,
                            executionId,
                            startedAt,
                            definition,
                            request,
                            principal,
                            applicationCode,
                            applicationId,
                            targetRecordId,
                            targetSnapshot?.Data,
                            input,
                            inputHash,
                            idempotencyKey,
                            requestFingerprint,
                            correlationId,
                            ruleVersions,
                            rejection.ErrorCode,
                            rejection.Message,
                            token).ConfigureAwait(false);
                    }

                    var execution = new OperationExecutionRecord(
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
                        Status: OperationContractConstants.ExecutionStatusAccepted,
                        ResultCode: OperationContractConstants.WorkflowAcceptedResultCode,
                        ResultMessage: "Workflow action accepted.",
                        Output: null,
                        CorrelationId: correlationId,
                        StartedAt: startedAt,
                        CompletedAt: null,
                        RuleVersions: ruleVersions);
                    await tx.InsertExecutionAsync(execution, token).ConfigureAwait(false);

                    if (idempotencyKey is not null)
                    {
                        DateTimeOffset? expiresAt = definition.IdempotencyPolicy.RetentionSeconds is { } retention
                            ? startedAt.AddSeconds(retention)
                            : null;
                        var idempotency = new OperationIdempotencyRecord(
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
                            Status: OperationContractConstants.IdempotencyStatusCompleted,
                            ExecutionId: executionId,
                            CreatedAt: startedAt,
                            UpdatedAt: startedAt,
                            ExpiresAt: expiresAt);
                        await tx.InsertIdempotencyAsync(idempotency, token).ConfigureAwait(false);
                    }

                    var auditId = Guid.NewGuid();
                    var auditPayload = BuildAuditPayload(
                        definition,
                        input,
                        null,
                        targetSnapshot?.Data,
                        targetSnapshot?.Data,
                        null,
                        null,
                        idempotencyKey);
                    var faultContext = new OperationFaultContext(
                        executionId,
                        applicationCode,
                        definition.OperationId,
                        definition.Version,
                        targetRecordId,
                        principal.PrincipalId,
                        OperationContractConstants.ExecutionStatusAccepted);
                    await WriteAuditAsync(
                        tx,
                        auditId,
                        startedAt,
                        executionId,
                        applicationId,
                        definition,
                        principal,
                        targetRecordId,
                        applicationCode,
                        correlationId,
                        inputHash,
                        ruleVersions,
                        auditPayload,
                        OperationContractConstants.ExecutionStatusAccepted,
                        token).ConfigureAwait(false);
                    var outboxRecord = new OperationOutboxRecord(
                        Guid.NewGuid(),
                        executionId,
                        applicationId,
                        eventType,
                        "workflow",
                        executionId,
                        eventPayload,
                        correlationId,
                        startedAt);
                    await WriteOutboxAsync(tx, [outboxRecord], faultContext, token).ConfigureAwait(false);
                    await InvokeCommitAsync(faultContext, token).ConfigureAwait(false);

                    return new OperationExecutionResult
                    {
                        ExecutionId = executionId,
                        Status = OperationContractConstants.ExecutionStatusAccepted,
                        OperationId = definition.OperationId,
                        OperationVersion = definition.Version,
                        Output = null,
                        Error = null,
                        IdempotencyReplayed = false,
                        CorrelationId = correlationId,
                        AuditId = auditId,
                        Events = [emittedEvent],
                        CompletedAt = null
                    };
                },
                cancellationToken).ConfigureAwait(false);
        }
        catch (IdempotencyClaimConflictException)
        {
            if (idempotencyKey is null)
                throw;

            var existing = await _transactions.ExecuteAsync(
                (tx, token) => tx.FindIdempotencyByKeyAsync(
                    applicationId,
                    definition.OperationId,
                    definition.Version,
                    principal.PrincipalId,
                    idempotencyKey,
                    token),
                cancellationToken).ConfigureAwait(false)
                ?? throw new OperationException(
                    OperationErrorCodes.Failed,
                    "The workflow action idempotency claim could not be resolved.",
                    500);

            var decision = OperationIdempotencyEvaluator.Evaluate(
                ToIdempotencySnapshot(existing),
                definition.OperationId,
                definition.Version,
                idempotencyKey,
                requestFingerprint);
            if (decision.IsConflict || existing.TargetRecordId != targetRecordId)
            {
                throw new OperationException(
                    OperationErrorCodes.IdempotencyConflict,
                    "The idempotency key is already bound to a different workflow action request.",
                    409);
            }

            if (decision.Kind == IdempotencyDecisionKind.InProgress)
                return BuildInProgressResult(existing.ExecutionId, definition, correlationId);

            return await LoadAsyncActionReplayAsync(
                existing,
                definition,
                principal,
                applicationId,
                targetRecordId,
                OperationContractConstants.WorkflowAcceptedResultCode,
                correlationId,
                cancellationToken).ConfigureAwait(false);
        }
    }

    private async Task<OperationExecutionResult> LoadAsyncActionReplayAsync(
        OperationIdempotencyRecord idempotency,
        OperationDefinition definition,
        PrincipalContext principal,
        Guid applicationId,
        Guid? targetRecordId,
        string acceptedResultCode,
        string correlationId,
        CancellationToken cancellationToken)
    {
        return await _transactions.ExecuteAsync(
            async (tx, token) =>
            {
                var execution = await tx.GetExecutionAsync(idempotency.ExecutionId, token).ConfigureAwait(false)
                    ?? throw new OperationException(
                        OperationErrorCodes.Failed,
                        "The accepted asynchronous Operation execution record was not found.",
                        500);
                var accepted = string.Equals(
                    execution.Status,
                    OperationContractConstants.ExecutionStatusAccepted,
                    StringComparison.Ordinal)
                    && string.Equals(execution.ResultCode, acceptedResultCode, StringComparison.Ordinal);
                var rejected = string.Equals(
                    execution.Status,
                    OperationContractConstants.ExecutionStatusRejected,
                    StringComparison.Ordinal)
                    && (execution.ResultCode is OperationErrorCodes.PreconditionFailed
                        or OperationErrorCodes.RuleEvaluationFailed
                        or OperationErrorCodes.InvariantViolated);
                var isWorkflowAction = string.Equals(
                    acceptedResultCode,
                    OperationContractConstants.WorkflowAcceptedResultCode,
                    StringComparison.Ordinal);
                var isBusinessAction = string.Equals(
                    acceptedResultCode,
                    OperationContractConstants.BusinessActionAcceptedResultCode,
                    StringComparison.Ordinal);
                var succeeded = (isWorkflowAction
                        && string.Equals(execution.Status, OperationContractConstants.ExecutionStatusSucceeded, StringComparison.Ordinal)
                        && string.Equals(execution.ResultCode, OperationContractConstants.WorkflowActionSucceededResultCode, StringComparison.Ordinal))
                    || (isBusinessAction
                        && string.Equals(execution.Status, OperationContractConstants.ExecutionStatusSucceeded, StringComparison.Ordinal)
                        && (string.Equals(execution.ResultCode, OperationContractConstants.BusinessActionStartedResultCode, StringComparison.Ordinal)
                            || string.Equals(execution.ResultCode, OperationContractConstants.BusinessActionSequenceCompletedResultCode, StringComparison.Ordinal)));
                var failed = (isWorkflowAction
                        && string.Equals(execution.Status, OperationContractConstants.ExecutionStatusFailed, StringComparison.Ordinal)
                        && string.Equals(execution.ResultCode, OperationContractConstants.WorkflowActionFailedResultCode, StringComparison.Ordinal))
                    || (isBusinessAction
                        && string.Equals(execution.Status, OperationContractConstants.ExecutionStatusFailed, StringComparison.Ordinal)
                        && string.Equals(execution.ResultCode, OperationContractConstants.BusinessActionFailedResultCode, StringComparison.Ordinal));
                if (execution.ApplicationId != applicationId
                    || execution.PrincipalId != principal.PrincipalId
                    || execution.OperationId != definition.OperationId
                    || execution.OperationVersion != definition.Version
                    || execution.TargetRecordId != targetRecordId
                    || idempotency.TargetRecordId != targetRecordId
                    || (!accepted && !rejected && !succeeded && !failed))
                {
                    throw UnsafeReplayException();
                }

                var auditId = await tx.GetAuditIdForExecutionAsync(execution.Id, token).ConfigureAwait(false);
                return new OperationExecutionResult
                {
                    ExecutionId = execution.Id,
                    Status = execution.Status,
                    OperationId = definition.OperationId,
                    OperationVersion = definition.Version,
                    Output = execution.Output,
                    Error = rejected || failed
                        ? new OperationExecutionError
                        {
                            Code = execution.ResultCode!,
                            Message = execution.ResultMessage ?? "The action was rejected by its business rules."
                        }
                        : null,
                    IdempotencyReplayed = true,
                    CorrelationId = correlationId,
                    AuditId = auditId,
                    Events = [],
                    CompletedAt = execution.CompletedAt
                };
            },
            cancellationToken).ConfigureAwait(false);
    }

    private static JsonObject BuildWorkflowStartEventPayload(
        string applicationCode,
        string workflowId,
        int workflowVersion,
        string targetEntityId,
        Guid? targetRecordId,
        JsonElement input,
        Guid executionId,
        string? idempotencyKey,
        string correlationId)
    {
        var payload = new JsonObject
        {
            ["application_code"] = applicationCode,
            ["workflow_id"] = workflowId,
            ["workflow_version"] = workflowVersion,
            ["target_entity_id"] = targetEntityId,
            ["input"] = JsonNode.Parse(input.GetRawText()),
            ["operation_execution_id"] = executionId.ToString("D"),
            ["correlation_id"] = correlationId
        };
        if (targetRecordId is { } recordId)
            payload["target_record_id"] = recordId.ToString("D");
        if (idempotencyKey is not null)
            payload["idempotency_key"] = idempotencyKey;
        if (input.ValueKind == JsonValueKind.Object
            && input.TryGetProperty("business_key", out var businessKey)
            && businessKey.ValueKind == JsonValueKind.String)
            payload["business_key"] = businessKey.GetString();
        return payload;
    }

    private static JsonObject BuildWorkflowTaskActionEventPayload(
        string applicationCode,
        string workflowId,
        int workflowVersion,
        string action,
        JsonElement input,
        string? protectedTaskInput,
        Guid executionId,
        string correlationId)
    {
        var taskId = input.GetProperty("task_id").GetGuid();
        var expectedVersion = input.GetProperty("expected_version").GetInt32();
        var payload = new JsonObject
        {
            ["application_code"] = applicationCode,
            ["task_id"] = taskId.ToString("D"),
            ["action"] = action,
            ["expected_version"] = expectedVersion,
            ["workflow_id"] = workflowId,
            ["workflow_version"] = workflowVersion,
            ["input_hash"] = OperationInputHasher.ComputeSha256Hex(input),
            ["operation_execution_id"] = executionId.ToString("D"),
            ["correlation_id"] = correlationId
        };
        if (protectedTaskInput is not null)
            payload["input_protected"] = protectedTaskInput;
        if (input.TryGetProperty("reason", out var reason) && reason.ValueKind == JsonValueKind.String)
            payload["reason"] = reason.GetString();
        if (input.TryGetProperty("to_principal_id", out var toPrincipalId) && toPrincipalId.ValueKind == JsonValueKind.String)
            payload["to_principal_id"] = toPrincipalId.GetString();
        return payload;
    }

    private async Task<OperationExecutionResult> ExecuteChildUpdateInTransactionAsync(
        IOperationTransaction tx,
        Guid executionId,
        DateTimeOffset startedAt,
        OperationDefinition definition,
        OperationRequest request,
        PrincipalContext principal,
        string applicationCode,
        Guid applicationId,
        ResolvedEntityDefinition parentEntity,
        OperationRecordSnapshot parentSnapshot,
        JsonElement input,
        string inputHash,
        string? idempotencyKey,
        string correlationId,
        JsonElement ruleVersions,
        OperationIdempotencyRecord? idempotencyRecord,
        CancellationToken cancellationToken)
    {
        // This first vertical slice deliberately supports only the frozen child-update data
        // mutation pipeline. Definitions with parent-side rule/effect semantics are rejected
        // rather than silently executing a different interpretation.
        if (definition.Effects.Count > 0
            || definition.StateTransitions.Count > 0
            || definition.Preconditions.Count > 0
            || definition.Invariants.Count > 0
            || definition.Rules.Count > 0)
        {
            throw new OperationException(
                OperationErrorCodes.Unsupported,
                "child_update definitions with parent-side effects or rules are not enabled by this runtime slice.",
                501);
        }

        if (request.TargetRecordId is not { } parentRecordId || request.ExpectedVersion is null)
        {
            throw new OperationException(
                OperationErrorCodes.ConcurrencyConflict,
                "child_update requires target_record_id and expected_version for the parent record.",
                409);
        }

        if (definition.ParentAuthorization is null || definition.ChildAuthorization is null)
        {
            throw new OperationException(
                OperationErrorCodes.DefinitionInvalid,
                "child_update requires explicit parent and child authorization actions.",
                422);
        }

        // Parent authorization is independently evaluated using the action frozen in REM-OP-002.
        var parentDecision = await _pdp.EvaluateAsync(
            new AuthorizationRequest(
                principal,
                applicationId,
                applicationCode,
                parentEntity.EntityCode,
                definition.ParentAuthorization.Action),
            cancellationToken).ConfigureAwait(false);
        if (parentDecision.Decision != AuthorizationDecisionType.Permit)
        {
            throw new OperationException(
                OperationErrorCodes.Forbidden,
                "The principal is not authorized to mutate children of this parent record.",
                403);
        }

        var parentRecordAuthorization = EvaluateRecordAuthorization(
            principal,
            parentDecision,
            parentSnapshot,
            fieldsToWrite: null);
        if (!parentRecordAuthorization.Allowed)
        {
            throw BuildRecordAuthorizationException(parentRecordAuthorization);
        }

        if (parentSnapshot.Version != request.ExpectedVersion.Value)
        {
            throw new OperationException(
                OperationErrorCodes.ConcurrencyConflict,
                "The parent record version has changed.",
                409);
        }

        var childFieldPolicies = new Dictionary<string, IReadOnlyDictionary<string, FieldPolicyRule>>(StringComparer.Ordinal);
        var childrenOutput = new JsonObject();
        var outboxRecords = new List<OperationOutboxRecord>();
        var projectedEvents = new List<OperationEmittedEvent>();

        foreach (var mutation in definition.AggregateMutations)
        {
            if (!string.Equals(mutation.Operation, "update", StringComparison.Ordinal))
            {
                throw new OperationException(
                    OperationErrorCodes.Unsupported,
                    "This child_update runtime slice accepts update mutations only.",
                    501);
            }

            var relationship = await ResolveRelationshipForWriteAsync(
                applicationCode,
                mutation.RelationshipId,
                cancellationToken).ConfigureAwait(false);
            var supportedRelationship = string.Equals(relationship.RelationshipType, "one_to_many", StringComparison.Ordinal)
                || string.Equals(relationship.RelationshipType, "one_to_one", StringComparison.Ordinal);
            if (!supportedRelationship
                || relationship.SourceEntityDbId != parentEntity.EntityDbId
                || string.IsNullOrWhiteSpace(relationship.TargetFieldId))
            {
                throw new OperationException(
                    OperationErrorCodes.ChildCollectionInvalid,
                    "The aggregate relationship does not describe children of the target parent entity.",
                    422);
            }

            if (input.ValueKind != JsonValueKind.Object
                || !input.TryGetProperty(mutation.InputField, out var items)
                || items.ValueKind != JsonValueKind.Array)
            {
                throw new OperationException(
                    OperationErrorCodes.ChildCollectionInvalid,
                    $"input.{mutation.InputField} must be an array of child mutation objects.",
                    422);
            }

            if (string.Equals(relationship.RelationshipType, "one_to_one", StringComparison.Ordinal)
                && items.GetArrayLength() > 1)
            {
                throw new OperationException(
                    OperationErrorCodes.ChildCollectionInvalid,
                    "A one_to_one relationship accepts at most one child record.",
                    422);
            }

            if (mutation.ParentBinding is { } parentBinding)
            {
                if (!input.TryGetProperty(parentBinding.InputField, out var parentBindingValue)
                    || parentBindingValue.ValueKind != JsonValueKind.String
                    || !Guid.TryParse(parentBindingValue.GetString(), out var boundParentId)
                    || boundParentId != parentRecordId)
                {
                    throw new OperationException(
                        OperationErrorCodes.ChildCollectionInvalid,
                        $"input.{parentBinding.InputField} must identify the target parent record.",
                        422);
                }
            }

            var childEntity = await ResolveEntityForWriteAsync(
                applicationCode,
                relationship.TargetEntityCode,
                cancellationToken).ConfigureAwait(false);
            var childDecision = await _pdp.EvaluateAsync(
                new AuthorizationRequest(
                    principal,
                    applicationId,
                    applicationCode,
                    childEntity.EntityCode,
                    definition.ChildAuthorization.UpdateAction),
                cancellationToken).ConfigureAwait(false);
            if (childDecision.Decision != AuthorizationDecisionType.Permit)
            {
                throw new OperationException(
                    OperationErrorCodes.ChildForbidden,
                    "The principal is not authorized to update child records.",
                    403);
            }

            childFieldPolicies[mutation.RelationshipId] = childDecision.FieldPolicies;
            var relationshipOutput = new JsonArray();
            var seenChildIds = new HashSet<Guid>();

            foreach (var item in items.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object
                    || !item.TryGetProperty(mutation.IdField!, out var idElement)
                    || idElement.ValueKind != JsonValueKind.String
                    || !Guid.TryParse(idElement.GetString(), out var childRecordId)
                    || childRecordId == Guid.Empty
                    || !item.TryGetProperty(mutation.ExpectedVersionField!, out var versionElement)
                    || versionElement.ValueKind != JsonValueKind.Number
                    || !versionElement.TryGetInt64(out var expectedChildVersion)
                    || expectedChildVersion <= 0)
                {
                    throw new OperationException(
                        OperationErrorCodes.ChildCollectionInvalid,
                        "Each child update must contain a valid child UUID and positive expected version.",
                        422);
                }

                if (!seenChildIds.Add(childRecordId))
                {
                    throw new OperationException(
                        OperationErrorCodes.ChildCollectionInvalid,
                        "A child record may appear only once in an aggregate mutation collection.",
                        422);
                }

                var childSnapshot = await tx.LockRecordAsync(
                    applicationId,
                    childEntity.EntityDbId,
                    childRecordId,
                    cancellationToken).ConfigureAwait(false);
                if (childSnapshot is null)
                {
                    throw new OperationException(
                        OperationErrorCodes.ChildNotFound,
                        "A child record in the aggregate mutation collection was not found.",
                        404);
                }

                if (!childSnapshot.Data.TryGetProperty(relationship.TargetFieldId, out var parentReference)
                    || parentReference.ValueKind != JsonValueKind.String
                    || !Guid.TryParse(parentReference.GetString(), out var actualParentId)
                    || actualParentId != parentRecordId)
                {
                    // Do not disclose whether a UUID exists under another parent.
                    throw new OperationException(
                        OperationErrorCodes.ChildNotFound,
                        "A child record in the aggregate mutation collection was not found.",
                        404);
                }

                if (childSnapshot.Version != expectedChildVersion)
                {
                    throw new OperationException(
                        OperationErrorCodes.ChildVersionConflict,
                        "A child record version has changed.",
                        409);
                }

                var patchNode = new JsonObject();
                foreach (var property in item.EnumerateObject())
                {
                    if (string.Equals(property.Name, mutation.IdField, StringComparison.Ordinal)
                        || string.Equals(property.Name, mutation.ExpectedVersionField, StringComparison.Ordinal)
                        || (mutation.ParentBinding is { } binding
                            && string.Equals(property.Name, binding.InputField, StringComparison.Ordinal)))
                    {
                        continue;
                    }

                    if (string.Equals(property.Name, relationship.TargetFieldId, StringComparison.Ordinal))
                    {
                        if (property.Value.ValueKind != JsonValueKind.String
                            || !Guid.TryParse(property.Value.GetString(), out var suppliedParentId)
                            || suppliedParentId != parentRecordId)
                        {
                            throw new OperationException(
                                OperationErrorCodes.ChildCollectionInvalid,
                                "A child mutation cannot change its parent relationship.",
                                422);
                        }

                        continue;
                    }

                    patchNode[property.Name] = JsonNode.Parse(property.Value.GetRawText());
                }

                if (patchNode.Count == 0)
                {
                    throw new OperationException(
                        OperationErrorCodes.ChildCollectionInvalid,
                        "A child update must contain at least one business field to change.",
                        422);
                }

                var patch = JsonElementFromNode(patchNode);
                var childRecordAuthorization = EvaluateRecordAuthorization(
                    principal,
                    childDecision,
                    childSnapshot,
                    patchNode.Select(static pair => pair.Key).ToArray());
                if (!childRecordAuthorization.Allowed)
                {
                    if (childRecordAuthorization.DeniedFields.Count > 0
                        || string.Equals(childRecordAuthorization.DenyCode, OperationErrorCodes.FieldForbidden, StringComparison.Ordinal))
                    {
                        throw new OperationException(
                            OperationErrorCodes.ChildFieldForbidden,
                            "The principal is not authorized to update one or more child fields.",
                            403);
                    }

                    throw new OperationException(
                        OperationErrorCodes.ChildForbidden,
                        "The principal is not authorized to update this child record.",
                        403);
                }

                var updatedChild = await UpdateBusinessRecordInTransactionAsync(
                    childEntity,
                    new UpdateRecordCommand(
                        applicationCode,
                        childEntity.EntityCode,
                        childRecordId,
                        childSnapshot.Version,
                        patch,
                        BuildBusinessContext(executionId, principal, correlationId)),
                    tx,
                    cancellationToken).ConfigureAwait(false);

                relationshipOutput.Add(new JsonObject
                {
                    ["record_id"] = childRecordId.ToString("D"),
                    ["version"] = updatedChild.Version,
                    ["data"] = JsonNode.Parse(updatedChild.Data.GetRawText())
                });

                foreach (var domainEvent in definition.DomainEvents)
                {
                    var payload = JsonElementFromNode(new JsonObject
                    {
                        ["record_id"] = childRecordId.ToString("D"),
                        ["version"] = updatedChild.Version,
                        ["data"] = JsonNode.Parse(updatedChild.Data.GetRawText()),
                        ["operation_id"] = definition.OperationId,
                        ["operation_version"] = definition.Version
                    });
                    outboxRecords.Add(new OperationOutboxRecord(
                        Guid.NewGuid(),
                        executionId,
                        applicationId,
                        domainEvent.EventType,
                        childEntity.EntityCode,
                        childRecordId,
                        payload,
                        correlationId,
                        _timeProvider.GetUtcNow()));
                    projectedEvents.Add(new OperationEmittedEvent
                    {
                        EventType = domainEvent.EventType,
                        Payload = _replayOutputProjector.ProjectEventPayload(
                            payload,
                            childRecordId,
                            definition.OperationId,
                            definition.Version,
                            childDecision.FieldPolicies)
                    });
                }
            }

            childrenOutput[mutation.RelationshipId] = relationshipOutput;
        }

        var output = JsonElementFromNode(new JsonObject
        {
            ["record_id"] = parentRecordId.ToString("D"),
            ["version"] = parentSnapshot.Version,
            ["data"] = JsonNode.Parse(parentSnapshot.Data.GetRawText()),
            ["children"] = childrenOutput
        });
        _validator.ValidateOutput(definition.OutputSchema, output);
        var projectedOutput = _replayOutputProjector.ProjectOutput(
            output,
            parentRecordId,
            parentDecision.FieldPolicies,
            childFieldPolicies);

        var completedAt = _timeProvider.GetUtcNow();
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

        var auditId = Guid.NewGuid();
        var auditPayload = BuildAuditPayload(
            definition,
            input,
            output,
            parentSnapshot.Data,
            parentSnapshot.Data,
            null,
            null,
            idempotencyKey);
        var faultContext = new OperationFaultContext(
            executionId,
            applicationCode,
            definition.OperationId,
            definition.Version,
            parentRecordId,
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
            parentRecordId,
            applicationCode,
            correlationId,
            inputHash,
            ruleVersions,
            auditPayload,
            OperationContractConstants.ExecutionStatusSucceeded,
            cancellationToken).ConfigureAwait(false);
        await WriteOutboxAsync(tx, outboxRecords, faultContext, cancellationToken).ConfigureAwait(false);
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

    private async Task<OperationExecutionResult> ExecuteReplaceChildCollectionInTransactionAsync(
        IOperationTransaction tx,
        Guid executionId,
        DateTimeOffset startedAt,
        OperationDefinition definition,
        OperationRequest request,
        PrincipalContext principal,
        string applicationCode,
        Guid applicationId,
        ResolvedEntityDefinition parentEntity,
        OperationRecordSnapshot parentSnapshot,
        JsonElement input,
        string inputHash,
        string? idempotencyKey,
        string correlationId,
        JsonElement ruleVersions,
        OperationIdempotencyRecord? idempotencyRecord,
        CancellationToken cancellationToken)
    {
        // R2 DEC-03 replace semantics: input is the complete desired collection.
        // Existing children omitted from input are deleted using the published BDM policy.
        if (definition.Effects.Count > 0
            || definition.StateTransitions.Count > 0
            || definition.Preconditions.Count > 0
            || definition.Invariants.Count > 0
            || definition.Rules.Count > 0)
        {
            throw new OperationException(
                OperationErrorCodes.Unsupported,
                "replace_child_collection definitions with parent-side effects or rules are not enabled by this runtime slice.",
                501);
        }

        if (request.TargetRecordId is not { } parentRecordId || request.ExpectedVersion is null)
        {
            throw new OperationException(
                OperationErrorCodes.ConcurrencyConflict,
                "replace_child_collection requires target_record_id and expected_version for the parent record.",
                409);
        }

        if (definition.ParentAuthorization is null || definition.ChildAuthorization is null)
        {
            throw new OperationException(
                OperationErrorCodes.DefinitionInvalid,
                "replace_child_collection requires explicit parent and child authorization actions.",
                422);
        }

        if (tx is not IOperationAggregateCollectionReader collectionReader)
        {
            throw new OperationException(
                OperationErrorCodes.Unsupported,
                "The transaction provider does not support atomic aggregate collection locking.",
                501);
        }

        var parentDecision = await _pdp.EvaluateAsync(
            new AuthorizationRequest(
                principal,
                applicationId,
                applicationCode,
                parentEntity.EntityCode,
                definition.ParentAuthorization.Action),
            cancellationToken).ConfigureAwait(false);
        if (parentDecision.Decision != AuthorizationDecisionType.Permit)
            throw new OperationException(OperationErrorCodes.Forbidden, "The principal is not authorized to replace this parent collection.", 403);

        var parentRecordAuthorization = EvaluateRecordAuthorization(principal, parentDecision, parentSnapshot, fieldsToWrite: null);
        if (!parentRecordAuthorization.Allowed)
            throw BuildRecordAuthorizationException(parentRecordAuthorization);

        if (parentSnapshot.Version != request.ExpectedVersion.Value)
            throw new OperationException(OperationErrorCodes.ConcurrencyConflict, "The parent record version has changed.", 409);

        var childFieldPolicies = new Dictionary<string, IReadOnlyDictionary<string, FieldPolicyRule>>(StringComparer.Ordinal);
        var childrenOutput = new JsonObject();
        var outboxRecords = new List<OperationOutboxRecord>();
        var projectedEvents = new List<OperationEmittedEvent>();
        var businessContext = BuildBusinessContext(executionId, principal, correlationId);
        var aggregateChanged = false;
        var aggregateBatchSize = 0;

        foreach (var mutation in definition.AggregateMutations)
        {
            var itemOperationField = mutation.ItemOperationField;
            var idField = mutation.IdField;
            var expectedVersionField = mutation.ExpectedVersionField;
            if (!string.Equals(mutation.Operation, "replace", StringComparison.Ordinal)
                || string.IsNullOrWhiteSpace(itemOperationField)
                || string.IsNullOrWhiteSpace(idField)
                || string.IsNullOrWhiteSpace(expectedVersionField))
            {
                throw new OperationException(OperationErrorCodes.DefinitionInvalid, "replace mutation item operation, id and version fields are required.", 422);
            }

            if (input.ValueKind != JsonValueKind.Object)
                throw new OperationException(OperationErrorCodes.ChildCollectionInvalid, "replace_child_collection input must be an object.", 422);

            // A missing relationship property means leave this collection unchanged.
            if (!input.TryGetProperty(mutation.InputField, out var items))
                continue;
            if (items.ValueKind != JsonValueKind.Array)
                throw new OperationException(OperationErrorCodes.ChildCollectionInvalid, $"input.{mutation.InputField} must be an array when supplied.", 422);

            var relationship = await ResolveRelationshipForWriteAsync(applicationCode, mutation.RelationshipId, cancellationToken)
                .ConfigureAwait(false);
            var relationshipFieldId = relationship.TargetFieldId;
            var supportedRelationship = string.Equals(relationship.RelationshipType, "one_to_many", StringComparison.Ordinal)
                || string.Equals(relationship.RelationshipType, "one_to_one", StringComparison.Ordinal);
            if (!supportedRelationship
                || relationship.SourceEntityDbId != parentEntity.EntityDbId
                || string.IsNullOrWhiteSpace(relationshipFieldId))
            {
                throw new OperationException(OperationErrorCodes.ChildCollectionInvalid, "The aggregate relationship does not describe children of the target parent entity.", 422);
            }

            if (string.Equals(relationship.RelationshipType, "one_to_one", StringComparison.Ordinal) && items.GetArrayLength() > 1)
                throw new OperationException(OperationErrorCodes.ChildCollectionInvalid, "A one_to_one relationship accepts at most one child record.", 422);

            if (mutation.ParentBinding is { } parentBinding
                && (!input.TryGetProperty(parentBinding.InputField, out var parentBindingValue)
                    || parentBindingValue.ValueKind != JsonValueKind.String
                    || !Guid.TryParse(parentBindingValue.GetString(), out var boundParentId)
                    || boundParentId != parentRecordId))
            {
                throw new OperationException(OperationErrorCodes.ChildCollectionInvalid, $"input.{parentBinding.InputField} must identify the target parent record.", 422);
            }

            var childEntity = await ResolveEntityForWriteAsync(applicationCode, relationship.TargetEntityCode, cancellationToken)
                .ConfigureAwait(false);

            // Lock the complete existing collection after the parent lock. Stable child UUID order
            // is enforced by the PostgreSQL transaction implementation.
            var existingChildren = await collectionReader.LockRelatedRecordsAsync(
                applicationId,
                childEntity.EntityDbId,
                relationshipFieldId,
                parentRecordId,
                cancellationToken).ConfigureAwait(false);
            var existingById = existingChildren.ToDictionary(child => child.Id);
            aggregateBatchSize = OperationAggregateBatchBudget.AddRelationship(
                aggregateBatchSize,
                existingChildren.Count,
                items,
                itemOperationField);

            var retainedIds = new HashSet<Guid>();
            var relationshipOutput = new JsonArray();

            AuthorizationDecision? createDecision = null;
            AuthorizationDecision? updateDecision = null;
            AuthorizationDecision? deleteDecision = null;

            foreach (var item in items.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object
                    || !item.TryGetProperty(itemOperationField, out var operationElement)
                    || operationElement.ValueKind != JsonValueKind.String)
                {
                    throw new OperationException(OperationErrorCodes.ChildCollectionInvalid, "Each desired child item must declare create or update.", 422);
                }

                var itemOperation = operationElement.GetString();
                if (string.Equals(itemOperation, "create", StringComparison.Ordinal))
                {
                    if (item.TryGetProperty(idField, out var createId) && createId.ValueKind != JsonValueKind.Null
                        || item.TryGetProperty(expectedVersionField, out var createVersion) && createVersion.ValueKind != JsonValueKind.Null)
                        throw new OperationException(OperationErrorCodes.ChildCollectionInvalid, "Create items must not supply an existing child id or expected version.", 422);

                    createDecision ??= await _pdp.EvaluateAsync(
                        new AuthorizationRequest(principal, applicationId, applicationCode, childEntity.EntityCode, definition.ChildAuthorization.CreateAction),
                        cancellationToken).ConfigureAwait(false);
                    if (createDecision.Decision != AuthorizationDecisionType.Permit)
                        throw new OperationException(OperationErrorCodes.ChildForbidden, "The principal is not authorized to create child records.", 403);

                    var dataNode = new JsonObject();
                    foreach (var property in item.EnumerateObject())
                    {
                        if (string.Equals(property.Name, itemOperationField, StringComparison.Ordinal)
                            || string.Equals(property.Name, idField, StringComparison.Ordinal)
                            || string.Equals(property.Name, expectedVersionField, StringComparison.Ordinal))
                            continue;
                        if (string.Equals(property.Name, relationshipFieldId, StringComparison.Ordinal))
                        {
                            if (property.Value.ValueKind != JsonValueKind.String
                                || !Guid.TryParse(property.Value.GetString(), out var suppliedParentId)
                                || suppliedParentId != parentRecordId)
                                throw new OperationException(OperationErrorCodes.ChildCollectionInvalid, "A child item cannot change its parent relationship.", 422);
                            continue;
                        }
                        dataNode[property.Name] = JsonNode.Parse(property.Value.GetRawText());
                    }
                    dataNode[relationshipFieldId] = parentRecordId.ToString("D");
                    var childData = JsonElementFromNode(dataNode);
                    var childRecordId = Guid.NewGuid();
                    var syntheticChild = new OperationRecordSnapshot(
                        childRecordId, applicationId, childEntity.EntityDbId, 1, EmptyObject(),
                        principal.ActiveDepartmentId, principal.PrincipalId, principal.PrincipalId);
                    var childAuth = EvaluateRecordAuthorization(
                        principal, createDecision, syntheticChild, dataNode.Select(pair => pair.Key).ToArray());
                    if (!childAuth.Allowed)
                        throw BuildRecordAuthorizationException(childAuth);

                    var created = await CreateBusinessRecordInTransactionAsync(
                        childEntity,
                        new CreateRecordCommand(applicationCode, childEntity.EntityCode, childData, Children: null, Context: businessContext),
                        childRecordId,
                        tx,
                        cancellationToken).ConfigureAwait(false);
                    aggregateChanged = true;
                    relationshipOutput.Add(new JsonObject
                    {
                        ["record_id"] = created.Id.ToString("D"),
                        ["version"] = created.Version,
                        ["data"] = JsonNode.Parse(created.Data.GetRawText())
                    });
                    MergeChildFieldPolicies(childFieldPolicies, mutation.RelationshipId, createDecision.FieldPolicies);
                    AddReplaceChildEvents(definition, created.Id, created.Version, created.Data, childEntity.EntityCode,
                        createDecision.FieldPolicies, executionId, applicationId, correlationId, outboxRecords, projectedEvents);
                    continue;
                }

                if (!string.Equals(itemOperation, "update", StringComparison.Ordinal)
                    || !item.TryGetProperty(idField, out var idElement)
                    || idElement.ValueKind != JsonValueKind.String
                    || !Guid.TryParse(idElement.GetString(), out var childId)
                    || childId == Guid.Empty
                    || !item.TryGetProperty(expectedVersionField, out var versionElement)
                    || versionElement.ValueKind != JsonValueKind.Number
                    || !versionElement.TryGetInt64(out var expectedChildVersion)
                    || expectedChildVersion <= 0)
                {
                    throw new OperationException(OperationErrorCodes.ChildCollectionInvalid, "Update items require a valid child UUID and positive expected version.", 422);
                }

                if (!existingById.TryGetValue(childId, out var childSnapshot))
                    throw new OperationException(OperationErrorCodes.ChildNotFound, "An update item does not identify an active child of this parent.", 404);
                if (!retainedIds.Add(childId))
                    throw new OperationException(OperationErrorCodes.ChildCollectionInvalid, "A child record may appear only once in a replacement collection.", 422);
                if (childSnapshot.Version != expectedChildVersion)
                    throw new OperationException(OperationErrorCodes.ChildVersionConflict, "A child record version has changed.", 409);

                updateDecision ??= await _pdp.EvaluateAsync(
                    new AuthorizationRequest(principal, applicationId, applicationCode, childEntity.EntityCode, definition.ChildAuthorization.UpdateAction),
                    cancellationToken).ConfigureAwait(false);
                if (updateDecision.Decision != AuthorizationDecisionType.Permit)
                    throw new OperationException(OperationErrorCodes.ChildForbidden, "The principal is not authorized to update child records.", 403);

                var patchNode = new JsonObject();
                foreach (var property in item.EnumerateObject())
                {
                    if (string.Equals(property.Name, itemOperationField, StringComparison.Ordinal)
                        || string.Equals(property.Name, idField, StringComparison.Ordinal)
                        || string.Equals(property.Name, expectedVersionField, StringComparison.Ordinal))
                        continue;
                    if (string.Equals(property.Name, relationshipFieldId, StringComparison.Ordinal))
                    {
                        if (property.Value.ValueKind != JsonValueKind.String
                            || !Guid.TryParse(property.Value.GetString(), out var suppliedParentId)
                            || suppliedParentId != parentRecordId)
                            throw new OperationException(OperationErrorCodes.ChildCollectionInvalid, "A child item cannot change its parent relationship.", 422);
                        continue;
                    }
                    patchNode[property.Name] = JsonNode.Parse(property.Value.GetRawText());
                }
                if (patchNode.Count == 0)
                    throw new OperationException(OperationErrorCodes.ChildCollectionInvalid, "An update item must contain at least one business field to change.", 422);

                var childAuthResult = EvaluateRecordAuthorization(
                    principal, updateDecision, childSnapshot, patchNode.Select(pair => pair.Key).ToArray());
                if (!childAuthResult.Allowed)
                    throw BuildRecordAuthorizationException(childAuthResult);

                var updated = await UpdateBusinessRecordInTransactionAsync(
                    childEntity,
                    new UpdateRecordCommand(applicationCode, childEntity.EntityCode, childId, childSnapshot.Version,
                        JsonElementFromNode(patchNode), businessContext),
                    tx,
                    cancellationToken).ConfigureAwait(false);
                aggregateChanged = true;
                relationshipOutput.Add(new JsonObject
                {
                    ["record_id"] = updated.Id.ToString("D"),
                    ["version"] = updated.Version,
                    ["data"] = JsonNode.Parse(updated.Data.GetRawText())
                });
                MergeChildFieldPolicies(childFieldPolicies, mutation.RelationshipId, updateDecision.FieldPolicies);
                AddReplaceChildEvents(definition, updated.Id, updated.Version, updated.Data, childEntity.EntityCode,
                    updateDecision.FieldPolicies, executionId, applicationId, correlationId, outboxRecords, projectedEvents);
            }

            // Full desired collection: every previously active child omitted from the request is deleted.
            var omittedChildren = existingChildren.Where(child => !retainedIds.Contains(child.Id)).ToArray();
            if (omittedChildren.Length > 0)
            {
                switch (relationship.DeletePolicy)
                {
                    case "restrict":
                        throw new OperationException(
                            OperationErrorCodes.DeleteRestricted,
                            $"Relationship '{mutation.RelationshipId}' restricts removal of existing child records from the collection.",
                            409);

                    case "set_null":
                        updateDecision ??= await _pdp.EvaluateAsync(
                            new AuthorizationRequest(principal, applicationId, applicationCode, childEntity.EntityCode, definition.ChildAuthorization.UpdateAction),
                            cancellationToken).ConfigureAwait(false);
                        if (updateDecision.Decision != AuthorizationDecisionType.Permit)
                            throw new OperationException(OperationErrorCodes.ChildForbidden, "The principal is not authorized to detach omitted child records.", 403);

                        foreach (var childSnapshot in omittedChildren)
                        {
                            var detachAuthorization = EvaluateRecordAuthorization(
                                principal, updateDecision, childSnapshot, new[] { relationshipFieldId });
                            if (!detachAuthorization.Allowed)
                                throw BuildRecordAuthorizationException(detachAuthorization);

                            var detachPatch = new JsonObject { [relationshipFieldId] = null };
                            var detached = await UpdateBusinessRecordInTransactionAsync(
                                childEntity,
                                new UpdateRecordCommand(
                                    applicationCode,
                                    childEntity.EntityCode,
                                    childSnapshot.Id,
                                    childSnapshot.Version,
                                    JsonElementFromNode(detachPatch),
                                    businessContext),
                                tx,
                                cancellationToken).ConfigureAwait(false);
                            aggregateChanged = true;
                            AddReplaceChildEvents(definition, detached.Id, detached.Version, detached.Data,
                                childEntity.EntityCode, updateDecision.FieldPolicies, executionId, applicationId,
                                correlationId, outboxRecords, projectedEvents);
                        }
                        MergeChildFieldPolicies(childFieldPolicies, mutation.RelationshipId, updateDecision.FieldPolicies);
                        break;

                    case "cascade":
                    case "soft_delete":
                        deleteDecision = await _pdp.EvaluateAsync(
                            new AuthorizationRequest(principal, applicationId, applicationCode, childEntity.EntityCode, definition.ChildAuthorization.DeleteAction),
                            cancellationToken).ConfigureAwait(false);
                        if (deleteDecision.Decision != AuthorizationDecisionType.Permit)
                            throw new OperationException(OperationErrorCodes.ChildForbidden, "The principal is not authorized to delete omitted child records.", 403);

                        foreach (var childSnapshot in omittedChildren)
                        {
                            var childAuthResult = EvaluateRecordAuthorization(principal, deleteDecision, childSnapshot, fieldsToWrite: null);
                            if (!childAuthResult.Allowed)
                                throw new OperationException(OperationErrorCodes.ChildForbidden, "The principal is not authorized to delete an omitted child record.", 403);

                            await DeleteBusinessRecordInTransactionAsync(
                                childEntity,
                                new DeleteRecordCommand(applicationCode, childEntity.EntityCode, childSnapshot.Id, childSnapshot.Version, businessContext),
                                tx,
                                cancellationToken).ConfigureAwait(false);
                            aggregateChanged = true;
                            AddReplaceChildEvents(definition, childSnapshot.Id, childSnapshot.Version + 1, childSnapshot.Data,
                                childEntity.EntityCode, deleteDecision.FieldPolicies, executionId, applicationId,
                                correlationId, outboxRecords, projectedEvents);
                        }
                        MergeChildFieldPolicies(childFieldPolicies, mutation.RelationshipId, deleteDecision.FieldPolicies);
                        break;

                    default:
                        throw new OperationException(
                            OperationErrorCodes.Unsupported,
                            $"Relationship '{mutation.RelationshipId}' declares unsupported delete policy '{relationship.DeletePolicy}'.",
                            501);
                }
            }

            childrenOutput[mutation.RelationshipId] = relationshipOutput;
        }

        // Touch the parent through the BusinessData port. This increments the parent version
        // without changing business fields, making expected_version a real aggregate concurrency
        // gate for subsequent replacements (the parent row lock serializes competing writers).
        BusinessRecordResult? updatedParent = null;
        if (aggregateChanged)
        {
            updatedParent = await UpdateBusinessRecordInTransactionAsync(
                parentEntity,
                new UpdateRecordCommand(
                    applicationCode,
                    parentEntity.EntityCode,
                    parentRecordId,
                    parentSnapshot.Version,
                    EmptyObject(),
                    businessContext),
                tx,
                cancellationToken).ConfigureAwait(false);
        }

        var finalParentVersion = updatedParent?.Version ?? parentSnapshot.Version;
        var finalParentData = updatedParent?.Data ?? parentSnapshot.Data;
        var output = JsonElementFromNode(new JsonObject
        {
            ["record_id"] = parentRecordId.ToString("D"),
            ["version"] = finalParentVersion,
            ["data"] = JsonNode.Parse(finalParentData.GetRawText()),
            ["children"] = childrenOutput
        });
        _validator.ValidateOutput(definition.OutputSchema, output);
        var projectedOutput = _replayOutputProjector.ProjectOutput(output, parentRecordId, parentDecision.FieldPolicies, childFieldPolicies);

        var completedAt = _timeProvider.GetUtcNow();
        await tx.UpdateExecutionAsync(executionId, OperationContractConstants.ExecutionStatusSucceeded, null, null, output, completedAt, cancellationToken)
            .ConfigureAwait(false);
        if (idempotencyRecord is not null)
            await tx.UpdateIdempotencyAsync(idempotencyRecord.Id, OperationContractConstants.IdempotencyStatusCompleted, completedAt, cancellationToken)
                .ConfigureAwait(false);

        var auditId = Guid.NewGuid();
        var auditPayload = BuildAuditPayload(definition, input, output, parentSnapshot.Data, finalParentData, null, null, idempotencyKey);
        var faultContext = new OperationFaultContext(executionId, applicationCode, definition.OperationId, definition.Version,
            parentRecordId, principal.PrincipalId, OperationContractConstants.ExecutionStatusSucceeded);
        await WriteAuditAsync(tx, auditId, completedAt, executionId, applicationId, definition, principal, parentRecordId,
            applicationCode, correlationId, inputHash, ruleVersions, auditPayload, OperationContractConstants.ExecutionStatusSucceeded,
            cancellationToken).ConfigureAwait(false);
        await WriteOutboxAsync(tx, outboxRecords, faultContext, cancellationToken).ConfigureAwait(false);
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

    private static void MergeChildFieldPolicies(
        Dictionary<string, IReadOnlyDictionary<string, FieldPolicyRule>> policiesByRelationship,
        string relationshipId,
        IReadOnlyDictionary<string, FieldPolicyRule> incoming)
    {
        if (!policiesByRelationship.TryGetValue(relationshipId, out var existing))
        {
            policiesByRelationship[relationshipId] = incoming;
            return;
        }

        var merged = new Dictionary<string, FieldPolicyRule>(StringComparer.Ordinal);
        foreach (var fieldId in existing.Keys.Union(incoming.Keys, StringComparer.Ordinal))
        {
            existing.TryGetValue(fieldId, out var left);
            incoming.TryGetValue(fieldId, out var right);
            if (left is null)
            {
                if (right is not null) merged[fieldId] = right;
                continue;
            }
            if (right is null)
            {
                merged[fieldId] = left;
                continue;
            }

            var leftKnown = left.Level is FieldPermissionLevel.Hidden
                or FieldPermissionLevel.WriteOnly
                or FieldPermissionLevel.Masked
                or FieldPermissionLevel.Read
                or FieldPermissionLevel.Edit;
            var rightKnown = right.Level is FieldPermissionLevel.Hidden
                or FieldPermissionLevel.WriteOnly
                or FieldPermissionLevel.Masked
                or FieldPermissionLevel.Read
                or FieldPermissionLevel.Edit;
            FieldPolicyRule stricter;
            FieldPolicyRule other;
            if (!leftKnown)
            {
                stricter = left with { Level = FieldPermissionLevel.Hidden };
                other = right;
            }
            else if (!rightKnown)
            {
                stricter = right with { Level = FieldPermissionLevel.Hidden };
                other = left;
            }
            else if ((int)left.Level <= (int)right.Level)
            {
                stricter = left;
                other = right;
            }
            else
            {
                stricter = right;
                other = left;
            }

            IReadOnlyList<string>? usages;
            if (left.Usages is null)
                usages = right.Usages;
            else if (right.Usages is null)
                usages = left.Usages;
            else
                usages = left.Usages.Intersect(right.Usages, StringComparer.Ordinal).ToArray();

            merged[fieldId] = stricter with
            {
                Usages = usages,
                MaskStrategy = stricter.MaskStrategy ?? other.MaskStrategy
            };
        }

        policiesByRelationship[relationshipId] = merged;
    }

    private void AddReplaceChildEvents(
        OperationDefinition definition,
        Guid childRecordId,
        long version,
        JsonElement data,
        string childEntityCode,
        IReadOnlyDictionary<string, FieldPolicyRule> fieldPolicies,
        Guid executionId,
        Guid applicationId,
        string correlationId,
        List<OperationOutboxRecord> outboxRecords,
        List<OperationEmittedEvent> projectedEvents)
    {
        foreach (var domainEvent in definition.DomainEvents)
        {
            var payload = JsonElementFromNode(new JsonObject
            {
                ["record_id"] = childRecordId.ToString("D"),
                ["version"] = version,
                ["data"] = JsonNode.Parse(data.GetRawText()),
                ["operation_id"] = definition.OperationId,
                ["operation_version"] = definition.Version
            });
            outboxRecords.Add(new OperationOutboxRecord(
                Guid.NewGuid(), executionId, applicationId, domainEvent.EventType, childEntityCode,
                childRecordId, payload, correlationId, _timeProvider.GetUtcNow()));
            projectedEvents.Add(new OperationEmittedEvent
            {
                EventType = domainEvent.EventType,
                Payload = _replayOutputProjector.ProjectEventPayload(
                    payload, childRecordId, definition.OperationId, definition.Version, fieldPolicies)
            });
        }
    }

    private async Task<OperationExecutionResult> ExecuteChildDeleteInTransactionAsync(
        IOperationTransaction tx,
        Guid executionId,
        DateTimeOffset startedAt,
        OperationDefinition definition,
        OperationRequest request,
        PrincipalContext principal,
        string applicationCode,
        Guid applicationId,
        ResolvedEntityDefinition parentEntity,
        OperationRecordSnapshot parentSnapshot,
        JsonElement input,
        string inputHash,
        string? idempotencyKey,
        string correlationId,
        JsonElement ruleVersions,
        OperationIdempotencyRecord? idempotencyRecord,
        CancellationToken cancellationToken)
    {
        if (definition.Effects.Count > 0
            || definition.StateTransitions.Count > 0
            || definition.Preconditions.Count > 0
            || definition.Invariants.Count > 0
            || definition.Rules.Count > 0)
        {
            throw new OperationException(
                OperationErrorCodes.Unsupported,
                "child_delete definitions with parent-side effects or rules are not enabled by this runtime slice.",
                501);
        }

        if (request.TargetRecordId is not { } parentRecordId || request.ExpectedVersion is null)
        {
            throw new OperationException(
                OperationErrorCodes.ConcurrencyConflict,
                "child_delete requires target_record_id and expected_version for the parent record.",
                409);
        }

        if (definition.ParentAuthorization is null || definition.ChildAuthorization is null)
        {
            throw new OperationException(
                OperationErrorCodes.DefinitionInvalid,
                "child_delete requires explicit parent and child authorization actions.",
                422);
        }

        var parentDecision = await _pdp.EvaluateAsync(
            new AuthorizationRequest(
                principal,
                applicationId,
                applicationCode,
                parentEntity.EntityCode,
                definition.ParentAuthorization.Action),
            cancellationToken).ConfigureAwait(false);
        if (parentDecision.Decision != AuthorizationDecisionType.Permit)
        {
            throw new OperationException(
                OperationErrorCodes.Forbidden,
                "The principal is not authorized to delete children of this parent record.",
                403);
        }

        var parentRecordAuthorization = EvaluateRecordAuthorization(
            principal,
            parentDecision,
            parentSnapshot,
            fieldsToWrite: null);
        if (!parentRecordAuthorization.Allowed)
        {
            throw BuildRecordAuthorizationException(parentRecordAuthorization);
        }

        if (parentSnapshot.Version != request.ExpectedVersion.Value)
        {
            throw new OperationException(
                OperationErrorCodes.ConcurrencyConflict,
                "The parent record version has changed.",
                409);
        }

        var childFieldPolicies = new Dictionary<string, IReadOnlyDictionary<string, FieldPolicyRule>>(StringComparer.Ordinal);
        var childrenOutput = new JsonObject();
        var outboxRecords = new List<OperationOutboxRecord>();
        var projectedEvents = new List<OperationEmittedEvent>();

        foreach (var mutation in definition.AggregateMutations)
        {
            if (!string.Equals(mutation.Operation, "delete", StringComparison.Ordinal))
            {
                throw new OperationException(
                    OperationErrorCodes.Unsupported,
                    "This child_delete runtime slice accepts delete mutations only.",
                    501);
            }

            var relationship = await ResolveRelationshipForWriteAsync(
                applicationCode,
                mutation.RelationshipId,
                cancellationToken).ConfigureAwait(false);
            var supportedRelationship = string.Equals(relationship.RelationshipType, "one_to_many", StringComparison.Ordinal)
                || string.Equals(relationship.RelationshipType, "one_to_one", StringComparison.Ordinal);
            if (!supportedRelationship
                || relationship.SourceEntityDbId != parentEntity.EntityDbId
                || string.IsNullOrWhiteSpace(relationship.TargetFieldId))
            {
                throw new OperationException(
                    OperationErrorCodes.ChildCollectionInvalid,
                    "The aggregate relationship does not describe children of the target parent entity.",
                    422);
            }

            if (mutation.DeleteMode is not null
                && !string.Equals(mutation.DeleteMode, "soft_delete", StringComparison.Ordinal))
            {
                // BusinessData applies the published delete policies of the child entity's
                // outgoing relationships. Operation has no frozen port for overriding them.
                throw new OperationException(
                    OperationErrorCodes.Unsupported,
                    "Only the BusinessData soft-delete operation is enabled; explicit restrict/cascade overrides are not supported.",
                    501);
            }

            if (input.ValueKind != JsonValueKind.Object
                || !input.TryGetProperty(mutation.InputField, out var items)
                || items.ValueKind != JsonValueKind.Array)
            {
                throw new OperationException(
                    OperationErrorCodes.ChildCollectionInvalid,
                    $"input.{mutation.InputField} must be an array of child record identities.",
                    422);
            }

            if (string.Equals(relationship.RelationshipType, "one_to_one", StringComparison.Ordinal)
                && items.GetArrayLength() > 1)
            {
                throw new OperationException(
                    OperationErrorCodes.ChildCollectionInvalid,
                    "A one_to_one relationship accepts at most one child record.",
                    422);
            }

            if (mutation.ParentBinding is { } parentBinding)
            {
                if (!input.TryGetProperty(parentBinding.InputField, out var parentBindingValue)
                    || parentBindingValue.ValueKind != JsonValueKind.String
                    || !Guid.TryParse(parentBindingValue.GetString(), out var boundParentId)
                    || boundParentId != parentRecordId)
                {
                    throw new OperationException(
                        OperationErrorCodes.ChildCollectionInvalid,
                        $"input.{parentBinding.InputField} must identify the target parent record.",
                        422);
                }
            }

            var childEntity = await ResolveEntityForWriteAsync(
                applicationCode,
                relationship.TargetEntityCode,
                cancellationToken).ConfigureAwait(false);
            var childDecision = await _pdp.EvaluateAsync(
                new AuthorizationRequest(
                    principal,
                    applicationId,
                    applicationCode,
                    childEntity.EntityCode,
                    definition.ChildAuthorization.DeleteAction),
                cancellationToken).ConfigureAwait(false);
            if (childDecision.Decision != AuthorizationDecisionType.Permit)
            {
                throw new OperationException(
                    OperationErrorCodes.ChildForbidden,
                    "The principal is not authorized to delete child records.",
                    403);
            }

            childFieldPolicies[mutation.RelationshipId] = childDecision.FieldPolicies;
            var relationshipOutput = new JsonArray();
            var seenChildIds = new HashSet<Guid>();

            foreach (var item in items.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object
                    || !item.TryGetProperty(mutation.IdField!, out var idElement)
                    || idElement.ValueKind != JsonValueKind.String
                    || !Guid.TryParse(idElement.GetString(), out var childRecordId)
                    || childRecordId == Guid.Empty
                    || !item.TryGetProperty(mutation.ExpectedVersionField!, out var versionElement)
                    || versionElement.ValueKind != JsonValueKind.Number
                    || !versionElement.TryGetInt64(out var expectedChildVersion)
                    || expectedChildVersion <= 0)
                {
                    throw new OperationException(
                        OperationErrorCodes.ChildCollectionInvalid,
                        "Each child delete must contain a valid child UUID and positive expected version.",
                        422);
                }

                if (!seenChildIds.Add(childRecordId))
                {
                    throw new OperationException(
                        OperationErrorCodes.ChildCollectionInvalid,
                        "A child record may appear only once in an aggregate mutation collection.",
                        422);
                }

                var childSnapshot = await tx.LockRecordAsync(
                    applicationId,
                    childEntity.EntityDbId,
                    childRecordId,
                    cancellationToken).ConfigureAwait(false);
                if (childSnapshot is null)
                {
                    throw new OperationException(
                        OperationErrorCodes.ChildNotFound,
                        "A child record in the aggregate mutation collection was not found.",
                        404);
                }

                if (!childSnapshot.Data.TryGetProperty(relationship.TargetFieldId, out var parentReference)
                    || parentReference.ValueKind != JsonValueKind.String
                    || !Guid.TryParse(parentReference.GetString(), out var actualParentId)
                    || actualParentId != parentRecordId)
                {
                    throw new OperationException(
                        OperationErrorCodes.ChildNotFound,
                        "A child record in the aggregate mutation collection was not found.",
                        404);
                }

                if (childSnapshot.Version != expectedChildVersion)
                {
                    throw new OperationException(
                        OperationErrorCodes.ChildVersionConflict,
                        "A child record version has changed.",
                        409);
                }

                var childRecordAuthorization = EvaluateRecordAuthorization(
                    principal,
                    childDecision,
                    childSnapshot,
                    fieldsToWrite: null);
                if (!childRecordAuthorization.Allowed)
                {
                    throw new OperationException(
                        OperationErrorCodes.ChildForbidden,
                        "The principal is not authorized to delete this child record.",
                        403);
                }

                await DeleteBusinessRecordInTransactionAsync(
                    childEntity,
                    new DeleteRecordCommand(
                        applicationCode,
                        childEntity.EntityCode,
                        childRecordId,
                        childSnapshot.Version,
                        BuildBusinessContext(executionId, principal, correlationId)),
                    tx,
                    cancellationToken).ConfigureAwait(false);

                relationshipOutput.Add(new JsonObject
                {
                    ["record_id"] = childRecordId.ToString("D"),
                    ["deleted"] = true
                });

                foreach (var domainEvent in definition.DomainEvents)
                {
                    var payload = JsonElementFromNode(new JsonObject
                    {
                        ["record_id"] = childRecordId.ToString("D"),
                        ["version"] = childSnapshot.Version + 1,
                        ["data"] = JsonNode.Parse(childSnapshot.Data.GetRawText()),
                        ["operation_id"] = definition.OperationId,
                        ["operation_version"] = definition.Version
                    });
                    outboxRecords.Add(new OperationOutboxRecord(
                        Guid.NewGuid(),
                        executionId,
                        applicationId,
                        domainEvent.EventType,
                        childEntity.EntityCode,
                        childRecordId,
                        payload,
                        correlationId,
                        _timeProvider.GetUtcNow()));
                    projectedEvents.Add(new OperationEmittedEvent
                    {
                        EventType = domainEvent.EventType,
                        Payload = _replayOutputProjector.ProjectEventPayload(
                            payload,
                            childRecordId,
                            definition.OperationId,
                            definition.Version,
                            childDecision.FieldPolicies)
                    });
                }
            }

            childrenOutput[mutation.RelationshipId] = relationshipOutput;
        }

        var output = JsonElementFromNode(new JsonObject
        {
            ["record_id"] = parentRecordId.ToString("D"),
            ["version"] = parentSnapshot.Version,
            ["data"] = JsonNode.Parse(parentSnapshot.Data.GetRawText()),
            ["children"] = childrenOutput
        });
        _validator.ValidateOutput(definition.OutputSchema, output);
        var projectedOutput = _replayOutputProjector.ProjectOutput(
            output,
            parentRecordId,
            parentDecision.FieldPolicies,
            childFieldPolicies);

        var completedAt = _timeProvider.GetUtcNow();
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

        var auditId = Guid.NewGuid();
        var auditPayload = BuildAuditPayload(
            definition,
            input,
            output,
            parentSnapshot.Data,
            parentSnapshot.Data,
            null,
            null,
            idempotencyKey);
        var faultContext = new OperationFaultContext(
            executionId,
            applicationCode,
            definition.OperationId,
            definition.Version,
            parentRecordId,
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
            parentRecordId,
            applicationCode,
            correlationId,
            inputHash,
            ruleVersions,
            auditPayload,
            OperationContractConstants.ExecutionStatusSucceeded,
            cancellationToken).ConfigureAwait(false);
        await WriteOutboxAsync(tx, outboxRecords, faultContext, cancellationToken).ConfigureAwait(false);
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

    private async Task<OperationExecutionResult> ExecuteCreateInTransactionAsync(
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
        string? idempotencyKey,
        string correlationId,
        IReadOnlyDictionary<string, RuleValue> ruleContext,
        JsonElement ruleVersions,
        Guid newRecordId,
        OperationIdempotencyRecord? idempotencyRecord,
        CancellationToken cancellationToken)
    {
        var emptyRecord = EmptyObject();
        var syntheticSnapshot = new OperationRecordSnapshot(
            Id: newRecordId,
            ApplicationId: applicationId,
            EntityId: entity.EntityDbId,
            Version: 1,
            Data: emptyRecord,
            OwnerDepartmentId: principal.ActiveDepartmentId,
            OwnerUserId: principal.PrincipalId,
            CreatedBy: principal.PrincipalId);

        // Preconditions are evaluated against the empty record plus the operation input.
        var computeEmptyRecord = BuildComputeView(emptyRecord, authorizationDecision.FieldPolicies);
        foreach (var precondition in definition.Preconditions)
        {
            EnsureComputeReferencesAllowed(authorizationDecision.FieldPolicies, precondition.Expression);
            var evaluation = new RuleEvaluationContext(computeEmptyRecord, input, ruleContext);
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
                    syntheticSnapshot,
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

        // Rules before effects (pre_condition / validation / decision).
        foreach (var phase in PreEffectRulePhases)
        {
            foreach (var rule in definition.RulesInPhase(phase))
            {
                EnsureComputeReferencesAllowed(authorizationDecision.FieldPolicies, rule.Expression);
                var evaluation = new RuleEvaluationContext(computeEmptyRecord, input, ruleContext);
                if (!RuleEvaluator.EvaluateCondition(rule.Expression, evaluation))
                {
                    return await CompleteRejectedAsync(
                        tx,
                        executionId,
                        definition,
                        principal,
                        applicationCode,
                        applicationId,
                        syntheticSnapshot,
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

        // Effects produce the new record's initial fields from input and the empty record.
        var mutableData = new JsonObject();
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

            EnsureComputeReferencesAllowed(authorizationDecision.FieldPolicies, effect.Value);
            var fieldsForEffect = BuildComputeView(JsonElementFromNode(mutableData), authorizationDecision.FieldPolicies);
            var evaluation = new RuleEvaluationContext(fieldsForEffect, input, ruleContext);
            var value = RuleEvaluator.Evaluate(effect.Value, evaluation);
            mutableData[effect.FieldId] = RuleValueToJsonNode(value);
            changedFieldIds.Add(effect.FieldId);
        }

        // Optional parent binding: lock and authorize the existing parent record before creating
        // the child record, then inject the server-resolved parent foreign key.
        if (definition.ParentBinding is { } parentBinding)
        {
            await ApplyParentBindingAsync(
                tx,
                parentBinding,
                input,
                mutableData,
                changedFieldIds,
                principal,
                applicationId,
                applicationCode,
                entity,
                cancellationToken).ConfigureAwait(false);
        }

        // Field write-policy authorization on the fields actually written, before any write.
        var fieldAuthorization = EvaluateRecordAuthorization(
            principal,
            authorizationDecision,
            syntheticSnapshot,
            changedFieldIds);
        if (!fieldAuthorization.Allowed)
        {
            throw BuildRecordAuthorizationException(fieldAuthorization);
        }

        var createdData = JsonElementFromNode(mutableData);
        var computeCreatedData = BuildComputeView(createdData, authorizationDecision.FieldPolicies);

        // Invariants and post-effect rules on the new record data.
        foreach (var invariant in definition.Invariants)
        {
            EnsureComputeReferencesAllowed(authorizationDecision.FieldPolicies, invariant.Expression);
            var evaluation = new RuleEvaluationContext(computeCreatedData, input, ruleContext);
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
                    syntheticSnapshot,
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
                EnsureComputeReferencesAllowed(authorizationDecision.FieldPolicies, rule.Expression);
                var evaluation = new RuleEvaluationContext(computeCreatedData, input, ruleContext);
                if (!RuleEvaluator.EvaluateCondition(rule.Expression, evaluation))
                {
                    return await CompleteRejectedAsync(
                        tx,
                        executionId,
                        definition,
                        principal,
                        applicationCode,
                        applicationId,
                        syntheticSnapshot,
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

        var businessContext = BuildBusinessContext(executionId, principal, correlationId);
        var createdRecord = await CreateBusinessRecordInTransactionAsync(
            entity,
            new CreateRecordCommand(
                applicationCode,
                entity.EntityCode,
                createdData,
                Children: null,
                Context: businessContext),
            newRecordId,
            tx,
            cancellationToken).ConfigureAwait(false);
        var normalizedData = createdRecord.Data;
        var completedAt = _timeProvider.GetUtcNow();

        // Optional child collections: inserted inside the same transaction after the parent row.
        JsonObject? childrenOutput = null;
        var childFieldPolicies = new Dictionary<string, IReadOnlyDictionary<string, FieldPolicyRule>>(StringComparer.Ordinal);
        if (definition.ChildCollections.Count > 0)
        {
            childrenOutput = new JsonObject();
            foreach (var collection in definition.ChildCollections)
            {
                var childRecords = await ProcessChildCollectionAsync(
                    tx,
                    collection,
                    input,
                    principal,
                    applicationCode,
                    applicationId,
                    entity,
                    newRecordId,
                    executionId,
                    correlationId,
                    childFieldPolicies,
                    cancellationToken).ConfigureAwait(false);
                childrenOutput[collection.RelationshipId] = childRecords;
            }
        }

        // Build and validate output.
        var outputObject = new JsonObject
        {
            ["record_id"] = newRecordId.ToString("D"),
            ["version"] = 1,
            ["data"] = JsonNode.Parse(normalizedData.GetRawText())
        };
        if (childrenOutput is not null)
        {
            outputObject["children"] = childrenOutput;
        }

        var output = JsonElementFromNode(outputObject);
        _validator.ValidateOutput(definition.OutputSchema, output);
        var projectedOutput = _replayOutputProjector.ProjectOutput(
            output,
            newRecordId,
            authorizationDecision.FieldPolicies,
            definition.ChildCollections.Count > 0 ? childFieldPolicies : null);

        // Build domain events.
        var outboxRecords = new List<OperationOutboxRecord>();
        var projectedEvents = new List<OperationEmittedEvent>();
        foreach (var domainEvent in definition.DomainEvents)
        {
            var payloadObject = new JsonObject
            {
                ["record_id"] = newRecordId.ToString("D"),
                ["version"] = 1,
                ["data"] = JsonNode.Parse(normalizedData.GetRawText()),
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
                AggregateId: newRecordId,
                Payload: payload,
                CorrelationId: correlationId,
                CreatedAt: completedAt));
            projectedEvents.Add(new OperationEmittedEvent
            {
                EventType = domainEvent.EventType,
                Payload = _replayOutputProjector.ProjectEventPayload(
                    payload,
                    newRecordId,
                    definition.OperationId,
                    definition.Version,
                    authorizationDecision.FieldPolicies)
            });
        }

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

        var auditId = Guid.NewGuid();
        var auditPayload = BuildAuditPayload(
            definition,
            input,
            output,
            null,
            normalizedData,
            null,
            null,
            idempotencyKey);
        var faultContext = new OperationFaultContext(
            executionId,
            applicationCode,
            definition.OperationId,
            definition.Version,
            newRecordId,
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
            newRecordId,
            applicationCode,
            correlationId,
            inputHash,
            ruleVersions,
            auditPayload,
            OperationContractConstants.ExecutionStatusSucceeded,
            cancellationToken).ConfigureAwait(false);

        await WriteOutboxAsync(tx, outboxRecords, faultContext, cancellationToken).ConfigureAwait(false);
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

    private async Task<OperationExecutionResult> ExecuteDeleteInTransactionAsync(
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
        string? idempotencyKey,
        string correlationId,
        IReadOnlyDictionary<string, RuleValue> ruleContext,
        JsonElement ruleVersions,
        OperationIdempotencyRecord? idempotencyRecord,
        CancellationToken cancellationToken)
    {
        if (request.TargetRecordId is not { } targetRecordId)
        {
            throw new OperationException(
                OperationErrorCodes.TargetNotFound,
                "target_record_id is required for delete operations.",
                404);
        }

        if (request.ExpectedVersion is null)
        {
            throw new OperationException(
                OperationErrorCodes.ConcurrencyConflict,
                "expected_version is required for delete operations.",
                409);
        }

        var snapshot = await tx
            .LockRecordAsync(applicationId, entity.EntityDbId, targetRecordId, cancellationToken)
            .ConfigureAwait(false);
        if (snapshot is null)
        {
            if (await tx.RecordExistsIncludingDeletedAsync(applicationId, entity.EntityDbId, targetRecordId, cancellationToken)
                    .ConfigureAwait(false))
            {
                throw new OperationException(
                    OperationErrorCodes.ConcurrencyConflict,
                    $"Target record '{targetRecordId:D}' has already been deleted.",
                    409);
            }

            throw new OperationException(
                OperationErrorCodes.TargetNotFound,
                $"Target record '{targetRecordId:D}' was not found.",
                404);
        }

        var lockedAuthorization = EvaluateRecordAuthorization(
            principal,
            authorizationDecision,
            snapshot,
            fieldsToWrite: null);
        if (!lockedAuthorization.Allowed)
        {
            throw BuildRecordAuthorizationException(lockedAuthorization);
        }

        if (snapshot.Version != request.ExpectedVersion.Value)
        {
            throw new OperationException(
                OperationErrorCodes.ConcurrencyConflict,
                $"Expected version {request.ExpectedVersion} does not match the current version {snapshot.Version}.",
                409);
        }

        var computeSnapshot = BuildComputeView(snapshot.Data, authorizationDecision.FieldPolicies);
        foreach (var precondition in definition.Preconditions)
        {
            EnsureComputeReferencesAllowed(authorizationDecision.FieldPolicies, precondition.Expression);
            var evaluation = new RuleEvaluationContext(computeSnapshot, input, ruleContext);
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

        foreach (var phase in PreEffectRulePhases)
        {
            foreach (var rule in definition.RulesInPhase(phase))
            {
                EnsureComputeReferencesAllowed(authorizationDecision.FieldPolicies, rule.Expression);
                var evaluation = new RuleEvaluationContext(computeSnapshot, input, ruleContext);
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

        await DeleteBusinessRecordInTransactionAsync(
            entity,
            new DeleteRecordCommand(
                applicationCode,
                entity.EntityCode,
                targetRecordId,
                snapshot.Version,
                BuildBusinessContext(executionId, principal, correlationId)),
            tx,
            cancellationToken).ConfigureAwait(false);

        var completedAt = _timeProvider.GetUtcNow();
        var newVersion = snapshot.Version + 1;
        var outputObject = new JsonObject
        {
            ["record_id"] = targetRecordId.ToString("D"),
            ["deleted"] = true
        };
        var output = JsonElementFromNode(outputObject);
        _validator.ValidateOutput(definition.OutputSchema, output);
        var projectedOutput = _replayOutputProjector.ProjectOutput(
            output,
            targetRecordId,
            authorizationDecision.FieldPolicies);

        var outboxRecords = new List<OperationOutboxRecord>();
        var projectedEvents = new List<OperationEmittedEvent>();
        foreach (var domainEvent in definition.DomainEvents)
        {
            var payloadObject = new JsonObject
            {
                ["record_id"] = targetRecordId.ToString("D"),
                ["version"] = newVersion,
                ["data"] = JsonNode.Parse(snapshot.Data.GetRawText()),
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
                AggregateId: targetRecordId,
                Payload: payload,
                CorrelationId: correlationId,
                CreatedAt: completedAt));
            projectedEvents.Add(new OperationEmittedEvent
            {
                EventType = domainEvent.EventType,
                Payload = _replayOutputProjector.ProjectEventPayload(
                    payload,
                    targetRecordId,
                    definition.OperationId,
                    definition.Version,
                    authorizationDecision.FieldPolicies)
            });
        }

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

        var auditId = Guid.NewGuid();
        var auditPayload = BuildAuditPayload(
            definition,
            input,
            output,
            snapshot.Data,
            null,
            null,
            null,
            idempotencyKey);
        var faultContext = new OperationFaultContext(
            executionId,
            applicationCode,
            definition.OperationId,
            definition.Version,
            targetRecordId,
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
            targetRecordId,
            applicationCode,
            correlationId,
            inputHash,
            ruleVersions,
            auditPayload,
            OperationContractConstants.ExecutionStatusSucceeded,
            cancellationToken).ConfigureAwait(false);

        await WriteOutboxAsync(tx, outboxRecords, faultContext, cancellationToken).ConfigureAwait(false);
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

    private async Task<JsonArray> ProcessChildCollectionAsync(
        IOperationTransaction tx,
        OperationChildCollectionDefinition collection,
        JsonElement input,
        PrincipalContext principal,
        string applicationCode,
        Guid applicationId,
        ResolvedEntityDefinition parentEntity,
        Guid parentRecordId,
        Guid executionId,
        string correlationId,
        Dictionary<string, IReadOnlyDictionary<string, FieldPolicyRule>> childFieldPolicies,
        CancellationToken cancellationToken)
    {
        var relationship = await ResolveRelationshipForWriteAsync(applicationCode, collection.RelationshipId, cancellationToken)
            .ConfigureAwait(false);
        var supportedType = string.Equals(relationship.RelationshipType, "one_to_many", StringComparison.Ordinal)
            || string.Equals(relationship.RelationshipType, "one_to_one", StringComparison.Ordinal);
        if (!supportedType
            || relationship.SourceEntityDbId != parentEntity.EntityDbId
            || string.IsNullOrWhiteSpace(relationship.TargetFieldId))
        {
            throw new OperationException(
                OperationErrorCodes.InputInvalid,
                $"Relationship '{collection.RelationshipId}' cannot be used for aggregate children of entity '{parentEntity.EntityCode}'.",
                422);
        }

        if (input.ValueKind != JsonValueKind.Object
            || !input.TryGetProperty(collection.InputField, out var itemsElement)
            || itemsElement.ValueKind != JsonValueKind.Array)
        {
            throw new OperationException(
                OperationErrorCodes.InputInvalid,
                $"input.{collection.InputField} must be an array of child records for relationship '{collection.RelationshipId}'.",
                422);
        }

        var requestedCount = itemsElement.GetArrayLength();
        if (string.Equals(relationship.RelationshipType, "one_to_one", StringComparison.Ordinal) && requestedCount > 1)
        {
            throw new OperationException(
                OperationErrorCodes.InputInvalid,
                $"Relationship '{collection.RelationshipId}' is one_to_one and accepts at most one child record.",
                422);
        }

        var childEntity = await ResolveEntityForWriteAsync(applicationCode, relationship.TargetEntityCode, cancellationToken)
            .ConfigureAwait(false);
        var childDecision = await _pdp
            .EvaluateAsync(
                new AuthorizationRequest(
                    principal,
                    applicationId,
                    applicationCode,
                    childEntity.EntityCode,
                    OperationContractConstants.ChildPdpActionCreate),
                cancellationToken)
            .ConfigureAwait(false);
        if (childDecision.Decision != AuthorizationDecisionType.Permit)
        {
            throw new OperationException(
                OperationErrorCodes.Forbidden,
                $"The principal is not authorized to create '{childEntity.EntityCode}' records.",
                403);
        }

        childFieldPolicies[collection.RelationshipId] = childDecision.FieldPolicies;

        var recordsOutput = new JsonArray();
        foreach (var item in itemsElement.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object)
            {
                throw new OperationException(
                    OperationErrorCodes.InputInvalid,
                    $"input.{collection.InputField} must contain JSON objects.",
                    422);
            }

            var injected = InjectField(item, relationship.TargetFieldId, parentRecordId);
            var writtenFields = injected.ValueKind == JsonValueKind.Object
                ? injected.EnumerateObject().Select(static property => property.Name).ToArray()
                : [];
            var childRecordId = Guid.NewGuid();
            var childSnapshot = new OperationRecordSnapshot(
                Id: childRecordId,
                ApplicationId: applicationId,
                EntityId: childEntity.EntityDbId,
                Version: 1,
                Data: EmptyObject(),
                OwnerDepartmentId: principal.ActiveDepartmentId,
                OwnerUserId: principal.PrincipalId,
                CreatedBy: principal.PrincipalId);
            var childAuthorization = EvaluateRecordAuthorization(
                principal,
                childDecision,
                childSnapshot,
                writtenFields);
            if (!childAuthorization.Allowed)
            {
                throw BuildRecordAuthorizationException(childAuthorization);
            }

            var childRecord = await CreateBusinessRecordInTransactionAsync(
                childEntity,
                new CreateRecordCommand(
                    applicationCode,
                    childEntity.EntityCode,
                    injected,
                    Children: null,
                    Context: BuildBusinessContext(executionId, principal, correlationId)),
                childRecordId,
                tx,
                cancellationToken).ConfigureAwait(false);

            recordsOutput.Add(new JsonObject
            {
                ["record_id"] = childRecord.Id.ToString("D"),
                ["version"] = childRecord.Version,
                ["data"] = JsonNode.Parse(childRecord.Data.GetRawText())
            });
        }

        return recordsOutput;
    }

    private async Task ApplyParentBindingAsync(
        IOperationTransaction tx,
        OperationParentBindingDefinition binding,
        JsonElement input,
        JsonObject mutableData,
        HashSet<string> changedFieldIds,
        PrincipalContext principal,
        Guid applicationId,
        string applicationCode,
        ResolvedEntityDefinition childEntity,
        CancellationToken cancellationToken)
    {
        if (input.ValueKind != JsonValueKind.Object
            || !input.TryGetProperty(binding.InputField, out var parentValueElement)
            || parentValueElement.ValueKind != JsonValueKind.String
            || !Guid.TryParse(parentValueElement.GetString(), out var parentRecordId)
            || parentRecordId == Guid.Empty)
        {
            throw new OperationException(
                OperationErrorCodes.InputInvalid,
                $"input.{binding.InputField} must be a parent record UUID.",
                422);
        }

        var relationship = await ResolveRelationshipForWriteAsync(applicationCode, binding.RelationshipId, cancellationToken)
            .ConfigureAwait(false);
        var supportedType = string.Equals(relationship.RelationshipType, "one_to_many", StringComparison.Ordinal)
            || string.Equals(relationship.RelationshipType, "one_to_one", StringComparison.Ordinal);
        if (!supportedType
            || relationship.TargetEntityDbId != childEntity.EntityDbId
            || string.IsNullOrWhiteSpace(relationship.TargetFieldId))
        {
            throw new OperationException(
                OperationErrorCodes.InputInvalid,
                $"Relationship '{binding.RelationshipId}' cannot bind a '{childEntity.EntityCode}' record to a parent record.",
                422);
        }

        var parentEntity = await ResolveEntityForWriteAsync(applicationCode, relationship.SourceEntityCode, cancellationToken)
            .ConfigureAwait(false);
        var parentSnapshot = await tx
            .LockRecordAsync(applicationId, parentEntity.EntityDbId, parentRecordId, cancellationToken)
            .ConfigureAwait(false);
        if (parentSnapshot is null)
        {
            if (await tx.RecordExistsIncludingDeletedAsync(applicationId, parentEntity.EntityDbId, parentRecordId, cancellationToken)
                    .ConfigureAwait(false))
            {
                throw new OperationException(
                    OperationErrorCodes.PreconditionFailed,
                    $"Parent record '{parentRecordId:D}' is not active.",
                    409);
            }

            throw new OperationException(
                OperationErrorCodes.TargetNotFound,
                $"Parent record '{parentRecordId:D}' was not found for entity '{parentEntity.EntityCode}'.",
                404);
        }

        var parentDecision = await _pdp
            .EvaluateAsync(
                new AuthorizationRequest(
                    principal,
                    applicationId,
                    applicationCode,
                    parentEntity.EntityCode,
                    OperationContractConstants.ParentPdpActionUpdate),
                cancellationToken)
            .ConfigureAwait(false);
        if (parentDecision.Decision != AuthorizationDecisionType.Permit)
        {
            throw new OperationException(
                OperationErrorCodes.Forbidden,
                $"The principal is not authorized to bind records to '{parentEntity.EntityCode}'.",
                403);
        }

        var parentAuthorization = EvaluateRecordAuthorization(
            principal,
            parentDecision,
            parentSnapshot,
            fieldsToWrite: null);
        if (!parentAuthorization.Allowed)
        {
            throw BuildRecordAuthorizationException(parentAuthorization);
        }

        mutableData[relationship.TargetFieldId] = parentRecordId.ToString("D");
        changedFieldIds.Add(relationship.TargetFieldId);
    }

    private async Task<ResolvedRelationshipDefinition> ResolveRelationshipForWriteAsync(
        string applicationCode,
        string relationshipId,
        CancellationToken cancellationToken)
    {
        try
        {
            return await _identityResolver
                .ResolvePublishedRelationshipAsync(applicationCode, relationshipId, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (BusinessDataException exception)
        {
            throw BusinessDataOperationExceptionMapper.Map(exception);
        }
    }

    private async Task<ResolvedEntityDefinition> ResolveEntityForWriteAsync(
        string applicationCode,
        string entityCode,
        CancellationToken cancellationToken)
    {
        try
        {
            return await _identityResolver
                .ResolvePublishedEntityAsync(applicationCode, entityCode, null, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (BusinessDataException exception)
        {
            throw BusinessDataOperationExceptionMapper.Map(exception);
        }
    }

    private static IBusinessExecutionContext BuildBusinessContext(
        Guid executionId,
        PrincipalContext principal,
        string correlationId) =>
        new BusinessExecutionContext
        {
            ExecutionId = executionId,
            PrincipalId = principal.PrincipalId,
            InitiatorId = principal.PrincipalId,
            CurrentDepartmentId = principal.ActiveDepartmentId,
            Source = "operation",
            CorrelationId = correlationId,
            ApplicationReleaseId = string.Empty
        };

    private static JsonElement InjectField(JsonElement data, string fieldId, Guid value)
    {
        var node = JsonNode.Parse(data.GetRawText())!.AsObject();
        node[fieldId] = value.ToString("D");
        return JsonSerializer.SerializeToElement(node);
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

        Guid targetRecordId;
        if (definition.IsCreate)
        {
            targetRecordId = existing.TargetRecordId
                ?? throw new OperationException(
                    OperationErrorCodes.TargetNotFound,
                    "The idempotency record does not identify the created target record.",
                    404);
        }
        else
        {
            if (request.TargetRecordId is not { } requestedTargetRecordId
                || existing.TargetRecordId != requestedTargetRecordId)
            {
                throw new OperationException(
                    OperationErrorCodes.TargetNotFound,
                    "target_record_id is missing or does not identify the replay target.",
                    404);
            }

            targetRecordId = requestedTargetRecordId;
        }

        var snapshot = definition.IsDelete
            ? await tx.LockRecordIncludingDeletedAsync(applicationId, entity.EntityDbId, targetRecordId, cancellationToken)
                .ConfigureAwait(false)
            : await tx.LockRecordAsync(applicationId, entity.EntityDbId, targetRecordId, cancellationToken)
                .ConfigureAwait(false);
        if (snapshot is null)
        {
            if (!definition.IsCreate)
            {
                throw new OperationException(
                    OperationErrorCodes.TargetNotFound,
                    $"Target record '{targetRecordId:D}' was not found.",
                    404);
            }
        }
        else
        {
            var lockedAuthorization = EvaluateRecordAuthorization(
                principal,
                authorizationDecision,
                snapshot,
                fieldsToWrite: null);
            if (!lockedAuthorization.Allowed)
            {
                throw BuildRecordAuthorizationException(lockedAuthorization);
            }

            if (definition.AggregateMutations.Count > 0)
            {
                if (definition.ParentAuthorization is null)
                {
                    throw UnsafeReplayException();
                }

                var parentDecision = await _pdp.EvaluateAsync(
                    new AuthorizationRequest(
                        principal,
                        applicationId,
                        entity.ApplicationCode,
                        entity.EntityCode,
                        definition.ParentAuthorization.Action),
                    cancellationToken).ConfigureAwait(false);
                if (parentDecision.Decision != AuthorizationDecisionType.Permit
                    || !EvaluateRecordAuthorization(principal, parentDecision, snapshot, fieldsToWrite: null).Allowed)
                {
                    throw UnsafeReplayException();
                }
            }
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

        var parentFieldPolicies = authorizationDecision.FieldPolicies;
        Dictionary<string, IReadOnlyDictionary<string, FieldPolicyRule>>? childFieldPolicies = null;
        var aggregateChildTargets = new List<(string RelationshipId, Guid EntityId, AuthorizationDecision Decision)>();
        if (definition.AggregateMutations.Count > 0)
        {
            if (definition.ChildAuthorization is null)
            {
                throw UnsafeReplayException();
            }

            if (definition.ParentAuthorization is null)
            {
                throw UnsafeReplayException();
            }

            var replayParentDecision = await _pdp.EvaluateAsync(
                new AuthorizationRequest(
                    principal,
                    applicationId,
                    entity.ApplicationCode,
                    entity.EntityCode,
                    definition.ParentAuthorization.Action),
                cancellationToken).ConfigureAwait(false);
            if (replayParentDecision.Decision != AuthorizationDecisionType.Permit)
            {
                throw UnsafeReplayException();
            }

            parentFieldPolicies = replayParentDecision.FieldPolicies;
            childFieldPolicies = new Dictionary<string, IReadOnlyDictionary<string, FieldPolicyRule>>(StringComparer.Ordinal);
            foreach (var mutation in definition.AggregateMutations)
            {
                try
                {
                    var relationship = await _identityResolver
                        .ResolvePublishedRelationshipAsync(entity.ApplicationCode, mutation.RelationshipId, cancellationToken)
                        .ConfigureAwait(false);
                    var childEntity = await _identityResolver
                        .ResolvePublishedEntityAsync(entity.ApplicationCode, relationship.TargetEntityCode, null, cancellationToken)
                        .ConfigureAwait(false);
                    var action = mutation.Operation switch
                    {
                        "create" => definition.ChildAuthorization.CreateAction,
                        "update" => definition.ChildAuthorization.UpdateAction,
                        "delete" => definition.ChildAuthorization.DeleteAction,
                        _ => throw UnsafeReplayException()
                    };
                    var childDecision = await _pdp.EvaluateAsync(
                        new AuthorizationRequest(
                            principal,
                            applicationId,
                            entity.ApplicationCode,
                            childEntity.EntityCode,
                            action),
                        cancellationToken).ConfigureAwait(false);
                    if (childDecision.Decision != AuthorizationDecisionType.Permit)
                    {
                        throw UnsafeReplayException();
                    }

                    childFieldPolicies[mutation.RelationshipId] = childDecision.FieldPolicies;
                    aggregateChildTargets.Add((mutation.RelationshipId, childEntity.EntityDbId, childDecision));
                }
                catch (OperationException)
                {
                    throw;
                }
                catch (Exception exception)
                {
                    throw UnsafeReplayException(exception);
                }
            }
        }

        if (definition.ChildCollections.Count > 0)
        {
            childFieldPolicies = new Dictionary<string, IReadOnlyDictionary<string, FieldPolicyRule>>(StringComparer.Ordinal);
            foreach (var collection in definition.ChildCollections)
            {
                try
                {
                    var relationship = await _identityResolver
                        .ResolvePublishedRelationshipAsync(entity.ApplicationCode, collection.RelationshipId, cancellationToken)
                        .ConfigureAwait(false);
                    var childEntity = await _identityResolver
                        .ResolvePublishedEntityAsync(entity.ApplicationCode, relationship.TargetEntityCode, null, cancellationToken)
                        .ConfigureAwait(false);
                    var childDecision = await _pdp
                        .EvaluateAsync(
                            new AuthorizationRequest(
                                principal,
                                applicationId,
                                entity.ApplicationCode,
                                childEntity.EntityCode,
                                OperationContractConstants.ChildPdpActionCreate),
                            cancellationToken)
                        .ConfigureAwait(false);
                    if (childDecision.Decision != AuthorizationDecisionType.Permit)
                    {
                        throw UnsafeReplayException();
                    }

                    childFieldPolicies[collection.RelationshipId] = childDecision.FieldPolicies;
                }
                catch (OperationException)
                {
                    throw;
                }
                catch (Exception exception)
                {
                    throw UnsafeReplayException(exception);
                }
            }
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

                if (definition.AggregateMutations.Count > 0)
                {
                    if (!output.TryGetProperty("children", out var storedChildren)
                        || storedChildren.ValueKind != JsonValueKind.Object)
                    {
                        throw new OperationReplayOutputProjectionException(
                            "A persisted aggregate output is missing its child collections.");
                    }

                    foreach (var mutation in definition.AggregateMutations)
                    {
                        var target = aggregateChildTargets.SingleOrDefault(
                            candidate => string.Equals(candidate.RelationshipId, mutation.RelationshipId, StringComparison.Ordinal));
                        if (target.EntityId == Guid.Empty
                            || !storedChildren.TryGetProperty(mutation.RelationshipId, out var storedCollection)
                            || storedCollection.ValueKind != JsonValueKind.Array)
                        {
                            throw new OperationReplayOutputProjectionException(
                                "A persisted aggregate output has an unknown child collection.");
                        }

                        foreach (var childOutput in storedCollection.EnumerateArray())
                        {
                            if (childOutput.ValueKind != JsonValueKind.Object
                                || !childOutput.TryGetProperty("record_id", out var childIdElement)
                                || childIdElement.ValueKind != JsonValueKind.String
                                || !Guid.TryParse(childIdElement.GetString(), out var childRecordId))
                            {
                                throw new OperationReplayOutputProjectionException(
                                    "A persisted aggregate output has an invalid child record identity.");
                            }

                            OperationRecordSnapshot? childSnapshot;
                            if (string.Equals(mutation.Operation, "delete", StringComparison.Ordinal))
                            {
                                // A successful child-delete replay must not expose a still-active
                                // row; authorize the retained soft-deleted snapshot by its owner scope.
                                var activeChild = await tx.GetRecordSnapshotAsync(
                                    applicationId,
                                    target.EntityId,
                                    childRecordId,
                                    cancellationToken).ConfigureAwait(false);
                                if (activeChild is not null)
                                {
                                    throw UnsafeReplayException();
                                }

                                childSnapshot = await tx.LockRecordIncludingDeletedAsync(
                                    applicationId,
                                    target.EntityId,
                                    childRecordId,
                                    cancellationToken).ConfigureAwait(false);
                            }
                            else
                            {
                                childSnapshot = await tx.GetRecordSnapshotAsync(
                                    applicationId,
                                    target.EntityId,
                                    childRecordId,
                                    cancellationToken).ConfigureAwait(false);
                            }

                            if (childSnapshot is null)
                            {
                                throw UnsafeReplayException();
                            }

                            if (!EvaluateRecordAuthorization(
                                principal,
                                target.Decision,
                                childSnapshot,
                                fieldsToWrite: null).Allowed)
                            {
                                throw new OperationException(
                                    OperationErrorCodes.ChildForbidden,
                                    "The principal is not authorized to replay one or more child records.",
                                    403);
                            }
                        }
                    }
                }

                projectedOutput = _replayOutputProjector.ProjectOutput(
                    output,
                    targetRecordId,
                    parentFieldPolicies,
                    childFieldPolicies);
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

                if (payload.ValueKind != JsonValueKind.Object
                    || !payload.TryGetProperty("record_id", out var eventRecordIdElement)
                    || eventRecordIdElement.ValueKind != JsonValueKind.String
                    || !Guid.TryParse(eventRecordIdElement.GetString(), out var eventRecordId))
                {
                    throw new OperationReplayOutputProjectionException(
                        "A persisted operation event has an invalid aggregate record identity.");
                }

                var eventFieldPolicies = parentFieldPolicies;
                if (eventRecordId != targetRecordId)
                {
                    var matchingPolicies = new List<IReadOnlyDictionary<string, FieldPolicyRule>>();
                    foreach (var target in aggregateChildTargets)
                    {
                        if (await tx.RecordExistsIncludingDeletedAsync(
                                applicationId,
                                target.EntityId,
                                eventRecordId,
                                cancellationToken).ConfigureAwait(false))
                        {
                            matchingPolicies.Add(target.Decision.FieldPolicies);
                        }
                    }

                    if (matchingPolicies.Count != 1)
                    {
                        throw new OperationReplayOutputProjectionException(
                            "A persisted aggregate event cannot be matched to exactly one authorized child entity.");
                    }

                    eventFieldPolicies = matchingPolicies[0];
                }

                events.Add(new OperationEmittedEvent
                {
                    EventType = storedEvent.EventType,
                    Payload = _replayOutputProjector.ProjectEventPayload(
                        payload,
                        eventRecordId,
                        definition.OperationId,
                        definition.Version,
                        eventFieldPolicies)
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
            // Historical rejected executions may have persisted the old state-transition message
            // containing the current field value; never re-emit it on replay.
            var replayedMessage = string.Equals(
                execution.ResultCode,
                OperationErrorCodes.StateTransitionInvalid,
                StringComparison.Ordinal)
                ? StateTransitionReplayMessage
                : execution.ResultMessage ?? string.Empty;
            error = new OperationExecutionError
            {
                Code = execution.ResultCode,
                Message = replayedMessage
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
        Guid? targetRecordId,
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

    private static JsonElement RedactWorkflowTaskInputForAudit(JsonElement input)
    {
        if (input.ValueKind != JsonValueKind.Object
            || !input.TryGetProperty("input", out var taskInput)
            || taskInput.ValueKind != JsonValueKind.Object)
            return input;

        var payload = JsonNode.Parse(input.GetRawText()) as JsonObject;
        if (payload?["input"] is JsonObject taskInputObject)
        {
            foreach (var propertyName in taskInputObject.Select(pair => pair.Key).ToArray())
                taskInputObject[propertyName] = "***";
        }

        return payload is null ? input : JsonElementFromNode(payload);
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
        if (string.Equals(
            definition.OperationKind,
            OperationContractConstants.OperationKindWorkflowTaskAction,
            StringComparison.Ordinal))
        {
            input = RedactWorkflowTaskInputForAudit(input);
        }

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

    private JsonElement BuildComputeView(
        JsonElement data,
        IReadOnlyDictionary<string, FieldPolicyRule> fieldPolicies)
    {
        if (data.ValueKind != JsonValueKind.Object || fieldPolicies.Count == 0)
        {
            return data;
        }

        var filtered = new JsonObject();
        foreach (var property in data.EnumerateObject())
        {
            if (_fieldAccessEvaluator.IsFieldAllowed(fieldPolicies, property.Name, FieldAccessPurpose.Compute))
            {
                filtered[property.Name] = JsonNode.Parse(property.Value.GetRawText());
            }
        }

        return JsonElementFromNode(filtered);
    }

    private void EnsureComputeReferencesAllowed(
        IReadOnlyDictionary<string, FieldPolicyRule> fieldPolicies,
        RuleExpression expression)
    {
        var referenced = RuleExpressionFields.CollectFieldReferences(expression);
        if (referenced.Count == 0)
        {
            return;
        }

        var decision = _fieldAccessEvaluator.Evaluate(fieldPolicies, referenced, FieldAccessPurpose.Compute);
        if (decision.IsAllowed)
        {
            return;
        }

        var deniedFields = string.Join(", ", decision.DeniedFields.OrderBy(static field => field, StringComparer.Ordinal));
        throw new OperationException(
            OperationErrorCodes.FieldForbidden,
            $"One or more referenced fields are not permitted for computation: {deniedFields}.",
            403);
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

    private async Task<BusinessRecordResult> CreateBusinessRecordInTransactionAsync(
        ResolvedEntityDefinition entity,
        CreateRecordCommand command,
        Guid recordId,
        IBusinessDataTransactionScope transaction,
        CancellationToken cancellationToken)
    {
        try
        {
            return await _businessDataWritePort
                .CreateInTransactionAsync(entity, command, recordId, transaction, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (BusinessDataException exception)
        {
            throw BusinessDataOperationExceptionMapper.Map(exception);
        }
    }

    private async Task<BusinessRecordResult> UpdateBusinessRecordInTransactionAsync(
        ResolvedEntityDefinition entity,
        UpdateRecordCommand command,
        IBusinessDataTransactionScope transaction,
        CancellationToken cancellationToken)
    {
        try
        {
            return await _businessDataWritePort
                .UpdateInTransactionAsync(entity, command, transaction, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (BusinessDataException exception)
        {
            throw BusinessDataOperationExceptionMapper.Map(exception);
        }
    }

    private async Task DeleteBusinessRecordInTransactionAsync(
        ResolvedEntityDefinition entity,
        DeleteRecordCommand command,
        IBusinessDataTransactionScope transaction,
        CancellationToken cancellationToken)
    {
        try
        {
            await _businessDataWritePort
                .DeleteInTransactionAsync(entity, command, transaction, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (BusinessDataException exception)
        {
            throw BusinessDataOperationExceptionMapper.Map(exception);
        }
    }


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


}
