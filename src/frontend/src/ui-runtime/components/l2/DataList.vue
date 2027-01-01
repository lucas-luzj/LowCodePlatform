<script setup lang="ts">
import { computed, useSlots } from 'vue';
import EmptyState from './EmptyState.vue';
import ErrorState from './ErrorState.vue';
import LoadingState from './LoadingState.vue';
import { formatFieldValue } from './format';
import type { CellFormat } from './format';

interface DataListColumn {
  field_id: string;
  title?: string;
  format?: CellFormat;
}

interface DataListRowAction {
  id: string;
  label: string;
  tone?: 'primary' | 'secondary' | 'danger' | 'ghost';
  disabled?: boolean;
}

const props = withDefaults(
  defineProps<{
    binding_id?: string;
    title?: string;
    columns?: DataListColumn[];
    rows?: Array<Record<string, unknown>>;
    loading?: boolean;
    error?: string | null;
    empty_text?: string;
    loading_text?: string;
    page_size?: number;
    page?: number;
    total_count?: number;
    has_more?: boolean;
    view_mode?: 'auto' | 'table' | 'cards';
    row_key?: string;
    row_actions?: DataListRowAction[];
  }>(),
  {
    columns: () => [],
    rows: () => [],
    loading: false,
    error: null,
    empty_text: '暂无数据',
    loading_text: '加载中…',
    page_size: 20,
    page: 1,
    total_count: 0,
    has_more: false,
    view_mode: 'auto',
    row_key: 'id',
    row_actions: () => [],
  },
);

const emit = defineEmits<{
  'row-click': [payload: { row: Record<string, unknown>; index: number }];
  'row-action': [payload: { action: string; row: Record<string, unknown>; index: number }];
  retry: [];
  'page-change': [page: number];
}>();

const normalizedColumns = computed<DataListColumn[]>(() => {
  if (props.columns.length > 0) {
    return props.columns;
  }
  const firstRow = props.rows[0];
  if (!firstRow) {
    return [];
  }
  return Object.keys(firstRow).map((key) => ({ field_id: key, title: key, format: 'plain_text' }));
});

const slots = useSlots();
const showActions = computed(
  () => Boolean(props.row_actions.length > 0) || Boolean(slots['row-actions']),
);

function rowKey(row: Record<string, unknown>, index: number): string {
  const key = props.row_key ? row[props.row_key] : undefined;
  if (typeof key === 'string' || typeof key === 'number') {
    return String(key);
  }
  return String(index);
}

const canGoPrevious = computed(() => props.page > 1);
const canGoNext = computed(() => props.has_more);

function onPageChange(page: number): void {
  if (page < 1 || page === props.page) return;
  emit('page-change', page);
}

function onRowClick(row: Record<string, unknown>, index: number): void {
  emit('row-click', { row, index });
}

function onRowAction(action: DataListRowAction, row: Record<string, unknown>, index: number): void {
  if (action.disabled) {
    return;
  }
  emit('row-action', { action: action.id, row, index });
}
</script>

<template>
  <section
    class="f9-datalist"
    :class="`f9-datalist--${props.view_mode}`"
    :data-binding-id="props.binding_id"
    :data-page-size="props.page_size"
    :data-page="props.page"
    :data-total-count="props.total_count"
  >
    <header v-if="props.title" class="f9-datalist__header">
      <h3 class="f9-datalist__title">{{ props.title }}</h3>
    </header>

    <LoadingState v-if="props.loading" :label="props.loading_text" />
    <ErrorState
      v-else-if="props.error"
      :message="props.error"
      @retry="emit('retry')"
    />
    <EmptyState v-else-if="props.rows.length === 0" :title="props.empty_text" />
    <template v-else>
      <div class="f9-datalist__table-wrap">
        <table class="f9-datalist__table">
          <thead>
            <tr>
              <th
                v-for="column in normalizedColumns"
                :key="column.field_id"
                scope="col"
                class="f9-datalist__th"
              >
                {{ column.title || column.field_id }}
              </th>
              <th v-if="showActions" scope="col" class="f9-datalist__th f9-datalist__actions-col">
                操作
              </th>
            </tr>
          </thead>
          <tbody>
            <tr
              v-for="(row, index) in props.rows"
              :key="rowKey(row, index)"
              class="f9-datalist__row"
              tabindex="0"
              @click="onRowClick(row, index)"
              @keydown.enter="onRowClick(row, index)"
              @keydown.space.prevent="onRowClick(row, index)"
            >
              <td
                v-for="column in normalizedColumns"
                :key="column.field_id"
                class="f9-datalist__cell"
              >
                <slot
                  :name="`cell-${column.field_id}`"
                  :row="row"
                  :value="row[column.field_id]"
                  :column="column"
                  :index="index"
                >
                  {{ formatFieldValue(row[column.field_id], column.format, props.empty_text) }}
                </slot>
              </td>
              <td v-if="showActions" class="f9-datalist__cell f9-datalist__actions-col">
                <slot name="row-actions" :row="row" :index="index">
                  <button
                    v-for="action in props.row_actions"
                    :key="action.id"
                    type="button"
                    class="f9-datalist__action"
                    :class="`f9-datalist__action--${action.tone || 'secondary'}`"
                    :disabled="action.disabled"
                    @click.stop="onRowAction(action, row, index)"
                  >
                    {{ action.label }}
                  </button>
                </slot>
              </td>
            </tr>
          </tbody>
        </table>
      </div>

      <ul class="f9-datalist__cards">
        <li
          v-for="(row, index) in props.rows"
          :key="rowKey(row, index)"
          class="f9-datalist__card"
          tabindex="0"
          @click="onRowClick(row, index)"
          @keydown.enter="onRowClick(row, index)"
          @keydown.space.prevent="onRowClick(row, index)"
        >
          <dl class="f9-datalist__card-fields">
            <div
              v-for="column in normalizedColumns"
              :key="column.field_id"
              class="f9-datalist__card-field"
            >
              <dt>{{ column.title || column.field_id }}</dt>
              <dd>
                <slot
                  :name="`cell-${column.field_id}`"
                  :row="row"
                  :value="row[column.field_id]"
                  :column="column"
                  :index="index"
                >
                  {{ formatFieldValue(row[column.field_id], column.format, props.empty_text) }}
                </slot>
              </dd>
            </div>
          </dl>
          <div v-if="showActions" class="f9-datalist__card-actions">
            <slot name="row-actions" :row="row" :index="index">
              <button
                v-for="action in props.row_actions"
                :key="action.id"
                type="button"
                class="f9-datalist__action"
                :class="`f9-datalist__action--${action.tone || 'secondary'}`"
                :disabled="action.disabled"
                @click.stop="onRowAction(action, row, index)"
              >
                {{ action.label }}
              </button>
            </slot>
          </div>
        </li>
      </ul>
    </template>

    <footer v-if="props.page > 1 || props.has_more || $slots.pagination" class="f9-datalist__footer">
      <slot name="pagination">
        <button type="button" :disabled="!canGoPrevious || props.loading" @click="onPageChange(props.page - 1)">上一页</button>
        <span>第 {{ props.page }} 页<span v-if="props.total_count > 0"> · 共 {{ props.total_count }} 条</span></span>
        <button type="button" :disabled="!canGoNext || props.loading" @click="onPageChange(props.page + 1)">下一页</button>
      </slot>
    </footer>
  </section>
