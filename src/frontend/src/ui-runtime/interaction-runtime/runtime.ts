import type { Diagnostic } from '../../shared/contracts';
import type {
  CommandBinding,
  ConditionRef,
  InputChange,
  InteractionAction,
  InteractionContext,
  InteractionDefinition,
  InteractionExecutionResult,
  InteractionExecutionStatus,
  InteractionFeedbackState,
  InteractionInvokeOptions,
  InteractionParseResult,
  InteractionStatusChecker,
  NavigationAction,
  NavigationHandler,
  InputHandler,
  OperationExecutionOutcome,
  PresentationHandler,
  PresentationState,
  PresentationUpdate,
  ReconcileRequest,
  ReconcileResult,
  ResolvedNavigationRequest,
  ResultBranch,
  SelectionChange,
  SelectionHandler,
  FeedbackTone,
} from './types';
import { createInteractionDiagnostic, InteractionError } from './types';
import { evaluateCondition } from './condition';
import {
  isPlainRecord,
  resolveContextPath,
  resolveInputMapping,
  resolveNavigationParams,
} from './context';
import { parseInteractionDefinition } from './parse';
import type { OperationApiAdapter } from './operation-adapter';
import { deriveIdempotencyKey, stableStringify } from './operation-adapter';

export interface InteractionRuntimeOptions {
  adapter: OperationApiAdapter;
  navigation?: NavigationHandler;
  selection?: SelectionHandler;
  input?: InputHandler;
  presentation?: PresentationHandler;
  statusChecker?: InteractionStatusChecker;
  conditionResolver?: (condition: ConditionRef, context: InteractionContext) => boolean;
  idempotency?: {
    retain_after_success?: boolean;
    block_resubmit_after_unknown?: boolean;
  };
  interactions?: unknown[];
}

interface ActionEffects {
  presentation: PresentationUpdate[];
  selection?: SelectionChange;
  input_change?: InputChange;
  navigation?: ResolvedNavigationRequest;
  refresh_bindings: string[];
  close_dialog: boolean;
}

interface PreparedInvocation {
  input: Record<string, unknown>;
  expected_version?: number;
  target_record_id?: string;
  provided_idempotency_key?: string;
  primary_binding?: CommandBinding;
  fingerprint?: string;
  idempotency_key?: string;
}

interface CommandRun {
  outcome: OperationExecutionOutcome;
  fingerprint: string;
  idempotency_key: string;
}

interface ActionRun {
  outcome?: OperationExecutionOutcome;
  idempotency_key?: string;
  error_code?: string;
  message?: string;
  diagnostics?: Diagnostic[];
  failed_status?: InteractionExecutionStatus;
}

interface InvocationRecord {
  interaction_id: string;
  operation_id: string;
  operation_version?: number;
  idempotency_key: string;
  correlation_id?: string;
  execution_id?: string;
  context: InteractionContext;
}

const RESERVED_MAPPING_TARGETS = new Set(['expected_version', 'target_record_id', 'idempotency_key']);

function hasOwn(obj: object, key: string): boolean {
  return Object.prototype.hasOwnProperty.call(obj, key);
}

function clonePresentationState(state: PresentationState): PresentationState {
  return {
    toast: state.toast ? { ...state.toast } : null,
    dialog: state.dialog ? { ...state.dialog } : null,
    alert: state.alert ? { ...state.alert } : null,
    visibility: { ...state.visibility },
    refreshed: [...state.refreshed],
  };
}

function findPrimaryCommand(action: InteractionAction): CommandBinding | undefined {
  if (action.type === 'command') {
    return action.command;
  }
  if (action.type === 'composition') {
    for (const step of action.steps) {
      const found = findPrimaryCommand(step);
      if (found) {
        return found;
      }
    }
  }
  return undefined;
}

function parseExpectedVersion(value: unknown): number | undefined {
  if (value === undefined || value === null) {
    return undefined;
  }
  if (typeof value === 'number' && Number.isInteger(value) && value >= 1) {
    return value;
  }
  if (typeof value === 'string' && /^[0-9]+$/.test(value.trim())) {
    const parsed = Number.parseInt(value.trim(), 10);
    if (Number.isInteger(parsed) && parsed >= 1) {
      return parsed;
    }
  }
  throw new InteractionError({
    code: 'INVALID_EXPECTED_VERSION',
    message: 'expected_version 必须为正整数版本',
    path: 'input_mapping.expected_version',
  });
}

function parseTargetRecordId(value: unknown): string | undefined {
  if (typeof value === 'string' && value.length > 0) {
    return value;
  }
  if (isPlainRecord(value) && typeof value['id'] === 'string' && value['id'].length > 0) {
    return value['id'];
  }
  return undefined;
}

function resolveProvidedIdempotencyKey(
  binding: CommandBinding,
  mappedKey: string | undefined,
  context: InteractionContext,
): string | undefined {
  const config = binding.idempotency;
  const mode = config?.mode ?? 'auto';
  const required = config?.required !== false;
  if (mode === 'provided') {
    let value: unknown = mappedKey;
    if (config?.key_path) {
      value = resolveContextPath(config.key_path, context);
    }
    if (typeof value === 'string' && value.trim().length > 0) {
      return value.trim();
    }
    if (required) {
      throw new InteractionError({
        code: 'MISSING_IDEMPOTENCY_KEY',
        message: '命令要求提供幂等键，但上下文中不存在有效值',
        path: config?.key_path ?? 'idempotency',
      });
    }
    return undefined;
  }
  if (typeof mappedKey === 'string' && mappedKey.trim().length > 0) {
    return mappedKey.trim();
  }
  return undefined;
}

