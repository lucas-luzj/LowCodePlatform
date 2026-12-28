<script setup lang="ts">
import { computed, useId } from 'vue';

const props = withDefaults(
  defineProps<{
    value?: string | number | null;
    options: Array<{ value: string | number; label: string; disabled?: boolean }>;
    label?: string;
    placeholder?: string;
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
  'update:value': [value: string | number];
  change: [value: string | number];
}>();

const selectId = useId();
const errorId = computed(() => `${selectId}-error`);
const normalizedValue = computed(() => {
  if (props.value === undefined || props.value === null) {
    return '';
  }
  return String(props.value);
});

function onChange(event: Event): void {
  const target = event.target as HTMLSelectElement;
  if (props.disabled || props.readonly) {
    target.value = normalizedValue.value;
    return;
  }
  const selected = props.options.find((option) => String(option.value) === target.value);
  const next = selected ? selected.value : target.value;
  emit('update:value', next);
  emit('change', next);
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
    <label v-if="props.label" class="f9-field__label" :for="selectId">
      {{ props.label }}<span v-if="props.required" aria-hidden="true"> *</span>
    </label>
    <select
      :id="selectId"
      class="f9-select"
      :name="props.name"
      :value="normalizedValue"
      :disabled="props.disabled"
      :required="props.required"
      :aria-label="props.aria_label"
      :aria-readonly="props.readonly ? 'true' : undefined"
      :aria-invalid="props.error ? 'true' : undefined"
      :aria-describedby="props.error ? errorId : undefined"
      @change="onChange"
    >
      <option v-if="props.placeholder" value="" disabled>{{ props.placeholder }}</option>
      <option
        v-for="option in props.options"
        :key="String(option.value)"
        :value="String(option.value)"
        :disabled="option.disabled"
      >
        {{ option.label }}
      </option>
    </select>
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

.f9-select {
  min-height: var(--f9-density-comfortable-control-height);
  padding: 0 var(--f9-space-md);
  border: 1px solid var(--f9-color-border-strong);
  border-radius: var(--f9-radius-md);
  background: var(--f9-color-bg-surface);
  color: var(--f9-color-text-primary);
  font-size: var(--f9-font-size-md);
}

.f9-select:focus-visible {
  outline: 2px solid var(--f9-color-primary);
  outline-offset: 1px;
}

.f9-select:disabled {
  background: var(--f9-color-bg-muted);
  cursor: not-allowed;
  opacity: 0.7;
}

.f9-field--error .f9-select {
  border-color: var(--f9-color-danger);
}

.f9-field__error {
  margin: 0;
  color: var(--f9-color-danger);
  font-size: var(--f9-font-size-sm);
}
</style>
