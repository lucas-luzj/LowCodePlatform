import { nextTick } from 'vue';
import { flushPromises, mount } from '@vue/test-utils';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import type { InteractionDefinition, LayoutNode, UiDefinition } from '../src/shared/contracts';
import { createApiClient, UiDefinitionApiClient } from '../src/shared/api-client';
import {
  clearRegistry,
  registerBuiltinComponents,
} from '../src/ui-runtime/component-registry';
import {
  createBlankDocument,
  createComponentNode,
} from '../src/designer/workbench';
import RuntimePageHost from '../src/ui-runtime/page-host/RuntimePageHost.vue';
import RuntimeRouteView from '../src/app-shell/views/RuntimeRouteView.vue';
import { compileRuntimePlan } from '../src/ui-runtime/page-host';
import type { BindingLoadState, RuntimePageStatus, RuntimeViewportInfo } from '../src/ui-runtime/page-host';

interface MockResponseInit {
  status?: number;
  body?: unknown;
  headers?: Record<string, string>;
}

function mockResponse(init: MockResponseInit = {}): Response {
  const status = init.status ?? 200;
  const rawBody = init.body === undefined ? '' : JSON.stringify(init.body);
  const headerMap = new Map(
    Object.entries(init.headers ?? {}).map(([key, value]) => [key.toLowerCase(), value]),
  );
  const response = {
    ok: status >= 200 && status < 300,
    status,
    statusText: '',
    headers: { get: (name: string) => headerMap.get(name.toLowerCase()) ?? null },
    text: () => Promise.resolve(rawBody),
  };
  return response as unknown as Response;
}

function uiRecord(pageId: string, content: UiDefinition, revision: number): Record<string, unknown> {
  return {
    page_id: pageId,
    revision,
    status: 'draft',
    schema_version: '1.0.0',
    content,
    content_hash: 'sha256:' + 'a'.repeat(64),
    created_at: '2026-12-28T00:00:00+00:00',
    updated_at: '2026-12-28T00:00:00+00:00',
  };
}

interface HostVm {
  getPageId: () => string;
  getRevision: () => number;
  getStatus: () => RuntimePageStatus;
  getViewport: () => RuntimeViewportInfo;
  getPlan: () => { revision: number; page_id: string } | null;
  getDefinition: () => UiDefinition | null;
  getDiagnostics: () => Array<{ code: string; severity: string }>;
  getBindingStates: () => BindingLoadState[];
  getFeedback: () => Array<{ interaction_id: string; status: string }>;
  load: () => Promise<void>;
  refresh: () => Promise<void>;
}

function hostVm(wrapper: { vm: unknown }): HostVm {
  return wrapper.vm as unknown as HostVm;
}

function buildOrderPage(pageId = 'sales_order_entry'): UiDefinition {
  const doc = createBlankDocument({ page_id: pageId, title: '销售订单录入' });
  const view = doc.views[0];
  if (!view || view.layout.type === 'component') {
    return doc;
  }
  const text = createComponentNode(
    'core.text',
    '1.0.0',
    { text: '销售订单录入页' },
    { id: 'title_text' },
  );
  const button = createComponentNode(
    'core.button',
    '1.0.0',
    { label: '提交订单', interaction_id: 'submit_order' },
    { id: 'submit_button' },
  );
  view.layout.children = [text, button];
  doc.interactions = [
    {
      interaction_id: 'submit_order',
      description: '提交订单',
      trigger: { type: 'click', source_node_id: 'submit_button' },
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
        success: {
          feedback: { success: { message: '订单已提交', tone: 'success' } },
        },
        rejected: { message: '订单状态不允许提交' },
        failed: { feedback: { error: { message: '提交失败，请稍后重试', tone: 'error' } } },
        outcome_unknown: { message: '提交结果待确认，请先确认结果再继续' },
      },
      feedback: { loading: { message: '正在提交订单...' } },
    },
  ];
  return doc;
}