function feedbackTone(value: FeedbackTone | undefined, fallback: FeedbackTone): FeedbackTone {
  return value ?? fallback;
}

export class InteractionRuntime {
  private readonly adapter: OperationApiAdapter;
  private readonly navigation?: NavigationHandler;
  private readonly selectionHandler?: SelectionHandler;
  private readonly inputHandler?: InputHandler;
  private readonly presentationHandler?: PresentationHandler;
  private readonly statusChecker?: InteractionStatusChecker;
  private readonly conditionResolver?: (condition: ConditionRef, context: InteractionContext) => boolean;
  private readonly retainAfterSuccess: boolean;
  private readonly blockResubmitAfterUnknown: boolean;

  private readonly interactions = new Map<string, InteractionDefinition>();
  private readonly idempotencyKeys = new Map<string, string>();
  private readonly pending = new Map<string, Promise<InteractionExecutionResult>>();
  private readonly finalCache = new Map<string, InteractionExecutionResult>();
  private readonly records = new Map<string, InvocationRecord>();
  private readonly selectionState = new Map<string, unknown>();
  private readonly inputState = new Map<string, unknown>();
  private readonly presentationState: PresentationState = {
    toast: null,
    dialog: null,
    alert: null,
    visibility: {},
    refreshed: [],
  };

  constructor(options: InteractionRuntimeOptions) {
    this.adapter = options.adapter;
    this.navigation = options.navigation;
    this.selectionHandler = options.selection;
    this.inputHandler = options.input;
    this.presentationHandler = options.presentation;
    this.statusChecker = options.statusChecker;
    this.conditionResolver = options.conditionResolver;
    this.retainAfterSuccess = options.idempotency?.retain_after_success !== false;
    this.blockResubmitAfterUnknown = options.idempotency?.block_resubmit_after_unknown !== false;
    if (options.interactions) {
      for (const raw of options.interactions) {
        this.register(raw);
      }
    }
  }

  register(raw: unknown): InteractionParseResult {
    const parsed = parseInteractionDefinition(raw);
    if (parsed.ok && parsed.interaction) {
      this.interactions.set(parsed.interaction.interaction_id, parsed.interaction);
    }
    return parsed;
  }

  get(interactionId: string): InteractionDefinition | undefined {
    return this.interactions.get(interactionId);
  }

  list(): InteractionDefinition[] {
    return [...this.interactions.values()];
  }

  getSelectionState(target = 'default'): unknown {
    return this.selectionState.get(target);
  }

  getInputState(target: string): unknown {
    return this.inputState.get(target);
  }

  getPresentationState(): PresentationState {
    return clonePresentationState(this.presentationState);
  }

  getIdempotencyKey(interaction: InteractionDefinition, context: InteractionContext): string | undefined {
    const prepared = this.prepare(interaction, context);
    return prepared.idempotency_key;
  }

  clearRuntimeState(): void {
    this.idempotencyKeys.clear();
    this.pending.clear();
    this.finalCache.clear();
    this.records.clear();
  }

  async invokeById(
    interactionId: string,
    context: InteractionContext,
    options: InteractionInvokeOptions = {},
  ): Promise<InteractionExecutionResult> {
    const definition = this.interactions.get(interactionId);
    if (!definition) {
      return {
        interaction_id: interactionId,
        status: 'invalid',
        error_code: 'INTERACTION_NOT_FOUND',
        message: `未注册的交互 ${interactionId}`,
        diagnostics: [
          createInteractionDiagnostic('INTERACTION_NOT_FOUND', `未注册的交互 ${interactionId}`, ''),
        ],
      };
    }
    return this.invoke(definition, context, options);
  }

