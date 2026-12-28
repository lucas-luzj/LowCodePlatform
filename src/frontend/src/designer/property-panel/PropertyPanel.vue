<script setup lang="ts">
import { computed, onBeforeUnmount, reactive, ref, watch } from 'vue';
import type { DataBinding, PropTypeDefinition, Scalar } from '../../shared/contracts';
import { resolveComponent } from '../../ui-runtime/component-registry';
import {
  createUpdateLayoutPropsCommand,
  createUpdateNodePropsCommand,
  createUpdatePagePropsCommand,
  createUpdateViewPropsCommand,
} from '../command-history';
import { validateDesignerDocument } from '../validation';
import type { DesignerDiagnostic, DesignerValidationOptions } from '../validation';
import type { DesignerStore } from '../workbench/store';
import { PAGE_NODE_ID, deepClone } from '../workbench/document-utils';
import type { LayoutContainerType } from '../workbench/node-factory';
import { ADVANCED_PROP_NAMES, LAYOUT_PROP_SCHEMAS, PROP_LABELS } from './schemas';

const props = defineProps<{
  store: DesignerStore;
  validationOptions?: DesignerValidationOptions;
}>();

const version = ref(0);
const unsubscribe = props.store.subscribe(() => {
  version.value += 1;
});
onBeforeUnmount(unsubscribe);

const localErrors = reactive<Record<string, string>>({});

const state = computed(() => {
  void version.value;
  return props.store.getState();
});

const selectedId = computed(() => state.value.selectedNodeId);
const mode = computed(() => state.value.mode);
const document = computed(() => state.value.document);
const info = computed(() => {
  const currentState = state.value;
  return props.store.getNode(currentState.selectedNodeId);
});

watch(selectedId, () => {
  for (const key of Object.keys(localErrors)) {
    delete localErrors[key];
  }
});

const report = computed(() =>
  validateDesignerDocument(document.value, props.validationOptions ?? {}),
);

const nodeDiagnostics = computed<DesignerDiagnostic[]>(() => {
  const id = selectedId.value;
  if (!id) {
    return [];
  }
  return report.value.diagnostics.filter((diagnostic) => diagnostic.nodeId === id);
});

interface FieldDescriptor {
  name: string;
  label: string;
  def: PropTypeDefinition;
  value: unknown;
  advanced: boolean;
}

function makeField(
  name: string,
  def: PropTypeDefinition,
  value: unknown,
  advanced = false,
): FieldDescriptor {
  return {
    name,
    label: PROP_LABELS[name] ?? def.description ?? name,
    def,
    value,
    advanced,
  };
}

const manifestError = computed(() => {
  const current = info.value;
  if (!current || current.kind !== 'component' || !current.layoutNode || current.layoutNode.type !== 'component') {
    return null;
  }
  const ref = current.layoutNode.component;
  const resolution = resolveComponent(ref.component_id, ref.version);
  if (!resolution.ok) {
    return `无法解析组件 Manifest：${ref.component_id}@${ref.version}`;
  }
  return null;
});

const fields = computed<FieldDescriptor[]>(() => {
  const current = info.value;
  if (!current) {
    return [];
  }
  if (current.kind === 'page') {
    const doc = document.value;
    const result: FieldDescriptor[] = [
      makeField('title', { type: 'string', max_length: 200 }, doc.title),
      makeField('description', { type: 'string', format: 'multiline_text', max_length: 4000 }, doc.description),
      makeField('route_path', { type: 'string', pattern: '^/[a-z0-9_\\-/:]*$' }, doc.route?.path),
      makeField('theme', { type: 'string' }, doc.presentation?.theme, true),
      makeField('density', { type: 'enum', enum: ['compact', 'comfortable', 'spacious'] }, doc.presentation?.density, true),
    ];
    return result;
  }
  if (current.kind === 'view') {
    const view = current.view;
    if (!view) {
      return [];
    }
    const dataSource = view.data_source;
    const source = dataSource?.source;
    const result: FieldDescriptor[] = [
      makeField('title', { type: 'string', max_length: 200 }, view.title),
      makeField('description', { type: 'string', format: 'multiline_text', max_length: 2000 }, view.description),
      makeField('binding_id', { type: 'string', max_length: 100 }, dataSource?.binding_id, true),
      makeField(
        'source_type',
        { type: 'enum', enum: ['bqm_query', 'readonly_resource'] },
        source?.type,
        true,
      ),
    ];
    if (source?.type === 'bqm_query') {
      result.push(makeField('query_id', { type: 'string', max_length: 150 }, source.query_id, true));
      result.push(makeField('query_version', { type: 'integer', minimum: 1 }, source.query_version, true));
    }
    if (source?.type === 'readonly_resource') {
      result.push(makeField('resource_id', { type: 'string', max_length: 150 }, source.resource_id, true));
      result.push(
        makeField('resource_version', { type: 'integer', minimum: 1 }, source.resource_version, true),
      );
    }
    return result;
  }
  if (current.kind === 'layout' && current.layoutNode && current.layoutNode.type !== 'component') {
    const schema = LAYOUT_PROP_SCHEMAS[current.layoutNode.type as LayoutContainerType];
    const propsRecord = (current.layoutNode.props ?? {}) as Record<string, unknown>;
    return Object.entries(schema).map(([name, def]) =>
      makeField(name, def, propsRecord[name], ADVANCED_PROP_NAMES.has(name)),
    );
  }
  if (current.kind === 'component' && current.layoutNode && current.layoutNode.type === 'component') {
    const ref = current.layoutNode.component;
    const resolution = resolveComponent(ref.component_id, ref.version);
    if (!resolution.ok) {
      return [];
    }
    const propsRecord = (ref.props ?? {}) as Record<string, unknown>;
    return Object.entries(resolution.entry.manifest.props_schema.properties).map(([name, def]) =>
      makeField(name, def, propsRecord[name], ADVANCED_PROP_NAMES.has(name)),
    );
  }
  return [];
});

