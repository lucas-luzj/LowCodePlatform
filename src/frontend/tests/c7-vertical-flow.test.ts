import { nextTick } from 'vue';
import { flushPromises, mount } from '@vue/test-utils';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import type { InteractionDefinition, UiDefinition } from '../src/shared/contracts';
import { createApiClient, UiDefinitionApiClient } from '../src/shared/api-client';
import App from '../src/app-shell/App.vue';
import { navigate } from '../src/app-shell/router';
import DesignerRouteView from '../src/app-shell/views/DesignerRouteView.vue';
import {
  createAddInteractionCommand,
  createUpdateNodePropsCommand,
} from '../src/designer/command-history';
import DesignerWorkbench from '../src/designer/workbench/DesignerWorkbench.vue';
import { createBlankDocument } from '../src/designer/workbench/document-utils';
import type { DesignerStore } from '../src/designer/workbench/store';
import {
  clearRegistry,
  registerBuiltinComponents,
} from '../src/ui-runtime/component-registry';

interface MockResponseInit {
  status?: number;
  body?: unknown;
}

function mockResponse(init: MockResponseInit = {}): Response {
  const status = init.status ?? 200;
  const rawBody = init.body === undefined ? '' : JSON.stringify(init.body);
  const response = {
    ok: status >= 200 && status < 300,
    status,
    statusText: '',
    headers: { get: () => null },
    text: () => Promise.resolve(rawBody),
  };
  return response as unknown as Response;
}

interface RecordedCall {
  url: string;
  method: string;
  headers: Record<string, string>;
  body: unknown;
}

interface FakeBackendOptions {
  definition?: UiDefinition;
  revision?: number;
  conflictOnSave?: boolean;
  conflictRevision?: number;
}

function createFakeBackend(options: FakeBackendOptions = {}) {
  const calls: RecordedCall[] = [];
  let stored: { definition: UiDefinition; revision: number } | null = options.definition
    ? { definition: options.definition, revision: options.revision ?? 1 }
    : null;

  const fetchImpl = vi.fn<typeof fetch>(async (input, init) => {
    const url = typeof input === 'string' ? input : input instanceof URL ? input.toString() : input.url;
    const method = init?.method ?? 'GET';
    const headers = (init?.headers ?? {}) as Record<string, string>;
    const rawBody = typeof init?.body === 'string' ? init.body : undefined;
    const body = rawBody ? (JSON.parse(rawBody) as Record<string, unknown>) : undefined;
    calls.push({ url, method, headers, body });
    const path = new URL(url).pathname;

    const uiMatch = /^\/api\/v1\/(?:management|runtime)\/applications\/([^/]+)\/ui-definitions\/([^/]+)$/.exec(path);
    if (uiMatch) {
      const pageId = decodeURIComponent(uiMatch[2] ?? '');
      if (method === 'GET') {
        if (!stored) {
          return mockResponse({
            status: 404,
            body: { code: 'UI_DEFINITION_NOT_FOUND', message: 'UI definition not found', correlation_id: 'corr-404' },
          });
        }
        return mockResponse({
          body: {
            page_id: pageId,
            revision: stored.revision,
            status: 'draft',
            schema_version: '1.0.0',
            content: stored.definition,
            content_hash: 'sha256:' + 'a'.repeat(64),
            created_at: '2026-12-28T00:00:00+00:00',
            updated_at: '2026-12-28T00:00:00+00:00',
          },
        });
      }
      if (method === 'PUT') {
        if (options.conflictOnSave) {
          const currentRevision = options.conflictRevision ?? (stored?.revision ?? 0) + 1;
          return mockResponse({
            status: 409,
            body: {
              code: 'UI_REVISION_CONFLICT',
              message: `UI definition revision conflict: current revision is ${currentRevision}.`,
              correlation_id: 'corr-409',
              current_revision: currentRevision,
            },
          });
        }
        const baseRevision = typeof body?.['base_revision'] === 'number' ? (body['base_revision'] as number) : -1;
        const currentRevision = stored?.revision ?? 0;
        if (baseRevision !== currentRevision) {
          return mockResponse({
            status: 409,
            body: {
              code: 'UI_REVISION_CONFLICT',
              message: `UI definition revision conflict: current revision is ${currentRevision}.`,
              correlation_id: 'corr-409',
              current_revision: currentRevision,
            },
          });
        }
        const nextRevision = currentRevision + 1;
        const definition = body?.['definition'] as UiDefinition;
        stored = { definition, revision: nextRevision };
        return mockResponse({
          status: nextRevision === 1 ? 201 : 200,
          body: {
            page_id: pageId,
            revision: nextRevision,
            status: 'draft',
            schema_version: '1.0.0',
            content: definition,
            content_hash: 'sha256:' + 'b'.repeat(64),
            created_at: '2026-12-28T00:00:00+00:00',
            updated_at: '2026-12-28T00:00:00+00:00',
          },
        });
      }
    }

    if (/\/api\/v1\/runtime\/applications\/[^/]+\/ui-definitions\/[^/]+\/interact\/authorize$/.test(path) && method === 'POST') {
      return mockResponse({
        body: {
          permitted: true,
          application_code: 'sales_demo',
          page_id: 'sales_order_entry',
          action: 'interact',
        },
      });
    }

    const opMatch = /^\/api\/v1\/runtime\/applications\/([^/]+)\/operations\/([^/]+)\/execute$/.exec(path);
    if (opMatch && method === 'POST') {
      const operationId = decodeURIComponent(opMatch[2] ?? '');
      return mockResponse({
        body: {
          status: 'Succeeded',
          operation_id: operationId,
          operation_version: body?.['operation_version'] ?? 1,
          execution_id: 'exec-1',
          output: { order_status: 'submitted' },
          idempotency_replayed: false,
          correlation_id: 'corr-op-ok',
        },
      });
    }

    return mockResponse({ status: 404, body: { code: 'NOT_FOUND', message: `unexpected ${method} ${url}` } });
  });

  return {
    fetchImpl,
    calls,
    getStored: () => stored,
  };
}

