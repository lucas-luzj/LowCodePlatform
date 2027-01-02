import { flushPromises, mount } from '@vue/test-utils';
import { nextTick } from 'vue';
import { describe, expect, it, vi } from 'vitest';
import type {
  BqmQueryRequest,
  DataAdapterError,
  FieldDefinition,
  ListDataSource,
  ListPageResult,
  ListRecord,
} from '../src/ui-runtime/data-adapters';
import {
  DataAdapterError as DataAdapterErrorClass,
  validateBqmQueryRequest,
} from '../src/ui-runtime/data-adapters';
import {
  ListRenderer,
  buildBqmQuery,
  parseListDefinition,
  readableColumns,
  useList,
} from '../src/ui-runtime/list';
import type { ListDefinition } from '../src/ui-runtime/list';

const FIELDS_ORDER: FieldDefinition[] = [
  { field_id: 'order_no', name: '订单号', type: 'string', required: true },
  { field_id: 'customer_name', name: '客户', type: 'string' },
  { field_id: 'amount', name: '金额', type: 'money' },
  { field_id: 'status', name: '状态', type: 'enum', type_config: { values: ['draft', 'submitted'] } },
  { field_id: 'contact_phone', name: '联系电话', type: 'string', permission: 'masked' },
  { field_id: 'secret_note', name: '内部备注', type: 'string', permission: 'hidden' },
  { field_id: 'password_hash', name: '写入口令', type: 'string', permission: 'write_only' },
];

const FIELDS_CUSTOMER: FieldDefinition[] = [
  { field_id: 'customer_name', name: '客户名称', type: 'string', required: true },
  { field_id: 'level', name: '等级', type: 'enum', type_config: { values: ['A', 'B'] } },
  { field_id: 'credit_limit', name: '信用额度', type: 'money' },
  { field_id: 'vip', name: 'VIP', type: 'boolean' },
];

function rawOrderList() {
  return {
    list_id: 'sales_order_list',
    title: '销售订单',
    entity_id: 'sales_order',
    query: { query_id: 'sales_order_query', query_version: 1 },
    entity_fields: FIELDS_ORDER,
    columns: [
      { field_id: 'order_no', title: '订单号', width: { strategy: 'fixed', value: 140 }, sortable: true },
      { field_id: 'customer_name', title: '客户', width: { strategy: 'auto' }, sortable: true },
      { field_id: 'amount', title: '金额', width: { strategy: 'min', value: 100 }, format: 'money' },
      { field_id: 'status', title: '状态', format: 'enum' },
      { field_id: 'contact_phone', title: '联系电话' },
      { field_id: 'secret_note', title: '内部备注' },
      { field_id: 'password_hash', title: '写入口令' },
    ],
    filters: [
      { field_id: 'status', label: '状态', operators: ['eq', 'in'], default_operator: 'eq' },
      { field_id: 'order_no', label: '订单号', operators: ['contains', 'starts_with', 'is_null'] },
      { field_id: 'amount', label: '金额', operators: ['between', 'gte'] },
    ],
    sort: [{ field_id: 'order_no', direction: 'asc' }],
    pagination: { mode: 'offset', page_size: 10 },
    view_modes: ['table', 'card'],
    card: { title_field: 'order_no', subtitle_field: 'customer_name' },
    row_actions: [
      { action_id: 'view_order', label: '查看', interaction_id: 'open_order_detail' },
      { action_id: 'submit_order', label: '提交', operation: { operation_id: 'submit_sales_order', operation_version: 1 } },
    ],
  };
}

function rawCustomerList() {
  return {
    list_id: 'customer_list',
    title: '客户列表',
    entity_id: 'customer',
    entity_fields: FIELDS_CUSTOMER,
    columns: [
      { field_id: 'customer_name', title: '客户名称', sortable: true },
      { field_id: 'level', title: '等级' },
      { field_id: 'credit_limit', title: '信用额度', format: 'money' },
      { field_id: 'vip', title: 'VIP', format: 'boolean' },
    ],
    pagination: { mode: 'cursor', page_size: 5 },
    view_modes: ['table', 'card'],
    card: { title_field: 'customer_name' },
  };
}