function makeHostSetup(
  definition: UiDefinition | null,
  options: {
    revision?: number;
    missingCode?: string;
    pageInteractStatus?: number;
    operationResponder?: (body: Record<string, unknown>, operationId: string) => Response;
  } = {},
) {
  const calls: Array<{ url: string; method: string; headers: Record<string, string>; body: unknown }> = [];
  const fetchImpl = vi.fn<typeof fetch>(async (input, init) => {
    const url = typeof input === 'string' ? input : input instanceof URL ? input.toString() : input.url;
    const method = init?.method ?? 'GET';
    const headers = (init?.headers ?? {}) as Record<string, string>;
    const rawBody = typeof init?.body === 'string' ? init.body : undefined;
    const body = rawBody ? (JSON.parse(rawBody) as unknown) : undefined;
    calls.push({ url, method, headers, body });
    const path = new URL(url).pathname;
    if (/\/ui-definitions\/[^/]+$/.test(path) && method === 'GET') {
      if (!definition) {
        return mockResponse({
          status: 404,
          body: {
            code: options.missingCode ?? 'UI_DEFINITION_NOT_FOUND',
            message: 'not found',
            correlation_id: 'corr-404',
          },
        });
      }
      return mockResponse({ body: uiRecord('sales_order_entry', definition, options.revision ?? 1) });
    }
    if (/\/ui-definitions\/[^/]+\/interact\/authorize$/.test(path) && method === 'POST') {
      const status = options.pageInteractStatus ?? 200;
      return status === 200
        ? mockResponse({
            body: {
              permitted: true,
              application_code: 'sales_demo',
              page_id: 'sales_order_entry',
              action: 'interact',
            },
          })
        : mockResponse({
            status,
            body: {
              code: 'PAGE_ACCESS_DENIED',
              message: 'The principal is not authorized to interact with this page.',
              correlation_id: 'corr-page-interact-denied',
            },
          });
    }
    const opMatch = /^\/api\/v1\/runtime\/applications\/[^/]+\/operations\/([^/]+)\/execute$/.exec(path);
    if (opMatch && method === 'POST') {
      const operationId = decodeURIComponent(opMatch[1] ?? '');
      if (options.operationResponder) {
        return options.operationResponder((body ?? {}) as Record<string, unknown>, operationId);
      }
      return mockResponse({
        body: {
          status: 'Succeeded',
          operation_id: operationId,
          operation_version: 1,
          output: { ok: true },
          correlation_id: 'corr-op-ok',
        },
      });
    }
    return mockResponse({ status: 404, body: { code: 'NOT_FOUND', message: `unexpected ${url}` } });
  });
  const apiClient = createApiClient({
    baseUrl: 'https://api.form9.local',
    fetchImpl,
    getApiKey: () => 'test-key',
    generateCorrelationId: () => 'corr-test',
  });
  const uiClient = new UiDefinitionApiClient(apiClient);
  return { fetchImpl, apiClient, uiClient, calls };
}

