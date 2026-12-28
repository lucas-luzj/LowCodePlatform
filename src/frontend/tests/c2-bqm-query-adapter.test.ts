import { describe, expect, it, vi } from 'vitest';
import { ApiError, createApiClient } from '../src/shared/api-client';
import type {
  BqmFilterCondition,
  BqmFilterOperator,
  BqmQueryRequest,
  DataAdapterError,
} from '../src/ui-runtime/data-adapters';
import {
  BQM_FILTER_OPERATORS,
  BqmQueryAdapter,
  DataAdapterError as DataAdapterErrorClass,
  HttpListDataSource,
  RecordApiAdapter,
  formatEtag,
  isProjectableField,
  parseVersionFromEtag,
} from '../src/ui-runtime/data-adapters';

interface MockResponseInit {
  status?: number;
  statusText?: string;
  body?: unknown;
  rawBody?: string;
  headers?: Record<string, string>;
}

function mockResponse(init: MockResponseInit = {}): Response {
  const status = init.status ?? 200;
  const headerMap = new Map(
    Object.entries(init.headers ?? {}).map(([key, value]) => [key.toLowerCase(), value]),
  );
  const rawBody = init.rawBody ?? (init.body === undefined ? '' : JSON.stringify(init.body));
  const response = {
    ok: status >= 200 && status < 300,
    status,
    statusText: init.statusText ?? '',
    headers: {
      get: (name: string) => headerMap.get(name.toLowerCase()) ?? null,
    },
    text: () => Promise.resolve(rawBody),
  };
  return response as unknown as Response;
}

function makeAdapter(fetchImpl: ReturnType<typeof vi.fn<typeof fetch>>) {
  const client = createApiClient({
    baseUrl: 'https://api.form9.local',
    fetchImpl,
    generateCorrelationId: () => 'corr-test-1',
  });
  return new BqmQueryAdapter({ client, applicationCode: 'sales_demo' });
}

function makeRecordAdapter(fetchImpl: ReturnType<typeof vi.fn<typeof fetch>>) {
  const client = createApiClient({
    baseUrl: 'https://api.form9.local',
    fetchImpl,
    generateCorrelationId: () => 'corr-test-1',
  });
  return new RecordApiAdapter({ client, applicationCode: 'sales_demo' });
}

async function captureDataError(promise: Promise<unknown>): Promise<DataAdapterError> {
  try {
    await promise;
  } catch (error) {
    expect(error).toBeInstanceOf(DataAdapterErrorClass);
    return error as DataAdapterError;
  }
  throw new Error('预期抛出 DataAdapterError，但请求成功返回');
}

const ROW_ID = '11111111-1111-4111-8111-111111111111';
const ROW_ID_2 = '22222222-2222-4222-8222-222222222222';