function parseOk(raw: unknown): ListDefinition {
  const result = parseListDefinition(raw);
  expect(result.ok).toBe(true);
  expect(result.definition).toBeDefined();
  return result.definition as ListDefinition;
}

function makeRecord(id: string, data: Record<string, unknown>): ListRecord {
  return { id, version: 1, data };
}

function makeFakeSource(result: ListPageResult | (() => Promise<ListPageResult>)): ListDataSource & {
  list: ReturnType<typeof vi.fn>;
} {
  return {
    list: vi.fn(async () => (typeof result === 'function' ? result() : result)),
  };
}

function makePage(items: ListRecord[], overrides: Partial<ListPageResult> = {}): ListPageResult {
  return {
    items,
    page: 1,
    page_size: 10,
    total_count: items.length,
    has_more: false,
    field_permissions: {},
    ...overrides,
  };
}

describe('ListDefinition 解析校验', () => {
  it('解析合法列表定义并补齐默认值', () => {
    const definition = parseOk(rawOrderList());
    expect(definition.list_id).toBe('sales_order_list');
    expect(definition.entity_id).toBe('sales_order');
    expect(definition.query).toEqual({ query_id: 'sales_order_query', query_version: 1 });
    expect(definition.columns).toHaveLength(7);
    expect(definition.pagination).toEqual({ mode: 'offset', page_size: 10 });
    expect(definition.view_modes).toEqual(['table', 'card']);
    expect(definition.default_view_mode).toBe('table');
    expect(definition.row_actions).toHaveLength(2);
    expect(definition.row_actions[0]?.interaction_id).toBe('open_order_detail');
    expect(definition.row_actions[1]?.operation?.operation_id).toBe('submit_sales_order');
  });

  it('拒绝未知字段引用、非法宽度/格式/分页与隐藏字段筛选', () => {
    const base = rawOrderList();

    const unknownColumn = parseListDefinition({
      ...base,
      columns: [{ field_id: 'not_exists', title: '不存在' }],
    });
    expect(unknownColumn.ok).toBe(false);
    expect(unknownColumn.diagnostics.some((item) => item.code === 'UNKNOWN_FIELD_REF')).toBe(true);

    const badWidth = parseListDefinition({
      ...base,
      columns: [{ field_id: 'order_no', width: { strategy: 'fixed' } }],
    });
    expect(badWidth.ok).toBe(false);
    expect(badWidth.diagnostics.some((item) => item.code === 'INVALID_WIDTH')).toBe(true);

    const badFormat = parseListDefinition({
      ...base,
      columns: [{ field_id: 'order_no', format: 'html' }],
    });
    expect(badFormat.ok).toBe(false);
    expect(badFormat.diagnostics.some((item) => item.code === 'INVALID_COLUMN')).toBe(true);

    const badPagination = parseListDefinition({
      ...base,
      pagination: { mode: 'offset', page_size: 500 },
    });
    expect(badPagination.ok).toBe(false);
    expect(badPagination.diagnostics.some((item) => item.code === 'INVALID_PAGINATION')).toBe(true);

    const hiddenFilter = parseListDefinition({
      ...base,
      filters: [{ field_id: 'secret_note', operators: ['eq'] }],
    });
    expect(hiddenFilter.ok).toBe(false);
    expect(hiddenFilter.diagnostics.some((item) => item.code === 'FILTER_FIELD_FORBIDDEN')).toBe(true);

    const unsupportedOperator = parseListDefinition({
      ...base,
      filters: [{ field_id: 'order_no', operators: ['like'] }],
    });
    expect(unsupportedOperator.ok).toBe(false);
    expect(unsupportedOperator.diagnostics.some((item) => item.code === 'FILTER_OPERATOR_UNSUPPORTED')).toBe(true);

    const invalidRowAction = parseListDefinition({
      ...base,
      row_actions: [{ action_id: 'bad_action', label: '坏操作', handler: 'doSomething()' }],
    });
    expect(invalidRowAction.ok).toBe(false);
    expect(invalidRowAction.diagnostics.some((item) => item.code === 'ROW_ACTION_REFERENCE_REQUIRED')).toBe(true);
    expect(invalidRowAction.diagnostics.some((item) => item.code === 'FORBIDDEN_FIELD')).toBe(true);

    const sqlField = parseListDefinition({ ...base, sql: 'select 1' });
    expect(sqlField.ok).toBe(false);
    expect(sqlField.diagnostics.some((item) => item.code === 'FORBIDDEN_FIELD')).toBe(true);
  });
});

