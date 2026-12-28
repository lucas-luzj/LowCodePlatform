import { describe, expect, it, vi } from 'vitest';
import { createApiClient } from '../src/shared/api-client';
import {
  OperationApiAdapter,
  deriveIdempotencyKey,
  formatIfMatch,
  stableStringify,
} from '../src/ui-runtime/interaction-runtime';

interface MockResponseInit {
  status?: number;
  body?: unknown;
  rawText?: string;
  headers?: Record<string, string>;
}

function mockResponse(init: MockResponseInit = {}): Response {
  const status = init.status ?? 200;
  const rawBody = init.rawText ?? (init.body === undefined ? '' : JSON.stringify(init.body));
  const headers = init.headers ?? {};
  const response = {
    ok: status >= 200 && status < 300,
    status,
    statusText: '',
    headers: { get: (name: string) => headers[name.toLowerCase()] ?? null },
    text: () => Promise.resolve(rawBody),
  };
  return response as unknown as Response;
}

function makeAdapter(fetchImpl: typeof fetch, defaultTimeoutMs = 1000): OperationApiAdapter {
  const client = createApiClient({
    baseUrl: 'https://api.form9.local',
    fetchImpl,
    defaultTimeoutMs,
  });
  return new OperationApiAdapter({ client, applicationCode: 'sales_demo' });
}

const BASE_PARAMS = {
  operation_id: 'submit_sales_order',
  operation_version: 1,
  input: { order_id: 'SO-001', total_amount: 150 },
  target_record_id: '11111111-1111-4111-8111-111111111111',
  expected_version: 3,
  idempotency_key: 'fixed-key-1',
  timeout_ms: 500,
};

const SUCCEEDED_BODY = {
  execution_id: '22222222-2222-4222-8222-222222222222',
  status: 'Succeeded',
  operation_id: 'submit_sales_order',
  operation_version: 1,
  output: { order_status: 'submitted' },
  idempotency_replayed: false,
  correlation_id: 'corr-ok-1',
  audit_id: '33333333-3333-4333-8333-333333333333',
  events: [{ event_type: 'sales_order.submitted', payload: { id: 'SO-001' } }],
  completed_at: '2026-12-28T00:00:00Z',
};

