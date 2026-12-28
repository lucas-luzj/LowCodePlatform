<script setup lang="ts">
import type { StructureTreeNode } from './tree';
import type { DesignerStore } from '../workbench/store';
import {
  addDefaultChild,
  duplicateNodeInTree,
  moveNodeDown,
  moveNodeUp,
  removeNodeFromTree,
} from './actions';

const props = defineProps<{
  node: StructureTreeNode;
  store: DesignerStore;
  selectedId: string | null;
}>();

function select(): void {
  props.store.selectNode(props.node.nodeId);
}

function onAddChild(): void {
  addDefaultChild(props.store, props.node.nodeId);
}

function onDuplicate(): void {
  duplicateNodeInTree(props.store, props.node.nodeId);
}

function onDelete(): void {
  removeNodeFromTree(props.store, props.node.nodeId);
}

function onMoveUp(): void {
  moveNodeUp(props.store, props.node.nodeId);
}

function onMoveDown(): void {
  moveNodeDown(props.store, props.node.nodeId);
}
</script>

<template>
  <li
    class="f9-tree-node"
    :data-tree-node-id="node.nodeId"
    :data-node-kind="node.kind"
    :data-selected="selectedId === node.nodeId ? 'true' : undefined"
  >
    <div
      class="f9-tree-row"
      :class="{ 'f9-tree-row--selected': selectedId === node.nodeId }"
      role="treeitem"
      :aria-selected="selectedId === node.nodeId ? 'true' : 'false'"
      tabindex="0"
      @click="select"
      @keydown.enter.prevent="select"
      @keydown.space.prevent="select"
    >
      <span class="f9-tree-kind" :data-kind="node.kind">{{ node.kind }}</span>
      <span class="f9-tree-label">{{ node.label }}</span>
      <span class="f9-tree-actions">
        <button
          v-if="node.canContain"
          type="button"
          class="f9-tree-action"
          data-action="add-child"
          title="添加子节点"
          @click.stop="onAddChild"
        >
          +
        </button>
        <button
          v-if="node.canMove"
          type="button"
          class="f9-tree-action"
          data-action="duplicate"
          title="复制节点"
          @click.stop="onDuplicate"
        >
          复制
        </button>
        <button
          v-if="node.canMove"
          type="button"
          class="f9-tree-action"
          data-action="delete"
          title="删除节点"
          @click.stop="onDelete"
        >
          删除
        </button>
        <button
          v-if="node.canMove"
          type="button"
          class="f9-tree-action"
          data-action="move-up"
          title="上移"
          @click.stop="onMoveUp"
        >
          上移
        </button>
        <button
          v-if="node.canMove"
          type="button"
          class="f9-tree-action"
          data-action="move-down"
          title="下移"
          @click.stop="onMoveDown"
        >
          下移
        </button>
      </span>
    </div>
    <ul v-if="node.children.length > 0" class="f9-tree-children" role="group">
      <TreeItem
        v-for="child in node.children"
        :key="child.nodeId"
        :node="child"
        :store="store"
        :selected-id="selectedId"
      />
    </ul>
  </li>
</template>

<style scoped>
.f9-tree-node {
  list-style: none;
}

.f9-tree-row {
  display: flex;
  align-items: center;
  gap: 6px;
  padding: 4px 6px;
  border-radius: 4px;
  cursor: pointer;
  font-size: 13px;
}

.f9-tree-row:hover {
  background: var(--f9-color-bg-subtle, #f3f4f6);
}

.f9-tree-row--selected {
  background: var(--f9-color-primary-soft, #e0e7ff);
  outline: 1px solid var(--f9-color-primary, #4f46e5);
}

.f9-tree-kind {
  font-size: 11px;
  color: var(--f9-color-text-secondary, #6b7280);
  min-width: 56px;
}

.f9-tree-label {
  flex: 1;
  overflow: hidden;
  text-overflow: ellipsis;
  white-space: nowrap;
}

.f9-tree-actions {
  display: inline-flex;
  gap: 2px;
}

.f9-tree-action {
  font-size: 11px;
  padding: 1px 4px;
  border: 1px solid var(--f9-color-border-subtle, #d1d5db);
  border-radius: 3px;
  background: #fff;
  cursor: pointer;
}

.f9-tree-children {
  margin: 0;
  padding-left: 16px;
}
</style>
