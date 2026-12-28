<script setup lang="ts">
import { computed, onErrorCaptured, onMounted, ref } from 'vue';
import { applyTheme } from '../shared/design-tokens';
import type { ThemeName } from '../shared/design-tokens';
import { createApiClient, UiDefinitionApiClient } from '../shared/api-client';
import type { ApiClient, WorkflowTaskApiClient } from '../shared/api-client';
import type { InteractionContext, InteractionStatusChecker } from '../ui-runtime/interaction-runtime';
import type {
  RuntimePageDataSources,
  RuntimePagePrincipal,
} from '../ui-runtime/page-host/types';
import { appRoutes, currentRoute, navigate } from './router';
import DesignerRouteView from './views/DesignerRouteView.vue';
import HomeView from './views/HomeView.vue';
import PlaceholderView from './views/PlaceholderView.vue';
import RuntimeRouteView from './views/RuntimeRouteView.vue';
import TasksRouteView from './views/TasksRouteView.vue';

const isE2eIdentityEnabled = import.meta.env.VITE_E2E === '1';
const e2eDepartmentId =
  typeof import.meta.env.VITE_E2E_DEPARTMENT_ID === 'string'
    ? import.meta.env.VITE_E2E_DEPARTMENT_ID.trim()
    : '';
const e2eDepartmentLabel =
  typeof import.meta.env.VITE_E2E_DEPARTMENT_LABEL === 'string' &&
  import.meta.env.VITE_E2E_DEPARTMENT_LABEL.trim().length > 0
    ? import.meta.env.VITE_E2E_DEPARTMENT_LABEL.trim()
    : e2eDepartmentId;

const props = defineProps<{
  apiClient?: ApiClient | null;
  uiDefinitionApiClient?: UiDefinitionApiClient | null;
  baseUrl?: string;
  apiKey?: string;
  runtimePrincipal?: RuntimePagePrincipal | null;
  runtimeContext?: InteractionContext | null;
  runtimeDataSources?: RuntimePageDataSources | null;
  runtimeStatusChecker?: InteractionStatusChecker;
  workflowTaskApiClient?: WorkflowTaskApiClient | null;
}>();

const route = computed(() => currentRoute.value);
const isHome = computed(() => route.value.name === 'home');
const isTasks = computed(() => route.value.name === 'tasks');

const designerTarget = computed(() => {
  if (route.value.name !== 'designer_page') {
    return null;
  }
  const appCode = route.value.params?.appCode;
  const pageId = route.value.params?.pageId;
  return appCode && pageId ? { appCode, pageId } : null;
});

const runtimeTarget = computed(() => {
  if (route.value.name !== 'runtime_page') {
    return null;
  }
  const appCode = route.value.params?.appCode;
  const pageId = route.value.params?.pageId;
  return appCode && pageId ? { appCode, pageId } : null;
});

let defaultApiClient: ApiClient | null = null;
const e2eApiKeyInput = ref('');
const e2eDepartmentInput = ref('');
const e2eIdentity = ref({
  apiKey: e2eApiKeyInput.value,
  departmentId: e2eDepartmentInput.value,
});
const e2eIdentitySaved = ref(
  e2eIdentity.value.apiKey.length > 0 && e2eIdentity.value.departmentId.length > 0,
);

function activeApiKey(): string | null {
  if (isE2eIdentityEnabled && e2eIdentity.value.apiKey.length > 0) {
    return e2eIdentity.value.apiKey;
  }
  return props.apiKey ?? null;
}

function activeDepartmentId(): string | null {
  if (isE2eIdentityEnabled && e2eIdentity.value.departmentId.length > 0) {
    return e2eIdentity.value.departmentId;
  }
  return null;
}

