<script setup lang="ts">
import { reactive, ref, watch } from 'vue';

type BusinessFormFieldType = 'string' | 'integer' | 'decimal' | 'boolean' | 'date' | 'datetime' | 'uuid';

interface FormField {
  field_id: string;
  type?: BusinessFormFieldType;
  label?: string;
  visible?: boolean;
  readonly?: boolean;
  required?: boolean;
  placeholder?: string;
}

const props = withDefaults(defineProps<{
  binding_id?: string;
  title?: string;
  fields?: FormField[];
  initial_values?: Record<string, unknown>;
  loading?: boolean;
  error?: string | null;
  submit_label?: string;
  disabled?: boolean;
}>(), {
  fields: () => [],
  initial_values: () => ({}),
  loading: false,
  error: null,
  submit_label: '提交',
  disabled: false,
});

const emit = defineEmits<{
  submit: [payload: { values: Record<string, unknown>; record: Record<string, unknown> }];
  change: [payload: { values: Record<string, unknown> }];
  retry: [];
}>();

const values = reactive<Record<string, unknown>>({ ...props.initial_values });
const requiredError = ref('');

function applyInitialValues(next: Record<string, unknown>): void {
  for (const key of Object.keys(values)) delete values[key];
  Object.assign(values, next);
  for (const field of props.fields) {
    if (field.type === 'boolean' && values[field.field_id] === undefined) {
      values[field.field_id] = false;
    }
  }
}

applyInitialValues(props.initial_values);
watch(() => props.initial_values, applyInitialValues, { deep: true });

function isEmpty(field: FormField, value: unknown): boolean {
  if (field.type === 'boolean') return value === undefined || value === null;
  if (field.type === 'integer' || field.type === 'decimal') {
    return value === undefined || value === null || value === '' || typeof value !== 'number' || !Number.isFinite(value);
  }
  return String(value ?? '').trim().length === 0;
}

function setValue(fieldId: string, value: unknown): void {
  values[fieldId] = value;
  const field = props.fields.find((item) => item.field_id === fieldId);
  if (field && !isEmpty(field, value)) requiredError.value = '';
  emit('change', { values: { ...values } });
}

function inputType(type: BusinessFormFieldType | undefined): string {
  if (type === 'integer' || type === 'decimal') return 'number';
  if (type === 'date') return 'date';
  if (type === 'datetime') return 'datetime-local';
  return 'text';
}

function onInput(field: FormField, event: Event): void {
  const target = event.target;
  if (!(target instanceof HTMLInputElement)) return;
  if (field.type === 'boolean') {
    setValue(field.field_id, target.checked);
    return;
  }
  if (field.type === 'integer' || field.type === 'decimal') {
    if (target.value.trim().length === 0) {
      setValue(field.field_id, undefined);
      return;
    }
    const numeric = Number(target.value);
    setValue(field.field_id, Number.isFinite(numeric) && (field.type !== 'integer' || Number.isInteger(numeric)) ? numeric : undefined);
    return;
  }
  setValue(field.field_id, target.value.length > 0 ? target.value : undefined);
}

function submit(): void {
  if (props.loading || props.disabled || props.error) return;
  const missing = props.fields.find((field) => field.visible !== false && field.readonly !== true && field.required && isEmpty(field, values[field.field_id]));
  if (missing) {
    requiredError.value = `请填写${missing.label || missing.field_id}`;
    return;
  }
  requiredError.value = '';
  const submittedValues: Record<string, unknown> = {};
  for (const field of props.fields) {
    if (field.visible !== false && values[field.field_id] !== undefined) submittedValues[field.field_id] = values[field.field_id];
  }
  const record: Record<string, unknown> = {};
  if (typeof props.initial_values['id'] === 'string') record['id'] = props.initial_values['id'];
  if (typeof props.initial_values['version'] === 'number') record['version'] = props.initial_values['version'];
  emit('submit', { values: submittedValues, record });
}
</script>

<template>
  <section v-if="error" class="f9-business-form__error-state" role="alert">
    <p class="f9-business-form__error">{{ error }}</p>
    <button type="button" @click="emit('retry')">重试</button>
  </section>
  <form v-else class="f9-business-form" :data-binding-id="binding_id" @submit.prevent="submit">
    <header v-if="title" class="f9-business-form__header"><h2>{{ title }}</h2></header>
    <p v-if="requiredError" class="f9-business-form__error" role="alert">{{ requiredError }}</p>
    <label
      v-for="field in fields.filter((item) => item.visible !== false)"
      :key="field.field_id"
      class="f9-business-form__field"
    >
      <span>{{ field.label || field.field_id }}<span v-if="field.required" aria-hidden="true"> *</span></span>
      <input
        :name="field.field_id"
        :type="field.type === 'boolean' ? 'checkbox' : inputType(field.type)"
        :value="field.type === 'boolean' ? undefined : (values[field.field_id] == null ? '' : String(values[field.field_id]))"
        :checked="field.type === 'boolean' ? values[field.field_id] === true : undefined"
        :step="field.type === 'integer' ? '1' : field.type === 'decimal' ? 'any' : undefined"
        :placeholder="field.placeholder"
        :required="field.required && field.type !== 'boolean'"
        :readonly="field.type !== 'boolean' && field.readonly"
        :disabled="disabled || loading || (field.type === 'boolean' && field.readonly === true)"
        @input="field.type !== 'boolean' && onInput(field, $event)"
        @change="field.type === 'boolean' && onInput(field, $event)"
      />
    </label>
    <footer class="f9-business-form__footer">
      <button type="submit" :disabled="disabled || loading">{{ loading ? '加载中…' : submit_label }}</button>
    </footer>
  </form>
</template>

<style scoped>
.f9-business-form { display:flex; flex-direction:column; gap:12px; min-width:0; }
.f9-business-form__header h2 { margin:0; font-size:18px; }
.f9-business-form__field { display:flex; flex-direction:column; gap:5px; font-size:13px; }
.f9-business-form__field input { min-height:38px; width:100%; box-sizing:border-box; padding:8px 10px; border:1px solid var(--f9-color-border-strong,#cbd5e1); border-radius:6px; background:var(--f9-color-bg-surface,#fff); color:var(--f9-color-text-primary,#111827); }
.f9-business-form__field input[type=checkbox] { width:auto; min-height:auto; align-self:flex-start; }
.f9-business-form__error { margin:0; color:var(--f9-color-danger,#b91c1c); }
.f9-business-form__error-state { display:flex; align-items:center; gap:12px; }
.f9-business-form__footer { display:flex; justify-content:flex-end; }
.f9-business-form__footer button { min-height:38px; padding:0 16px; border:0; border-radius:6px; background:var(--f9-color-primary,#2563eb); color:white; }
.f9-business-form__footer button:disabled { opacity:.55; cursor:not-allowed; }
</style>
