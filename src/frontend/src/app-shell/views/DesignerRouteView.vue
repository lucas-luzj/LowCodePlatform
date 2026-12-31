<script setup lang="ts">
import { onMounted, ref, watch } from 'vue';
import type { Diagnostic, UiDefinition } from '../../shared/contracts';
import { ApiError } from '../../shared/api-client';
import type { UiDefinitionApiClient } from '../../shared/api-client';
import DesignerWorkbench from '../../designer/workbench/DesignerWorkbench.vue';
import { createBlankDocument } from '../../designer/workbench/document-utils';
import type { SaveFn, SaveFnResponse } from '../../designer/workbench/store';

const props = defineProps<{
  appCode: string;
  pageId: string;
  uiDefinitionApiClient?: UiDefinitionApiClient | null;
}>();

const emit = defineEmits<{
  loaded: [payload: { revision: number; definition: UiDefinition; created: boolean }];
  saved: [payload: { revision: number }];
  conflict: [payload: { message: string; serverRevision?: number }];
}>();

type LoadState = 'loading' | 'ready' | 'error' | 'unauthorized' | 'forbidden';

const state = ref<LoadState>('loading');
const errorCode = ref('');
const errorMessage = ref('');
const correlationId = ref('');
const definition = ref<UiDefinition | null>(null);
const revision = ref(0);
const created = ref(false);
const loadToken = ref(0);
const saveAuthError = ref<{ status: number; code: string; message: string } | null>(null);

let loadSequence = 0;

function isNotFound(error: ApiError): boolean {
  return (
    error.status === 404 ||
    error.code === 'UI_DEFINITION_NOT_FOUND' ||
    /NOT_FOUND/i.test(error.code)
  );
}

async function load(): Promise<void> {
  const token = ++loadSequence;
  state.value = 'loading';
  errorCode.value = '';
  errorMessage.value = '';
  correlationId.value = '';
  saveAuthError.value = null;
  definition.value = null;
  revision.value = 0;
  created.value = false;

  const client = props.uiDefinitionApiClient ?? null;
  if (!client) {
    state.value = 'error';
    errorCode.value = 'CLIENT_MISSING';
    errorMessage.value = '未配置 UI Definition API 客户端';
    return;
  }

  try {
    const record = await client.get(props.appCode, props.pageId);
    if (token !== loadSequence) {
      return;
    }
    definition.value = record.content;
    revision.value = record.revision;
    created.value = false;
    loadToken.value += 1;
    state.value = 'ready';
    emit('loaded', { revision: record.revision, definition: record.content, created: false });
  } catch (error) {
    if (token !== loadSequence) {
      return;
    }
    if (error instanceof ApiError && isNotFound(error)) {
      const blank = createBlankDocument({ page_id: props.pageId, title: props.pageId });
      definition.value = blank;
      revision.value = 0;
      created.value = true;
      loadToken.value += 1;
      state.value = 'ready';
      emit('loaded', { revision: 0, definition: blank, created: true });
      return;
    }
    if (error instanceof ApiError) {
      errorCode.value = error.code;
      errorMessage.value = error.message;
      correlationId.value = error.correlationId;
      if (error.status === 401) {
        state.value = 'unauthorized';
      } else if (error.status === 403) {
        state.value = 'forbidden';
      } else {
        state.value = 'error';
      }
      return;
    }
    errorCode.value = 'LOAD_FAILED';
    errorMessage.value = error instanceof Error ? error.message : String(error);
    state.value = 'error';
  }
}

const saveFn: SaveFn = async (document: UiDefinition, baseRevision: number): Promise<SaveFnResponse> => {
  const client = props.uiDefinitionApiClient ?? null;
  if (!client) {
    return { ok: false, code: 'CLIENT_MISSING', message: '未配置 UI Definition API 客户端' };
  }
  saveAuthError.value = null;
  try {
    const record = await client.save(props.appCode, props.pageId, {
      base_revision: baseRevision,
      definition: document,
    });
    revision.value = record.revision;
    created.value = false;
    emit('saved', { revision: record.revision });
    return { ok: true, revision: record.revision };
  } catch (error) {
    if (error instanceof ApiError) {
      if (error.status === 409 || error.code === 'UI_REVISION_CONFLICT') {
        const conflictPayload: SaveFnResponse = {
          conflict: true,
          message: error.message,
          ...(error.currentRevision !== undefined
            ? { server_revision: error.currentRevision }
            : {}),
          details: { correlation_id: error.correlationId },
        };
        emit('conflict', {
          message: error.message,
          ...(error.currentRevision !== undefined
            ? { serverRevision: error.currentRevision }
            : {}),
        });
        return conflictPayload;
      }
      if (error.status === 401 || error.status === 403) {
        saveAuthError.value = { status: error.status, code: error.code, message: error.message };
      }
      return {
        ok: false,
        status: error.status,
        code: error.code,
        message: error.message,
        details: {
          correlation_id: error.correlationId,
          diagnostics: error.diagnostics as Diagnostic[],
        },
      };
    }
    return {
      ok: false,
      code: 'SAVE_FAILED',
      message: error instanceof Error ? error.message : String(error),
    };
  }
};

function onSaved(payload: { revision: number }): void {
  revision.value = payload.revision;
  created.value = false;
}

function onConflict(payload: { message: string; serverRevision?: number }): void {
  emit('conflict', payload);
}

