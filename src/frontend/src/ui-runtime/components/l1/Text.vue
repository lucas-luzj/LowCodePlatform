<script setup lang="ts">
import { computed } from 'vue';

const props = withDefaults(
  defineProps<{
    text: string;
    variant?: 'body' | 'heading' | 'subheading' | 'caption';
    tone?: 'default' | 'muted' | 'danger' | 'success' | 'warning';
  }>(),
  { variant: 'body', tone: 'default' },
);

const tag = computed(() => {
  if (props.variant === 'heading') {
    return 'h2';
  }
  if (props.variant === 'subheading') {
    return 'h3';
  }
  return 'p';
});
</script>

<template>
  <component
    :is="tag"
    class="f9-text"
    :class="[`f9-text--${props.variant}`, `f9-text--${props.tone}`]"
  >
    {{ props.text }}
  </component>
</template>

<style scoped>
.f9-text {
  margin: 0;
  color: var(--f9-color-text-primary);
  font-family: var(--f9-font-base);
  line-height: var(--f9-line-height-base);
  word-break: break-word;
}

.f9-text--body {
  font-size: var(--f9-font-size-md);
}

.f9-text--heading {
  font-size: var(--f9-font-size-xl);
  font-weight: 600;
}

.f9-text--subheading {
  font-size: var(--f9-font-size-lg);
  font-weight: 600;
}

.f9-text--caption {
  font-size: var(--f9-font-size-sm);
}

.f9-text--muted {
  color: var(--f9-color-text-secondary);
}

.f9-text--danger {
  color: var(--f9-color-danger);
}

.f9-text--success {
  color: var(--f9-color-success);
}

.f9-text--warning {
  color: var(--f9-color-warning);
}
</style>
