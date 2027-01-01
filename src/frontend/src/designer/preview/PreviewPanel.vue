<script setup lang="ts">
import { computed, onBeforeUnmount, ref } from 'vue';
import type { ConditionRef, InteractionDefinition, LayoutNode, UiDefinition } from '../../shared/contracts';
import { evaluateCondition } from '../../ui-runtime/interaction-runtime/condition';
import type { InteractionContext } from '../../ui-runtime/interaction-runtime/types';
import type { ResponsiveResolutionInfo } from '../../ui-runtime/responsive';
import { RenderPlanRenderer } from '../../ui-runtime/renderer';
import type { ComponentEventPayload } from '../../ui-runtime/renderer';
import type { DesignerValidationOptions } from '../validation';
import type { DesignerStore } from '../workbench/store';
import { createBlankDocument } from '../workbench/document-utils';
import { createPreviewPlan, resolvePreviewPlan } from './plan';
import type { PreviewMockEntry, PreviewViewport } from './types';

const props = withDefaults(
  defineProps<{
    store?: DesignerStore;
    document?: UiDefinition;
    activeViewId?: string;
    testData?: Record<string, unknown>;
    validationOptions?: DesignerValidationOptions;
    initialViewport?: PreviewViewport;
    viewportWidths?: Partial<Record<PreviewViewport, number>>;
    conditionResolver?: (condition: ConditionRef, context: InteractionContext) => boolean;
    conditionContext?: InteractionContext;
  }>(),
  {},
);

const emit = defineEmits<{
  'simulated-command': [entry: PreviewMockEntry];
  'viewport-change': [viewport: PreviewViewport];
}>();

const version = ref(0);
let unsubscribe: (() => void) | null = null;
if (props.store) {
  unsubscribe = props.store.subscribe(() => {
    version.value += 1;
  });
}
onBeforeUnmount(() => {
  unsubscribe?.();
});

const sourceDocument = computed<UiDefinition>(() => {
  void version.value;
  if (props.store) {
    return props.store.getState().document;
  }
  return props.document ?? createBlankDocument();
});

const resolvedViewId = computed<string | undefined>(() => {
  void version.value;
  if (props.activeViewId) {
    return props.activeViewId;
  }
  if (props.store) {
    return props.store.getState().activeViewId;
  }
  return undefined;
});

const previewResult = computed(() =>
  createPreviewPlan(sourceDocument.value, {
    ...(resolvedViewId.value !== undefined ? { activeViewId: resolvedViewId.value } : {}),
    ...(props.testData ? { testData: props.testData } : {}),
    ...(props.validationOptions ? { resolver: props.validationOptions.resolver } : {}),
  }),
);

const basePlan = computed(() => (previewResult.value.ok ? previewResult.value.plan : null));
const viewport = ref<PreviewViewport>(props.initialViewport ?? 'pc');
const mockLog = ref<PreviewMockEntry[]>([]);

const responsiveResult = computed(() => {
  if (!basePlan.value) {
    return null;
  }
  return resolvePreviewPlan(basePlan.value, viewport.value, {
    ...(props.viewportWidths ? { widths: props.viewportWidths } : {}),
  });
});
const plan = computed(() => responsiveResult.value?.plan ?? null);
const responsiveInfo = computed<ResponsiveResolutionInfo | null>(() => responsiveResult.value?.info ?? null);
const diagnostics = computed(() => previewResult.value.diagnostics);

const previewConditionContext = computed<InteractionContext>(() => ({
  ...props.conditionContext,
  page: {
    ...(props.conditionContext?.page ?? {}),
    id: sourceDocument.value.page_id,
    revision: sourceDocument.value.version,
  },
}));

function evaluatePreviewCondition(condition: ConditionRef): boolean {
  return evaluateCondition(condition, previewConditionContext.value, {
    ...(props.conditionResolver ? { conditionResolver: props.conditionResolver } : {}),
  });
}
const viewportWidth = computed(() => responsiveResult.value?.viewportWidth ?? (viewport.value === 'mobile' ? 375 : 1280));

