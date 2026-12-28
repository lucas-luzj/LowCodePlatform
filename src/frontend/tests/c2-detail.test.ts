import { flushPromises, mount } from '@vue/test-utils';
import { nextTick } from 'vue';
import { describe, expect, it, vi } from 'vitest';
import { createApiClient } from '../src/shared/api-client';
import type { FieldDefinition, ListRecord } from '../src/ui-runtime/data-adapters';
import {
  BqmQueryAdapter,
  DataAdapterError as DataAdapterErrorClass,
  validateBqmQueryRequest,
} from '../src/ui-runtime/data-adapters';
import type { DetailDefinition, DetailDataSource } from '../src/ui-runtime/detail';
import {
  DetailView,
  HttpDetailDataSource,
  buildDetailQuery,
  parseDetailDefinition,
  useDetail,
} from '../src/ui-runtime/detail';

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

const FIELDS_ORDER: FieldDefinition[] = [
  { field_id: 'order_no', name: '订单号', type: 'string' },
  { field_id: 'customer_name', name: '客户', type: 'string' },
  { field_id: 'amount', name: '金额', type: 'money' },
  { field_id: 'status', name: '状态', type: 'enum', type_config: { values: ['draft', 'submitted'] } },
  { field_id: 'contact_phone', name: '联系电话', type: 'string', permission: 'masked' },
  { field_id: 'secret_note', name: '内部备注', type: 'string', permission: 'hidden' },
  { field_id: 'password_hash', name: '写入口令', type: 'string', permission: 'write_only' },
  { field_id: 'internal_code', name: '内部编码', type: 'string' },
];

function rawDetail() {
  return {
    detail_id: 'sales_order_detail',
    title: '销售订单详情',
    entity_id: 'sales_order',
    entity_fields: FIELDS_ORDER,
    field_permissions: { internal_code: 'hidden' },
    groups: [
      { group_id: 'basic', title: '基本信息' },
      { group_id: 'amount_group', title: '金额信息' },
    ],
    fields: [
      { field_id: 'order_no', group: 'basic' },
      { field_id: 'customer_name', group: 'basic' },
      { field_id: 'status', group: 'basic', format: 'enum' },
      { field_id: 'contact_phone', group: 'basic' },
      { field_id: 'amount', group: 'amount_group', format: 'money' },
      { field_id: 'secret_note', group: 'basic' },
      { field_id: 'password_hash', group: 'basic' },
      { field_id: 'internal_code', group: 'basic' },
    ],
    relationships: [
      {
        relationship_id: 'sales_order_item',
        alias: 'items',
        mode: 'project',
        title: '订单明细',
        fields: [
          { field_id: 'product_name', label: '商品' },
          { field_id: 'quantity', label: '数量' },
          { field_id: 'secret_price', label: '隐藏价格' },
        ],
        field_permissions: { secret_price: 'hidden' },
      },
      {
        relationship_id: 'customer',
        alias: 'customer',
        mode: 'exists',
        title: '客户存在',
      },
    ],
  };
}

function parseOk(raw: unknown): DetailDefinition {
  const result = parseDetailDefinition(raw);
  expect(result.ok).toBe(true);
  expect(result.definition).toBeDefined();
  return result.definition as DetailDefinition;
}

const RECORD_ID = '11111111-1111-4111-8111-111111111111';

function makeRecord(overrides: Partial<ListRecord> = {}): ListRecord {
  return {
    id: RECORD_ID,
    version: 4,
    data: {
      order_no: 'SO-001',
      customer_name: '客户甲',
      amount: { amount: '120.00', currency: 'CNY' },
      status: 'draft',
      contact_phone: '138****0000',
      secret_note: '不应展示',
      password_hash: '不应展示',
      internal_code: '不应展示',
    },
    relations: {
      items: { product_name: '商品A', quantity: 2, secret_price: '999' },
      customer: true,
    },
    ...overrides,
  };
}

function makeFakeDetailSource(record: ListRecord | null | (() => Promise<ListRecord | null>)): DetailDataSource & {
  load: ReturnType<typeof vi.fn>;
} {
  return {
    load: vi.fn(async () => (typeof record === 'function' ? record() : record)),
  };
}

