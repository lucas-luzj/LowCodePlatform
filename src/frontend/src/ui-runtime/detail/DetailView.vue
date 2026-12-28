<script setup lang="ts">
import { computed, onBeforeUnmount, onMounted, watch } from 'vue';
import type {
  FieldDefinition,
  ListRecord,
  LoadStatus,
} from '../data-adapters';
import {
  DataEmptyState,
  DataErrorState,
  DataLoadingState,
  formatFieldValue,
  isPlainRecord,
} from '../data-adapters';
import type {
  DetailDataSource,
  DetailDefinition,
  DetailFieldDefinition,
  DetailGroupDefinition,
  DetailRelationshipView,
} from './types';
import {
  isReadableDetailPermission,
  resolveRelationFieldPermission,
  visibleDetailFields,
} from './detail-definition';
import { detailFieldLabel } from './detail-query';
import { useDetail } from './detail-controller';

const props = withDefaults(
  defineProps<{
    definition: DetailDefinition;
    dataSource: DetailDataSource;
    recordId: string;
    autoLoad?: boolean;
  }>(),
  { autoLoad: true },
);

const emit = defineEmits<{
  (event: 'state-change', status: LoadStatus): void;
  (event: 'loaded', record: ListRecord | null): void;
}>();

const controller = useDetail({
  definition: props.definition,
  dataSource: props.dataSource,
  recordId: props.recordId,
});
const { status, error, record, load, reload, retry, cancel } = controller;

const visibleFields = computed<DetailFieldDefinition[]>(() => visibleDetailFields(props.definition));

interface DetailFieldSection {
  group: DetailGroupDefinition | null;
  fields: DetailFieldDefinition[];
}

const fieldSections = computed<DetailFieldSection[]>(() => {
  const sections: DetailFieldSection[] = [];
  for (const group of props.definition.groups) {
    const fields = visibleFields.value.filter((field) => field.group === group.group_id);
    if (fields.length > 0) {
      sections.push({ group, fields });
    }
  }
  const ungrouped = visibleFields.value.filter((field) => !field.group);
  if (ungrouped.length > 0) {
    sections.push({ group: null, fields: ungrouped });
  }
  return sections;
});

interface RenderedRelation {
  view: DetailRelationshipView;
  alias: string;
  state: 'empty' | 'boolean' | 'rows';
  booleanValue: boolean;
  rows: Array<Record<string, unknown>>;
  fields: DetailFieldDefinition[];
}

const relations = computed<RenderedRelation[]>(() => {
  const current = record.value;
  const rendered: RenderedRelation[] = [];
  for (const view of props.definition.relationships) {
    const alias = view.alias ?? view.relationship_id;
    const rawValue = current?.relations?.[alias];
    const base: RenderedRelation = {
      view,
      alias,
      state: 'empty',
      booleanValue: false,
      rows: [],
      fields: [],
    };
    if (typeof rawValue === 'boolean') {
      base.state = 'boolean';
      base.booleanValue = rawValue;
      rendered.push(base);
      continue;
    }
    let rows: Array<Record<string, unknown>> = [];
    if (Array.isArray(rawValue)) {
      rows = rawValue.filter((item): item is Record<string, unknown> => isPlainRecord(item));
    } else if (isPlainRecord(rawValue)) {
      rows = [rawValue];
    }
    if (rows.length === 0) {
      rendered.push(base);
      continue;
    }
    let fields = (view.fields ?? []).filter((field) =>
      isReadableDetailPermission(resolveRelationFieldPermission(view, field)),
    );
    if (fields.length === 0 && (view.fields ?? []).length === 0) {
      const keys = new Set<string>();
      for (const row of rows) {
        for (const key of Object.keys(row)) {
          keys.add(key);
        }
      }
      fields = [...keys].map((fieldId) => ({ field_id: fieldId }));
    }
    base.state = 'rows';
    base.rows = rows;
    base.fields = fields;
    rendered.push(base);
  }
  return rendered;
});

const errorStatus = computed<'error' | 'forbidden' | 'conflict'>(() => {
  if (status.value === 'forbidden') {
    return 'forbidden';
  }
  if (status.value === 'conflict') {
    return 'conflict';
  }
  return 'error';
});

function catalogField(fieldId: string): FieldDefinition | undefined {
  return props.definition.entity_fields.find((item) => item.field_id === fieldId);
}

function fieldValue(fieldId: string): unknown {
  const current = record.value;
  if (!current) {
    return undefined;
  }
  return current.data[fieldId];
}

function formatDetailValue(field: DetailFieldDefinition, value: unknown): string {
  const catalog = catalogField(field.field_id);
  const format = field.format ?? (catalog ? defaultFormatForType(catalog) : 'plain');
  return formatFieldValue(value, format);
}

