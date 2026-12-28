<script setup lang="ts">
import { computed, onBeforeUnmount, ref } from 'vue';
import type { DesignerStore } from '../workbench/store';
import { getActiveView } from '../workbench/document-utils';
import type { PaletteNodeSpec } from '../workbench/node-factory';
import CanvasNode from './CanvasNode.vue';
import {
  dropExistingNodeOnCanvas,
  dropNewNodeOnCanvas,
  readDragNewNodeSpec,
  readDragNodeId,
} from './drop';
import type { CommandExecutionResult } from '../command-history';

const props = withDefaults(
  defineProps<{
    store: DesignerStore;
    title?: string;
  }>(),
  { title: '设计画布' },
);

const version = ref(0);
const unsubscribe = props.store.subscribe(() => {
  version.value += 1;
});
onBeforeUnmount(unsubscribe);

const activeView = computed(() => {
  void version.value;
  const state = props.store.getState();
  return getActiveView(state.document, state.activeViewId);
});

const rootLayout = computed(() => {
  void version.value;
  return activeView.value?.layout;
});

const selectedId = computed(() => {
  void version.value;
  return props.store.getState().selectedNodeId;
});

const activeViewNodeId = computed(() => {
  const view = activeView.value;
  return view ? `view:${view.view_id}` : null;
});

function onSurfaceClick(): void {
  props.store.selectNode(null);
}

function onSurfaceDragOver(event: DragEvent): void {
  event.preventDefault();
}

function onSurfaceDrop(event: DragEvent): void {
  event.preventDefault();
  const existingId = readDragNodeId(event);
  if (existingId) {
    dropExistingNodeOnCanvas(props.store, existingId, activeViewNodeId.value);
    return;
  }
  const spec = readDragNewNodeSpec(event);
  if (spec) {
    dropNewNodeOnCanvas(props.store, activeViewNodeId.value, spec);
  }
}

function dropNewNode(
  spec: PaletteNodeSpec,
  targetNodeId: string | null = activeViewNodeId.value,
  index?: number,
): CommandExecutionResult {
  return dropNewNodeOnCanvas(props.store, targetNodeId, spec, index);
}

function dropExistingNode(
  nodeId: string,
  targetNodeId: string | null = activeViewNodeId.value,
  index?: number,
): CommandExecutionResult {
  return dropExistingNodeOnCanvas(props.store, nodeId, targetNodeId, index);
}

defineExpose({
  dropNewNode,
  dropExistingNode,
  getActiveViewNodeId: () => activeViewNodeId.value,
  getRootNodeId: () => rootLayout.value?.id ?? null,
});
</script>

<template>
  <section
    class="f9-design-canvas"
    data-testid="design-canvas"
    :data-active-view="activeView?.view_id ?? ''"
  >
    <header class="f9-design-canvas__header">
      <strong class="f9-design-canvas__title">{{ title }}</strong>
      <span class="f9-design-canvas__view">
        当前视图：{{ activeView?.title || activeView?.view_id || '无' }}
      </span>
      <span class="f9-design-canvas__hint">点击选中节点，拖拽节点/组件可调整布局</span>
    </header>
    <div
      class="f9-design-canvas__surface"
      @click="onSurfaceClick"
      @dragover="onSurfaceDragOver"
      @drop="onSurfaceDrop"
    >
      <CanvasNode
        v-if="rootLayout"
        :node="rootLayout"
        :store="store"
        :selected-id="selectedId"
      />
      <p v-else class="f9-design-canvas__empty">当前页面没有可设计的视图</p>
    </div>
  </section>
</template>

<style scoped>
.f9-design-canvas {
  display: flex;
  flex-direction: column;
  min-width: 0;
  min-height: 320px;
  border: 1px solid var(--f9-color-border-subtle, #e5e7eb);
  border-radius: 8px;
  background: #fff;
  font-family: var(--f9-font-base, sans-serif);
}

.f9-design-canvas__header {
  display: flex;
  align-items: center;
  gap: 12px;
  padding: 8px 12px;
  border-bottom: 1px solid var(--f9-color-border-subtle, #e5e7eb);
  font-size: 12px;
  color: var(--f9-color-text-secondary, #6b7280);
}

.f9-design-canvas__title {
  color: var(--f9-color-text-primary, #111827);
  font-size: 13px;
}

.f9-design-canvas__surface {
  flex: 1;
  padding: 12px;
  overflow: auto;
}

.f9-design-canvas__empty {
  color: var(--f9-color-text-secondary, #6b7280);
  font-size: 13px;
}
</style>