describe('OperationApiAdapter 请求契约', () => {
  it('调用正式 Operation API 并携带 URL/body/idempotency_key/If-Match', async () => {
    const fetchImpl = vi.fn<typeof fetch>().mockResolvedValue(mockResponse({ body: SUCCEEDED_BODY }));
    const adapter = makeAdapter(fetchImpl);
    const outcome = await adapter.execute(BASE_PARAMS);

    expect(fetchImpl).toHaveBeenCalledTimes(1);
    const [url, init] = fetchImpl.mock.calls[0] ?? [];
    expect(String(url)).toBe(
      'https://api.form9.local/api/v1/runtime/applications/sales_demo/operations/submit_sales_order/execute',
    );
    expect(init?.method).toBe('POST');
    const headers = init?.headers as Record<string, string>;
    expect(headers['If-Match']).toBe(formatIfMatch(3));
    expect(headers['If-Match']).toBe('"3"');
    const body = JSON.parse(String(init?.body)) as Record<string, unknown>;
    expect(body).toEqual({
      operation_version: 1,
      input: { order_id: 'SO-001', total_amount: 150 },
      target_record_id: '11111111-1111-4111-8111-111111111111',
      expected_version: 3,
      idempotency_key: 'fixed-key-1',
    });
    expect(outcome.status).toBe('Succeeded');
    expect(outcome.output).toEqual({ order_status: 'submitted' });
    expect(outcome.correlation_id).toBe('corr-ok-1');
    expect(outcome.idempotency_key).toBe('fixed-key-1');
    expect(outcome.idempotency_replayed).toBe(false);
    expect(outcome.execution_id).toBe(SUCCEEDED_BODY.execution_id);
  });

  it('未提供 expected_version 时不携带 If-Match', async () => {
    const fetchImpl = vi.fn<typeof fetch>().mockResolvedValue(mockResponse({ body: SUCCEEDED_BODY }));
    const adapter = makeAdapter(fetchImpl);
    const { expected_version: _expectedVersion, idempotency_key: _key, ...rest } = BASE_PARAMS;
    await adapter.execute(rest);
    const init = fetchImpl.mock.calls[0]?.[1];
    const headers = init?.headers as Record<string, string>;
    expect(headers['If-Match']).toBeUndefined();
    const body = JSON.parse(String(init?.body)) as Record<string, unknown>;
    expect(body['expected_version']).toBeUndefined();
    expect(typeof body['idempotency_key']).toBe('string');
    expect((body['idempotency_key'] as string).startsWith('f9-itx-')).toBe(true);
  });

  it('自动幂等键对相同输入稳定复用，不同输入生成不同键', async () => {
    const fetchImpl = vi.fn<typeof fetch>().mockImplementation(async () => mockResponse({ body: SUCCEEDED_BODY }));
    const adapter = makeAdapter(fetchImpl);
    const { idempotency_key: _key, ...rest } = BASE_PARAMS;
    await adapter.execute(rest);
    await adapter.execute(rest);
    await adapter.execute({ ...rest, input: { order_id: 'SO-002', total_amount: 150 } });
    const keys = fetchImpl.mock.calls.map((call) => {
      const body = JSON.parse(String(call[1]?.body)) as { idempotency_key: string };
      return body.idempotency_key;
    });
    expect(keys).toHaveLength(3);
    expect(keys[0]).toBe(keys[1]);
    expect(keys[2]).not.toBe(keys[0]);
    expect(deriveIdempotencyKey('seed')).toBe(deriveIdempotencyKey('seed'));
    expect(stableStringify({ b: 1, a: 2 })).toBe(stableStringify({ a: 2, b: 1 }));
  });

  it('解析 Rejected/Failed/InProgress/OutcomeUnknown 结果体', async () => {
    const fetchImpl = vi
      .fn<typeof fetch>()
      .mockResolvedValueOnce(
        mockResponse({
          body: {
            status: 'Rejected',
            operation_id: 'submit_sales_order',
            operation_version: 1,
            error: { code: 'OPERATION_PRECONDITION_FAILED', message: '订单状态不允许提交' },
            correlation_id: 'corr-rej',
          },
        }),
      )
      .mockResolvedValueOnce(
        mockResponse({
          body: {
            status: 'Failed',
            operation_id: 'submit_sales_order',
            operation_version: 1,
            error: { code: 'OPERATION_FAILED', message: '内部失败' },
            correlation_id: 'corr-fail',
          },
        }),
      )
      .mockResolvedValueOnce(
        mockResponse({
          body: {
            status: 'InProgress',
            operation_id: 'submit_sales_order',
            operation_version: 1,
            error: { code: 'OPERATION_IDEMPOTENCY_IN_PROGRESS', message: '处理中' },
            correlation_id: 'corr-prog',
          },
        }),
      )
      .mockResolvedValueOnce(
        mockResponse({
          body: {
            status: 'OutcomeUnknown',
            operation_id: 'submit_sales_order',
            operation_version: 1,
            error: { code: 'OPERATION_OUTCOME_UNKNOWN', message: '结果未知' },
            correlation_id: 'corr-unknown',
          },
        }),
      );
    const adapter = makeAdapter(fetchImpl);
    const rejected = await adapter.execute(BASE_PARAMS);
    expect(rejected.status).toBe('Rejected');
    expect(rejected.error).toEqual({ code: 'OPERATION_PRECONDITION_FAILED', message: '订单状态不允许提交' });
    expect(rejected.correlation_id).toBe('corr-rej');

    const failed = await adapter.execute(BASE_PARAMS);
    expect(failed.status).toBe('Failed');
    expect(failed.correlation_id).toBe('corr-fail');

    const inProgress = await adapter.execute(BASE_PARAMS);
    expect(inProgress.status).toBe('InProgress');
    expect(inProgress.error?.code).toBe('OPERATION_IDEMPOTENCY_IN_PROGRESS');

    const unknown = await adapter.execute(BASE_PARAMS);
    expect(unknown.status).toBe('OutcomeUnknown');
    expect(unknown.correlation_id).toBe('corr-unknown');
  });
});