  async invoke(
    interactionInput: unknown,
    context: InteractionContext,
    options: InteractionInvokeOptions = {},
  ): Promise<InteractionExecutionResult> {
    const parsed = parseInteractionDefinition(interactionInput);
    if (!parsed.ok || !parsed.interaction) {
      return {
        interaction_id:
          isPlainRecord(interactionInput) && typeof interactionInput['interaction_id'] === 'string'
            ? interactionInput['interaction_id']
            : '',
        status: 'invalid',
        error_code: 'INVALID_INTERACTION',
        message: 'Interaction Definition 校验失败，拒绝执行',
        diagnostics: parsed.diagnostics,
      };
    }
    const definition = parsed.interaction;

    if (options.trigger_type !== undefined && options.trigger_type !== definition.trigger.type) {
      return {
        interaction_id: definition.interaction_id,
        status: 'skipped',
        message: `触发器不匹配：期望 ${definition.trigger.type}，实际 ${options.trigger_type}`,
      };
    }
    if (
      options.event_key !== undefined &&
      definition.trigger.event_key !== undefined &&
      definition.trigger.event_key !== options.event_key
    ) {
      return {
        interaction_id: definition.interaction_id,
        status: 'skipped',
        message: `事件键不匹配：期望 ${definition.trigger.event_key}`,
      };
    }

    try {
      const conditionResult = evaluateCondition(definition.condition, context, {
        conditionResolver: this.conditionResolver,
      });
      if (!conditionResult) {
        return {
          interaction_id: definition.interaction_id,
          status: 'skipped',
          message: '条件不满足，跳过执行',
        };
      }
    } catch (error) {
      const diagnostic = this.toDiagnostic(error, '/condition');
      return {
        interaction_id: definition.interaction_id,
        status: 'invalid',
        error_code: diagnostic.code,
        message: diagnostic.message,
        diagnostics: [diagnostic],
      };
    }

    let prepared: PreparedInvocation;
    try {
      prepared = this.prepare(definition, context);
    } catch (error) {
      const diagnostic = this.toDiagnostic(error, '/input_mapping');
      return {
        interaction_id: definition.interaction_id,
        status: 'invalid',
        error_code: diagnostic.code,
        message: diagnostic.message,
        diagnostics: [diagnostic],
      };
    }

    const fingerprint = prepared.fingerprint;
    if (fingerprint) {
      const pending = this.pending.get(fingerprint);
      if (pending) {
        const shared = await pending;
        return { ...shared, deduplicated: true };
      }
      const cached = this.finalCache.get(fingerprint);
      if (cached) {
        return { ...cached, deduplicated: true };
      }
      const execution = this.executePrepared(definition, context, options, prepared).then((result) => {
        this.rememberResult(fingerprint, result, prepared, definition, context);
        return result;
      });
      this.pending.set(fingerprint, execution);
      try {
        return await execution;
      } finally {
        this.pending.delete(fingerprint);
      }
    }

    const result = await this.executePrepared(definition, context, options, prepared);
    return result;
  }

  private rememberResult(
    fingerprint: string,
    result: InteractionExecutionResult,
    prepared: PreparedInvocation,
    definition: InteractionDefinition,
    context: InteractionContext,
  ): void {
    const outcome = result.outcome;
    if (outcome) {
      const key = result.idempotency_key ?? prepared.idempotency_key;
      if (key) {
        this.records.set(fingerprint, {
          interaction_id: definition.interaction_id,
          operation_id: outcome.operation_id,
          operation_version: outcome.operation_version,
          idempotency_key: key,
          correlation_id: outcome.correlation_id || result.correlation_id,
          execution_id: outcome.execution_id,
          context,
        });
      }
    }
    if (result.status === 'succeeded') {
      if (this.retainAfterSuccess) {
        this.finalCache.set(fingerprint, result);
      } else {
        this.idempotencyKeys.delete(fingerprint);
        this.finalCache.delete(fingerprint);
      }
      return;
    }
    if (result.status === 'outcome_unknown') {
      if (this.blockResubmitAfterUnknown) {
        this.finalCache.set(fingerprint, result);
      }
      return;
    }
    if (result.status === 'in_progress') {
      this.finalCache.set(fingerprint, result);
    }
  }

  private prepare(definition: InteractionDefinition, context: InteractionContext): PreparedInvocation {
    const mapped = resolveInputMapping(definition.input_mapping ?? [], context);
    const input: Record<string, unknown> = {};
    for (const [key, value] of Object.entries(mapped)) {
      if (!RESERVED_MAPPING_TARGETS.has(key)) {
        input[key] = value;
      }
    }
    const prepared: PreparedInvocation = { input };
    if (hasOwn(mapped, 'expected_version')) {
      const expected = parseExpectedVersion(mapped['expected_version']);
      if (expected !== undefined) {
        prepared.expected_version = expected;
      }
    }
    if (hasOwn(mapped, 'target_record_id')) {
      const targetId = parseTargetRecordId(mapped['target_record_id']);
      if (targetId !== undefined) {
        prepared.target_record_id = targetId;
      }
    }
    if (hasOwn(mapped, 'idempotency_key') && typeof mapped['idempotency_key'] === 'string') {
      prepared.provided_idempotency_key = mapped['idempotency_key'];
    }
    const binding = findPrimaryCommand(definition.action);
    if (!binding) {
      return prepared;
    }
    prepared.primary_binding = binding;
    if (binding.target?.record_path && prepared.target_record_id === undefined) {
      const targetValue = resolveContextPath(binding.target.record_path, context);
      const targetId = parseTargetRecordId(targetValue);
      if (targetId !== undefined) {
        prepared.target_record_id = targetId;
      }
    }
    const providedKey = resolveProvidedIdempotencyKey(
      binding,
      prepared.provided_idempotency_key,
      context,
    );
    if (providedKey !== undefined) {
      prepared.provided_idempotency_key = providedKey;
    }
    const seed = this.buildSeed(definition, binding, prepared);
    const fingerprint = deriveIdempotencyKey(seed);
    prepared.fingerprint = fingerprint;
    const existingKey = this.idempotencyKeys.get(fingerprint);
    const key = prepared.provided_idempotency_key ?? existingKey ?? this.adapter.buildIdempotencyKey(seed);
    this.idempotencyKeys.set(fingerprint, key);
    prepared.idempotency_key = key;
    return prepared;
  }

  private buildSeed(
    definition: InteractionDefinition,
    binding: CommandBinding,
    prepared: PreparedInvocation,
  ): string {
    return stableStringify({
      interaction_id: definition.interaction_id,
      operation_id: binding.operation_id,
      operation_version: binding.operation_version,
      input: prepared.input,
      target_record_id: prepared.target_record_id ?? null,
      expected_version: prepared.expected_version ?? null,
      provided_idempotency_key: prepared.provided_idempotency_key ?? null,
    });
  }

