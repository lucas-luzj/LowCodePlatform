<script setup lang="ts">
import { computed, onMounted, ref, watch } from 'vue';
import type { Diagnostic, InteractionDefinition, LayoutNode, RenderPlan, ResolvedBinding, UiDefinition } from '../../shared/contracts';
import { ApiError, UiDefinitionApiClient } from '../../shared/api-client';
import type { ApiClient } from '../../shared/api-client';
import type { BqmQueryRequest, DataAdapterError, ListRecord } from '../data-adapters';
import {
  BqmQueryAdapter,
  DataAdapterError as DataAdapterErrorClass,
  HttpListDataSource,
  RecordApiAdapter,
  RecordFormDataSource,
} from '../data-adapters';
import type { FormDataSource, ListDataSource } from '../data-adapters';
import DetailView from '../detail/DetailView.vue';
import { HttpDetailDataSource } from '../detail';
import type { DetailDataSource } from '../detail';
import FormRenderer from '../form/FormRenderer.vue';
import type { FormSubmitPayload, FormSubmitResult } from '../form';
import { evaluateCondition } from '../interaction-runtime/condition';
import { OperationApiAdapter } from '../interaction-runtime/operation-adapter';
import { InteractionRuntime } from '../interaction-runtime/runtime';
import type {
  ConditionRef,
  InteractionContext,
  InteractionExecutionResult,
  InteractionStatusChecker,
  ResolvedNavigationRequest,
} from '../interaction-runtime/types';
import ListRenderer from '../list/ListRenderer.vue';
import type { ListRowActionDefinition } from '../list';
import type { ComponentEventPayload } from '../renderer';
import RenderPlanRenderer from '../renderer/RenderPlanRenderer.vue';
import { resolveResponsivePlanDetailed, resolveViewportInfo } from '../responsive';
import { applyBindingDataToPlan } from './bindings';
import { resolveRowActionDispatch } from './component-event-dispatch';
import { compileRuntimePlan } from './compile';
import { adaptPageDataViews, dataViewKindLabel } from './data-view-adapters';
import type { AdaptedDataView } from './data-view-adapters';
import type {
  BindingLoadState,
  RuntimeCompileResult,
  RuntimePageDataSources,
  RuntimePagePrincipal,
  RuntimePageStatus,
  RuntimeViewport,
  RuntimeViewportInfo,
} from './types';

const props = withDefaults(
  defineProps<{
    appCode: string;
    pageId: string;
    apiClient?: ApiClient | null;
    uiDefinitionApiClient?: UiDefinitionApiClient | null;
    viewport?: RuntimeViewport;
    principal?: RuntimePagePrincipal | null;
    context?: InteractionContext | null;
    dataSources?: RuntimePageDataSources | null;
    statusChecker?: InteractionStatusChecker;
    conditionResolver?: (condition: ConditionRef, context: InteractionContext) => boolean;
    routeParams?: Record<string, string>;
    allowedPageIds?: string[];
    allowedRoutePaths?: string[];
  }>(),
  { viewport: 'pc' },
);

const emit = defineEmits<{
  loaded: [payload: { pageId: string; revision: number }];
  'interaction-result': [result: InteractionExecutionResult];
  navigate: [request: ResolvedNavigationRequest];
  refresh: [];
  diagnostic: [diagnostic: Diagnostic];
  error: [payload: { code: string; message: string }];
}>();

type FetchState = 'idle' | 'loading' | 'ready' | 'unsaved' | 'error' | 'unauthorized' | 'forbidden';

interface LoadErrorInfo {
  code: string;
  message: string;
  correlationId: string;
  status: number;
}

const pageId = computed(() => props.pageId);
const definition = ref<UiDefinition | null>(null);
const revision = ref(0);
const fetchState = ref<FetchState>('idle');
const loadError = ref<LoadErrorInfo | null>(null);
const loadDiagnostics = ref<Diagnostic[]>([]);
const runtimeDiagnostics = ref<Diagnostic[]>([]);
const bindingStates = ref<Record<string, BindingLoadState>>({});
const feedbackMap = ref<Record<string, InteractionExecutionResult>>({});
const busy = new Set<string>();

let loadToken = 0;
let runtime: InteractionRuntime | null = null;

function isRecord(value: unknown): value is Record<string, unknown> {
  return typeof value === 'object' && value !== null && !Array.isArray(value);
}

function resolveUiClient(): UiDefinitionApiClient | null {
  if (props.uiDefinitionApiClient) {
    return props.uiDefinitionApiClient;
  }
  if (props.apiClient) {
    return new UiDefinitionApiClient(props.apiClient);
  }
  return null;
}

const compiled = computed<RuntimeCompileResult | null>(() => {
  if (!definition.value) {
    return null;
  }
  return compileRuntimePlan(definition.value, { revision: revision.value });
});

const dataViewAdaptation = computed(() =>
  adaptPageDataViews(definition.value, {
    ...(props.routeParams ? { routeParams: props.routeParams } : {}),
    contextRecord: isRecord(props.context?.record) ? props.context?.record ?? null : null,
  }),
);

const adaptedDataViews = computed<AdaptedDataView[]>(() => dataViewAdaptation.value.views);

const dataViewOrphanDiagnostics = computed<Diagnostic[]>(() => dataViewAdaptation.value.diagnostics);

const dataViewAllDiagnostics = computed<Diagnostic[]>(() => [
  ...adaptedDataViews.value.flatMap((view) => view.diagnostics),
  ...dataViewOrphanDiagnostics.value,
]);

const activeViewId = computed<string | null>(() => {
  const views = definition.value?.views;
  return Array.isArray(views) && views[0] ? views[0].view_id : null;
});

const hasActiveDataView = computed(
  () =>
    activeViewId.value !== null &&
    adaptedDataViews.value.some((view) => view.ok && view.view_id === activeViewId.value),
);

