<script setup lang="ts">
import { computed, onBeforeUnmount, ref } from 'vue';
import type { UiDefinition } from '../../shared/contracts';
import { createAddNodeCommand } from '../command-history';
import type { CommandExecutionResult } from '../command-history';
import DesignCanvas from '../canvas/DesignCanvas.vue';
import { NEW_NODE_DRAG_MIME, serializeNewNodeSpec } from '../canvas/drop';
import PreviewPanel from '../preview/PreviewPanel.vue';
import PropertyPanel from '../property-panel/PropertyPanel.vue';
import StructureTree from '../structure-tree/StructureTree.vue';
import { addViewToTree, resolveDefaultParentId } from '../structure-tree/actions';
import { validateDesignerDocument } from '../validation';
import type { DesignerDiagnostic, DesignerValidationOptions, DesignerValidationReport } from '../validation';
import { createNodeFromSpec } from './node-factory';
import type { PaletteNodeSpec } from './node-factory';
import { createDesignerState } from './store';
import type { DesignerMode, DesignerStore, SaveConflict, SaveError, SaveFn, SaveOutcome } from './store';

const props = withDefaults(
  defineProps<{
    store?: DesignerStore;
    initialDocument?: UiDefinition;
    initialRevision?: number;
    mode?: DesignerMode;
    saveFn?: SaveFn | null;
    validationOptions?: DesignerValidationOptions;
    title?: string;
  }>(),
  { title: '可视化设计器工作台' },
);

const emit = defineEmits<{
  save: [payload: { document: UiDefinition; base_revision: number }];
  saved: [result: { revision: number }];
  conflict: [conflict: SaveConflict];
  error: [error: SaveError];
  select: [nodeId: string | null];
  validate: [report: DesignerValidationReport];
  'mode-change': [mode: DesignerMode];
}>();

const store: DesignerStore =
  props.store ??
  createDesignerState({
    ...(props.initialDocument ? { document: props.initialDocument } : {}),
    ...(props.initialRevision !== undefined ? { revision: props.initialRevision } : {}),
    ...(props.mode ? { mode: props.mode } : {}),
  });

const version = ref(0);
const unsubscribe = store.subscribe(() => {
  version.value += 1;
});
onBeforeUnmount(unsubscribe);

const state = computed(() => {
  void version.value;
  return store.getState();
});

const validationReport = computed(() => {
  void version.value;
  return validateDesignerDocument(state.value.document, props.validationOptions ?? {});
});

const diagnostics = computed<DesignerDiagnostic[]>(() => validationReport.value.diagnostics);
const showPreview = ref(false);
const saving = ref(false);
const saveStatus = ref('');

interface PaletteItem {
  key: string;
  label: string;
  action?: 'add-view';
  spec?: PaletteNodeSpec;
}

const paletteItems: PaletteItem[] = [
  { key: 'add-view', label: '添加视图', action: 'add-view' },
  { key: 'add-stack', label: 'Stack 容器', spec: { kind: 'layout', layoutType: 'stack' } },
  { key: 'add-grid', label: 'Grid 容器', spec: { kind: 'layout', layoutType: 'grid' } },
  { key: 'add-flex', label: 'Flex 容器', spec: { kind: 'layout', layoutType: 'flex' } },
  {
    key: 'add-text',
    label: '文本',
    spec: { kind: 'component', componentId: 'core.text', version: '1.0.0', props: { text: '文本' } },
  },
  {
    key: 'add-button',
    label: '按钮',
    spec: { kind: 'component', componentId: 'core.button', version: '1.0.0', props: { label: '按钮' } },
  },
  {
    key: 'add-input',
    label: '输入框',
    spec: { kind: 'component', componentId: 'core.input', version: '1.0.0', props: { label: '输入项' } },
  },
  {
    key: 'add-select',
    label: '下拉选择',
    spec: {
      kind: 'component',
      componentId: 'core.select',
      version: '1.0.0',
      props: { label: '选择项', options: [] },
    },
  },
  {
    key: 'add-date',
    label: '日期选择',
    spec: {
      kind: 'component',
      componentId: 'core.date_picker',
      version: '1.0.0',
      props: { label: '日期' },
    },
  },
  {
    key: 'add-alert',
    label: '提示',
    spec: {
      kind: 'component',
      componentId: 'core.alert',
      version: '1.0.0',
      props: { message: '提示信息' },
    },
  },
];