function setViewport(next: PreviewViewport): void {
  viewport.value = next;
  emit('viewport-change', next);
}

function findNodeInLayout(node: LayoutNode, nodeId: string): LayoutNode | undefined {
  if (node.id === nodeId) {
    return node;
  }
  const children = node.type === 'component' ? node.component.children ?? [] : node.children;
  for (const child of children) {
    const found = findNodeInLayout(child, nodeId);
    if (found) {
      return found;
    }
  }
  return undefined;
}

function resolvedInteractionIdForNode(nodeId: string | undefined): string | undefined {
  if (!nodeId || !plan.value) {
    return undefined;
  }
  const node = findNodeInLayout(plan.value.root_layout, nodeId);
  if (node && node.type === 'component') {
    const interactionId = node.component.props?.['interaction_id'];
    return typeof interactionId === 'string' ? interactionId : undefined;
  }
  return undefined;
}

function findClickInteractions(nodeId: string | undefined): InteractionDefinition[] {
  if (!nodeId) {
    return [];
  }
  const interactions = sourceDocument.value.interactions ?? [];
  const resolvedInteractionId = resolvedInteractionIdForNode(nodeId);
  return interactions.filter((interaction) => {
    if (interaction.trigger?.type !== 'click') {
      return false;
    }
    if (interaction.trigger.source_node_id === nodeId) {
      return true;
    }
    return resolvedInteractionId !== undefined && interaction.interaction_id === resolvedInteractionId;
  });
}

function simulatedFeedbackMessage(interaction: InteractionDefinition): string | undefined {
  const resultHandling = interaction.result_handling;
  if (resultHandling) {
    const branches = [resultHandling.success, resultHandling.rejected, resultHandling.failed, resultHandling.outcome_unknown];
    for (const branch of branches) {
      if (!branch) {
        continue;
      }
      const feedbackMessage =
        branch.feedback?.success?.message ??
        branch.feedback?.warning?.message ??
        branch.feedback?.error?.message ??
        branch.feedback?.loading?.message ??
        branch.message;
      if (typeof feedbackMessage === 'string' && feedbackMessage.length > 0) {
        return feedbackMessage;
      }
    }
  }
  const feedback = interaction.feedback;
  if (feedback) {
    const message = feedback.success?.message ?? feedback.loading?.message ?? feedback.warning?.message ?? feedback.error?.message;
    if (typeof message === 'string' && message.length > 0) {
      return message;
    }
  }
  return undefined;
}

function pushEntry(entry: PreviewMockEntry): void {
  mockLog.value = [...mockLog.value, entry];
  if (entry.kind === 'command') {
    emit('simulated-command', entry);
  }
}

function simulateInteraction(interaction: InteractionDefinition, nodeId: string | undefined): void {
  const action = interaction.action;
  const feedback = simulatedFeedbackMessage(interaction);
  if (action.type === 'command') {
    const operationId = action.command?.operation_id ?? '';
    const operationVersion = action.command?.operation_version;
    const feedbackSuffix = feedback ? `；模拟反馈：${feedback}` : '';
    pushEntry({
      kind: 'command',
      interactionId: interaction.interaction_id,
      status: 'simulated',
      operationId,
      ...(operationVersion !== undefined ? { operationVersion } : {}),
      message: `预览模式：模拟执行 Operation ${operationId}@${operationVersion ?? '?'}（未触发真实业务副作用）${feedbackSuffix}`,
      ...(feedback ? { feedback } : {}),
      ...(nodeId ? { nodeId } : {}),
    });
    return;
  }
  if (action.type === 'navigation') {
    const pageId = action.target?.page_id ?? action.target?.route_path ?? '';
    pushEntry({
      kind: 'navigation',
      interactionId: interaction.interaction_id,
      status: 'simulated',
      pageId,
      message: `预览模式：模拟导航到 ${pageId}`,
      ...(nodeId ? { nodeId } : {}),
    });
    return;
  }
  pushEntry({
    kind: 'action',
    interactionId: interaction.interaction_id,
    status: 'simulated',
    message: `预览模式：模拟执行交互 ${interaction.interaction_id}`,
    ...(feedback ? { feedback } : {}),
    ...(nodeId ? { nodeId } : {}),
  });
}