const visibleFields = computed(() =>
  fields.value.filter((field) => mode.value === 'professional' || !field.advanced),
);

function fieldDiagnostics(name: string): DesignerDiagnostic[] {
  return nodeDiagnostics.value.filter((diagnostic) => {
    const path = diagnostic.path ?? '';
    return path === `/${name}` || path.endsWith(`/${name}`);
  });
}

function isHighlighted(name: string): boolean {
  const selectedPath = state.value.selectedPropertyPath;
  if (!selectedPath) {
    return false;
  }
  return selectedPath === name || selectedPath.endsWith(`/${name}`);
}

function targetValue(event: Event): string {
  const target = event.target as HTMLInputElement | HTMLTextAreaElement | HTMLSelectElement | null;
  return target?.value ?? '';
}

function targetChecked(event: Event): boolean {
  const target = event.target as HTMLInputElement | null;
  return target?.checked ?? false;
}

function textValue(field: FieldDescriptor): string {
  if (typeof field.value === 'string') {
    return field.value;
  }
  if (field.value === undefined || field.value === null) {
    return '';
  }
  return String(field.value);
}

function numberValue(field: FieldDescriptor): string {
  if (typeof field.value === 'number' && Number.isFinite(field.value)) {
    return String(field.value);
  }
  return '';
}

function booleanValue(field: FieldDescriptor): boolean {
  return field.value === true;
}

function jsonValue(field: FieldDescriptor): string {
  if (field.value === undefined) {
    return '';
  }
  try {
    return JSON.stringify(field.value, null, 2);
  } catch {
    return '';
  }
}

function enumOptions(field: FieldDescriptor): Array<{ index: number; label: string; value: Scalar }> {
  const list = field.def.enum ?? [];
  return list.map((value, index) => ({ index, label: String(value), value }));
}

function enumIndex(field: FieldDescriptor): string {
  const list = field.def.enum ?? [];
  const index = list.findIndex((item) => item === field.value);
  return index >= 0 ? String(index) : '';
}

function isMultiline(field: FieldDescriptor): boolean {
  return field.def.format === 'multiline_text';
}

function updateLayoutProp(name: string, value: unknown): void {
  const id = selectedId.value;
  if (!id) {
    return;
  }
  const current = props.store.getNode(id);
  if (!current?.layoutNode || current.layoutNode.type === 'component') {
    return;
  }
  const next = deepClone((current.layoutNode.props ?? {}) as Record<string, unknown>);
  if (value === undefined) {
    delete next[name];
  } else {
    next[name] = value;
  }
  props.store.dispatch(createUpdateLayoutPropsCommand({ nodeId: id, props: next }));
}

function updateComponentProp(name: string, value: unknown): void {
  const id = selectedId.value;
  if (!id) {
    return;
  }
  const current = props.store.getNode(id);
  if (!current?.layoutNode || current.layoutNode.type !== 'component') {
    return;
  }
  const next = deepClone((current.layoutNode.component.props ?? {}) as Record<string, unknown>);
  if (value === undefined) {
    delete next[name];
  } else {
    next[name] = value;
  }
  props.store.dispatch(createUpdateNodePropsCommand({ nodeId: id, props: next }));
}