function buildSubmitInteraction(buttonNodeId: string): InteractionDefinition {
  return {
    interaction_id: 'submit_order',
    description: '提交订单',
    trigger: { type: 'click', source_node_id: buttonNodeId },
    input_mapping: [
      { target: 'order_id', source: 'context', path: 'record.id' },
      { target: 'target_record_id', source: 'context', path: 'record.id' },
      { target: 'expected_version', source: 'context', path: 'record.version' },
    ],
    action: {
      type: 'command',
      command: {
        operation_id: 'submit_sales_order',
        operation_version: 1,
        target: { entity_id: 'sales_order' },
        idempotency: { mode: 'auto', required: true },
      },
    },
    result_handling: {
      success: { feedback: { success: { message: '订单已提交', tone: 'success' } } },
      rejected: { message: '订单状态不允许提交' },
      failed: { feedback: { error: { message: '提交失败，请稍后重试', tone: 'error' } } },
      outcome_unknown: { message: '提交结果待确认，请先确认结果再继续' },
    },
    feedback: { loading: { message: '正在提交订单...' } },
  };
}

function workbenchStore(wrapper: ReturnType<typeof mount>): DesignerStore {
  const workbench = wrapper.findComponent(DesignerWorkbench);
  const vm = workbench.vm as unknown as { getStore: () => DesignerStore };
  return vm.getStore();
}