describe('DetailDefinition 解析与查询构造', () => {
  it('解析合法详情定义', () => {
    const definition = parseOk(rawDetail());
    expect(definition.detail_id).toBe('sales_order_detail');
    expect(definition.entity_id).toBe('sales_order');
    expect(definition.fields).toHaveLength(8);
    expect(definition.groups.map((group) => group.group_id)).toEqual(['basic', 'amount_group']);
    expect(definition.relationships).toHaveLength(2);
    expect(definition.relationships[0]).toMatchObject({
      relationship_id: 'sales_order_item',
      alias: 'items',
      mode: 'project',
    });
    expect(definition.relationships[1]?.mode).toBe('exists');
  });

  it('拒绝未知字段、未知分组、非法格式与源码字段', () => {
    const base = rawDetail();
    const unknownField = parseDetailDefinition({ ...base, fields: [{ field_id: 'missing' }] });
    expect(unknownField.ok).toBe(false);
    expect(unknownField.diagnostics.some((item) => item.code === 'UNKNOWN_FIELD_REF')).toBe(true);

    const badGroup = parseDetailDefinition({ ...base, fields: [{ field_id: 'order_no', group: 'missing' }] });
    expect(badGroup.ok).toBe(false);
    expect(badGroup.diagnostics.some((item) => item.code === 'UNKNOWN_GROUP')).toBe(true);

    const badFormat = parseDetailDefinition({ ...base, fields: [{ field_id: 'order_no', format: 'html' }] });
    expect(badFormat.ok).toBe(false);
    expect(badFormat.diagnostics.some((item) => item.code === 'INVALID_FIELD_CONFIG')).toBe(true);

    const forbidden = parseDetailDefinition({ ...base, script: 'x()' });
    expect(forbidden.ok).toBe(false);
    expect(forbidden.diagnostics.some((item) => item.code === 'FORBIDDEN_FIELD')).toBe(true);
  });

  it('buildDetailQuery 不投影 Hidden/WriteOnly，关联 project/exists 正确构造', () => {
    const definition = parseOk(rawDetail());
    const request = buildDetailQuery(definition, RECORD_ID);
    expect(request.source.entity_id).toBe('sales_order');
    expect(request.projection?.map((item) => item.field_id)).toEqual([
      'order_no',
      'customer_name',
      'status',
      'contact_phone',
      'amount',
    ]);
    expect(request.projection?.map((item) => item.field_id)).not.toContain('secret_note');
    expect(request.projection?.map((item) => item.field_id)).not.toContain('password_hash');
    expect(request.projection?.map((item) => item.field_id)).not.toContain('internal_code');
    expect(request.projection?.map((item) => item.field_id)).toContain('contact_phone');
    expect(request.filter).toEqual({
      operator: 'and',
      conditions: [{ field_id: 'id', operator: 'eq', value: RECORD_ID }],
    });
    expect(request.pagination).toEqual({ mode: 'offset', page: 1, page_size: 1 });
    expect(request.relationships).toEqual([
      {
        relationship_id: 'sales_order_item',
        alias: 'items',
        mode: 'project',
        projection: [{ field_id: 'product_name' }, { field_id: 'quantity' }],
      },
      {
        relationship_id: 'customer',
        alias: 'customer',
        mode: 'exists',
      },
    ]);
    expect(validateBqmQueryRequest(request).filter((item) => item.severity === 'error')).toEqual([]);
  });

  it('HttpDetailDataSource 通过 BQM Query 加载单条记录并保留 Masked 值', async () => {
    const fetchImpl = vi.fn<typeof fetch>().mockResolvedValue(
      mockResponse({
        body: {
          items: [
            {
              id: RECORD_ID,
              version: 4,
              data: {
                order_no: 'SO-001',
                customer_name: '客户甲',
                amount: { amount: '120.00', currency: 'CNY' },
                status: 'draft',
                contact_phone: '138****0000',
              },
              relations: { items: { product_name: '商品A', quantity: 2 } },
            },
          ],
          page: 1,
          page_size: 1,
          total_count: 1,
          has_more: false,
        },
      }),
    );
    const client = createApiClient({ baseUrl: 'https://api.form9.local', fetchImpl });
    const adapter = new BqmQueryAdapter({ client, applicationCode: 'sales_demo' });
    const dataSource = new HttpDetailDataSource(adapter);
    const definition = parseOk(rawDetail());
    const record = await dataSource.load(definition, RECORD_ID);
    expect(record?.data.contact_phone).toBe('138****0000');
    expect(record?.relations?.items).toEqual({ product_name: '商品A', quantity: 2 });
    const init = fetchImpl.mock.calls[0]?.[1];
    const body = JSON.parse(String(init?.body)) as { projection: Array<{ field_id: string }> };
    expect(body.projection.map((item) => item.field_id)).toEqual([
      'order_no',
      'customer_name',
      'status',
      'contact_phone',
      'amount',
    ]);
  });

  it('查询无记录时返回 null（空态）', async () => {
    const fetchImpl = vi.fn<typeof fetch>().mockResolvedValue(
      mockResponse({ body: { items: [], page: 1, page_size: 1, total_count: 0, has_more: false } }),
    );
    const client = createApiClient({ baseUrl: 'https://api.form9.local', fetchImpl });
    const dataSource = new HttpDetailDataSource(new BqmQueryAdapter({ client, applicationCode: 'sales_demo' }));
    const definition = parseOk(rawDetail());
    const record = await dataSource.load(definition, RECORD_ID);
    expect(record).toBeNull();
  });
});