function applyPageField(name: string, value: unknown): void {
  const doc = props.store.getState().document;
  if (name === 'title' && typeof value === 'string') {
    props.store.dispatch(createUpdatePagePropsCommand({ props: { title: value } }));
    return;
  }
  if (name === 'description' && typeof value === 'string') {
    props.store.dispatch(createUpdatePagePropsCommand({ props: { description: value } }));
    return;
  }
  if (name === 'route_path' && typeof value === 'string') {
    props.store.dispatch(
      createUpdatePagePropsCommand({ props: { route: { ...doc.route, path: value } } }),
    );
    return;
  }
  if (name === 'theme' && typeof value === 'string') {
    props.store.dispatch(
      createUpdatePagePropsCommand({
        props: { presentation: { ...(doc.presentation ?? {}), theme: value } },
      }),
    );
    return;
  }
  if (name === 'density' && (value === 'compact' || value === 'comfortable' || value === 'spacious')) {
    props.store.dispatch(
      createUpdatePagePropsCommand({
        props: { presentation: { ...(doc.presentation ?? {}), density: value } },
      }),
    );
  }
}

function applyViewField(name: string, value: unknown): void {
  const current = info.value;
  const view = current?.view;
  if (!view) {
    return;
  }
  if (name === 'title') {
    if (typeof value === 'string') {
      props.store.dispatch(createUpdateViewPropsCommand({ viewId: view.view_id, props: { title: value } }));
    }
    return;
  }
  if (name === 'description') {
    if (typeof value === 'string') {
      props.store.dispatch(
        createUpdateViewPropsCommand({ viewId: view.view_id, props: { description: value } }),
      );
    }
    return;
  }
  const dataSource: DataBinding = view.data_source
    ? deepClone(view.data_source)
    : { binding_id: 'binding_1', source: { type: 'bqm_query', query_id: '', query_version: 1 } };
  if (name === 'binding_id') {
    dataSource.binding_id = typeof value === 'string' ? value : '';
  } else if (name === 'source_type') {
    if (value === 'readonly_resource') {
      dataSource.source = {
        type: 'readonly_resource',
        resource_id: dataSource.source.type === 'readonly_resource' ? dataSource.source.resource_id : '',
      };
    } else if (value === 'bqm_query') {
      dataSource.source = {
        type: 'bqm_query',
        query_id: dataSource.source.type === 'bqm_query' ? dataSource.source.query_id : '',
        query_version: dataSource.source.type === 'bqm_query' ? dataSource.source.query_version : 1,
      };
    } else {
      return;
    }
  } else if (name === 'query_id') {
    if (dataSource.source.type !== 'bqm_query' || typeof value !== 'string') {
      return;
    }
    dataSource.source.query_id = value;
  } else if (name === 'query_version') {
    if (dataSource.source.type !== 'bqm_query' || typeof value !== 'number') {
      return;
    }
    dataSource.source.query_version = value;
  } else if (name === 'resource_id') {
    if (dataSource.source.type !== 'readonly_resource' || typeof value !== 'string') {
      return;
    }
    dataSource.source.resource_id = value;
  } else if (name === 'resource_version') {
    if (dataSource.source.type !== 'readonly_resource' || typeof value !== 'number') {
      return;
    }
    dataSource.source.resource_version = value;
  } else {
    return;
  }
  props.store.dispatch(
    createUpdateViewPropsCommand({ viewId: view.view_id, props: { data_source: dataSource } }),
  );
}

function applyField(field: FieldDescriptor, value: unknown): void {
  const current = info.value;
  if (!current) {
    return;
  }
  if (current.kind === 'page') {
    applyPageField(field.name, value);
  } else if (current.kind === 'view') {
    applyViewField(field.name, value);
  } else if (current.kind === 'layout') {
    updateLayoutProp(field.name, value);
  } else if (current.kind === 'component') {
    updateComponentProp(field.name, value);
  }
}

function onTextInput(field: FieldDescriptor, event: Event): void {
  delete localErrors[field.name];
  applyField(field, targetValue(event));
}

function onBooleanChange(field: FieldDescriptor, event: Event): void {
  delete localErrors[field.name];
  applyField(field, targetChecked(event));
}

function onNumberInput(field: FieldDescriptor, event: Event): void {
  const raw = targetValue(event).trim();
  if (raw === '') {
    delete localErrors[field.name];
    if (info.value?.kind === 'layout' || info.value?.kind === 'component') {
      applyField(field, undefined);
    }
    return;
  }
  const numeric = Number(raw);
  if (!Number.isFinite(numeric)) {
    localErrors[field.name] = '请输入合法数字';
    return;
  }
  if (field.def.type === 'integer' && !Number.isInteger(numeric)) {
    localErrors[field.name] = '请输入整数';
    return;
  }
  delete localErrors[field.name];
  applyField(field, numeric);
}