describe('C7 RuntimePageHost 加载、状态与渲染', () => {
  beforeEach(() => {
    clearRegistry();
    registerBuiltinComponents();
  });

  it('加载已保存 UI Definition，编译 Render Plan 并渲染组件，暴露 pageId/revision/viewport/plan', async () => {
    const definition = buildOrderPage();
    const { apiClient, uiClient, calls } = makeHostSetup(definition, { revision: 3 });
    const wrapper = mount(RuntimePageHost, {
      props: {
        appCode: 'sales_demo',
        pageId: 'sales_order_entry',
        apiClient,
        uiDefinitionApiClient: uiClient,
        viewport: 'pc',
      },
    });
    expect(['idle', 'loading']).toContain(wrapper.attributes('data-state'));
    await flushPromises();
    await nextTick();

    expect(wrapper.attributes('data-state')).toBe('ready');
    expect(wrapper.find('.f9-text').text()).toBe('销售订单录入页');
    expect(wrapper.find('.f9-button').text()).toContain('提交订单');
    expect(calls[0]?.url).toBe(
      'https://api.form9.local/api/v1/runtime/applications/sales_demo/ui-definitions/sales_order_entry',
    );
    expect(calls[0]?.method).toBe('GET');

    const vm = hostVm(wrapper);
    expect(vm.getPageId()).toBe('sales_order_entry');
    expect(vm.getRevision()).toBe(3);
    expect(vm.getStatus()).toBe('ready');
    expect(vm.getViewport().width).toBe(1280);
    expect(vm.getViewport().breakpoint).toBe('xl');
    expect(vm.getPlan()?.revision).toBe(3);
    expect(vm.getPlan()?.page_id).toBe('sales_order_entry');
    expect(vm.getDefinition()?.title).toBe('销售订单录入');

    await vm.refresh();
    expect(calls.filter((call) => call.method === 'GET')).toHaveLength(2);
    wrapper.unmount();
  });

  it('加载过程中展示加载状态，完成后切换为就绪', async () => {
    const definition = buildOrderPage();
    let resolveFetch: (response: Response) => void = () => undefined;
    const pending = new Promise<Response>((resolve) => {
      resolveFetch = resolve;
    });
    const fetchImpl = vi.fn<typeof fetch>(() => pending);
    const apiClient = createApiClient({ baseUrl: 'https://api.form9.local', fetchImpl });
    const wrapper = mount(RuntimePageHost, {
      props: {
        appCode: 'sales_demo',
        pageId: 'sales_order_entry',
        apiClient,
        uiDefinitionApiClient: new UiDefinitionApiClient(apiClient),
      },
    });
    await nextTick();
    expect(wrapper.attributes('data-state')).toBe('loading');
    expect(wrapper.find('[data-state-panel="loading"]').text()).toContain('正在加载页面定义');
    resolveFetch(mockResponse({ body: uiRecord('sales_order_entry', definition, 2) }));
    await flushPromises();
    await nextTick();
    expect(wrapper.attributes('data-state')).toBe('ready');
    expect(wrapper.find('.f9-text').text()).toBe('销售订单录入页');
    wrapper.unmount();
  });

  it('未保存（404）、空页面与加载错误状态明确', async () => {
    const missing = makeHostSetup(null);
    const missingWrapper = mount(RuntimePageHost, {
      props: {
        appCode: 'sales_demo',
        pageId: 'missing_page',
        apiClient: missing.apiClient,
        uiDefinitionApiClient: missing.uiClient,
      },
    });
    await flushPromises();
    expect(missingWrapper.attributes('data-state')).toBe('unsaved');
    expect(missingWrapper.find('[data-state-panel="unsaved"]').text()).toContain('页面尚未保存');
    missingWrapper.unmount();

    const unpublished = makeHostSetup(null, { missingCode: 'UI_DEFINITION_NOT_PUBLISHED' });
    const unpublishedWrapper = mount(RuntimePageHost, {
      props: {
        appCode: 'sales_demo',
        pageId: 'draft_page',
        apiClient: unpublished.apiClient,
        uiDefinitionApiClient: unpublished.uiClient,
      },
    });
    await flushPromises();
    expect(unpublishedWrapper.attributes('data-state')).toBe('unsaved');
    expect(unpublishedWrapper.find('[data-state-panel="unsaved"]').text()).toContain('页面尚未发布');
    expect(unpublishedWrapper.find('[data-state-panel="unsaved"]').text()).not.toContain('页面尚未保存');
    unpublishedWrapper.unmount();

    const emptyDoc = createBlankDocument({ page_id: 'empty_page', title: '空页面' });
    const empty = makeHostSetup(emptyDoc);
    const emptyWrapper = mount(RuntimePageHost, {
      props: {
        appCode: 'sales_demo',
        pageId: 'empty_page',
        apiClient: empty.apiClient,
        uiDefinitionApiClient: empty.uiClient,
      },
    });
    await flushPromises();
    expect(emptyWrapper.attributes('data-state')).toBe('empty');
    expect(emptyWrapper.find('[data-state-panel="empty"]').text()).toContain('页面暂无内容');
    emptyWrapper.unmount();

    const errorFetch = vi.fn<typeof fetch>().mockResolvedValue(
      mockResponse({
        status: 500,
        body: { code: 'INTERNAL_ERROR', message: '服务端异常', correlation_id: 'corr-500' },
      }),
    );
    const errorClient = createApiClient({ baseUrl: 'https://api.form9.local', fetchImpl: errorFetch });
    const errorWrapper = mount(RuntimePageHost, {
      props: {
        appCode: 'sales_demo',
        pageId: 'error_page',
        apiClient: errorClient,
        uiDefinitionApiClient: new UiDefinitionApiClient(errorClient),
      },
    });
    await flushPromises();
    expect(errorWrapper.attributes('data-state')).toBe('error');
    const panel = errorWrapper.find('[data-state-panel="error"]');
    expect(panel.text()).toContain('INTERNAL_ERROR');
    expect(panel.text()).toContain('服务端异常');
    expect(panel.text()).toContain('corr-500');
    errorWrapper.unmount();
  });

  it('无效定义在运行时被拒绝：不渲染业务组件，显示诊断', async () => {
    const invalidDoc = createBlankDocument({ page_id: 'invalid_page', title: '无效页面' });
    const view = invalidDoc.views[0];
    if (view && view.layout.type !== 'component') {
      view.layout.children = [
        createComponentNode('core.text', '1.0.0', { text: '不应渲染' }, { id: 'bad_text' }),
        createComponentNode('core.unknown', '1.0.0', {}, { id: 'unknown_comp' }),
      ];
    }
    const { apiClient, uiClient } = makeHostSetup(invalidDoc);
    const wrapper = mount(RuntimePageHost, {
      props: {
        appCode: 'sales_demo',
        pageId: 'invalid_page',
        apiClient,
        uiDefinitionApiClient: uiClient,
      },
    });
    await flushPromises();
    await nextTick();

    expect(wrapper.attributes('data-state')).toBe('invalid');
    expect(wrapper.find('[data-state-panel="invalid"]').exists()).toBe(true);
    expect(wrapper.find('[data-diagnostic-code="UNKNOWN_COMPONENT"]').exists()).toBe(true);
    expect(wrapper.find('.f9-text').exists()).toBe(false);
    expect(wrapper.find('.f9-button').exists()).toBe(false);
    expect(wrapper.text()).not.toContain('不应渲染');
    wrapper.unmount();

    const badPropDoc = createBlankDocument({ page_id: 'bad_prop_page', title: '非法属性' });
    const badView = badPropDoc.views[0];
    if (badView && badView.layout.type !== 'component') {
      badView.layout.children = [
        createComponentNode('core.text', '1.0.0', { text: 123 }, { id: 'bad_prop' }) as LayoutNode,
      ];
    }
    const compiled = compileRuntimePlan(badPropDoc);
    expect(compiled.ok).toBe(false);
    if (!compiled.ok) {
      expect(compiled.diagnostics.some((item) => item.code === 'INVALID_PROP_TYPE')).toBe(true);
    }
  });

  it('401 未认证与 403 无权访问展示明确提示', async () => {
    const unauthorizedFetch = vi.fn<typeof fetch>().mockResolvedValue(
      mockResponse({
        status: 401,
        body: { code: 'AUTH_UNAUTHORIZED', message: '认证已失效', correlation_id: 'corr-401' },
      }),
    );
    const unauthorizedClient = createApiClient({ baseUrl: 'https://api.form9.local', fetchImpl: unauthorizedFetch });
    const unauthorizedWrapper = mount(RuntimePageHost, {
      props: {
        appCode: 'sales_demo',
        pageId: 'sales_order_entry',
        apiClient: unauthorizedClient,
        uiDefinitionApiClient: new UiDefinitionApiClient(unauthorizedClient),
      },
    });
    await flushPromises();
    expect(unauthorizedWrapper.attributes('data-state')).toBe('unauthorized');
    const unauthorizedPanel = unauthorizedWrapper.find('[data-state-panel="unauthorized"]');
    expect(unauthorizedPanel.text()).toContain('401');
    expect(unauthorizedPanel.text()).toContain('认证已失效');
    expect(unauthorizedPanel.text()).toContain('corr-401');
    unauthorizedWrapper.unmount();

    const forbiddenFetch = vi.fn<typeof fetch>().mockResolvedValue(
      mockResponse({
        status: 403,
        body: { code: 'FORBIDDEN', message: '无权访问该页面', correlation_id: 'corr-403' },
      }),
    );
    const forbiddenClient = createApiClient({ baseUrl: 'https://api.form9.local', fetchImpl: forbiddenFetch });
    const forbiddenWrapper = mount(RuntimePageHost, {
      props: {
        appCode: 'sales_demo',
        pageId: 'sales_order_entry',
        apiClient: forbiddenClient,
        uiDefinitionApiClient: new UiDefinitionApiClient(forbiddenClient),
      },
    });
    await flushPromises();
    expect(forbiddenWrapper.attributes('data-state')).toBe('forbidden');
    const forbiddenPanel = forbiddenWrapper.find('[data-state-panel="forbidden"]');
    expect(forbiddenPanel.text()).toContain('403');
    expect(forbiddenPanel.text()).toContain('无权访问');
    expect(forbiddenPanel.text()).toContain('corr-403');
    forbiddenWrapper.unmount();
  });

  it('数据绑定由注入的 fake data source 提供，并投影到 data.data_list 行数据', async () => {
    const doc = createBlankDocument({ page_id: 'order_list', title: '销售订单列表' });
    const view = doc.views[0];
    if (!view || view.layout.type === 'component') {
      throw new Error('unexpected view');
    }
    view.data_source = {
      binding_id: 'orders_binding',
      source: { type: 'bqm_query', query_id: 'sales_order_list_query', query_version: 1 },
      pagination: { mode: 'offset', page_size: 20 },
    };
    view.layout.children = [
      createComponentNode(
        'data.data_list',
        '1.0.0',
        {
          binding_id: 'orders_binding',
          title: '订单列表',
          columns: [
            { field_id: 'order_no', title: '订单号', format: 'plain_text' },
            { field_id: 'amount', title: '金额', format: 'plain_text' },
          ],
          view_mode: 'auto',
        },
        { id: 'order_list_component' },
      ),
    ];
    const { apiClient, uiClient } = makeHostSetup(doc);
    const loader = vi.fn<
      (binding: { binding_id: string; kind: string }, context: { page?: { id?: string } }) => Promise<unknown>
    >(async () => ({
      items: [
        { id: 'r1', version: 1, data: { order_no: 'SO-001', amount: 150 } },
        { id: 'r2', version: 1, data: { order_no: 'SO-002', amount: 260 } },
      ],
      page: 1,
      page_size: 20,
      total_count: 2,
      has_more: false,
    }));
    const wrapper = mount(RuntimePageHost, {
      props: {
        appCode: 'sales_demo',
        pageId: 'order_list',
        apiClient,
        uiDefinitionApiClient: uiClient,
        viewport: 'pc',
        dataSources: { loadBinding: loader },
      },
    });
    await flushPromises();
    await nextTick();

    expect(loader).toHaveBeenCalledTimes(1);
    const [binding, context] = loader.mock.calls[0] ?? [];
    expect(binding?.binding_id).toBe('orders_binding');
    expect(binding?.kind).toBe('bqm_query');
    expect(context?.page?.id).toBe('order_list');

    const states = hostVm(wrapper).getBindingStates();
    expect(states).toHaveLength(1);
    expect(states[0]?.status).toBe('success');
    expect(wrapper.text()).toContain('SO-001');
    expect(wrapper.text()).toContain('SO-002');
    expect(wrapper.text()).toContain('150');
    expect(wrapper.find('.f9-datalist--auto').exists()).toBe(true);
    wrapper.unmount();
  });

  it('PC/手机视口切换：响应式隐藏节点与 DataList 卡片降级生效', async () => {
    const doc = createBlankDocument({ page_id: 'responsive_page', title: '响应式页面' });
    const view = doc.views[0];
    if (!view || view.layout.type === 'component') {
      throw new Error('unexpected view');
    }
    const desktopOnly = createComponentNode(
      'core.text',
      '1.0.0',
      { text: '仅桌面可见' },
      { id: 'desktop_only' },
    );
    desktopOnly.responsive = [{ breakpoint: 'sm', hidden: true }];
    const dataList = createComponentNode(
      'data.data_list',
      '1.0.0',
      {
        binding_id: 'orders_binding',
        title: '订单列表',
        columns: [{ field_id: 'order_no', title: '订单号', format: 'plain_text' }],
        view_mode: 'auto',
      },
      { id: 'list_component' },
    );
    view.data_source = {
      binding_id: 'orders_binding',
      source: { type: 'bqm_query', query_id: 'sales_order_list_query', query_version: 1 },
    };
    view.layout.children = [desktopOnly, dataList];

    const { apiClient, uiClient } = makeHostSetup(doc);
    const wrapper = mount(RuntimeRouteView, {
      props: {
        appCode: 'sales_demo',
        pageId: 'responsive_page',
        apiClient,
        uiDefinitionApiClient: uiClient,
        dataSources: {
          loadBinding: () => ({ rows: [{ order_no: 'SO-100' }] }),
        },
      },
    });
    await flushPromises();
    await nextTick();

    const host = wrapper.find('[data-testid="runtime-page-host"]');
    expect(host.attributes('data-viewport')).toBe('pc');
    expect(host.attributes('data-breakpoint')).toBe('xl');
    expect(wrapper.text()).toContain('仅桌面可见');
    expect(wrapper.find('.f9-datalist--auto').exists()).toBe(true);

    await wrapper.find('[data-viewport-switch="mobile"]').trigger('click');
    await nextTick();
    expect(host.attributes('data-viewport')).toBe('mobile');
    expect(host.attributes('data-breakpoint')).toBe('sm');
    expect(host.attributes('data-viewport-width')).toBe('375');
    expect(wrapper.text()).not.toContain('仅桌面可见');
    expect(wrapper.find('.f9-datalist--cards').exists()).toBe(true);
    expect(wrapper.text()).toContain('SO-100');

    await wrapper.find('[data-viewport-switch="pc"]').trigger('click');
    await nextTick();
    expect(host.attributes('data-viewport')).toBe('pc');
    expect(wrapper.text()).toContain('仅桌面可见');
    wrapper.unmount();
  });

  it('交互结果反馈：Rejected / Failed / OutcomeUnknown 与 403 拒绝均有明确展示', async () => {
    const doc = createBlankDocument({ page_id: 'feedback_page', title: '交互反馈' });
    const view = doc.views[0];
    if (!view || view.layout.type === 'component') {
      throw new Error('unexpected view');
    }
    const buildButton = (id: string, label: string, interactionId: string) =>
      createComponentNode('core.button', '1.0.0', { label, interaction_id: interactionId }, { id });
    view.layout.children = [
      buildButton('btn_reject', '拒绝', 'reject_order'),
      buildButton('btn_fail', '失败', 'fail_order'),
      buildButton('btn_unknown', '未知', 'unknown_order'),
      buildButton('btn_forbidden', '越权', 'forbidden_order'),
    ];
    const commandInteraction = (
      interactionId: string,
      nodeId: string,
      operationId: string,
      branchKey: 'rejected' | 'failed' | 'outcome_unknown' | 'success',
    ): InteractionDefinition => {
      const result_handling =
        branchKey === 'rejected'
          ? { rejected: { feedback: { warning: { message: '订单状态不允许提交', tone: 'warning' as const } } } }
          : branchKey === 'failed'
            ? { failed: { feedback: { error: { message: '提交失败，请稍后重试', tone: 'error' as const } } } }
            : branchKey === 'outcome_unknown'
              ? {
                  outcome_unknown: {
                    feedback: { warning: { message: '提交结果待确认，请先确认结果再继续', tone: 'warning' as const } },
                  },
                }
              : { success: { feedback: { success: { message: '操作成功', tone: 'success' as const } } } };
      return {
        interaction_id: interactionId,
        trigger: { type: 'click', source_node_id: nodeId },
        action: {
          type: 'command',
          command: { operation_id: operationId, operation_version: 1 },
        },
        result_handling,
      };
    };
    doc.interactions = [
      commandInteraction('reject_order', 'btn_reject', 'reject_sales_order', 'rejected'),
      commandInteraction('fail_order', 'btn_fail', 'fail_sales_order', 'failed'),
      commandInteraction('unknown_order', 'btn_unknown', 'unknown_sales_order', 'outcome_unknown'),
      commandInteraction('forbidden_order', 'btn_forbidden', 'forbidden_sales_order', 'failed'),
    ];

    const { apiClient, uiClient, calls } = makeHostSetup(doc, {
      operationResponder: (body, operationId) => {
        if (operationId === 'reject_sales_order') {
          return mockResponse({
            body: {
              status: 'Rejected',
              operation_id: operationId,
              operation_version: 1,
              error: { code: 'OPERATION_PRECONDITION_FAILED', message: '订单状态不允许提交' },
              correlation_id: 'corr-reject',
            },
          });
        }
        if (operationId === 'fail_sales_order') {
          return mockResponse({
            status: 500,
            body: { code: 'OPERATION_INTERNAL_ERROR', message: '执行失败', correlation_id: 'corr-fail' },
          });
        }
        if (operationId === 'unknown_sales_order') {
          return mockResponse({
            status: 503,
            body: { code: 'SERVICE_UNAVAILABLE', message: '服务暂不可用', correlation_id: 'corr-unknown' },
          });
        }
        if (operationId === 'forbidden_sales_order') {
          return mockResponse({
            status: 403,
            body: { code: 'OPERATION_FORBIDDEN', message: '无权执行该操作', correlation_id: 'corr-forbidden' },
          });
        }
        return mockResponse({ status: 404, body: { code: 'NOT_FOUND', message: String(body['operation_version']) } });
      },
    });
    const wrapper = mount(RuntimePageHost, {
      props: {
        appCode: 'sales_demo',
        pageId: 'feedback_page',
        apiClient,
        uiDefinitionApiClient: uiClient,
        context: { record: { id: 'order-1', version: 2 } },
      },
    });
    await flushPromises();
    await nextTick();

    await wrapper.find('.f9-button[data-interaction-id="reject_order"]').trigger('click');
    await flushPromises();
    const rejected = wrapper.find('[data-testid="interaction-feedback"][data-interaction-id="reject_order"]');
    expect(rejected.attributes('data-status')).toBe('rejected');
    expect(rejected.text()).toContain('订单状态不允许提交');
    expect(rejected.attributes('data-error-code')).toBe('OPERATION_PRECONDITION_FAILED');
    expect(rejected.text()).toContain('corr-reject');

    await wrapper.find('.f9-button[data-interaction-id="fail_order"]').trigger('click');
    await flushPromises();
    const failed = wrapper.find('[data-testid="interaction-feedback"][data-interaction-id="fail_order"]');
    expect(failed.attributes('data-status')).toBe('failed');
    expect(failed.text()).toContain('提交失败，请稍后重试');
    expect(failed.attributes('data-error-code')).toBe('OPERATION_INTERNAL_ERROR');
    expect(failed.text()).toContain('corr-fail');

    await wrapper.find('.f9-button[data-interaction-id="unknown_order"]').trigger('click');
    await flushPromises();
    const unknown = wrapper.find('[data-testid="interaction-feedback"][data-interaction-id="unknown_order"]');
    expect(unknown.attributes('data-status')).toBe('outcome_unknown');
    expect(unknown.text()).toContain('提交结果待确认');
    expect(unknown.text()).toContain('corr-unknown');
    expect(unknown.find('[data-action="reconcile"]').exists()).toBe(true);

    await wrapper.find('.f9-button[data-interaction-id="forbidden_order"]').trigger('click');
    await flushPromises();
    const forbidden = wrapper.find('[data-testid="interaction-feedback"][data-interaction-id="forbidden_order"]');
    expect(forbidden.attributes('data-status')).toBe('failed');
    expect(forbidden.text()).toContain('无权执行该操作');
    expect(forbidden.attributes('data-error-code')).toBe('OPERATION_FORBIDDEN');

    // Each operation has an independent page.interact check immediately before dispatch.
    const interactCalls = calls.filter((call) => call.url.endsWith('/interact/authorize'));
    const executeCalls = calls.filter((call) => call.url.includes('/operations/'));
    expect(interactCalls).toHaveLength(4);
    expect(interactCalls.every((call) => call.method === 'POST')).toBe(true);
    expect(executeCalls).toHaveLength(4);
    expect(executeCalls.every((call) => call.url.endsWith('/execute') && call.method === 'POST')).toBe(true);
    for (const execute of executeCalls) {
      const executeIndex = calls.indexOf(execute);
      expect(calls[executeIndex - 1]?.url).toContain('/interact/authorize');
    }
    expect(calls.some((call) => call.url.includes('/records'))).toBe(false);
    wrapper.unmount();
  });

  it('page.interact 被拒绝时不向 Operation Runtime 发送请求', async () => {
    const doc = buildOrderPage();
    const { apiClient, uiClient, calls } = makeHostSetup(doc, { pageInteractStatus: 403 });
    const wrapper = mount(RuntimePageHost, {
      props: {
        appCode: 'sales_demo',
        pageId: 'sales_order_entry',
        apiClient,
        uiDefinitionApiClient: uiClient,
      },
    });
    await flushPromises();

    await wrapper.find('.f9-button').trigger('click');
    await flushPromises();

    const feedback = wrapper.find('[data-testid="interaction-feedback"][data-interaction-id="submit_order"]');
    expect(feedback.attributes('data-status')).toBe('failed');
    expect(feedback.attributes('data-error-code')).toBe('PAGE_ACCESS_DENIED');
    expect(feedback.text()).toContain('not authorized to interact');
    expect(calls.filter((call) => call.url.endsWith('/interact/authorize'))).toHaveLength(1);
    expect(calls.some((call) => call.url.includes('/operations/') && call.method === 'POST')).toBe(false);
    wrapper.unmount();
  });
  it('表单提交必须先通过 page.interact 授权，403 时不调用 Operation Runtime', async () => {
    const doc = createBlankDocument({ page_id: 'sales_order_form', title: '销售订单表单' });
    const view = doc.views[0];
    if (!view) {
      throw new Error('missing default view');
    }
    view.data_source = {
      binding_id: 'sales_order_form_binding',
      source: { type: 'bqm_query', query_id: 'sales_order_form_query', query_version: 1 },
      parameters: [
        { name: 'view_kind', source: 'literal', value: 'form' },
        { name: 'entity_id', source: 'literal', value: 'sales_order' },
        {
          name: 'entity_fields',
          source: 'literal',
          value: JSON.stringify([{ field_id: 'customer_name', name: '客户名称', type: 'string' }]),
        },
        {
          name: 'fields',
          source: 'literal',
          value: JSON.stringify([{ field_id: 'customer_name', label: '客户名称' }]),
        },
        { name: 'submit_interaction_id', source: 'literal', value: 'save_sales_order' },
      ],
    };
    view.layout.children = [
      createComponentNode(
        'core.input',
        '1.0.0',
        { name: 'customer_name', label: '客户名称', type: 'text' },
        { id: 'customer_name_input' },
      ),
    ];
    doc.interactions = [
      {
        interaction_id: 'save_sales_order',
        trigger: { type: 'submit' },
        input_mapping: [{ target: 'customer_name', source: 'form_value', path: 'form.customer_name' }],
        action: {
          type: 'command',
          command: {
            operation_id: 'save_sales_order',
            operation_version: 1,
            target: { entity_id: 'sales_order' },
          },
        },
      },
    ];

    const { apiClient, uiClient, calls } = makeHostSetup(doc, { pageInteractStatus: 403 });
    const wrapper = mount(RuntimePageHost, {
      props: {
        appCode: 'sales_demo',
        pageId: 'sales_order_form',
        apiClient,
        uiDefinitionApiClient: uiClient,
      },
    });
    await flushPromises();
    await nextTick();

    expect(wrapper.find('.f9-form').exists()).toBe(true);
    await wrapper.find('form.f9-form').trigger('submit');
    await flushPromises();

    const interactCalls = calls.filter((call) => call.url.endsWith('/interact/authorize'));
    expect(interactCalls).toHaveLength(1);
    expect(interactCalls[0]?.method).toBe('POST');
    expect(calls.some((call) => call.url.includes('/operations/') && call.method === 'POST')).toBe(false);
    expect(wrapper.find('[data-form-state="forbidden"]').exists()).toBe(true);
    wrapper.unmount();
  });

  it('表单提交通过 page.interact 授权后才调用精确 Operation', async () => {
    const doc = createBlankDocument({ page_id: 'authorized_sales_order_form', title: '授权销售订单表单' });
    const view = doc.views[0];
    if (!view) {
      throw new Error('missing default view');
    }
    view.data_source = {
      binding_id: 'authorized_sales_order_form_binding',
      source: { type: 'bqm_query', query_id: 'authorized_sales_order_form_query', query_version: 1 },
      parameters: [
        { name: 'view_kind', source: 'literal', value: 'form' },
        { name: 'entity_id', source: 'literal', value: 'sales_order' },
        {
          name: 'entity_fields',
          source: 'literal',
          value: JSON.stringify([{ field_id: 'customer_name', name: '客户名称', type: 'string' }]),
        },
        {
          name: 'fields',
          source: 'literal',
          value: JSON.stringify([{ field_id: 'customer_name', label: '客户名称' }]),
        },
        { name: 'submit_interaction_id', source: 'literal', value: 'save_authorized_sales_order' },
      ],
    };
    view.layout.children = [
      createComponentNode(
        'core.input',
        '1.0.0',
        { name: 'customer_name', label: '客户名称', type: 'text' },
        { id: 'customer_name_input' },
      ),
    ];
    doc.interactions = [
      {
        interaction_id: 'save_authorized_sales_order',
        trigger: { type: 'submit' },
        action: {
          type: 'command',
          command: {
            operation_id: 'save_authorized_sales_order',
            operation_version: 3,
            target: { entity_id: 'sales_order' },
          },
        },
      },
    ];

    const { apiClient, uiClient, calls } = makeHostSetup(doc);
    const wrapper = mount(RuntimePageHost, {
      props: {
        appCode: 'sales_demo',
        pageId: 'authorized_sales_order_form',
        apiClient,
        uiDefinitionApiClient: uiClient,
      },
    });
    await flushPromises();
    await nextTick();

    await wrapper.find('form.f9-form').trigger('submit');
    await flushPromises();

    const interactIndex = calls.findIndex((call) => call.url.endsWith('/interact/authorize'));
    const executeIndex = calls.findIndex((call) => call.url.includes('/operations/') && call.method === 'POST');
    expect(interactIndex).toBeGreaterThanOrEqual(0);
    expect(executeIndex).toBeGreaterThan(interactIndex);
    expect(calls[executeIndex]?.url).toContain('/operations/save_authorized_sales_order/execute');
    expect(calls[executeIndex]?.body).toMatchObject({ operation_version: 3 });
    wrapper.unmount();
  });

});