describe('未硬编码 Entity Definition 驱动动态列表', () => {
  it('两份不同字段配置生成各自的列与 BQM projection', () => {
    const orderDef = parseOk(rawOrderList());
    const customerDef = parseOk(rawCustomerList());

    const orderColumns = readableColumns(orderDef).map((item) => item.column.field_id);
    expect(orderColumns).toEqual(['order_no', 'customer_name', 'amount', 'status', 'contact_phone']);
    expect(orderColumns).not.toContain('secret_note');
    expect(orderColumns).not.toContain('password_hash');

    const customerColumns = readableColumns(customerDef).map((item) => item.column.field_id);
    expect(customerColumns).toEqual(['customer_name', 'level', 'credit_limit', 'vip']);

    const orderQuery = buildBqmQuery(orderDef);
    expect(orderQuery.source.entity_id).toBe('sales_order');
    expect(orderQuery.projection?.map((item) => item.field_id)).toEqual(orderColumns);
    expect(orderQuery.query_id).toBe('sales_order_query');
    expect(orderQuery.pagination).toEqual({ mode: 'offset', page: 1, page_size: 10 });
    expect(validateBqmQueryRequest(orderQuery).filter((item) => item.severity === 'error')).toEqual([]);

    const customerQuery = buildBqmQuery(customerDef);
    expect(customerQuery.source.entity_id).toBe('customer');
    expect(customerQuery.projection?.map((item) => item.field_id)).toEqual(customerColumns);
    expect(customerQuery.pagination).toEqual({ mode: 'cursor', page_size: 5 });
    expect(customerQuery.query_id).toBeUndefined();
  });

  it('ListRenderer 按不同定义渲染不同表头与数据，不硬编码业务字段', async () => {
    const orderDef = parseOk(rawOrderList());
    const orderSource = makeFakeSource(
      makePage([
        makeRecord('rec-1', {
          order_no: 'SO-001',
          customer_name: '客户甲',
          amount: { amount: '120.00', currency: 'CNY' },
          status: 'draft',
          contact_phone: '138****0000',
          secret_note: '不应显示',
          password_hash: '不应显示',
        }),
      ]),
    );
    const orderWrapper = mount(ListRenderer, {
      props: { definition: orderDef, dataSource: orderSource, viewportWidth: 1024 },
    });
    await flushPromises();
    const orderText = orderWrapper.text();
    expect(orderText).toContain('订单号');
    expect(orderText).toContain('客户');
    expect(orderText).toContain('SO-001');
    expect(orderText).toContain('CNY 120.00');
    expect(orderText).toContain('138****0000');
    expect(orderText).not.toContain('内部备注');
    expect(orderText).not.toContain('不应显示');
    expect(orderWrapper.find('table').exists()).toBe(true);
    orderWrapper.unmount();

    const customerDef = parseOk(rawCustomerList());
    const customerSource = makeFakeSource(
      makePage([
        makeRecord('cust-1', {
          customer_name: '客户乙',
          level: 'A',
          credit_limit: { amount: '5000', currency: 'CNY' },
          vip: true,
        }),
      ]),
    );
    const customerWrapper = mount(ListRenderer, {
      props: { definition: customerDef, dataSource: customerSource, viewportWidth: 1024 },
    });
    await flushPromises();
    const customerText = customerWrapper.text();
    expect(customerText).toContain('客户名称');
    expect(customerText).toContain('信用额度');
    expect(customerText).toContain('客户乙');
    expect(customerText).toContain('是');
    expect(customerText).not.toContain('订单号');
    expect(customerText).not.toContain('SO-001');
    customerWrapper.unmount();
  });
});

