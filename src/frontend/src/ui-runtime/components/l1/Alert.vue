<script setup lang="ts">
import { computed } from 'vue';

const props = withDefaults(
  defineProps<{
    tone?: 'info' | 'success' | 'warning' | 'error';
    title?: string;
    message?: string;
    dismissible?: boolean;
  }>(),
  { tone: 'info', dismissible: false },
);

const emit = defineEmits<{ close: [] }>();

const role = computed(() => (props.tone === 'error' || props.tone === 'warning' ? 'alert' : 'status'));
const ariaLive = computed(() => (props.tone === 'error' ? 'assertive' : 'polite'));
</script>

<template>
  <div
    class="f9-alert"
    :class="`f9-alert--${props.tone}`"
    :role="role"
    :aria-live="ariaLive"
  >
    <div class="f9-alert__content">
      <p v-if="props.title" class="f9-alert__title">{{ props.title }}</p>
      <p v-if="props.message" class="f9-alert__message">{{ props.message }}</p>
      <slot />
    </div>
    <button
      v-if="props.dismissible"
      type="button"
      class="f9-alert__close"
      aria-label="关闭提示"
      @click="emit('close')"
    >
      ×
    </button>
  </div>
</template>

<style scoped>
.f9-alert {
  display: flex;
  align-items: flex-start;
  justify-content: space-between;
  gap: var(--f9-space-md);
  padding: var(--f9-space-md) var(--f9-space-lg);
  border: 1px solid transparent;
  border-left-width: 4px;
  border-radius: var(--f9-radius-md);
  font-family: var(--f9-font-base);
  font-size: var(--f9-font-size-md);
}

.f9-alert--info {
  border-color: var(--f9-color-info);
  background: #e0f2fe;
  color: #075985;
}

.f9-alert--success {
  border-color: var(--f9-color-success);
  background: #dcfce7;
  color: #166534;
}

.f9-alert--warning {
  border-color: var(--f9-color-warning);
  background: #fef3c7;
  color: #92400e;
}

.f9-alert--error {
  border-color: var(--f9-color-danger);
  background: #fee2e2;
  color: #991b1b;
}

.f9-alert__content {
  min-width: 0;
  flex: 1;
}

.f9-alert__title {
  margin: 0 0 var(--f9-space-xs);
  font-weight: 600;
}

.f9-alert__message {
  margin: 0;
}

.f9-alert__close {
  border: none;
  background: transparent;
  color: inherit;
  font-size: var(--f9-font-size-lg);
  line-height: 1;
  cursor: pointer;
}

.f9-alert__close:focus-visible {
  outline: 2px solid currentColor;
  outline-offset: 2px;
}
</style>
