import { describe, expect, it, vi } from 'vitest';
import {
  ApiError,
  UiDefinitionApiClient,
  createApiClient,
} from '../src/shared/api-client';
import type { UiDefinition } from '../src/shared/contracts';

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

function sampleDefinition(): UiDefinition {
  return {
    schema_version: '1.0.0',
    page_id: 'sales_order_list',
    title: '销售订单',
    version: 1,
    route: { path: '/sales-orders' },
    views: [
      {
        view_id: 'order_list_view',
        layout: { type: 'stack', children: [] },
      },
    ],
    layout: { type: 'stack', children: [] },
  };
}

function sampleRecord(revision = 1) {
  return {
    page_id: 'sales_order_list',
    revision,
    status: 'draft',
    schema_version: '1.0.0',
    content: sampleDefinition(),
    content_hash: 'sha256:' + 'a'.repeat(64),
    created_at: '2026-12-28T00:00:00+00:00',
    updated_at: '2026-12-28T00:00:00+00:00',
  };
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

function makeClient(overrides: {
  fetchImpl?: typeof fetch;
  defaultTimeoutMs?: number;
} = {}) {
  const fetchImpl = overrides.fetchImpl ?? vi.fn<typeof fetch>();
  const api = new UiDefinitionApiClient({
    baseUrl: 'https://api.form9.local/',
    fetchImpl,
    apiKey: 'admin-key-123',
    activeDepartmentId: 'dept-001',
    generateCorrelationId: () => 'corr-c6-fixed',
    ...(overrides.defaultTimeoutMs !== undefined
      ? { defaultTimeoutMs: overrides.defaultTimeoutMs }
      : {}),
  });
  return { api, fetchImpl };
}

describe('UiDefinitionApiClient 请求构造与认证', () => {
  it('get 使用 GET 请求正确 URL 并注入认证头、部门头与 correlation id', async () => {
    const fetchImpl = vi.fn<typeof fetch>().mockResolvedValue(
      mockResponse({ body: sampleRecord(2) }),
    );
    const api = new UiDefinitionApiClient({
      baseUrl: 'https://api.form9.local/',
      fetchImpl,
      apiKey: 'admin-key-123',
      activeDepartmentId: 'dept-001',
      generateCorrelationId: () => 'corr-get-1',
    });

    const record = await api.get('sales_demo', 'sales_order_list');

    expect(record.revision).toBe(2);
    expect(record.content_hash).toBe(sampleRecord().content_hash);
    expect(fetchImpl).toHaveBeenCalledTimes(1);
    const [url, init] = fetchImpl.mock.calls[0] ?? [];
    expect(url).toBe(
      'https://api.form9.local/api/v1/management/applications/sales_demo/ui-definitions/sales_order_list',
    );
    expect(init?.method).toBe('GET');
    const headers = init?.headers as Record<string, string>;
    expect(headers['X-Api-Key']).toBe('admin-key-123');
    expect(headers['X-Active-Department-Id']).toBe('dept-001');
    expect(headers['X-Correlation-Id']).toBe('corr-get-1');
    expect(headers['Accept']).toBe('application/json');
  });

  it('getRuntime 使用运行时路径读取 UI 定义（业务主体可访问，管理路径保持不变）', async () => {
    const fetchImpl = vi.fn<typeof fetch>().mockResolvedValue(
      mockResponse({ body: sampleRecord(3) }),
    );
    const { api } = makeClient({ fetchImpl });

    const record = await api.getRuntime('sales_demo', 'sales_order_list');

    expect(record.revision).toBe(3);
    expect(fetchImpl).toHaveBeenCalledTimes(1);
    const [url, init] = fetchImpl.mock.calls[0] ?? [];
    expect(url).toBe(
      'https://api.form9.local/api/v1/runtime/applications/sales_demo/ui-definitions/sales_order_list',
    );
    expect(init?.method).toBe('GET');
  });

  it('authorizeInteract 在运行时专用端点独立检查 page.interact', async () => {
    const fetchImpl = vi.fn<typeof fetch>().mockResolvedValue(
      mockResponse({
        body: {
          permitted: true,
          application_code: 'sales_demo',
          page_id: 'sales_order_list',
          action: 'interact',
        },
      }),
    );
    const { api } = makeClient({ fetchImpl });

    const response = await api.authorizeInteract('sales_demo', 'sales_order_list');

    expect(response.permitted).toBe(true);
    expect(response.action).toBe('interact');
    const [url, init] = fetchImpl.mock.calls[0] ?? [];
    expect(url).toBe(
      'https://api.form9.local/api/v1/runtime/applications/sales_demo/ui-definitions/sales_order_list/interact/authorize',
    );
    expect(init?.method).toBe('POST');
    expect(init?.body).toBe('{}');
  });

  it('save 使用 PUT 提交 base_revision 与 definition', async () => {
    const fetchImpl = vi.fn<typeof fetch>().mockResolvedValue(
      mockResponse({ body: sampleRecord(1) }),
    );
    const { api } = makeClient({ fetchImpl });
    const definition = sampleDefinition();

    const saved = await api.save('sales_demo', 'sales_order_list', {
      base_revision: 0,
      definition,
    });

    expect(saved.revision).toBe(1);
    const [url, init] = fetchImpl.mock.calls[0] ?? [];
    expect(url).toBe(
      'https://api.form9.local/api/v1/management/applications/sales_demo/ui-definitions/sales_order_list',
    );
    expect(init?.method).toBe('PUT');
    expect(init?.body).toBe(JSON.stringify({ base_revision: 0, definition }));
    const headers = init?.headers as Record<string, string>;
    expect(headers['Content-Type']).toBe('application/json');
    expect(headers['X-Api-Key']).toBe('admin-key-123');
    expect(headers['X-Correlation-Id']).toBe('corr-c6-fixed');
  });

  it('validate 与 preview 使用 POST 并携带 definition', async () => {
    const diagnostics = [
      { severity: 'error', code: 'UI_SCHEMA_VALIDATION_FAILED', message: 'missing title', path: '/title' },
    ];
    const fetchImpl = vi
      .fn<typeof fetch>()
      .mockResolvedValueOnce(mockResponse({ body: { valid: false, diagnostics } }))
      .mockResolvedValueOnce(
        mockResponse({
          body: {
            valid: true,
            diagnostics: [{ severity: 'warning', code: 'UI_PREVIEW_NOT_COMPILED', message: 'validation only', path: '' }],
            preview: false,
            mock: false,
            page_id: 'sales_order_list',
            revision: 1,
            plan_version: '1.0',
            definition: sampleDefinition(),
          },
        }),
      );
    const { api } = makeClient({ fetchImpl });
    const definition = sampleDefinition();

    const validation = await api.validate('sales_demo', 'sales_order_list', definition);
    expect(validation.valid).toBe(false);
    expect(validation.diagnostics).toHaveLength(1);
    expect(validation.diagnostics[0]?.code).toBe('UI_SCHEMA_VALIDATION_FAILED');

    const preview = await api.preview('sales_demo', 'sales_order_list', definition);
    expect(preview.valid).toBe(true);
    expect(preview.preview).toBe(false);
    expect(preview.mock).toBe(false);
    expect(preview.diagnostics?.[0]?.code).toBe('UI_PREVIEW_NOT_COMPILED');
    expect(preview.plan_version).toBe('1.0');

    const [validateUrl, validateInit] = fetchImpl.mock.calls[0] ?? [];
    expect(validateUrl).toBe(
      'https://api.form9.local/api/v1/management/applications/sales_demo/ui-definitions/sales_order_list/validate',
    );
    expect(validateInit?.method).toBe('POST');
    expect(validateInit?.body).toBe(JSON.stringify({ definition }));

    const [previewUrl, previewInit] = fetchImpl.mock.calls[1] ?? [];
    expect(previewUrl).toBe(
      'https://api.form9.local/api/v1/management/applications/sales_demo/ui-definitions/sales_order_list/preview',
    );
    expect(previewInit?.method).toBe('POST');
    expect(previewInit?.body).toBe(JSON.stringify({ definition }));
  });

  it('list 使用 GET 请求应用下所有页面定义', async () => {
    const fetchImpl = vi.fn<typeof fetch>().mockResolvedValue(
      mockResponse({
        body: [
          {
            page_id: 'sales_order_list',
            revision: 2,
            status: 'draft',
            updated_at: '2026-12-28T00:00:00+00:00',
          },
        ],
      }),
    );
    const { api } = makeClient({ fetchImpl });

    const items = await api.list('sales_demo');
    expect(items).toHaveLength(1);
    expect(items[0]?.page_id).toBe('sales_order_list');
    const [url, init] = fetchImpl.mock.calls[0] ?? [];
    expect(url).toBe(
      'https://api.form9.local/api/v1/management/applications/sales_demo/ui-definitions',
    );
    expect(init?.method).toBe('GET');
  });

  it('支持直接注入已有 ApiClient 实例', async () => {
    const fetchImpl = vi.fn<typeof fetch>().mockResolvedValue(
      mockResponse({ body: sampleRecord(3) }),
    );
    const base = createApiClient({
      baseUrl: 'https://api.form9.local',
      fetchImpl,
      getBearerToken: () => 'bearer-token',
      generateCorrelationId: () => 'corr-shared',
    });
    const api = new UiDefinitionApiClient(base);

    const record = await api.get('sales_demo', 'sales_order_list');
    expect(record.revision).toBe(3);
    const headers = fetchImpl.mock.calls[0]?.[1]?.headers as Record<string, string>;
    expect(headers['Authorization']).toBe('Bearer bearer-token');
    expect(headers['X-Correlation-Id']).toBe('corr-shared');
  });
});

describe('UiDefinitionApiClient 错误映射', () => {
  it('409 冲突映射为 code=UI_REVISION_CONFLICT 并解析 current_revision', async () => {
    const fetchImpl = vi.fn<typeof fetch>().mockResolvedValue(
      mockResponse({
        status: 409,
        statusText: 'Conflict',
        body: {
          code: 'UI_REVISION_CONFLICT',
          message: 'UI definition revision conflict: current revision is 2.',
          correlation_id: 'corr-server-409',
          current_revision: 2,
        },
      }),
    );
    const { api } = makeClient({ fetchImpl });

    const error = await captureApiError(
      api.save('sales_demo', 'sales_order_list', {
        base_revision: 1,
        definition: sampleDefinition(),
      }),
    );
    expect(error.code).toBe('UI_REVISION_CONFLICT');
    expect(error.status).toBe(409);
    expect(error.currentRevision).toBe(2);
    expect(error.correlationId).toBe('corr-server-409');
    expect(error.diagnostics).toEqual([]);
  });

  it('409 冲突即使服务端未提供 current_revision 也可从 message 回退解析', async () => {
    const fetchImpl = vi.fn<typeof fetch>().mockResolvedValue(
      mockResponse({
        status: 409,
        body: {
          code: 'UI_REVISION_CONFLICT',
          message: 'UI definition revision conflict: current revision is 5.',
          correlation_id: 'corr-server-409b',
        },
      }),
    );
    const { api } = makeClient({ fetchImpl });

    const error = await captureApiError(
      api.save('sales_demo', 'sales_order_list', {
        base_revision: 4,
        definition: sampleDefinition(),
      }),
    );
    expect(error.code).toBe('UI_REVISION_CONFLICT');
    expect(error.currentRevision).toBe(5);
  });

  it('422 校验失败透传 diagnostics', async () => {
    const diagnostics = [
      {
        severity: 'error',
        code: 'UI_FORBIDDEN_FIELD',
        message: "Field 'js' is forbidden",
        path: '$.layout.children[0].component.props.js',
      },
      {
        severity: 'warning',
        code: 'UI_VIEW_NOT_REFERENCED',
        message: 'View is not referenced',
        path: '$.views',
      },
    ];
    const fetchImpl = vi.fn<typeof fetch>().mockResolvedValue(
      mockResponse({
        status: 422,
        body: {
          code: 'UI_DEFINITION_INVALID',
          message: 'UI definition is invalid.',
          correlation_id: 'corr-server-422',
          diagnostics,
        },
      }),
    );
    const { api } = makeClient({ fetchImpl });

    const error = await captureApiError(
      api.validate('sales_demo', 'sales_order_list', sampleDefinition()),
    );
    expect(error.code).toBe('UI_DEFINITION_INVALID');
    expect(error.status).toBe(422);
    expect(error.correlationId).toBe('corr-server-422');
    expect(error.diagnostics).toHaveLength(2);
    expect(error.diagnostics[0]).toMatchObject({
      severity: 'error',
      code: 'UI_FORBIDDEN_FIELD',
      path: '$.layout.children[0].component.props.js',
    });
  });

  it('超时映射为 REQUEST_TIMEOUT', async () => {
    const fetchImpl = vi.fn<typeof fetch>((_url, init) => {
      return new Promise<Response>((_resolve, reject) => {
        init?.signal?.addEventListener('abort', () => {
          const abortError = new Error('The operation was aborted');
          abortError.name = 'AbortError';
          reject(abortError);
        });
      });
    });
    const { api } = makeClient({ fetchImpl, defaultTimeoutMs: 10 });

    const error = await captureApiError(
      api.preview('sales_demo', 'sales_order_list', sampleDefinition()),
    );
    expect(error.code).toBe('REQUEST_TIMEOUT');
    expect(error.status).toBe(0);
    expect(error.correlationId).toBe('corr-c6-fixed');
  });

  it('网络错误映射为 NETWORK_ERROR', async () => {
    const fetchImpl = vi.fn<typeof fetch>().mockRejectedValue(new TypeError('Failed to fetch'));
    const { api } = makeClient({ fetchImpl });

    const error = await captureApiError(api.get('sales_demo', 'sales_order_list'));
    expect(error.code).toBe('NETWORK_ERROR');
    expect(error.status).toBe(0);
    expect(error.correlationId).toBe('corr-c6-fixed');
  });
});
