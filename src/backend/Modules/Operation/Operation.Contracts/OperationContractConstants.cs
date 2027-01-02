namespace LowCodePlatform.Operation.Contracts;

/// <summary>
/// Stable constants for the operation contract. Wire values must never be derived from
/// localized messages or enum names; clients branch on these values only.
/// </summary>
public static class OperationContractConstants
{
    public const string ContractRevision = "operation-contract/1.0.0";
    public const string SchemaVersion = "1.0.0";

    // Rule evaluation resource budgets (B0-03 / B2-02).
    public const int MaxExpressionDepth = 32;
    public const int MaxExpressionNodes = 500;
    public const int MaxExpressionSteps = 5000;
    public const int DefaultExpressionTimeoutMilliseconds = 1000;

    // Operation execution result statuses (operation.execution.status).
    public const string ExecutionStatusSucceeded = "Succeeded";
    public const string ExecutionStatusRejected = "Rejected";
    public const string ExecutionStatusFailed = "Failed";
    public const string ExecutionStatusOutcomeUnknown = "OutcomeUnknown";
    public const string ExecutionStatusInProgress = "InProgress";
    public const string ExecutionStatusAccepted = "Accepted";

    // Operation definition lifecycle (operation.definition_version.status).
    public const string LifecycleDraft = "draft";
    public const string LifecycleValidated = "validated";
    public const string LifecyclePublished = "published";
    public const string LifecycleDeprecated = "deprecated";

    // Rule evaluation phases (operation.rules[].phase).
    public const string RulePhasePreCondition = "pre_condition";
    public const string RulePhaseValidation = "validation";
    public const string RulePhaseDecision = "decision";
    public const string RulePhaseInvariant = "invariant";
    public const string RulePhasePostCondition = "post_condition";

    // Transaction policy modes.
    public const string TransactionModeSingleTransaction = "single_transaction";

    // Concurrency policy modes.
    public const string ConcurrencyModeNone = "none";
    public const string ConcurrencyModeVersion = "version";
    public const string ConcurrencyModeEtag = "etag";

    // Idempotency record statuses (operation.idempotency_record.status).
    public const string IdempotencyStatusInProgress = "InProgress";
    public const string IdempotencyStatusCompleted = "Completed";
    public const string IdempotencyStatusFailed = "Failed";

    // Idempotency key scope (operation-contract/1.0.0 amendment A).
    // "principal": key uniqueness is (application_id, operation_id, operation_version, principal_id, idempotency_key);
    // active_department_id, target_record_id, expected_version and input are bound into the request fingerprint.
    public const string IdempotencyScopePrincipal = "principal";

    // Operation write kinds (operation-contract/1.0.0 amendment, backwards compatible).
    // Omitted operation_kind is equivalent to 'update'.
    public const string OperationKindUpdate = "update";
    public const string OperationKindCreate = "create";
    public const string OperationKindDelete = "delete";
    public const string OperationKindChildUpdate = "child_update";
    public const string OperationKindChildDelete = "child_delete";
    public const string OperationKindReplaceChildCollection = "replace_child_collection";
    public const string OperationKindBusinessAction = "business_action";
    public const string OperationKindWorkflowStart = "workflow_start";
    public const string OperationKindWorkflowTaskAction = "workflow_task_action";
    public const string WorkflowStartRequestedEvent = "workflow.start.requested";
    public const string WorkflowTaskActionRequestedEvent = "workflow.task.action.requested";
    public const string BusinessActionExecuteRequestedEvent = "business_action.execute.requested";
    public const int OperationSequenceMaxSteps = 16;
    public const int OperationSequenceMaxOutputProjectionBytes = 64 * 1024;
    public const int OperationSequenceMaxDurationSeconds = 10 * 60;
    public const int OperationSequenceMaxNestingDepth = 1;
    public const string WorkflowAcceptedResultCode = "OPERATION_WORKFLOW_ACCEPTED";
    public const string WorkflowActionSucceededResultCode = "OPERATION_WORKFLOW_ACTION_SUCCEEDED";
    public const string WorkflowActionFailedResultCode = "OPERATION_WORKFLOW_ACTION_FAILED";
    public const string BusinessActionAcceptedResultCode = "OPERATION_BUSINESS_ACTION_ACCEPTED";
    public const string BusinessActionStartedResultCode = "OPERATION_BUSINESS_ACTION_STARTED";
    public const string BusinessActionSequenceCompletedResultCode = "OPERATION_BUSINESS_ACTION_SEQUENCE_COMPLETED";
    public const string BusinessActionFailedResultCode = "OPERATION_BUSINESS_ACTION_FAILED";
    public const string BusinessActionRejectedResultCode = "OPERATION_BUSINESS_ACTION_REJECTED";
    public const string BusinessActionOutcomeUnknownResultCode = "OPERATION_BUSINESS_ACTION_OUTCOME_UNKNOWN";

