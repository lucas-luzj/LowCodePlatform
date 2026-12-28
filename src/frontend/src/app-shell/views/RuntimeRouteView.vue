<script setup lang="ts">
import { ref } from 'vue';
import type { ApiClient, UiDefinitionApiClient } from '../../shared/api-client';
import type { InteractionContext, InteractionStatusChecker } from '../../ui-runtime/interaction-runtime';
import RuntimePageHost from '../../ui-runtime/page-host/RuntimePageHost.vue';
import type {
  RuntimePageDataSources,
  RuntimePagePrincipal,
  RuntimeViewport,
} from '../../ui-runtime/page-host/types';

const props = withDefaults(
  defineProps<{
    appCode: string;
    pageId: string;
    apiClient?: ApiClient | null;
    uiDefinitionApiClient?: UiDefinitionApiClient | null;
    initialViewport?: RuntimeViewport;
    principal?: RuntimePagePrincipal | null;
    context?: InteractionContext | null;
    dataSources?: RuntimePageDataSources | null;
    statusChecker?: InteractionStatusChecker;
    routeParams?: Record<string, string>;
  }>(),
  { initialViewport: 'pc' },
);

const emit = defineEmits<{
  navigate: [request: unknown];
}>();

const viewport = ref<RuntimeViewport>(props.initialViewport);
const hostRef = ref<{ load: () => Promise<void>; refresh: () => Promise<void> } | null>(null);

function setViewport(next: 'pc' | 'mobile'): void {
  viewport.value = next;
}

function reload(): void {
  void hostRef.value?.refresh();
}

defineExpose({
  setViewport,
  reload,
  getViewport: () => viewport.value,
  getHost: () => hostRef.value,
});
</script>

<template>
  <section
    class="f9-route f9-runtime-route"
    data-route="runtime"
    :data-app-code="appCode"
    :data-page-id="pageId"
  >
    <header class="f9-route__bar">
      <div class="f9-route__title">
        <strong>Runtime</strong>
        <code>{{ appCode }} / {{ pageId }}</code>
      </div>
      <div class="f9-route__viewports" role="group" aria-label="运行时视口">
        <button
          type="button"
          data-viewport-switch="pc"
          :aria-pressed="viewport === 'pc'"
          :class="{ 'f9-route__button--active': viewport === 'pc' }"
          @click="setViewport('pc')"
        >
          PC
        </button>
        <button
          type="button"
          data-viewport-switch="mobile"
          :aria-pressed="viewport === 'mobile'"
          :class="{ 'f9-route__button--active': viewport === 'mobile' }"
          @click="setViewport('mobile')"
        >
          手机
        </button>
      </div>
      <div class="f9-route__actions">
        <a :href="`#/designer/${appCode}/${pageId}`" data-link="designer">打开设计器</a>
        <button type="button" data-action="reload" @click="reload">刷新</button>
      </div>
    </header>

    <RuntimePageHost
      ref="hostRef"
      :app-code="appCode"
      :page-id="pageId"
      :api-client="apiClient ?? null"
      :ui-definition-api-client="uiDefinitionApiClient ?? null"
      :viewport="viewport"
      :principal="principal ?? null"
      :context="context ?? null"
      :data-sources="dataSources ?? null"
      :status-checker="statusChecker"
      :route-params="routeParams"
      @navigate="emit('navigate', $event)"
    />
  </section>
</template>

<style scoped>
.f9-route {
  display: flex;
  flex-direction: column;
  gap: var(--f9-space-md, 12px);
}

.f9-route__bar {
  display: flex;
  align-items: center;
  justify-content: space-between;
  gap: var(--f9-space-md, 12px);
  flex-wrap: wrap;
  padding: var(--f9-space-sm, 8px) var(--f9-space-md, 12px);
  border: 1px solid var(--f9-color-border-subtle, #e5e7eb);
  border-radius: var(--f9-radius-md, 8px);
  background: var(--f9-color-bg-surface, #ffffff);
}

.f9-route__title {
  display: flex;
  align-items: center;
  gap: var(--f9-space-sm, 8px);
  flex-wrap: wrap;
}

.f9-route__viewports,
.f9-route__actions {
  display: flex;
  align-items: center;
  gap: var(--f9-space-sm, 8px);
  flex-wrap: wrap;
}

.f9-route__viewports button,
.f9-route__actions button,
.f9-route__actions a {
  padding: 4px 10px;
  border: 1px solid var(--f9-color-border-strong, #d1d5db);
  border-radius: 4px;
  background: var(--f9-color-bg-surface, #ffffff);
  color: inherit;
  cursor: pointer;
  font-size: 12px;
  text-decoration: none;
}

.f9-route__button--active {
  background: var(--f9-color-primary, #4f46e5) !important;
  color: #ffffff !important;
  border-color: var(--f9-color-primary, #4f46e5) !important;
}
</style>
