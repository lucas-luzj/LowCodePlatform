<script setup lang="ts">
import { ref, useId, watchEffect } from 'vue';

const props = withDefaults(
  defineProps<{
    checked?: boolean;
    label?: string;
    disabled?: boolean;
    readonly?: boolean;
    indeterminate?: boolean;
    name?: string;
    value?: string;
    aria_label?: string;
  }>(),
  { checked: false, disabled: false, readonly: false, indeterminate: false },
);

const emit = defineEmits<{
  'update:checked': [checked: boolean];
  change: [checked: boolean];
}>();

const checkboxId = useId();
const inputRef = ref<HTMLInputElement | null>(null);

watchEffect(() => {
  if (inputRef.value) {
    inputRef.value.indeterminate = props.indeterminate;
  }
});

function onChange(event: Event): void {
  const target = event.target as HTMLInputElement;
  if (props.disabled || props.readonly) {
    target.checked = Boolean(props.checked);
    return;
  }
  emit('update:checked', target.checked);
  emit('change', target.checked);
}
</script>

<template>
  <label
    class="f9-checkbox"
    :class="{ 'f9-checkbox--disabled': props.disabled, 'f9-checkbox--readonly': props.readonly }"
    :for="checkboxId"
  >
    <input
      :id="checkboxId"
      ref="inputRef"
      class="f9-checkbox__input"
      type="checkbox"
      :name="props.name"
      :value="props.value"
      :checked="props.checked"
      :disabled="props.disabled"
      :aria-label="props.aria_label"
      :aria-readonly="props.readonly ? 'true' : undefined"
      :aria-checked="props.indeterminate ? 'mixed' : props.checked ? 'true' : 'false'"
      @change="onChange"
    />
    <span v-if="props.label" class="f9-checkbox__label">{{ props.label }}</span>
  </label>
</template>

<style scoped>
.f9-checkbox {
  display: inline-flex;
  align-items: center;
  gap: var(--f9-space-sm);
  font-family: var(--f9-font-base);
  font-size: var(--f9-font-size-md);
  color: var(--f9-color-text-primary);
  cursor: pointer;
}

.f9-checkbox--disabled {
  cursor: not-allowed;
  opacity: 0.6;
}

.f9-checkbox__input {
  width: 16px;
  height: 16px;
  accent-color: var(--f9-color-primary);
}

.f9-checkbox__input:focus-visible {
  outline: 2px solid var(--f9-color-primary);
  outline-offset: 2px;
}
</style>