function resolveApiClient(): ApiClient | null {
  if (props.apiClient) {
    return props.apiClient;
  }
  if (props.uiDefinitionApiClient) {
    return null;
  }
  if (!defaultApiClient) {
    const baseUrl =
      props.baseUrl ??
      (typeof import.meta.env.VITE_API_BASE_URL === 'string'
        ? import.meta.env.VITE_API_BASE_URL
        : undefined) ??
      (typeof window !== 'undefined' ? window.location.origin : 'http://localhost:5000');
    defaultApiClient = createApiClient({
      baseUrl,
      getBearerToken: activeApiKey,
      getActiveDepartmentId: activeDepartmentId,
    });
  }
  return defaultApiClient;
}

const runtimeApiClient = computed<ApiClient | null>(() => resolveApiClient());

const uiDefinitionClient = computed<UiDefinitionApiClient | null>(() => {
  if (props.uiDefinitionApiClient) {
    return props.uiDefinitionApiClient;
  }
  const api = runtimeApiClient.value;
  return api ? new UiDefinitionApiClient(api) : null;
});

const theme = ref<ThemeName>('light');
const shellError = ref<string | null>(null);
const runtimePrincipal = computed<RuntimePagePrincipal | null>(() => {
  if (props.runtimePrincipal) {
    return props.runtimePrincipal;
  }
  if (!isE2eIdentityEnabled || !e2eIdentitySaved.value) {
    return null;
  }
  return {
    user: { id: 'e2e-user', name: 'E2E identity' },
    department: { id: e2eIdentity.value.departmentId, name: e2eDepartmentLabel },
  };
});

function saveE2eIdentity(): void {
  const apiKey = e2eApiKeyInput.value.trim();
  const departmentId = e2eDepartmentInput.value.trim();
  if (
    apiKey.length === 0 ||
    departmentId.length === 0 ||
    (e2eDepartmentId.length > 0 && departmentId !== e2eDepartmentId)
  ) {
    e2eIdentitySaved.value = false;
    return;
  }
  e2eIdentity.value = { apiKey, departmentId };
  e2eIdentitySaved.value = true;
}

function clearE2eIdentity(): void {
  e2eIdentity.value = { apiKey: '', departmentId: '' };
  e2eApiKeyInput.value = '';
  e2eDepartmentInput.value = '';
  e2eIdentitySaved.value = false;
}

function toggleTheme(): void {
  theme.value = theme.value === 'light' ? 'dark' : 'light';
  applyTheme(theme.value);
}

function dismissShellError(): void {
  shellError.value = null;
}

function onNavigate(path: string, event: MouseEvent): void {
  event.preventDefault();
  navigate(path);
}

onMounted(() => {
  applyTheme(theme.value);
});

onErrorCaptured((error) => {
  shellError.value = error instanceof Error ? error.message : String(error);
  return false;
});
</script>