function onComponentEvent(payload: ComponentEventPayload): void {
  if (payload.event !== 'click') {
    return;
  }
  const matched = findClickInteractions(payload.node_id);
  for (const interaction of matched) {
    simulateInteraction(interaction, payload.node_id);
  }
}

function getMockLog(): PreviewMockEntry[] {
  return [...mockLog.value];
}

function clearMockLog(): void {
  mockLog.value = [];
}

defineExpose({
  getMockLog,
  clearMockLog,
  setViewport,
  getViewport: () => viewport.value,
  getViewportWidth: () => viewportWidth.value,
  getBreakpoint: () => responsiveInfo.value?.breakpoint ?? null,
  getDevice: () => responsiveInfo.value?.device ?? null,
  getResponsiveInfo: () => responsiveInfo.value,
  getBasePlan: () => basePlan.value,
  getPlan: () => plan.value,
  getResolvedPlan: () => plan.value,
  getDiagnostics: () => diagnostics.value,
});
</script>

<template>
  <section
    class="f9-preview"
    data-testid="preview-panel"
    :data-viewport="viewport"
    :data-mock-mode="'true'"
    :data-breakpoint="responsiveInfo?.breakpoint ?? ''"
    :data-device="responsiveInfo?.device ?? ''"
    :data-touch-target-min="responsiveInfo?.touchTargetMin ?? ''"
  >
    <header class="f9-preview__toolbar">
      <strong>预览</strong>
      <div class="f9-preview__viewports" role="group" aria-label="预览视口">
        <button
          type="button"
          class="f9-preview__viewport-button"
          :class="{ 'f9-preview__viewport-button--active': viewport === 'pc' }"
          data-viewport-switch="pc"
          :aria-pressed="viewport === 'pc'"
          @click="setViewport('pc')"
        >
          PC
        </button>
        <button
          type="button"
          class="f9-preview__viewport-button"
          :class="{ 'f9-preview__viewport-button--active': viewport === 'mobile' }"
          data-viewport-switch="mobile"
          :aria-pressed="viewport === 'mobile'"
          @click="setViewport('mobile')"
        >
          手机
        </button>
      </div>
      <span class="f9-preview__badge">模拟模式：不执行真实业务副作用</span>
    </header>

    <div
      class="f9-preview__viewport"
      :class="[`f9-preview__viewport--${viewport}`]"
      :data-viewport-active="viewport"
      :data-preview-width="viewport === 'mobile' ? '375' : '100%'"
      :data-viewport-width="viewportWidth"
      :data-breakpoint="responsiveInfo?.breakpoint ?? ''"
    >
      <div v-if="!plan" class="f9-preview__invalid" role="alert" data-preview-invalid="true">
        <h3>无法预览：文档校验未通过</h3>
        <ul>
          <li
            v-for="(diagnostic, index) in diagnostics"
            :key="`${diagnostic.code}-${index}`"
            :data-diagnostic-code="diagnostic.code"
            :data-diagnostic-level="diagnostic.level"
          >
            <code>{{ diagnostic.code }}</code>
            <span>{{ diagnostic.message }}</span>
            <span v-if="diagnostic.path" class="f9-preview__path">{{ diagnostic.path }}</span>
          </li>
        </ul>
      </div>
      <RenderPlanRenderer
        v-else
        :plan="plan"
        :condition-evaluator="evaluatePreviewCondition"
        @component-event="onComponentEvent"
      />
    </div>

    <div class="f9-preview__log" data-preview-log="true">
      <h4>模拟交互日志</h4>
      <ul v-if="mockLog.length > 0">
        <li
          v-for="(entry, index) in mockLog"
          :key="index"
          :data-simulated-kind="entry.kind"
          :data-simulated-interaction="entry.interactionId"
          :data-simulated-status="entry.status"
          :data-simulated-feedback="entry.feedback ?? ''"
        >
          <code>{{ entry.kind }}</code>
          <span>{{ entry.message }}</span>
        </li>
      </ul>
      <p v-else class="f9-preview__log-empty" data-preview-log-empty="true">暂无模拟交互</p>
    </div>
  </section>
