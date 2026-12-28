import { describe, expect, it, vi } from 'vitest';
import { ApiError, createApiClient } from '../src/shared/api-client';
import type { ApiClientConfig } from '../src/shared/api-client';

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

function makeClient(overrides: Partial<ApiClientConfig> = {}) {
  const fetchImpl = vi.fn<typeof fetch>();
  const client = createApiClient({
    baseUrl: 'https://api.form9.local/',
    fetchImpl,
    generateCorrelationId: () => 'corr-generated-1',
    ...overrides,
  });
  return { client, fetchImpl };
}

async function captureApiError(promise: Promise<unknown>): Promise<ApiError> {
  try {
    await promise;
  } catch (error) {
    expect(error).toBeInstanceOf(ApiError);
    return error as ApiError;
  }
  throw new Error('预期请求抛出 ApiError，但请求成功返回');
}

describe('api-client 请求构造与认证头', () => {
  it('拼接 URL、查询参数并注入认证头、correlation 与部门头', async () => {
    const fetchImpl = vi.fn<typeof fetch>().mockResolvedValue(mockResponse({ body: { items: [1, 2] } }));
    const client = createApiClient({
      baseUrl: 'https://api.form9.local/',
      fetchImpl,
      generateCorrelationId: () => 'corr-fixed-1',
      getBearerToken: () => 'token-abc',
      getApiKey: () => 'key-xyz',
      getActiveDepartmentId: () => 'dept-001',
    });

    const data = await client.get<{ items: number[] }>('/api/ui/definitions', {
      query: { page_id: 'sales_order_list', include_draft: true, ignored: undefined, skipped: null },
    });

    expect(data).toEqual({ items: [1, 2] });
    expect(fetchImpl).toHaveBeenCalledTimes(1);
    const call = fetchImpl.mock.calls[0];
    expect(call).toBeDefined();
    const [url, init] = call ?? [];
    expect(url).toBe('https://api.form9.local/api/ui/definitions?page_id=sales_order_list&include_draft=true');
    expect(init?.method).toBe('GET');
    const headers = init?.headers as Record<string, string>;
    expect(headers['Authorization']).toBe('Bearer token-abc');
    expect(headers['X-Api-Key']).toBe('key-xyz');
    expect(headers['X-Correlation-Id']).toBe('corr-fixed-1');
    expect(headers['X-Active-Department-Id']).toBe('dept-001');
    expect(headers['Accept']).toBe('application/json');
    expect(headers['Content-Type']).toBeUndefined();
  });

  it('显式 correlationId 优先于生成器与自定义头', async () => {
    const fetchImpl = vi.fn<typeof fetch>().mockResolvedValue(mockResponse({ body: {} }));
    const client = createApiClient({
      baseUrl: 'https://api.form9.local',
      fetchImpl,
      generateCorrelationId: () => 'corr-generated',
    });

    await client.get('/api/health', {
      correlationId: 'corr-explicit',
      headers: { 'X-Correlation-Id': 'corr-header' },
    });

    const init = fetchImpl.mock.calls[0]?.[1];
    const headers = init?.headers as Record<string, string>;
    expect(headers['X-Correlation-Id']).toBe('corr-explicit');
  });

  it('skipAuth 时不注入认证头；显式部门 null 时不注入部门头', async () => {
    const fetchImpl = vi.fn<typeof fetch>().mockResolvedValue(mockResponse({ body: { ok: true } }));
    const client = createApiClient({
      baseUrl: 'https://api.form9.local',
      fetchImpl,
      generateCorrelationId: () => 'corr-generated-1',
      getBearerToken: () => 'token-should-not-appear',
      getApiKey: () => 'key-should-not-appear',
      getActiveDepartmentId: () => 'dept-provider',
    });

    await client.get('/api/public', { skipAuth: true, activeDepartmentId: null });

    const init = fetchImpl.mock.calls[0]?.[1];
    const headers = init?.headers as Record<string, string>;
    expect(headers['Authorization']).toBeUndefined();
    expect(headers['X-Api-Key']).toBeUndefined();
    expect(headers['X-Active-Department-Id']).toBeUndefined();
    expect(headers['X-Correlation-Id']).toBe('corr-generated-1');
  });

  it('POST 序列化 JSON 请求体并设置 Content-Type', async () => {
    const fetchImpl = vi.fn<typeof fetch>().mockResolvedValue(
      mockResponse({ status: 201, body: { definition_id: 'def-1', revision: 1 } }),
    );
    const client = createApiClient({
      baseUrl: 'https://api.form9.local',
      fetchImpl,
      getBearerToken: () => 'token-post',
    });

    const payload = { page_id: 'sales_order_list', version: 1 };
    const created = await client.post<{ definition_id: string; revision: number }>(
      '/api/ui/definitions',
      payload,
    );

    expect(created).toEqual({ definition_id: 'def-1', revision: 1 });
    const init = fetchImpl.mock.calls[0]?.[1];
    expect(init?.method).toBe('POST');
    expect(init?.body).toBe(JSON.stringify(payload));
    const headers = init?.headers as Record<string, string>;
    expect(headers['Content-Type']).toBe('application/json');
    expect(headers['Authorization']).toBe('Bearer token-post');
  });

  it('204 空响应返回 undefined', async () => {
    const fetchImpl = vi.fn<typeof fetch>().mockResolvedValue(mockResponse({ status: 204 }));
    const client = createApiClient({ baseUrl: 'https://api.form9.local', fetchImpl });
    const result = await client.delete('/api/ui/definitions/abc');
    expect(result).toBeUndefined();
  });

  it('拒绝非规范路径与包含 .. 的路径', async () => {
    const { client, fetchImpl } = makeClient();
    const relative = await captureApiError(client.get('api/definitions'));
    expect(relative.code).toBe('INVALID_REQUEST');
    const traversal = await captureApiError(client.get('/api/../secrets'));
    expect(traversal.code).toBe('INVALID_REQUEST');
    expect(fetchImpl).not.toHaveBeenCalled();
  });
});