<template>
  <div class="f9-shell">
    <header class="f9-header">
      <div class="f9-brand">form9 <span>低代码平台</span></div>
      <nav class="f9-nav" aria-label="主导航">
        <a
          v-for="item in appRoutes"
          :key="item.path"
          :href="`#${item.path}`"
          :class="{ active: item.path === route.path }"
          @click="onNavigate(item.path, $event)"
        >
          {{ item.title }}
        </a>
        <a
          href="#/tasks"
          data-nav="tasks"
          :class="{ active: isTasks }"
          @click="onNavigate('/tasks', $event)"
        >
          审批任务
        </a>
      </nav>
      <button
        type="button"
        class="f9-theme-toggle"
        data-action="toggle-theme"
        :aria-label="theme === 'light' ? '切换到深色主题' : '切换到浅色主题'"
        @click="toggleTheme"
      >
        {{ theme === 'light' ? '深色主题' : '浅色主题' }}
      </button>
    </header>
    <main class="f9-main">
      <section
        v-if="isE2eIdentityEnabled"
        class="f9-e2e-identity"
        data-testid="e2e-identity"
        aria-labelledby="f9-e2e-identity-title"
      >
        <div>
          <strong id="f9-e2e-identity-title">E2E 测试身份</strong>
          <span>仅在 VITE_E2E=1 构建中可见，不修改生产身份模型。</span>
        </div>
        <label>
          API Key
          <input
            v-model="e2eApiKeyInput"
            type="password"
            autocomplete="off"
            data-testid="e2e-api-key"
          />
        </label>
        <label>
          有效部门
          <select v-model="e2eDepartmentInput" data-testid="e2e-department">
            <option value="" disabled>请选择部门</option>
            <option v-if="e2eDepartmentId" :value="e2eDepartmentId">
              {{ e2eDepartmentLabel }}
            </option>
          </select>
        </label>
        <button type="button" data-testid="e2e-use-identity" @click="saveE2eIdentity">
          使用该身份
        </button>
        <button
          v-if="e2eIdentitySaved"
          type="button"
          data-testid="e2e-clear-identity"
          @click="clearE2eIdentity"
        >
          清除
        </button>
        <output v-if="e2eIdentitySaved" data-testid="e2e-identity-status">
          身份已注入当前页面会话
        </output>
        <a
          v-if="e2eIdentitySaved"
          href="#/runtime/sales_demo/e2e_orders"
          data-testid="e2e-open-module"
        >
          进入已保存的销售订单模块
        </a>
      </section>

      <div v-if="shellError" class="f9-shell-error" role="alert" data-shell-error="true">
        <strong>页面渲染异常：</strong>
        <span>{{ shellError }}</span>
        <button type="button" @click="dismissShellError">关闭</button>
      </div>

      <HomeView v-if="isHome" />
      <TasksRouteView
        v-else-if="isTasks"
        :key="route.path"
        :app-code="route.params?.appCode ?? null"
        :api-client="runtimeApiClient"
        :workflow-task-api-client="props.workflowTaskApiClient ?? null"
      />
      <DesignerRouteView
        v-else-if="designerTarget"
        :key="route.path"
        :app-code="designerTarget.appCode"
        :page-id="designerTarget.pageId"
        :ui-definition-api-client="uiDefinitionClient"
      />
      <RuntimeRouteView
        v-else-if="runtimeTarget"
        :key="route.path"
        :app-code="runtimeTarget.appCode"
        :page-id="runtimeTarget.pageId"
        :api-client="runtimeApiClient"
        :ui-definition-api-client="uiDefinitionClient"
        :principal="runtimePrincipal"
        :context="props.runtimeContext ?? null"
        :data-sources="props.runtimeDataSources ?? null"
        :status-checker="props.runtimeStatusChecker"
      />
      <PlaceholderView v-else :title="route.title" :description="route.description" />
    </main>
  </div>
</template>

<style>
* {
  box-sizing: border-box;
}

body {
  margin: 0;
  background: var(--f9-color-bg-canvas);
  color: var(--f9-color-text-primary);
  font-family: var(--f9-font-base);
  font-size: var(--f9-font-size-md);
  line-height: var(--f9-line-height-base);
}

.f9-shell {
  min-height: 100vh;
  display: flex;
  flex-direction: column;
}

.f9-header {
  display: flex;
  align-items: center;
  gap: var(--f9-space-xl);
  padding: var(--f9-space-md) var(--f9-space-xl);
  background: var(--f9-color-bg-surface);
  border-bottom: 1px solid var(--f9-color-border-subtle);
}

.f9-brand {
  font-weight: 600;
  font-size: var(--f9-font-size-lg);
  color: var(--f9-color-primary);
}

.f9-brand span {
  color: var(--f9-color-text-secondary);
  font-weight: 400;
  font-size: var(--f9-font-size-sm);
}

.f9-nav {
  display: flex;
  gap: var(--f9-space-sm);
}

.f9-nav a {
  padding: var(--f9-space-xs) var(--f9-space-md);
  border-radius: var(--f9-radius-md);
  color: var(--f9-color-text-secondary);
  text-decoration: none;
}

.f9-nav a.active {
  background: var(--f9-color-primary-soft);
  color: var(--f9-color-primary);
}