const listDataSource = computed<ListDataSource | null>(() => {
  if (props.dataSources?.list) {
    return props.dataSources.list;
  }
  if (props.apiClient) {
    return new HttpListDataSource(
      new BqmQueryAdapter({ client: props.apiClient, applicationCode: props.appCode }),
    );
  }
  return null;
});

const formDataSource = computed<FormDataSource | null>(() => {
  if (props.dataSources?.form) {
    return props.dataSources.form;
  }
  if (props.apiClient) {
    return new RecordFormDataSource(
      new RecordApiAdapter({ client: props.apiClient, applicationCode: props.appCode }),
    );
  }
  return null;
});

const detailDataSource = computed<DetailDataSource | null>(() => {
  if (props.dataSources?.detail) {
    return props.dataSources.detail;
  }
  if (props.apiClient) {
    return new HttpDetailDataSource(
      new BqmQueryAdapter({ client: props.apiClient, applicationCode: props.appCode }),
    );
  }
  return null;
});

const contextRecordVersion = computed<number | undefined>(() => {
  const version = props.context?.record?.['version'];
  return typeof version === 'number' && Number.isInteger(version) && version >= 1 ? version : undefined;
});

const pageStatus = computed<RuntimePageStatus>(() => {
  if (fetchState.value !== 'ready') {
    return fetchState.value;
  }
  const result = compiled.value;
  if (!result) {
    return 'empty';
  }
  if (!result.ok) {
    return 'invalid';
  }
  if (result.plan.components.length === 0 && adaptedDataViews.value.length === 0) {
    return 'empty';
  }
  return 'ready';
});

const diagnostics = computed<Diagnostic[]>(() => {
  const result = compiled.value;
  const adapterDiagnostics = dataViewAllDiagnostics.value;
  if (!result) {
    return [...loadDiagnostics.value, ...runtimeDiagnostics.value, ...adapterDiagnostics];
  }
  return [...result.diagnostics, ...runtimeDiagnostics.value, ...adapterDiagnostics];
});

function resolveViewportWidth(input: RuntimeViewport | undefined): number {
  if (input === undefined || input === 'pc') {
    return 1280;
  }
  if (input === 'mobile') {
    return 375;
  }
  if (typeof input === 'number') {
    return Number.isFinite(input) && input > 0 ? input : 1280;
  }
  return Number.isFinite(input.width) && input.width > 0 ? input.width : 1280;
}

const viewportWidth = computed(() => resolveViewportWidth(props.viewport));

const basePlan = computed<RenderPlan | null>(() => {
  const result = compiled.value;
  if (!result || !result.ok) {
    return null;
  }
  return applyBindingDataToPlan(result.plan, bindingStates.value);
});

const responsiveResolution = computed(() => {
  const base = basePlan.value;
  if (!base) {
    return null;
  }
  return resolveResponsivePlanDetailed(base, viewportWidth.value);
});

const plan = computed<RenderPlan | null>(() => responsiveResolution.value?.plan ?? null);

const viewportInfo = computed<RuntimeViewportInfo>(() => {
  const info = responsiveResolution.value?.info ?? resolveViewportInfo(viewportWidth.value);
  return {
    width: info.width,
    ...(info.height !== undefined ? { height: info.height } : {}),
    breakpoint: info.breakpoint,
    device: info.device,
    isMobile: info.isMobile,
    isTablet: info.isTablet,
    isDesktop: info.isDesktop,
  };
});

const viewportMode = computed<'pc' | 'mobile'>(() => (viewportInfo.value.isMobile ? 'mobile' : 'pc'));

const principalUser = computed(() => props.principal?.user ?? null);
const principalDepartment = computed(() => props.principal?.department ?? null);

const designerHref = computed(
  () => `#/designer/${encodeURIComponent(props.appCode)}/${encodeURIComponent(props.pageId)}`,
);

const currentInteractions = computed<InteractionDefinition[]>(() => {
  const result = compiled.value;
  return result && result.ok ? result.plan.interactions : [];
});

const feedbackList = computed(() =>
  Object.values(feedbackMap.value).map((entry) => {
    const definitionItem = currentInteractions.value.find(
      (item) => item.interaction_id === entry.interaction_id,
    );
    return {
      ...entry,
      label: definitionItem?.description ?? entry.interaction_id,
    };
  }),
);

function entryErrorCode(entry: InteractionExecutionResult): string {
  return entry.error_code ?? entry.outcome?.error?.code ?? '';
}

function entryCorrelation(entry: InteractionExecutionResult): string {
  return entry.correlation_id ?? entry.outcome?.correlation_id ?? '';
}

function entryIdempotency(entry: InteractionExecutionResult): string {
  return entry.idempotency_key ?? entry.outcome?.idempotency_key ?? '';
}

function entryMessage(entry: InteractionExecutionResult): string {
  return entry.feedback?.message ?? entry.message ?? '';
}

function currentContext(): InteractionContext {
  const base = props.context ?? {};
  const context: InteractionContext = {
    page: {
      id: props.pageId,
      revision: revision.value,
      app_code: props.appCode,
      ...(definition.value?.title ? { title: definition.value.title } : {}),
    },
    record: base.record ?? {},
    selection: base.selection ?? {},
    form: base.form ?? {},
  };
  const user = props.principal?.user ? { ...props.principal.user } : base.user;
  if (user) {
    context.user = user;
  }
  const department = props.principal?.department ? { ...props.principal.department } : base.department;
  if (department) {
    context.department = department;
  }
  return context;
}

function evaluateNodeCondition(condition: ConditionRef): boolean {
  return evaluateCondition(condition, currentContext(), {
    ...(props.conditionResolver ? { conditionResolver: props.conditionResolver } : {}),
  });
}


async function authorizePageInteract(): Promise<void> {
  const uiClient = resolveUiClient();
  if (!uiClient) {
    throw new Error('未配置 UI Definition API 客户端，无法验证页面交互权限');
  }
  await uiClient.authorizeInteract(props.appCode, props.pageId);
}

