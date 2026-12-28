<script setup lang="ts">
import { computed, onBeforeUnmount, onMounted, ref, watch } from 'vue';
import type { CSSProperties } from 'vue';
import type {
  BqmFilterOperator,
  BqmSortSpec,
  ListDataSource,
  ListRecord,
  LoadStatus,
} from '../data-adapters';
import {
  BQM_FILTER_OPERATORS,
  DataEmptyState,
  DataErrorState,
  DataLoadingState,
  formatFieldValue,
  isBqmFilterOperator,
} from '../data-adapters';
import type {
  ListColumnDefinition,
  ListDefinition,
  ListFilterDefinition,
  ListFilterState,
  ListRowActionDefinition,
  ListState,
} from './types';
import { readableColumns } from './bqm-builder';
import type { ReadableListColumn } from './bqm-builder';
import { useList } from './list-controller';

const props = withDefaults(
  defineProps<{
    definition: ListDefinition;
    dataSource: ListDataSource;
    initialState?: Partial<ListState>;
    viewportWidth?: number;
    autoLoad?: boolean;
  }>(),
  { initialState: undefined, viewportWidth: undefined, autoLoad: true },
);

const emit = defineEmits<{
  (event: 'row-action', payload: { action: ListRowActionDefinition; record: ListRecord }): void;
  (event: 'state-change', status: LoadStatus): void;
}>();

interface FilterDraft {
  field_id: string;
  label: string;
  operator: BqmFilterOperator;
  value: string;
  operators: BqmFilterOperator[];
}

function fieldTitle(fieldId: string): string {
  const field = props.definition.entity_fields.find((item) => item.field_id === fieldId);
  return field?.name && field.name.trim().length > 0 ? field.name : fieldId;
}

function buildFilterDrafts(): FilterDraft[] {
  return (props.definition.filters ?? []).map((filter: ListFilterDefinition) => {
    const operators = (filter.operators ?? [...BQM_FILTER_OPERATORS]).filter(isBqmFilterOperator);
    const defaultOperator =
      filter.default_operator && operators.includes(filter.default_operator)
        ? filter.default_operator
        : (operators[0] ?? 'eq');
    return {
      field_id: filter.field_id,
      label: filter.label ?? fieldTitle(filter.field_id),
      operator: defaultOperator,
      value: '',
      operators,
    };
  });
}

const controller = useList({
  definition: props.definition,
  dataSource: props.dataSource,
  initialState: props.initialState,
});
const {
  status,
  error,
  items,
  page,
  pageSize,
  totalCount,
  hasMore,
  sort,
  filters,
  nextCursor,
  load,
  retry,
  refresh,
  cancel,
  nextPage,
  prevPage,
  toggleSort,
  setSort,
} = controller;

const columns = computed<ReadableListColumn[]>(() => readableColumns(props.definition));
const rowActions = computed<ListRowActionDefinition[]>(() => props.definition.row_actions);
const filterDrafts = ref<FilterDraft[]>(buildFilterDrafts());
const windowWidth = ref<number>(typeof window !== 'undefined' ? window.innerWidth : 1024);

