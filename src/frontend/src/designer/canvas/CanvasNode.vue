<script setup lang="ts">
import { computed, ref } from 'vue';
import type { CSSProperties } from 'vue';
import type { LayoutNode } from '../../shared/contracts';
import { ComponentHost } from '../../ui-runtime/renderer';
import type { DesignerStore } from '../workbench/store';
import { canContainLayoutNode } from '../workbench/document-utils';
import {
  NODE_DRAG_MIME,
  dropExistingNodeOnCanvas,
  dropNewNodeOnCanvas,
  readDragNewNodeSpec,
  readDragNodeId,
} from './drop';

const props = defineProps<{
  node: LayoutNode;
  store: DesignerStore;
  selectedId: string | null;
}>();

const dragOver = ref(false);

const nodeId = computed(() => props.node.id ?? '');
const isSelected = computed(() => nodeId.value.length > 0 && props.selectedId === nodeId.value);
const isContainer = computed(() => canContainLayoutNode(props.node));
const isRootLayout = computed(() => {
  if (!nodeId.value) {
    return false;
  }
  const info = props.store.getNode(nodeId.value);
  return info?.parentId !== null && info?.parentId !== undefined && info.parentId.startsWith('view:');
});

const ALIGN_MAP: Record<string, string> = {
  start: 'flex-start',
  center: 'center',
  end: 'flex-end',
  stretch: 'stretch',
  baseline: 'baseline',
};

const JUSTIFY_MAP: Record<string, string> = {
  start: 'flex-start',
  center: 'center',
  end: 'flex-end',
  between: 'space-between',
  around: 'space-around',
  evenly: 'space-evenly',
};

function px(value: number | undefined): string | undefined {
  return value === undefined ? undefined : `${value}px`;
}

const layoutStyle = computed<CSSProperties>(() => {
  const node = props.node;
  if (node.type === 'stack') {
    const layoutProps = node.props ?? {};
    return {
      display: 'flex',
      flexDirection: layoutProps.direction === 'horizontal' ? 'row' : 'column',
      gap: px(layoutProps.gap ?? 8),
      padding: px(layoutProps.padding ?? 0),
      alignItems: layoutProps.align ? ALIGN_MAP[layoutProps.align] : undefined,
      justifyContent: layoutProps.justify ? JUSTIFY_MAP[layoutProps.justify] : undefined,
      flexWrap: layoutProps.wrap ? 'wrap' : 'nowrap',
    };
  }
  if (node.type === 'grid') {
    const layoutProps = node.props ?? {};
    const columns = layoutProps.columns ?? 1;
    const template = layoutProps.min_column_width
      ? `repeat(auto-fit, minmax(${layoutProps.min_column_width}px, 1fr))`
      : `repeat(${columns}, minmax(0, 1fr))`;
    return {
      display: 'grid',
      gridTemplateColumns: template,
      gap: px(layoutProps.gap ?? 8),
      rowGap: px(layoutProps.row_gap ?? layoutProps.gap ?? 8),
      padding: px(layoutProps.padding ?? 0),
      alignItems: layoutProps.align ? ALIGN_MAP[layoutProps.align] : undefined,
    };
  }
  if (node.type === 'flex') {
    const layoutProps = node.props ?? {};
    return {
      display: 'flex',
      flexDirection: layoutProps.direction ?? 'row',
      flexWrap: layoutProps.wrap ?? 'nowrap',
      justifyContent: layoutProps.justify ? JUSTIFY_MAP[layoutProps.justify] : undefined,
      alignItems: layoutProps.align ? ALIGN_MAP[layoutProps.align] : undefined,
      gap: px(layoutProps.gap ?? 8),
      padding: px(layoutProps.padding ?? 0),
      flexGrow: layoutProps.grow,
      flexShrink: layoutProps.shrink,
      flexBasis: layoutProps.basis,
    };
  }
  return {};
});

const childNodes = computed<LayoutNode[]>(() => {
  if (props.node.type === 'component') {
    return props.node.component.children ?? [];
  }
  return props.node.children;
});

function select(): void {
  if (nodeId.value) {
    props.store.selectNode(nodeId.value);
  }
}