function setupRuntime(): void {
  const result = compiled.value;
  if (!result || !result.ok || !props.apiClient) {
    runtime = null;
    return;
  }
  const adapter = new OperationApiAdapter({
    client: props.apiClient,
    applicationCode: props.appCode,
  });
  runtime = new InteractionRuntime({
    adapter,
    navigation: {
      allowed_page_ids: props.allowedPageIds ?? [props.pageId],
      allowed_route_paths: props.allowedRoutePaths ?? [],
      navigate: (request) => {
        emit('navigate', request);
      },
    },
    ...(props.statusChecker ? { statusChecker: props.statusChecker } : {}),
    ...(props.conditionResolver ? { conditionResolver: props.conditionResolver } : {}),
    interactions: result.plan.interactions,
  });
}

function isEmptyBindingData(data: unknown): boolean {
  if (data === null || data === undefined) {
    return true;
  }
  if (Array.isArray(data)) {
    return data.length === 0;
  }
  if (isRecord(data)) {
    if (Array.isArray(data['rows'])) {
      return data['rows'].length === 0;
    }
    if (Array.isArray(data['items'])) {
      return data['items'].length === 0;
    }
  }
  return false;
}

function resolveListBindingRequest(binding: ResolvedBinding): BqmQueryRequest | null {
  const entityParam = binding.parameters?.find(
    (item) => item.name === 'entity_id' && item.source === 'literal',
  );
  if (!entityParam || typeof entityParam.value !== 'string' || entityParam.value.length === 0) {
    return null;
  }
  const request: BqmQueryRequest = { source: { entity_id: entityParam.value } };
  if (binding.query_id) {
    request.query_id = binding.query_id;
  }
  if (binding.query_version !== undefined) {
    request.query_version = binding.query_version;
  }
  if (binding.pagination) {
    request.pagination = {
      mode: binding.pagination.mode,
      page_size: binding.pagination.page_size,
    };
  }
  if (binding.sort) {
    request.sort = binding.sort.map((item) => ({ ...item }));
  }
  return request;
}

async function loadBindings(): Promise<void> {
  const result = compiled.value;
  if (!result || !result.ok) {
    bindingStates.value = {};
    return;
  }
  const adaptedBindingIds = new Set(
    adaptedDataViews.value
      .filter((view) => view.ok && view.binding_id)
      .map((view) => view.binding_id as string),
  );
  const bindings = result.plan.bindings.filter((binding) => !adaptedBindingIds.has(binding.binding_id));
  const sources = props.dataSources;
  const hasLoader = typeof sources?.loadBinding === 'function' || Boolean(sources?.list);
  if (!hasLoader || bindings.length === 0) {
    bindingStates.value = {};
    return;
  }
  const initial: Record<string, BindingLoadState> = {};
  for (const binding of bindings) {
    initial[binding.binding_id] = { binding_id: binding.binding_id, status: 'loading', data: null };
  }
  bindingStates.value = initial;
  const context = currentContext();
  await Promise.all(
    bindings.map(async (binding) => {
      try {
        let data: unknown = null;
        if (sources?.loadBinding) {
          data = await sources.loadBinding(binding, context);
        } else if (sources?.list && binding.kind === 'bqm_query') {
          const request = resolveListBindingRequest(binding);
          if (!request) {
            throw new Error(`绑定 ${binding.binding_id} 缺少 entity_id 参数，无法通过 ListDataSource 加载`);
          }
          data = await sources.list.list(request);
        }
        const status: BindingLoadState['status'] = isEmptyBindingData(data) ? 'empty' : 'success';
        bindingStates.value = {
          ...bindingStates.value,
          [binding.binding_id]: { binding_id: binding.binding_id, status, data },
        };
      } catch (error) {
        const message = error instanceof Error ? error.message : String(error);
        const adapterError = error as DataAdapterError;
        const forbidden =
          error instanceof DataAdapterErrorClass &&
          (adapterError.kind === 'forbidden' || adapterError.kind === 'unauthorized');
        bindingStates.value = {
          ...bindingStates.value,
          [binding.binding_id]: {
            binding_id: binding.binding_id,
            status: forbidden ? 'forbidden' : 'error',
            data: null,
            error: message,
          },
        };
      }
    }),
  );
}

async function load(): Promise<void> {
  const token = ++loadToken;
  fetchState.value = 'loading';
  loadError.value = null;
  loadDiagnostics.value = [];
  runtimeDiagnostics.value = [];
  bindingStates.value = {};
  feedbackMap.value = {};
  runtime = null;
  definition.value = null;
  revision.value = 0;

  const client = resolveUiClient();
  if (!client) {
    fetchState.value = 'error';
    loadError.value = {
      code: 'CLIENT_MISSING',
      message: '未配置 UI Definition API 客户端',
      correlationId: '',
      status: 0,
    };
    return;
  }

  try {
    const record = await client.getRuntime(props.appCode, props.pageId);
    if (token !== loadToken) {
      return;
    }
    revision.value = record.revision;
    definition.value = record.content;
    fetchState.value = 'ready';
    setupRuntime();
    if (compiled.value?.ok && compiled.value.plan.bindings.length > 0) {
      void loadBindings();
    }
    emit('loaded', { pageId: props.pageId, revision: record.revision });
  } catch (error) {
    if (token !== loadToken) {
      return;
    }
    if (error instanceof ApiError) {
      loadError.value = {
        code: error.code,
        message: error.message,
        correlationId: error.correlationId,
        status: error.status,
      };
      if (error.status === 404 || error.code === 'UI_DEFINITION_NOT_FOUND') {
        fetchState.value = 'unsaved';
      } else if (error.status === 401) {
        fetchState.value = 'unauthorized';
      } else if (error.status === 403) {
        fetchState.value = 'forbidden';
      } else {
        fetchState.value = 'error';
      }
      emit('error', { code: error.code, message: error.message });
    } else {
      const message = error instanceof Error ? error.message : String(error);
      loadError.value = { code: 'LOAD_FAILED', message, correlationId: '', status: 0 };
      fetchState.value = 'error';
      emit('error', { code: 'LOAD_FAILED', message });
    }
  }
}

