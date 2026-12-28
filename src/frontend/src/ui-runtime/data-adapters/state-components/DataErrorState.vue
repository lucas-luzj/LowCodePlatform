<script setup lang="ts">
import { computed } from 'vue';
import type { DataAdapterError } from '../errors';

const props = withDefaults(
  defineProps<{
    error?: DataAdapterError | null;
    status?: 'error' | 'forbidden' | 'conflict';
    retryable?: boolean;
    retryLabel?: string;
  }>(),
  { error: null, status: undefined, retryable: undefined, retryLabel: '重试' },
);

const emit = defineEmits<{
  (event: 'retry'): void;
}>();

const resolvedStatus = computed<'error' | 'forbidden' | 'conflict'>(() => {
  if (props.status) {
    return props.status;
  }
  const kind = props.error?.kind;
  if (kind === 'forbidden' || kind === 'unauthorized') {
    return 'forbidden';
  }
  if (kind === 'conflict') {
    return 'conflict';
  }
  return 'error';
});

const title = computed(() => {
  switch (resolvedStatus.value) {
    case 'forbidden':
      return '无权访问';
    case 'conflict':
      return '数据已被修改';
    default:
      return '加载失败';
  }
});

const canRetry = computed(() => {
  if (props.retryable !== undefined) {
    return props.retryable;
  }
  if (resolvedStatus.value !== 'error') {
    return false;
  }
  return props.error ? props.error.retryable : true;
});

function onRetry(): void {
  emit('retry');
}
</script>

<template>
  <div
    class="f9-state f9-state--error"
    :class="`f9-state--${resolvedStatus}`"
    role="alert"
    :data-error-kind="error?.kind ?? resolvedStatus"
  >
    <p class="f9-state__title">{{ title }}</p>
    <p v-if="error" class="f9-state__message">{{ error.message }}</p>
    <p v-if="error" class="f9-state__meta">
      <span v-if="error.code" class="f9-state__code">{{ error.code }}</span>
      <span v-if="error.correlationId" class="f9-state__correlation">{{ error.correlationId }}</span>
    </p>
    <button v-if="canRetry" type="button" class="f9-state__retry" @click="onRetry">{{ retryLabel }}</button>
    <slot />
  </div>
</template>

<style scoped>
.f9-state {
  display: flex;
  flex-direction: column;
  align-items: center;
  gap: 6px;
  padding: 24px;
  text-align: center;
  color: var(--f9-color-text-secondary, #5b6573);
}

.f9-state__title {
  margin: 0;
  font-size: 14px;
  font-weight: 600;
  color: var(--f9-color-text-primary, #1f2933);
}

.f9-state__message {
  margin: 0;
  font-size: 13px;
}

.f9-state__meta {
  display: flex;
  gap: 8px;
  margin: 0;
  font-size: 12px;
  opacity: 0.8;
}

.f9-state__retry {
  margin-top: 8px;
  padding: 6px 14px;
  border: 1px solid var(--f9-color-border-subtle, #d5dae1);
  border-radius: 6px;
  background: var(--f9-color-bg-surface, #ffffff);
  color: inherit;
  cursor: pointer;
}
</style>
