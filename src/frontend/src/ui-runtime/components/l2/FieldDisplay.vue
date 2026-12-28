<script setup lang="ts">
import { computed } from 'vue';
import { formatFieldValue } from './format';
import type { CellFormat } from './format';

const props = withDefaults(
  defineProps<{
    label?: string;
    value?: string | number | boolean | null;
    format?: CellFormat;
    empty_text?: string;
    hide_label?: boolean;
  }>(),
  { format: 'plain_text', empty_text: '—', hide_label: false },
);

const formatted = computed(() => formatFieldValue(props.value, props.format, props.empty_text));
</script>

<template>
  <div class="f9-field-display">
    <span v-if="props.label && !props.hide_label" class="f9-field-display__label">
      {{ props.label }}
    </span>
    <span class="f9-field-display__value">{{ formatted }}</span>
  </div>
</template>

<style scoped>
.f9-field-display {
  display: flex;
  flex-direction: column;
  gap: 2px;
  font-family: var(--f9-font-base);
}

.f9-field-display__label {
  color: var(--f9-color-text-secondary);
  font-size: var(--f9-font-size-sm);
}

.f9-field-display__value {
  color: var(--f9-color-text-primary);
  font-size: var(--f9-font-size-md);
  word-break: break-word;
}
</style>
