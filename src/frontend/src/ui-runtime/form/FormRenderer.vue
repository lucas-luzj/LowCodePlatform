<script setup lang="ts">
import { onMounted } from 'vue';
import type {
  BusinessRecordResult,
  DataAdapterError,
  FormDataSource,
} from '../data-adapters';
import type {
  ChildRows,
  FormDefinition,
  FormSubmitContext,
  FormSubmitPayload,
  FormSubmitResult,
} from './types';
import FormFieldControl from './FormFieldControl.vue';
import { createFormController } from './form-controller';
import { buildRecordPayload } from './form-validation';

const props = withDefaults(
  defineProps<{
    definition: FormDefinition;
    dataSource?: FormDataSource;
    onSubmit?: (
      payload: FormSubmitPayload,
      context: FormSubmitContext,
    ) => Promise<FormSubmitResult | BusinessRecordResult | void> | FormSubmitResult | BusinessRecordResult | void;
    initialValues?: Record<string, unknown>;
    initialChildRows?: ChildRows;
    recordId?: string;
    expectedVersion?: number;
    mode?: 'create' | 'edit';
    entityCode?: string;
    autoLoad?: boolean;
    submitLabel?: string;
  }>(),
  {
    dataSource: undefined,
    onSubmit: undefined,
    initialValues: undefined,
    initialChildRows: undefined,
    recordId: undefined,
    expectedVersion: undefined,
    mode: undefined,
    entityCode: undefined,
    autoLoad: false,
    submitLabel: '提交',
  },
);

const emit = defineEmits<{
  (event: 'submitted', payload: { payload: FormSubmitPayload; context: FormSubmitContext; record?: BusinessRecordResult }): void;
  (event: 'conflict', error: DataAdapterError): void;
  (event: 'failed', error: DataAdapterError | null): void;
}>();

const controller = createFormController({
  definition: props.definition,
  dataSource: props.dataSource,
  onSubmit: props.onSubmit,
  initialValues: props.initialValues,
  initialChildRows: props.initialChildRows,
  recordId: props.recordId,
  expectedVersion: props.expectedVersion,
  mode: props.mode,
  entityCode: props.entityCode,
});
const {
  status,
  error,
  values,
  childRows,
  errors,
  generalErrors,
  visibleGroups,
  visibleChildFields,
  setValue,
  setChildValue,
  addChildRow,
  removeChildRow,
  fieldErrors,
  loadRecord,
  submit,
  reset,
  recordVersion,
  etag,
} = controller;

function childFieldErrors(relationshipId: string, index: number, fieldId: string): string[] {
  return errors.value[`${relationshipId}[${index}].${fieldId}`] ?? [];
}

function childRowErrors(relationshipId: string, index: number): string[] {
  return errors.value[`${relationshipId}[${index}]`] ?? [];
}

function relationshipErrors(relationshipId: string): string[] {
  return errors.value[relationshipId] ?? [];
}

function childRowsOf(relationshipId: string): Array<Record<string, unknown>> {
  return childRows.value[relationshipId] ?? [];
}

function onAddRow(relationshipId: string): void {
  addChildRow(relationshipId);
}

function onRemoveRow(relationshipId: string, index: number): void {
  removeChildRow(relationshipId, index);
}

async function onSubmitClick(): Promise<void> {
  const outcome = await submit();
  if (outcome.ok) {
    emit('submitted', {
      payload: buildRecordPayload(props.definition, values.value, childRows.value),
      context: {
        mode: controller.recordId.value ? 'edit' : 'create',
        entityId: props.definition.entity_id,
        entityCode: props.entityCode ?? props.definition.entity_code ?? props.definition.entity_id,
        recordId: controller.recordId.value ?? undefined,
        expectedVersion: recordVersion.value ?? undefined,
        ifMatch: etag.value ?? undefined,
      },
      record: outcome.record,
    });
    return;
  }
  if (outcome.reason === 'conflict') {
    const conflictError = error.value;
    if (conflictError) {
      emit('conflict', conflictError);
    }
    return;
  }
  emit('failed', error.value);
}

onMounted(() => {
  if (props.autoLoad && props.recordId) {
    void loadRecord();
  }
});

defineExpose({
  controller,
  loadRecord,
  submit,
  reset,
  addChildRow,
  removeChildRow,
  setValue,
  setChildValue,
  fieldErrors,
});
</script>

