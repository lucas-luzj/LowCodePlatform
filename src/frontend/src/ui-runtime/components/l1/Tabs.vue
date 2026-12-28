<script setup lang="ts">
import { computed, ref, useId } from 'vue';

const props = withDefaults(
  defineProps<{
    tabs: Array<{ id: string; label: string; disabled?: boolean }>;
    active?: string;
    aria_label?: string;
  }>(),
  {},
);

const emit = defineEmits<{
  'update:active': [id: string];
  change: [id: string];
}>();

const idPrefix = useId();
const tablistRef = ref<HTMLElement | null>(null);
const activeId = computed(() => {
  if (props.active) {
    return props.active;
  }
  return props.tabs.find((tab) => !tab.disabled)?.id ?? '';
});

function selectTab(tab: { id: string; disabled?: boolean }): void {
  if (tab.disabled) {
    return;
  }
  emit('update:active', tab.id);
  emit('change', tab.id);
}

function focusTab(index: number): void {
  const buttons = tablistRef.value?.querySelectorAll<HTMLButtonElement>('[role="tab"]');
  buttons?.[index]?.focus();
}

function onKeydown(event: KeyboardEvent, index: number): void {
  const list = props.tabs;
  if (list.length === 0) {
    return;
  }
  let nextIndex = index;
  if (event.key === 'ArrowRight') {
    nextIndex = (index + 1) % list.length;
  } else if (event.key === 'ArrowLeft') {
    nextIndex = (index - 1 + list.length) % list.length;
  } else if (event.key === 'Home') {
    nextIndex = 0;
  } else if (event.key === 'End') {
    nextIndex = list.length - 1;
  } else {
    return;
  }
  event.preventDefault();
  let attempts = 0;
  while (list[nextIndex]?.disabled && attempts < list.length) {
    const step = event.key === 'ArrowLeft' || event.key === 'End' ? -1 : 1;
    nextIndex = (nextIndex + step + list.length) % list.length;
    attempts += 1;
  }
  const target = list[nextIndex];
  if (target && !target.disabled) {
    selectTab(target);
    focusTab(nextIndex);
  }
}
</script>

<template>
  <div class="f9-tabs">
    <div ref="tablistRef" class="f9-tabs__list" role="tablist" :aria-label="props.aria_label">
      <button
        v-for="(tab, index) in props.tabs"
        :id="`${idPrefix}-tab-${tab.id}`"
        :key="tab.id"
        type="button"
        role="tab"
        class="f9-tabs__tab"
        :class="{ 'f9-tabs__tab--active': tab.id === activeId }"
        :aria-selected="tab.id === activeId ? 'true' : 'false'"
        :aria-controls="`${idPrefix}-panel-${tab.id}`"
        :tabindex="tab.id === activeId ? 0 : -1"
        :disabled="tab.disabled"
        @click="selectTab(tab)"
        @keydown="onKeydown($event, index)"
      >
        {{ tab.label }}
      </button>
    </div>
    <div
      class="f9-tabs__panel"
      role="tabpanel"
      :id="`${idPrefix}-panel-${activeId}`"
      :aria-labelledby="activeId ? `${idPrefix}-tab-${activeId}` : undefined"
      tabindex="0"
    >
      <slot :active="activeId" />
    </div>
  </div>
</template>

<style scoped>
.f9-tabs {
  font-family: var(--f9-font-base);
}

.f9-tabs__list {
  display: flex;
  gap: var(--f9-space-xs);
  border-bottom: 1px solid var(--f9-color-border-subtle);
}

.f9-tabs__tab {
  padding: var(--f9-space-sm) var(--f9-space-md);
  border: none;
  border-bottom: 2px solid transparent;
  background: transparent;
  color: var(--f9-color-text-secondary);
  font-size: var(--f9-font-size-md);
  cursor: pointer;
}

.f9-tabs__tab:focus-visible {
  outline: 2px solid var(--f9-color-primary);
  outline-offset: -2px;
}

.f9-tabs__tab--active {
  border-bottom-color: var(--f9-color-primary);
  color: var(--f9-color-primary);
  font-weight: 600;
}

.f9-tabs__tab:disabled {
  cursor: not-allowed;
  opacity: 0.5;
}

.f9-tabs__panel {
  padding: var(--f9-space-md) 0;
}

.f9-tabs__panel:focus-visible {
  outline: 2px solid var(--f9-color-primary);
  outline-offset: 2px;
}
</style>
