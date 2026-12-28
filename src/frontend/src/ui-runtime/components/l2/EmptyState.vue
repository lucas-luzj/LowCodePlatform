<script setup lang="ts">
withDefaults(
  defineProps<{
    title?: string;
    description?: string;
    action_label?: string;
  }>(),
  { title: '暂无数据' },
);

const emit = defineEmits<{ action: [] }>();
</script>

<template>
  <div class="f9-empty" role="status">
    <p class="f9-empty__title">{{ title }}</p>
    <p v-if="description" class="f9-empty__description">{{ description }}</p>
    <slot />
    <button
      v-if="action_label"
      type="button"
      class="f9-empty__action"
      @click="emit('action')"
    >
      {{ action_label }}
    </button>
  </div>
</template>

<style scoped>
.f9-empty {
  display: flex;
  flex-direction: column;
  align-items: center;
  gap: var(--f9-space-sm);
  padding: var(--f9-space-xxl) var(--f9-space-lg);
  border: 1px dashed var(--f9-color-border-subtle);
  border-radius: var(--f9-radius-md);
  color: var(--f9-color-text-secondary);
  font-family: var(--f9-font-base);
  text-align: center;
}

.f9-empty__title {
  margin: 0;
  color: var(--f9-color-text-primary);
  font-size: var(--f9-font-size-md);
  font-weight: 600;
}

.f9-empty__description {
  margin: 0;
  font-size: var(--f9-font-size-sm);
}

.f9-empty__action {
  min-height: var(--f9-density-compact-control-height);
  padding: 0 var(--f9-space-md);
  border: 1px solid var(--f9-color-border-strong);
  border-radius: var(--f9-radius-md);
  background: var(--f9-color-bg-surface);
  color: var(--f9-color-primary);
  cursor: pointer;
}

.f9-empty__action:focus-visible {
  outline: 2px solid var(--f9-color-primary);
  outline-offset: 2px;
}
</style>