describe('buildBqmQuery 分页/排序/筛选与操作符白名单', () => {
  it('生成 offset 分页、排序与筛选请求，且不包含 Hidden/WriteOnly 字段', () => {
    const def = parseOk(rawOrderList());
    const request = buildBqmQuery(def, {
      page: 2,
      page_size: 25,
      sort: [
        { field_id: 'amount', direction: 'desc' },
        { field_id: 'secret_note', direction: 'asc' },
      ],
      filters: [
        { field_id: 'status', operator: 'in', values: ['draft', 'submitted'] },
        { field_id: 'order_no', operator: 'contains', value: 'SO' },
        { field_id: 'amount', operator: 'between', values: [10, 100] },
      ],
    });
    expect(request.pagination).toEqual({ mode: 'offset', page: 2, page_size: 25 });
    expect(request.sort).toEqual([{ field_id: 'amount', direction: 'desc' }]);
    expect(request.filter).toEqual({
      operator: 'and',
      conditions: [
        { field_id: 'status', operator: 'in', values: ['draft', 'submitted'] },
        { field_id: 'order_no', operator: 'contains', value: 'SO' },
        { field_id: 'amount', operator: 'between', values: [10, 100] },
      ],
    });
    expect(request.projection?.map((item) => item.field_id)).not.toContain('secret_note');
    expect(request.projection?.map((item) => item.field_id)).not.toContain('password_hash');
    expect(request.projection?.map((item) => item.field_id)).toContain('contact_phone');
    expect(validateBqmQueryRequest(request).filter((item) => item.severity === 'error')).toEqual([]);
  });

  it('cursor 分页携带 cursor 与 page_size，不传 page', () => {
    const def = parseOk(rawCustomerList());
    expect(buildBqmQuery(def).pagination).toEqual({ mode: 'cursor', page_size: 5 });
    expect(buildBqmQuery(def, { cursor: 'cursor-1' }).pagination).toEqual({
      mode: 'cursor',
      page_size: 5,
      cursor: 'cursor-1',
    });
  });

  it('is_null/is_not_null 不带 value，in/between 使用 values', () => {
    const def = parseOk(rawOrderList());
    const request = buildBqmQuery(def, {
      filters: [
        { field_id: 'order_no', operator: 'is_null' },
        { field_id: 'amount', operator: 'between', values: [1, 2] },
      ],
    });
    expect(request.filter).toEqual({
      operator: 'and',
      conditions: [
        { field_id: 'order_no', operator: 'is_null' },
        { field_id: 'amount', operator: 'between', values: [1, 2] },
      ],
    });
  });

  it('拒绝白名单外操作符，丢弃隐藏字段筛选', () => {
    const def = parseOk(rawOrderList());
    expect(() =>
      buildBqmQuery(def, {
        filters: [{ field_id: 'status', operator: 'like' as unknown as 'eq', value: 'x' }],
      }),
    ).toThrow(DataAdapterErrorClass);
    try {
      buildBqmQuery(def, {
        filters: [{ field_id: 'status', operator: 'contains' }],
      });
    } catch (error) {
      expect(error).toBeInstanceOf(DataAdapterErrorClass);
      expect((error as DataAdapterError).kind).toBe('validation');
      expect((error as DataAdapterError).code).toBe('LIST_FILTER_OPERATOR_UNSUPPORTED');
    }
    const hiddenOnly = buildBqmQuery(def, {
      filters: [{ field_id: 'secret_note', operator: 'eq', value: 'x' }],
    });
    expect(hiddenOnly.filter).toBeUndefined();
  });
});