function handlePaletteAdd(item: PaletteItem): CommandExecutionResult {
  if (item.action === 'add-view') {
    return addViewToTree(store);
  }
  if (!item.spec) {
    return { ok: false, diagnostics: [{ severity: 'error', code: 'INVALID_PALETTE_ITEM', message: '无效的组件项' }] };
  }
  const parentId = resolveDefaultParentId(store);
  const node = createNodeFromSpec(item.spec);
  return store.dispatch(createAddNodeCommand({ parentId, node }));
}

function onPaletteDragStart(item: PaletteItem, event: DragEvent): void {
  if (!item.spec) {
    event.preventDefault();
    return;
  }
  event.dataTransfer?.setData(NEW_NODE_DRAG_MIME, serializeNewNodeSpec(item.spec));
  if (event.dataTransfer) {
    event.dataTransfer.effectAllowed = 'copy';
  }
}

function setMode(mode: DesignerMode): void {
  store.setMode(mode);
  emit('mode-change', mode);
}

function runValidation(): DesignerValidationReport {
  const report = validateDesignerDocument(store.getState().document, props.validationOptions ?? {});
  emit('validate', report);
  return report;
}

function locateDiagnostic(diagnostic: DesignerDiagnostic): void {
  if (diagnostic.nodeId && store.getNode(diagnostic.nodeId)) {
    store.selectNode(diagnostic.nodeId, diagnostic.propertyPath ?? null);
    emit('select', diagnostic.nodeId);
    return;
  }
  store.selectNode(null);
  emit('select', null);
}

async function save(overrideSaveFn?: SaveFn): Promise<SaveOutcome | null> {
  const fn = overrideSaveFn ?? props.saveFn ?? null;
  if (!fn) {
    saveStatus.value = '未配置保存回调（由 C6 API 接入）';
    return null;
  }
  saving.value = true;
  saveStatus.value = '保存中...';
  const baseRevision = store.getState().base_revision;
  emit('save', { document: store.serialize(), base_revision: baseRevision });
  const outcome = await store.save(baseRevision, fn);
  saving.value = false;
  if (outcome.ok) {
    saveStatus.value = `已保存（revision ${outcome.revision}）`;
    emit('saved', { revision: outcome.revision });
  } else if ('conflict' in outcome) {
    saveStatus.value = `保存冲突：${outcome.conflict.message}`;
    emit('conflict', outcome.conflict);
  } else {
    saveStatus.value = `保存失败：${outcome.error.message}`;
    emit('error', outcome.error);
  }
  return outcome;
}

function getStore(): DesignerStore {
  return store;
}

defineExpose({
  getStore,
  save,
  runValidation,
  locateDiagnostic,
  getDiagnostics: () => diagnostics.value,
  serialize: () => store.serialize(),
});
</script>

