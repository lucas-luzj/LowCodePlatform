<script setup lang="ts">
import { nextTick, ref, useId, watch } from 'vue';

const props = withDefaults(
  defineProps<{
    open?: boolean;
    title?: string;
    closable?: boolean;
    size?: 'sm' | 'md' | 'lg';
    aria_label?: string;
  }>(),
  { open: false, closable: true, size: 'md' },
);

const emit = defineEmits<{
  'update:open': [open: boolean];
  close: [];
}>();

const titleId = useId();
const dialogRef = ref<HTMLElement | null>(null);

watch(
  () => props.open,
  async (open) => {
    if (open) {
      await nextTick();
      dialogRef.value?.focus();
    }
  },
);

function close(): void {
  emit('update:open', false);
  emit('close');
}

function onEscape(): void {
  if (props.closable) {
    close();
  }
}

function onBackdrop(): void {
  if (props.closable) {
    close();
  }
}
</script>

<template>
  <div v-if="props.open" class="f9-dialog-backdrop" @click.self="onBackdrop">
    <div
      ref="dialogRef"
      class="f9-dialog"
      :class="`f9-dialog--${props.size}`"
      role="dialog"
      aria-modal="true"
      :aria-label="props.aria_label || undefined"
      :aria-labelledby="!props.aria_label && props.title ? titleId : undefined"
      tabindex="-1"
      @keydown.esc="onEscape"
    >
      <header class="f9-dialog__header">
        <h2 v-if="props.title" :id="titleId" class="f9-dialog__title">{{ props.title }}</h2>
        <button
          v-if="props.closable"
          type="button"
          class="f9-dialog__close"
          aria-label="关闭对话框"
          @click="close"
        >
          ×
        </button>
      </header>
      <div class="f9-dialog__body">
        <slot />
      </div>
      <footer v-if="$slots.footer" class="f9-dialog__footer">
        <slot name="footer" />
      </footer>
    </div>
  </div>
</template>

<style scoped>
.f9-dialog-backdrop {
  position: fixed;
  inset: 0;
  display: flex;
  align-items: center;
  justify-content: center;
  padding: var(--f9-space-lg);
  background: rgba(28, 37, 51, 0.45);
  z-index: 1000;
}

.f9-dialog {
  width: 100%;
  max-width: 560px;
  max-height: 85vh;
  overflow: auto;
  border-radius: var(--f9-radius-lg);
  background: var(--f9-color-bg-surface);
  box-shadow: 0 12px 32px rgba(28, 37, 51, 0.25);
  font-family: var(--f9-font-base);
  color: var(--f9-color-text-primary);
}

.f9-dialog:focus-visible {
  outline: 2px solid var(--f9-color-primary);
  outline-offset: 2px;
}

.f9-dialog--sm {
  max-width: 400px;
}

.f9-dialog--lg {
  max-width: 760px;
}

.f9-dialog__header {
  display: flex;
  align-items: center;
  justify-content: space-between;
  padding: var(--f9-space-lg) var(--f9-space-lg) 0;
}

.f9-dialog__title {
  margin: 0;
  font-size: var(--f9-font-size-lg);
}

.f9-dialog__close {
  border: none;
  background: transparent;
  color: var(--f9-color-text-secondary);
  font-size: var(--f9-font-size-xl);
  line-height: 1;
  cursor: pointer;
}

.f9-dialog__close:focus-visible {
  outline: 2px solid var(--f9-color-primary);
  outline-offset: 2px;
}

.f9-dialog__body {
  padding: var(--f9-space-lg);
}

.f9-dialog__footer {
  display: flex;
  justify-content: flex-end;
  gap: var(--f9-space-sm);
  padding: 0 var(--f9-space-lg) var(--f9-space-lg);
}
</style>