function refresh(): Promise<void> {
  return load();
}

function findNode(node: LayoutNode, nodeId: string): LayoutNode | undefined {
  if (node.id === nodeId) {
    return node;
  }
  const children = node.type === 'component' ? node.component.children ?? [] : node.children;
  for (const child of children) {
    const found = findNode(child, nodeId);
    if (found) {
      return found;
    }
  }
  return undefined;
}

function interactionIdForNode(nodeId: string | undefined): string | undefined {
  if (!nodeId || !plan.value) {
    return undefined;
  }
  const node = findNode(plan.value.root_layout, nodeId);
  if (node && node.type === 'component') {
    const value = node.component.props?.['interaction_id'];
    return typeof value === 'string' ? value : undefined;
  }
  return undefined;
}

function matchClickInteractions(payload: ComponentEventPayload): InteractionDefinition[] {
  if (payload.event !== 'click') {
    return [];
  }
  const resolvedId = interactionIdForNode(payload.node_id);
  return currentInteractions.value.filter((interaction) => {
    if (interaction.trigger?.type !== 'click') {
      return false;
    }
    if (payload.node_id && interaction.trigger.source_node_id === payload.node_id) {
      return true;
    }
    return resolvedId !== undefined && interaction.interaction_id === resolvedId;
  });
}

function matchSubmitInteraction(payload: ComponentEventPayload): InteractionDefinition | null {
  if (payload.event !== 'submit') {
    return null;
  }
  const candidates = currentInteractions.value.filter((interaction) => {
    if (interaction.trigger?.type !== 'submit') return false;
    return !interaction.trigger.source_node_id || interaction.trigger.source_node_id === payload.node_id;
  });
  return candidates.length === 1 ? candidates[0] : null;
}

async function invokeInteraction(
  interaction: InteractionDefinition,
  contextOverride?: InteractionContext,
  triggerType: 'click' | 'row_action' | 'submit' = 'click',
): Promise<void> {
  const id = interaction.interaction_id;
  if (busy.has(id)) {
    return;
  }
  const instance = runtime;
  if (!instance) {
    const message = '未配置 Operation API 客户端，无法执行操作';
    const result: InteractionExecutionResult = {
      interaction_id: id,
      status: 'failed',
      error_code: 'OPERATION_CLIENT_MISSING',
      message,
      feedback: {
        kind: 'error',
        tone: 'error',
        message,
        error_code: 'OPERATION_CLIENT_MISSING',
      },
    };
    feedbackMap.value = { ...feedbackMap.value, [id]: result };
    emit('interaction-result', result);
    return;
  }
  busy.add(id);
  feedbackMap.value = {
    ...feedbackMap.value,
    [id]: {
      interaction_id: id,
      status: 'in_progress',
      message: '执行中…',
      feedback: { kind: 'info', tone: 'info', message: '执行中…' },
    },
  };
  try {
    // Page.read does not grant page.interact. Re-check the dedicated page action for every
    // click, row action and submit before contacting the Operation runtime.
    await authorizePageInteract();

    const result = await instance.invoke(interaction, contextOverride ?? currentContext(), {
      trigger_type: triggerType,
    });
    feedbackMap.value = { ...feedbackMap.value, [id]: result };
    emit('interaction-result', result);
    if (result.status === 'succeeded' && result.refresh_bindings && result.refresh_bindings.length > 0) {
      emit('refresh');
      void loadBindings();
    }
  } catch (error) {
    const message = error instanceof Error ? error.message : String(error);
    const result: InteractionExecutionResult = {
      interaction_id: id,
      status: 'failed',
      error_code: error instanceof ApiError ? error.code : 'INTERACTION_EXCEPTION',
      message,
    };
    feedbackMap.value = { ...feedbackMap.value, [id]: result };
    emit('interaction-result', result);
  } finally {
    busy.delete(id);
  }
}

function onComponentEvent(payload: ComponentEventPayload): void {
  const rowAction = resolveRowActionDispatch(payload, currentInteractions.value, currentContext());
  if (rowAction) {
    for (const interaction of rowAction.interactions) {
      void invokeInteraction(interaction, rowAction.context, 'row_action');
    }
    return;
  }

  if (payload.event === 'submit') {
    const interaction = matchSubmitInteraction(payload);
    const submitPayload = isRecord(payload.payload) ? payload.payload : {};
    const values = isRecord(submitPayload['values']) ? submitPayload['values'] : null;
    if (!interaction || !values) {
      onRenderDiagnostic({
        severity: 'error',
        code: 'FORM_SUBMIT_INTERACTION_UNRESOLVED',
        message: '表单提交必须唯一匹配一个声明式 submit Interaction，且携带对象形式的 values。',
        path: payload.node_id ? `/root_layout/${payload.node_id}` : '/interactions',
        source: 'runtime',
      });
      return;
    }
    const baseContext = currentContext();
    const submittedRecord = isRecord(submitPayload['record']) ? submitPayload['record'] : {};
    const context: InteractionContext = {
      ...baseContext,
      form: values,
      record: { ...(isRecord(baseContext.record) ? baseContext.record : {}), ...submittedRecord },
    };
    const interactionWithFormValues = withFormInputMapping(interaction, values, context);
    void invokeInteraction(interactionWithFormValues, context, 'submit');
    return;
  }

  for (const interaction of matchClickInteractions(payload)) {
    void invokeInteraction(interaction);
  }
}

async function reconcileInteraction(interactionId: string): Promise<void> {
  const instance = runtime;
  const interaction = currentInteractions.value.find(
    (item) => item.interaction_id === interactionId,
  );
  if (!instance || !interaction) {
    return;
  }
  const result = await instance.reconcile(interaction, currentContext());
  feedbackMap.value = { ...feedbackMap.value, [interactionId]: result };
  emit('interaction-result', result);
}