function onEnumChange(field: FieldDescriptor, event: Event): void {
  const raw = targetValue(event);
  delete localErrors[field.name];
  if (raw === '') {
    applyField(field, undefined);
    return;
  }
  const list = field.def.enum ?? [];
  const index = Number(raw);
  if (!Number.isInteger(index) || index < 0 || index >= list.length) {
    return;
  }
  applyField(field, list[index]);
}

function onJsonInput(field: FieldDescriptor, event: Event): void {
  const raw = targetValue(event).trim();
  if (raw === '') {
    delete localErrors[field.name];
    applyField(field, undefined);
    return;
  }
  try {
    const parsed: unknown = JSON.parse(raw);
    delete localErrors[field.name];
    applyField(field, parsed);
  } catch {
    localErrors[field.name] = 'JSON 格式不合法';
  }
}

function isPageNode(): boolean {
  return selectedId.value === PAGE_NODE_ID;
}
</script>

<template>
  <section
    class="f9-property-panel"
    data-testid="property-panel"
    :data-selected-node-id="selectedId ?? ''"
    :data-mode="mode"
    aria-label="属性面板"
  >
    <header class="f9-property-panel__header">
      <strong>属性面板</strong>
      <span class="f9-property-panel__mode" data-mode-label="true">
        {{ mode === 'business' ? '业务人员模式' : '专业人员模式' }}
      </span>
    </header>

    <div v-if="!info" class="f9-property-panel__empty" data-empty-panel="true">
      请在结构树或画布中选择一个节点
    </div>

    <div v-else class="f9-property-panel__body">
      <div class="f9-property-panel__target" :data-target-kind="info.kind">
        <span class="f9-property-panel__kind">{{ info.kind }}</span>
        <span class="f9-property-panel__label">{{ info.label }}</span>
        <code v-if="!isPageNode()" class="f9-property-panel__id">{{ info.nodeId }}</code>
      </div>

      <p v-if="mode === 'business'" class="f9-property-panel__hint" data-mode-hint="true">
        业务人员模式仅展示常用属性；切换到专业人员模式可配置高级布局与绑定属性。
      </p>

      <div v-if="manifestError" class="f9-property-panel__manifest-error" data-manifest-error="true">
        {{ manifestError }}
      </div>

      <div class="f9-property-panel__fields">
        <div
          v-for="field in visibleFields"
          :key="field.name"
          class="f9-prop-field"
          :class="{
            'f9-prop-field--highlighted': isHighlighted(field.name),
            'f9-prop-field--error': fieldDiagnostics(field.name).length > 0,
          }"
          :data-field="field.name"
          :data-advanced="field.advanced ? 'true' : undefined"
          :data-highlighted="isHighlighted(field.name) ? 'true' : undefined"
        >
          <label class="f9-prop-field__label" :for="`prop-${field.name}`">{{ field.label }}</label>

          <input
            v-if="field.def.type === 'boolean'"
            :id="`prop-${field.name}`"
            type="checkbox"
            :data-prop="field.name"
            :checked="booleanValue(field)"
            @change="onBooleanChange(field, $event)"
          />
          <select
            v-else-if="field.def.type === 'enum'"
            :id="`prop-${field.name}`"
            :data-prop="field.name"
            :value="enumIndex(field)"
            @change="onEnumChange(field, $event)"
          >
            <option value="">（未设置）</option>
            <option v-for="option in enumOptions(field)" :key="option.index" :value="String(option.index)">
              {{ option.label }}
            </option>
          </select>
          <textarea
            v-else-if="field.def.type === 'array' || field.def.type === 'object' || field.def.type === 'union'"
            :id="`prop-${field.name}`"
            :data-prop="field.name"
            rows="2"
            :value="jsonValue(field)"
            @input="onJsonInput(field, $event)"
          />
          <textarea
            v-else-if="isMultiline(field)"
            :id="`prop-${field.name}`"
            :data-prop="field.name"
            rows="2"
            :value="textValue(field)"
            @input="onTextInput(field, $event)"
          />
          <input
            v-else-if="field.def.type === 'number' || field.def.type === 'integer'"
            :id="`prop-${field.name}`"
            type="number"
            :data-prop="field.name"
            :value="numberValue(field)"
            @input="onNumberInput(field, $event)"
          />
          <input
            v-else
            :id="`prop-${field.name}`"
            type="text"
            :data-prop="field.name"
            :value="textValue(field)"
            @input="onTextInput(field, $event)"
          />

          <p v-if="localErrors[field.name]" class="f9-prop-field__local-error" data-field-error="true">
            {{ localErrors[field.name] }}
          </p>
          <p
            v-for="(diagnostic, index) in fieldDiagnostics(field.name)"
            :key="`${diagnostic.code}-${index}`"
            class="f9-prop-field__diagnostic"
            data-field-diagnostic="true"
            :data-diagnostic-code="diagnostic.code"
          >
            {{ diagnostic.message }}
          </p>
        </div>
      </div>

      <section v-if="nodeDiagnostics.length > 0" class="f9-property-panel__diagnostics" data-panel-diagnostics="true">
        <h4>当前节点诊断（{{ nodeDiagnostics.length }}）</h4>
        <ul>
          <li
            v-for="(diagnostic, index) in nodeDiagnostics"
            :key="`${diagnostic.code}-${index}`"
            :data-diagnostic-code="diagnostic.code"
            :data-diagnostic-level="diagnostic.level"
            :data-diagnostic-path="diagnostic.path"
          >
            <code>{{ diagnostic.code }}</code>
            <span>{{ diagnostic.message }}</span>
            <span v-if="diagnostic.path" class="f9-property-panel__path">{{ diagnostic.path }}</span>
          </li>
        </ul>
      </section>
    </div>
  </section>
