<script setup lang="ts">
import { onErrorCaptured, ref, watch } from 'vue';
import type { ComponentErrorEventPayload } from './types';

const props = defineProps<{
  component_id: string;
  node_id?: string;
}>();

const emit = defineEmits<{ error: [payload: ComponentErrorEventPayload] }>();

const hasError = ref(false);
const errorMessage = ref('');

watch(
  () => [props.component_id, props.node_id],
  () => {
    hasError.value = false;
    errorMessage.value = '';
  },
);

onErrorCaptured((error) => {
  hasError.value = true;
  errorMessage.value = error instanceof Error ? error.message : String(error);
  emit('error', {
    component_id: props.component_id,
    ...(props.node_id ? { node_id: props.node_id } : {}),
    message: errorMessage.value,
  });
  return false;
});
</script>

<template>
  <div
    v-if="hasError"
    class="f9-component-error"
    role="alert"
    data-error-code="COMPONENT_RENDER_ERROR"
  >
    <strong>组件渲染失败：{{ props.component_id }}</strong>
    <span v-if="props.node_id">（节点 {{ props.node_id }}）</span>
    <p class="f9-component-error__message">{{ errorMessage }}</p>
  </div>
  <slot v-else />
</template>

<style scoped>
.f9-component-error {
  padding: var(--f9-space-md);
  border: 1px solid var(--f9-color-danger);
  border-radius: var(--f9-radius-md);
  background: #fef2f2;
  color: #991b1b;
  font-family: var(--f9-font-base);
  font-size: var(--f9-font-size-sm);
}

.f9-component-error__message {
  margin: var(--f9-space-xs) 0 0;
  font-family: var(--f9-font-mono);
  word-break: break-word;
}
</style>
