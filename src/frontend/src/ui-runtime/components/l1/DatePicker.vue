<script setup lang="ts">
import { computed, useId } from 'vue';

const props = withDefaults(
  defineProps<{
    value?: string;
    label?: string;
    min?: string;
    max?: string;
    disabled?: boolean;
    readonly?: boolean;
    required?: boolean;
    error?: string;
    name?: string;
    aria_label?: string;
  }>(),
  { disabled: false, readonly: false, required: false },
);

const emit = defineEmits<{
  'update:value': [value: string];
  input: [value: string];
  change: [value: string];
}>();

const dateId = useId();
const errorId = computed(() => `${dateId}-error`);
const displayValue = computed(() => props.value ?? '');

function onInput(event: Event): void {
  const target = event.target as HTMLInputElement;
  if (props.disabled || props.readonly) {
    target.value = displayValue.value;
    return;
  }
  emit('update:value', target.value);
  emit('input', target.value);
}

function onChange(event: Event): void {
  if (props.disabled || props.readonly) {
    return;
  }
  emit('change', (event.target as HTMLInputElement).value);
}
</script>

<template>
  <div
    class="f9-field"
    :class="{
      'f9-field--disabled': props.disabled,
      'f9-field--readonly': props.readonly,
      'f9-field--error': Boolean(props.error),
    }"
  >
    <label v-if="props.label" class="f9-field__label" :for="dateId">
      {{ props.label }}<span v-if="props.required" aria-hidden="true"> *</span>
    </label>
    <input
      :id="dateId"
      class="f9-date-picker"
      type="date"
      :name="props.name"
      :value="displayValue"
      :min="props.min"
      :max="props.max"
      :disabled="props.disabled"
      :readonly="props.readonly"
      :required="props.required"
      :aria-label="props.aria_label"
      :aria-invalid="props.error ? 'true' : undefined"
      :aria-describedby="props.error ? errorId : undefined"
      @input="onInput"
      @change="onChange"
    />
    <p v-if="props.error" :id="errorId" class="f9-field__error" role="alert">
      {{ props.error }}
    </p>
  </div>
</template>

<style scoped>
.f9-field {
  display: flex;
  flex-direction: column;
  gap: var(--f9-space-xs);
  font-family: var(--f9-font-base);
}

.f9-field__label {
  color: var(--f9-color-text-secondary);
  font-size: var(--f9-font-size-sm);
}

.f9-date-picker {
  min-height: var(--f9-density-comfortable-control-height);
  padding: 0 var(--f9-space-md);
  border: 1px solid var(--f9-color-border-strong);
  border-radius: var(--f9-radius-md);
  background: var(--f9-color-bg-surface);
  color: var(--f9-color-text-primary);
  font-size: var(--f9-font-size-md);
}

.f9-date-picker:focus-visible {
  outline: 2px solid var(--f9-color-primary);
  outline-offset: 1px;
}

.f9-date-picker:disabled {
  background: var(--f9-color-bg-muted);
  cursor: not-allowed;
  opacity: 0.7;
}

.f9-field--error .f9-date-picker {
  border-color: var(--f9-color-danger);
}

.f9-field__error {
  margin: 0;
  color: var(--f9-color-danger);
  font-size: var(--f9-font-size-sm);
}
</style>