</template>

<style scoped>
.f9-property-panel {
  display: flex;
  flex-direction: column;
  gap: 8px;
  font-family: var(--f9-font-base, sans-serif);
  font-size: 13px;
  overflow: auto;
}

.f9-property-panel__header {
  display: flex;
  justify-content: space-between;
  align-items: center;
  font-size: 12px;
  color: var(--f9-color-text-secondary, #6b7280);
}

.f9-property-panel__mode {
  padding: 1px 6px;
  border-radius: 10px;
  background: var(--f9-color-bg-subtle, #f3f4f6);
}

.f9-property-panel__empty,
.f9-property-panel__hint {
  color: var(--f9-color-text-secondary, #6b7280);
  font-size: 12px;
  margin: 0;
}

.f9-property-panel__target {
  display: flex;
  gap: 6px;
  align-items: center;
  padding: 4px 0;
  border-bottom: 1px solid var(--f9-color-border-subtle, #e5e7eb);
}

.f9-property-panel__kind {
  font-size: 11px;
  color: var(--f9-color-text-secondary, #6b7280);
}

.f9-property-panel__label {
  font-weight: 600;
}

.f9-property-panel__id {
  font-size: 11px;
  color: var(--f9-color-text-secondary, #6b7280);
}

.f9-property-panel__manifest-error {
  padding: 6px;
  border: 1px solid #fca5a5;
  background: #fef2f2;
  color: #991b1b;
  border-radius: 4px;
}

.f9-property-panel__fields {
  display: flex;
  flex-direction: column;
  gap: 8px;
}

.f9-prop-field {
  display: flex;
  flex-direction: column;
  gap: 3px;
  padding: 4px;
  border-radius: 4px;
}

.f9-prop-field--highlighted {
  background: #fef9c3;
  outline: 1px solid #eab308;
}

.f9-prop-field--error input,
.f9-prop-field--error select,
.f9-prop-field--error textarea {
  border-color: #ef4444;
}

.f9-prop-field__label {
  font-size: 12px;
  color: var(--f9-color-text-secondary, #374151);
}

.f9-prop-field input[type='text'],
.f9-prop-field input[type='number'],
.f9-prop-field select,
.f9-prop-field textarea {
  padding: 4px 6px;
  border: 1px solid var(--f9-color-border-strong, #d1d5db);
  border-radius: 4px;
  font-size: 12px;
  font-family: inherit;
}

.f9-prop-field__local-error,
.f9-prop-field__diagnostic {
  margin: 0;
  font-size: 11px;
  color: #b91c1c;
}

.f9-property-panel__diagnostics {
  border-top: 1px solid var(--f9-color-border-subtle, #e5e7eb);
  padding-top: 6px;
}

.f9-property-panel__diagnostics h4 {
  margin: 0 0 4px;
  font-size: 12px;
}

.f9-property-panel__diagnostics ul {
  margin: 0;
  padding-left: 16px;
  display: flex;
  flex-direction: column;
  gap: 4px;
  font-size: 11px;
  color: #b91c1c;
}

.f9-property-panel__path {
  display: block;
  font-family: monospace;
  color: var(--f9-color-text-secondary, #6b7280);
}
</style>
