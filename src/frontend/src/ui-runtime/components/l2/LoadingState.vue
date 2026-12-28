<script setup lang="ts">
withDefaults(
  defineProps<{
    label?: string;
    size?: 'sm' | 'md' | 'lg';
  }>(),
  { label: '加载中…', size: 'md' },
);
</script>

<template>
  <div
    class="f9-loading"
    :class="`f9-loading--${size}`"
    role="status"
    aria-live="polite"
    aria-busy="true"
  >
    <span class="f9-loading__spinner" aria-hidden="true" />
    <span class="f9-loading__label">{{ label }}</span>
  </div>
</template>

<style scoped>
.f9-loading {
  display: flex;
  align-items: center;
  justify-content: center;
  gap: var(--f9-space-sm);
  padding: var(--f9-space-xl);
  color: var(--f9-color-text-secondary);
  font-family: var(--f9-font-base);
  font-size: var(--f9-font-size-md);
}

.f9-loading__spinner {
  border: 2px solid var(--f9-color-border-strong);
  border-top-color: var(--f9-color-primary);
  border-radius: 50%;
  animation: f9-loading-spin 0.8s linear infinite;
}

.f9-loading--sm .f9-loading__spinner {
  width: 12px;
  height: 12px;
}

.f9-loading--md .f9-loading__spinner {
  width: 18px;
  height: 18px;
}

.f9-loading--lg .f9-loading__spinner {
  width: 26px;
  height: 26px;
}

@keyframes f9-loading-spin {
  to {
    transform: rotate(360deg);
  }
}
</style>