describe('BqmQueryAdapter 请求构造与响应解析', () => {
  it('构造合法 BQM 请求并解析 QueryResultPage', async () => {
    const fetchImpl = vi.fn<typeof fetch>().mockResolvedValue(
      mockResponse({
        body: {
          items: [
            {
              id: ROW_ID,
              version: 3,
              data: { order_no: 'SO-001', total_amount: '100.00' },
            },
          ],
          page: 2,
          page_size: 10,
          total_count: 25,
          next_cursor: 'cursor-2',
          has_more: true,
        },
      }),
    );
    const adapter = makeAdapter(fetchImpl);
    const page = await adapter.query({
      source: { entity_id: 'sales_order' },
      projection: [{ field_id: 'order_no' }, { field_id: 'total_amount' }],
      filter: { operator: 'and', conditions: [{ field_id: 'status', operator: 'eq', value: 'draft' }] },
      sort: [{ field_id: 'created_at', direction: 'desc' }],
      pagination: { mode: 'offset', page: 2, page_size: 10 },
    });

    expect(page.items).toHaveLength(1);
    expect(page.items[0]).toMatchObject({
      id: ROW_ID,
      version: 3,
      data: { order_no: 'SO-001', total_amount: '100.00' },
    });
    expect(page.page).toBe(2);
    expect(page.page_size).toBe(10);
    expect(page.total_count).toBe(25);
    expect(page.next_cursor).toBe('cursor-2');
    expect(page.has_more).toBe(true);

    expect(fetchImpl).toHaveBeenCalledTimes(1);
    const call = fetchImpl.mock.calls[0];
    const [url, init] = call ?? [];
    expect(url).toBe('https://api.form9.local/api/v1/runtime/applications/sales_demo/query');
    expect(init?.method).toBe('POST');
    const headers = init?.headers as Record<string, string>;
    expect(headers['Content-Type']).toBe('application/json');
    expect(headers['X-Correlation-Id']).toBe('corr-test-1');
    const body = JSON.parse(String(init?.body)) as BqmQueryRequest;
    expect(body.source.entity_id).toBe('sales_order');
    expect(body.projection).toEqual([{ field_id: 'order_no' }, { field_id: 'total_amount' }]);
    expect(body.filter).toEqual({
      operator: 'and',
      conditions: [{ field_id: 'status', operator: 'eq', value: 'draft' }],
    });
    expect(body.sort).toEqual([{ field_id: 'created_at', direction: 'desc' }]);
    expect(body.pagination).toEqual({ mode: 'offset', page: 2, page_size: 10 });
    expect(Object.prototype.hasOwnProperty.call(body, 'sql')).toBe(false);
  });

  it('缺省分页补齐 page_size=20，cursor 模式携带 cursor 且不传 page', async () => {
    const fetchImpl = vi.fn<typeof fetch>().mockResolvedValue(
      mockResponse({
        body: { items: [], page: 1, page_size: 20, total_count: 0, has_more: false },
      }),
    );
    const adapter = makeAdapter(fetchImpl);

    await adapter.query({
      source: { entity_id: 'sales_order' },
      pagination: { mode: 'cursor', cursor: 'cursor-abc' },
    });
    const firstInit = fetchImpl.mock.calls[0]?.[1];
    const firstBody = JSON.parse(String(firstInit?.body)) as BqmQueryRequest;
    expect(firstBody.pagination).toEqual({ mode: 'cursor', page_size: 20, cursor: 'cursor-abc' });

    fetchImpl.mockClear();
    await adapter.query({ source: { entity_id: 'sales_order' } });
    const secondInit = fetchImpl.mock.calls[0]?.[1];
    const secondBody = JSON.parse(String(secondInit?.body)) as BqmQueryRequest;
    expect(secondBody.pagination).toEqual({ mode: 'offset', page: 1, page_size: 20 });
  });

  it('筛选操作符仅允许 BQM 白名单，拒绝未知操作符与 SQL 字段', async () => {
    const fetchImpl = vi.fn<typeof fetch>();
    const adapter = makeAdapter(fetchImpl);

    const unsupported = await captureDataError(
      adapter.query({
        source: { entity_id: 'sales_order' },
        filter: {
          operator: 'and',
          conditions: [{ field_id: 'order_no', operator: 'like' as unknown as BqmFilterOperator, value: 'x' }],
        },
      }),
    );
    expect(unsupported.kind).toBe('validation');
    expect(unsupported.code).toBe('BQM_REQUEST_INVALID');
    expect(unsupported.diagnostics.some((item) => item.code === 'BQM_OPERATOR_UNSUPPORTED')).toBe(true);
    expect(fetchImpl).not.toHaveBeenCalled();

    const withSql = await captureDataError(
      adapter.query({
        source: { entity_id: 'sales_order' },
        sql: 'select * from anything',
      } as unknown as BqmQueryRequest),
    );
    expect(withSql.kind).toBe('validation');
    expect(withSql.diagnostics.some((item) => item.code === 'BQM_UNKNOWN_FIELD')).toBe(true);
    expect(fetchImpl).not.toHaveBeenCalled();
  });

  it('全部 13 个白名单操作符均可构造合法请求', async () => {
    const fetchImpl = vi.fn<typeof fetch>().mockResolvedValue(
      mockResponse({ body: { items: [], page: 1, page_size: 20, total_count: 0, has_more: false } }),
    );
    const adapter = makeAdapter(fetchImpl);
    const conditions: BqmFilterCondition[] = BQM_FILTER_OPERATORS.map((operator) => {
      if (operator === 'is_null' || operator === 'is_not_null') {
        return { field_id: 'order_no', operator };
      }
      if (operator === 'in' || operator === 'not_in') {
        return { field_id: 'order_no', operator, values: ['a', 'b'] };
      }
      if (operator === 'between') {
        return { field_id: 'order_no', operator, values: ['a', 'z'] };
      }
      return { field_id: 'order_no', operator, value: 'x' };
    });
    await adapter.query({
      source: { entity_id: 'sales_order' },
      filter: { operator: 'and', conditions },
    });
    const init = fetchImpl.mock.calls[0]?.[1];
    const body = JSON.parse(String(init?.body)) as BqmQueryRequest;
    const filter = body.filter;
    expect(filter && 'conditions' in filter ? filter.conditions.length : 0).toBe(13);
    const sent = filter && 'conditions' in filter ? filter.conditions : [];
    const operators = sent.map((item) => ('operator' in item ? item.operator : ''));
    expect(operators).toEqual([...BQM_FILTER_OPERATORS]);
  });

  it('将 400/401/403/404/413/422/504 映射为类型化错误', async () => {
    const expectedKinds: Record<number, string> = {
      400: 'validation',
      401: 'unauthorized',
      403: 'forbidden',
      404: 'not_found',
      413: 'payload_too_large',
      422: 'unprocessable',
      504: 'timeout',
    };
    const fetchImpl = vi.fn<typeof fetch>();
    const adapter = makeAdapter(fetchImpl);
    for (const [statusText, kind] of Object.entries(expectedKinds)) {
      const status = Number(statusText);
      fetchImpl.mockResolvedValueOnce(
        mockResponse({
          status,
          body: {
            code: `ERR_${status}`,
            message: `错误 ${status}`,
            correlation_id: 'corr-server-error',
            diagnostics:
              status === 422
                ? [{ severity: 'error', code: 'FIELD_REQUIRED', message: '必填', path: 'data.order_no' }]
                : undefined,
          },
        }),
      );
      const error = await captureDataError(adapter.query({ source: { entity_id: 'sales_order' } }));
      expect(error.kind).toBe(kind);
      expect(error.status).toBe(status);
      expect(error.code).toBe(`ERR_${status}`);
      expect(error.correlationId).toBe('corr-server-error');
      if (status === 422) {
        expect(error.diagnostics).toHaveLength(1);
        expect(error.diagnostics[0]).toMatchObject({ code: 'FIELD_REQUIRED', path: 'data.order_no' });
      }
    }
  });

  it('支持 AbortSignal 取消、超时与网络错误映射', async () => {
    const abortFetch = vi.fn<typeof fetch>((_url, init) => {
      return new Promise<Response>((_resolve, reject) => {
        const signal = init?.signal;
        const onAbort = () => {
          const abortError = new Error('aborted');
          abortError.name = 'AbortError';
          reject(abortError);
        };
        if (signal?.aborted) {
          onAbort();
          return;
        }
        signal?.addEventListener('abort', onAbort);
      });
    });
    const abortAdapter = makeAdapter(abortFetch);
    const controller = new AbortController();
    const pending = abortAdapter.query({ source: { entity_id: 'sales_order' } }, { signal: controller.signal });
    controller.abort();
    const aborted = await captureDataError(pending);
    expect(aborted.kind).toBe('aborted');
    expect(aborted.code).toBe('REQUEST_ABORTED');

    const timeoutFetch = vi.fn<typeof fetch>((_url, init) => {
      return new Promise<Response>((_resolve, reject) => {
        init?.signal?.addEventListener('abort', () => {
          const abortError = new Error('aborted');
          abortError.name = 'AbortError';
          reject(abortError);
        });
      });
    });
    const timeoutAdapter = makeAdapter(timeoutFetch);
    const timedOut = await captureDataError(
      timeoutAdapter.query({ source: { entity_id: 'sales_order' } }, { timeoutMs: 10 }),
    );
    expect(timedOut.kind).toBe('timeout');
    expect(timedOut.code).toBe('REQUEST_TIMEOUT');

    const networkFetch = vi.fn<typeof fetch>().mockRejectedValue(new TypeError('Failed to fetch'));
    const networkAdapter = makeAdapter(networkFetch);
    const networkError = await captureDataError(networkAdapter.query({ source: { entity_id: 'sales_order' } }));
    expect(networkError.kind).toBe('network');
    expect(networkError.code).toBe('NETWORK_ERROR');
    expect(networkError.retryable).toBe(true);
  });

  it('aggregate 调用 /query/aggregate 并解析结果', async () => {
    const fetchImpl = vi.fn<typeof fetch>().mockResolvedValue(
      mockResponse({
        body: { rows: [{ keys: { status: 'draft' }, values: { total: 2 } }], total_groups: 1 },
      }),
    );
    const adapter = makeAdapter(fetchImpl);
    const result = await adapter.aggregate({
      source: { entity_id: 'sales_order' },
      group_by: ['status'],
      aggregates: [{ function: 'count', field_id: 'id', alias: 'total' }],
    });
    expect(result.total_groups).toBe(1);
    expect(result.rows[0]?.keys.status).toBe('draft');
    const url = fetchImpl.mock.calls[0]?.[0];
    expect(url).toBe('https://api.form9.local/api/v1/runtime/applications/sales_demo/query/aggregate');
  });

  it('响应结构非法时抛出 INVALID_RESPONSE', async () => {
    const fetchImpl = vi.fn<typeof fetch>().mockResolvedValue(
      mockResponse({ body: { items: 'not-array' } }),
    );
    const adapter = makeAdapter(fetchImpl);
    const error = await captureDataError(adapter.query({ source: { entity_id: 'sales_order' } }));
    expect(error.kind).toBe('invalid_response');
    expect(error.code).toBe('INVALID_RESPONSE');
  });

  it('字段权限：Hidden/WriteOnly 不投影，Masked 保留服务端脱敏值', async () => {
    expect(isProjectableField({ field_id: 'secret', permission: 'hidden' })).toBe(false);
    expect(isProjectableField({ field_id: 'password', permission: 'write_only' })).toBe(false);
    expect(isProjectableField({ field_id: 'phone', permission: 'masked' })).toBe(true);
    expect(isProjectableField({ field_id: 'name', permission: 'read' })).toBe(true);

    const fetchImpl = vi.fn<typeof fetch>().mockResolvedValue(
      mockResponse({
        body: {
          items: [{ id: ROW_ID, version: 1, data: { phone: '138****0000' } }],
          page: 1,
          page_size: 20,
          total_count: 1,
          has_more: false,
        },
      }),
    );
    const adapter = makeAdapter(fetchImpl);
    const page = await adapter.query({
      source: { entity_id: 'customer' },
      projection: [{ field_id: 'phone' }],
    });
    expect(page.items[0]?.data.phone).toBe('138****0000');
  });

  it('HttpListDataSource 通过 QueryAdapter 加载列表页', async () => {
    const fetchImpl = vi.fn<typeof fetch>().mockResolvedValue(
      mockResponse({
        body: {
          items: [
            {
              id: ROW_ID,
              version: 2,
              data: { order_no: 'SO-002' },
              relations: { customer: { name: '客户A' } },
            },
          ],
          page: 1,
          page_size: 5,
          total_count: 1,
          has_more: false,
        },
      }),
    );
    const adapter = makeAdapter(fetchImpl);
    const dataSource = new HttpListDataSource(adapter);
    const result = await dataSource.list({
      source: { entity_id: 'sales_order' },
      projection: [{ field_id: 'order_no' }],
      pagination: { mode: 'offset', page: 1, page_size: 5 },
    });
    expect(result.items[0]?.data.order_no).toBe('SO-002');
    expect(result.items[0]?.relations?.customer).toEqual({ name: '客户A' });
    const init = fetchImpl.mock.calls[0]?.[1];
    const body = JSON.parse(String(init?.body)) as BqmQueryRequest;
    expect(body.pagination).toEqual({ mode: 'offset', page: 1, page_size: 5 });
  });
});