describe('C7 纵向集成链路：设计 → 保存 → 运行时渲染 → Operation 交互', () => {
  beforeEach(() => {
    clearRegistry();
    registerBuiltinComponents();
    navigate('/');
  });

  it('空白页经设计器添加组件/属性/交互并保存，运行时渲染并点击按钮调用正式 Operation API', async () => {
    const backend = createFakeBackend();
    const apiClient = createApiClient({
      baseUrl: 'https://api.form9.local',
      fetchImpl: backend.fetchImpl,
      getApiKey: () => 'admin-key',
      getActiveDepartmentId: () => 'dept-001',
      generateCorrelationId: () => 'corr-c7',
    });

    navigate('/designer/sales_demo/sales_order_entry');
    const wrapper = mount(App, {
      props: {
        apiClient,
        runtimeContext: {
          record: {
            id: '11111111-1111-4111-8111-111111111111',
            version: 3,
            status: 'draft',
          },
          form: { order_no: 'SO-001' },
        },
      },
    });
    await flushPromises();
    await nextTick();

    // 404 → 空白页 base_revision=0
    expect(wrapper.find('[data-testid="designer-workbench"]').exists()).toBe(true);
    const store = workbenchStore(wrapper);
    expect(store.getState().base_revision).toBe(0);
    expect(store.getState().document.page_id).toBe('sales_order_entry');
    expect(wrapper.find('[data-revision="true"]').text()).toContain('revision 0');
    expect(wrapper.find('[data-revision="true"]').text()).toContain('新建');

    // 设计器：添加容器与文本，通过属性面板修改文本属性
    await wrapper.find('[data-palette-item="add-stack"]').trigger('click');
    await nextTick();
    const stackId = store.getState().selectedNodeId ?? '';
    expect(stackId).not.toBe('');

    await wrapper.find('[data-palette-item="add-text"]').trigger('click');
    await nextTick();
    const textId = store.getState().selectedNodeId ?? '';
    expect(store.getParent(textId)?.nodeId).toBe(stackId);

    const textInput = wrapper.find('[data-prop="text"]');
    expect(textInput.exists()).toBe(true);
    await textInput.setValue('销售订单录入');
    await nextTick();
    const textNode = store.getNode(textId)?.layoutNode;
    expect(textNode?.type === 'component' ? textNode.component.props?.['text'] : undefined).toBe(
      '销售订单录入',
    );

    // 添加按钮并配置标签与交互引用
    await wrapper.find('[data-palette-item="add-button"]').trigger('click');
    await nextTick();
    const buttonId = store.getState().selectedNodeId ?? '';
    expect(store.getParent(buttonId)?.nodeId).toBe(stackId);
    const buttonNode = store.getNode(buttonId)?.layoutNode;
    const existingProps =
      buttonNode?.type === 'component' && buttonNode.component.props
        ? { ...buttonNode.component.props }
        : {};
    const updateResult = store.dispatch(
      createUpdateNodePropsCommand({
        nodeId: buttonId,
        props: { ...existingProps, label: '提交订单', interaction_id: 'submit_order' },
      }),
    );
    expect(updateResult.ok).toBe(true);

    // 添加 Operation command 交互
    const addInteraction = store.dispatch(
      createAddInteractionCommand({ interaction: buildSubmitInteraction(buttonId) }),
    );
    expect(addInteraction.ok).toBe(true);

    // 校验：无错误
    await wrapper.find('[data-action="validate"]').trigger('click');
    await nextTick();
    expect(wrapper.find('[data-validation-summary="true"]').text()).toContain('错误 0');

    // 保存：PUT 携带 base_revision=0 与完整 definition
    await wrapper.find('[data-action="save"]').trigger('click');
    await flushPromises();
    await nextTick();

    const putCalls = backend.calls.filter((call) => call.method === 'PUT');
    expect(putCalls).toHaveLength(1);
    const putCall = putCalls[0];
    expect(putCall?.url).toBe(
      'https://api.form9.local/api/v1/management/applications/sales_demo/ui-definitions/sales_order_entry',
    );
    const putBody = putCall?.body as { base_revision: number; definition: UiDefinition };
    expect(putBody.base_revision).toBe(0);
    expect(putBody.definition.page_id).toBe('sales_order_entry');
    expect(putBody.definition.interactions?.[0]?.action).toMatchObject({
      type: 'command',
      command: { operation_id: 'submit_sales_order', operation_version: 1 },
    });
    expect(JSON.stringify(putBody.definition)).toContain('提交订单');
    expect(wrapper.find('[data-save-status="true"]').text()).toContain('已保存');
    expect(store.getState().base_revision).toBe(1);
    expect(backend.getStored()?.revision).toBe(1);

    // 路由切换到运行时页面：加载已保存定义（GET）并渲染
    navigate('/runtime/sales_demo/sales_order_entry');
    await nextTick();
    await flushPromises();
    await nextTick();
    await flushPromises();

    const getCalls = backend.calls.filter((call) => call.method === 'GET');
    expect(getCalls.length).toBeGreaterThanOrEqual(2);
    expect(wrapper.find('[data-testid="runtime-page-host"]').attributes('data-state')).toBe('ready');
    expect(wrapper.find('.f9-text').text()).toBe('销售订单录入');
    const runtimeButton = wrapper.find('.f9-button[data-interaction-id="submit_order"]');
    expect(runtimeButton.exists()).toBe(true);
    expect(runtimeButton.text()).toContain('提交订单');

    // 点击交互按钮 → 调用正式 Operation API
    await runtimeButton.trigger('click');
    await flushPromises();
    await nextTick();

    const executeCalls = backend.calls.filter((call) => call.url.includes('/operations/'));
    expect(executeCalls).toHaveLength(1);
    const executeCall = executeCalls[0];
    expect(executeCall?.url).toBe(
      'https://api.form9.local/api/v1/runtime/applications/sales_demo/operations/submit_sales_order/execute',
    );
    expect(executeCall?.method).toBe('POST');
    expect(executeCall?.headers['If-Match']).toBe('"3"');
    const executeBody = executeCall?.body as Record<string, unknown>;
    expect(executeBody['operation_version']).toBe(1);
    expect(executeBody['input']).toEqual({ order_id: '11111111-1111-4111-8111-111111111111' });
    expect(executeBody['target_record_id']).toBe('11111111-1111-4111-8111-111111111111');
    expect(executeBody['expected_version']).toBe(3);
    expect(typeof executeBody['idempotency_key']).toBe('string');
    expect(String(executeBody['idempotency_key']).startsWith('f9-itx-')).toBe(true);
    expect(Object.keys(executeBody).sort()).toEqual([
      'expected_version',
      'idempotency_key',
      'input',
      'operation_version',
      'target_record_id',
    ]);
    expect(backend.calls.some((call) => call.url.includes('/records'))).toBe(false);

    // 成功反馈展示
    const feedback = wrapper.find(
      '[data-testid="interaction-feedback"][data-interaction-id="submit_order"]',
    );
    expect(feedback.attributes('data-status')).toBe('succeeded');
    expect(feedback.text()).toContain('订单已提交');
    expect(feedback.attributes('data-correlation-id')).toBe('corr-op-ok');
    expect(feedback.attributes('data-idempotency-key')).toBe(String(executeBody['idempotency_key']));

    // 重复点击按幂等规则处理：不重复发起网络请求
    await runtimeButton.trigger('click');
    await flushPromises();
    expect(backend.calls.filter((call) => call.url.includes('/operations/'))).toHaveLength(1);

    wrapper.unmount();
  });

  it('409 保存冲突在界面显示且不覆盖服务器版本', async () => {
    const initial = createBlankDocument({ page_id: 'conflict_page', title: '冲突页' });
    const initialView = initial.views[0];
    if (initialView && initialView.layout.type !== 'component') {
      initialView.layout.children = [
        {
          id: 'original_text',
          type: 'component',
          component: {
            component_id: 'core.text',
            version: '1.0.0',
            props: { text: '服务器已有内容' },
          },
        },
      ];
    }
    const backend = createFakeBackend({
      definition: initial,
      revision: 2,
      conflictOnSave: true,
      conflictRevision: 3,
    });
    const apiClient = createApiClient({
      baseUrl: 'https://api.form9.local',
      fetchImpl: backend.fetchImpl,
      getApiKey: () => 'admin-key',
    });
    const wrapper = mount(DesignerRouteView, {
      props: {
        appCode: 'sales_demo',
        pageId: 'conflict_page',
        uiDefinitionApiClient: new UiDefinitionApiClient(apiClient),
      },
    });
    await flushPromises();
    await nextTick();

    expect(wrapper.find('[data-testid="designer-workbench"]').exists()).toBe(true);
    const store = workbenchStore(wrapper);
    expect(store.getState().base_revision).toBe(2);
    expect(wrapper.find('[data-revision="true"]').text()).toContain('revision 2');

    await wrapper.find('[data-palette-item="add-text"]').trigger('click');
    await nextTick();
    expect(store.getState().dirty).toBe(true);
    const localNodeCount = (() => {
      const view = store.getState().document.views[0];
      return view && view.layout.type !== 'component' ? view.layout.children.length : 0;
    })();
    expect(localNodeCount).toBeGreaterThan(1);

    await wrapper.find('[data-action="save"]').trigger('click');
    await flushPromises();
    await nextTick();

    const conflictBanner = wrapper.find('[data-conflict="true"]');
    expect(conflictBanner.exists()).toBe(true);
    expect(conflictBanner.text()).toContain('保存冲突');
    expect(conflictBanner.text()).toContain('未覆盖服务器版本');
    expect(wrapper.find('[data-conflict-base-revision="true"]').text()).toBe('base_revision=2');
    expect(wrapper.find('[data-conflict-server-revision="true"]').text()).toBe('server_revision=3');
    expect(wrapper.find('[data-save-status="true"]').text()).toContain('保存冲突');

    const putCalls = backend.calls.filter((call) => call.method === 'PUT');
    expect(putCalls).toHaveLength(1);
    expect((putCalls[0]?.body as { base_revision: number }).base_revision).toBe(2);

    // 本地修改保留、base_revision 不被覆盖，服务器定义未变化
    expect(store.getState().base_revision).toBe(2);
    expect(store.getState().dirty).toBe(true);
    expect(store.getState().lastConflict?.server_revision).toBe(3);
    const stored = backend.getStored();
    expect(stored?.revision).toBe(2);
    const storedView = stored?.definition.views[0];
    expect(
      storedView && storedView.layout.type !== 'component' ? storedView.layout.children.length : -1,
    ).toBe(1);

    wrapper.unmount();
  });
});
