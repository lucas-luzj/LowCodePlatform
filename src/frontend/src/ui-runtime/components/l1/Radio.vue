<script setup lang="ts">
import { computed, useId } from 'vue';

const props = withDefaults(
  defineProps<{
    value?: string | number | null;
    option_value: string | number;
    label?: string;
    name?: string;
    disabled?: boolean;
    readonly?: boolean;
    aria_label?: string;
  }>(),
  { disabled: false, readonly: false },
);

const emit = defineEmits<{
  'update:value': [value: string | number];
  change: [value: string | number];
}>();

const radioId = useId();
const checked = computed(
  () =>
    props.value !== null &&
    props.value !== undefined &&
    String(props.value) === String(props.option_value),
);

function onChange(event: Event): void {
  const target = event.target as HTMLInputElement;
  if (props.disabled || props.readonly) {
    target.checked = checked.value;
    return;
  }
  if (target.checked) {
    emit('update:value', props.option_value);
    emit('change', props.option_value);
  }
}
</script>

<template>
  <label
    class="f9-radio"
    :class="{ 'f9-radio--disabled': props.disabled, 'f9-radio--readonly': props.readonly }"
    :for="radioId"
  >
    <input
      :id="radioId"
      class="f9-radio__input"
      type="radio"
      :name="props.name"
      :value="String(props.option_value)"
      :checked="checked"
      :disabled="props.disabled"
      :aria-label="props.aria_label"
      :aria-readonly="props.readonly ? 'true' : undefined"
      @change="onChange"
    />
    <span v-if="props.label" class="f9-radio__label">{{ props.label }}</span>
  </label>
</template>

<style scoped>
.f9-radio {
  display: inline-flex;
  align-items: center;
  gap: var(--f9-space-sm);
  font-family: var(--f9-font-base);
  font-size: var(--f9-font-size-md);
  color: var(--f9-color-text-primary);
  cursor: pointer;
}

.f9-radio--disabled {
  cursor: not-allowed;
  opacity: 0.6;
}

.f9-radio__input {
  width: 16px;
  height: 16px;
  accent-color: var(--f9-color-primary);
}

.f9-radio__input:focus-visible {
  outline: 2px solid var(--f9-color-primary);
  outline-offset: 2px;
}
</style>