<template>
  <div class="f9-workbench" data-testid="designer-workbench">
    <header class="f9-workbench__toolbar" data-testid="workbench-toolbar">
      <div class="f9-workbench__brand">
        <strong>{{ title }}</strong>
        <span class="f9-workbench__meta" data-dirty="true" :data-dirty-state="state.dirty ? 'true' : 'false'">
          {{ state.dirty ? '● 未保存' : '已保存' }}
        </span>
        <span class="f9-workbench__meta" data-base-revision="true">{{ state.base_revision }}</span>
      </div>

      <div class="f9-workbench__actions">
        <button
          type="button"
          data-action="undo"
          :disabled="!state.canUndo"
          @click="store.undo()"
        >
          撤销
        </button>
        <button
          type="button"
          data-action="redo"
          :disabled="!state.canRedo"
          @click="store.redo()"
        >
          重做
        </button>
        <button
          type="button"
          data-action="preview"
          :aria-pressed="showPreview"
          @click="showPreview = !showPreview"
        >
          {{ showPreview ? '关闭预览' : '预览' }}
        </button>
        <button type="button" data-action="validate" @click="runValidation()">校验</button>
        <button type="button" data-action="save" :disabled="saving" @click="save()">保存</button>
        <span class="f9-workbench__divider" />
        <button
          type="button"
          data-action="mode-business"
          :class="{ 'f9-workbench__mode--active': state.mode === 'business' }"
          :aria-pressed="state.mode === 'business'"
          @click="setMode('business')"
        >
          业务人员模式
        </button>
        <button
          type="button"
          data-action="mode-professional"
          :class="{ 'f9-workbench__mode--active': state.mode === 'professional' }"
          :aria-pressed="state.mode === 'professional'"
          @click="setMode('professional')"
        >
          专业人员模式
        </button>
      </div>
    </header>

    <div v-if="state.lastConflict" class="f9-workbench__conflict" role="alert" data-conflict="true">
      <strong>保存冲突（未覆盖服务器版本）</strong>
      <span>{{ state.lastConflict.message }}</span>
      <span data-conflict-base-revision="true">base_revision={{ state.lastConflict.base_revision }}</span>
      <span
        v-if="state.lastConflict.server_revision !== undefined"
        data-conflict-server-revision="true"
      >
        server_revision={{ state.lastConflict.server_revision }}
      </span>
    </div>

    <div class="f9-workbench__main">
      <aside class="f9-workbench__left" data-testid="workbench-left">
        <section class="f9-workbench__palette" data-testid="designer-palette">
          <header class="f9-workbench__panel-title">组件面板</header>
          <div class="f9-workbench__palette-grid">
            <button
              v-for="item in paletteItems"
              :key="item.key"
              type="button"
              class="f9-workbench__palette-item"
              :data-palette-item="item.key"
              :draggable="item.spec !== undefined"
              @click="handlePaletteAdd(item)"
              @dragstart="onPaletteDragStart(item, $event)"
            >
              {{ item.label }}
            </button>
          </div>
        </section>
        <StructureTree :store="store" />
      </aside>

      <main class="f9-workbench__center" data-testid="workbench-center">
        <PreviewPanel v-if="showPreview" :store="store" :validation-options="validationOptions" />
        <DesignCanvas v-else :store="store" />
      </main>

      <aside class="f9-workbench__right" data-testid="workbench-right">
        <PropertyPanel :store="store" :validation-options="validationOptions" />
      </aside>
    </div>

    <footer class="f9-workbench__footer" data-testid="workbench-diagnostics">
      <div class="f9-workbench__status">
        <span data-save-status="true">{{ saveStatus || '就绪' }}</span>
        <span data-validation-summary="true">
          错误 {{ validationReport.errorCount }} / 警告 {{ validationReport.warningCount }} / 信息
          {{ validationReport.infoCount }}
        </span>
      </div>
      <ul v-if="diagnostics.length > 0" class="f9-workbench__diagnostics">
        <li
          v-for="(diagnostic, index) in diagnostics"
          :key="`${diagnostic.code}-${diagnostic.path}-${index}`"
          class="f9-workbench__diagnostic"
          :class="`f9-workbench__diagnostic--${diagnostic.level}`"
          :data-diagnostic-code="diagnostic.code"
          :data-diagnostic-level="diagnostic.level"
          :data-diagnostic-path="diagnostic.path"
          :data-diagnostic-node-id="diagnostic.nodeId ?? ''"
          tabindex="0"
          @click="locateDiagnostic(diagnostic)"
          @keydown.enter.prevent="locateDiagnostic(diagnostic)"
        >
          <span class="f9-workbench__diagnostic-level">{{ diagnostic.level }}</span>
          <code>{{ diagnostic.code }}</code>
          <span>{{ diagnostic.message }}</span>
          <span v-if="diagnostic.path" class="f9-workbench__diagnostic-path">{{ diagnostic.path }}</span>
          <span v-if="diagnostic.fix" class="f9-workbench__diagnostic-fix">建议：{{ diagnostic.fix.label }}</span>
        </li>
      </ul>
      <p v-else class="f9-workbench__no-diagnostics" data-no-diagnostics="true">暂无诊断问题</p>
    </footer>
  </div>
</template>

<style scoped>
.f9-workbench {
  display: flex;
  flex-direction: column;
  min-height: 480px;
  gap: 8px;
  font-family: var(--f9-font-base, sans-serif);
  font-size: 13px;
}

