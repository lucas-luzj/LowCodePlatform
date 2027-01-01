using System.Text.Json;
using System.Text.Json.Nodes;
using LowCodePlatform.Authorization.Application.Abstractions;
using LowCodePlatform.Authorization.Contracts;
using LowCodePlatform.BusinessData.Application.Abstractions;
using LowCodePlatform.BusinessData.Contracts;
using LowCodePlatform.Definition.Application.Abstractions;
using LowCodePlatform.Operation.Application.Abstractions;
using LowCodePlatform.Operation.Contracts;
using LowCodePlatform.Operation.Domain.Bep;
using LowCodePlatform.Operation.Domain.Rules;

namespace LowCodePlatform.Operation.Application.Bep;

/// <summary>
/// Constrained BEP execution graph runtime. Executes only the frozen node set
/// (read/compute/operation/decision/parallel/join/end) in deterministic topological order,
/// persists per-node checkpoints and supports resuming from the last safe checkpoint.
/// No arbitrary code, SQL or dynamic expressions are ever executed.
/// </summary>
public sealed class BepRuntime : IBepRuntime
{
    private const string MetaKey = "_bep";
    private const string ReadAction = "read";
    private const int DefaultMaxDurationSeconds = 300;
    private const int DefaultMaxNodes = 1000;

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.General);

    private readonly IBepDefinitionRepository _definitions;
    private readonly IApplicationRepository _applications;
    private readonly IBepExecutionStore _store;
    private readonly IOperationRuntime _operationRuntime;
    private readonly IBusinessDataRuntime _businessDataRuntime;
    private readonly IAuthorizationPdp _pdp;
    private readonly IApplicationAccessEvaluator _applicationAccessEvaluator;
    private readonly IRecordAuthorizationEvaluator _recordAuthorizationEvaluator;
    private readonly IFieldAccessEvaluator _fieldAccessEvaluator;
    private readonly TimeProvider _timeProvider;

    public BepRuntime(
        IBepDefinitionRepository definitions,
        IApplicationRepository applications,
        IBepExecutionStore store,
        IOperationRuntime operationRuntime,
        IBusinessDataRuntime businessDataRuntime,
        IAuthorizationPdp pdp,
        IApplicationAccessEvaluator applicationAccessEvaluator,
        IRecordAuthorizationEvaluator recordAuthorizationEvaluator,
        IFieldAccessEvaluator fieldAccessEvaluator,
        TimeProvider timeProvider)
    {
        _definitions = definitions ?? throw new ArgumentNullException(nameof(definitions));
        _applications = applications ?? throw new ArgumentNullException(nameof(applications));
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _operationRuntime = operationRuntime ?? throw new ArgumentNullException(nameof(operationRuntime));
        _businessDataRuntime = businessDataRuntime ?? throw new ArgumentNullException(nameof(businessDataRuntime));
        _pdp = pdp ?? throw new ArgumentNullException(nameof(pdp));
        _applicationAccessEvaluator = applicationAccessEvaluator
            ?? throw new ArgumentNullException(nameof(applicationAccessEvaluator));
        _recordAuthorizationEvaluator = recordAuthorizationEvaluator
            ?? throw new ArgumentNullException(nameof(recordAuthorizationEvaluator));
        _fieldAccessEvaluator = fieldAccessEvaluator
            ?? throw new ArgumentNullException(nameof(fieldAccessEvaluator));
        _timeProvider = timeProvider ?? throw new ArgumentNullException(nameof(timeProvider));
    }

    public async Task<BepInstanceResult> StartAsync(
        BepStartCommand command,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        EnsureBusinessPrincipal(command.Principal);

        var applicationCode = command.ApplicationCode?.Trim() ?? string.Empty;
        var bepId = command.BepId?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(applicationCode) || string.IsNullOrWhiteSpace(bepId))
        {
            throw new OperationException(
                BepRuntimeErrorCodes.InputInvalid,
                "application_code and bep_id are required.",
                400);
        }

        if (command.OperationExecutionId == Guid.Empty)
        {
            throw new OperationException(
                BepRuntimeErrorCodes.InputInvalid,
                "operation_execution_id must be a non-empty UUID when supplied.",
                400);
        }

        var maxDuration = command.MaxDurationSeconds ?? DefaultMaxDurationSeconds;
        var maxNodes = command.MaxNodes ?? DefaultMaxNodes;
        if (maxDuration < 1 || maxNodes < 1)
        {
            throw new OperationException(
                BepRuntimeErrorCodes.InputInvalid,
                "max_duration_seconds and max_nodes must be positive integers.",
                400);
        }

        // Application status and application.access must be checked before resolving a
        // published BEP, otherwise callers can probe protected definition existence.
        await EnsureApplicationRuntimeAccessByCodeAsync(
            command.Principal,
            applicationCode,
            cancellationToken).ConfigureAwait(false);

        var correlationId = string.IsNullOrWhiteSpace(command.CorrelationId)
            ? Guid.NewGuid().ToString("N")
            : command.CorrelationId;

        if (command.OperationExecutionId is { } operationExecutionId)
        {
            var existing = await _store.GetInstanceByOperationExecutionIdAsync(
                operationExecutionId,
                cancellationToken).ConfigureAwait(false);
            if (existing is not null)
            {
                return await ReturnExistingOperationExecutionInstanceAsync(
                    existing,
                    command,
                    cancellationToken).ConfigureAwait(false);
            }
        }

        var definitionRecord = await _definitions
            .GetPublishedAsync(applicationCode, bepId, command.BepVersion, cancellationToken)
            .ConfigureAwait(false);
        if (definitionRecord is null)
        {
            throw new OperationException(
                BepRuntimeErrorCodes.DefinitionNotFound,
                $"Published BEP '{bepId}' was not found in application '{applicationCode}'.",
                404);
        }

        var document = definitionRecord.Document
            ?? throw new OperationException(
                BepErrorCodes.InvalidDefinition,
                "Published BEP definition content is missing.",
                422);

        var now = _timeProvider.GetUtcNow();
        var runtimeContext = MergeInitialContext(command.Context, command.Input);
        runtimeContext[MetaKey] = BuildMeta(
            maxDuration,
            maxNodes,
            command.BusinessKey,
            command.Principal);

        var instance = new BepInstanceRecord(
            Id: Guid.NewGuid(),
            ApplicationId: definitionRecord.ApplicationDbId,
            ApplicationCode: definitionRecord.ApplicationCode,
            BepId: document.BepId,
            BepVersion: definitionRecord.Version,
            PrincipalId: command.Principal.PrincipalId,
            ActiveDepartmentId: command.Principal.ActiveDepartmentId,
            Status: OperationContractConstants.BepStatusRunning,
            Context: NodeToElement(runtimeContext),
            Output: null,
            ErrorCode: null,
            ErrorMessage: null,
            CorrelationId: correlationId,
            CreatedAt: now,
            UpdatedAt: now,
            CompletedAt: null,
            OperationExecutionId: command.OperationExecutionId);

        var persistedInstance = await _store.CreateInstanceAsync(instance, cancellationToken).ConfigureAwait(false);
        if (persistedInstance.Id != instance.Id)
        {
            return await ReturnExistingOperationExecutionInstanceAsync(
                persistedInstance,
                command,
                cancellationToken).ConfigureAwait(false);
        }

        var states = new Dictionary<string, NodeExecutionState>(StringComparer.Ordinal);
        var budget = new BepExecutionBudget(maxDuration, maxNodes);
        return await RunAsync(instance, document, runtimeContext, states, command.Principal, budget, cancellationToken)
            .ConfigureAwait(false);
    }

    private async Task<BepInstanceResult> ReturnExistingOperationExecutionInstanceAsync(
        BepInstanceRecord existing,
        BepStartCommand command,
        CancellationToken cancellationToken)
    {
        if (!string.Equals(existing.ApplicationCode, command.ApplicationCode?.Trim(), StringComparison.Ordinal)
            || !string.Equals(existing.BepId, command.BepId?.Trim(), StringComparison.Ordinal)
            || (command.BepVersion is { } requestedVersion && requestedVersion != existing.BepVersion)
            || existing.PrincipalId != command.Principal.PrincipalId
            || existing.ActiveDepartmentId != command.Principal.ActiveDepartmentId
            || existing.OperationExecutionId != command.OperationExecutionId)
        {
            throw new OperationException(
                BepRuntimeErrorCodes.Forbidden,
                "The Operation execution identity is already bound to a different BEP instance.",
                403);
        }

        if (string.Equals(existing.Status, OperationContractConstants.BepStatusRunning, StringComparison.Ordinal))
        {
            return await ResumeAsync(existing.Id, command.Principal, cancellationToken).ConfigureAwait(false);
        }

        return await GetInstanceAsync(existing.Id, command.Principal, cancellationToken).ConfigureAwait(false)
            ?? throw new OperationException(
                BepRuntimeErrorCodes.InstanceNotFound,
                "The existing BEP instance could not be loaded.",
                404);
    }

    public async Task<BepInstanceResult> ResumeAsync(
        Guid instanceId,
        PrincipalContext principal,
        CancellationToken cancellationToken = default)
    {
        EnsureBusinessPrincipal(principal);
        var instance = await _store.GetInstanceAsync(instanceId, cancellationToken).ConfigureAwait(false)
            ?? throw new OperationException(
                BepRuntimeErrorCodes.InstanceNotFound,
                $"BEP instance '{instanceId:D}' was not found.",
                404);
        EnsureInstanceAccess(principal, instance);
        await EnsureApplicationActiveByIdAsync(instance.ApplicationId, cancellationToken).ConfigureAwait(false);
        await EnsureApplicationAccessAsync(
            principal,
            instance.ApplicationId,
            instance.ApplicationCode,
            cancellationToken).ConfigureAwait(false);

        var nodeRecords = await _store.ListNodeExecutionsAsync(instanceId, cancellationToken).ConfigureAwait(false);
        var states = new Dictionary<string, NodeExecutionState>(StringComparer.Ordinal);
        foreach (var record in nodeRecords)
        {
            states[record.NodeId] = NodeExecutionState.FromRecord(record);
        }

        if (!string.Equals(instance.Status, OperationContractConstants.BepStatusRunning, StringComparison.Ordinal))
        {
            return BuildResult(instance, OrderStatesForOutput(states));
        }

        var document = (await _definitions
            .GetPublishedAsync(instance.ApplicationCode, instance.BepId, instance.BepVersion, cancellationToken)
            .ConfigureAwait(false))?.Document
            ?? throw new OperationException(
                BepRuntimeErrorCodes.DefinitionNotFound,
                $"Published BEP '{instance.BepId}' version {instance.BepVersion} was not found.",
                404);

        var runtimeContext = ParseObject(instance.Context) ?? new JsonObject();
        var (budget, businessKey) = ReadResumeMetadata(runtimeContext);
        _ = businessKey;
        return await RunAsync(instance, document, runtimeContext, states, principal, budget, cancellationToken)
            .ConfigureAwait(false);
    }

    public async Task<BepInstanceResult?> GetInstanceAsync(
        Guid instanceId,
        PrincipalContext principal,
        CancellationToken cancellationToken = default)
    {
        EnsureBusinessPrincipal(principal);
        var instance = await _store.GetInstanceAsync(instanceId, cancellationToken).ConfigureAwait(false);
        if (instance is null)
        {
            return null;
        }

        EnsureInstanceAccess(principal, instance);
        await EnsureApplicationActiveByIdAsync(instance.ApplicationId, cancellationToken).ConfigureAwait(false);
        await EnsureApplicationAccessAsync(
            principal,
            instance.ApplicationId,
            instance.ApplicationCode,
            cancellationToken).ConfigureAwait(false);

        var nodeRecords = await _store.ListNodeExecutionsAsync(instanceId, cancellationToken).ConfigureAwait(false);
        var states = new Dictionary<string, NodeExecutionState>(StringComparer.Ordinal);
        foreach (var record in nodeRecords)
        {
            states[record.NodeId] = NodeExecutionState.FromRecord(record);
        }

        return BuildResult(instance, OrderStatesForOutput(states));
    }

    private async Task<BepInstanceResult> RunAsync(
        BepInstanceRecord instance,
        BepDefinitionDocument document,
        JsonObject runtimeContext,
        Dictionary<string, NodeExecutionState> states,
        PrincipalContext principal,
        BepExecutionBudget budget,
        CancellationToken cancellationToken)
    {
        IReadOnlyList<string> order;
        try
        {
            order = BepTopologicalSorter.Sort(document);
        }
        catch (OperationException exception)
        {
            throw new OperationException(
                BepErrorCodes.InvalidDefinition,
                "Published BEP definition failed validation.",
                422,
                exception.Diagnostics,
                exception);
        }

        var nodes = document.Nodes ?? [];
        var nodeById = nodes
            .Where(static node => node is not null)
            .ToDictionary(static node => node.NodeId, StringComparer.Ordinal);

        foreach (var nodeId in order)
        {
            if (!states.TryGetValue(nodeId, out var existing))
            {
                var node = nodeById[nodeId];
                var created = new NodeExecutionState
                {
                    Id = Guid.NewGuid(),
                    NodeId = nodeId,
                    NodeType = node.Type,
                    Status = OperationContractConstants.BepNodeStatusPending,
                    Attempt = 0
                };
                states[nodeId] = created;
                await PersistNodeAsync(instance.Id, created, cancellationToken).ConfigureAwait(false);
            }
            else if (string.IsNullOrWhiteSpace(existing.NodeType) && nodeById.TryGetValue(nodeId, out var known))
            {
                existing.NodeType = known.Type;
            }
        }

        var edges = document.Edges ?? [];
        var incoming = BuildIncomingEdges(order, edges);
        var outgoing = BuildOutgoingEdges(order, edges);
        var scope = new ExecutionScope(
            principal.PrincipalId,
            principal.ActiveDepartmentId,
            instance.CorrelationId,
            order,
            new FieldAuthorizationScope(
                _fieldAccessEvaluator,
                nodes.Where(static node => node is not null && string.Equals(
                        node.Type,
                        OperationContractConstants.BepNodeTypeRead,
                        StringComparison.Ordinal))
                    .Select(static node => node.NodeId)));

        // If a prior read node succeeded before an interrupted run, all later checkpoints
        // may contain values derived from data authorized under an older policy/ownership state.
        // Re-run the downstream subgraph after refreshing that read; Operation node idempotency
        // prevents duplicate writes when a downstream operation had already committed.
        var firstCompletedReadIndex = -1;
        for (var index = 0; index < order.Count; index++)
        {
            var candidate = states[order[index]];
            if (string.Equals(candidate.Status, OperationContractConstants.BepNodeStatusSucceeded, StringComparison.Ordinal)
                && string.Equals(nodeById[order[index]].Type, OperationContractConstants.BepNodeTypeRead, StringComparison.Ordinal))
            {
                firstCompletedReadIndex = index;
                break;
            }
        }

        if (firstCompletedReadIndex >= 0)
        {
            for (var index = firstCompletedReadIndex + 1; index < order.Count; index++)
            {
                var downstream = states[order[index]];
                downstream.Status = OperationContractConstants.BepNodeStatusPending;
                downstream.Input = null;
                downstream.Output = null;
                downstream.ErrorCode = null;
                downstream.ErrorMessage = null;
                downstream.StartedAt = null;
                downstream.CompletedAt = null;
                runtimeContext.Remove(downstream.NodeId);
                await PersistNodeAsync(instance.Id, downstream, cancellationToken).ConfigureAwait(false);
            }

            await PersistCheckpointAsync(instance.Id, runtimeContext, cancellationToken).ConfigureAwait(false);
        }

        var executedNodeIds = new HashSet<string>(
            states.Values.Where(static state => state.Attempt > 0).Select(static state => state.NodeId),
            StringComparer.Ordinal);
        var executedNodeCount = executedNodeIds.Count;
        var instanceStatus = OperationContractConstants.BepStatusRunning;
        string? errorCode = null;
        string? errorMessage = null;
        JsonElement? instanceOutput = null;
        var failedNodeIds = new HashSet<string>(StringComparer.Ordinal);
        var stopped = false;

        foreach (var nodeId in order)
        {
            var state = states[nodeId];
            var node = nodeById[nodeId];

            if (stopped)
            {
                if (state.Status is OperationContractConstants.BepNodeStatusPending
                    or OperationContractConstants.BepNodeStatusRunning)
                {
                    state.Status = OperationContractConstants.BepNodeStatusSkipped;
                    state.CompletedAt = _timeProvider.GetUtcNow();
                    await PersistNodeAsync(instance.Id, state, cancellationToken).ConfigureAwait(false);
                }

                continue;
            }

            if (string.Equals(state.Status, OperationContractConstants.BepNodeStatusSucceeded, StringComparison.Ordinal))
            {
                if (string.Equals(node.Type, OperationContractConstants.BepNodeTypeEnd, StringComparison.Ordinal))
                {
                    instanceOutput = state.Output;
                }
                else if (string.Equals(node.Type, OperationContractConstants.BepNodeTypeRead, StringComparison.Ordinal))
                {
                    // Resume must re-run the read through the current A3 entity, record and field
                    // policies. Reusing a previously successful node output would retain data
                    // authorized under an earlier policy or ownership state.
                    var refreshedRead = await ExecuteReadAsync(
                        instance,
                        node,
                        state,
                        runtimeContext,
                        principal,
                        scope,
                        cancellationToken).ConfigureAwait(false);
                    if (refreshedRead.Kind == NodeOutcomeKind.Succeeded)
                    {
                        state.Output = refreshedRead.Output is { } refreshedOutput
                            ? NodeToElement(refreshedOutput.DeepClone())
                            : null;
                        state.ErrorCode = null;
                        state.ErrorMessage = null;
                        state.CompletedAt = _timeProvider.GetUtcNow();
                        runtimeContext[nodeId] = refreshedRead.Output?.DeepClone();
                        await PersistNodeAsync(instance.Id, state, cancellationToken).ConfigureAwait(false);
                        await PersistCheckpointAsync(instance.Id, runtimeContext, cancellationToken).ConfigureAwait(false);
                    }
                    else
                    {
                        state.Status = OperationContractConstants.BepNodeStatusFailed;
                        state.Input = null;
                        state.Output = null;
                        state.ErrorCode = refreshedRead.ErrorCode ?? BepRuntimeErrorCodes.ReadFailed;
                        state.ErrorMessage = refreshedRead.ErrorMessage ?? "Read node could not be reauthorized.";
                        state.CompletedAt = _timeProvider.GetUtcNow();
                        runtimeContext.Remove(nodeId);
                        await PersistNodeAsync(instance.Id, state, cancellationToken).ConfigureAwait(false);
                        await PersistCheckpointAsync(instance.Id, runtimeContext, cancellationToken).ConfigureAwait(false);
                        instanceStatus = OperationContractConstants.BepStatusFailed;
                        errorCode = state.ErrorCode;
                        errorMessage = state.ErrorMessage;
                        stopped = true;
                    }
                }

                continue;
            }

            if (string.Equals(state.Status, OperationContractConstants.BepNodeStatusSkipped, StringComparison.Ordinal))
            {
                continue;
            }

            if (string.Equals(state.Status, OperationContractConstants.BepNodeStatusFailed, StringComparison.Ordinal))
            {
                if (IsFailureTolerated(nodeId, nodeById, outgoing))
                {
                    failedNodeIds.Add(nodeId);
                    continue;
                }

                instanceStatus = OperationContractConstants.BepStatusFailed;
                errorCode = state.ErrorCode ?? BepRuntimeErrorCodes.NodeFailed;
                errorMessage = state.ErrorMessage ?? $"Node '{nodeId}' failed.";
                stopped = true;
                continue;
            }

            var now = _timeProvider.GetUtcNow();
            var elapsed = now - instance.CreatedAt;
            var nodeBudgetExceeded = !executedNodeIds.Contains(nodeId)
                && executedNodeCount >= budget.MaxNodes;
            if (elapsed.TotalSeconds > budget.MaxDurationSeconds || nodeBudgetExceeded)
            {
                state.Status = OperationContractConstants.BepNodeStatusFailed;
                state.ErrorCode = BepRuntimeErrorCodes.BudgetExceeded;
                state.ErrorMessage = nodeBudgetExceeded
                    ? $"BEP instance exceeded max_nodes budget ({budget.MaxNodes})."
                    : $"BEP instance exceeded max_duration_seconds budget ({budget.MaxDurationSeconds}).";
                state.CompletedAt = now;
                await PersistNodeAsync(instance.Id, state, cancellationToken).ConfigureAwait(false);
                instanceStatus = OperationContractConstants.BepStatusFailed;
                errorCode = BepRuntimeErrorCodes.BudgetExceeded;
                errorMessage = state.ErrorMessage;
                stopped = true;
                continue;
            }

            var active = IsNodeActive(node, incoming, states, runtimeContext, scope);
            if (!active)
            {
                state.Status = OperationContractConstants.BepNodeStatusSkipped;
                state.CompletedAt = _timeProvider.GetUtcNow();
                await PersistNodeAsync(instance.Id, state, cancellationToken).ConfigureAwait(false);
                continue;
            }

            var outcome = await ExecuteNodeWithRetriesAsync(
                instance,
                document,
                node,
                state,
                states,
                runtimeContext,
                principal,
                scope,
                budget,
                cancellationToken).ConfigureAwait(false);
            if (executedNodeIds.Add(nodeId))
            {
                executedNodeCount++;
            }

            if (outcome.Kind == NodeOutcomeKind.Succeeded)
            {
                state.Status = OperationContractConstants.BepNodeStatusSucceeded;
                state.Output = outcome.Output is { } outputElement ? NodeToElement(outputElement.DeepClone()) : null;
                state.ErrorCode = null;
                state.ErrorMessage = null;
                state.CompletedAt = _timeProvider.GetUtcNow();
                await PersistNodeAsync(instance.Id, state, cancellationToken).ConfigureAwait(false);

                runtimeContext[nodeId] = outcome.Output?.DeepClone();
                await PersistCheckpointAsync(instance.Id, runtimeContext, cancellationToken).ConfigureAwait(false);
                if (string.Equals(node.Type, OperationContractConstants.BepNodeTypeEnd, StringComparison.Ordinal))
                {
                    instanceOutput = state.Output;
                }

                continue;
            }

            state.Status = OperationContractConstants.BepNodeStatusFailed;
            state.Output = null;
            state.ErrorCode = outcome.ErrorCode ?? BepRuntimeErrorCodes.NodeFailed;
            state.ErrorMessage = outcome.ErrorMessage;
            state.CompletedAt = _timeProvider.GetUtcNow();
            await PersistNodeAsync(instance.Id, state, cancellationToken).ConfigureAwait(false);

            if (outcome.Kind == NodeOutcomeKind.Rejected)
            {
                instanceStatus = OperationContractConstants.BepStatusRejected;
                errorCode = state.ErrorCode;
                errorMessage = state.ErrorMessage;
                stopped = true;
                continue;
            }

            if (outcome.Kind == NodeOutcomeKind.OutcomeUnknown)
            {
                instanceStatus = OperationContractConstants.BepStatusOutcomeUnknown;
                errorCode = state.ErrorCode;
                errorMessage = state.ErrorMessage;
                stopped = true;
                continue;
            }

            if (IsFailureTolerated(nodeId, nodeById, outgoing))
            {
                failedNodeIds.Add(nodeId);
                continue;
            }

            instanceStatus = OperationContractConstants.BepStatusFailed;
            errorCode = state.ErrorCode;
            errorMessage = state.ErrorMessage;
            stopped = true;
        }

        if (string.Equals(instanceStatus, OperationContractConstants.BepStatusRunning, StringComparison.Ordinal))
        {
            var endState = order
                .Select(id => states[id])
                .FirstOrDefault(state => string.Equals(state.NodeType, OperationContractConstants.BepNodeTypeEnd, StringComparison.Ordinal)
                    && string.Equals(state.Status, OperationContractConstants.BepNodeStatusSucceeded, StringComparison.Ordinal));
            if (endState is not null)
            {
                instanceStatus = OperationContractConstants.BepStatusSucceeded;
                instanceOutput = endState.Output ?? BuildDefaultOutput(runtimeContext);
            }
            else if (failedNodeIds.Count > 0)
            {
                instanceStatus = OperationContractConstants.BepStatusFailed;
                var failedState = order
                    .Select(id => states[id])
                    .First(state => string.Equals(state.Status, OperationContractConstants.BepNodeStatusFailed, StringComparison.Ordinal));
                errorCode = failedState.ErrorCode ?? BepRuntimeErrorCodes.NodeFailed;
                errorMessage = failedState.ErrorMessage ?? $"Node '{failedState.NodeId}' failed.";
            }
            else
            {
                instanceStatus = OperationContractConstants.BepStatusFailed;
                errorCode = BepRuntimeErrorCodes.TopologyInvalid;
                errorMessage = "No end node was reached during BEP execution.";
            }
        }

        if (!string.Equals(instanceStatus, OperationContractConstants.BepStatusSucceeded, StringComparison.Ordinal))
        {
            instanceOutput = null;
        }

        var completedAt = _timeProvider.GetUtcNow();
        var contextElement = NodeToElement(runtimeContext);
        await _store.UpdateInstanceAsync(
            instance.Id,
            instanceStatus,
            contextElement,
            instanceOutput,
            errorCode,
            errorMessage,
            completedAt,
            completedAt,
            cancellationToken).ConfigureAwait(false);

        var updated = instance with
        {
            Status = instanceStatus,
            Context = contextElement,
            Output = instanceOutput,
            ErrorCode = errorCode,
            ErrorMessage = errorMessage,
            UpdatedAt = completedAt,
            CompletedAt = completedAt
        };
        return BuildResult(updated, order.Select(id => states[id]).ToList());
    }

    private async Task<NodeOutcome> ExecuteNodeWithRetriesAsync(
        BepInstanceRecord instance,
        BepDefinitionDocument document,
        BepNode node,
        NodeExecutionState state,
        Dictionary<string, NodeExecutionState> states,
        JsonObject runtimeContext,
        PrincipalContext principal,
        ExecutionScope scope,
        BepExecutionBudget budget,
        CancellationToken cancellationToken)
    {
        var maxAttempts = node.Retry?.MaxAttempts ?? 1;
        if (maxAttempts < 1)
        {
            maxAttempts = 1;
        }

        var backoffSeconds = node.Retry?.BackoffSeconds ?? 0;
        if (backoffSeconds < 0)
        {
            backoffSeconds = 0;
        }

        NodeOutcome? lastOutcome = null;
        for (var attemptIndex = 0; attemptIndex < maxAttempts; attemptIndex++)
        {
            state.Attempt++;
            state.Status = OperationContractConstants.BepNodeStatusRunning;
            state.StartedAt ??= _timeProvider.GetUtcNow();
            state.CompletedAt = null;
            state.ErrorCode = null;
            state.ErrorMessage = null;
            await PersistNodeAsync(instance.Id, state, cancellationToken).ConfigureAwait(false);

            NodeOutcome outcome;
            try
            {
                outcome = await ExecuteWithTimeoutAsync(
                    instance,
                    document,
                    node,
                    state,
                    states,
                    runtimeContext,
                    principal,
                    scope,
                    budget,
                    cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                // External cancellation simulates process termination: keep the Running checkpoint
                // so a later ResumeAsync can continue from persisted state.
                throw;
            }
            catch (Exception)
            {
                outcome = new NodeOutcome(
                    NodeOutcomeKind.Failed,
                    null,
                    BepRuntimeErrorCodes.NodeFailed,
                    "Node execution failed due to an internal error.",
                    Retryable: true);
            }

            if (outcome.Kind == NodeOutcomeKind.Succeeded)
            {
                return outcome;
            }

            if (outcome.Kind is NodeOutcomeKind.Rejected or NodeOutcomeKind.OutcomeUnknown)
            {
                return outcome;
            }

            lastOutcome = outcome;
            if (!outcome.Retryable)
            {
                return outcome;
            }

            if (attemptIndex < maxAttempts - 1 && backoffSeconds > 0)
            {
                await Task.Delay(TimeSpan.FromSeconds(backoffSeconds), _timeProvider, cancellationToken)
                    .ConfigureAwait(false);
            }
        }

        return lastOutcome ?? new NodeOutcome(
            NodeOutcomeKind.Failed,
            null,
            BepRuntimeErrorCodes.NodeFailed,
            $"Node '{node.NodeId}' failed.",
            Retryable: false);
    }

    private async Task<NodeOutcome> ExecuteWithTimeoutAsync(
        BepInstanceRecord instance,
        BepDefinitionDocument document,
        BepNode node,
        NodeExecutionState state,
        Dictionary<string, NodeExecutionState> states,
        JsonObject runtimeContext,
        PrincipalContext principal,
        ExecutionScope scope,
        BepExecutionBudget budget,
        CancellationToken cancellationToken)
    {
        var deadline = instance.CreatedAt.AddSeconds(budget.MaxDurationSeconds);
        var remaining = deadline - _timeProvider.GetUtcNow();
        if (remaining <= TimeSpan.Zero)
        {
            return new NodeOutcome(
                NodeOutcomeKind.Failed,
                null,
                BepRuntimeErrorCodes.BudgetExceeded,
                $"BEP instance exceeded max_duration_seconds budget ({budget.MaxDurationSeconds}).",
                Retryable: false);
        }

        var nodeTimeout = node.TimeoutSeconds is { } timeoutSeconds && timeoutSeconds > 0
            ? TimeSpan.FromSeconds(timeoutSeconds)
            : (TimeSpan?)null;
        var budgetLimited = nodeTimeout is null || remaining <= nodeTimeout.Value;
        var effectiveTimeout = nodeTimeout is null || remaining < nodeTimeout.Value
            ? remaining
            : nodeTimeout.Value;

        using var timeoutSource = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutSource.CancelAfter(effectiveTimeout);
        try
        {
            return await ExecuteNodeBodyAsync(
                instance,
                document,
                node,
                state,
                states,
                runtimeContext,
                principal,
                scope,
                timeoutSource.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception) when (!cancellationToken.IsCancellationRequested && timeoutSource.IsCancellationRequested)
        {
            if (budgetLimited)
            {
                return new NodeOutcome(
                    NodeOutcomeKind.Failed,
                    null,
                    BepRuntimeErrorCodes.BudgetExceeded,
                    $"BEP instance exceeded max_duration_seconds budget ({budget.MaxDurationSeconds}).",
                    Retryable: false);
            }

            return new NodeOutcome(
                NodeOutcomeKind.Failed,
                null,
                BepRuntimeErrorCodes.NodeTimeout,
                $"Node '{node.NodeId}' exceeded timeout of {node.TimeoutSeconds} seconds.",
                Retryable: !string.Equals(node.Type, OperationContractConstants.BepNodeTypeOperation, StringComparison.Ordinal));
        }
    }

    private async Task<NodeOutcome> ExecuteNodeBodyAsync(
        BepInstanceRecord instance,
        BepDefinitionDocument document,
        BepNode node,
        NodeExecutionState state,
        Dictionary<string, NodeExecutionState> states,
        JsonObject runtimeContext,
        PrincipalContext principal,
        ExecutionScope scope,
        CancellationToken cancellationToken)
    {
        var maxIterations = node.Loop is { MaxIterations: > 0 } loopDeclaration ? loopDeclaration.MaxIterations : 1;
        NodeOutcome? last = null;
        for (var iteration = 0; iteration < maxIterations; iteration++)
        {
            var outcome = await ExecuteSingleNodeBodyAsync(
                instance,
                document,
                node,
                state,
                states,
                runtimeContext,
                principal,
                scope,
                cancellationToken).ConfigureAwait(false);
            if (outcome.Kind != NodeOutcomeKind.Succeeded)
            {
                return outcome;
            }

            last = outcome;
            if (node.Loop is not { } loop)
            {
                return outcome;
            }

            runtimeContext[node.NodeId] = outcome.Output?.DeepClone();
            var exitContext = BuildEvaluationContext(runtimeContext, scope);
            bool shouldExit;
            try
            {
                var exitExpression = RuleExpressionParser.Parse(loop.ExitCondition!.Value);
                scope.FieldAccess.EnsureComputeAllowed(exitExpression);
                shouldExit = RuleEvaluator.EvaluateCondition(exitExpression, exitContext);
            }
            catch (OperationException exception)
            {
                return new NodeOutcome(
                    NodeOutcomeKind.Failed,
                    null,
                    string.Equals(exception.Code, OperationErrorCodes.FieldForbidden, StringComparison.Ordinal)
                        ? OperationErrorCodes.FieldForbidden
                        : BepRuntimeErrorCodes.ComputeFailed,
                    string.Equals(exception.Code, OperationErrorCodes.FieldForbidden, StringComparison.Ordinal)
                        ? "Field access is forbidden."
                        : "Loop exit condition evaluation failed.",
                    Retryable: false);
            }

            if (shouldExit)
            {
                return outcome;
            }
        }

        if (node.Loop is { } declared)
        {
            runtimeContext.Remove(node.NodeId);
            return new NodeOutcome(
                NodeOutcomeKind.Failed,
                null,
                BepRuntimeErrorCodes.LoopLimitExceeded,
                $"Node '{node.NodeId}' exceeded max_iterations ({declared.MaxIterations}) without satisfying exit_condition.",
                Retryable: false);
        }

        return last ?? new NodeOutcome(
            NodeOutcomeKind.Failed,
            null,
            BepRuntimeErrorCodes.NodeFailed,
            $"Node '{node.NodeId}' produced no result.",
            Retryable: false);
    }

    private async Task<NodeOutcome> ExecuteSingleNodeBodyAsync(
        BepInstanceRecord instance,
        BepDefinitionDocument document,
        BepNode node,
        NodeExecutionState state,
        Dictionary<string, NodeExecutionState> states,
        JsonObject runtimeContext,
        PrincipalContext principal,
        ExecutionScope scope,
        CancellationToken cancellationToken)
    {
        return node.Type switch
        {
            OperationContractConstants.BepNodeTypeRead => await ExecuteReadAsync(
                instance, node, state, runtimeContext, principal, scope, cancellationToken).ConfigureAwait(false),
            OperationContractConstants.BepNodeTypeCompute => ExecuteCompute(node, state, runtimeContext, scope),
            OperationContractConstants.BepNodeTypeDecision => ExecuteDecision(node, state, runtimeContext, scope, document),
            OperationContractConstants.BepNodeTypeOperation => await ExecuteOperationAsync(
                instance, node, state, runtimeContext, principal, scope, cancellationToken).ConfigureAwait(false),
            OperationContractConstants.BepNodeTypeParallel => ExecuteParallel(node, state, document),
            OperationContractConstants.BepNodeTypeJoin => ExecuteJoin(node, state, document, states, runtimeContext, scope),
            OperationContractConstants.BepNodeTypeEnd => ExecuteEnd(node, state, document, runtimeContext, scope),
            _ => new NodeOutcome(
                NodeOutcomeKind.Failed,
                null,
                BepErrorCodes.NodeTypeUnsupported,
                $"Node type '{node.Type}' is not supported.",
                Retryable: false)
        };
    }

    private async Task<NodeOutcome> ExecuteReadAsync(
        BepInstanceRecord instance,
        BepNode node,
        NodeExecutionState state,
        JsonObject runtimeContext,
        PrincipalContext principal,
        ExecutionScope scope,
        CancellationToken cancellationToken)
    {
        var config = node.Config;
        if (config is null || string.IsNullOrWhiteSpace(config.EntityId))
        {
            return new NodeOutcome(
                NodeOutcomeKind.Failed,
                null,
                BepRuntimeErrorCodes.NodeConfigInvalid,
                "read node requires config.entity_id.",
                Retryable: false);
        }

        Guid recordId;
        try
        {
            recordId = ResolveReadRecordId(config.RecordId, runtimeContext, scope);
        }
        catch (OperationException exception)
        {
            return new NodeOutcome(
                NodeOutcomeKind.Failed,
                null,
                string.Equals(exception.Code, OperationErrorCodes.FieldForbidden, StringComparison.Ordinal)
                    ? OperationErrorCodes.FieldForbidden
                    : BepRuntimeErrorCodes.NodeConfigInvalid,
                string.Equals(exception.Code, OperationErrorCodes.FieldForbidden, StringComparison.Ordinal)
                    ? "Field access is forbidden."
                    : "Read node configuration is invalid.",
                Retryable: false);
        }

        state.Input = NodeToElement(new JsonObject
        {
            ["entity_id"] = config.EntityId,
            ["record_id"] = recordId.ToString("D")
        });

        // Every BEP read is authorized by A3 before any record is returned to the graph.
        var readDecision = await EvaluateReadDecisionAsync(
            instance,
            config.EntityId,
            principal,
            cancellationToken).ConfigureAwait(false);
        if (readDecision is null)
        {
            return new NodeOutcome(
                NodeOutcomeKind.Failed,
                null,
                BepRuntimeErrorCodes.Forbidden,
                $"The principal is not authorized to read entity '{config.EntityId}'.",
                Retryable: false);
        }

        var fieldPolicies = readDecision.FieldPolicies;

        var executionContext = new BusinessExecutionContext
        {
            ExecutionId = state.Id,
            PrincipalId = principal.PrincipalId,
            InitiatorId = principal.PrincipalId,
            CurrentDepartmentId = principal.ActiveDepartmentId,
            Source = "bep",
            CorrelationId = instance.CorrelationId,
            ApplicationReleaseId = string.Empty
        };

        try
        {
            var record = await _businessDataRuntime.GetAsync(
                new GetRecordQuery(instance.ApplicationCode, config.EntityId, recordId, executionContext),
                cancellationToken).ConfigureAwait(false);

            var recordAuthorization = _recordAuthorizationEvaluator.Evaluate(new RecordAuthorizationContext(
                principal,
                readDecision,
                new RecordAuthorizationResource(
                    record.Id,
                    record.System.OwnerDepartmentId,
                    record.System.OwnerUserId,
                    record.System.CreatedBy),
                FieldsToWrite: null));
            if (!recordAuthorization.Allowed)
            {
                return new NodeOutcome(
                    NodeOutcomeKind.Failed,
                    null,
                    BepRuntimeErrorCodes.Forbidden,
                    $"The principal is not authorized to read this '{config.EntityId}' record.",
                    Retryable: false);
            }

            scope.FieldAccess.RegisterReadNode(node.NodeId, fieldPolicies);
            var outputNode = JsonSerializer.SerializeToNode(record, JsonOptions) as JsonObject
                ?? new JsonObject();
            var projectedData = _fieldAccessEvaluator.ProjectReadableData(fieldPolicies, record.Data);
            outputNode["data"] = JsonNode.Parse(projectedData.GetRawText());
            return new NodeOutcome(NodeOutcomeKind.Succeeded, outputNode, null, null, Retryable: false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (BusinessDataException exception)
        {
            return new NodeOutcome(
                NodeOutcomeKind.Failed,
                null,
                BepRuntimeErrorCodes.ReadFailed,
                "Read node failed due to a BusinessData error.",
                Retryable: exception.HttpStatusCode >= 500);
        }
        catch (Exception)
        {
            return new NodeOutcome(
                NodeOutcomeKind.Failed,
                null,
                BepRuntimeErrorCodes.ReadFailed,
                "Read node failed due to an internal error.",
                Retryable: true);
        }
    }

    private static NodeOutcome ExecuteCompute(
        BepNode node,
        NodeExecutionState state,
        JsonObject runtimeContext,
        ExecutionScope scope)
    {
        var assignments = node.Config?.Assignments;
        if (assignments is not { Count: > 0 })
        {
            return new NodeOutcome(
                NodeOutcomeKind.Failed,
                null,
                BepRuntimeErrorCodes.NodeConfigInvalid,
                "compute node requires at least one assignment.",
                Retryable: false);
        }

        var names = new JsonArray();
        foreach (var assignment in assignments)
        {
            names.Add(assignment.Name);
        }

        state.Input = NodeToElement(new JsonObject { ["assignments"] = names });

        try
        {
            var evaluation = BuildEvaluationContext(runtimeContext, scope);
            var output = new JsonObject();
            foreach (var assignment in assignments)
            {
                if (assignment.Expression is not { } expressionElement)
                {
                    return new NodeOutcome(
                        NodeOutcomeKind.Failed,
                        null,
                        BepRuntimeErrorCodes.NodeConfigInvalid,
                        $"compute assignment '{assignment.Name}' is missing an expression.",
                        Retryable: false);
                }

                var expression = RuleExpressionParser.Parse(expressionElement);
                scope.FieldAccess.EnsureComputeAllowed(expression);
                var value = RuleEvaluator.Evaluate(expression, evaluation);
                output[assignment.Name] = RuleValueToNode(value);
            }

            return new NodeOutcome(NodeOutcomeKind.Succeeded, output, null, null, Retryable: false);
        }
        catch (OperationException exception)
        {
            return new NodeOutcome(
                NodeOutcomeKind.Failed,
                null,
                string.Equals(exception.Code, OperationErrorCodes.FieldForbidden, StringComparison.Ordinal)
                    ? OperationErrorCodes.FieldForbidden
                    : BepRuntimeErrorCodes.ComputeFailed,
                string.Equals(exception.Code, OperationErrorCodes.FieldForbidden, StringComparison.Ordinal)
                    ? "Field access is forbidden."
                    : "Compute node evaluation failed.",
                Retryable: false);
        }
    }

    private static NodeOutcome ExecuteDecision(
        BepNode node,
        NodeExecutionState state,
        JsonObject runtimeContext,
        ExecutionScope scope,
        BepDefinitionDocument document)
    {
        if (node.Config?.Condition is not { } conditionElement)
        {
            return new NodeOutcome(
                NodeOutcomeKind.Failed,
                null,
                BepRuntimeErrorCodes.NodeConfigInvalid,
                "decision node requires config.condition.",
                Retryable: false);
        }

        bool conditionResult;
        try
        {
            var evaluation = BuildEvaluationContext(runtimeContext, scope);
            var expression = RuleExpressionParser.Parse(conditionElement);
            scope.FieldAccess.EnsureComputeAllowed(expression);
            conditionResult = RuleEvaluator.EvaluateCondition(expression, evaluation);
        }
        catch (OperationException exception)
        {
            return new NodeOutcome(
                NodeOutcomeKind.Failed,
                null,
                string.Equals(exception.Code, OperationErrorCodes.FieldForbidden, StringComparison.Ordinal)
                    ? OperationErrorCodes.FieldForbidden
                    : BepRuntimeErrorCodes.DecisionFailed,
                string.Equals(exception.Code, OperationErrorCodes.FieldForbidden, StringComparison.Ordinal)
                    ? "Field access is forbidden."
                    : "Decision node evaluation failed.",
                Retryable: false);
        }

        var decisionOutput = new JsonObject
        {
            ["condition"] = conditionResult
        };
        runtimeContext[node.NodeId] = decisionOutput.DeepClone();
        var matchedEdges = new JsonArray();
        var outgoingEdges = (document.Edges ?? [])
            .Where(edge => string.Equals(edge.From, node.NodeId, StringComparison.Ordinal))
            .ToList();
        foreach (var edge in outgoingEdges)
        {
            if (EdgeMatches(edge, runtimeContext, scope))
            {
                matchedEdges.Add(edge.To);
            }
        }

        if (matchedEdges.Count == 0)
        {
            runtimeContext.Remove(node.NodeId);
            return new NodeOutcome(
                NodeOutcomeKind.Failed,
                null,
                BepRuntimeErrorCodes.DecisionNoMatch,
                $"Decision node '{node.NodeId}' has no matching declared edge.",
                Retryable: false);
        }

        decisionOutput["matched_edges"] = matchedEdges;
        state.Input = NodeToElement(new JsonObject { ["condition"] = conditionResult });
        return new NodeOutcome(NodeOutcomeKind.Succeeded, decisionOutput, null, null, Retryable: false);
    }

    private async Task<NodeOutcome> ExecuteOperationAsync(
        BepInstanceRecord instance,
        BepNode node,
        NodeExecutionState state,
        JsonObject runtimeContext,
        PrincipalContext principal,
        ExecutionScope scope,
        CancellationToken cancellationToken)
    {
        var config = node.Config;
        if (config is null || string.IsNullOrWhiteSpace(config.OperationId))
        {
            return new NodeOutcome(
                NodeOutcomeKind.Failed,
                null,
                BepRuntimeErrorCodes.NodeConfigInvalid,
                "operation node requires config.operation_id.",
                Retryable: false);
        }

        JsonObject mappedInput;
        try
        {
            mappedInput = new JsonObject();
            if (config.InputMapping is { Count: > 0 } inputMapping)
            {
                var evaluation = BuildEvaluationContext(runtimeContext, scope);
                foreach (var (key, expressionElement) in inputMapping.OrderBy(static pair => pair.Key, StringComparer.Ordinal))
                {
                    var expression = RuleExpressionParser.Parse(expressionElement);
                    scope.FieldAccess.EnsureComputeAllowed(expression);
                    var value = RuleEvaluator.Evaluate(expression, evaluation);
                    mappedInput[key] = RuleValueToNode(value);
                }
            }
        }
        catch (OperationException exception)
        {
            return new NodeOutcome(
                NodeOutcomeKind.Failed,
                null,
                string.Equals(exception.Code, OperationErrorCodes.FieldForbidden, StringComparison.Ordinal)
                    ? OperationErrorCodes.FieldForbidden
                    : BepRuntimeErrorCodes.NodeConfigInvalid,
                string.Equals(exception.Code, OperationErrorCodes.FieldForbidden, StringComparison.Ordinal)
                    ? "Field access is forbidden."
                    : "Operation node input mapping is invalid.",
                Retryable: false);
        }

        var targetRecordId = ResolveGuidProperty(runtimeContext, "target_record_id")
            ?? ExtractGuidProperty(mappedInput, "target_record_id")
            ?? ResolveGuidProperty(runtimeContext, "record_id");
        var expectedVersion = ResolveIntProperty(runtimeContext, "expected_version")
            ?? ExtractIntProperty(mappedInput, "expected_version");
        var idempotencyKey = $"bep:{instance.Id:D}:{node.NodeId}";

        state.Input = NodeToElement(new JsonObject
        {
            ["operation_id"] = config.OperationId,
            ["operation_version"] = config.OperationVersion is { } version ? JsonValue.Create(version) : null,
            ["target_record_id"] = targetRecordId is { } id ? JsonValue.Create(id.ToString("D")) : null,
            ["expected_version"] = expectedVersion is { } expected ? JsonValue.Create(expected) : null,
            ["idempotency_key"] = idempotencyKey,
            ["input"] = mappedInput.DeepClone()
        });

        var operationRequest = new OperationRequest
        {
            OperationId = config.OperationId,
            OperationVersion = config.OperationVersion,
            Input = NodeToElement(mappedInput),
            TargetRecordId = targetRecordId,
            IdempotencyKey = idempotencyKey,
            ExpectedVersion = expectedVersion
        };

        OperationExecutionResult result;
        try
        {
            result = await _operationRuntime.ExecuteAsync(
                new OperationExecuteCommand(
                    instance.ApplicationCode,
                    operationRequest,
                    principal,
                    instance.CorrelationId),
                cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (OperationException exception)
        {
            var retryable = exception.Code is OperationErrorCodes.Failed
                or OperationErrorCodes.AuditFailed
                or OperationErrorCodes.OutboxFailed;
            return new NodeOutcome(
                NodeOutcomeKind.Failed,
                null,
                exception.Code,
                $"Operation node failed with code '{exception.Code}'.",
                retryable);
        }
        catch (Exception)
        {
            return new NodeOutcome(
                NodeOutcomeKind.Failed,
                null,
                OperationErrorCodes.Failed,
                "Operation node failed due to an internal error.",
                Retryable: true);
        }

        var status = result.Status;
        if (string.Equals(status, OperationContractConstants.ExecutionStatusSucceeded, StringComparison.Ordinal))
        {
            JsonNode? output = result.Output is { } outputElement
                ? JsonNode.Parse(outputElement.GetRawText())
                : new JsonObject();
            return new NodeOutcome(NodeOutcomeKind.Succeeded, output, null, null, Retryable: false);
        }

        var code = result.Error?.Code
            ?? (string.Equals(status, OperationContractConstants.ExecutionStatusRejected, StringComparison.Ordinal)
                ? OperationErrorCodes.PreconditionFailed
                : OperationErrorCodes.Failed);
        var message = result.Error?.Message ?? $"Operation '{config.OperationId}' finished with status '{status}'.";

        if (string.Equals(status, OperationContractConstants.ExecutionStatusRejected, StringComparison.Ordinal))
        {
            return new NodeOutcome(NodeOutcomeKind.Rejected, null, code, message, Retryable: false);
        }

        if (string.Equals(status, OperationContractConstants.ExecutionStatusOutcomeUnknown, StringComparison.Ordinal))
        {
            return new NodeOutcome(NodeOutcomeKind.OutcomeUnknown, null, code, message, Retryable: false);
        }

        if (string.Equals(status, OperationContractConstants.ExecutionStatusInProgress, StringComparison.Ordinal))
        {
            return new NodeOutcome(NodeOutcomeKind.Failed, null, OperationErrorCodes.IdempotencyInProgress, message, Retryable: true);
        }

        return new NodeOutcome(NodeOutcomeKind.Failed, null, code, message, Retryable: true);
    }

    private static NodeOutcome ExecuteParallel(
        BepNode node,
        NodeExecutionState state,
        BepDefinitionDocument document)
    {
        var branches = (document.Edges ?? [])
            .Where(edge => string.Equals(edge.From, node.NodeId, StringComparison.Ordinal))
            .Select(edge => edge.To)
            .Distinct(StringComparer.Ordinal)
            .OrderBy(id => id, StringComparer.Ordinal)
            .ToList();
        var branchArray = new JsonArray();
        foreach (var branch in branches)
        {
            branchArray.Add(branch);
        }

        var output = new JsonObject
        {
            ["parallel_group"] = node.NodeId,
            ["branches"] = branchArray
        };
        state.Input = NodeToElement(new JsonObject { ["branches"] = branchArray.DeepClone() });
        return new NodeOutcome(NodeOutcomeKind.Succeeded, output, null, null, Retryable: false);
    }

    private static NodeOutcome ExecuteJoin(
        BepNode node,
        NodeExecutionState state,
        BepDefinitionDocument document,
        Dictionary<string, NodeExecutionState> states,
        JsonObject runtimeContext,
        ExecutionScope scope)
    {
        var policy = node.JoinPolicy;
        if (!string.Equals(policy, OperationContractConstants.BepJoinPolicyAll, StringComparison.Ordinal)
            && !string.Equals(policy, OperationContractConstants.BepJoinPolicyAny, StringComparison.Ordinal))
        {
            return new NodeOutcome(
                NodeOutcomeKind.Failed,
                null,
                BepErrorCodes.JoinPolicyRequired,
                $"Join node '{node.NodeId}' must declare join_policy 'all' or 'any'.",
                Retryable: false);
        }

        var incomingEdges = (document.Edges ?? [])
            .Where(edge => string.Equals(edge.To, node.NodeId, StringComparison.Ordinal))
            .ToList();
        var incomingNames = new JsonArray();
        foreach (var edge in incomingEdges)
        {
            incomingNames.Add(edge.From);
        }

        state.Input = NodeToElement(new JsonObject
        {
            ["join_policy"] = policy,
            ["incoming"] = incomingNames
        });

        if (incomingEdges.Count == 0)
        {
            return new NodeOutcome(
                NodeOutcomeKind.Failed,
                null,
                BepRuntimeErrorCodes.JoinFailed,
                $"Join node '{node.NodeId}' has no incoming branches.",
                Retryable: false);
        }

        var succeededSources = new JsonObject();
        var failedSources = new List<string>();
        var skippedSources = new List<string>();
        foreach (var edge in incomingEdges)
        {
            if (!states.TryGetValue(edge.From, out var sourceState)
                || !string.Equals(sourceState.Status, OperationContractConstants.BepNodeStatusSucceeded, StringComparison.Ordinal)
                || !EdgeMatches(edge, runtimeContext, scope))
            {
                if (sourceState is not null
                    && string.Equals(sourceState.Status, OperationContractConstants.BepNodeStatusFailed, StringComparison.Ordinal))
                {
                    failedSources.Add(edge.From);
                }
                else
                {
                    skippedSources.Add(edge.From);
                }

                continue;
            }

            succeededSources[edge.From] = sourceState.Output is { } sourceOutput
                ? JsonNode.Parse(sourceOutput.GetRawText())
                : null;
        }

        if (string.Equals(policy, OperationContractConstants.BepJoinPolicyAll, StringComparison.Ordinal))
        {
            if (succeededSources.Count != incomingEdges.Count)
            {
                var detail = failedSources.Count > 0
                    ? $"failed branches: {string.Join(", ", failedSources)}"
                    : $"incomplete branches: {string.Join(", ", skippedSources)}";
                return new NodeOutcome(
                    NodeOutcomeKind.Failed,
                    null,
                    BepRuntimeErrorCodes.JoinFailed,
                    $"Join node '{node.NodeId}' (all) failed: {detail}.",
                    Retryable: false);
            }
        }
        else if (succeededSources.Count == 0)
        {
            return new NodeOutcome(
                NodeOutcomeKind.Failed,
                null,
                BepRuntimeErrorCodes.JoinFailed,
                $"Join node '{node.NodeId}' (any) failed: all branches failed or were skipped.",
                Retryable: false);
        }

        var output = new JsonObject
        {
            ["join_policy"] = policy,
            ["sources"] = succeededSources
        };
        return new NodeOutcome(NodeOutcomeKind.Succeeded, output, null, null, Retryable: false);
    }

    private static NodeOutcome ExecuteEnd(
        BepNode node,
        NodeExecutionState state,
        BepDefinitionDocument document,
        JsonObject runtimeContext,
        ExecutionScope scope)
    {
        try
        {
            var output = new JsonObject();
            if (document.OutputMapping is { Count: > 0 } mapping)
            {
                var evaluation = BuildEvaluationContext(runtimeContext, scope);
                foreach (var (key, expressionElement) in mapping.OrderBy(static pair => pair.Key, StringComparer.Ordinal))
                {
                    var expression = RuleExpressionParser.Parse(expressionElement);
                    scope.FieldAccess.EnsureComputeAllowed(expression);
                    var value = RuleEvaluator.Evaluate(expression, evaluation);
                    output[key] = RuleValueToNode(value);
                }

                state.Input = NodeToElement(new JsonObject
                {
                    ["output_mapping"] = new JsonArray(mapping.Keys.OrderBy(key => key, StringComparer.Ordinal).Select(key => (JsonNode?)JsonValue.Create(key)).ToArray())
                });
            }
            else
            {
                output = SanitizeContext(runtimeContext).DeepClone().AsObject();
                state.Input = NodeToElement(new JsonObject { ["output_mapping"] = "context" });
            }

            return new NodeOutcome(NodeOutcomeKind.Succeeded, output, null, null, Retryable: false);
        }
        catch (OperationException exception)
        {
            return new NodeOutcome(
                NodeOutcomeKind.Failed,
                null,
                string.Equals(exception.Code, OperationErrorCodes.FieldForbidden, StringComparison.Ordinal)
                    ? OperationErrorCodes.FieldForbidden
                    : BepErrorCodes.OutputMappingInvalid,
                string.Equals(exception.Code, OperationErrorCodes.FieldForbidden, StringComparison.Ordinal)
                    ? "Field access is forbidden."
                    : "End node output mapping is invalid.",
                Retryable: false);
        }
    }

    private static bool IsNodeActive(
        BepNode node,
        IReadOnlyDictionary<string, List<BepEdge>> incoming,
        Dictionary<string, NodeExecutionState> states,
        JsonObject runtimeContext,
        ExecutionScope scope)
    {
        if (!incoming.TryGetValue(node.NodeId, out var edges) || edges.Count == 0)
        {
            return true;
        }

        if (string.Equals(node.Type, OperationContractConstants.BepNodeTypeJoin, StringComparison.Ordinal))
        {
            return edges.Any(edge => states.TryGetValue(edge.From, out var source)
                && source.Status is OperationContractConstants.BepNodeStatusSucceeded
                    or OperationContractConstants.BepNodeStatusFailed);
        }

        foreach (var edge in edges)
        {
            if (states.TryGetValue(edge.From, out var source)
                && string.Equals(source.Status, OperationContractConstants.BepNodeStatusSucceeded, StringComparison.Ordinal)
                && EdgeMatches(edge, runtimeContext, scope))
            {
                return true;
            }
        }

        return false;
    }

    private static bool EdgeMatches(BepEdge edge, JsonObject runtimeContext, ExecutionScope scope)
    {
        if (edge.When is not { } when)
        {
            return true;
        }

        try
        {
            var expression = RuleExpressionParser.Parse(when);
            scope.FieldAccess.EnsureComputeAllowed(expression);
            return RuleEvaluator.EvaluateCondition(expression, BuildEvaluationContext(runtimeContext, scope));
        }
        catch (OperationException)
        {
            return false;
        }
    }

    private static bool IsFailureTolerated(
        string nodeId,
        Dictionary<string, BepNode> nodeById,
        Dictionary<string, List<BepEdge>> outgoing)
    {
        var visited = new HashSet<string>(StringComparer.Ordinal) { nodeId };
        var queue = new Queue<string>();
        queue.Enqueue(nodeId);
        while (queue.Count > 0)
        {
            var current = queue.Dequeue();
            if (!outgoing.TryGetValue(current, out var edges))
            {
                continue;
            }

            foreach (var edge in edges)
            {
                if (!nodeById.TryGetValue(edge.To, out var target))
                {
                    continue;
                }

                if (string.Equals(target.Type, OperationContractConstants.BepNodeTypeJoin, StringComparison.Ordinal))
                {
                    // A failed branch must still reach its Join so the declared join_policy
                    // (all/any) decides whether the failure is tolerated or propagated.
                    return true;
                }

                if (string.Equals(target.Type, OperationContractConstants.BepNodeTypeEnd, StringComparison.Ordinal))
                {
                    continue;
                }

                if (visited.Add(edge.To))
                {
                    queue.Enqueue(edge.To);
                }
            }
        }

        return false;
    }

    private async Task<AuthorizationDecision?> EvaluateReadDecisionAsync(
        BepInstanceRecord instance,
        string entityCode,
        PrincipalContext principal,
        CancellationToken cancellationToken)
    {
        AuthorizationDecision decision;
        try
        {
            decision = await _pdp.EvaluateAsync(
                new AuthorizationRequest(
                    principal,
                    instance.ApplicationId,
                    instance.ApplicationCode,
                    entityCode,
                    ReadAction),
                cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception)
        {
            return null;
        }

        return decision.Decision == AuthorizationDecisionType.Permit ? decision : null;
    }

    private static RuleEvaluationContext BuildEvaluationContext(JsonObject runtimeContext, ExecutionScope scope)
    {
        // Read node outputs are projected again for expression evaluation so only fields
        // permitted for computation are visible (Masked and usage-restricted fields are hidden).
        var sanitizedContext = new JsonObject();
        foreach (var (key, value) in runtimeContext)
        {
            sanitizedContext[key] = scope.FieldAccess.IsReadNode(key)
                ? scope.FieldAccess.ComputeViewOfNodeOutput(key, value)
                : value?.DeepClone();
        }

        var fields = new JsonObject();
        foreach (var key in sanitizedContext.Select(static pair => pair.Key).OrderBy(key => key, StringComparer.Ordinal))
        {
            if (string.Equals(key, MetaKey, StringComparison.Ordinal))
            {
                continue;
            }

            fields[key] = sanitizedContext[key]?.DeepClone();
        }

        var orderedKeys = scope.NodeOrder
            .Concat(sanitizedContext.Select(static pair => pair.Key)
                .Where(key => !scope.NodeOrder.Contains(key, StringComparer.Ordinal))
                .OrderBy(key => key, StringComparer.Ordinal));
        foreach (var key in orderedKeys)
        {
            if (string.Equals(key, MetaKey, StringComparison.Ordinal))
            {
                continue;
            }

            if (sanitizedContext[key] is not JsonObject obj)
            {
                continue;
            }

            if (obj["data"] is JsonObject data)
            {
                foreach (var (fieldName, fieldValue) in data)
                {
                    fields[fieldName] = fieldValue?.DeepClone();
                }
            }
            else
            {
                foreach (var (fieldName, fieldValue) in obj)
                {
                    fields[fieldName] = fieldValue?.DeepClone();
                }
            }
        }

        var contextValues = new Dictionary<string, RuleValue>(StringComparer.Ordinal)
        {
            [RuleContextFields.PrincipalId] = RuleValue.FromString(scope.PrincipalId.ToString("D")),
            [RuleContextFields.ActiveDepartmentId] = scope.ActiveDepartmentId is { } departmentId
                ? RuleValue.FromString(departmentId.ToString("D"))
                : RuleValue.Null,
            [RuleContextFields.CorrelationId] = RuleValue.FromString(scope.CorrelationId),
            [RuleContextFields.Source] = RuleValue.FromString("bep")
        };
        if (TryGetString(runtimeContext, "target_record_id", out var targetRecordId))
        {
            contextValues[RuleContextFields.TargetRecordId] = RuleValue.FromString(targetRecordId);
        }

        if (TryGetString(runtimeContext, "target_entity_id", out var targetEntityId))
        {
            contextValues[RuleContextFields.TargetEntityId] = RuleValue.FromString(targetEntityId);
        }

        if (TryGetNumber(runtimeContext, "expected_version", out var expectedVersion))
        {
            contextValues[RuleContextFields.ExpectedVersion] = RuleValue.FromNumber(expectedVersion);
        }

        return new RuleEvaluationContext(
            NodeToElement(fields),
            NodeToElement(sanitizedContext),
            contextValues);
    }

    private static Guid ResolveReadRecordId(JsonElement? configuredRecordId, JsonObject runtimeContext, ExecutionScope scope)
    {
        if (configuredRecordId is { } recordIdElement)
        {
            var expression = RuleExpressionParser.Parse(recordIdElement);
            scope.FieldAccess.EnsureComputeAllowed(expression);
            var value = RuleEvaluator.Evaluate(expression, BuildEvaluationContext(runtimeContext, scope));
            if (value.Kind == RuleValueKind.String && Guid.TryParse(value.StringValue, out var parsed))
            {
                return parsed;
            }

            throw new OperationException(
                BepRuntimeErrorCodes.NodeConfigInvalid,
                "read node record_id expression did not resolve to a record UUID.",
                422);
        }

        if (ResolveGuidProperty(runtimeContext, "target_record_id") is { } targetRecordId)
        {
            return targetRecordId;
        }

        if (ResolveGuidProperty(runtimeContext, "record_id") is { } recordId)
        {
            return recordId;
        }

        throw new OperationException(
            BepRuntimeErrorCodes.NodeConfigInvalid,
            "read node requires config.record_id or a context/input target_record_id.",
            422);
    }

    private static Guid? ResolveGuidProperty(JsonObject runtimeContext, string propertyName)
    {
        if (!runtimeContext.TryGetPropertyValue(propertyName, out var node) || node is null)
        {
            return null;
        }

        if (node is JsonValue value && value.TryGetValue<string>(out var text) && Guid.TryParse(text, out var guid))
        {
            return guid;
        }

        return null;
    }

    private static Guid? ExtractGuidProperty(JsonObject obj, string propertyName)
    {
        if (!obj.TryGetPropertyValue(propertyName, out var node) || node is null)
        {
            return null;
        }

        if (node is JsonValue value && value.TryGetValue<string>(out var text) && Guid.TryParse(text, out var guid))
        {
            obj.Remove(propertyName);
            return guid;
        }

        return null;
    }

    private static int? ResolveIntProperty(JsonObject runtimeContext, string propertyName)
    {
        if (!runtimeContext.TryGetPropertyValue(propertyName, out var node) || node is null)
        {
            return null;
        }

        if (node is JsonValue value)
        {
            if (value.TryGetValue<int>(out var number))
            {
                return number;
            }

            if (value.TryGetValue<decimal>(out var decimalValue))
            {
                return (int)decimalValue;
            }

            if (value.TryGetValue<string>(out var text) && int.TryParse(text, out var parsed))
            {
                return parsed;
            }
        }

        return null;
    }

    private static int? ExtractIntProperty(JsonObject obj, string propertyName)
    {
        if (!obj.TryGetPropertyValue(propertyName, out var node) || node is null)
        {
            return null;
        }

        if (node is JsonValue value)
        {
            if (value.TryGetValue<int>(out var number))
            {
                obj.Remove(propertyName);
                return number;
            }

            if (value.TryGetValue<string>(out var text) && int.TryParse(text, out var parsed))
            {
                obj.Remove(propertyName);
                return parsed;
            }
        }

        return null;
    }

    private static bool TryGetString(JsonObject obj, string propertyName, out string value)
    {
        value = string.Empty;
        if (!obj.TryGetPropertyValue(propertyName, out var node) || node is not JsonValue jsonValue)
        {
            return false;
        }

        if (jsonValue.TryGetValue<string>(out var text))
        {
            value = text;
            return true;
        }

        return false;
    }

    private static bool TryGetNumber(JsonObject obj, string propertyName, out decimal value)
    {
        value = 0m;
        if (!obj.TryGetPropertyValue(propertyName, out var node) || node is not JsonValue jsonValue)
        {
            return false;
        }

        if (jsonValue.TryGetValue<decimal>(out var number))
        {
            value = number;
            return true;
        }

        if (jsonValue.TryGetValue<int>(out var intValue))
        {
            value = intValue;
            return true;
        }

        return false;
    }

    private async Task PersistNodeAsync(Guid instanceId, NodeExecutionState state, CancellationToken cancellationToken) =>
        await _store.UpsertNodeExecutionAsync(
            new BepNodeExecutionRecord(
                state.Id,
                instanceId,
                state.NodeId,
                state.NodeType,
                state.Status,
                state.Attempt,
                state.Input,
                state.Output,
                state.ErrorCode,
                state.ErrorMessage,
                state.StartedAt,
                state.CompletedAt),
            cancellationToken).ConfigureAwait(false);

    private async Task PersistCheckpointAsync(Guid instanceId, JsonObject runtimeContext, CancellationToken cancellationToken) =>
        await _store.UpdateInstanceAsync(
            instanceId,
            OperationContractConstants.BepStatusRunning,
            NodeToElement(runtimeContext),
            null,
            null,
            null,
            _timeProvider.GetUtcNow(),
            null,
            cancellationToken).ConfigureAwait(false);

    private static BepInstanceResult BuildResult(
        BepInstanceRecord instance,
        IReadOnlyList<NodeExecutionState> states)
    {
        var nodes = states
            .Select(state => new BepNodeExecutionResult
            {
                NodeId = state.NodeId,
                NodeType = state.NodeType,
                Status = state.Status,
                Attempt = state.Attempt,
                Input = state.Input,
                Output = state.Output,
                ErrorCode = state.ErrorCode,
                ErrorMessage = state.ErrorMessage,
                StartedAt = state.StartedAt,
                CompletedAt = state.CompletedAt
            })
            .ToList();

        return new BepInstanceResult
        {
            InstanceId = instance.Id,
            ApplicationCode = instance.ApplicationCode,
            BepId = instance.BepId,
            BepVersion = instance.BepVersion,
            Status = instance.Status,
            PrincipalId = instance.PrincipalId,
            ActiveDepartmentId = instance.ActiveDepartmentId,
            BusinessKey = ExtractBusinessKey(instance.Context),
            Context = SanitizeContext(instance.Context),
            Output = instance.Output,
            Error = string.IsNullOrEmpty(instance.ErrorCode)
                ? null
                : new OperationExecutionError
                {
                    Code = instance.ErrorCode,
                    Message = instance.ErrorMessage ?? string.Empty
                },
            CorrelationId = instance.CorrelationId,
            CreatedAt = instance.CreatedAt,
            UpdatedAt = instance.UpdatedAt,
            CompletedAt = instance.CompletedAt,
            Nodes = nodes
        };
    }

    private static IReadOnlyList<NodeExecutionState> OrderStatesForOutput(Dictionary<string, NodeExecutionState> states) =>
        states.Values
            .OrderBy(state => state.StartedAt is null ? 1 : 0)
            .ThenBy(state => state.StartedAt)
            .ThenBy(state => state.NodeId, StringComparer.Ordinal)
            .ToList();

    private static JsonObject MergeInitialContext(JsonElement? context, JsonElement? input)
    {
        var merged = ParseObject(context) ?? new JsonObject();
        if (input is { ValueKind: JsonValueKind.Object } inputObject)
        {
            foreach (var property in inputObject.EnumerateObject())
            {
                merged[property.Name] = JsonNode.Parse(property.Value.GetRawText());
            }
        }
        else if (input is { ValueKind: not (JsonValueKind.Undefined or JsonValueKind.Null) } scalarInput)
        {
            merged["input"] = JsonNode.Parse(scalarInput.GetRawText());
        }

        return merged;
    }

    private static JsonObject BuildMeta(
        int maxDurationSeconds,
        int maxNodes,
        string? businessKey,
        PrincipalContext principal)
    {
        var roleCodes = new JsonArray();
        foreach (var role in principal.RoleCodes ?? [])
        {
            roleCodes.Add(role);
        }

        var managedDepartments = new JsonArray();
        foreach (var departmentId in principal.ManagedDepartmentIds ?? [])
        {
            managedDepartments.Add(departmentId.ToString("D"));
        }

        return new JsonObject
        {
            ["max_duration_seconds"] = maxDurationSeconds,
            ["max_nodes"] = maxNodes,
            ["business_key"] = businessKey is null ? null : JsonValue.Create(businessKey),
            ["principal"] = new JsonObject
            {
                ["username"] = principal.Username,
                ["display_name"] = principal.DisplayName,
                ["role_codes"] = roleCodes,
                ["managed_department_ids"] = managedDepartments,
                ["is_active"] = principal.IsActive,
                ["is_bootstrap"] = principal.IsBootstrapCredential
            }
        };
    }

    private async Task EnsureApplicationRuntimeAccessByCodeAsync(
        PrincipalContext principal,
        string applicationCode,
        CancellationToken cancellationToken)
    {
        var application = await _applications.GetByCodeAsync(applicationCode, cancellationToken).ConfigureAwait(false);
        if (application is null || !string.Equals(application.Status, "active", StringComparison.Ordinal))
        {
            throw new OperationException(BepRuntimeErrorCodes.DefinitionNotFound, "The application is unavailable.", 404);
        }

        await EnsureApplicationAccessAsync(
            principal,
            application.Id,
            application.ApplicationCode,
            cancellationToken).ConfigureAwait(false);
    }

    private async Task EnsureApplicationActiveByIdAsync(
        Guid applicationId,
        CancellationToken cancellationToken)
    {
        var application = await _applications.GetByIdAsync(applicationId, cancellationToken).ConfigureAwait(false);
        if (application is null || !string.Equals(application.Status, "active", StringComparison.Ordinal))
        {
            throw new OperationException(BepRuntimeErrorCodes.DefinitionNotFound, "The application is unavailable.", 404);
        }
    }

    private async Task EnsureApplicationAccessAsync(
        PrincipalContext principal,
        Guid applicationId,
        string applicationCode,
        CancellationToken cancellationToken)
    {
        var decision = await _applicationAccessEvaluator.EvaluateAsync(
            principal,
            applicationId,
            applicationCode,
            cancellationToken).ConfigureAwait(false);
        if (decision.Allowed)
        {
            return;
        }

        var unavailable = string.Equals(
            decision.ReasonCode,
            AuthorizationErrorCodes.ServiceUnavailable,
            StringComparison.Ordinal);
        throw new OperationException(
            unavailable ? AuthorizationErrorCodes.ServiceUnavailable : AuthorizationErrorCodes.ApplicationAccessDenied,
            unavailable
                ? "Authorization service is temporarily unavailable."
                : "The principal is not authorized to access this application.",
            unavailable ? 503 : 403);
    }

    private static void EnsureBusinessPrincipal(PrincipalContext? principal)
    {
        if (principal is null)
        {
            throw new OperationException(
                BepRuntimeErrorCodes.Forbidden,
                "A business principal is required for BEP runtime operations.",
                403);
        }

        if (!principal.IsActive || principal.IsBootstrapCredential)
        {
            throw new OperationException(
                BepRuntimeErrorCodes.Forbidden,
                "An active non-bootstrap business principal is required for BEP runtime operations.",
                403);
        }
    }

    private static void EnsureInstanceAccess(PrincipalContext principal, BepInstanceRecord instance)
    {
        if (principal.PrincipalId == instance.PrincipalId)
        {
            return;
        }

        if (instance.ActiveDepartmentId is { } departmentId
            && principal.ManagedDepartmentIds.Contains(departmentId))
        {
            return;
        }

        var roleCodes = principal.RoleCodes ?? [];
        if (roleCodes.Contains("bep_admin", StringComparer.Ordinal)
            || roleCodes.Contains("platform_admin", StringComparer.Ordinal))
        {
            return;
        }

        throw new OperationException(
            BepRuntimeErrorCodes.Forbidden,
            "The principal is not authorized to access this BEP instance.",
            403);
    }

    private static (BepExecutionBudget Budget, string? BusinessKey) ReadResumeMetadata(
        JsonObject runtimeContext)
    {
        var maxDuration = DefaultMaxDurationSeconds;
        var maxNodes = DefaultMaxNodes;
        string? businessKey = null;

        if (runtimeContext[MetaKey] is JsonObject meta)
        {
            if (meta["max_duration_seconds"] is JsonValue durationValue && durationValue.TryGetValue<int>(out var duration) && duration > 0)
            {
                maxDuration = duration;
            }

            if (meta["max_nodes"] is JsonValue nodesValue && nodesValue.TryGetValue<int>(out var nodes) && nodes > 0)
            {
                maxNodes = nodes;
            }

            if (meta["business_key"] is JsonValue businessKeyValue && businessKeyValue.TryGetValue<string>(out var storedKey))
            {
                businessKey = storedKey;
            }
        }

        return (new BepExecutionBudget(maxDuration, maxNodes), businessKey);
    }

    private static JsonObject? ParseObject(JsonElement? element)
    {
        if (element is not { } value || value.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null)
        {
            return new JsonObject();
        }

        return value.ValueKind == JsonValueKind.Object
            ? JsonNode.Parse(value.GetRawText()) as JsonObject ?? new JsonObject()
            : new JsonObject();
    }

    private static JsonElement SanitizeContext(JsonElement context)
    {
        if (context.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null)
        {
            return NodeToElement(new JsonObject());
        }

        var node = JsonNode.Parse(context.GetRawText());
        if (node is JsonObject obj)
        {
            obj.Remove(MetaKey);
            return NodeToElement(obj);
        }

        return NodeToElement(new JsonObject());
    }

    private static JsonObject SanitizeContext(JsonObject runtimeContext)
    {
        var clone = runtimeContext.DeepClone().AsObject();
        clone.Remove(MetaKey);
        return clone;
    }

    private static string? ExtractBusinessKey(JsonElement context)
    {
        if (context.ValueKind == JsonValueKind.Object
            && context.TryGetProperty(MetaKey, out var meta)
            && meta.ValueKind == JsonValueKind.Object
            && meta.TryGetProperty("business_key", out var businessKey)
            && businessKey.ValueKind == JsonValueKind.String)
        {
            return businessKey.GetString();
        }

        return null;
    }

    private static JsonElement BuildDefaultOutput(JsonObject runtimeContext) =>
        NodeToElement(SanitizeContext(runtimeContext));

    private static JsonElement NodeToElement(JsonNode? node)
    {
        if (node is null)
        {
            using var nullDocument = JsonDocument.Parse("null");
            return nullDocument.RootElement.Clone();
        }

        using var document = JsonDocument.Parse(node.ToJsonString());
        return document.RootElement.Clone();
    }

    private static JsonElement NodeToElement(JsonObject node) => NodeToElement((JsonNode?)node);

    private static JsonNode? RuleValueToNode(RuleValue value) => value.Kind switch
    {
        RuleValueKind.Null or RuleValueKind.Missing or RuleValueKind.Unknown => null,
        RuleValueKind.Bool => JsonValue.Create(value.BoolValue),
        RuleValueKind.Number => JsonValue.Create(value.NumberValue),
        RuleValueKind.String => JsonValue.Create(value.StringValue ?? string.Empty),
        RuleValueKind.List => new JsonArray(value.ListValue.Select(RuleValueToNode).ToArray()),
        _ => null
    };

    private static Dictionary<string, List<BepEdge>> BuildIncomingEdges(
        IReadOnlyList<string> order,
        IReadOnlyList<BepEdge> edges)
    {
        var incoming = order.ToDictionary(id => id, _ => new List<BepEdge>(), StringComparer.Ordinal);
        foreach (var edge in edges)
        {
            if (edge is not null && incoming.TryGetValue(edge.To, out var list))
            {
                list.Add(edge);
            }
        }

        return incoming;
    }

    private static Dictionary<string, List<BepEdge>> BuildOutgoingEdges(
        IReadOnlyList<string> order,
        IReadOnlyList<BepEdge> edges)
    {
        var outgoing = order.ToDictionary(id => id, _ => new List<BepEdge>(), StringComparer.Ordinal);
        foreach (var edge in edges)
        {
            if (edge is not null && outgoing.TryGetValue(edge.From, out var list))
            {
                list.Add(edge);
            }
        }

        return outgoing;
    }

    private sealed record BepExecutionBudget(int MaxDurationSeconds, int MaxNodes);

    /// <summary>
    /// Per-execution A3 field authorization scope. Delegates every field decision to the single
    /// <see cref="IFieldAccessEvaluator"/> implementation; never inspects raw values.
    /// </summary>
    private sealed class FieldAuthorizationScope
    {
        private readonly IFieldAccessEvaluator _evaluator;
        private readonly HashSet<string> _readNodeIds;
        private readonly Dictionary<string, IReadOnlyDictionary<string, FieldPolicyRule>> _readPolicies =
            new(StringComparer.Ordinal);

        public FieldAuthorizationScope(IFieldAccessEvaluator evaluator, IEnumerable<string> readNodeIds)
        {
            _evaluator = evaluator;
            _readNodeIds = new HashSet<string>(readNodeIds, StringComparer.Ordinal);
        }

        public bool IsReadNode(string nodeId) => _readNodeIds.Contains(nodeId);

        public void RegisterReadNode(string nodeId, IReadOnlyDictionary<string, FieldPolicyRule> policies) =>
            _readPolicies[nodeId] = policies;

        public IReadOnlyDictionary<string, FieldPolicyRule>? GetReadPolicies(string nodeId) =>
            _readPolicies.TryGetValue(nodeId, out var policies) ? policies : null;

        public void EnsureComputeAllowed(RuleExpression expression)
        {
            var denied = new SortedSet<string>(StringComparer.Ordinal);

            var fieldReferences = RuleExpressionFields.CollectFieldReferences(expression);
            if (fieldReferences.Count > 0)
            {
                foreach (var policies in _readPolicies.Values)
                {
                    var decision = _evaluator.Evaluate(policies, fieldReferences, FieldAccessPurpose.Compute);
                    foreach (var field in decision.DeniedFields)
                    {
                        denied.Add(field);
                    }
                }
            }

            foreach (var path in RuleExpressionFields.CollectInputPaths(expression))
            {
                var segments = path.Split('.');
                if (segments.Length < 2 || !_readPolicies.TryGetValue(segments[0], out var policies))
                {
                    continue;
                }

                var field = segments.Length >= 3 && string.Equals(segments[1], "data", StringComparison.Ordinal)
                    ? segments[2]
                    : segments[1];
                if (!_evaluator.IsFieldAllowed(policies, field, FieldAccessPurpose.Compute))
                {
                    denied.Add(field);
                }
            }

            if (denied.Count > 0)
            {
                throw new OperationException(
                    OperationErrorCodes.FieldForbidden,
                    $"One or more referenced fields are not permitted for computation: {string.Join(", ", denied)}.",
                    403);
            }
        }

        public JsonObject? ComputeViewOfNodeOutput(string nodeId, JsonNode? node)
        {
            if (!_readNodeIds.Contains(nodeId)
                || !_readPolicies.TryGetValue(nodeId, out var policies)
                || node is not JsonObject output)
            {
                return null;
            }

            var clone = output.DeepClone().AsObject();
            if (clone["data"] is JsonObject data)
            {
                var filtered = new JsonObject();
                foreach (var (fieldName, fieldValue) in data)
                {
                    if (_evaluator.IsFieldAllowed(policies, fieldName, FieldAccessPurpose.Compute))
                    {
                        filtered[fieldName] = fieldValue?.DeepClone();
                    }
                }

                clone["data"] = filtered;
            }

            return clone;
        }
    }

    private sealed record ExecutionScope(
        Guid PrincipalId,
        Guid? ActiveDepartmentId,
        string CorrelationId,
        IReadOnlyList<string> NodeOrder,
        FieldAuthorizationScope FieldAccess);

    private enum NodeOutcomeKind
    {
        Succeeded,
        Failed,
        Rejected,
        OutcomeUnknown
    }

    private sealed record NodeOutcome(
        NodeOutcomeKind Kind,
        JsonNode? Output,
        string? ErrorCode,
        string? ErrorMessage,
        bool Retryable);

    private sealed class NodeExecutionState
    {
        public Guid Id { get; init; } = Guid.NewGuid();

        public string NodeId { get; init; } = string.Empty;

        public string NodeType { get; set; } = string.Empty;

        public string Status { get; set; } = OperationContractConstants.BepNodeStatusPending;

        public int Attempt { get; set; }

        public JsonElement? Input { get; set; }

        public JsonElement? Output { get; set; }

        public string? ErrorCode { get; set; }

        public string? ErrorMessage { get; set; }

        public DateTimeOffset? StartedAt { get; set; }

        public DateTimeOffset? CompletedAt { get; set; }

        public static NodeExecutionState FromRecord(BepNodeExecutionRecord record) => new()
        {
            Id = record.Id,
            NodeId = record.NodeId,
            NodeType = record.NodeType,
            Status = record.Status,
            Attempt = record.Attempt,
            Input = record.Input,
            Output = record.Output,
            ErrorCode = record.ErrorCode,
            ErrorMessage = record.ErrorMessage,
            StartedAt = record.StartedAt,
            CompletedAt = record.CompletedAt
        };
    }
}
