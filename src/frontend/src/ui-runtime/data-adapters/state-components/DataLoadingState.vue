<script setup lang="ts">
withDefaults(
  defineProps<{
    label?: string;
  }>(),
  { label: '加载中…' },
);
</script>

<template>
  <div class="f9-state f9-state--loading" role="status" aria-live="polite" aria-busy="true">
    <span class="f9-state__spinner" aria-hidden="true"></span>
    <span class="f9-state__text">{{ label }}</span>
  </div>
</template>

<style scoped>
.f9-state {
  display: flex;
  align-items: center;
  justify-content: center;
  gap: 8px;
  padding: 24px;
  color: var(--f9-color-text-secondary, #5b6573);
  font-size: 14px;
}

.f9-state__spinner {
  width: 14px;
  height: 14px;
  border-radius: 50%;
  border: 2px solid currentColor;
  border-top-color: transparent;
}
</style>
