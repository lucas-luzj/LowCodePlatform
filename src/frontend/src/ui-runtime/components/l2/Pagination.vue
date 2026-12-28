<script setup lang="ts">
import { computed } from 'vue';

const props = withDefaults(
  defineProps<{
    page?: number;
    page_size?: number;
    total_count?: number;
    has_more?: boolean;
    aria_label?: string;
  }>(),
  { page: 1, page_size: 20, total_count: 0, has_more: false, aria_label: '分页' },
);

const emit = defineEmits<{
  'update:page': [page: number];
  change: [payload: { page: number; page_size: number }];
  next: [page: number];
  prev: [page: number];
}>();

const totalPages = computed(() => {
  if (props.page_size <= 0) {
    return 1;
  }
  return Math.max(1, Math.ceil(props.total_count / props.page_size));
});

const canPrev = computed(() => props.page > 1);
const canNext = computed(() => props.has_more || props.page < totalPages.value);

function onPrev(): void {
  if (!canPrev.value) {
    return;
  }
  const next = props.page - 1;
  emit('update:page', next);
  emit('prev', next);
  emit('change', { page: next, page_size: props.page_size });
}

function onNext(): void {
  if (!canNext.value) {
    return;
  }
  const next = props.page + 1;
  emit('update:page', next);
  emit('next', next);
  emit('change', { page: next, page_size: props.page_size });
}
</script>

<template>
  <nav class="f9-pagination" :aria-label="props.aria_label">
    <button
      type="button"
      class="f9-pagination__button"
      :disabled="!canPrev"
      aria-label="上一页"
      @click="onPrev"
    >
      上一页
    </button>
    <span class="f9-pagination__info">
      第 {{ props.page }} 页 / 每页 {{ props.page_size }} 条 / 共 {{ props.total_count }} 条
    </span>
    <button
      type="button"
      class="f9-pagination__button"
      :disabled="!canNext"
      aria-label="下一页"
      @click="onNext"
    >
      下一页
    </button>
  </nav>
</template>

<style scoped>
.f9-pagination {
  display: flex;
  align-items: center;
  gap: var(--f9-space-md);
  font-family: var(--f9-font-base);
  font-size: var(--f9-font-size-sm);
  color: var(--f9-color-text-secondary);
}

.f9-pagination__button {
  min-height: var(--f9-density-compact-control-height);
  padding: 0 var(--f9-space-md);
  border: 1px solid var(--f9-color-border-strong);
  border-radius: var(--f9-radius-md);
  background: var(--f9-color-bg-surface);
  color: var(--f9-color-text-primary);
  cursor: pointer;
}

.f9-pagination__button:focus-visible {
  outline: 2px solid var(--f9-color-primary);
  outline-offset: 2px;
}

.f9-pagination__button:disabled {
  cursor: not-allowed;
  opacity: 0.5;
}
</style>
