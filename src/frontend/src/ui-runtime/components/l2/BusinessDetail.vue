<script setup lang="ts">
import { computed } from 'vue';

interface DetailField {
  field_id: string;
  label?: string;
  format?: 'plain_text' | 'money' | 'date' | 'date_time' | 'decimal' | 'number' | 'boolean';
  group?: string;
  group_label?: string;
}

const emit = defineEmits<{ retry: [] }>();

const props = withDefaults(defineProps<{
  binding_id?: string;
  title?: string;
  fields?: DetailField[];
  record?: Record<string, unknown> | null;
  loading?: boolean;
  error?: string | null;
  empty_text?: string;
}>(), {
  fields: () => [],
  record: null,
  loading: false,
  error: null,
  empty_text: '暂无记录',
});

const visibleFields = computed(() => props.fields.filter((field) => field.field_id.length > 0));
const sections = computed(() => {
  const grouped = new Map<string, { id: string; label: string; fields: DetailField[] }>();
  const ungrouped: DetailField[] = [];
  for (const field of visibleFields.value) {
    if (!field.group) { ungrouped.push(field); continue; }
    const entry = grouped.get(field.group) ?? { id: field.group, label: field.group_label ?? field.group, fields: [] };
    entry.fields.push(field);
    grouped.set(field.group, entry);
  }
  return [...grouped.values(), ...(ungrouped.length > 0 ? [{ id: '__ungrouped', label: '', fields: ungrouped }] : [])];
});

function display(value: unknown, format?: DetailField['format']): string {
  if (value === null || value === undefined || value === '') return '—';
  if (format === 'boolean' || typeof value === 'boolean') return value ? '是' : '否';
  if (format === 'money' && typeof value === 'object' && value !== null) {
    const item = value as Record<string, unknown>;
    return [item['amount'], item['currency']].filter((part) => part !== undefined).join(' ');
  }
  if (typeof value === 'object') return JSON.stringify(value);
  return String(value);
}
</script>

<template>
  <section class="f9-business-detail" :data-binding-id="binding_id">
    <header v-if="title" class="f9-business-detail__header"><h2>{{ title }}</h2></header>
    <p v-if="loading" role="status">加载中…</p>
    <section v-else-if="error" class="f9-business-detail__error-state" role="alert">
      <p class="f9-business-detail__error">{{ error }}</p>
      <button type="button" @click="emit('retry')">重试</button>
    </section>
    <p v-else-if="!record" class="f9-business-detail__empty">{{ empty_text }}</p>
    <div v-else class="f9-business-detail__sections">
      <section v-for="section in sections" :key="section.id" class="f9-business-detail__section">
        <h3 v-if="section.label" class="f9-business-detail__group-title">{{ section.label }}</h3>
        <dl class="f9-business-detail__fields">
          <template v-for="field in section.fields" :key="field.field_id">
            <dt>{{ field.label || field.field_id }}</dt>
            <dd :data-detail-field="field.field_id">{{ display(record[field.field_id], field.format) }}</dd>
          </template>
        </dl>
      </section>
    </div>
  </section>
</template>

<style scoped>
.f9-business-detail { display:flex; flex-direction:column; gap:10px; min-width:0; }
.f9-business-detail__header h2 { margin:0; font-size:18px; }
.f9-business-detail__sections { display:flex; flex-direction:column; gap:12px; }
.f9-business-detail__section { border:1px solid var(--f9-color-border-subtle,#e3e7ee); border-radius:8px; padding:12px; }
.f9-business-detail__group-title { margin:0 0 8px; font-size:14px; }
.f9-business-detail__fields { display:grid; grid-template-columns:minmax(100px, 180px) minmax(0,1fr); gap:8px 14px; margin:0; }
.f9-business-detail__fields dt { color:var(--f9-color-text-secondary,#64748b); font-size:13px; }
.f9-business-detail__fields dd { margin:0; overflow-wrap:anywhere; font-size:14px; }
.f9-business-detail__error { color:var(--f9-color-danger,#b91c1c); }
.f9-business-detail__error-state { display:flex; align-items:center; gap:12px; }
.f9-business-detail__empty { color:var(--f9-color-text-secondary,#64748b); }
@media (max-width: 767px) { .f9-business-detail__fields { grid-template-columns:1fr; gap:4px; } .f9-business-detail__fields dd { margin-bottom:8px; } }
</style>
