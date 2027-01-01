import { readFileSync } from 'node:fs';
import path from 'node:path';
import { nextTick } from 'vue';
import { flushPromises, mount } from '@vue/test-utils';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import type { InteractionDefinition, UiDefinition } from '../src/shared/contracts';
import type { ConditionRef, InteractionContext } from '../src/ui-runtime/interaction-runtime/types';
import { createApiClient, UiDefinitionApiClient } from '../src/shared/api-client';
import {
  clearRegistry,
  registerBuiltinComponents,
} from '../src/ui-runtime/component-registry';
import { createBlankDocument, createComponentNode } from '../src/designer/workbench';
import type {
  BqmQueryRequest,
  FormDataSource,
  ListDataSource,
} from '../src/ui-runtime/data-adapters';
import type { DetailDataSource } from '../src/ui-runtime/detail';
import RuntimePageHost from '../src/ui-runtime/page-host/RuntimePageHost.vue';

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

interface RecordedCall {
  url: string;
  method: string;
  headers: Record<string, string>;
  body: unknown;
}

function uiRecord(pageId: string, content: UiDefinition, revision = 2): Record<string, unknown> {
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

function makeHostSetup(
  definition: UiDefinition | null,
  options: {
    onRequest?: (request: {
      url: string;
      method: string;
      path: string;
      headers: Record<string, string>;
      body: unknown;
    }) => Response | Promise<Response> | null;
  } = {},
) {
  const calls: RecordedCall[] = [];
  const fetchImpl = vi.fn<typeof fetch>(async (input, init) => {
    const url = typeof input === 'string' ? input : input instanceof URL ? input.toString() : input.url;
    const method = init?.method ?? 'GET';
    const headers = { ...((init?.headers ?? {}) as Record<string, string>) };
    const rawBody = typeof init?.body === 'string' ? init.body : undefined;
    const body = rawBody ? (JSON.parse(rawBody) as unknown) : undefined;
    const pathname = new URL(url).pathname;
    calls.push({ url, method, headers, body });
    const handled = options.onRequest?.({ url, method, path: pathname, headers, body });
    if (handled) {
      return handled;
    }
    if (/\/ui-definitions\/[^/]+$/.test(pathname) && method === 'GET') {
      if (!definition) {
        return mockResponse({
          status: 404,
          body: { code: 'UI_DEFINITION_NOT_FOUND', message: 'not found', correlation_id: 'corr-404' },
        });
      }
      return mockResponse({ body: uiRecord(definition.page_id, definition) });
    }
    if (/\/ui-definitions\/[^/]+\/interact\/authorize$/.test(pathname) && method === 'POST') {
      return mockResponse({
        body: {
          permitted: true,
          application_code: 'sales_demo',
          page_id: definition?.page_id ?? 'missing',
          action: 'interact',
        },
      });
    }
    return mockResponse({ status: 404, body: { code: 'NOT_FOUND', message: `unexpected ${method} ${url}` } });
  });
  const apiClient = createApiClient({
    baseUrl: 'https://api.form9.local',
    fetchImpl,
    getApiKey: () => 'data-key',
    getActiveDepartmentId: () => 'dept-7',
    generateCorrelationId: () => 'corr-data',
  });
  return { calls, apiClient, uiClient: new UiDefinitionApiClient(apiClient) };
}

function buildListPage(): UiDefinition {
  const doc = createBlankDocument({
    page_id: 'order_list',
    title: '销售订单列表',
    viewId: 'sales_order_list',
  });
  const view = doc.views[0];
  if (!view || view.layout.type === 'component') {
    throw new Error('unexpected view layout');
  }
  view.title = '订单列表视图';
  view.data_source = {
    binding_id: 'orders_binding',
    source: { type: 'bqm_query', query_id: 'sales_order_list_query', query_version: 1 },
    parameters: [
      { name: 'entity_id', source: 'literal', value: 'sales_order' },
      {
        name: 'field_permissions',
        source: 'literal',
        value: JSON.stringify({ secret_note: 'hidden', password_hash: 'write_only' }),
      },
      {
        name: 'filters',
        source: 'literal',
        value: JSON.stringify([
          { field_id: 'status', label: '状态', operators: ['eq', 'in'], default_operator: 'eq' },
        ]),
      },
      {
        name: 'initial_filters',
        source: 'literal',
        value: JSON.stringify([{ field_id: 'status', operator: 'eq', value: 'draft' }]),
      },
    ],
    pagination: { mode: 'offset', page_size: 10 },
    sort: [{ field_id: 'order_no', direction: 'asc' }],
  };
  view.layout.children = [
    createComponentNode(
      'data.data_list',
      '1.0.0',
      {
        binding_id: 'orders_binding',
        title: '订单列表',
        columns: [
          { field_id: 'order_no', title: '订单号' },
          { field_id: 'amount', title: '金额', format: 'money' },
          { field_id: 'secret_note', title: '内部备注' },
          { field_id: 'password_hash', title: '写入口令' },
        ],
        view_mode: 'auto',
      },
      { id: 'orders_list' },
    ),
  ];
  return doc;
}

function buildFormPage(): UiDefinition {
  const doc = createBlankDocument({
    page_id: 'order_entry',
    title: '销售订单录入',
    viewId: 'sales_order_form',
  });
  const view = doc.views[0];
  if (!view || view.layout.type === 'component') {
    throw new Error('unexpected view layout');
  }
  view.title = '订单录入表单';
  view.data_source = {
    binding_id: 'order_form_binding',
    source: { type: 'bqm_query', query_id: 'order_form_query', query_version: 1 },
    parameters: [
      { name: 'entity_id', source: 'literal', value: 'sales_order' },
      { name: 'entity_code', source: 'literal', value: 'SalesOrder' },
      { name: 'mode', source: 'literal', value: 'create' },
    ],
  };
  view.layout.children = [
    createComponentNode(
      'core.input',
      '1.0.0',
      { name: 'order_no', label: '订单号', type: 'text', required: true },
      { id: 'field_order_no' },
    ),
    createComponentNode(
      'core.select',
      '1.0.0',
      {
        name: 'order_type',
        label: '类型',
        required: true,
        options: [
          { value: 'normal', label: '普通' },
          { value: 'urgent', label: '加急' },
        ],
      },
      { id: 'field_order_type' },
    ),
    createComponentNode(
      'core.input',
      '1.0.0',
      { name: 'amount', label: '金额', type: 'number' },
      { id: 'field_amount' },
    ),
  ];
  const submitInteraction: InteractionDefinition = {
    interaction_id: 'submit_order',
    description: '提交订单',
    trigger: { type: 'submit' },
    input_mapping: [
      { target: 'order_no', source: 'form_value', path: 'form.order_no' },
      { target: 'order_type', source: 'form_value', path: 'form.order_type' },
      { target: 'amount', source: 'form_value', path: 'form.amount' },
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
    },
  };
  doc.interactions = [submitInteraction];
  return doc;
}

const RECORD_ID = '11111111-1111-4111-8111-111111111111';

function buildDetailPage(): UiDefinition {
  const doc = createBlankDocument({
    page_id: 'order_detail',
    title: '销售订单详情',
    viewId: 'sales_order_detail',
  });
  const view = doc.views[0];
  if (!view || view.layout.type === 'component') {
    throw new Error('unexpected view layout');
  }
  view.title = '订单详情视图';
  view.data_source = {
    binding_id: 'order_detail_binding',
    source: { type: 'bqm_query', query_id: 'sales_order_detail_query', query_version: 1 },
    parameters: [
      { name: 'entity_id', source: 'literal', value: 'sales_order' },
      { name: 'record_id', source: 'literal', value: RECORD_ID },
      {
        name: 'field_permissions',
        source: 'literal',
        value: JSON.stringify({ secret_note: 'hidden' }),
      },
      {
        name: 'relationships',
        source: 'literal',
        value: JSON.stringify([
          {
            relationship_id: 'items',
            alias: 'items',
            mode: 'project',
            title: '订单明细',
            fields: [
              { field_id: 'product_name', label: '商品' },
              { field_id: 'quantity', label: '数量' },
            ],
          },
        ]),
      },
    ],
  };
  view.layout.children = [
    createComponentNode('data.field_display', '1.0.0', { label: '订单号' }, { id: 'order_no' }),
    createComponentNode('data.field_display', '1.0.0', { label: '金额', format: 'money' }, { id: 'amount' }),
    createComponentNode('data.field_display', '1.0.0', { label: '内部备注' }, { id: 'secret_note' }),
  ];
  return doc;
}

function buildRenderPlanBusinessFormPage(): UiDefinition {
  const doc = createBlankDocument({
    page_id: 'business_order_create',
    title: '业务订单创建',
    viewId: 'business_order_form',
  });
  const view = doc.views[0];
  if (!view || view.layout.type === 'component') throw new Error('unexpected view layout');
  view.layout.children = [
    createComponentNode('form.form', '1.0.0', {
      title: '创建订单',
      fields: [{ field_id: 'order_no', label: '订单号', required: true }],
      submit_label: '保存',
    }, { id: 'business_form' }),
  ];
  const submitInteraction: InteractionDefinition = {
    interaction_id: 'create_order_submit',
    trigger: { type: 'submit', source_node_id: 'business_form' },
    input_mapping: [{ target: 'order_no', source: 'form_value', path: 'form.order_no' }],
    action: {
      type: 'command',
      command: {
        operation_id: 'create_order',
        operation_version: 2,
        target: { entity_id: 'sales_order' },
        idempotency: { mode: 'auto', required: true },
      },
    },
  };
  doc.interactions = [submitInteraction];
  return doc;
}

describe('C7 RuntimePageHost 数据绑定真实挂载（List/Form/Detail）', () => {
  beforeEach(() => {
    clearRegistry();
    registerBuiltinComponents();
  });

  it('列表视图挂载 ListRenderer：BQM 分页/排序/筛选与 Hidden/WriteOnly 不投影', async () => {
    const definition = buildListPage();
    const backend = makeHostSetup(definition);
    const requests: BqmQueryRequest[] = [];
    const listSource: ListDataSource = {
      list: vi.fn(async (request: BqmQueryRequest) => {
        requests.push(request);
        return {
          items: [
            { id: 'r1', version: 1, data: { order_no: 'SO-001', amount: '150.00' } },
            { id: 'r2', version: 1, data: { order_no: 'SO-002', amount: '260.00' } },
          ],
          page: request.pagination?.page ?? 1,
          page_size: 10,
          total_count: 2,
          has_more: false,
        };
      }),
    };
    const wrapper = mount(RuntimePageHost, {
      props: {
        appCode: 'sales_demo',
        pageId: 'order_list',
        apiClient: backend.apiClient,
        uiDefinitionApiClient: backend.uiClient,
        viewport: 'pc',
        dataSources: { list: listSource },
      },
    });
    await flushPromises();
    await nextTick();

    expect(wrapper.attributes('data-state')).toBe('ready');
    expect(wrapper.find('[data-view-kind="list"]').exists()).toBe(true);
    expect(wrapper.find('.f9-list').exists()).toBe(true);
    expect(wrapper.find('.f9-datalist').exists()).toBe(false);
    expect(listSource.list).toHaveBeenCalledTimes(1);

    const first = requests[0];
    expect(first?.source.entity_id).toBe('sales_order');
    expect(first?.query_id).toBe('sales_order_list_query');
    expect(first?.query_version).toBe(1);
    expect(first?.projection?.map((item) => item.field_id)).toEqual(['order_no', 'amount']);
    expect(first?.projection?.map((item) => item.field_id)).not.toContain('secret_note');
    expect(first?.projection?.map((item) => item.field_id)).not.toContain('password_hash');
    expect(first?.pagination).toEqual({ mode: 'offset', page: 1, page_size: 10 });
    expect(first?.sort).toEqual([{ field_id: 'order_no', direction: 'asc' }]);
    expect(first?.filter).toEqual({
      operator: 'and',
      conditions: [{ field_id: 'status', operator: 'eq', value: 'draft' }],
    });

    expect(wrapper.text()).toContain('SO-001');
    expect(wrapper.text()).toContain('SO-002');
    expect(wrapper.text()).not.toContain('内部备注');
    expect(wrapper.text()).not.toContain('写入口令');

    // 排序切换由 ListRenderer 驱动新的 BQM 请求
    await wrapper.find('[data-sort-field="order_no"]').trigger('click');
    await flushPromises();
    expect(requests).toHaveLength(2);
    expect(requests[1]?.sort).toEqual([{ field_id: 'order_no', direction: 'desc' }]);

    // 筛选由 ListRenderer 驱动新的 BQM 请求
    await wrapper.find('[data-filter-value="status"]').setValue('submitted');
    await wrapper.find('.f9-list__filters').trigger('submit');
    await flushPromises();
    expect(requests).toHaveLength(3);
    expect(requests[2]?.filter).toEqual({
      operator: 'and',
      conditions: [{ field_id: 'status', operator: 'eq', value: 'submitted' }],
    });
    expect(requests[2]?.pagination).toEqual({ mode: 'offset', page: 1, page_size: 10 });

    expect(backend.calls.some((call) => call.url.includes('/records'))).toBe(false);
    wrapper.unmount();
  });

  it('RenderPlan business_list consumes its BQM binding without the legacy data-view renderer', async () => {
    const definition = buildListPage();
    const view = definition.views[0];
    if (!view || view.layout.type === 'component') {
      throw new Error('unexpected view layout');
    }
    const listNode = view.layout.children[0];
    if (!listNode || listNode.type !== 'component') {
      throw new Error('expected a list component');
    }
    listNode.component.component_id = 'data.business_list';

    const backend = makeHostSetup(definition);
    const requests: BqmQueryRequest[] = [];
    const listSource: ListDataSource = {
      list: vi.fn(async (request: BqmQueryRequest) => {
        requests.push(request);
        const page = request.pagination?.page ?? 1;
        return {
          items: [{ id: `business-row-${page}`, version: 3, data: { order_no: `SO-BIZ-00${page}` } }],
          page,
          page_size: 10,
          total_count: 2,
          has_more: page === 1,
        };
      }),
    };
    const wrapper = mount(RuntimePageHost, {
      props: {
        appCode: 'sales_demo',
        pageId: 'order_list',
        apiClient: backend.apiClient,
        uiDefinitionApiClient: backend.uiClient,
        dataSources: { list: listSource },
      },
    });

    await flushPromises();
    await nextTick();

    expect(wrapper.attributes('data-state')).toBe('ready');
    expect(wrapper.find('.f9-datalist').exists()).toBe(true);
    expect(wrapper.find('[data-view-kind="list"]').exists()).toBe(false);
    expect(wrapper.text()).toContain('SO-BIZ-001');
    expect(listSource.list).toHaveBeenCalledTimes(1);
    expect(requests[0]?.pagination).toEqual({ mode: 'offset', page: 1, page_size: 10 });
    expect(wrapper.find('[data-page="1"]').exists()).toBe(true);
    await wrapper.find('.f9-datalist__footer button:last-child').trigger('click');
    await flushPromises();
    await nextTick();
    expect(listSource.list).toHaveBeenCalledTimes(2);
    expect(requests[1]?.pagination).toEqual({ mode: 'offset', page: 2, page_size: 10 });
    expect(wrapper.text()).toContain('SO-BIZ-002');
    expect(wrapper.find('[data-page="2"]').exists()).toBe(true);
    expect(backend.calls.some((call) => call.url.includes('/records'))).toBe(false);
    wrapper.unmount();
  });

  it('默认 HttpListDataSource 走服务端 BQM 分页：翻页请求携带 page=2', async () => {
    const definition = buildListPage();
    const queryBodies: Array<Record<string, unknown>> = [];
    const backend = makeHostSetup(definition, {
      onRequest: (request) => {
        if (
          request.method === 'POST' &&
          request.path === '/api/v1/runtime/applications/sales_demo/query'
        ) {
          const body = (request.body ?? {}) as Record<string, unknown>;
          queryBodies.push(body);
          const pagination = (body['pagination'] ?? {}) as Record<string, unknown>;
          const page = typeof pagination['page'] === 'number' ? pagination['page'] : 1;
          return mockResponse({
            body: {
              items: [
                { id: `r-${page}`, version: 1, data: { order_no: `SO-10${page}`, amount: '120.00' } },
              ],
              page,
              page_size: 10,
              total_count: 25,
              has_more: page < 3,
            },
          });
        }
        return null;
      },
    });
    const wrapper = mount(RuntimePageHost, {
      props: {
        appCode: 'sales_demo',
        pageId: 'order_list',
        apiClient: backend.apiClient,
        uiDefinitionApiClient: backend.uiClient,
      },
    });
    await flushPromises();
    await nextTick();

    expect(wrapper.find('.f9-list').exists()).toBe(true);
    expect(wrapper.text()).toContain('SO-101');
    expect(queryBodies).toHaveLength(1);
    const firstBody = queryBodies[0];
    expect(firstBody?.['source']).toEqual({ entity_id: 'sales_order' });
    expect((firstBody?.['projection'] as Array<{ field_id: string }>).map((item) => item.field_id)).toEqual([
      'order_no',
      'amount',
    ]);
    expect(firstBody?.['pagination']).toEqual({ mode: 'offset', page: 1, page_size: 10 });
    expect(firstBody?.['sort']).toEqual([{ field_id: 'order_no', direction: 'asc' }]);
    expect(firstBody?.['filter']).toEqual({
      operator: 'and',
      conditions: [{ field_id: 'status', operator: 'eq', value: 'draft' }],
    });

    const pagerButtons = wrapper.findAll('.f9-list__pager button');
    await pagerButtons[1]?.trigger('click');
    await flushPromises();
    expect(queryBodies).toHaveLength(2);
    expect(queryBodies[1]?.['pagination']).toEqual({ mode: 'offset', page: 2, page_size: 10 });
    expect(wrapper.text()).toContain('SO-102');
    expect(backend.calls.some((call) => call.url.includes('/records'))).toBe(false);
    wrapper.unmount();
  });

  it('RenderPlan DataList 行动作将选中记录传入 Interaction 并先执行页面授权', async () => {
    const definition = createBlankDocument({
      page_id: 'render_plan_order_list',
      title: 'RenderPlan 订单列表',
      viewId: 'render_plan_order_list_view',
    });
    const view = definition.views[0];
    if (!view || view.layout.type === 'component') {
      throw new Error('unexpected view layout');
    }
    view.layout.children = [
      createComponentNode(
        'data.data_list',
        '1.0.0',
        {
          title: '订单列表',
          columns: [{ field_id: 'order_no', title: '订单号' }],
          rows: [{ id: 'order-88', version: 9, order_no: 'SO-088' }],
          row_actions: [{ id: 'view_order', label: '查看' }],
        },
        { id: 'orders_list' },
      ),
    ];
    definition.interactions = [
      {
        interaction_id: 'open_order_details',
        description: '查看订单',
        trigger: {
          type: 'row_action',
          source_node_id: 'orders_list',
          event_key: 'view_order',
        },
        input_mapping: [
          { target: 'target_record_id', source: 'context', path: 'selection.primary.id' },
          { target: 'expected_version', source: 'context', path: 'selection.primary.version' },
        ],
        action: {
          type: 'command',
          command: {
            operation_id: 'open_sales_order',
            operation_version: 1,
            target: { entity_id: 'sales_order' },
            idempotency: { mode: 'auto', required: true },
          },
        },
      },
    ];
    const operationBodies: Array<Record<string, unknown>> = [];
    const backend = makeHostSetup(definition, {
      onRequest: (request) => {
        if (
          request.method === 'POST' &&
          request.path === '/api/v1/runtime/applications/sales_demo/operations/open_sales_order/execute'
        ) {
          operationBodies.push((request.body ?? {}) as Record<string, unknown>);
          return mockResponse({
            body: {
              status: 'Succeeded',
              operation_id: 'open_sales_order',
              operation_version: 1,
              execution_id: 'open-order-exec-1',
              output: {},
              correlation_id: 'open-order-corr',
            },
          });
        }
        return null;
      },
    });
    const wrapper = mount(RuntimePageHost, {
      props: {
        appCode: 'sales_demo',
        pageId: 'render_plan_order_list',
        apiClient: backend.apiClient,
        uiDefinitionApiClient: backend.uiClient,
      },
    });
    await flushPromises();
    await nextTick();

    await wrapper.find('.f9-datalist__action').trigger('click');
    await flushPromises();

    const authorizeIndex = backend.calls.findIndex((call) => call.url.endsWith('/interact/authorize'));
    const operationIndex = backend.calls.findIndex((call) =>
      call.url.endsWith('/operations/open_sales_order/execute'),
    );
    expect(authorizeIndex).toBeGreaterThanOrEqual(0);
    expect(operationIndex).toBeGreaterThan(authorizeIndex);
    expect(operationBodies).toHaveLength(1);
    expect(operationBodies[0]).toMatchObject({
      target_record_id: 'order-88',
      expected_version: 9,
    });
    expect(wrapper.find('[data-testid="interaction-feedback"][data-interaction-id="open_order_details"]').attributes('data-status')).toBe('succeeded');
    expect(backend.calls.some((call) => call.url.includes('/records'))).toBe(false);
    wrapper.unmount();
  });

  it('列表行操作的直接 Operation 绑定携带记录 ID 与版本，并先通过页面交互授权', async () => {
    const definition = buildListPage();
    const view = definition.views[0];
    if (!view?.data_source) {
      throw new Error('list data source missing');
    }
    view.data_source.parameters = [
      ...(view.data_source.parameters ?? []),
      {
        name: 'row_actions',
        source: 'literal',
        value: JSON.stringify([
          {
            action_id: 'approve_order',
            label: '审批',
            operation: { operation_id: 'approve_sales_order', operation_version: 1 },
          },
        ]),
      },
    ];

    const operationBodies: Array<Record<string, unknown>> = [];
    const backend = makeHostSetup(definition, {
      onRequest: (request) => {
        if (
          request.method === 'POST' &&
          request.path === '/api/v1/runtime/applications/sales_demo/operations/approve_sales_order/execute'
        ) {
          operationBodies.push((request.body ?? {}) as Record<string, unknown>);
          return mockResponse({
            body: {
              status: 'Succeeded',
              operation_id: 'approve_sales_order',
              operation_version: 1,
              execution_id: 'approve-exec-1',
              output: {},
              correlation_id: 'approve-corr',
            },
          });
        }
        return null;
      },
    });
    const listSource: ListDataSource = {
      list: vi.fn(async () => ({
        items: [{ id: 'order-77', version: 6, data: { order_no: 'SO-077', amount: 88 } }],
        page: 1,
        page_size: 10,
        total_count: 1,
        has_more: false,
      })),
    };
    const wrapper = mount(RuntimePageHost, {
      props: {
        appCode: 'sales_demo',
        pageId: 'order_list',
        apiClient: backend.apiClient,
        uiDefinitionApiClient: backend.uiClient,
        dataSources: { list: listSource },
      },
    });
    await flushPromises();
    await nextTick();

    await wrapper.find('.f9-list__action[data-action-id="approve_order"]').trigger('click');
    await flushPromises();

    const authorizeIndex = backend.calls.findIndex((call) => call.url.endsWith('/interact/authorize'));
    const operationIndex = backend.calls.findIndex((call) =>
      call.url.endsWith('/operations/approve_sales_order/execute'),
    );
    expect(authorizeIndex).toBeGreaterThanOrEqual(0);
    expect(operationIndex).toBeGreaterThan(authorizeIndex);
    expect(operationBodies).toHaveLength(1);
    expect(operationBodies[0]).toMatchObject({
      operation_version: 1,
      target_record_id: 'order-77',
      expected_version: 6,
    });
    expect(wrapper.find('[data-testid="interaction-feedback"][data-interaction-id="row_action_approve_order"]').attributes('data-status')).toBe('succeeded');
    expect(backend.calls.some((call) => call.url.includes('/records'))).toBe(false);
    wrapper.unmount();
  });

  it('列表动作显式引用失效时拒绝回退到另一条直接 Operation', async () => {
    const definition = buildListPage();
    const view = definition.views[0];
    if (!view?.data_source) {
      throw new Error('list data source missing');
    }
    view.data_source.parameters = [
      ...(view.data_source.parameters ?? []),
      {
        name: 'row_actions',
        source: 'literal',
        value: JSON.stringify([
          {
            action_id: 'approve_order',
            label: '审批',
            interaction_id: 'missing_interaction',
            operation: { operation_id: 'approve_sales_order', operation_version: 1 },
          },
        ]),
      },
    ];
    const backend = makeHostSetup(definition);
    const listSource: ListDataSource = {
      list: vi.fn(async () => ({
        items: [{ id: 'order-78', version: 2, data: { order_no: 'SO-078' } }],
        page: 1,
        page_size: 10,
        total_count: 1,
        has_more: false,
      })),
    };
    const wrapper = mount(RuntimePageHost, {
      props: {
        appCode: 'sales_demo',
        pageId: 'order_list',
        apiClient: backend.apiClient,
        uiDefinitionApiClient: backend.uiClient,
        dataSources: { list: listSource },
      },
    });
    await flushPromises();
    await nextTick();

    await wrapper.find('.f9-list__action[data-action-id="approve_order"]').trigger('click');
    await flushPromises();

    expect(backend.calls.some((call) => call.url.endsWith('/interact/authorize'))).toBe(false);
    expect(backend.calls.some((call) => call.url.endsWith('/operations/approve_sales_order/execute'))).toBe(false);
    expect(backend.calls.some((call) => call.url.includes('/records'))).toBe(false);
    wrapper.unmount();
  });

  it('RenderPlan form.form validates through component state and invokes only its declared authorized Operation', async () => {
    const definition = buildRenderPlanBusinessFormPage();
    const operationBodies: Array<Record<string, unknown>> = [];
    const backend = makeHostSetup(definition, {
      onRequest: (request) => {
        if (request.method === 'POST' && request.path === '/api/v1/runtime/applications/sales_demo/operations/create_order/execute') {
          operationBodies.push((request.body ?? {}) as Record<string, unknown>);
          return mockResponse({ body: {
            status: 'Succeeded',
            operation_id: 'create_order',
            operation_version: 2,
            execution_id: 'exec-business-form',
            output: { order_no: 'SO-100' },
            correlation_id: 'corr-business-form',
          } });
        }
        return null;
      },
    });
    const wrapper = mount(RuntimePageHost, {
      props: {
        appCode: 'sales_demo',
        pageId: 'business_order_create',
        apiClient: backend.apiClient,
        uiDefinitionApiClient: backend.uiClient,
      },
    });
    await flushPromises();
    await nextTick();

    expect(wrapper.attributes('data-state')).toBe('ready');
    expect(wrapper.find('.f9-business-form').exists()).toBe(true);
    await wrapper.find('form.f9-business-form').trigger('submit');
    await flushPromises();
    expect(operationBodies).toHaveLength(0);

    await wrapper.find('input[name="order_no"]').setValue('SO-100');
    await wrapper.find('form.f9-business-form').trigger('submit');
    await flushPromises();
    await nextTick();

    expect(operationBodies).toHaveLength(1);
    expect(operationBodies[0]?.['input']).toEqual({ order_no: 'SO-100' });
    const authorizeIndex = backend.calls.findIndex((call) => call.url.endsWith('/interact/authorize'));
    const operationIndex = backend.calls.findIndex((call) => call.url.endsWith('/operations/create_order/execute'));
    expect(authorizeIndex).toBeGreaterThanOrEqual(0);
    expect(operationIndex).toBeGreaterThan(authorizeIndex);
    expect(typeof operationBodies[0]?.['idempotency_key']).toBe('string');
    wrapper.unmount();
  });

  it('表单视图挂载 FormRenderer：字段校验通过后通过 onSubmit 调用正式 Operation，不写 A2 records', async () => {
    const definition = buildFormPage();
    const operationBodies: Array<Record<string, unknown>> = [];
    const backend = makeHostSetup(definition, {
      onRequest: (request) => {
        if (
          request.method === 'POST' &&
          request.path ===
            '/api/v1/runtime/applications/sales_demo/operations/submit_sales_order/execute'
        ) {
          operationBodies.push((request.body ?? {}) as Record<string, unknown>);
          return mockResponse({
            body: {
              status: 'Succeeded',
              operation_id: 'submit_sales_order',
              operation_version: 1,
              execution_id: 'exec-1',
              output: { order_no: 'SO-001' },
              correlation_id: 'corr-op-ok',
            },
          });
        }
        return null;
      },
    });
    const formSource: FormDataSource = {
      load: vi.fn(async () => {
        throw new Error('load should not be called in create mode');
      }),
    };
    const wrapper = mount(RuntimePageHost, {
      props: {
        appCode: 'sales_demo',
        pageId: 'order_entry',
        apiClient: backend.apiClient,
        uiDefinitionApiClient: backend.uiClient,
        dataSources: { form: formSource },
      },
    });
    await flushPromises();
    await nextTick();

    expect(wrapper.attributes('data-state')).toBe('ready');
    expect(wrapper.find('[data-view-kind="form"]').exists()).toBe(true);
    expect(wrapper.find('.f9-form').exists()).toBe(true);
    expect(wrapper.find('.f9-field[data-field-id="order_no"]').exists()).toBe(true);
    expect(wrapper.find('.f9-field[data-field-id="order_type"]').exists()).toBe(true);
    expect(wrapper.find('.f9-field[data-field-id="amount"]').exists()).toBe(true);

    // 必填校验失败时不发起 Operation 请求
    await wrapper.find('form.f9-form').trigger('submit');
    await flushPromises();
    expect(operationBodies).toHaveLength(0);
    expect(wrapper.find('[data-field-error="order_no"]').text()).toContain('必填');
    expect(wrapper.find('[data-field-error="order_type"]').text()).toContain('必填');

    await wrapper.find('.f9-field[data-field-id="order_no"] input').setValue('SO-001');
    await wrapper.find('.f9-field[data-field-id="order_type"] select').setValue('urgent');
    await wrapper.find('.f9-field[data-field-id="amount"] input').setValue('120');
    await wrapper.find('form.f9-form').trigger('submit');
    await flushPromises();
    await nextTick();

    expect(operationBodies).toHaveLength(1);
    const authorizationIndex = backend.calls.findIndex((call) => call.url.endsWith('/interact/authorize'));
    const operationIndex = backend.calls.findIndex((call) => call.url.endsWith('/operations/submit_sales_order/execute'));
    expect(authorizationIndex).toBeGreaterThanOrEqual(0);
    expect(operationIndex).toBeGreaterThan(authorizationIndex);
    expect(operationBodies[0]?.['operation_version']).toBe(1);
    expect(operationBodies[0]?.['input']).toEqual({
      order_no: 'SO-001',
      order_type: 'urgent',
      amount: 120,
    });
    expect(typeof operationBodies[0]?.['idempotency_key']).toBe('string');
    expect(wrapper.find('[data-testid="interaction-feedback"][data-interaction-id="submit_order"]').attributes('data-status')).toBe(
      'succeeded',
    );
    expect(wrapper.find('[data-testid="interaction-feedback"]').text()).toContain('订单已提交');
    expect(formSource.load).not.toHaveBeenCalled();
    expect(backend.calls.some((call) => call.url.includes('/records'))).toBe(false);
    wrapper.unmount();
  });

  it('详情视图挂载 DetailView：展示只读字段与关联数据，Hidden 字段不渲染', async () => {
    const definition = buildDetailPage();
    const backend = makeHostSetup(definition);
    const detailSource: DetailDataSource = {
      load: vi.fn(async () => ({
        id: RECORD_ID,
        version: 4,
        data: {
          order_no: 'SO-001',
          amount: '120.00',
          secret_note: '不应展示',
        },
        relations: {
          items: { product_name: '商品A', quantity: 2 },
        },
      })),
    };
    const wrapper = mount(RuntimePageHost, {
      props: {
        appCode: 'sales_demo',
        pageId: 'order_detail',
        apiClient: backend.apiClient,
        uiDefinitionApiClient: backend.uiClient,
        dataSources: { detail: detailSource },
      },
    });
    await flushPromises();
    await nextTick();

    expect(wrapper.find('[data-view-kind="detail"]').exists()).toBe(true);
    expect(wrapper.find('.f9-detail').exists()).toBe(true);
    expect(detailSource.load).toHaveBeenCalledTimes(1);
    const [loadedDefinition, loadedRecordId] = (detailSource.load as ReturnType<typeof vi.fn>).mock.calls[0] ?? [];
    expect(loadedDefinition).toMatchObject({ detail_id: 'sales_order_detail', entity_id: 'sales_order' });
    expect(loadedRecordId).toBe(RECORD_ID);

    expect(wrapper.find('[data-detail-field="order_no"]').text()).toBe('SO-001');
    expect(wrapper.find('[data-detail-field="amount"]').text()).toContain('120');
    expect(wrapper.find('[data-detail-field="secret_note"]').exists()).toBe(false);
    expect(wrapper.text()).not.toContain('不应展示');
    expect(wrapper.find('[data-relationship-id="items"]').exists()).toBe(true);
    expect(wrapper.find('[data-relation-field="product_name"]').text()).toBe('商品A');
    expect(wrapper.find('[data-relation-field="quantity"]').text()).toBe('2');
    expect(backend.calls.some((call) => call.url.includes('/records'))).toBe(false);
    wrapper.unmount();
  });

  it('默认 HttpDetailDataSource 通过 BQM 单条查询加载详情并仅投影可读字段', async () => {
    const definition = buildDetailPage();
    const queryBodies: Array<Record<string, unknown>> = [];
    const backend = makeHostSetup(definition, {
      onRequest: (request) => {
        if (
          request.method === 'POST' &&
          request.path === '/api/v1/runtime/applications/sales_demo/query'
        ) {
          queryBodies.push((request.body ?? {}) as Record<string, unknown>);
          return mockResponse({
            body: {
              items: [
                {
                  id: RECORD_ID,
                  version: 4,
                  data: { order_no: 'SO-200', amount: '88.00' },
                  relations: { items: { product_name: '商品B', quantity: 1 } },
                },
              ],
              page: 1,
              page_size: 1,
              total_count: 1,
              has_more: false,
            },
          });
        }
        return null;
      },
    });
    const wrapper = mount(RuntimePageHost, {
      props: {
        appCode: 'sales_demo',
        pageId: 'order_detail',
        apiClient: backend.apiClient,
        uiDefinitionApiClient: backend.uiClient,
      },
    });
    await flushPromises();
    await nextTick();

    expect(wrapper.find('.f9-detail').exists()).toBe(true);
    expect(wrapper.find('[data-detail-field="order_no"]').text()).toBe('SO-200');
    expect(wrapper.find('[data-relation-field="product_name"]').text()).toBe('商品B');
    expect(queryBodies).toHaveLength(1);
    const body = queryBodies[0];
    expect(body?.['source']).toEqual({ entity_id: 'sales_order' });
    expect((body?.['projection'] as Array<{ field_id: string }>).map((item) => item.field_id)).toEqual([
      'order_no',
      'amount',
    ]);
    expect(body?.['filter']).toEqual({
      operator: 'and',
      conditions: [{ field_id: 'id', operator: 'eq', value: RECORD_ID }],
    });
    expect(body?.['pagination']).toEqual({ mode: 'offset', page: 1, page_size: 1 });
    expect(body?.['relationships']).toEqual([
      {
        relationship_id: 'items',
        alias: 'items',
        mode: 'project',
        projection: [{ field_id: 'product_name' }, { field_id: 'quantity' }],
      },
    ]);
    expect(backend.calls.some((call) => call.url.includes('/records'))).toBe(false);
    wrapper.unmount();
  });

  it('无数据源与无法识别/解析失败的绑定显示诊断占位而不崩溃', async () => {
    const listDefinition = buildListPage();
    const backend = makeHostSetup(listDefinition);
    const noSourceWrapper = mount(RuntimePageHost, {
      props: {
        appCode: 'sales_demo',
        pageId: 'order_list',
        uiDefinitionApiClient: backend.uiClient,
      },
    });
    await flushPromises();
    await nextTick();
    expect(noSourceWrapper.attributes('data-state')).toBe('ready');
    const missingSource = noSourceWrapper.find(
      '[data-testid="data-view-diagnostic"][data-diagnostic-code="DATA_SOURCE_MISSING"]',
    );
    expect(missingSource.exists()).toBe(true);
    expect(noSourceWrapper.find('.f9-list').exists()).toBe(false);
    noSourceWrapper.unmount();

    const broken = createBlankDocument({
      page_id: 'broken_list',
      title: '缺少绑定参数',
      viewId: 'sales_order_list',
    });
    const brokenView = broken.views[0];
    if (!brokenView || brokenView.layout.type === 'component') {
      throw new Error('unexpected view layout');
    }
    brokenView.data_source = {
      binding_id: 'orders_binding',
      source: { type: 'bqm_query', query_id: 'sales_order_list_query', query_version: 1 },
    };
    brokenView.layout.children = [
      createComponentNode(
        'data.data_list',
        '1.0.0',
        { binding_id: 'orders_binding', title: '订单列表', columns: [{ field_id: 'order_no', title: '订单号' }] },
        { id: 'orders_list' },
      ),
    ];
    const brokenBackend = makeHostSetup(broken);
    const brokenWrapper = mount(RuntimePageHost, {
      props: {
        appCode: 'sales_demo',
        pageId: 'broken_list',
        apiClient: brokenBackend.apiClient,
        uiDefinitionApiClient: brokenBackend.uiClient,
      },
    });
    await flushPromises();
    await nextTick();
    const diagnostic = brokenWrapper.find(
      '[data-testid="data-view-diagnostic"][data-diagnostic-code="DATA_VIEW_ENTITY_ID_MISSING"]',
    );
    expect(diagnostic.exists()).toBe(true);
    expect(diagnostic.text()).toContain('entity_id');
    expect(brokenWrapper.find('.f9-datalist').exists()).toBe(true);
    brokenWrapper.unmount();

    const unsupported = createBlankDocument({
      page_id: 'unsupported_binding',
      title: '只读资源绑定',
      viewId: 'sales_order_list',
    });
    const unsupportedView = unsupported.views[0];
    if (!unsupportedView || unsupportedView.layout.type === 'component') {
      throw new Error('unexpected view layout');
    }
    unsupportedView.data_source = {
      binding_id: 'lookup_binding',
      source: { type: 'readonly_resource', resource_id: 'lookup_values' },
    };
    unsupportedView.layout.children = [
      createComponentNode('core.text', '1.0.0', { text: '占位内容' }, { id: 'placeholder_text' }),
    ];
    const unsupportedBackend = makeHostSetup(unsupported);
    const unsupportedWrapper = mount(RuntimePageHost, {
      props: {
        appCode: 'sales_demo',
        pageId: 'unsupported_binding',
        apiClient: unsupportedBackend.apiClient,
        uiDefinitionApiClient: unsupportedBackend.uiClient,
      },
    });
    await flushPromises();
    await nextTick();
    const unsupportedDiagnostic = unsupportedWrapper.find(
      '[data-testid="page-host-data-diagnostics"] [data-diagnostic-code="DATA_BINDING_UNSUPPORTED"]',
    );
    expect(unsupportedDiagnostic.exists()).toBe(true);
    expect(unsupportedWrapper.text()).toContain('占位内容');
    unsupportedWrapper.unmount();
  });

  it('新增运行时/任务客户端文件无 eval、动态 import、SQL 拼接与直接 records 写入路径', () => {
    const root = path.resolve(process.cwd());
    const files = [
      'src/shared/api-client/workflow-task-api.ts',
      'src/ui-runtime/page-host/data-view-adapters.ts',
      'src/ui-runtime/page-host/RuntimePageHost.vue',
      'src/app-shell/views/TasksRouteView.vue',
      'src/app-shell/router.ts',
      'src/app-shell/App.vue',
    ];
    for (const relative of files) {
      const content = readFileSync(path.join(root, relative), 'utf8');
      expect(content, `${relative} 不应使用 eval`).not.toMatch(/\beval\s*\(/);
      expect(content, `${relative} 不应使用 new Function`).not.toMatch(/new\s+Function\s*\(/);
      expect(content, `${relative} 不应使用动态 import`).not.toMatch(/\bimport\s*\(/);
      expect(content, `${relative} 不应使用 require`).not.toMatch(/\brequire\s*\(/);
      expect(content, `${relative} 不应拼接 SQL`).not.toMatch(
        /\b(select\s+[\s\S]+?\s+from|insert\s+into|update\s+\w+\s+set|delete\s+from|drop\s+table)\b/i,
      );
      expect(content, `${relative} 不应直接访问 A2 records 写入路径`).not.toMatch(/\/records\b/);
    }
  });

  it('ConditionRef 交互条件由宿主注入的解析器求值；无解析器时 fail-closed', async () => {
    const definition = createBlankDocument({
      page_id: 'conditional_action',
      title: '条件动作',
      viewId: 'conditional_action_view',
    });
    const view = definition.views[0];
    if (!view || view.layout.type === 'component') {
      throw new Error('unexpected view layout');
    }
    view.layout.children = [
      createComponentNode(
        'core.button',
        '1.0.0',
        { label: '执行', interaction_id: 'conditional_action' },
        { id: 'conditional_button' },
      ),
    ];
    definition.interactions = [
      {
        interaction_id: 'conditional_action',
        description: '受表达式控制的动作',
        trigger: { type: 'click', source_node_id: 'conditional_button' },
        condition: {
          expression_id: 'can_execute',
          expression_version: 1,
          arguments: {},
        },
        action: {
          type: 'command',
          command: { operation_id: 'submit_sales_order', operation_version: 1 },
        },
      },
    ];

    const operationHandler = (request: {
      method: string;
      path: string;
    }) => {
      if (
        request.method === 'POST' &&
        request.path === '/api/v1/runtime/applications/sales_demo/operations/submit_sales_order/execute'
      ) {
        return mockResponse({
          body: {
            status: 'Succeeded',
            operation_id: 'submit_sales_order',
            operation_version: 1,
            execution_id: 'conditional-exec-1',
            output: {},
            correlation_id: 'conditional-corr',
          },
        });
      }
      return null;
    };

    const allowedBackend = makeHostSetup(definition, { onRequest: operationHandler });
    const resolver = vi.fn<(condition: ConditionRef, context: InteractionContext) => boolean>(
      (_condition, _context) => true,
    );
    const allowedWrapper = mount(RuntimePageHost, {
      props: {
        appCode: 'sales_demo',
        pageId: 'conditional_action',
        apiClient: allowedBackend.apiClient,
        uiDefinitionApiClient: allowedBackend.uiClient,
        conditionResolver: resolver,
      },
    });
    await flushPromises();
    await allowedWrapper.find('.f9-button').trigger('click');
    await flushPromises();

    expect(resolver).toHaveBeenCalledTimes(1);
    expect(resolver.mock.calls[0]?.[0]).toMatchObject({
      expression_id: 'can_execute',
      expression_version: 1,
    });
    expect(allowedBackend.calls.some((call) => call.url.endsWith('/operations/submit_sales_order/execute'))).toBe(true);
    allowedWrapper.unmount();

    const deniedBackend = makeHostSetup(definition, { onRequest: operationHandler });
    const deniedWrapper = mount(RuntimePageHost, {
      props: {
        appCode: 'sales_demo',
        pageId: 'conditional_action',
        apiClient: deniedBackend.apiClient,
        uiDefinitionApiClient: deniedBackend.uiClient,
        conditionResolver: () => false,
      },
    });
    await flushPromises();
    await deniedWrapper.find('.f9-button').trigger('click');
    await flushPromises();

    expect(deniedBackend.calls.some((call) => call.url.endsWith('/operations/submit_sales_order/execute'))).toBe(false);
    expect(deniedWrapper.emitted('interaction-result')?.at(-1)?.[0]).toMatchObject({
      interaction_id: 'conditional_action',
      status: 'skipped',
    });
    deniedWrapper.unmount();

    const unresolvedBackend = makeHostSetup(definition, { onRequest: operationHandler });
    const unresolvedWrapper = mount(RuntimePageHost, {
      props: {
        appCode: 'sales_demo',
        pageId: 'conditional_action',
        apiClient: unresolvedBackend.apiClient,
        uiDefinitionApiClient: unresolvedBackend.uiClient,
      },
    });
    await flushPromises();
    await unresolvedWrapper.find('.f9-button').trigger('click');
    await flushPromises();

    expect(unresolvedBackend.calls.some((call) => call.url.endsWith('/operations/submit_sales_order/execute'))).toBe(false);
    expect(unresolvedWrapper.emitted('interaction-result')?.at(-1)?.[0]).toMatchObject({
      interaction_id: 'conditional_action',
      status: 'invalid',
      error_code: 'CONDITION_UNRESOLVED',
    });
    unresolvedWrapper.unmount();
  });

});
