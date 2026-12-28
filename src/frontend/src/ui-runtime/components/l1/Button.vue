<script setup lang="ts">
const props = withDefaults(
  defineProps<{
    label: string;
    tone?: 'primary' | 'secondary' | 'danger' | 'ghost';
    type?: 'button' | 'submit' | 'reset';
    disabled?: boolean;
    loading?: boolean;
    interaction_id?: string;
    aria_label?: string;
  }>(),
  { tone: 'primary', type: 'button', disabled: false, loading: false },
);

const emit = defineEmits<{ click: [event: MouseEvent] }>();

function onClick(event: MouseEvent): void {
  if (props.disabled || props.loading) {
    event.preventDefault();
    return;
  }
  emit('click', event);
}
</script>

<template>
  <button
    class="f9-button"
    :class="`f9-button--${props.tone}`"
    :type="props.type"
    :disabled="props.disabled || props.loading"
    :aria-busy="props.loading ? 'true' : undefined"
    :aria-label="props.aria_label"
    :data-interaction-id="props.interaction_id"
    @click="onClick"
  >
    <span v-if="props.loading" class="f9-button__spinner" aria-hidden="true" />
    <span class="f9-button__label">{{ props.label }}</span>
  </button>
</template>

<style scoped>
.f9-button {
  display: inline-flex;
  align-items: center;
  justify-content: center;
  gap: var(--f9-space-xs);
  min-height: var(--f9-density-comfortable-control-height);
  padding: 0 var(--f9-space-lg);
  border: 1px solid transparent;
  border-radius: var(--f9-radius-md);
  font-family: var(--f9-font-base);
  font-size: var(--f9-font-size-md);
  font-weight: 500;
  cursor: pointer;
  transition: background-color 0.15s ease;
}

.f9-button:focus-visible {
  outline: 2px solid var(--f9-color-primary);
  outline-offset: 2px;
}

.f9-button:disabled {
  cursor: not-allowed;
  opacity: 0.55;
}

.f9-button--primary {
  background: var(--f9-color-primary);
  color: var(--f9-color-text-inverse);
}

.f9-button--primary:hover:not(:disabled) {
  background: var(--f9-color-primary-hover);
}

.f9-button--secondary {
  background: var(--f9-color-bg-surface);
  border-color: var(--f9-color-border-strong);
  color: var(--f9-color-text-primary);
}

.f9-button--danger {
  background: var(--f9-color-danger);
  color: var(--f9-color-text-inverse);
}

.f9-button--ghost {
  background: transparent;
  color: var(--f9-color-primary);
}

.f9-button__spinner {
  width: 12px;
  height: 12px;
  border: 2px solid currentColor;
  border-top-color: transparent;
  border-radius: 50%;
  animation: f9-button-spin 0.8s linear infinite;
}

@keyframes f9-button-spin {
  to {
    transform: rotate(360deg);
  }
}
</style>