describe('OperationApiAdapter 错误映射', () => {
  it.each([
    [401, 'OPERATION_UNAUTHORIZED', 'unauthorized'],
    [403, 'OPERATION_FORBIDDEN', 'forbidden'],
    [404, 'OPERATION_NOT_FOUND', 'not_found'],
    [409, 'OPERATION_CONCURRENCY_CONFLICT', 'conflict'],
    [422, 'OPERATION_INVARIANT_VIOLATED', 'unprocessable'],
    [500, 'OPERATION_FAILED', 'server'],
  ])('HTTP %i 映射为确定失败并保留错误码与 correlation_id', async (status, code, kind) => {
    const fetchImpl = vi.fn<typeof fetch>().mockResolvedValue(
      mockResponse({
        status,
        body: { code, message: `server says ${status}`, correlation_id: `corr-${status}` },
      }),
    );
    const adapter = makeAdapter(fetchImpl);
    const outcome = await adapter.execute(BASE_PARAMS);
    expect(outcome.status).toBe('Failed');
    expect(outcome.http_status).toBe(status);
    expect(outcome.failure_kind).toBe(kind);
    expect(outcome.error?.code).toBe(code);
    expect(outcome.correlation_id).toBe(`corr-${status}`);
    expect(fetchImpl).toHaveBeenCalledTimes(1);
  });

  it('网络错误映射为 OutcomeUnknown 且不自动重试', async () => {
    const fetchImpl = vi.fn<typeof fetch>().mockRejectedValue(new TypeError('network down'));
    const adapter = makeAdapter(fetchImpl);
    const outcome = await adapter.execute(BASE_PARAMS);
    expect(outcome.status).toBe('OutcomeUnknown');
    expect(outcome.failure_kind).toBe('network');
    expect(outcome.error?.code).toBe('NETWORK_ERROR');
    expect(outcome.correlation_id).toBeTruthy();
    expect(fetchImpl).toHaveBeenCalledTimes(1);
  });

  it('超时映射为 OutcomeUnknown 且不自动重试', async () => {
    const fetchImpl = vi.fn<typeof fetch>().mockImplementation((_input, init) => {
      return new Promise<Response>((_resolve, reject) => {
        const signal = init?.signal;
        if (signal) {
          signal.addEventListener('abort', () => {
            const error = new Error('aborted');
            error.name = 'AbortError';
            reject(error);
          });
        }
      });
    });
    const adapter = makeAdapter(fetchImpl, 1000);
    const outcome = await adapter.execute({ ...BASE_PARAMS, timeout_ms: 10 });
    expect(outcome.status).toBe('OutcomeUnknown');
    expect(outcome.failure_kind).toBe('timeout');
    expect(outcome.error?.code).toBe('REQUEST_TIMEOUT');
    expect(fetchImpl).toHaveBeenCalledTimes(1);
  });

  it('响应无法解析或状态非法映射为 OutcomeUnknown', async () => {
    const fetchImpl = vi
      .fn<typeof fetch>()
      .mockResolvedValueOnce(mockResponse({ rawText: 'not-json' }))
      .mockResolvedValueOnce(mockResponse({ body: { status: 'WeirdStatus' } }));
    const adapter = makeAdapter(fetchImpl);
    const nonJson = await adapter.execute(BASE_PARAMS);
    expect(nonJson.status).toBe('OutcomeUnknown');
    expect(nonJson.failure_kind).toBe('invalid_response');
    expect(nonJson.error?.code).toBe('INVALID_RESPONSE');

    const badStatus = await adapter.execute(BASE_PARAMS);
    expect(badStatus.status).toBe('OutcomeUnknown');
    expect(badStatus.failure_kind).toBe('invalid_response');
    expect(fetchImpl).toHaveBeenCalledTimes(2);
  });

  it('客户端参数非法时不发起请求', async () => {
    const fetchImpl = vi.fn<typeof fetch>().mockResolvedValue(mockResponse({ body: SUCCEEDED_BODY }));
    const adapter = makeAdapter(fetchImpl);
    const invalidVersion = await adapter.execute({ ...BASE_PARAMS, operation_version: 0 });
    expect(invalidVersion.status).toBe('Failed');
    expect(invalidVersion.failure_kind).toBe('client');
    expect(invalidVersion.error?.code).toBe('INVALID_OPERATION_VERSION');

    const invalidOperation = await adapter.execute({ ...BASE_PARAMS, operation_id: '../evil' });
    expect(invalidOperation.status).toBe('Failed');
    expect(invalidOperation.error?.code).toBe('INVALID_OPERATION_ID');
    expect(fetchImpl).not.toHaveBeenCalled();
  });
});