const effectiveWidth = computed(() => props.viewportWidth ?? windowWidth.value);
const isNarrow = computed(() => effectiveWidth.value < 768);
const viewMode = computed<'table' | 'card'>(() => {
  const modes = props.definition.view_modes;
  if (isNarrow.value && modes.includes('card')) {
    return 'card';
  }
  if (modes.includes(props.definition.default_view_mode)) {
    return props.definition.default_view_mode;
  }
  if (modes.includes('table')) {
    return 'table';
  }
  return 'card';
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

const canPrev = computed(() => {
  if (props.definition.pagination.mode === 'cursor') {
    return false;
  }
  return page.value > 1 && status.value !== 'loading';
});

const canNext = computed(() => {
  if (status.value === 'loading') {
    return false;
  }
  if (props.definition.pagination.mode === 'cursor') {
    return hasMore.value;
  }
  if (hasMore.value) {
    return true;
  }
  if (totalCount.value === null) {
    return false;
  }
  return page.value * pageSize.value < totalCount.value;
});

function updateWidth(): void {
  if (typeof window !== 'undefined') {
    windowWidth.value = window.innerWidth;
  }
}

function onWindowResize(): void {
  updateWidth();
}

function columnTitle(col: ReadableListColumn): string {
  if (col.column.title && col.column.title.length > 0) {
    return col.column.title;
  }
  const name = col.field.name;
  return name && name.trim().length > 0 ? name : col.column.field_id;
}

function defaultFormat(col: ReadableListColumn): ListColumnDefinition['format'] {
  if (col.column.format) {
    return col.column.format;
  }
  switch (col.field.type) {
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

function formatCell(record: ListRecord, col: ReadableListColumn): string {
  const value = record.data[col.column.field_id];
  return formatFieldValue(value, defaultFormat(col));
}

function columnStyle(column: ListColumnDefinition): CSSProperties {
  if (!column.width) {
    return {};
  }
  if (column.width.strategy === 'fixed' || column.width.strategy === 'min') {
    const px = `${column.width.value ?? 120}px`;
    return column.width.strategy === 'fixed' ? { width: px } : { minWidth: px };
  }
  return {};
}

function sortDirection(fieldId: string): 'asc' | 'desc' | null {
  const entry = sort.value.find((item: BqmSortSpec) => item.field_id === fieldId);
  return entry ? entry.direction : null;
}

function sortIndicator(fieldId: string): string {
  const direction = sortDirection(fieldId);
  if (direction === 'asc') {
    return '↑';
  }
  if (direction === 'desc') {
    return '↓';
  }
  return '↕';
}

function cardTitleField(): string | undefined {
  if (props.definition.card?.title_field) {
    return props.definition.card.title_field;
  }
  return columns.value[0]?.column.field_id;
}

function cardSubtitleField(): string | undefined {
  return props.definition.card?.subtitle_field;
}

function cardTitle(record: ListRecord): string {
  const fieldId = cardTitleField();
  if (!fieldId) {
    return record.id;
  }
  const value = record.data[fieldId];
  return value === undefined || value === null ? record.id : formatFieldValue(value);
}

function cardSubtitle(record: ListRecord): string {
  const fieldId = cardSubtitleField();
  if (!fieldId) {
    return '';
  }
  const value = record.data[fieldId];
  return value === undefined || value === null ? '' : formatFieldValue(value);
}

function coerceValue(fieldId: string, raw: string): unknown {
  const field = props.definition.entity_fields.find((item) => item.field_id === fieldId);
  if (!field) {
    return raw;
  }
  if (
    field.type === 'integer' ||
    field.type === 'decimal' ||
    field.type === 'money' ||
    field.type === 'quantity'
  ) {
    const parsed = Number(raw);
    return Number.isFinite(parsed) ? parsed : raw;
  }
  if (field.type === 'boolean') {
    return raw === 'true' || raw === '1';
  }
  return raw;
}

function draftToFilter(draft: FilterDraft): ListFilterState | null {
  const raw = draft.value.trim();
  if (draft.operator === 'is_null' || draft.operator === 'is_not_null') {
    return { field_id: draft.field_id, operator: draft.operator };
  }
  if (raw.length === 0) {
    return null;
  }
  if (draft.operator === 'in' || draft.operator === 'not_in') {
    const values = raw
      .split(',')
      .map((item) => item.trim())
      .filter((item) => item.length > 0)
      .map((item) => coerceValue(draft.field_id, item));
    if (values.length === 0) {
      return null;
    }
    return { field_id: draft.field_id, operator: draft.operator, values };
  }
  if (draft.operator === 'between') {
    const parts = raw
      .split(',')
      .map((item) => item.trim())
      .filter((item) => item.length > 0);
    if (parts.length !== 2) {
      return null;
    }
    return {
      field_id: draft.field_id,
      operator: draft.operator,
      values: parts.map((item) => coerceValue(draft.field_id, item)),
    };
  }
  return {
    field_id: draft.field_id,
    operator: draft.operator,
    value: coerceValue(draft.field_id, raw),
  };
}

async function applyFilters(): Promise<void> {
  const next: ListFilterState[] = [];
  for (const draft of filterDrafts.value) {
    const built = draftToFilter(draft);
    if (built) {
      next.push(built);
    }
  }
  filters.value = next;
  page.value = 1;
  nextCursor.value = null;
  await load();
}

async function clearFilters(): Promise<void> {
  for (const draft of filterDrafts.value) {
    draft.value = '';
    const operators = draft.operators;
    const filterDef = props.definition.filters.find((item) => item.field_id === draft.field_id);
    if (filterDef?.default_operator && operators.includes(filterDef.default_operator)) {
      draft.operator = filterDef.default_operator;
    } else if (operators[0]) {
      draft.operator = operators[0];
    }
  }
  filters.value = [];
  page.value = 1;
  nextCursor.value = null;
  await load();
}

function onRowAction(action: ListRowActionDefinition, record: ListRecord): void {
  emit('row-action', { action, record });
}

watch(status, (value) => {
  emit('state-change', value);
});

watch(
  () => props.definition,
  () => {
    filterDrafts.value = buildFilterDrafts();
    if (props.autoLoad) {
      void load();
    }
  },
);

onMounted(() => {
  updateWidth();
  if (typeof window !== 'undefined') {
    window.addEventListener('resize', onWindowResize);
  }
  if (props.autoLoad) {
    void load();
  }
});

onBeforeUnmount(() => {
  if (typeof window !== 'undefined') {
    window.removeEventListener('resize', onWindowResize);
  }
  cancel();
});

defineExpose({
  controller,
  load,
  refresh,
  retry,
  setSort,
  toggleSort,
  nextPage,
  prevPage,
  applyFilters,
  clearFilters,
});
</script>

<template>
  <div class="f9-list" :class="[`f9-list--${viewMode}`, `f9-list--${status}`]" :data-view-mode="viewMode" :data-status="status">
    <header v-if="definition.title" class="f9-list__header">
      <h2 class="f9-list__title">{{ definition.title }}</h2>
    </header>

    <form v-if="filterDrafts.length > 0" class="f9-list__filters" @submit.prevent="applyFilters">
      <div v-for="draft in filterDrafts" :key="draft.field_id" class="f9-list__filter">
        <label :for="`f9-filter-${draft.field_id}`">{{ draft.label }}</label>
        <select v-model="draft.operator" :aria-label="`${draft.label} 操作符`" :data-filter-operator="draft.field_id">
          <option v-for="op in draft.operators" :key="op" :value="op">{{ op }}</option>
        </select>
        <input
          :id="`f9-filter-${draft.field_id}`"
          v-model="draft.value"
          type="text"
          :placeholder="draft.label"
          :data-filter-value="draft.field_id"
        />
      </div>
      <div class="f9-list__filter-actions">
        <button type="submit">筛选</button>
        <button type="button" @click="clearFilters">清空</button>
      </div>
    </form>

    <DataLoadingState v-if="status === 'loading'" label="列表加载中…" />
    <DataEmptyState v-else-if="status === 'empty'" title="暂无数据" description="当前筛选条件下没有匹配记录" />
    <DataErrorState
      v-else-if="status === 'error' || status === 'forbidden' || status === 'conflict'"
      :error="error"
      :status="errorStatus"
      @retry="retry"
    />
    <template v-else>
      <table v-if="viewMode === 'table'" class="f9-list__table">
        <thead>
          <tr>
            <th v-for="col in columns" :key="col.column.field_id" :style="columnStyle(col.column)">
              <button
                v-if="col.column.sortable"
                type="button"
                class="f9-list__sort"
                :data-sort-field="col.column.field_id"
                @click="toggleSort(col.column.field_id)"
              >
                {{ columnTitle(col) }}
                <span class="f9-list__sort-indicator">{{ sortIndicator(col.column.field_id) }}</span>
              </button>
              <span v-else>{{ columnTitle(col) }}</span>
            </th>
            <th v-if="rowActions.length > 0" class="f9-list__actions-head">操作</th>
          </tr>
        </thead>
        <tbody>
          <tr v-for="record in items" :key="record.id" class="f9-list__row" :data-record-id="record.id">
            <td v-for="col in columns" :key="col.column.field_id">{{ formatCell(record, col) }}</td>
            <td v-if="rowActions.length > 0" class="f9-list__actions">
              <button
                v-for="action in rowActions"
                :key="action.action_id"
                type="button"
                class="f9-list__action"
                :data-action-id="action.action_id"
                @click="onRowAction(action, record)"
              >
                {{ action.label }}
              </button>
            </td>
          </tr>
        </tbody>
      </table>

      <div v-else class="f9-list__cards">
        <article v-for="record in items" :key="record.id" class="f9-list__card" :data-record-id="record.id">
          <header class="f9-list__card-header">
            <h3 class="f9-list__card-title">{{ cardTitle(record) }}</h3>
            <p v-if="cardSubtitle(record)" class="f9-list__card-subtitle">{{ cardSubtitle(record) }}</p>
          </header>
          <dl class="f9-list__card-fields">
            <template v-for="col in columns" :key="col.column.field_id">
              <dt>{{ columnTitle(col) }}</dt>
              <dd>{{ formatCell(record, col) }}</dd>
            </template>
          </dl>
          <footer v-if="rowActions.length > 0" class="f9-list__card-actions">
            <button
              v-for="action in rowActions"
              :key="action.action_id"
              type="button"
              class="f9-list__action"
              :data-action-id="action.action_id"
              @click="onRowAction(action, record)"
            >
              {{ action.label }}
            </button>
          </footer>
        </article>
      </div>

      <footer class="f9-list__pagination">
        <span class="f9-list__page-info">
          第 {{ page }} 页 · 每页 {{ pageSize }} 条
          <template v-if="totalCount !== null"> · 共 {{ totalCount }} 条</template>
        </span>
        <div class="f9-list__pager">
          <button v-if="definition.pagination.mode === 'offset'" type="button" :disabled="!canPrev" @click="prevPage">
            上一页
          </button>
          <button type="button" :disabled="!canNext" @click="nextPage">
            {{ definition.pagination.mode === 'cursor' ? '加载更多' : '下一页' }}
          </button>
        </div>
      </footer>
    </template>
  </div>
</template>

<style scoped>
.f9-list {
  display: flex;
  flex-direction: column;
  gap: 12px;
}

.f9-list__header {
  display: flex;
  align-items: center;
  justify-content: space-between;
}

.f9-list__title {
  margin: 0;
  font-size: 18px;
}

.f9-list__filters {
  display: flex;
  flex-wrap: wrap;
  gap: 8px;
  align-items: flex-end;
}

.f9-list__filter {
  display: flex;
  flex-direction: column;
  gap: 4px;
  font-size: 12px;
}

.f9-list__filter-actions {
  display: flex;
  gap: 8px;
}

.f9-list__table {
  width: 100%;
  border-collapse: collapse;
  font-size: 13px;
}

.f9-list__table th,
.f9-list__table td {
  padding: 8px;
  border-bottom: 1px solid var(--f9-color-border-subtle, #e3e7ee);
  text-align: left;
  vertical-align: top;
}

.f9-list__sort {
  border: none;
  background: transparent;
  padding: 0;
  font: inherit;
  font-weight: 600;
  cursor: pointer;
}

.f9-list__cards {
  display: grid;
  grid-template-columns: 1fr;
  gap: 12px;
}

.f9-list__card {
  border: 1px solid var(--f9-color-border-subtle, #e3e7ee);
  border-radius: 8px;
  padding: 12px;
  background: var(--f9-color-bg-surface, #ffffff);
}

.f9-list__card-title {
  margin: 0 0 4px;
  font-size: 15px;
}

.f9-list__card-subtitle {
  margin: 0;
  color: var(--f9-color-text-secondary, #5b6573);
  font-size: 12px;
}

.f9-list__card-fields {
  display: grid;
  grid-template-columns: auto 1fr;
  gap: 4px 12px;
  margin: 12px 0;
  font-size: 13px;
}

.f9-list__card-fields dt {
  color: var(--f9-color-text-secondary, #5b6573);
}

.f9-list__card-fields dd {
  margin: 0;
}

.f9-list__pagination {
  display: flex;
  align-items: center;
  justify-content: space-between;
  gap: 12px;
  font-size: 13px;
}

.f9-list__pager {
  display: flex;
  gap: 8px;
}
</style>