.f9-theme-toggle {
  margin-left: auto;
  padding: var(--f9-space-xs) var(--f9-space-md);
  border: 1px solid var(--f9-color-border-strong);
  border-radius: var(--f9-radius-md);
  background: var(--f9-color-bg-surface);
  color: var(--f9-color-text-primary);
  cursor: pointer;
  font-size: var(--f9-font-size-sm);
}

.f9-theme-toggle:focus-visible {
  outline: 2px solid var(--f9-color-focus-ring, var(--f9-color-primary));
  outline-offset: 2px;
}

.f9-main {
  flex: 1;
  padding: var(--f9-space-xl);
}

.f9-e2e-identity {
  display: flex;
  align-items: end;
  flex-wrap: wrap;
  gap: var(--f9-space-sm);
  margin-bottom: var(--f9-space-md);
  padding: var(--f9-space-md);
  border: 2px dashed var(--f9-color-primary);
  border-radius: var(--f9-radius-md);
  background: var(--f9-color-primary-soft);
}

.f9-e2e-identity > div {
  display: flex;
  flex-basis: 100%;
  flex-direction: column;
}

.f9-e2e-identity > div span,
.f9-e2e-identity output {
  color: var(--f9-color-text-secondary);
  font-size: var(--f9-font-size-sm);
}

.f9-e2e-identity label {
  display: flex;
  flex-direction: column;
  gap: 2px;
  font-size: var(--f9-font-size-sm);
}

.f9-e2e-identity input,
.f9-e2e-identity select,
.f9-e2e-identity button,
.f9-e2e-identity a {
  min-height: 34px;
  padding: 6px 10px;
  border: 1px solid var(--f9-color-border-strong);
  border-radius: var(--f9-radius-sm);
  background: var(--f9-color-bg-surface);
  color: var(--f9-color-text-primary);
}

.f9-e2e-identity a {
  display: inline-flex;
  align-items: center;
  text-decoration: none;
}

.f9-shell-error {
  display: flex;
  align-items: center;
  gap: var(--f9-space-sm);
  margin-bottom: var(--f9-space-md);
  padding: var(--f9-space-sm) var(--f9-space-md);
  border: 1px solid var(--f9-color-danger);
  border-radius: var(--f9-radius-md);
  background: #fef2f2;
  color: #991b1b;
}

.f9-shell-error button {
  margin-left: auto;
  padding: 2px 8px;
  border: 1px solid currentColor;
  border-radius: 4px;
  background: transparent;
  color: inherit;
  cursor: pointer;
}

.f9-home h1,
.f9-placeholder h1 {
  margin: 0 0 var(--f9-space-sm);
  font-size: var(--f9-font-size-xl);
}

.f9-lead {
  margin: 0 0 var(--f9-space-xl);
  color: var(--f9-color-text-secondary);
}

.f9-grid {
  display: grid;
  grid-template-columns: repeat(auto-fit, minmax(280px, 1fr));
  gap: var(--f9-space-lg);
}

.f9-card {
  background: var(--f9-color-bg-surface);
  border: 1px solid var(--f9-color-border-subtle);
  border-radius: var(--f9-radius-lg);
  padding: var(--f9-space-lg);
}

.f9-card h2 {
  margin: 0 0 var(--f9-space-md);
  font-size: var(--f9-font-size-lg);
}

.f9-status-list,
.f9-route-list {
  list-style: none;
  margin: 0;
  padding: 0;
  display: flex;
  flex-direction: column;
  gap: var(--f9-space-sm);
}

.f9-status-list li,
.f9-route-list li {
  display: flex;
  flex-direction: column;
  gap: 2px;
}

.f9-status-list span,
.f9-route-list span,
.f9-meta {
  color: var(--f9-color-text-secondary);
  font-size: var(--f9-font-size-sm);
}

.f9-swatches {
  display: flex;
  gap: var(--f9-space-sm);
  margin-bottom: var(--f9-space-md);
}

.f9-swatch {
  padding: var(--f9-space-xs) var(--f9-space-sm);
  border-radius: var(--f9-radius-sm);
  color: var(--f9-color-text-inverse);
  font-size: var(--f9-font-size-xs);
}
</style>
