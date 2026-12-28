<script setup lang="ts">
import { computed } from 'vue';
import type { InteractionContext } from './types';
import type { InteractionRuntime } from './runtime';
import { parseInteractionDefinition } from './parse';
import { useInteraction } from './use-interaction';

const props = withDefaults(
  defineProps<{
    interaction: unknown;
    runtime: InteractionRuntime;
    context?: InteractionContext;
    label?: string;
    autoConfirm?: boolean;
    pollIntervalMs?: number | null;
    maxPollAttempts?: number;
  }>(),
  {
    autoConfirm: false,
    pollIntervalMs: null,
    maxPollAttempts: 10,
  },
);

const parsed = computed(() => parseInteractionDefinition(props.interaction));

const controller = useInteraction({
  runtime: props.runtime,
  interaction: props.interaction,
  context: () => props.context ?? {},
  autoConfirm: props.autoConfirm,
  pollIntervalMs: props.pollIntervalMs,
  maxPollAttempts: props.maxPollAttempts,
});

const {
  status,
  loading,
  feedback,
  loadingMessage,
  confirmMessage,
  correlationId,
  canReconcile,
  presentation,
  lastNavigation,
  trigger,
  confirm,
  cancel,
  reconcile,
} = controller;

const interactionId = computed(() => {
  if (parsed.value.ok && parsed.value.interaction) {
    return parsed.value.interaction.interaction_id;
  }
  const raw = props.interaction;
  if (typeof raw === 'object' && raw !== null && 'interaction_id' in raw) {
    const value = (raw as { interaction_id?: unknown }).interaction_id;
    return typeof value === 'string' ? value : '';
  }
  return '';
});

const buttonLabel = computed(() => {
  if (props.label) {
    return props.label;
  }
  if (parsed.value.ok && parsed.value.interaction?.description) {
    return parsed.value.interaction.description;
  }
  return interactionId.value || '执行';
});

const showCorrelation = computed(
  () =>
    Boolean(correlationId.value) &&
    (status.value === 'failed' || status.value === 'outcome_unknown' || status.value === 'rejected'),
);

function onClick(): void {
  void trigger();
}

function onConfirm(): void {
  void confirm();
}

function onReconcile(): void {
  void reconcile();
}
</script>

<template>
  <div
    class="f9-interaction"
    :data-interaction-id="interactionId"
    :data-status="status"
    :data-loading="loading ? 'true' : 'false'"
  >
    <button
      type="button"
      class="f9-interaction__trigger"
      :disabled="loading"
      :aria-busy="loading ? 'true' : 'false'"
      @click="onClick"
    >
      {{ buttonLabel }}
    </button>

    <div v-if="!parsed.ok" class="f9-interaction__diagnostics" role="alert">
      <p class="f9-interaction__message">交互定义校验失败，已拒绝执行</p>
      <ul>
        <li v-for="(item, index) in parsed.diagnostics" :key="`${item.code}-${index}`">
          {{ item.code }}: {{ item.message }}
        </li>
      </ul>
    </div>

    <div v-if="status === 'confirming' && confirmMessage" class="f9-interaction__confirm" role="dialog">
      <p v-if="confirmMessage.title" class="f9-interaction__confirm-title">{{ confirmMessage.title }}</p>
      <p class="f9-interaction__message">{{ confirmMessage.message }}</p>
      <div class="f9-interaction__actions">
        <button type="button" class="f9-interaction__confirm-ok" @click="onConfirm">
          {{ confirmMessage.confirm_label ?? '确认' }}
        </button>
        <button type="button" class="f9-interaction__confirm-cancel" @click="cancel">
          {{ confirmMessage.cancel_label ?? '取消' }}
        </button>
      </div>
    </div>

    <div v-if="loading" class="f9-interaction__loading" role="status" aria-live="polite">
      {{ loadingMessage ?? '处理中...' }}
    </div>

    <div
      v-if="feedback"
      class="f9-interaction__feedback"
      :data-kind="feedback.kind"
      :data-tone="feedback.tone"
      :data-error-code="feedback.error_code"
      role="status"
    >
      <p v-if="feedback.title" class="f9-interaction__feedback-title">{{ feedback.title }}</p>
      <p class="f9-interaction__message">{{ feedback.message }}</p>
      <p v-if="showCorrelation && correlationId" class="f9-interaction__correlation">
        追踪标识：{{ correlationId }}
      </p>
      <button
        v-if="canReconcile"
        type="button"
        class="f9-interaction__reconcile"
        :disabled="loading"
        @click="onReconcile"
      >
        确认结果
      </button>
    </div>

    <div v-if="presentation.toast" class="f9-interaction__toast" :data-tone="presentation.toast.tone">
      {{ presentation.toast.message }}
    </div>
    <div v-if="presentation.alert" class="f9-interaction__alert" :data-tone="presentation.alert.tone" role="alert">
      {{ presentation.alert.message }}
    </div>
    <div v-if="presentation.dialog" class="f9-interaction__dialog" role="dialog">
      {{ presentation.dialog.message }}
    </div>
    <p v-if="lastNavigation" class="f9-interaction__navigation" :data-navigation-mode="lastNavigation.mode">
      已导航：{{ lastNavigation.page_id ?? lastNavigation.route_path }}
    </p>
  </div>
</template>

<style scoped>
.f9-interaction {
  display: flex;
  flex-direction: column;
  gap: 8px;
}

.f9-interaction__trigger {
  cursor: pointer;
  padding: 6px 12px;
  border: 1px solid #c9ced6;
  border-radius: 4px;
  background: #ffffff;
}

.f9-interaction__trigger:disabled {
  cursor: not-allowed;
  opacity: 0.6;
}

.f9-interaction__feedback {
  padding: 8px 10px;
  border-radius: 4px;
  border: 1px solid #d0d7de;
  background: #f6f8fa;
}

.f9-interaction__feedback[data-kind='success'] {
  border-color: #1a7f37;
  background: #e6ffec;
}

.f9-interaction__feedback[data-kind='warning'] {
  border-color: #9a6700;
  background: #fff8c5;
}

.f9-interaction__feedback[data-kind='error'] {
  border-color: #cf222e;
  background: #ffebe9;
}

.f9-interaction__confirm,
.f9-interaction__dialog,
.f9-interaction__alert,
.f9-interaction__toast {
  padding: 8px 10px;
  border: 1px solid #d0d7de;
  border-radius: 4px;
  background: #ffffff;
}

.f9-interaction__actions {
  display: flex;
  gap: 8px;
}

.f9-interaction__correlation {
  font-size: 12px;
  color: #57606a;
}

.f9-interaction__diagnostics {
  color: #cf222e;
  font-size: 12px;
}
</style>