function onRenderDiagnostic(diagnostic: Diagnostic): void {
  runtimeDiagnostics.value = [...runtimeDiagnostics.value, diagnostic];
  emit('diagnostic', diagnostic);
}

function onRenderError(list: Diagnostic[]): void {
  for (const diagnostic of list) {
    onRenderDiagnostic(diagnostic);
    emit('error', { code: diagnostic.code, message: diagnostic.message });
  }
}

function formInitialValues(view: AdaptedDataView): Record<string, unknown> | undefined {
  const contextForm = isRecord(props.context?.form) ? props.context.form : {};
  const merged: Record<string, unknown> = {
    ...contextForm,
    ...(view.form?.initialValues ?? {}),
  };
  return Object.keys(merged).length > 0 ? merged : undefined;
}

function findSubmitInteraction(view: AdaptedDataView): InteractionDefinition | null {
  const formData = view.form;
  if (!formData) {
    return null;
  }
  const interactions = currentInteractions.value;
  if (formData.submitInteractionId) {
    const explicit = interactions.find(
      (item) => item.interaction_id === formData.submitInteractionId,
    );
    if (explicit) {
      return explicit;
    }
  }
  const submitTriggered = interactions.find((item) => item.trigger?.type === 'submit');
  if (submitTriggered) {
    return submitTriggered;
  }
  if (formData.submitOperation) {
    return {
      interaction_id: `form_submit_${view.view_id}`,
      description: '表单提交',
      trigger: { type: 'submit' },
      action: {
        type: 'command',
        command: {
          operation_id: formData.submitOperation.operation_id,
          operation_version: formData.submitOperation.operation_version,
        },
      },
    };
  }
  return null;
}

function withFormInputMapping(
  interaction: InteractionDefinition,
  data: Record<string, unknown>,
  context: InteractionContext,
): InteractionDefinition {
  const existing = interaction.input_mapping ?? [];
  const mapping = [...existing];
  const targets = new Set(mapping.map((entry) => entry.target));
  for (const key of Object.keys(data)) {
    if (targets.has(key)) {
      continue;
    }
    mapping.push({ target: key, source: 'form_value', path: `form.${key}` });
    targets.add(key);
  }
  if (!targets.has('target_record_id') && typeof context.record?.['id'] === 'string') {
    mapping.push({ target: 'target_record_id', source: 'context', path: 'record.id' });
  }
  if (!targets.has('expected_version') && typeof context.record?.['version'] === 'number') {
    mapping.push({ target: 'expected_version', source: 'context', path: 'record.version' });
  }
  return { ...interaction, input_mapping: mapping };
}

function recordFormFailure(
  interactionId: string,
  code: string,
  message: string,
  correlationId: string,
): void {
  const result: InteractionExecutionResult = {
    interaction_id: interactionId,
    status: 'failed',
    error_code: code,
    message,
    ...(correlationId ? { correlation_id: correlationId } : {}),
    feedback: {
      kind: 'error',
      tone: 'error',
      message,
      error_code: code,
      ...(correlationId ? { correlation_id: correlationId } : {}),
    },
  };
  feedbackMap.value = { ...feedbackMap.value, [interactionId]: result };
  emit('interaction-result', result);
}

function formSubmitError(result: InteractionExecutionResult): DataAdapterError {
  const status = result.outcome?.http_status ?? 0;
  const code =
    result.error_code ?? result.outcome?.error?.code ?? result.feedback?.error_code ?? 'OPERATION_FAILED';
  const message = result.feedback?.message ?? result.message ?? '表单提交失败';
  const correlationId = result.correlation_id ?? result.outcome?.correlation_id ?? '';
  let kind: 'validation' | 'unauthorized' | 'forbidden' | 'conflict' | 'unprocessable' | 'unknown' = 'unknown';
  if (status === 401) {
    kind = 'unauthorized';
  } else if (status === 403) {
    kind = 'forbidden';
  } else if (status === 409) {
    kind = 'conflict';
  } else if (status === 422) {
    kind = 'unprocessable';
  } else if (result.status === 'rejected') {
    kind = 'validation';
  }
  return new DataAdapterErrorClass({
    kind,
    code,
    message,
    status,
    correlationId,
    ...(result.diagnostics ? { diagnostics: result.diagnostics } : {}),
  });
}

function makeFormSubmitHandler(view: AdaptedDataView) {
  return async (payload: FormSubmitPayload): Promise<FormSubmitResult> => {
    const formData = view.form;
    if (!formData) {
      throw new DataAdapterErrorClass({
        kind: 'validation',
        code: 'FORM_VIEW_INVALID',
        message: '表单视图定义无效',
      });
    }
    const baseContext = currentContext();
    const formValues: Record<string, unknown> = { ...(payload.data ?? {}) };
    if (payload.children && Object.keys(payload.children).length > 0) {
      formValues['children'] = payload.children;
    }
    const submitContext: InteractionContext = { ...baseContext, form: formValues };
    const interaction = findSubmitInteraction(view);
    if (!interaction) {
      const message = '表单提交未绑定 Operation 交互，禁止直接写入业务记录';
      recordFormFailure(`form_submit_${view.view_id}`, 'FORM_SUBMIT_UNBOUND', message, '');
      throw new DataAdapterErrorClass({
        kind: 'validation',
        code: 'FORM_SUBMIT_UNBOUND',
        message,
      });
    }
    const instance = runtime;
    if (!instance) {
      const message = '未配置 Operation API 客户端，无法提交表单';
      recordFormFailure(interaction.interaction_id, 'OPERATION_CLIENT_MISSING', message, '');
      throw new DataAdapterErrorClass({
        kind: 'unknown',
        code: 'OPERATION_CLIENT_MISSING',
        message,
      });
    }
    try {
      // Form submission must enforce the same page.interact gate as buttons and row actions.
      await authorizePageInteract();
    } catch (error) {
      const apiError = error instanceof ApiError ? error : null;
      const code = apiError?.code ?? 'PAGE_INTERACT_AUTHORIZATION_FAILED';
      const message = error instanceof Error ? error.message : String(error);
      const correlationId = apiError?.correlationId ?? '';
      const kind = apiError?.status === 401 ? 'unauthorized' : apiError?.status === 403 ? 'forbidden' : 'unknown';
      recordFormFailure(interaction.interaction_id, code, message, correlationId);
      throw new DataAdapterErrorClass({
        kind,
        code,
        message,
        status: apiError?.status ?? 0,
        correlationId,
      });
    }
    const effective = withFormInputMapping(interaction, payload.data ?? {}, baseContext);
    const result = await instance.invoke(effective, submitContext, { trigger_type: 'submit' });
    feedbackMap.value = { ...feedbackMap.value, [effective.interaction_id]: result };
    emit('interaction-result', result);
    if (result.status === 'succeeded') {
      if (result.refresh_bindings && result.refresh_bindings.length > 0) {
        emit('refresh');
        void loadBindings();
      }
      return {};
    }
    throw formSubmitError(result);
  };
}