.f9-workbench__toolbar {
  display: flex;
  align-items: center;
  justify-content: space-between;
  gap: 12px;
  padding: 8px 12px;
  border: 1px solid var(--f9-color-border-subtle, #e5e7eb);
  border-radius: 8px;
  background: #fff;
  flex-wrap: wrap;
}

.f9-workbench__brand {
  display: flex;
  align-items: center;
  gap: 8px;
}

.f9-workbench__meta {
  font-size: 12px;
  color: var(--f9-color-text-secondary, #6b7280);
}

.f9-workbench__actions {
  display: flex;
  align-items: center;
  gap: 6px;
  flex-wrap: wrap;
}

.f9-workbench__actions button {
  padding: 4px 10px;
  border: 1px solid var(--f9-color-border-strong, #d1d5db);
  border-radius: 4px;
  background: #fff;
  cursor: pointer;
  font-size: 12px;
}

.f9-workbench__actions button:disabled {
  opacity: 0.5;
  cursor: not-allowed;
}

.f9-workbench__mode--active {
  background: var(--f9-color-primary, #4f46e5) !important;
  color: #fff;
  border-color: var(--f9-color-primary, #4f46e5) !important;
}

.f9-workbench__divider {
  width: 1px;
  height: 18px;
  background: var(--f9-color-border-subtle, #e5e7eb);
}

.f9-workbench__conflict {
  display: flex;
  gap: 8px;
  flex-wrap: wrap;
  padding: 6px 10px;
  border: 1px solid #fca5a5;
  border-radius: 6px;
  background: #fef2f2;
  color: #991b1b;
  font-size: 12px;
}

.f9-workbench__main {
  display: grid;
  grid-template-columns: 230px minmax(0, 1fr) 300px;
  gap: 10px;
  align-items: start;
}

.f9-workbench__left,
.f9-workbench__right,
.f9-workbench__center {
  border: 1px solid var(--f9-color-border-subtle, #e5e7eb);
  border-radius: 8px;
  background: #fff;
  padding: 8px;
  min-width: 0;
  max-height: 720px;
  overflow: auto;
}

.f9-workbench__left {
  display: flex;
  flex-direction: column;
  gap: 10px;
}

.f9-workbench__panel-title {
  font-size: 12px;
  font-weight: 600;
  color: var(--f9-color-text-secondary, #6b7280);
  margin-bottom: 4px;
}

.f9-workbench__palette-grid {
  display: grid;
  grid-template-columns: repeat(2, minmax(0, 1fr));
  gap: 4px;
}

.f9-workbench__palette-item {
  padding: 4px 6px;
  border: 1px solid var(--f9-color-border-subtle, #d1d5db);
  border-radius: 4px;
  background: #fff;
  cursor: pointer;
  font-size: 12px;
}

.f9-workbench__footer {
  border: 1px solid var(--f9-color-border-subtle, #e5e7eb);
  border-radius: 8px;
  background: #fff;
  padding: 8px 10px;
  display: flex;
  flex-direction: column;
  gap: 6px;
}

.f9-workbench__status {
  display: flex;
  gap: 12px;
  font-size: 12px;
  color: var(--f9-color-text-secondary, #6b7280);
}

.f9-workbench__diagnostics {
  list-style: none;
  margin: 0;
  padding: 0;
  display: flex;
  flex-direction: column;
  gap: 4px;
  max-height: 180px;
  overflow: auto;
}

.f9-workbench__diagnostic {
  display: flex;
  gap: 6px;
  align-items: center;
  flex-wrap: wrap;
  padding: 3px 6px;
  border-radius: 4px;
  cursor: pointer;
  font-size: 12px;
}

.f9-workbench__diagnostic:hover {
  background: var(--f9-color-bg-subtle, #f3f4f6);
}

.f9-workbench__diagnostic--error {
  color: #b91c1c;
}

.f9-workbench__diagnostic--warning {
  color: #b45309;
}

.f9-workbench__diagnostic--info {
  color: #1d4ed8;
}

.f9-workbench__diagnostic-level {
  font-size: 10px;
  text-transform: uppercase;
  border: 1px solid currentColor;
  border-radius: 3px;
  padding: 0 3px;
}

.f9-workbench__diagnostic-path {
  font-family: monospace;
  color: var(--f9-color-text-secondary, #6b7280);
}

.f9-workbench__diagnostic-fix {
  color: var(--f9-color-text-secondary, #6b7280);
}

.f9-workbench__no-diagnostics {
  margin: 0;
  font-size: 12px;
  color: var(--f9-color-text-secondary, #6b7280);
}
</style>