</template>

<style scoped>
.f9-preview {
  display: flex;
  flex-direction: column;
  gap: 8px;
  font-family: var(--f9-font-base, sans-serif);
  font-size: 13px;
}

.f9-preview__toolbar {
  display: flex;
  align-items: center;
  gap: 10px;
  font-size: 12px;
}

.f9-preview__viewports {
  display: inline-flex;
  gap: 4px;
}

.f9-preview__viewport-button {
  padding: 2px 8px;
  border: 1px solid var(--f9-color-border-subtle, #d1d5db);
  border-radius: 4px;
  background: #fff;
  cursor: pointer;
  font-size: 12px;
}

.f9-preview__viewport-button:focus-visible {
  outline: 2px solid var(--f9-color-focus-ring, var(--f9-color-primary, #4f46e5));
  outline-offset: 2px;
}

.f9-preview__viewport-button--active {
  background: var(--f9-color-primary, #4f46e5);
  color: #fff;
  border-color: var(--f9-color-primary, #4f46e5);
}

.f9-preview__badge {
  color: var(--f9-color-text-secondary, #6b7280);
}

.f9-preview__viewport {
  border: 1px solid var(--f9-color-border-subtle, #e5e7eb);
  border-radius: 8px;
  padding: 12px;
  background: #fff;
  overflow: auto;
  margin: 0 auto;
}

.f9-preview__viewport--pc {
  width: 100%;
  max-width: 1280px;
}

.f9-preview__viewport--mobile {
  width: 375px;
  max-width: 100%;
  border-radius: 18px;
  border-width: 2px;
  overflow-x: hidden;
}

.f9-preview__viewport--mobile :deep(.f9-button),
.f9-preview__viewport--mobile :deep(button),
.f9-preview__viewport--mobile :deep([role='button']),
.f9-preview__viewport--mobile :deep(input),
.f9-preview__viewport--mobile :deep(select) {
  min-height: var(--f9-touch-target-min, 44px);
}

.f9-preview__viewport--mobile :deep(button:focus-visible),
.f9-preview__viewport--mobile :deep([tabindex='0']:focus-visible),
.f9-preview__viewport--mobile :deep(input:focus-visible),
.f9-preview__viewport--mobile :deep(select:focus-visible) {
  outline: 2px solid var(--f9-color-focus-ring, var(--f9-color-primary, #4f46e5));
  outline-offset: 2px;
}

.f9-preview__viewport--mobile :deep(.f9-datalist__table-wrap) {
  max-width: 100%;
  overflow-x: auto;
}

.f9-preview__invalid {
  padding: 12px;
  border: 1px solid #fca5a5;
  background: #fef2f2;
  color: #991b1b;
  border-radius: 6px;
}

.f9-preview__invalid h3 {
  margin: 0 0 6px;
  font-size: 14px;
}

.f9-preview__invalid ul {
  margin: 0;
  padding-left: 18px;
  font-size: 12px;
}

.f9-preview__path {
  margin-left: 6px;
  font-family: monospace;
}

.f9-preview__log {
  border-top: 1px solid var(--f9-color-border-subtle, #e5e7eb);
  padding-top: 6px;
  font-size: 12px;
}

.f9-preview__log h4 {
  margin: 0 0 4px;
  font-size: 12px;
}

.f9-preview__log ul {
  margin: 0;
  padding-left: 18px;
  display: flex;
  flex-direction: column;
  gap: 3px;
}

.f9-preview__log-empty {
  margin: 0;
  color: var(--f9-color-text-secondary, #6b7280);
}
</style>