function onListViewRowAction(
  view: AdaptedDataView,
  payload: { action: ListRowActionDefinition; record: ListRecord },
): void {
  void view;
  const interactionId = payload.action.interaction_id;
  const interactions = currentInteractions.value;
  let interaction: InteractionDefinition | undefined;
  if (interactionId) {
    // An explicit reference is authoritative. If it is stale or invalid, do not
    // silently fall back to a different direct Operation binding.
    interaction = interactions.find((item) => item.interaction_id === interactionId);
  } else if (payload.action.operation) {
    interaction = {
      interaction_id: `row_action_${payload.action.action_id}`,
      trigger: { type: 'row_action' },
      input_mapping: [
        { target: 'target_record_id', source: 'context', path: 'selection.primary.id' },
        { target: 'expected_version', source: 'context', path: 'selection.primary.version' },
      ],
      action: {
        type: 'command',
        command: {
          operation_id: payload.action.operation.operation_id,
          operation_version: payload.action.operation.operation_version,
          target: { entity_id: view.list?.definition.entity_id },
          idempotency: { mode: 'auto', required: true },
        },
      },
    };
  }
  if (!interaction) {
    return;
  }
  const baseContext = currentContext();
  const selectionContext: InteractionContext = {
    ...baseContext,
    selection: {
      primary: {
        id: payload.record.id,
        version: payload.record.version,
        ...payload.record.data,
      },
    },
  };
  void invokeInteraction(interaction, selectionContext, 'row_action');
}

watch(
  () => [props.appCode, props.pageId],
  () => {
    void load();
  },
);

onMounted(() => {
  void load();
});

defineExpose({
  pageId,
  revision,
  viewport: viewportInfo,
  plan,
  status: pageStatus,
  diagnostics,
  load,
  refresh,
  getPageId: () => props.pageId,
  getRevision: () => revision.value,
  getStatus: () => pageStatus.value,
  getViewport: () => viewportInfo.value,
  getPlan: () => plan.value,
  getDefinition: () => definition.value,
  getDiagnostics: () => diagnostics.value,
  getBindingStates: () => Object.values(bindingStates.value),
  getInteractionContext: () => currentContext(),
  getFeedback: () => Object.values(feedbackMap.value),
});
</script>