describe('useList 控制器状态与交互', () => {
  it('loading -> success/empty，并正确请求分页', async () => {
    const def = parseOk(rawOrderList());
    let resolvePage: ((value: ListPageResult) => void) | undefined;
    const dataSource: ListDataSource = {
      list: vi.fn(
        () =>
          new Promise<ListPageResult>((resolve) => {
            resolvePage = resolve;
          }),
      ),
    };
    const controller = useList({ definition: def, dataSource });
    const pending = controller.load();
    expect(controller.status.value).toBe('loading');
    expect(controller.isLoading.value).toBe(true);
    resolvePage?.(makePage([makeRecord('rec-1', { order_no: 'SO-001' })], { total_count: 20, has_more: true }));
    await pending;
    expect(controller.status.value).toBe('success');
    expect(controller.items.value).toHaveLength(1);
    expect(controller.totalCount.value).toBe(20);
    expect(controller.hasMore.value).toBe(true);

    const emptySource = makeFakeSource(makePage([]));
    const emptyController = useList({ definition: def, dataSource: emptySource });
    await emptyController.load();
    expect(emptyController.status.value).toBe('empty');
    expect(emptyController.items.value).toEqual([]);
  });

  it('网络错误/403/409 状态与重试', async () => {
    const def = parseOk(rawOrderList());
    const listMock = vi
      .fn()
      .mockRejectedValueOnce(
        new DataAdapterErrorClass({ kind: 'network', code: 'NETWORK_ERROR', message: '网络请求失败' }),
      )
      .mockResolvedValueOnce(makePage([makeRecord('rec-1', { order_no: 'SO-001' })]));
    const controller = useList({ definition: def, dataSource: { list: listMock } });
    await controller.load();
    expect(controller.status.value).toBe('error');
    expect(controller.error.value?.code).toBe('NETWORK_ERROR');
    expect(controller.error.value?.retryable).toBe(true);
    await controller.retry();
    expect(controller.status.value).toBe('success');

    const forbidden = useList({
      definition: def,
      dataSource: {
        list: vi.fn().mockRejectedValue(
          new DataAdapterErrorClass({ kind: 'forbidden', code: 'QUERY_FIELD_FORBIDDEN', message: '无权', status: 403 }),
        ),
      },
    });
    await forbidden.load();
    expect(forbidden.status.value).toBe('forbidden');

    const conflict = useList({
      definition: def,
      dataSource: {
        list: vi.fn().mockRejectedValue(
          new DataAdapterErrorClass({ kind: 'conflict', code: 'RECORD_VERSION_CONFLICT', message: '冲突', status: 409 }),
        ),
      },
    });
    await conflict.load();
    expect(conflict.status.value).toBe('conflict');
  });

  it('排序、筛选与翻页驱动新的 BQM 请求', async () => {
    const def = parseOk(rawOrderList());
    const source: ListDataSource & { list: ReturnType<typeof vi.fn> } = {
      list: vi.fn(async (request: BqmQueryRequest) =>
        makePage([makeRecord('rec-1', { order_no: 'SO-001' })], {
          page: request.pagination?.page ?? 1,
          page_size: request.pagination?.page_size ?? 10,
          total_count: 30,
          has_more: true,
        }),
      ),
    };
    const controller = useList({ definition: def, dataSource: source });
    await controller.load();
    const firstRequest = source.list.mock.calls[0]?.[0] as BqmQueryRequest;
    expect(firstRequest.pagination).toEqual({ mode: 'offset', page: 1, page_size: 10 });
    expect(firstRequest.sort).toEqual([{ field_id: 'order_no', direction: 'asc' }]);

    expect(await controller.setSort('order_no', 'desc')).toBe(true);
    expect(controller.lastRequest.value?.sort).toEqual([{ field_id: 'order_no', direction: 'desc' }]);
    expect(await controller.toggleSort('order_no')).toBe(true);
    expect(controller.lastRequest.value?.sort).toBeUndefined();
    expect(await controller.setSort('amount', 'asc')).toBe(false);

    expect(await controller.setFilter({ field_id: 'status', operator: 'eq', value: 'draft' })).toBe(true);
    expect(controller.lastRequest.value?.filter).toEqual({
      operator: 'and',
      conditions: [{ field_id: 'status', operator: 'eq', value: 'draft' }],
    });
    expect(controller.page.value).toBe(1);

    await controller.nextPage();
    expect(controller.lastRequest.value?.pagination).toEqual({ mode: 'offset', page: 2, page_size: 10 });
    await controller.prevPage();
    expect(controller.lastRequest.value?.pagination).toEqual({ mode: 'offset', page: 1, page_size: 10 });

    const callsBefore = source.list.mock.calls.length;
    expect(await controller.setFilter({ field_id: 'status', operator: 'like' as unknown as 'eq', value: 'x' })).toBe(false);
    expect(controller.status.value).toBe('error');
    expect(source.list.mock.calls.length).toBe(callsBefore);
  });

  it('cancel 中止加载并忽略过期响应', async () => {
    const def = parseOk(rawOrderList());
    let resolvePage: ((value: ListPageResult) => void) | undefined;
    const source: ListDataSource = {
      list: vi.fn(
        () =>
          new Promise<ListPageResult>((resolve) => {
            resolvePage = resolve;
          }),
      ),
    };
    const controller = useList({ definition: def, dataSource: source });
    const pending = controller.load();
    expect(controller.status.value).toBe('loading');
    controller.cancel();
    expect(controller.status.value).toBe('idle');
    resolvePage?.(makePage([makeRecord('rec-1', { order_no: 'SO-001' })]));
    await pending;
    expect(controller.status.value).toBe('idle');
    expect(controller.items.value).toEqual([]);
  });
});