  private toDiagnostic(error: unknown, fallbackPath: string): Diagnostic {
    if (error instanceof InteractionError) {
      return createInteractionDiagnostic(error.code, error.message, error.path || fallbackPath);
    }
    const message = error instanceof Error && error.message.length > 0 ? error.message : '交互执行失败';
    return createInteractionDiagnostic('INTERACTION_ERROR', message, fallbackPath);
  }

  private async executePrepared(
    definition: InteractionDefinition,
    context: InteractionContext,
    options: InteractionInvokeOptions,
    prepared: PreparedInvocation,
  ): Promise<InteractionExecutionResult> {
    const effects: ActionEffects = {
      presentation: [],
      refresh_bindings: [],
      close_dialog: false,
    };
    let actionRun: ActionRun;
    try {
      actionRun = await this.runAction(definition, definition.action, context, prepared, effects, options, 0);
    } catch (error) {
      const diagnostic = this.toDiagnostic(error, '/action');
      return {
        interaction_id: definition.interaction_id,
        status: 'invalid',
        error_code: diagnostic.code,
        message: diagnostic.message,
        diagnostics: [diagnostic],
      };
    }

    if (actionRun.failed_status) {
      const feedback: InteractionFeedbackState = {
        kind: actionRun.failed_status === 'invalid' ? 'error' : 'error',
        tone: 'error',
        message: actionRun.message ?? '动作执行失败',
        error_code: actionRun.error_code ?? 'ACTION_FAILED',
        mode: 'inline',
      };
      await this.emitPresentation(effects, options, true);
      return {
        interaction_id: definition.interaction_id,
        status: actionRun.failed_status,
        feedback,
        error_code: actionRun.error_code,
        message: actionRun.message,
        diagnostics: actionRun.diagnostics,
        presentation: effects.presentation,
        selection: effects.selection,
        input_change: effects.input_change,
      };
    }

    if (actionRun.outcome) {
      return this.applyResultHandling(
        definition,
        actionRun.outcome,
        context,
        prepared,
        effects,
        options,
        actionRun.idempotency_key,
      );
    }

    const branch = definition.result_handling?.succeeded ?? definition.result_handling?.success;
    const successMessage = branch?.feedback?.success ?? definition.feedback?.success;
    const feedback: InteractionFeedbackState | undefined = successMessage
      ? {
          kind: 'success',
          tone: feedbackTone(successMessage.tone, 'success'),
          message: successMessage.message ?? branch?.message ?? '操作成功',
          ...(successMessage.title ? { title: successMessage.title } : {}),
        }
      : undefined;
    await this.emitPresentation(effects, options, false);
    return {
      interaction_id: definition.interaction_id,
      status: 'succeeded',
      feedback,
      ...(effects.navigation ? { navigation: effects.navigation } : {}),
      selection: effects.selection,
      input_change: effects.input_change,
      presentation: effects.presentation.length > 0 ? effects.presentation : undefined,
      refresh_bindings: branch?.refresh_bindings,
      close_dialog: branch?.close_dialog,
    };
  }

  private async emitPresentation(
    effects: ActionEffects,
    options: InteractionInvokeOptions,
    deduplicated: boolean,
  ): Promise<void> {
    if (!this.presentationHandler || deduplicated) {
      return;
    }
    for (const update of effects.presentation) {
      await this.presentationHandler.apply(update, clonePresentationState(this.presentationState));
    }
    void options;
  }

  private async runAction(
    definition: InteractionDefinition,
    action: InteractionAction,
    context: InteractionContext,
    prepared: PreparedInvocation,
    effects: ActionEffects,
    options: InteractionInvokeOptions,
    depth: number,
  ): Promise<ActionRun> {
    if (depth > 8) {
      return {
        failed_status: 'invalid',
        error_code: 'ACTION_DEPTH_EXCEEDED',
        message: '动作嵌套层级超过上限',
        diagnostics: [createInteractionDiagnostic('ACTION_DEPTH_EXCEEDED', '动作嵌套层级超过上限', '/action')],
      };
    }
    switch (action.type) {
      case 'command': {
        const run = await this.runCommand(definition, action.command, context, prepared, options);
        return { outcome: run.outcome, idempotency_key: run.idempotency_key };
      }
      case 'navigation': {
        const applied = await this.applyNavigation(action, context, options, false);
        if (applied.error) {
          return {
            failed_status: 'failed',
            error_code: applied.error_code ?? 'NAVIGATION_FAILED',
            message: applied.error,
            diagnostics: applied.diagnostics,
          };
        }
        if (applied.request) {
          effects.navigation = applied.request;
        }
        return {};
      }
      case 'selection': {
        this.applySelection(action, context, effects, false);
        return {};
      }
      case 'input': {
        this.applyInput(action, context, effects, false);
        return {};
      }
      case 'presentation': {
        this.applyPresentation(action, effects);
        return {};
      }
      case 'composition': {
        for (const step of action.steps) {
          const stepRun = await this.runAction(definition, step, context, prepared, effects, options, depth + 1);
          if (stepRun.failed_status) {
            return stepRun;
          }
          if (stepRun.outcome && stepRun.outcome.status !== 'Succeeded') {
            return stepRun;
          }
        }
        return {};
      }
      default: {
        const unknownType = (action as { type?: unknown }).type;
        return {
          failed_status: 'invalid',
          error_code: 'UNKNOWN_ACTION_TYPE',
          message: `不支持的动作类型 ${String(unknownType)}`,
          diagnostics: [
            createInteractionDiagnostic('UNKNOWN_ACTION_TYPE', `不支持的动作类型 ${String(unknownType)}`, '/action/type'),
          ],
        };
      }
    }
  }