<template>
  <section
    class="f9-page-host"
    data-testid="runtime-page-host"
    :data-page-id="pageId"
    :data-state="pageStatus"
    :data-viewport="viewportMode"
    :data-breakpoint="viewportInfo.breakpoint"
    :data-device="viewportInfo.device"
    :data-viewport-width="viewportInfo.width"
  >
    <div
      v-if="pageStatus === 'loading' || pageStatus === 'idle'"
      class="f9-page-host__state"
      data-state-panel="loading"
      role="status"
      aria-live="polite"
    >
      正在加载页面定义…
    </div>

    <div
      v-else-if="pageStatus === 'unauthorized'"
      class="f9-page-host__state f9-page-host__state--error"
      data-state-panel="unauthorized"
      role="alert"
      :data-error-code="loadError?.code ?? 'AUTH_UNAUTHORIZED'"
    >
      <h2>未认证或登录已失效（401）</h2>
      <p>{{ loadError?.message ?? '请重新登录后再访问该页面。' }}</p>
      <p v-if="loadError?.code" class="f9-page-host__meta">错误码：<code>{{ loadError.code }}</code></p>
      <p v-if="loadError?.correlationId" class="f9-page-host__meta">
        追踪标识：{{ loadError.correlationId }}
      </p>
      <button type="button" data-action="retry" @click="load">重试</button>
    </div>

    <div
      v-else-if="pageStatus === 'forbidden'"
      class="f9-page-host__state f9-page-host__state--error"
      data-state-panel="forbidden"
      role="alert"
      :data-error-code="loadError?.code ?? 'FORBIDDEN'"
    >
      <h2>无权访问该页面（403）</h2>
      <p>{{ loadError?.message ?? '当前用户没有访问该页面的权限。' }}</p>
      <p v-if="loadError?.code" class="f9-page-host__meta">错误码：<code>{{ loadError.code }}</code></p>
      <p v-if="loadError?.correlationId" class="f9-page-host__meta">
        追踪标识：{{ loadError.correlationId }}
      </p>
      <button type="button" data-action="retry" @click="load">重试</button>
    </div>

    <div
      v-else-if="pageStatus === 'unsaved'"
      class="f9-page-host__state"
      data-state-panel="unsaved"
      role="status"
    >
      <h2>{{ loadError?.code === 'UI_DEFINITION_NOT_PUBLISHED' ? '页面尚未发布' : '页面尚未保存' }}</h2>
      <p v-if="loadError?.code === 'UI_DEFINITION_NOT_PUBLISHED'">
        页面 {{ pageId }} 尚未发布或不存在，请联系管理员发布后再访问。
      </p>
      <p v-else>未找到页面 {{ pageId }} 的已保存 UI Definition，请先在设计器中创建并保存。</p>
      <a :href="designerHref" data-link="designer">前往设计器</a>
    </div>

    <div
      v-else-if="pageStatus === 'error'"
      class="f9-page-host__state f9-page-host__state--error"
      data-state-panel="error"
      role="alert"
      :data-error-code="loadError?.code ?? 'LOAD_FAILED'"
    >
      <h2>页面加载失败</h2>
      <p>{{ loadError?.message ?? '加载 UI Definition 时发生错误。' }}</p>
      <p v-if="loadError?.code" class="f9-page-host__meta">错误码：<code>{{ loadError.code }}</code></p>
      <p v-if="loadError?.correlationId" class="f9-page-host__meta">
        追踪标识：{{ loadError.correlationId }}
      </p>
      <button type="button" data-action="retry" @click="load">重试</button>
    </div>

    <div
      v-else-if="pageStatus === 'invalid'"
      class="f9-page-host__state f9-page-host__state--error"
      data-state-panel="invalid"
      role="alert"
      data-error-code="INVALID_UI_DEFINITION"
    >
      <h2>页面定义无效，无法渲染</h2>
      <ul class="f9-page-host__diagnostics">
        <li
          v-for="(diagnostic, index) in diagnostics"
          :key="`${diagnostic.code}-${index}`"
          :data-diagnostic-code="diagnostic.code"
          :data-diagnostic-severity="diagnostic.severity"
        >
          <code>{{ diagnostic.code }}</code>
          <span>{{ diagnostic.message }}</span>
          <span v-if="diagnostic.path" class="f9-page-host__path">{{ diagnostic.path }}</span>
        </li>
      </ul>
    </div>

    <template v-else>
      <div
        v-if="pageStatus === 'empty'"
        class="f9-page-host__state"
        data-state-panel="empty"
        role="status"
      >
        页面暂无内容
      </div>

      <div
        class="f9-page-host__viewport"
        :class="`f9-page-host__viewport--${viewportMode}`"
        :data-viewport-active="viewportMode"
        :data-viewport-width="viewportInfo.width"
        :data-breakpoint="viewportInfo.breakpoint"
      >
        <RenderPlanRenderer
          v-if="plan && !hasActiveDataView"
          :plan="plan"
          :route_params="props.routeParams"
          :user="principalUser"
          :department="principalDepartment"
          :condition-evaluator="evaluateNodeCondition"
          @component-event="onComponentEvent"
          @diagnostic="onRenderDiagnostic"
          @error="onRenderError"
        />

        <section
          v-if="adaptedDataViews.length > 0"
          class="f9-page-host__data-views"
          data-testid="page-host-data-views"
        >
          <div
            v-for="view in adaptedDataViews"
            :key="`${view.view_id}-${revision}`"
            class="f9-page-host__data-view"
            :data-view-id="view.view_id"
            :data-view-kind="view.kind"
            :data-view-status="view.ok ? 'ready' : 'diagnostic'"
          >
            <template v-if="view.ok && view.kind === 'list' && view.list">
              <ListRenderer
                v-if="listDataSource"
                :definition="view.list.definition"
                :data-source="listDataSource"
                :initial-state="view.list.initialState"
                :viewport-width="viewportInfo.width"
                @row-action="onListViewRowAction(view, $event)"
              />
              <div
                v-else
                class="f9-page-host__state"
                data-testid="data-view-diagnostic"
                data-diagnostic-code="DATA_SOURCE_MISSING"
                :data-view-id="view.view_id"
                role="status"
              >
                未配置列表数据源，无法加载列表数据。
              </div>
            </template>

            <template v-else-if="view.ok && view.kind === 'form' && view.form">
              <FormRenderer
                v-if="formDataSource"
                :definition="view.form.definition"
                :data-source="formDataSource"
                :on-submit="makeFormSubmitHandler(view)"
                :initial-values="formInitialValues(view)"
                :record-id="view.form.recordId"
                :expected-version="contextRecordVersion"
                :mode="view.form.mode"
                :entity-code="view.form.entityCode"
                :auto-load="view.form.mode === 'edit' && Boolean(view.form.recordId)"
              />
              <div
                v-else
                class="f9-page-host__state"
                data-testid="data-view-diagnostic"
                data-diagnostic-code="DATA_SOURCE_MISSING"
                :data-view-id="view.view_id"
                role="status"
              >
                未配置表单数据源，无法加载表单数据。
              </div>
            </template>

            <template v-else-if="view.ok && view.kind === 'detail' && view.detail">
              <DetailView
                v-if="detailDataSource"
                :definition="view.detail.definition"
                :data-source="detailDataSource"
                :record-id="view.detail.recordId"
              />
              <div
                v-else
                class="f9-page-host__state"
                data-testid="data-view-diagnostic"
                data-diagnostic-code="DATA_SOURCE_MISSING"
                :data-view-id="view.view_id"
                role="status"
              >
                未配置详情数据源，无法加载详情数据。
              </div>
            </template>

            <div
              v-else
              class="f9-page-host__state f9-page-host__state--error"
              data-testid="data-view-diagnostic"
              :data-diagnostic-code="view.diagnostics[0]?.code ?? ''"
              :data-view-id="view.view_id"
              :data-view-kind="view.kind"
              role="alert"
            >
              <strong>无法挂载{{ dataViewKindLabel(view.kind) }}视图（{{ view.view_id }}）</strong>
              <ul class="f9-page-host__diagnostics">
                <li
                  v-for="(diagnostic, index) in view.diagnostics"
                  :key="`${diagnostic.code}-${index}`"
                  :data-diagnostic-code="diagnostic.code"
                >
                  <code>{{ diagnostic.code }}</code>
                  <span>{{ diagnostic.message }}</span>
                  <span v-if="diagnostic.path" class="f9-page-host__path">{{ diagnostic.path }}</span>
                </li>
              </ul>
            </div>
          </div>
        </section>

        <div
          v-if="dataViewOrphanDiagnostics.length > 0"
          class="f9-page-host__state"
          data-testid="page-host-data-diagnostics"
          role="status"
        >
          <ul class="f9-page-host__diagnostics">
            <li
              v-for="(diagnostic, index) in dataViewOrphanDiagnostics"
              :key="`${diagnostic.code}-${index}`"
              :data-diagnostic-code="diagnostic.code"
            >
              <code>{{ diagnostic.code }}</code>
              <span>{{ diagnostic.message }}</span>
            </li>
          </ul>
        </div>
      </div>

      <section
        v-if="feedbackList.length > 0"
        class="f9-page-host__feedback"
        data-testid="page-host-feedback"
        aria-label="交互反馈"
      >
        <div
          v-for="entry in feedbackList"
          :key="entry.interaction_id"
          class="f9-page-host__feedback-item"
          data-testid="interaction-feedback"
          :data-interaction-id="entry.interaction_id"
          :data-status="entry.status"
          :data-error-code="entryErrorCode(entry)"
          :data-correlation-id="entryCorrelation(entry)"
          :data-idempotency-key="entryIdempotency(entry)"
          role="status"
        >
          <strong>{{ entry.label }}</strong>
          <p class="f9-page-host__feedback-message">{{ entryMessage(entry) }}</p>
          <p v-if="entryErrorCode(entry)" class="f9-page-host__meta">
            错误码：<code>{{ entryErrorCode(entry) }}</code>
          </p>
          <p v-if="entryCorrelation(entry)" class="f9-page-host__meta">
            追踪标识：{{ entryCorrelation(entry) }}
          </p>
          <p v-if="entryIdempotency(entry)" class="f9-page-host__meta">
            幂等键：<code>{{ entryIdempotency(entry) }}</code>
          </p>
          <button
            v-if="entry.reconcile_available"
            type="button"
            data-action="reconcile"
            @click="reconcileInteraction(entry.interaction_id)"
          >
            确认结果
          </button>
        </div>
      </section>
    </template>
  </section>