describe('DetailController 与 DetailView 状态与关联渲染', () => {
  it('加载/成功/空/错误/权限拒绝与重试状态', async () => {
    const definition = parseOk(rawDetail());

    let resolveRecord: ((value: ListRecord | null) => void) | undefined;
    const loadingSource: DetailDataSource = {
      load: vi.fn(
        () =>
          new Promise<ListRecord | null>((resolve) => {
            resolveRecord = resolve;
          }),
      ),
    };
    const loadingWrapper = mount(DetailView, {
      props: { definition, dataSource: loadingSource, recordId: RECORD_ID },
    });
    await nextTick();
    expect(loadingWrapper.find('.f9-state--loading').exists()).toBe(true);
    resolveRecord?.(null);
    await flushPromises();
    expect(loadingWrapper.find('.f9-state--empty').exists()).toBe(true);
    expect(loadingWrapper.text()).toContain('记录不存在');
    loadingWrapper.unmount();

    const errorMock = vi
      .fn()
      .mockRejectedValueOnce(
        new DataAdapterErrorClass({ kind: 'network', code: 'NETWORK_ERROR', message: '网络请求失败' }),
      )
      .mockResolvedValueOnce(makeRecord());
    const errorWrapper = mount(DetailView, {
      props: { definition, dataSource: { load: errorMock }, recordId: RECORD_ID },
    });
    await flushPromises();
    expect(errorWrapper.find('.f9-state--error').exists()).toBe(true);
    expect(errorWrapper.text()).toContain('网络请求失败');
    await errorWrapper.find('.f9-state__retry').trigger('click');
    await flushPromises();
    expect(errorMock).toHaveBeenCalledTimes(2);
    expect(errorWrapper.find('.f9-detail').attributes('data-status')).toBe('success');
    errorWrapper.unmount();

    const forbiddenWrapper = mount(DetailView, {
      props: {
        definition,
        dataSource: {
          load: vi
            .fn()
            .mockRejectedValue(
              new DataAdapterErrorClass({ kind: 'forbidden', code: 'QUERY_FIELD_FORBIDDEN', message: '无权查看', status: 403 }),
            ),
        },
        recordId: RECORD_ID,
      },
    });
    await flushPromises();
    expect(forbiddenWrapper.find('.f9-state--forbidden').exists()).toBe(true);
    expect(forbiddenWrapper.text()).toContain('无权访问');
    forbiddenWrapper.unmount();

    const controller = useDetail({
      definition,
      dataSource: makeFakeDetailSource(makeRecord()),
      recordId: RECORD_ID,
    });
    await controller.load();
    expect(controller.status.value).toBe('success');
    expect(controller.record.value?.id).toBe(RECORD_ID);
  });

  it('只读字段展示、Masked 遵循服务端返回、隐藏字段不渲染、关联 project/exists 渲染', async () => {
    const definition = parseOk(rawDetail());
    const dataSource = makeFakeDetailSource(makeRecord());
    const wrapper = mount(DetailView, { props: { definition, dataSource, recordId: RECORD_ID } });
    await flushPromises();

    const text = wrapper.text();
    expect(text).toContain('销售订单详情');
    expect(text).toContain('订单号');
    expect(text).toContain('SO-001');
    expect(text).toContain('CNY 120.00');
    expect(text).toContain('138****0000');
    expect(text).not.toContain('不应展示');
    expect(wrapper.find('[data-detail-field="secret_note"]').exists()).toBe(false);
    expect(wrapper.find('[data-detail-field="password_hash"]').exists()).toBe(false);
    expect(wrapper.find('[data-detail-field="internal_code"]').exists()).toBe(false);
    expect(wrapper.find('[data-detail-field="contact_phone"]').text()).toBe('138****0000');

    const itemRelation = wrapper.find('[data-relationship-id="sales_order_item"]');
    expect(itemRelation.attributes('data-relation-mode')).toBe('project');
    expect(itemRelation.text()).toContain('订单明细');
    expect(itemRelation.text()).toContain('商品A');
    expect(itemRelation.text()).toContain('2');
    expect(itemRelation.text()).not.toContain('999');

    const customerRelation = wrapper.find('[data-relationship-id="customer"]');
    expect(customerRelation.attributes('data-relation-mode')).toBe('exists');
    expect(customerRelation.text()).toContain('是');

    expect(wrapper.findAll('input, select, textarea')).toHaveLength(0);
    wrapper.unmount();
  });

  it('关联为空时显示无关联数据', async () => {
    const definition = parseOk(rawDetail());
    const wrapper = mount(DetailView, {
      props: {
        definition,
        dataSource: makeFakeDetailSource(makeRecord({ relations: {} })),
        recordId: RECORD_ID,
      },
    });
    await flushPromises();
    const itemRelation = wrapper.find('[data-relationship-id="sales_order_item"]');
    expect(itemRelation.text()).toContain('无关联数据');
    wrapper.unmount();
  });
});