</template>

<style scoped>
.f9-datalist {
  font-family: var(--f9-font-base);
  color: var(--f9-color-text-primary);
}

.f9-datalist__header {
  margin-bottom: var(--f9-space-sm);
}

.f9-datalist__title {
  margin: 0;
  font-size: var(--f9-font-size-lg);
  font-weight: 600;
}

.f9-datalist__table-wrap {
  overflow-x: auto;
  border: 1px solid var(--f9-color-border-subtle);
  border-radius: var(--f9-radius-md);
}

.f9-datalist__table {
  width: 100%;
  border-collapse: collapse;
  background: var(--f9-color-bg-surface);
}

.f9-datalist__th {
  padding: var(--f9-space-sm) var(--f9-space-md);
  border-bottom: 1px solid var(--f9-color-border-subtle);
  background: var(--f9-color-bg-muted);
  color: var(--f9-color-text-secondary);
  font-size: var(--f9-font-size-sm);
  font-weight: 600;
  text-align: left;
  white-space: nowrap;
}

.f9-datalist__row {
  cursor: pointer;
}

.f9-datalist__row:focus-visible {
  outline: 2px solid var(--f9-color-primary);
  outline-offset: -2px;
}

.f9-datalist__row:hover {
  background: var(--f9-color-bg-muted);
}

.f9-datalist__cell {
  padding: var(--f9-space-sm) var(--f9-space-md);
  border-bottom: 1px solid var(--f9-color-border-subtle);
  font-size: var(--f9-font-size-md);
  vertical-align: middle;
}

.f9-datalist__actions-col {
  width: 1%;
  white-space: nowrap;
}

.f9-datalist__action {
  min-height: var(--f9-density-compact-control-height);
  margin-right: var(--f9-space-xs);
  padding: 0 var(--f9-space-sm);
  border: 1px solid var(--f9-color-border-strong);
  border-radius: var(--f9-radius-sm);
  background: var(--f9-color-bg-surface);
  color: var(--f9-color-primary);
  cursor: pointer;
}

.f9-datalist__action:focus-visible {
  outline: 2px solid var(--f9-color-primary);
  outline-offset: 2px;
}

.f9-datalist__action:disabled {
  cursor: not-allowed;
  opacity: 0.5;
}

.f9-datalist__action--danger {
  color: var(--f9-color-danger);
  border-color: var(--f9-color-danger);
}

.f9-datalist__cards {
  display: none;
  flex-direction: column;
  gap: var(--f9-space-sm);
  margin: 0;
  padding: 0;
  list-style: none;
}

.f9-datalist__card {
  padding: var(--f9-space-md);
  border: 1px solid var(--f9-color-border-subtle);
  border-radius: var(--f9-radius-md);
  background: var(--f9-color-bg-surface);
  cursor: pointer;
}

.f9-datalist__card:focus-visible {
  outline: 2px solid var(--f9-color-primary);
  outline-offset: 2px;
}

.f9-datalist__card-fields {
  display: flex;
  flex-direction: column;
  gap: var(--f9-space-xs);
  margin: 0;
}

.f9-datalist__card-field {
  display: flex;
  justify-content: space-between;
  gap: var(--f9-space-sm);
}

.f9-datalist__card-field dt {
  color: var(--f9-color-text-secondary);
  font-size: var(--f9-font-size-sm);
}

.f9-datalist__card-field dd {
  margin: 0;
  font-size: var(--f9-font-size-md);
  text-align: right;
}

.f9-datalist__card-actions {
  display: flex;
  gap: var(--f9-space-xs);
  margin-top: var(--f9-space-sm);
}

.f9-datalist__footer {
  margin-top: var(--f9-space-md);
}

.f9-datalist--cards .f9-datalist__table-wrap {
  display: none;
}

.f9-datalist--cards .f9-datalist__cards {
  display: flex;
}

.f9-datalist--table .f9-datalist__cards {
  display: none;
}

@media (max-width: 767px) {
  .f9-datalist--auto .f9-datalist__table-wrap {
    display: none;
  }

  .f9-datalist--auto .f9-datalist__cards {
    display: flex;
  }
}
</style>
