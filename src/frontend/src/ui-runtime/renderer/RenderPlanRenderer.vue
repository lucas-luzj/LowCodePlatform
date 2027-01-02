<script setup lang="ts">
import { computed, onBeforeUnmount, onErrorCaptured, onMounted, provide, reactive, ref, watch } from 'vue';
import type { ConditionRef, Diagnostic, RenderPlan } from '../../shared/contracts';
import { createRuntimeDiagnostic, RENDERER_DIAGNOSTICS_KEY } from './diagnostics';
import type { RendererDiagnosticsReporter } from './diagnostics';
import LayoutNodeRenderer from './LayoutNodeRenderer.vue';
import { createPageContext, PAGE_CONTEXT_KEY } from './page-context';
import type { PageContext, PageContextDepartment, PageContextUser } from './page-context';
import { parseRenderPlan } from './parse-plan';
import type { ComponentEventPayload } from './types';

const props = defineProps<{
  plan: unknown;
  route_params?: Record<string, string>;
  user?: PageContextUser | null;
  department?: PageContextDepartment | null;
  page_context?: PageContext;
  conditionEvaluator?: (condition: ConditionRef) => boolean;
}>();

const emit = defineEmits<{
  ready: [plan: RenderPlan];
  error: [diagnostics: Diagnostic[]];
  diagnostic: [diagnostic: Diagnostic];
  lifecycle: [phase: 'mounted' | 'unmounted' | 'error' | 'ready'];
  'component-event': [payload: ComponentEventPayload];
}>();

const parsed = computed(() => parseRenderPlan(props.plan));
const pageError = ref<string | null>(null);
const runtimeDiagnostics = ref<Diagnostic[]>([]);

const contextHolder = reactive<PageContext>({
  page_id: 'pending',
  revision: 1,
  route_params: {},
  params: {},
  user: null,
  department: null,
});

function buildContext(plan: RenderPlan): PageContext {
  return createPageContext({
    page_id: plan.page_id,
    revision: plan.revision,
    route_params: props.route_params,
    user: props.user ?? null,
    department: props.department ?? null,
  });
}

function syncContext(): void {
  if (props.page_context) {
    Object.assign(contextHolder, props.page_context);
    return;
  }
  const current = parsed.value.plan;
  if (current) {
    Object.assign(contextHolder, buildContext(current));
  }
}

syncContext();
provide(PAGE_CONTEXT_KEY, contextHolder as PageContext);

function reportDiagnostic(diagnostic: Diagnostic): void {
  runtimeDiagnostics.value = [...runtimeDiagnostics.value, diagnostic];
  emit('diagnostic', diagnostic);
  if (diagnostic.severity === 'error') {
    emit('error', [diagnostic]);
  }
}

const reporter: RendererDiagnosticsReporter = { report: reportDiagnostic };
provide(RENDERER_DIAGNOSTICS_KEY, reporter);

function announceParsed(): void {
  const result = parsed.value;
  if (result.valid && result.plan) {
    emit('ready', result.plan);
    emit('lifecycle', 'ready');
    return;
  }
  emit('error', result.diagnostics);
  emit('lifecycle', 'error');
}

onMounted(() => {
  emit('lifecycle', 'mounted');
  announceParsed();
});

onBeforeUnmount(() => {
  emit('lifecycle', 'unmounted');
});

watch(parsed, () => {
  pageError.value = null;
  syncContext();
  announceParsed();
});

onErrorCaptured((error) => {
  const message = error instanceof Error ? error.message : String(error);
  pageError.value = message;
  const diagnostic = createRuntimeDiagnostic(
    'PAGE_RENDER_ERROR',
    `页面渲染异常：${message}`,
    '/root_layout',
  );
  reportDiagnostic(diagnostic);
  emit('lifecycle', 'error');
  return false;
});

defineExpose({
  getDiagnostics: (): Diagnostic[] => [...runtimeDiagnostics.value],
  getParsedPlan: () => parsed.value,
  getPageContext: (): PageContext => contextHolder as PageContext,
});
</script>

<template>
  <div class="f9-renderer" :data-page-id="parsed.plan?.page_id ?? 'invalid'">
    <div
      v-if="!parsed.valid"
      class="f9-renderer__invalid"
      role="alert"
      data-error-code="INVALID_RENDER_PLAN"
    >
      <h2 class="f9-renderer__heading">无法渲染页面：Render Plan 未通过校验</h2>
      <ul class="f9-renderer__diagnostics">
        <li
          v-for="(diagnostic, index) in parsed.diagnostics"
          :key="`${diagnostic.code}-${index}`"
        >
          <code>{{ diagnostic.code }}</code>
          <span>{{ diagnostic.message }}</span>
          <span v-if="diagnostic.path" class="f9-renderer__path">{{ diagnostic.path }}</span>
        </li>
      </ul>
    </div>

    <div
      v-else-if="pageError"
      class="f9-renderer__page-error"
      role="alert"
      data-error-code="PAGE_RENDER_ERROR"
    >
      <h2 class="f9-renderer__heading">页面渲染异常</h2>
      <p>{{ pageError }}</p>
    </div>

    <template v-else>
      <header v-if="parsed.plan?.page_title" class="f9-renderer__header">
        <h1 class="f9-renderer__title">{{ parsed.plan.page_title }}</h1>
      </header>
      <LayoutNodeRenderer
        v-if="parsed.plan"
        :node="parsed.plan.root_layout"
        :condition-evaluator="props.conditionEvaluator"
        :display-rules="parsed.plan.display_rules ?? []"
        @component-event="emit('component-event', $event)"
      />
    </template>
  </div>
</template>

<style scoped>
.f9-renderer {
  font-family: var(--f9-font-base);
  color: var(--f9-color-text-primary);
}

.f9-renderer__header {
  margin-bottom: var(--f9-space-md);
}

.f9-renderer__title {
  margin: 0;
  font-size: var(--f9-font-size-xl);
}

.f9-renderer__invalid,
.f9-renderer__page-error {
  padding: var(--f9-space-lg);
  border: 1px solid var(--f9-color-danger);
  border-radius: var(--f9-radius-md);
  background: #fef2f2;
  color: #991b1b;
}

.f9-renderer__heading {
  margin: 0 0 var(--f9-space-sm);
  font-size: var(--f9-font-size-lg);
}

.f9-renderer__diagnostics {
  margin: 0;
  padding-left: var(--f9-space-lg);
  display: flex;
  flex-direction: column;
  gap: var(--f9-space-xs);
  font-size: var(--f9-font-size-sm);
}

.f9-renderer__path {
  margin-left: var(--f9-space-xs);
  font-family: var(--f9-font-mono);
  opacity: 0.8;
}
</style>