describe('ListRenderer 状态与响应式卡片视图', () => {
  it('loading/empty/error/forbidden/conflict 状态与重试', async () => {
    const def = parseOk(rawOrderList());

    let resolvePage: ((value: ListPageResult) => void) | undefined;
    const loadingSource: ListDataSource = {
      list: vi.fn(
        () =>
          new Promise<ListPageResult>((resolve) => {
            resolvePage = resolve;
          }),
      ),
    };
    const loadingWrapper = mount(ListRenderer, {
      props: { definition: def, dataSource: loadingSource, viewportWidth: 1024 },
    });
    await nextTick();
    expect(loadingWrapper.find('.f9-state--loading').exists()).toBe(true);
    resolvePage?.(makePage([]));
    await flushPromises();
    expect(loadingWrapper.find('.f9-state--empty').exists()).toBe(true);
    expect(loadingWrapper.text()).toContain('暂无数据');
    loadingWrapper.unmount();

    const retryMock = vi
      .fn()
      .mockRejectedValueOnce(
        new DataAdapterErrorClass({ kind: 'network', code: 'NETWORK_ERROR', message: '网络请求失败' }),
      )
      .mockResolvedValueOnce(makePage([makeRecord('rec-1', { order_no: 'SO-001' })]));
    const errorWrapper = mount(ListRenderer, {
      props: { definition: def, dataSource: { list: retryMock }, viewportWidth: 1024 },
    });
    await flushPromises();
    expect(errorWrapper.find('.f9-state--error').exists()).toBe(true);
    expect(errorWrapper.text()).toContain('加载失败');
    expect(errorWrapper.text()).toContain('网络请求失败');
    await errorWrapper.find('.f9-state__retry').trigger('click');
    await flushPromises();
    expect(retryMock).toHaveBeenCalledTimes(2);
    expect(errorWrapper.find('table').exists()).toBe(true);
    errorWrapper.unmount();

    const forbiddenWrapper = mount(ListRenderer, {
      props: {
        definition: def,
        dataSource: {
          list: vi
            .fn()
            .mockRejectedValue(
              new DataAdapterErrorClass({ kind: 'forbidden', code: 'QUERY_FIELD_FORBIDDEN', message: '无权查看', status: 403 }),
            ),
        },
        viewportWidth: 1024,
      },
    });
    await flushPromises();
    expect(forbiddenWrapper.find('.f9-state--forbidden').exists()).toBe(true);
    expect(forbiddenWrapper.text()).toContain('无权访问');
    expect(forbiddenWrapper.find('.f9-state__retry').exists()).toBe(false);
    forbiddenWrapper.unmount();

    const conflictWrapper = mount(ListRenderer, {
      props: {
        definition: def,
        dataSource: {
          list: vi
            .fn()
            .mockRejectedValue(
              new DataAdapterErrorClass({ kind: 'conflict', code: 'RECORD_VERSION_CONFLICT', message: '数据冲突', status: 409 }),
            ),
        },
        viewportWidth: 1024,
      },
    });
    await flushPromises();
    expect(conflictWrapper.find('.f9-state--conflict').exists()).toBe(true);
    expect(conflictWrapper.text()).toContain('数据已被修改');
    conflictWrapper.unmount();
  });

  it('窄屏 <768px 切换为卡片视图，宽屏渲染表格', async () => {
    const def = parseOk(rawOrderList());
    const record = makeRecord('rec-1', {
      order_no: 'SO-001',
      customer_name: '客户甲',
      amount: { amount: '120.00', currency: 'CNY' },
      status: 'draft',
      contact_phone: '138****0000',
    });
    const mobileSource = makeFakeSource(makePage([record]));
    const mobileWrapper = mount(ListRenderer, {
      props: { definition: def, dataSource: mobileSource, viewportWidth: 375 },
    });
    await flushPromises();
    expect(mobileWrapper.find('.f9-list--card').exists()).toBe(true);
    expect(mobileWrapper.find('.f9-list__table').exists()).toBe(false);
    expect(mobileWrapper.findAll('.f9-list__card')).toHaveLength(1);
    expect(mobileWrapper.text()).toContain('SO-001');
    expect(mobileWrapper.text()).toContain('138****0000');
    mobileWrapper.unmount();

    const desktopSource = makeFakeSource(makePage([record]));
    const desktopWrapper = mount(ListRenderer, {
      props: { definition: def, dataSource: desktopSource, viewportWidth: 1024 },
    });
    await flushPromises();
    expect(desktopWrapper.find('.f9-list--table').exists()).toBe(true);
    expect(desktopWrapper.find('.f9-list__cards').exists()).toBe(false);
    expect(desktopWrapper.find('table').exists()).toBe(true);
    desktopWrapper.unmount();

    const tableOnly = parseOk({ ...rawOrderList(), view_modes: ['table'] });
    const tableOnlyWrapper = mount(ListRenderer, {
      props: { definition: tableOnly, dataSource: makeFakeSource(makePage([record])), viewportWidth: 375 },
    });
    await flushPromises();
    expect(tableOnlyWrapper.find('table').exists()).toBe(true);
    expect(tableOnlyWrapper.find('.f9-list--table').exists()).toBe(true);
    tableOnlyWrapper.unmount();
  });

  it('排序按钮、筛选操作符白名单与行操作引用事件', async () => {
    const def = parseOk(rawOrderList());
    const source = makeFakeSource(
      makePage([makeRecord('rec-1', { order_no: 'SO-001', status: 'draft' })], { total_count: 1 }),
    );
    const wrapper = mount(ListRenderer, {
      props: { definition: def, dataSource: source, viewportWidth: 1024 },
    });
    await flushPromises();

    const operatorOptions = wrapper
      .findAll('[data-filter-operator="status"] option')
      .map((option) => option.element.getAttribute('value'));
    expect(operatorOptions).toEqual(['eq', 'in']);
    expect(operatorOptions).not.toContain('like');

    await wrapper.find('[data-sort-field="order_no"]').trigger('click');
    await flushPromises();
    const sortedRequest = source.list.mock.calls.at(-1)?.[0];
    expect(sortedRequest.sort).toEqual([{ field_id: 'order_no', direction: 'desc' }]);

    await wrapper.find('[data-action-id="view_order"]').trigger('click');
    const emitted = wrapper.emitted('row-action');
    expect(emitted).toBeDefined();
    const payload = emitted?.[0]?.[0] as { action: { action_id: string; interaction_id?: string }; record: ListRecord };
    expect(payload.action.action_id).toBe('view_order');
    expect(payload.action.interaction_id).toBe('open_order_detail');
    expect(payload.record.id).toBe('rec-1');
    wrapper.unmount();
  });
});
