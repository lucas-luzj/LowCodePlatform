<script setup lang="ts">
import { computed, onMounted, watch } from 'vue';
import type { Component } from 'vue';
import type { ComponentReference, Diagnostic } from '../../shared/contracts';
import { SUPPORTED_RUNTIME_ABI } from '../../shared/contracts';
import { resolveComponent, validateProps } from '../component-registry';
import ComponentErrorBoundary from './ComponentErrorBoundary.vue';
import { createRuntimeDiagnostic, injectDiagnosticsReporter } from './diagnostics';
import type { ComponentErrorEventPayload, ComponentEventPayload } from './types';

const props = defineProps<{
  node_id?: string;
  componentRef: ComponentReference;
}>();

const emit = defineEmits<{
  'component-event': [payload: ComponentEventPayload];
  error: [payload: Diagnostic];
}>();

const reporter = injectDiagnosticsReporter();

const resolution = computed(() =>
  resolveComponent(
    props.componentRef.component_id,
    props.componentRef.version,
    SUPPORTED_RUNTIME_ABI,
  ),
);

const propsValidation = computed(() => {
  if (!resolution.value.ok) {
    return null;
  }
  return validateProps(
    props.componentRef.props ?? {},
    resolution.value.entry.manifest.props_schema,
    `/props/${props.componentRef.component_id}`,
  );
});

const issues = computed<Diagnostic[]>(() => {
  if (!resolution.value.ok) {
    return resolution.value.diagnostics;
  }
  const validation = propsValidation.value;
  if (validation && !validation.valid) {
    return validation.diagnostics;
  }
  return [];
});

const resolvedComponent = computed<Component | null>(() => {
  if (!resolution.value.ok) {
    return null;
  }
  const validation = propsValidation.value;
  if (validation && !validation.valid) {
    return null;
  }
  return resolution.value.entry.component;
});

const validProps = computed<Record<string, unknown>>(
  () => (props.componentRef.props ?? {}) as Record<string, unknown>,
);

function reportIssues(): void {
  for (const diagnostic of issues.value) {
    emit('error', diagnostic);
    reporter?.report(diagnostic);
  }
}

watch(issues, () => {
  reportIssues();
});

onMounted(() => {
  reportIssues();
});

function forward(event: string, payload: unknown): void {
  emit('component-event', {
    event,
    payload,
    component_id: props.componentRef.component_id,
    ...(props.node_id ? { node_id: props.node_id } : {}),
  });
}

const listeners: Record<string, (payload: unknown) => void> = {
  click: (payload) => forward('click', payload),
  input: (payload) => forward('input', payload),
  change: (payload) => forward('change', payload),
  'update:value': (payload) => forward('update:value', payload),
  'update:checked': (payload) => forward('update:checked', payload),
  'update:active': (payload) => forward('update:active', payload),
  'update:open': (payload) => forward('update:open', payload),
  action: (payload) => forward('action', payload),
  close: (payload) => forward('close', payload),
  retry: (payload) => forward('retry', payload),
  'row-action': (payload) => forward('row-action', payload),
  submit: (payload) => forward('submit', payload),
  'page-change': (payload) => forward('page-change', payload),
  'row-click': (payload) => forward('row-click', payload),
  prev: (payload) => forward('prev', payload),
  next: (payload) => forward('next', payload),
  select: (payload) => forward('select', payload),
  blur: (payload) => forward('blur', payload),
  focus: (payload) => forward('focus', payload),
};

function onRenderError(payload: ComponentErrorEventPayload): void {
  const diagnostic = createRuntimeDiagnostic(
    'COMPONENT_RENDER_ERROR',
    `组件 ${payload.component_id} 渲染异常：${payload.message}`,
    payload.node_id ? `/root_layout/${payload.node_id}` : `/component/${payload.component_id}`,
    { relatedRef: `${payload.component_id}${payload.node_id ? `@${payload.node_id}` : ''}` },
  );
  emit('error', diagnostic);
  reporter?.report(diagnostic);
}
</script>

<template>
  <div
    v-if="!resolvedComponent"
    class="f9-component-placeholder"
    role="alert"
    :data-error-code="issues[0]?.code ?? 'UNKNOWN_COMPONENT'"
    :data-component-id="componentRef.component_id"
  >
    <strong>组件不可用：{{ componentRef.component_id }}@{{ componentRef.version }}</strong>
    <ul class="f9-component-placeholder__list">
      <li
        v-for="(diagnostic, index) in issues"
        :key="`${diagnostic.code}-${index}`"
        class="f9-component-placeholder__item"
      >
        <code>{{ diagnostic.code }}</code>
        <span>{{ diagnostic.message }}</span>
      </li>
    </ul>
  </div>
  <ComponentErrorBoundary
    v-else
    :component_id="componentRef.component_id"
    :node_id="node_id"
    @error="onRenderError"
  >
    <component :is="resolvedComponent" v-bind="validProps" v-on="listeners">
      <template #default>
        <slot name="children" />
      </template>
    </component>
  </ComponentErrorBoundary>
</template>

<style scoped>
.f9-component-placeholder {
  padding: var(--f9-space-md);
  border: 1px dashed var(--f9-color-danger);
  border-radius: var(--f9-radius-md);
  background: #fef2f2;
  color: #991b1b;
  font-family: var(--f9-font-base);
  font-size: var(--f9-font-size-sm);
}

.f9-component-placeholder__list {
  margin: var(--f9-space-xs) 0 0;
  padding-left: var(--f9-space-lg);
}

.f9-component-placeholder__item {
  display: flex;
  gap: var(--f9-space-xs);
  flex-wrap: wrap;
}
</style>