  private async runCommand(
    definition: InteractionDefinition,
    binding: CommandBinding,
    context: InteractionContext,
    prepared: PreparedInvocation,
    options: InteractionInvokeOptions,
  ): Promise<CommandRun> {
    let targetRecordId = prepared.target_record_id;
    if (binding.target?.record_path && targetRecordId === undefined) {
      const targetValue = resolveContextPath(binding.target.record_path, context);
      targetRecordId = parseTargetRecordId(targetValue);
    }
    const providedKey = resolveProvidedIdempotencyKey(binding, prepared.provided_idempotency_key, context);
    const commandPrepared: PreparedInvocation = {
      input: prepared.input,
      ...(prepared.expected_version !== undefined ? { expected_version: prepared.expected_version } : {}),
      ...(targetRecordId !== undefined ? { target_record_id: targetRecordId } : {}),
      ...(providedKey !== undefined ? { provided_idempotency_key: providedKey } : {}),
    };
    const seed = this.buildSeed(definition, binding, commandPrepared);
    const fingerprint = deriveIdempotencyKey(seed);
    const existingKey = this.idempotencyKeys.get(fingerprint);
    const key = providedKey ?? existingKey ?? this.adapter.buildIdempotencyKey(seed);
    this.idempotencyKeys.set(fingerprint, key);

    const outcome = await this.adapter.execute({
      operation_id: binding.operation_id,
      operation_version: binding.operation_version,
      input: prepared.input,
      ...(targetRecordId !== undefined ? { target_record_id: targetRecordId } : {}),
      idempotency_key: key,
      ...(prepared.expected_version !== undefined ? { expected_version: prepared.expected_version } : {}),
      ...(binding.timeout_ms !== undefined ? { timeout_ms: binding.timeout_ms } : {}),
      ...(options.correlationId !== undefined ? { correlationId: options.correlationId } : {}),
      ...(options.signal !== undefined ? { signal: options.signal } : {}),
    });
    return { outcome, fingerprint, idempotency_key: key };
  }