    // PDP actions used for aggregate child creation and parent binding authorization.
    public const string ChildPdpActionCreate = "create";
    public const string ParentPdpActionUpdate = "update";

    // Effect types.
    public const string EffectTypeSetField = "set_field";

    // Compensation policy modes.
    public const string CompensationModeNone = "none";
    public const string CompensationModeReversible = "reversible";
    public const string CompensationModeCompensatingOperation = "compensating_operation";
    public const string CompensationModeManualRecovery = "manual_recovery";

    // BEP instance statuses (operation.bep_instance.status).
    public const string BepStatusRunning = "Running";
    public const string BepStatusSucceeded = "Succeeded";
    public const string BepStatusFailed = "Failed";
    public const string BepStatusRejected = "Rejected";
    public const string BepStatusCancelled = "Cancelled";
    public const string BepStatusOutcomeUnknown = "OutcomeUnknown";

    // BEP node execution statuses (operation.bep_node_execution.status).
    public const string BepNodeStatusPending = "Pending";
    public const string BepNodeStatusRunning = "Running";
    public const string BepNodeStatusSucceeded = "Succeeded";
    public const string BepNodeStatusFailed = "Failed";
    public const string BepNodeStatusSkipped = "Skipped";
    public const string BepNodeStatusWaiting = "Waiting";

    // BEP node types (first phase).
    public const string BepNodeTypeRead = "read";
    public const string BepNodeTypeCompute = "compute";
    public const string BepNodeTypeOperation = "operation";
    public const string BepNodeTypeDecision = "decision";
    public const string BepNodeTypeParallel = "parallel";
    public const string BepNodeTypeJoin = "join";
    public const string BepNodeTypeEnd = "end";

    // BEP join policies.
    public const string BepJoinPolicyAll = "all";
    public const string BepJoinPolicyAny = "any";

    // BEP port types.
    public const string BepPortTypeString = "string";
    public const string BepPortTypeNumber = "number";
    public const string BepPortTypeDecimal = "decimal";
    public const string BepPortTypeBool = "bool";
    public const string BepPortTypeObject = "object";
    public const string BepPortTypeArray = "array";
    public const string BepPortTypeDateTime = "datetime";
    public const string BepPortTypeAny = "any";

    public static readonly IReadOnlyList<string> ExecutionStatuses =
    [
        ExecutionStatusSucceeded,
        ExecutionStatusRejected,
        ExecutionStatusFailed,
        ExecutionStatusOutcomeUnknown,
        ExecutionStatusInProgress,
        ExecutionStatusAccepted
    ];

    public static readonly IReadOnlyList<string> DefinitionLifecycleStatuses =
    [
        LifecycleDraft,
        LifecycleValidated,
        LifecyclePublished,
        LifecycleDeprecated
    ];

    public static readonly IReadOnlyList<string> RulePhases =
    [
        RulePhasePreCondition,
        RulePhaseValidation,
        RulePhaseDecision,
        RulePhaseInvariant,
        RulePhasePostCondition
    ];

    public static readonly IReadOnlyList<string> BepNodeTypes =
    [
        BepNodeTypeRead,
        BepNodeTypeCompute,
        BepNodeTypeOperation,
        BepNodeTypeDecision,
        BepNodeTypeParallel,
        BepNodeTypeJoin,
        BepNodeTypeEnd
    ];

    public static readonly IReadOnlyList<string> OperationKinds =
    [
        OperationKindUpdate,
        OperationKindCreate,
        OperationKindDelete,
        OperationKindChildUpdate,
        OperationKindChildDelete,
        OperationKindReplaceChildCollection,
        OperationKindBusinessAction,
        OperationKindWorkflowStart,
        OperationKindWorkflowTaskAction
    ];

    public static readonly IReadOnlyList<string> BepPortTypes =
    [
        BepPortTypeString,
        BepPortTypeNumber,
        BepPortTypeDecimal,
        BepPortTypeBool,
        BepPortTypeObject,
        BepPortTypeArray,
        BepPortTypeDateTime,
        BepPortTypeAny
    ];
}
