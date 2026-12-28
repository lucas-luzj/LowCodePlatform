import { computed, getCurrentScope, isRef, onScopeDispose, ref } from 'vue';
import type { ComputedRef, Ref } from 'vue';
import type {
  FeedbackMessage,
  InteractionContext,
  InteractionDefinition,
  InteractionExecutionResult,
  InteractionExecutionStatus,
  InteractionFeedbackState,
  InteractionInvokeOptions,
  PresentationState,
  ResolvedNavigationRequest,
  SelectionChange,
} from './types';
import { parseInteractionDefinition } from './parse';
import type { InteractionRuntime } from './runtime';

export type UseInteractionStatus = InteractionExecutionStatus | 'idle' | 'confirming' | 'loading';

export interface UseInteractionOptions {
  runtime: InteractionRuntime;
  interaction?: unknown;
  interactionId?: string;
  context?: InteractionContext | Ref<InteractionContext> | (() => InteractionContext);
  autoConfirm?: boolean;
  pollIntervalMs?: number | null;
  maxPollAttempts?: number;
}

export interface UseInteractionController {
  status: Ref<UseInteractionStatus>;
  loading: ComputedRef<boolean>;
  result: Ref<InteractionExecutionResult | null>;
  feedback: Ref<InteractionFeedbackState | null>;
  loadingMessage: ComputedRef<string | null>;
  confirmMessage: ComputedRef<FeedbackMessage | null>;
  correlationId: ComputedRef<string | undefined>;
  errorCode: ComputedRef<string | undefined>;
  canReconcile: ComputedRef<boolean>;
  presentation: Ref<PresentationState>;
  lastNavigation: Ref<ResolvedNavigationRequest | null>;
  selection: Ref<SelectionChange | null>;
  trigger: (
    contextOverride?: InteractionContext,
    invokeOptions?: InteractionInvokeOptions,
  ) => Promise<InteractionExecutionResult | null>;
  confirm: () => Promise<InteractionExecutionResult | null>;
  cancel: () => void;
  reconcile: () => Promise<InteractionExecutionResult | null>;
  reset: () => void;
  stopPolling: () => void;
}

function resolveContextValue(
  source: InteractionContext | Ref<InteractionContext> | (() => InteractionContext) | undefined,
  override?: InteractionContext,
): InteractionContext {
  if (override) {
    return override;
  }
  if (!source) {
    return {};
  }
  if (typeof source === 'function') {
    return source();
  }
  if (isRef(source)) {
    return source.value;
  }
  return source;
}