  private async applyResultHandling(
    definition: InteractionDefinition,
    outcome: OperationExecutionOutcome,
    context: InteractionContext,
    prepared: PreparedInvocation,
    effects: ActionEffects,
    options: InteractionInvokeOptions,
    idempotencyKey?: string,
  ): Promise<InteractionExecutionResult> {
    const errorCode = outcome.error?.code;
    const rule = errorCode
      ? definition.error_handling?.find((item) => item.error_code === errorCode)
      : undefined;
    let status: InteractionExecutionStatus;
    let branch: ResultBranch | undefined;
    let feedback: InteractionFeedbackState;
    let reconcileAvailable = false;

    switch (outcome.status) {
      case 'Succeeded': {
        status = 'succeeded';
        branch = definition.result_handling?.succeeded ?? definition.result_handling?.success;
        const messageDef = branch?.feedback?.success ?? definition.feedback?.success;
        feedback = {
          kind: 'success',
          tone: feedbackTone(messageDef?.tone, 'success'),
          message: messageDef?.message ?? branch?.message ?? '操作成功',
          ...(messageDef?.title ? { title: messageDef.title } : {}),
        };
        break;
      }
      case 'Rejected': {
        status = 'rejected';
        branch = definition.result_handling?.rejected;
        const message =
          rule?.message ??
          outcome.error?.message ??
          branch?.message ??
          branch?.feedback?.error?.message ??
          definition.feedback?.warning?.message ??
          definition.feedback?.error?.message ??
          '业务条件不满足，操作未执行';
        feedback = {
          kind: 'warning',
          tone: feedbackTone(branch?.feedback?.error?.tone ?? definition.feedback?.warning?.tone, 'warning'),
          message,
          mode: rule?.mode ?? 'inline',
          error_code: errorCode ?? 'OPERATION_REJECTED',
          correlation_id: outcome.correlation_id,
          ...(rule?.field_path ? { field_path: rule.field_path } : {}),
        };
        break;
      }
      case 'Failed': {
        status = 'failed';
        branch = definition.result_handling?.failed;
        const specificFailure =
          outcome.failure_kind === 'forbidden' ||
          outcome.failure_kind === 'unauthorized' ||
          outcome.failure_kind === 'not_found' ||
          outcome.failure_kind === 'conflict'
            ? this.defaultFailedMessage(outcome)
            : undefined;
        const defaultMessage = this.defaultFailedMessage(outcome);
        const message =
          rule?.message ??
          specificFailure ??
          branch?.message ??
          branch?.feedback?.error?.message ??
          definition.feedback?.error?.message ??
          defaultMessage;
        feedback = {
          kind: 'error',
          tone: feedbackTone(branch?.feedback?.error?.tone ?? definition.feedback?.error?.tone, 'error'),
          message,
          mode: rule?.mode ?? 'dialog',
          error_code: errorCode ?? 'OPERATION_FAILED',
          correlation_id: outcome.correlation_id,
          recoverable: true,
          ...(rule?.field_path ? { field_path: rule.field_path } : {}),
        };
        break;
      }
      case 'OutcomeUnknown': {
        status = 'outcome_unknown';
        branch = definition.result_handling?.outcome_unknown;
        const message =
          rule?.message ??
          branch?.message ??
          branch?.feedback?.warning?.message ??
          definition.feedback?.warning?.message ??
          '执行结果待确认，请先确认结果再继续，请勿重复提交';
        feedback = {
          kind: 'warning',
          tone: feedbackTone(branch?.feedback?.warning?.tone ?? definition.feedback?.warning?.tone, 'warning'),
          message,
          mode: rule?.mode ?? 'dialog',
          error_code: errorCode ?? 'OPERATION_OUTCOME_UNKNOWN',
          correlation_id: outcome.correlation_id,
          recoverable: false,
        };
        reconcileAvailable = true;
        break;
      }
      case 'InProgress':
      default: {
        status = 'in_progress';
        branch = definition.result_handling?.in_progress;
        const message =
          branch?.message ??
          branch?.feedback?.loading?.message ??
          definition.feedback?.loading?.message ??
          '操作处理中，请稍候';
        feedback = {
          kind: 'info',
          tone: feedbackTone(branch?.feedback?.loading?.tone ?? definition.feedback?.loading?.tone, 'info'),
          message,
          mode: rule?.mode ?? 'inline',
          error_code: errorCode ?? 'OPERATION_IN_PROGRESS',
          correlation_id: outcome.correlation_id,
          recoverable: true,
        };
        reconcileAvailable = true;
        break;
      }
    }

    let navigation: ResolvedNavigationRequest | undefined;
    let navigationError: string | undefined;
    const navigationDiagnostics: Diagnostic[] = [];
    const navAction = branch?.navigation ?? (status === 'succeeded' ? definition.navigation : undefined);
    if (navAction) {
      const applied = await this.applyNavigation(navAction, context, options, false);
      navigation = applied.request;
      navigationError = applied.error;
      navigationDiagnostics.push(...applied.diagnostics);
    }

    const refreshBindings = branch?.refresh_bindings;
    if (refreshBindings && refreshBindings.length > 0) {
      effects.refresh_bindings.push(...refreshBindings);
    }
    if (branch?.close_dialog === true) {
      effects.close_dialog = true;
    }

    await this.emitPresentation(effects, options, false);

    const result: InteractionExecutionResult = {
      interaction_id: definition.interaction_id,
      status,
      outcome,
      feedback,
      correlation_id: outcome.correlation_id,
      error_code: feedback.error_code,
      message: feedback.message,
      idempotency_key: outcome.idempotency_key ?? idempotencyKey ?? prepared.idempotency_key,
      reconcile_available: reconcileAvailable || undefined,
    };
    if (navigation) {
      result.navigation = navigation;
    }
    if (navigationError) {
      result.navigation_error = navigationError;
    }
    if (navigationDiagnostics.length > 0) {
      result.diagnostics = navigationDiagnostics;
    }
    if (effects.selection) {
      result.selection = effects.selection;
    }
    if (effects.input_change) {
      result.input_change = effects.input_change;
    }
    if (effects.presentation.length > 0) {
      result.presentation = effects.presentation;
    }
    if (refreshBindings && refreshBindings.length > 0) {
      result.refresh_bindings = refreshBindings;
    }
    if (effects.close_dialog) {
      result.close_dialog = true;
    }
    return result;
  }

  private defaultFailedMessage(outcome: OperationExecutionOutcome): string {
    if (outcome.failure_kind === 'forbidden') {
      return '无权执行该操作';
    }
    if (outcome.failure_kind === 'unauthorized') {
      return '登录状态已失效，请重新登录';
    }
    if (outcome.failure_kind === 'not_found') {
      return '请求的操作或记录不存在';
    }
    if (outcome.failure_kind === 'conflict') {
      return '数据已被修改或请求冲突，请刷新后重试';
    }
    if (outcome.failure_kind === 'timeout' || outcome.failure_kind === 'network') {
      return '执行结果待确认，请先确认结果再继续';
    }
    return outcome.error?.message && outcome.error.message.length > 0
      ? outcome.error.message
      : '操作失败，请稍后重试';
  }

