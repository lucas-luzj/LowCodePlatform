<script setup lang="ts">
withDefaults(
  defineProps<{
    title?: string;
    message?: string;
    code?: string;
    retry_label?: string;
    retryable?: boolean;
  }>(),
  { title: '加载失败', retry_label: '重试', retryable: true },
);

const emit = defineEmits<{ retry: [] }>();
</script>

<template>
  <div class="f9-error-state" role="alert">
    <p class="f9-error-state__title">{{ title }}</p>
    <p v-if="message" class="f9-error-state__message">{{ message }}</p>
    <p v-if="code" class="f9-error-state__code"><code>{{ code }}</code></p>
    <slot />
    <button
      v-if="retryable !== false"
      type="button"
      class="f9-error-state__retry"
      @click="emit('retry')"
    >
      {{ retry_label }}
    </button>
  </div>
</template>

<style scoped>
.f9-error-state {
  display: flex;
  flex-direction: column;
  align-items: flex-start;
  gap: var(--f9-space-sm);
  padding: var(--f9-space-lg);
  border: 1px solid var(--f9-color-danger);
  border-radius: var(--f9-radius-md);
  background: #fef2f2;
  color: #991b1b;
  font-family: var(--f9-font-base);
}

.f9-error-state__title {
  margin: 0;
  font-size: var(--f9-font-size-md);
  font-weight: 600;
}

.f9-error-state__message {
  margin: 0;
  font-size: var(--f9-font-size-sm);
}

.f9-error-state__code {
  margin: 0;
  font-size: var(--f9-font-size-sm);
}

.f9-error-state__retry {
  min-height: var(--f9-density-compact-control-height);
  padding: 0 var(--f9-space-md);
  border: 1px solid var(--f9-color-danger);
  border-radius: var(--f9-radius-md);
  background: var(--f9-color-bg-surface);
  color: var(--f9-color-danger);
  cursor: pointer;
}

.f9-error-state__retry:focus-visible {
  outline: 2px solid var(--f9-color-danger);
  outline-offset: 2px;
}
</style>
