<script setup lang="ts">
import { computed, onBeforeUnmount, ref } from 'vue';
import type { DesignerStore } from '../workbench/store';
import { buildStructureTree } from './tree';
import TreeItem from './TreeItem.vue';

const props = withDefaults(
  defineProps<{
    store: DesignerStore;
    title?: string;
  }>(),
  { title: '页面结构' },
);

const version = ref(0);
const unsubscribe = props.store.subscribe(() => {
  version.value += 1;
});
onBeforeUnmount(unsubscribe);

const tree = computed(() => {
  void version.value;
  return buildStructureTree(props.store.getState().document);
});

const selectedId = computed(() => {
  void version.value;
  return props.store.getState().selectedNodeId;
});
</script>

<template>
  <section class="f9-structure-tree" data-testid="structure-tree" aria-label="结构树">
    <header class="f9-structure-tree__header">{{ title }}</header>
    <ul class="f9-structure-tree__root" role="tree">
      <TreeItem :node="tree" :store="store" :selected-id="selectedId" />
    </ul>
  </section>
</template>

<style scoped>
.f9-structure-tree {
  display: flex;
  flex-direction: column;
  gap: 4px;
  font-family: var(--f9-font-base, sans-serif);
  overflow: auto;
}

.f9-structure-tree__header {
  font-size: 12px;
  font-weight: 600;
  color: var(--f9-color-text-secondary, #6b7280);
  padding: 4px 6px;
}

.f9-structure-tree__root {
  margin: 0;
  padding: 0;
}
</style>