  private async applyNavigation(
    action: NavigationAction,
    context: InteractionContext,
    options: InteractionInvokeOptions,
    deduplicated: boolean,
  ): Promise<{
    request?: ResolvedNavigationRequest;
    error?: string;
    error_code?: string;
    diagnostics: Diagnostic[];
  }> {
    void options;
    let request: ResolvedNavigationRequest;
    try {
      const target = action.target;
      const params = resolveNavigationParams(target.params, context);
      request = {
        mode: target.mode,
        params,
        ...(target.page_id !== undefined ? { page_id: target.page_id } : {}),
        ...(target.route_path !== undefined ? { route_path: target.route_path } : {}),
        ...(target.view_id !== undefined ? { view_id: target.view_id } : {}),
      };
    } catch (error) {
      const diagnostic = this.toDiagnostic(error, '/navigation');
      return {
        error: diagnostic.message,
        error_code: diagnostic.code,
        diagnostics: [diagnostic],
      };
    }
    const handler = this.navigation;
    if (!handler) {
      const diagnostic = createInteractionDiagnostic(
        'NAVIGATION_HANDLER_MISSING',
        '未注册受控导航回调，拒绝导航',
        '/navigation',
      );
      return { request, error: diagnostic.message, error_code: diagnostic.code, diagnostics: [diagnostic] };
    }
    if (request.page_id !== undefined) {
      const allowedPages = handler.allowed_page_ids ?? [];
      if (!allowedPages.includes(request.page_id)) {
        const diagnostic = createInteractionDiagnostic(
          'NAVIGATION_TARGET_NOT_ALLOWED',
          `导航目标页面 ${request.page_id} 未注册`,
          '/navigation/target/page_id',
        );
        return { request, error: diagnostic.message, error_code: diagnostic.code, diagnostics: [diagnostic] };
      }
    }
    if (request.route_path !== undefined) {
      const allowedRoutes = handler.allowed_route_paths ?? [];
      if (!allowedRoutes.includes(request.route_path)) {
        const diagnostic = createInteractionDiagnostic(
          'NAVIGATION_TARGET_NOT_ALLOWED',
          `导航目标路由 ${request.route_path} 未注册`,
          '/navigation/target/route_path',
        );
        return { request, error: diagnostic.message, error_code: diagnostic.code, diagnostics: [diagnostic] };
      }
    }
    if (!deduplicated) {
      try {
        await handler.navigate(request);
      } catch (error) {
        const message = error instanceof Error && error.message.length > 0 ? error.message : '导航执行失败';
        const diagnostic = createInteractionDiagnostic('NAVIGATION_FAILED', message, '/navigation');
        return { request, error: message, error_code: 'NAVIGATION_FAILED', diagnostics: [diagnostic] };
      }
    }
    return { request, diagnostics: [] };
  }

  private applySelection(
    action: Extract<InteractionAction, { type: 'selection' }>,
    context: InteractionContext,
    effects: ActionEffects,
    deduplicated: boolean,
  ): void {
    const target = action.target ?? 'default';
    const previous = this.selectionState.get(target);
    let value: unknown;
    try {
      value = action.path ? resolveContextPath(action.path, context) : undefined;
    } catch {
      value = undefined;
    }
    let next: unknown;
    if (action.operation === 'set' || action.operation === 'replace') {
      next = value;
    } else if (action.operation === 'clear') {
      next = null;
    } else if (typeof previous === 'boolean') {
      next = !previous;
    } else if (Array.isArray(previous) && value !== undefined) {
      const exists = previous.some((item) => item === value);
      next = exists ? previous.filter((item) => item !== value) : [...previous, value];
    } else {
      next = previous === undefined ? (value ?? true) : !previous;
    }
    this.selectionState.set(target, next);
    const change: SelectionChange = { operation: action.operation, target, value: next, previous };
    effects.selection = change;
    if (!deduplicated && this.selectionHandler) {
      void Promise.resolve(this.selectionHandler.update(change)).catch(() => undefined);
    }
  }

  private applyInput(
    action: Extract<InteractionAction, { type: 'input' }>,
    context: InteractionContext,
    effects: ActionEffects,
    deduplicated: boolean,
  ): void {
    const target = action.target;
    const previous = this.inputState.get(target);
    let value: unknown;
    try {
      value = action.path ? resolveContextPath(action.path, context) : undefined;
    } catch {
      value = undefined;
    }
    let next: unknown = previous;
    if (action.operation === 'set_value') {
      next = value;
    } else if (action.operation === 'reset') {
      next = undefined;
    }
    this.inputState.set(target, next);
    const change: InputChange = { operation: action.operation, target, value: next, previous };
    effects.input_change = change;
    if (!deduplicated && this.inputHandler) {
      void Promise.resolve(this.inputHandler.apply(change)).catch(() => undefined);
    }
  }

  private applyPresentation(
    action: Extract<InteractionAction, { type: 'presentation' }>,
    effects: ActionEffects,
  ): void {
    const update: PresentationUpdate = {
      operation: action.operation,
      ...(action.target !== undefined ? { target: action.target } : {}),
      ...(action.message !== undefined ? { message: action.message } : {}),
      ...(action.tone !== undefined ? { tone: action.tone } : {}),
    };
    const message = action.message ?? '';
    const tone: FeedbackTone = action.tone ?? 'info';
    switch (action.operation) {
      case 'show_toast':
        this.presentationState.toast = { message, tone, ...(action.target ? { target: action.target } : {}) };
        break;
      case 'show_alert':
        this.presentationState.alert = { message, tone, ...(action.target ? { target: action.target } : {}) };
        break;
      case 'show_dialog':
        this.presentationState.dialog = { message, tone, ...(action.target ? { target: action.target } : {}) };
        break;
      case 'hide_dialog':
        this.presentationState.dialog = null;
        break;
      case 'refresh_view':
        this.presentationState.refreshed.push(action.target ?? 'all');
        break;
      case 'set_visibility':
        if (action.target) {
          this.presentationState.visibility[action.target] = true;
        }
        break;
      default:
        break;
    }
    effects.presentation.push(update);
  }