<template>
  <form class="f9-form" :class="[`f9-form--${status}`]" :data-status="status" novalidate @submit.prevent="onSubmitClick">
    <header v-if="definition.title" class="f9-form__header">
      <h2 class="f9-form__title">{{ definition.title }}</h2>
    </header>

    <div v-if="status === 'conflict'" class="f9-form__banner f9-form__banner--conflict" role="alert" data-form-state="conflict">
      <strong>数据已被其他用户修改</strong>
      <p>当前修改不会覆盖他人内容，请刷新最新数据后重试。</p>
      <p v-if="error" class="f9-form__banner-meta">{{ error.code }} {{ error.correlationId }}</p>
    </div>

    <div v-else-if="status === 'forbidden'" class="f9-form__banner f9-form__banner--forbidden" role="alert" data-form-state="forbidden">
      <strong>无权提交该表单</strong>
      <p v-if="error">{{ error.message }}</p>
    </div>

    <div v-else-if="status === 'error'" class="f9-form__banner f9-form__banner--error" role="alert" data-form-state="error">
      <strong>提交失败</strong>
      <p v-if="error">{{ error.message }}</p>
      <p v-if="error" class="f9-form__banner-meta">{{ error.code }}</p>
    </div>

    <div v-if="generalErrors.length > 0" class="f9-form__banner f9-form__banner--error" role="alert" data-form-state="server-error">
      <p v-for="(item, index) in generalErrors" :key="index">{{ item.message }}</p>
    </div>

    <section
      v-for="entry in visibleGroups"
      :key="entry.group ? entry.group.group_id : '__ungrouped'"
      class="f9-form__group"
      :data-group-id="entry.group ? entry.group.group_id : 'ungrouped'"
    >
      <h3 v-if="entry.group" class="f9-form__group-title">{{ entry.group.title ?? entry.group.group_id }}</h3>
      <FormFieldControl
        v-for="field in entry.fields"
        :key="field.field_id"
        :field="field"
        :value="values[field.field_id]"
        :errors="fieldErrors(field.field_id)"
        :id-prefix="`f9-master-${definition.form_id}`"
        @update:value="setValue(field.field_id, $event)"
      />
    </section>

    <section
      v-for="child in definition.children"
      :key="child.relationship_id"
      class="f9-form__children"
      :data-relationship-id="child.relationship_id"
    >
      <header class="f9-form__children-header">
        <h3 class="f9-form__group-title">{{ child.title ?? child.relationship_id }}</h3>
        <button
          v-if="child.allow_add"
          type="button"
          class="f9-form__add-row"
          :data-add-row="child.relationship_id"
          :disabled="childRowsOf(child.relationship_id).length >= child.max_rows"
          @click="onAddRow(child.relationship_id)"
        >
          添加明细
        </button>
      </header>

      <ul v-if="relationshipErrors(child.relationship_id).length > 0" class="f9-form__row-errors" role="alert">
        <li v-for="(message, messageIndex) in relationshipErrors(child.relationship_id)" :key="messageIndex">
          {{ message }}
        </li>
      </ul>

      <p v-if="childRowsOf(child.relationship_id).length === 0" class="f9-form__children-empty">暂无明细</p>

      <div
        v-for="(row, rowIndex) in childRowsOf(child.relationship_id)"
        :key="`${child.relationship_id}-${rowIndex}`"
        class="f9-form__child-row"
        :data-child-row="`${child.relationship_id}[${rowIndex}]`"
      >
        <div class="f9-form__child-fields">
          <FormFieldControl
            v-for="childField in visibleChildFields(child.relationship_id, row)"
            :key="childField.field_id"
            :field="childField"
            :value="row[childField.field_id]"
            :errors="childFieldErrors(child.relationship_id, rowIndex, childField.field_id)"
            :id-prefix="`f9-child-${definition.form_id}-${child.relationship_id}-${rowIndex}`"
            @update:value="setChildValue(child.relationship_id, rowIndex, childField.field_id, $event)"
          />
        </div>
        <ul v-if="childRowErrors(child.relationship_id, rowIndex).length > 0" class="f9-form__row-errors" role="alert">
          <li v-for="(message, messageIndex) in childRowErrors(child.relationship_id, rowIndex)" :key="messageIndex">
            {{ message }}
          </li>
        </ul>
        <button
          v-if="child.allow_remove"
          type="button"
          class="f9-form__remove-row"
          :data-remove-row="`${child.relationship_id}[${rowIndex}]`"
          @click="onRemoveRow(child.relationship_id, rowIndex)"
        >
          删除
        </button>
      </div>
    </section>

    <footer class="f9-form__footer">
      <button type="submit" class="f9-form__submit" :disabled="status === 'submitting'">
        {{ status === 'submitting' ? '提交中…' : submitLabel }}
      </button>
    </footer>
  </form>
</template>

<style scoped>
.f9-form {
  display: flex;
  flex-direction: column;
  gap: 12px;
}

.f9-form__title {
  margin: 0;
  font-size: 18px;
}

.f9-form__group,
.f9-form__children {
  border: 1px solid var(--f9-color-border-subtle, #e3e7ee);
  border-radius: 8px;
  padding: 12px;
}

.f9-form__group-title {
  margin: 0 0 8px;
  font-size: 14px;
}

.f9-form__children-header {
  display: flex;
  align-items: center;
  justify-content: space-between;
  margin-bottom: 8px;
}

.f9-form__child-row {
  border-top: 1px solid var(--f9-color-border-subtle, #e3e7ee);
  padding-top: 8px;
  margin-top: 8px;
}

.f9-form__banner {
  border-radius: 6px;
  padding: 10px 12px;
  font-size: 13px;
}

.f9-form__banner--conflict {
  background: #fff4e5;
  border: 1px solid #f0b429;
}

.f9-form__banner--forbidden,
.f9-form__banner--error {
  background: #fdecea;
  border: 1px solid #e57373;
}

.f9-form__banner p {
  margin: 4px 0 0;
}

.f9-form__banner-meta {
  font-size: 12px;
  opacity: 0.8;
}

.f9-form__row-errors {
  margin: 0;
  padding-left: 16px;
  color: #c0392b;
  font-size: 12px;
}

.f9-form__footer {
  display: flex;
  justify-content: flex-end;
}

.f9-form__submit {
  padding: 8px 18px;
  border: none;
  border-radius: 6px;
  background: var(--f9-color-primary, #2563eb);
  color: #ffffff;
  cursor: pointer;
}
</style>