export function useInteraction(options: UseInteractionOptions): UseInteractionController {
  const status = ref<UseInteractionStatus>('idle');
  const result = ref<InteractionExecutionResult | null>(null);
  const feedback = ref<InteractionFeedbackState | null>(null);
  const presentation = ref<PresentationState>(options.runtime.getPresentationState());
  const lastNavigation = ref<ResolvedNavigationRequest | null>(null);
  const selection = ref<SelectionChange | null>(null);

  let pendingContext: InteractionContext | null = null;
  let activeContext: InteractionContext | null = null;
  let pendingInvokeOptions: InteractionInvokeOptions = {};
  let pollTimer: ReturnType<typeof setTimeout> | null = null;
  let pollAttempts = 0;

  function resolveDefinition(): InteractionDefinition | undefined {
    if (options.interactionId !== undefined) {
      return options.runtime.get(options.interactionId);
    }
    if (options.interaction !== undefined) {
      const parsed = parseInteractionDefinition(options.interaction);
      return parsed.ok ? parsed.interaction : undefined;
    }
    return undefined;
  }

  const loading = computed(
    () => status.value === 'loading' || status.value === 'in_progress',
  );
  const loadingMessage = computed(() => {
    const def = resolveDefinition();
    return def?.feedback?.loading?.message ?? null;
  });
  const confirmMessage = computed(() => {
    const def = resolveDefinition();
    return def?.feedback?.confirm ?? null;
  });
  const correlationId = computed(() => result.value?.correlation_id ?? result.value?.outcome?.correlation_id);
  const errorCode = computed(() => result.value?.error_code ?? result.value?.outcome?.error?.code);
  const canReconcile = computed(
    () => result.value?.reconcile_available === true || result.value?.status === 'outcome_unknown',
  );

  function stopPolling(): void {
    if (pollTimer !== null) {
      clearTimeout(pollTimer);
      pollTimer = null;
    }
  }

  function applyResult(next: InteractionExecutionResult): InteractionExecutionResult {
    result.value = next;
    feedback.value = next.feedback ?? null;
    if (next.navigation) {
      lastNavigation.value = next.navigation;
    }
    if (next.selection) {
      selection.value = next.selection;
    }
    presentation.value = options.runtime.getPresentationState();
    switch (next.status) {
      case 'succeeded':
        status.value = 'succeeded';
        break;
      case 'rejected':
        status.value = 'rejected';
        break;
      case 'failed':
        status.value = 'failed';
        break;
      case 'outcome_unknown':
        status.value = 'outcome_unknown';
        break;
      case 'in_progress':
        status.value = 'in_progress';
        break;
      case 'skipped':
        status.value = 'skipped';
        break;
      case 'invalid':
      default:
        status.value = 'invalid';
        break;
    }
    return next;
  }

  function schedulePolling(): void {
    const interval = options.pollIntervalMs ?? null;
    if (interval === null || interval <= 0) {
      return;
    }
    const maxAttempts = options.maxPollAttempts ?? 10;
    stopPolling();
    pollAttempts = 0;
    const tick = (): void => {
      pollTimer = null;
      if (pollAttempts >= maxAttempts) {
        return;
      }
      pollAttempts += 1;
      void reconcileInternal().then((reconciled) => {
        if (!reconciled) {
          return;
        }
        if (reconciled.status === 'in_progress') {
          if (pollAttempts < maxAttempts) {
            pollTimer = setTimeout(tick, interval);
          }
        }
      });
    };
    pollTimer = setTimeout(tick, interval);
  }

  async function executeInvocation(
    context: InteractionContext,
    invokeOptions: InteractionInvokeOptions,
  ): Promise<InteractionExecutionResult> {
    stopPolling();
    activeContext = context;
    status.value = 'loading';
    feedback.value = null;
    const definition = resolveDefinition();
    const target = definition ?? options.interaction;
    if (target === undefined) {
      const invalid: InteractionExecutionResult = {
        interaction_id: options.interactionId ?? '',
        status: 'invalid',
        error_code: 'INTERACTION_NOT_FOUND',
        message: '未找到交互定义',
      };
      return applyResult(invalid);
    }
    const next = await options.runtime.invoke(target, context, invokeOptions);
    applyResult(next);
    if (next.status === 'in_progress') {
      schedulePolling();
    }
    return next;
  }

  async function trigger(
    contextOverride?: InteractionContext,
    invokeOptions: InteractionInvokeOptions = {},
  ): Promise<InteractionExecutionResult | null> {
    const context = resolveContextValue(options.context, contextOverride);
    const definition = resolveDefinition();
    if (definition?.feedback?.confirm && options.autoConfirm !== true) {
      pendingContext = context;
      pendingInvokeOptions = invokeOptions;
      status.value = 'confirming';
      return null;
    }
    return executeInvocation(context, invokeOptions);
  }

  async function confirm(): Promise<InteractionExecutionResult | null> {
    if (status.value !== 'confirming') {
      return null;
    }
    const context = pendingContext ?? resolveContextValue(options.context);
    const invokeOptions = pendingInvokeOptions;
    pendingContext = null;
    pendingInvokeOptions = {};
    return executeInvocation(context, invokeOptions);
  }

  function cancel(): void {
    pendingContext = null;
    pendingInvokeOptions = {};
    stopPolling();
    if (status.value === 'confirming' || status.value === 'loading') {
      status.value = 'idle';
    }
  }

  async function reconcileInternal(): Promise<InteractionExecutionResult | null> {
    const definition = resolveDefinition();
    if (!definition) {
      return null;
    }
    const context = pendingContext ?? activeContext ?? resolveContextValue(options.context);
    const next = await options.runtime.reconcile(definition, context);
    applyResult(next);
    return next;
  }

  async function reconcile(): Promise<InteractionExecutionResult | null> {
    stopPolling();
    return reconcileInternal();
  }

  function reset(): void {
    stopPolling();
    pendingContext = null;
    activeContext = null;
    pendingInvokeOptions = {};
    pollAttempts = 0;
    status.value = 'idle';
    result.value = null;
    feedback.value = null;
    lastNavigation.value = null;
    selection.value = null;
    presentation.value = options.runtime.getPresentationState();
  }

  if (getCurrentScope()) {
    onScopeDispose(() => {
      stopPolling();
    });
  }

  return {
    status,
    loading,
    result,
    feedback,
    loadingMessage,
    confirmMessage,
    correlationId,
    errorCode,
    canReconcile,
    presentation,
    lastNavigation,
    selection,
    trigger,
    confirm,
    cancel,
    reconcile,
    reset,
    stopPolling,
  };
}