describe('api-client 错误信封与异常处理', () => {
  it('解析错误信封为 ApiError（含 code/message/correlation_id/diagnostics）', async () => {
    const fetchImpl = vi.fn<typeof fetch>().mockResolvedValue(
      mockResponse({
        status: 409,
        statusText: 'Conflict',
        body: {
          code: 'CONCURRENCY_CONFLICT',
          message: '定义已被修改，请基于最新 revision 重试',
          correlation_id: 'corr-server-409',
          diagnostics: [
            {
              severity: 'error',
              code: 'REVISION_MISMATCH',
              message: 'expected revision 2 but got 3',
              path: '/revision',
            },
          ],
        },
      }),
    );
    const client = createApiClient({
      baseUrl: 'https://api.form9.local',
      fetchImpl,
      generateCorrelationId: () => 'corr-request',
    });

    const error = await captureApiError(client.put('/api/ui/definitions/1', { revision: 2 }));
    expect(error.code).toBe('CONCURRENCY_CONFLICT');
    expect(error.message).toContain('revision');
    expect(error.status).toBe(409);
    expect(error.correlationId).toBe('corr-server-409');
    expect(error.diagnostics).toHaveLength(1);
    expect(error.diagnostics[0]).toMatchObject({
      severity: 'error',
      code: 'REVISION_MISMATCH',
      path: '/revision',
    });
  });

  it('非 JSON 错误响应回退为 HTTP_<status> 并保留请求 correlation', async () => {
    const fetchImpl = vi.fn<typeof fetch>().mockResolvedValue(
      mockResponse({ status: 502, statusText: 'Bad Gateway', rawBody: '<html>bad gateway</html>' }),
    );
    const client = createApiClient({
      baseUrl: 'https://api.form9.local',
      fetchImpl,
      generateCorrelationId: () => 'corr-fallback',
    });

    const error = await captureApiError(client.get('/api/ui/definitions'));
    expect(error.code).toBe('HTTP_502');
    expect(error.status).toBe(502);
    expect(error.correlationId).toBe('corr-fallback');
    expect(error.diagnostics).toEqual([]);
  });

  it('错误信封缺少 code 时回退为 HTTP_<status> 并采用信封 correlation_id', async () => {
    const fetchImpl = vi.fn<typeof fetch>().mockResolvedValue(
      mockResponse({
        status: 422,
        body: { message: '校验失败', correlation_id: 'corr-envelope' },
      }),
    );
    const client = createApiClient({
      baseUrl: 'https://api.form9.local',
      fetchImpl,
      generateCorrelationId: () => 'corr-request',
    });

    const error = await captureApiError(client.post('/api/ui/validate', {}));
    expect(error.code).toBe('HTTP_422');
    expect(error.message).toBe('校验失败');
    expect(error.correlationId).toBe('corr-envelope');
  });

  it('超时通过 AbortController 中止并抛出 REQUEST_TIMEOUT', async () => {
    const fetchImpl = vi.fn<typeof fetch>((_url, init) => {
      return new Promise<Response>((_resolve, reject) => {
        const signal = init?.signal;
        signal?.addEventListener('abort', () => {
          const abortError = new Error('The operation was aborted');
          abortError.name = 'AbortError';
          reject(abortError);
        });
      });
    });
    const client = createApiClient({
      baseUrl: 'https://api.form9.local',
      fetchImpl,
      generateCorrelationId: () => 'corr-timeout',
    });

    const error = await captureApiError(client.get('/api/slow', { timeoutMs: 10 }));
    expect(error.code).toBe('REQUEST_TIMEOUT');
    expect(error.status).toBe(0);
    expect(error.correlationId).toBe('corr-timeout');
    const signal = fetchImpl.mock.calls[0]?.[1]?.signal;
    expect(signal?.aborted).toBe(true);
  });

  it('外部 AbortSignal 中止请求时抛出 REQUEST_ABORTED', async () => {
    const fetchImpl = vi.fn<typeof fetch>((_url, init) => {
      return new Promise<Response>((_resolve, reject) => {
        const signal = init?.signal;
        const onAbort = () => {
          const abortError = new Error('The operation was aborted');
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
    const client = createApiClient({
      baseUrl: 'https://api.form9.local',
      fetchImpl,
      generateCorrelationId: () => 'corr-abort',
    });
    const controller = new AbortController();
    const pending = client.get('/api/slow', { signal: controller.signal, timeoutMs: 5000 });
    controller.abort();
    const error = await captureApiError(pending);
    expect(error.code).toBe('REQUEST_ABORTED');
  });

  it('网络异常抛出 NETWORK_ERROR', async () => {
    const fetchImpl = vi.fn<typeof fetch>().mockRejectedValue(new TypeError('Failed to fetch'));
    const client = createApiClient({
      baseUrl: 'https://api.form9.local',
      fetchImpl,
      generateCorrelationId: () => 'corr-net',
    });
    const error = await captureApiError(client.get('/api/health'));
    expect(error.code).toBe('NETWORK_ERROR');
    expect(error.correlationId).toBe('corr-net');
  });

  it('成功响应非 JSON 时抛出 INVALID_RESPONSE', async () => {
    const fetchImpl = vi.fn<typeof fetch>().mockResolvedValue(
      mockResponse({ status: 200, rawBody: 'not-json' }),
    );
    const client = createApiClient({ baseUrl: 'https://api.form9.local', fetchImpl });
    const error = await captureApiError(client.get('/api/health'));
    expect(error.code).toBe('INVALID_RESPONSE');
    expect(error.status).toBe(200);
  });
});
