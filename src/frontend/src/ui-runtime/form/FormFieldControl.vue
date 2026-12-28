<script setup lang="ts">
import { computed } from 'vue';
import type { FormFieldDefinition } from './types';

const props = withDefaults(
  defineProps<{
    field: FormFieldDefinition;
    value: unknown;
    errors?: string[];
    idPrefix?: string;
  }>(),
  { errors: () => [], idPrefix: 'f9-field' },
);

const emit = defineEmits<{
  (event: 'update:value', value: unknown): void;
}>();

const inputId = computed(() => `${props.idPrefix}-${props.field.field_id}`);
const errorId = computed(() => `${inputId.value}-error`);
const displayValue = computed(() => {
  const value = props.value;
  if (value === undefined || value === null) {
    return '';
  }
  return String(value);
});
const isChecked = computed(() => props.value === true);
const simpleControls = ['text', 'email', 'tel', 'date', 'datetime', 'reference', 'file'] as const;
const isSimpleInput = computed(() => (simpleControls as readonly string[]).includes(props.field.control));
const inputType = computed(() => {
  switch (props.field.control) {
    case 'datetime':
      return 'datetime-local';
    case 'reference':
      return 'text';
    case 'file':
      return 'file';
    case 'email':
      return 'email';
    case 'tel':
      return 'tel';
    case 'date':
      return 'date';
    default:
      return 'text';
  }
});
const isDisabled = computed(() => props.field.disabled || props.field.readonly);

function targetValue(event: Event): string {
  const target = event.target as HTMLInputElement | HTMLTextAreaElement | HTMLSelectElement | null;
  return target ? target.value : '';
}

function onSimpleInput(event: Event): void {
  if (props.field.control === 'file') {
    const target = event.target as HTMLInputElement | null;
    emit('update:value', target?.files?.[0]?.name ?? '');
    return;
  }
  emit('update:value', targetValue(event));
}

function onNumberInput(event: Event): void {
  const raw = targetValue(event);
  if (raw.trim() === '') {
    emit('update:value', null);
    return;
  }
  const parsed = Number(raw);
  emit('update:value', Number.isFinite(parsed) ? parsed : raw);
}

function onCheckboxChange(event: Event): void {
  const target = event.target as HTMLInputElement | null;
  emit('update:value', Boolean(target?.checked));
}

function onSelectChange(event: Event): void {
  emit('update:value', targetValue(event));
}

function onTextareaInput(event: Event): void {
  emit('update:value', targetValue(event));
}

function onJsonInput(event: Event): void {
  const raw = targetValue(event);
  if (raw.trim() === '') {
    emit('update:value', '');
    return;
  }
  try {
    const parsed: unknown = JSON.parse(raw);
    emit('update:value', parsed);
  } catch {
    emit('update:value', raw);
  }
}
</script>

<template>
  <div class="f9-field" :data-field-id="field.field_id" :data-control="field.control">
    <label class="f9-field__label" :for="inputId">
      {{ field.label }}
      <span v-if="field.required" class="f9-field__required" aria-hidden="true">*</span>
    </label>

    <input
      v-if="isSimpleInput"
      :id="inputId"
      :type="inputType"
      class="f9-field__input"
      :value="displayValue"
      :placeholder="field.placeholder"
      :readonly="field.readonly"
      :disabled="field.disabled"
      :aria-invalid="errors.length > 0"
      :aria-describedby="errors.length > 0 ? errorId : undefined"
      @input="onSimpleInput"
    />

    <input
      v-else-if="field.control === 'number'"
      :id="inputId"
      type="number"
      class="f9-field__input"
      :value="displayValue"
      :placeholder="field.placeholder"
      :readonly="field.readonly"
      :disabled="field.disabled"
      :aria-invalid="errors.length > 0"
      :aria-describedby="errors.length > 0 ? errorId : undefined"
      @input="onNumberInput"
    />

    <input
      v-else-if="field.control === 'checkbox'"
      :id="inputId"
      type="checkbox"
      class="f9-field__checkbox"
      :checked="isChecked"
      :disabled="isDisabled"
      :aria-invalid="errors.length > 0"
      :aria-describedby="errors.length > 0 ? errorId : undefined"
      @change="onCheckboxChange"
    />

    <select
      v-else-if="field.control === 'select'"
      :id="inputId"
      class="f9-field__input"
      :value="displayValue"
      :disabled="isDisabled"
      :aria-invalid="errors.length > 0"
      :aria-describedby="errors.length > 0 ? errorId : undefined"
      @change="onSelectChange"
    >
      <option value="">请选择</option>
      <option v-for="option in field.options ?? []" :key="option" :value="option">{{ option }}</option>
    </select>

    <textarea
      v-else-if="field.control === 'textarea'"
      :id="inputId"
      class="f9-field__input f9-field__textarea"
      :value="displayValue"
      :placeholder="field.placeholder"
      :readonly="field.readonly"
      :disabled="field.disabled"
      :aria-invalid="errors.length > 0"
      :aria-describedby="errors.length > 0 ? errorId : undefined"
      @input="onTextareaInput"
    ></textarea>

    <textarea
      v-else
      :id="inputId"
      class="f9-field__input f9-field__textarea"
      :value="displayValue"
      :placeholder="field.placeholder"
      :readonly="field.readonly"
      :disabled="field.disabled"
      :aria-invalid="errors.length > 0"
      :aria-describedby="errors.length > 0 ? errorId : undefined"
      @input="onJsonInput"
    ></textarea>

    <p v-if="field.help_text" class="f9-field__help">{{ field.help_text }}</p>

    <ul v-if="errors.length > 0" :id="errorId" class="f9-field__errors" :data-field-error="field.field_id" role="alert">
      <li v-for="(message, index) in errors" :key="index">{{ message }}</li>
    </ul>
  </div>
</template>

<style scoped>
.f9-field {
  display: flex;
  flex-direction: column;
  gap: 4px;
  margin-bottom: 12px;
}

.f9-field__label {
  font-size: 13px;
  font-weight: 500;
}

.f9-field__required {
  color: #d64545;
}

.f9-field__input {
  padding: 6px 8px;
  border: 1px solid var(--f9-color-border-subtle, #d5dae1);
  border-radius: 6px;
  font: inherit;
  font-size: 13px;
}

.f9-field__textarea {
  min-height: 72px;
}

.f9-field__help {
  margin: 0;
  font-size: 12px;
  color: var(--f9-color-text-secondary, #5b6573);
}

.f9-field__errors {
  margin: 0;
  padding-left: 16px;
  color: #c0392b;
  font-size: 12px;
}
</style>
