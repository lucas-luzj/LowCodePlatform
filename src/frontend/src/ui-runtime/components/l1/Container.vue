<script setup lang="ts">
withDefaults(
  defineProps<{
    title?: string;
    description?: string;
    padded?: boolean;
    tone?: 'default' | 'muted';
  }>(),
  { padded: true, tone: 'default' },
);
</script>

<template>
  <section
    class="f9-container"
    :class="[`f9-container--${tone}`, { 'f9-container--padded': padded }]"
    :aria-label="title || undefined"
  >
    <header v-if="title || description" class="f9-container__header">
      <h3 v-if="title" class="f9-container__title">{{ title }}</h3>
      <p v-if="description" class="f9-container__description">{{ description }}</p>
    </header>
    <div class="f9-container__body">
      <slot />
    </div>
  </section>
</template>

<style scoped>
.f9-container {
  border: 1px solid var(--f9-color-border-subtle);
  border-radius: var(--f9-radius-lg);
  background: var(--f9-color-bg-surface);
  color: var(--f9-color-text-primary);
  font-family: var(--f9-font-base);
}

.f9-container--muted {
  background: var(--f9-color-bg-muted);
}

.f9-container--padded {
  padding: var(--f9-space-lg);
}

.f9-container__header {
  margin-bottom: var(--f9-space-md);
}

.f9-container__title {
  margin: 0;
  font-size: var(--f9-font-size-lg);
  font-weight: 600;
}

.f9-container__description {
  margin: var(--f9-space-xs) 0 0;
  color: var(--f9-color-text-secondary);
  font-size: var(--f9-font-size-sm);
}

.f9-container__body {
  min-width: 0;
}
</style>
