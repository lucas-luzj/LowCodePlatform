<script setup lang="ts">
withDefaults(
  defineProps<{
    title?: string;
    description?: string;
  }>(),
  { title: '暂无数据', description: '' },
);
</script>

<template>
  <div class="f9-state f9-state--empty" role="status">
    <p class="f9-state__title">{{ title }}</p>
    <p v-if="description" class="f9-state__description">{{ description }}</p>
    <slot />
  </div>
</template>

<style scoped>
.f9-state {
  display: flex;
  flex-direction: column;
  align-items: center;
  gap: 4px;
  padding: 24px;
  color: var(--f9-color-text-secondary, #5b6573);
  text-align: center;
}

.f9-state__title {
  margin: 0;
  font-size: 14px;
}

.f9-state__description {
  margin: 0;
  font-size: 12px;
}
</style>