  async reconcile(
    interactionInput: unknown,
    context: InteractionContext,
  ): Promise<InteractionExecutionResult> {
    const parsed = parseInteractionDefinition(interactionInput);
    if (!parsed.ok || !parsed.interaction) {
      return {
        interaction_id:
          isPlainRecord(interactionInput) && typeof interactionInput['interaction_id'] === 'string'
            ? interactionInput['interaction_id']
            : '',
        status: 'invalid',
        error_code: 'INVALID_INTERACTION',
        message: 'Interaction Definition 校验失败，无法确认结果',
        diagnostics: parsed.diagnostics,
      };
    }
    const definition = parsed.interaction;
    let prepared: PreparedInvocation;
    try {
      prepared = this.prepare(definition, context);
    } catch (error) {
      const diagnostic = this.toDiagnostic(error, '/input_mapping');
      return {
        interaction_id: definition.interaction_id,
        status: 'invalid',
        error_code: diagnostic.code,
        message: diagnostic.message,
        diagnostics: [diagnostic],
      };
    }
    const fingerprint = prepared.fingerprint;
    if (!fingerprint) {
      return {
        interaction_id: definition.interaction_id,
        status: 'invalid',
        error_code: 'NO_COMMAND_BINDING',
        message: '该交互不包含可确认的 Operation 命令',
        diagnostics: [
          createInteractionDiagnostic('NO_COMMAND_BINDING', '该交互不包含可确认的 Operation 命令', '/action'),
        ],
      };
    }
    const record = this.records.get(fingerprint);
    if (!record) {
      return {
        interaction_id: definition.interaction_id,
        status: 'outcome_unknown',
        error_code: 'RECONCILE_RECORD_NOT_FOUND',
        message: '未找到可确认的执行记录',
        reconcile_available: false,
      };
    }
    if (!this.statusChecker) {
      return {
        interaction_id: definition.interaction_id,
        status: 'outcome_unknown',
        error_code: 'RECONCILE_UNAVAILABLE',
        message: '未配置结果确认通道，无法确认执行结果',
        correlation_id: record.correlation_id,
        idempotency_key: record.idempotency_key,
        reconcile_available: false,
      };
    }
    const request: ReconcileRequest = {
      interaction_id: definition.interaction_id,
      operation_id: record.operation_id,
      ...(record.operation_version !== undefined ? { operation_version: record.operation_version } : {}),
      idempotency_key: record.idempotency_key,
      ...(record.correlation_id ? { correlation_id: record.correlation_id } : {}),
      ...(record.execution_id ? { execution_id: record.execution_id } : {}),
      context,
    };
    let checked: ReconcileResult | OperationExecutionOutcome;
    try {
      checked = await this.statusChecker(request);
    } catch (error) {
      const diagnostic = this.toDiagnostic(error, '/reconcile');
      return {
        interaction_id: definition.interaction_id,
        status: 'outcome_unknown',
        error_code: 'RECONCILE_FAILED',
        message: '结果确认失败，执行结果仍待确认',
        correlation_id: record.correlation_id,
        idempotency_key: record.idempotency_key,
        reconcile_available: true,
        diagnostics: [diagnostic],
      };
    }
    const checkedStatus = checked.status;
    if (checkedStatus === 'NotFound') {
      return {
        interaction_id: definition.interaction_id,
        status: 'outcome_unknown',
        error_code: 'RECONCILE_NOT_FOUND',
        message: checked.message ?? '未找到对应的执行记录，结果仍待确认',
        correlation_id: record.correlation_id,
        idempotency_key: record.idempotency_key,
        reconcile_available: true,
      };
    }
    const outcome: OperationExecutionOutcome = {
      status: checkedStatus,
      operation_id: record.operation_id,
      ...(record.operation_version !== undefined ? { operation_version: record.operation_version } : {}),
      correlation_id:
        ('correlation_id' in checked && typeof checked.correlation_id === 'string' && checked.correlation_id.length > 0
          ? checked.correlation_id
          : record.correlation_id) ?? '',
      idempotency_key: record.idempotency_key,
      ...('execution_id' in checked && typeof checked.execution_id === 'string'
        ? { execution_id: checked.execution_id }
        : record.execution_id
          ? { execution_id: record.execution_id }
          : {}),
      ...('output' in checked && checked.output !== undefined ? { output: checked.output } : {}),
      ...('error' in checked && checked.error ? { error: checked.error } : {}),
      ...('idempotency_replayed' in checked && typeof checked.idempotency_replayed === 'boolean'
        ? { idempotency_replayed: checked.idempotency_replayed }
        : {}),
    };
    const effects: ActionEffects = { presentation: [], refresh_bindings: [], close_dialog: false };
    const result = await this.applyResultHandling(definition, outcome, context, prepared, effects, {});
    if (outcome.status === 'Succeeded') {
      if (this.retainAfterSuccess) {
        this.finalCache.set(fingerprint, result);
      } else {
        this.finalCache.delete(fingerprint);
        this.idempotencyKeys.delete(fingerprint);
      }
    } else if (outcome.status === 'OutcomeUnknown' || outcome.status === 'InProgress') {
      this.finalCache.set(fingerprint, result);
    } else {
      this.finalCache.delete(fingerprint);
    }
    this.records.set(fingerprint, {
      ...record,
      correlation_id: outcome.correlation_id || record.correlation_id,
      execution_id: outcome.execution_id ?? record.execution_id,
    });
    return result;
  }
}

export function createInteractionRuntime(options: InteractionRuntimeOptions): InteractionRuntime {
  return new InteractionRuntime(options);
}

export function isInteractionError(error: unknown): error is InteractionError {
  return error instanceof InteractionError;
}