function defaultFormatForType(field: FieldDefinition): DetailFieldDefinition['format'] {
  switch (field.type) {
    case 'money':
      return 'money';
    case 'boolean':
      return 'boolean';
    case 'date':
      return 'date';
    case 'datetime':
      return 'datetime';
    case 'enum':
      return 'enum';
    case 'reference':
      return 'reference';
    case 'decimal':
      return 'decimal';
    default:
      return 'plain';
  }
}

function relationFieldLabel(field: DetailFieldDefinition): string {
  if (field.label && field.label.length > 0) {
    return field.label;
  }
  return field.field_id;
}

function relationFieldValue(row: Record<string, unknown>, field: DetailFieldDefinition): string {
  return formatFieldValue(row[field.field_id], field.format ?? 'plain');
}

watch(status, (value) => {
  emit('state-change', value);
  if (value === 'success' || value === 'empty') {
    emit('loaded', record.value);
  }
});

watch(
  () => [props.definition, props.recordId],
  () => {
    if (props.autoLoad) {
      void load();
    }
  },
);

onMounted(() => {
  if (props.autoLoad) {
    void load();
  }
});

onBeforeUnmount(() => {
  cancel();
});

defineExpose({
  controller,
  load,
  reload,
  retry,
  detailFieldLabel: (field: DetailFieldDefinition) => detailFieldLabel(props.definition, field),
});
</script>

<template>
  <div class="f9-detail" :class="[`f9-detail--${status}`]" :data-status="status">
    <header v-if="definition.title" class="f9-detail__header">
      <h2 class="f9-detail__title">{{ definition.title }}</h2>
    </header>

    <DataLoadingState v-if="status === 'loading'" label="详情加载中…" />
    <DataEmptyState v-else-if="status === 'empty'" title="记录不存在" description="该记录可能已被删除或无权查看" />
    <DataErrorState
      v-else-if="status === 'error' || status === 'forbidden' || status === 'conflict'"
      :error="error"
      :status="errorStatus"
      @retry="retry"
    />
    <template v-else>
      <section
        v-for="section in fieldSections"
        :key="section.group ? section.group.group_id : '__ungrouped'"
        class="f9-detail__section"
        :data-group-id="section.group ? section.group.group_id : 'ungrouped'"
      >
        <h3 v-if="section.group" class="f9-detail__section-title">
          {{ section.group.title ?? section.group.group_id }}
        </h3>
        <dl class="f9-detail__fields">
          <template v-for="field in section.fields" :key="field.field_id">
            <dt>{{ detailFieldLabel(definition, field) }}</dt>
            <dd :data-detail-field="field.field_id">{{ formatDetailValue(field, fieldValue(field.field_id)) }}</dd>
          </template>
        </dl>
      </section>

      <section
        v-for="relation in relations"
        :key="relation.alias"
        class="f9-detail__relation"
        :data-relationship-id="relation.view.relationship_id"
        :data-relation-mode="relation.view.mode"
      >
        <h3 class="f9-detail__section-title">
          {{ relation.view.title ?? relation.view.relationship_id }}
        </h3>
        <p v-if="relation.state === 'empty'" class="f9-detail__relation-empty">无关联数据</p>
        <p v-else-if="relation.state === 'boolean'" class="f9-detail__relation-boolean">
          {{ relation.booleanValue ? '是' : '否' }}
        </p>
        <div v-else class="f9-detail__relation-rows">
          <article
            v-for="(row, rowIndex) in relation.rows"
            :key="`${relation.alias}-${rowIndex}`"
            class="f9-detail__relation-row"
          >
            <dl class="f9-detail__fields">
              <template v-for="field in relation.fields" :key="field.field_id">
                <dt>{{ relationFieldLabel(field) }}</dt>
                <dd :data-relation-field="field.field_id">{{ relationFieldValue(row, field) }}</dd>
              </template>
            </dl>
          </article>
        </div>
      </section>
    </template>
  </div>
</template>

<style scoped>
.f9-detail {
  display: flex;
  flex-direction: column;
  gap: 12px;
}

.f9-detail__title {
  margin: 0;
  font-size: 18px;
}

.f9-detail__section,
.f9-detail__relation {
  border: 1px solid var(--f9-color-border-subtle, #e3e7ee);
  border-radius: 8px;
  padding: 12px;
}

.f9-detail__section-title {
  margin: 0 0 8px;
  font-size: 14px;
}

.f9-detail__fields {
  display: grid;
  grid-template-columns: 140px 1fr;
  gap: 6px 12px;
  margin: 0;
  font-size: 13px;
}

.f9-detail__fields dt {
  color: var(--f9-color-text-secondary, #5b6573);
}

.f9-detail__fields dd {
  margin: 0;
  word-break: break-word;
}

.f9-detail__relation-row + .f9-detail__relation-row {
  border-top: 1px solid var(--f9-color-border-subtle, #e3e7ee);
  margin-top: 8px;
  padding-top: 8px;
}

.f9-detail__relation-empty {
  margin: 0;
  color: var(--f9-color-text-secondary, #5b6573);
  font-size: 13px;
}
</style>