</template>

<style scoped>
.f9-page-host {
  display: flex;
  flex-direction: column;
  gap: var(--f9-space-md, 12px);
  font-family: var(--f9-font-base, sans-serif);
  color: var(--f9-color-text-primary, #111827);
}

.f9-page-host__state {
  padding: var(--f9-space-md, 12px);
  border: 1px solid var(--f9-color-border-subtle, #e5e7eb);
  border-radius: var(--f9-radius-md, 8px);
  background: var(--f9-color-bg-surface, #ffffff);
}

.f9-page-host__state--error {
  border-color: var(--f9-color-danger, #dc2626);
  background: #fef2f2;
  color: #991b1b;
}

.f9-page-host__state h2 {
  margin: 0 0 var(--f9-space-xs, 6px);
  font-size: var(--f9-font-size-lg, 16px);
}

.f9-page-host__state p {
  margin: 0 0 var(--f9-space-xs, 6px);
}

.f9-page-host__diagnostics {
  margin: 0;
  padding-left: var(--f9-space-lg, 18px);
  display: flex;
  flex-direction: column;
  gap: 4px;
  font-size: var(--f9-font-size-sm, 13px);
}

.f9-page-host__path {
  margin-left: 6px;
  font-family: var(--f9-font-mono, monospace);
  opacity: 0.8;
}

.f9-page-host__viewport {
  border: 1px solid var(--f9-color-border-subtle, #e5e7eb);
  border-radius: var(--f9-radius-md, 8px);
  padding: var(--f9-space-md, 12px);
  background: var(--f9-color-bg-surface, #ffffff);
  overflow: auto;
  margin: 0 auto;
  width: 100%;
}

.f9-page-host__viewport--pc {
  max-width: 1280px;
}

.f9-page-host__viewport--mobile {
  width: 375px;
  max-width: 100%;
  border-radius: 18px;
  border-width: 2px;
  overflow-x: hidden;
}

.f9-page-host__viewport--mobile :deep(.f9-button),
.f9-page-host__viewport--mobile :deep(button),
.f9-page-host__viewport--mobile :deep([role='button']),
.f9-page-host__viewport--mobile :deep(input),
.f9-page-host__viewport--mobile :deep(select) {
  min-height: var(--f9-touch-target-min, 44px);
}

.f9-page-host__feedback {
  display: flex;
  flex-direction: column;
  gap: var(--f9-space-sm, 8px);
}

.f9-page-host__feedback-item {
  padding: var(--f9-space-sm, 8px) var(--f9-space-md, 12px);
  border: 1px solid var(--f9-color-border-subtle, #d1d5db);
  border-radius: var(--f9-radius-sm, 6px);
  background: var(--f9-color-bg-surface, #ffffff);
}

.f9-page-host__feedback-item[data-status='succeeded'] {
  border-color: #1a7f37;
  background: #e6ffec;
}

.f9-page-host__feedback-item[data-status='rejected'] {
  border-color: #9a6700;
  background: #fff8c5;
}

.f9-page-host__feedback-item[data-status='failed'] {
  border-color: #cf222e;
  background: #ffebe9;
}

.f9-page-host__feedback-item[data-status='outcome_unknown'],
.f9-page-host__feedback-item[data-status='in_progress'] {
  border-color: #9a6700;
  background: #fff8c5;
}

.f9-page-host__feedback-item p {
  margin: 4px 0 0;
}

.f9-page-host__meta {
  color: var(--f9-color-text-secondary, #57606a);
  font-size: var(--f9-font-size-sm, 12px);
}
</style>