function onDragStart(event: DragEvent): void {
  if (!nodeId.value || isRootLayout.value) {
    event.preventDefault();
    return;
  }
  event.stopPropagation();
  event.dataTransfer?.setData(NODE_DRAG_MIME, nodeId.value);
  event.dataTransfer?.setData('text/plain', nodeId.value);
  if (event.dataTransfer) {
    event.dataTransfer.effectAllowed = 'move';
  }
}

function onDragOver(event: DragEvent): void {
  event.preventDefault();
  event.stopPropagation();
  dragOver.value = true;
  if (event.dataTransfer) {
    event.dataTransfer.dropEffect = 'move';
  }
}

function onDragLeave(): void {
  dragOver.value = false;
}

function onDrop(event: DragEvent): void {
  event.preventDefault();
  event.stopPropagation();
  dragOver.value = false;
  const existingId = readDragNodeId(event);
  if (existingId) {
    if (existingId !== nodeId.value) {
      dropExistingNodeOnCanvas(props.store, existingId, nodeId.value || null);
    }
    return;
  }
  const spec = readDragNewNodeSpec(event);
  if (spec) {
    dropNewNodeOnCanvas(props.store, nodeId.value || null, spec);
  }
}
</script>

<template>
  <div
    v-if="node.type === 'component'"
    class="f9-canvas-node f9-canvas-node--component"
    :class="{
      'f9-canvas-node--selected': isSelected,
      'f9-canvas-node--drag-over': dragOver,
      'f9-canvas-node--container': isContainer,
    }"
    :data-node-id="nodeId"
    data-node-type="component"
    :data-component-id="node.component.component_id"
    :data-component-version="node.component.version"
    :data-selected="isSelected ? 'true' : undefined"
    :draggable="!isRootLayout"
    @click.stop="select"
    @dragstart="onDragStart"
    @dragover="onDragOver"
    @dragleave="onDragLeave"
    @drop="onDrop"
  >
    <ComponentHost :node_id="nodeId" :component-ref="node.component">
      <template v-if="childNodes.length > 0" #children>
        <CanvasNode
          v-for="(child, index) in childNodes"
          :key="child.id ?? index"
          :node="child"
          :store="store"
          :selected-id="selectedId"
        />
      </template>
    </ComponentHost>
    <div
      v-if="isContainer && childNodes.length === 0"
      class="f9-canvas-empty"
      data-empty-container="true"
    >
      拖拽组件到此容器
    </div>
  </div>

  <div
    v-else
    class="f9-canvas-node f9-canvas-node--layout"
    :class="[
      `f9-canvas-node--${node.type}`,
      {
        'f9-canvas-node--selected': isSelected,
        'f9-canvas-node--drag-over': dragOver,
      },
    ]"
    :style="layoutStyle"
    :data-node-id="nodeId"
    :data-node-type="node.type"
    :data-layout-type="node.type"
    :data-selected="isSelected ? 'true' : undefined"
    :draggable="!isRootLayout"
    @click.stop="select"
    @dragstart="onDragStart"
    @dragover="onDragOver"
    @dragleave="onDragLeave"
    @drop="onDrop"
  >
    <CanvasNode
      v-for="(child, index) in childNodes"
      :key="child.id ?? index"
      :node="child"
      :store="store"
      :selected-id="selectedId"
    />
    <div
      v-if="childNodes.length === 0"
      class="f9-canvas-empty"
      data-empty-container="true"
    >
      拖拽组件到此容器
    </div>
  </div>
</template>

<style scoped>
.f9-canvas-node {
  position: relative;
  min-width: 0;
  box-sizing: border-box;
}

.f9-canvas-node--selected {
  outline: 2px solid var(--f9-color-primary, #4f46e5);
  outline-offset: 1px;
}

.f9-canvas-node--drag-over {
  outline: 2px dashed var(--f9-color-primary, #4f46e5);
  background: rgba(79, 70, 229, 0.06);
}

.f9-canvas-empty {
  padding: 16px;
  border: 1px dashed var(--f9-color-border-strong, #9ca3af);
  border-radius: 6px;
  color: var(--f9-color-text-secondary, #6b7280);
  font-size: 12px;
  text-align: center;
}
</style>