describe('RecordApiAdapter 记录 API、ETag/If-Match 与错误映射', () => {
  it('create 发送 { data, children } 到 A-2 records 端点', async () => {
    const fetchImpl = vi.fn<typeof fetch>().mockResolvedValue(
      mockResponse({
        status: 201,
        body: {
          id: ROW_ID,
          application_id: 'app-1',
          entity_id: 'entity-1',
          entity_code: 'SalesOrder',
          version: 1,
          data: { order_no: 'SO-001' },
          system: {
            created_by: 'u1',
            created_at: '2026-01-01T00:00:00Z',
            modified_by: 'u1',
            modified_at: '2026-01-01T00:00:00Z',
            definition_version: 1,
            mapping_version: 1,
          },
          children: {
            sales_order_item: [
              {
                id: ROW_ID_2,
                application_id: 'app-1',
                entity_id: 'entity-2',
                entity_code: 'SalesOrderItem',
                version: 1,
                data: { quantity: 2 },
                system: {
                  created_by: 'u1',
                  created_at: '2026-01-01T00:00:00Z',
                  modified_by: 'u1',
                  modified_at: '2026-01-01T00:00:00Z',
                  definition_version: 1,
                  mapping_version: 1,
                },
              },
            ],
          },
        },
      }),
    );
    const adapter = makeRecordAdapter(fetchImpl);
    const payload = {
      data: { order_no: 'SO-001' },
      children: { sales_order_item: [{ quantity: 2 }] },
    };
    const result = await adapter.create('SalesOrder', payload);
    expect(result.id).toBe(ROW_ID);
    expect(result.children?.sales_order_item?.[0]?.data.quantity).toBe(2);
    const [url, init] = fetchImpl.mock.calls[0] ?? [];
    expect(url).toBe('https://api.form9.local/api/v1/runtime/applications/sales_demo/entities/SalesOrder/records');
    expect(init?.method).toBe('POST');
    expect(JSON.parse(String(init?.body))).toEqual(payload);
  });

  it('update/delete 携带 If-Match；缺少版本按 A-2 契约拒绝且不发起请求', async () => {
    const fetchImpl = vi.fn<typeof fetch>().mockResolvedValue(
      mockResponse({
        body: {
          id: ROW_ID,
          application_id: 'app-1',
          entity_id: 'entity-1',
          entity_code: 'SalesOrder',
          version: 3,
          data: { order_no: 'SO-003' },
          system: {
            created_by: 'u1',
            created_at: '2026-01-01T00:00:00Z',
            modified_by: 'u1',
            modified_at: '2026-01-02T00:00:00Z',
            definition_version: 1,
            mapping_version: 1,
          },
        },
      }),
    );
    const adapter = makeRecordAdapter(fetchImpl);

    const updated = await adapter.update('SalesOrder', ROW_ID, { order_no: 'SO-003' }, { expectedVersion: 2 });
    expect(updated.version).toBe(3);
    const [url, init] = fetchImpl.mock.calls[0] ?? [];
    expect(url).toBe(
      `https://api.form9.local/api/v1/runtime/applications/sales_demo/entities/SalesOrder/records/${ROW_ID}`,
    );
    expect(init?.method).toBe('PATCH');
    const headers = init?.headers as Record<string, string>;
    expect(headers['If-Match']).toBe('"2"');
    expect(JSON.parse(String(init?.body))).toEqual({ data: { order_no: 'SO-003' } });

    fetchImpl.mockClear();
    const missingVersion = await captureDataError(
      adapter.update('SalesOrder', ROW_ID, { order_no: 'SO-004' }),
    );
    expect(missingVersion.kind).toBe('precondition_required');
    expect(missingVersion.code).toBe('PRECONDITION_REQUIRED');
    expect(missingVersion.status).toBe(428);
    expect(fetchImpl).not.toHaveBeenCalled();

    fetchImpl.mockResolvedValueOnce(mockResponse({ status: 204 }));
    await adapter.delete('SalesOrder', ROW_ID, { expectedVersion: 3 });
    const deleteCall = fetchImpl.mock.calls[0];
    expect(deleteCall?.[1]?.method).toBe('DELETE');
    const deleteHeaders = deleteCall?.[1]?.headers as Record<string, string>;
    expect(deleteHeaders['If-Match']).toBe('"3"');
  });

  it('409 冲突、428 缺少 If-Match、422 字段诊断均映射为类型化错误', async () => {
    const fetchImpl = vi.fn<typeof fetch>();
    const adapter = makeRecordAdapter(fetchImpl);

    fetchImpl.mockResolvedValueOnce(
      mockResponse({
        status: 409,
        body: { code: 'RECORD_VERSION_CONFLICT', message: '版本冲突', correlation_id: 'corr-409' },
      }),
    );
    const conflict = await captureDataError(
      adapter.update('SalesOrder', ROW_ID, { order_no: 'SO-005' }, { expectedVersion: 2 }),
    );
    expect(conflict.kind).toBe('conflict');
    expect(conflict.code).toBe('RECORD_VERSION_CONFLICT');
    expect(conflict.status).toBe(409);

    fetchImpl.mockResolvedValueOnce(
      mockResponse({
        status: 428,
        body: { code: 'PRECONDITION_REQUIRED', message: '缺少 If-Match', correlation_id: 'corr-428' },
      }),
    );
    const precondition = await captureDataError(
      adapter.update('SalesOrder', ROW_ID, { order_no: 'SO-006' }, { expectedVersion: 2 }),
    );
    expect(precondition.kind).toBe('precondition_required');
    expect(precondition.status).toBe(428);

    fetchImpl.mockResolvedValueOnce(
      mockResponse({
        status: 422,
        body: {
          code: 'VALIDATION_FAILED',
          message: '字段校验失败',
          correlation_id: 'corr-422',
          diagnostics: [
            { severity: 'error', code: 'FIELD_REQUIRED', message: '订单号必填', path: 'data.order_no' },
            {
              severity: 'error',
              code: 'FIELD_TYPE_MISMATCH',
              message: '数量必须为整数',
              path: 'children.sales_order_item[0].data.quantity',
            },
          ],
        },
      }),
    );
    const unprocessable = await captureDataError(
      adapter.create('SalesOrder', {
        data: { order_no: '' },
        children: { sales_order_item: [{ quantity: 'x' }] },
      }),
    );
    expect(unprocessable.kind).toBe('unprocessable');
    expect(unprocessable.diagnostics).toHaveLength(2);
    expect(unprocessable.diagnostics[1]).toMatchObject({
      code: 'FIELD_TYPE_MISMATCH',
      path: 'children.sales_order_item[0].data.quantity',
    });
  });

  it('ETag 格式化与解析', () => {
    expect(formatEtag(2)).toBe('"2"');
    expect(formatEtag('"5"')).toBe('"5"');
    expect(parseVersionFromEtag('"7"')).toBe(7);
    expect(parseVersionFromEtag('W/"9"')).toBe(9);
    expect(parseVersionFromEtag('bad')).toBeNull();
  });

  it('ApiError 兼容映射保持既有错误类型', () => {
    const apiError = new ApiError({
      code: 'HTTP_500',
      message: 'server error',
      status: 500,
      correlationId: 'corr-x',
    });
    expect(apiError.code).toBe('HTTP_500');
  });
});