function onWorkbenchError(payload: { code: string; message: string }): void {
  if (payload.code === 'AUTH_UNAUTHORIZED') {
    saveAuthError.value = { status: 401, code: payload.code, message: payload.message };
  } else if (
    payload.code === 'AUTH_FORBIDDEN' ||
    payload.code === 'AUTH_ADMIN_PERMISSION_REQUIRED' ||
    payload.code === 'APPLICATION_ACCESS_DENIED' ||
    payload.code === 'PAGE_ACCESS_DENIED'
  ) {
    saveAuthError.value = { status: 403, code: payload.code, message: payload.message };
  }
}

onMounted(() => {
  void load();
});

watch(
  () => [props.appCode, props.pageId],
  () => {
    void load();
  },
);

defineExpose({ load });
</script>

<template>
  <section
    class="f9-route f9-designer-route"
    data-route="designer"
    :data-app-code="appCode"
    :data-page-id="pageId"
    :data-state="state"
  >
    <header class="f9-route__bar">
      <div class="f9-route__title">
        <strong>Designer</strong>
        <code>{{ appCode }} / {{ pageId }}</code>
        <span v-if="state === 'ready'" data-revision="true">
          revision {{ revision }}{{ created ? '（新建，未保存）' : '' }}
        </span>
      </div>
      <div class="f9-route__actions">
        <a :href="`#/runtime/${appCode}/${pageId}`" data-link="runtime">打开运行时页面</a>
        <button type="button" data-action="reload" @click="load">重新加载</button>
      </div>
    </header>

    <div
      v-if="state === 'loading'"
      class="f9-route__state"
      data-state-panel="loading"
      role="status"
    >
      正在加载页面定义…
    </div>

    <div
      v-else-if="state === 'unauthorized'"
      class="f9-route__state f9-route__state--error"
      data-state-panel="unauthorized"
      role="alert"
      :data-error-code="errorCode || 'AUTH_UNAUTHORIZED'"
    >
      <h2>未认证或登录已失效（401）</h2>
      <p>{{ errorMessage || '请重新登录后再访问设计器。' }}</p>
      <p v-if="errorCode" class="f9-route__meta">错误码：<code>{{ errorCode }}</code></p>
      <p v-if="correlationId" class="f9-route__meta">追踪标识：{{ correlationId }}</p>
      <button type="button" data-action="retry" @click="load">重试</button>
    </div>

    <div
      v-else-if="state === 'forbidden'"
      class="f9-route__state f9-route__state--error"
      data-state-panel="forbidden"
      role="alert"
      :data-error-code="errorCode || 'FORBIDDEN'"
    >
      <h2>无权访问该页面定义（403）</h2>
      <p>{{ errorMessage || '当前用户没有访问该页面定义的权限。' }}</p>
      <p v-if="errorCode" class="f9-route__meta">错误码：<code>{{ errorCode }}</code></p>
      <p v-if="correlationId" class="f9-route__meta">追踪标识：{{ correlationId }}</p>
      <button type="button" data-action="retry" @click="load">重试</button>
    </div>

    <div
      v-else-if="state === 'error'"
      class="f9-route__state f9-route__state--error"
      data-state-panel="error"
      role="alert"
      :data-error-code="errorCode || 'LOAD_FAILED'"
    >
      <h2>加载页面定义失败</h2>
      <p>{{ errorMessage }}</p>
      <p v-if="errorCode" class="f9-route__meta">错误码：<code>{{ errorCode }}</code></p>
      <p v-if="correlationId" class="f9-route__meta">追踪标识：{{ correlationId }}</p>
      <button type="button" data-action="retry" @click="load">重试</button>
    </div>

    <div
      v-if="saveAuthError"
      class="f9-route__state f9-route__state--error"
      data-save-auth-error="true"
      role="alert"
    >
      保存失败（{{ saveAuthError.status }}）：<code>{{ saveAuthError.code }}</code>
      {{ saveAuthError.message }}
    </div>

    <DesignerWorkbench
      v-if="state === 'ready' && definition"
      :key="`${appCode}/${pageId}/${loadToken}`"
      :initial-document="definition ?? undefined"
      :initial-revision="revision"
      :save-fn="saveFn"
      :title="`设计器：${pageId}`"
      @saved="onSaved"
      @conflict="onConflict"
      @error="onWorkbenchError"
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

.f9-route__actions {
  display: flex;
  align-items: center;
  gap: var(--f9-space-sm, 8px);
  flex-wrap: wrap;
}

.f9-route__actions button,
.f9-route__actions a,
.f9-route__state button,
.f9-route__state a {
  padding: 4px 10px;
  border: 1px solid var(--f9-color-border-strong, #d1d5db);
  border-radius: 4px;
  background: var(--f9-color-bg-surface, #ffffff);
  color: inherit;
  cursor: pointer;
  font-size: 12px;
  text-decoration: none;
}

.f9-route__state {
  padding: var(--f9-space-md, 12px);
  border: 1px solid var(--f9-color-border-subtle, #e5e7eb);
  border-radius: var(--f9-radius-md, 8px);
  background: var(--f9-color-bg-surface, #ffffff);
}

.f9-route__state--error {
  border-color: var(--f9-color-danger, #dc2626);
  background: #fef2f2;
  color: #991b1b;
}

.f9-route__state h2 {
  margin: 0 0 var(--f9-space-xs, 6px);
  font-size: var(--f9-font-size-lg, 16px);
}

.f9-route__state p {
  margin: 0 0 var(--f9-space-xs, 6px);
}

.f9-route__meta {
  color: var(--f9-color-text-secondary, #57606a);
  font-size: var(--f9-font-size-sm, 12px);
}
</style>
