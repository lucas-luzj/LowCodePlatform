import type { Diagnostic } from '../contracts';
import { generateCorrelationId } from '../utilities';

export interface ApiErrorEnvelope {
  code: string;
  message: string;
  correlation_id?: string;
  current_revision?: number;
  diagnostics?: Diagnostic[];
  details?: Record<string, unknown>;
}

export interface ApiErrorInit {
  code: string;
  message: string;
  status: number;
  correlationId: string;
  diagnostics?: Diagnostic[];
  currentRevision?: number;
  cause?: unknown;
}

export class ApiError extends Error {
  readonly code: string;
  readonly status: number;
  readonly correlationId: string;
  readonly diagnostics: Diagnostic[];
  readonly currentRevision?: number;

  constructor(init: ApiErrorInit) {
    super(init.message);
    this.name = 'ApiError';
    this.code = init.code;
    this.status = init.status;
    this.correlationId = init.correlationId;
    this.diagnostics = init.diagnostics ?? [];
    if (init.currentRevision !== undefined) {
      this.currentRevision = init.currentRevision;
    }
    if (init.cause !== undefined) {
      this.cause = init.cause;
    }
  }
}

export type ApiMethod = 'GET' | 'POST' | 'PUT' | 'PATCH' | 'DELETE';

export interface ApiClientConfig {
  baseUrl: string;
  fetchImpl?: typeof fetch;
  defaultTimeoutMs?: number;
  getBearerToken?: () => string | null | undefined | Promise<string | null | undefined>;
  getApiKey?: () => string | null | undefined | Promise<string | null | undefined>;
  getActiveDepartmentId?: () => string | null | undefined | Promise<string | null | undefined>;
  generateCorrelationId?: () => string;
}

export type QueryValue = string | number | boolean | null | undefined;

export interface ApiRequestOptions {
  method?: ApiMethod;
  body?: unknown;
  query?: Record<string, QueryValue>;
  headers?: Record<string, string>;
  timeoutMs?: number;
  correlationId?: string;
  activeDepartmentId?: string | null;
  signal?: AbortSignal;
  skipAuth?: boolean;
}

export type ApiCallOptions = Omit<ApiRequestOptions, 'method' | 'body'>;

export interface ApiClient {
  readonly baseUrl: string;
  request<T>(path: string, options?: ApiRequestOptions): Promise<T>;
  get<T>(path: string, options?: ApiCallOptions): Promise<T>;
  post<T>(path: string, body?: unknown, options?: ApiCallOptions): Promise<T>;
  put<T>(path: string, body?: unknown, options?: ApiCallOptions): Promise<T>;
  patch<T>(path: string, body?: unknown, options?: ApiCallOptions): Promise<T>;
  delete<T>(path: string, options?: ApiCallOptions): Promise<T>;
}

function isRecord(value: unknown): value is Record<string, unknown> {
  return typeof value === 'object' && value !== null && !Array.isArray(value);
}

function findHeader(headers: Record<string, string>, name: string): string | undefined {
  const lower = name.toLowerCase();
  for (const [key, value] of Object.entries(headers)) {
    if (key.toLowerCase() === lower) {
      return value;
    }
  }
  return undefined;
}

function buildUrl(baseUrl: string, path: string, query?: Record<string, QueryValue>): string {
  if (!path.startsWith('/')) {
    throw new ApiError({
      code: 'INVALID_REQUEST',
      message: '请求路径必须以 / 开头',
      status: 0,
      correlationId: '',
    });
  }
  if (path.split('/').includes('..')) {
    throw new ApiError({
      code: 'INVALID_REQUEST',
      message: '请求路径不允许包含 .. 段',
      status: 0,
      correlationId: '',
    });
  }
  const base = baseUrl.replace(/\/+$/, '');
  let url = `${base}${path}`;
  if (query) {
    const pairs: string[] = [];
    for (const [key, value] of Object.entries(query)) {
      if (value === undefined || value === null) {
        continue;
      }
      pairs.push(`${encodeURIComponent(key)}=${encodeURIComponent(String(value))}`);
    }
    if (pairs.length > 0) {
      url += `${path.includes('?') ? '&' : '?'}${pairs.join('&')}`;
    }
  }
  return url;
}

function toDiagnostics(value: unknown): Diagnostic[] {
  if (!Array.isArray(value)) {
    return [];
  }
  const result: Diagnostic[] = [];
  for (const item of value) {
    if (!isRecord(item)) {
      continue;
    }
    const severity = item['severity'];
    const code = item['code'];
    const message = item['message'];
    if (
      (severity !== 'error' && severity !== 'warning' && severity !== 'info') ||
      typeof code !== 'string' ||
      typeof message !== 'string'
    ) {
      continue;
    }
    const diagnostic: Diagnostic = { severity, code, message };
    if (typeof item['path'] === 'string') {
      diagnostic.path = item['path'];
    }
    if (typeof item['source'] === 'string') {
      diagnostic.source = item['source'];
    }
    if (typeof item['related_ref'] === 'string') {
      diagnostic.related_ref = item['related_ref'];
    }
    result.push(diagnostic);
  }
  return result;
}

function parseEnvelope(text: string): {
  code?: string;
  message?: string;
  correlationId?: string;
  currentRevision?: number;
  diagnostics: Diagnostic[];
} | null {
  if (text.trim() === '') {
    return null;
  }
  let parsed: unknown;
  try {
    parsed = JSON.parse(text);
  } catch {
    return null;
  }
  if (!isRecord(parsed)) {
    return null;
  }
  const envelope: {
    code?: string;
    message?: string;
    correlationId?: string;
    currentRevision?: number;
    diagnostics: Diagnostic[];
  } = { diagnostics: toDiagnostics(parsed['diagnostics']) };
  if (typeof parsed['code'] === 'string') {
    envelope.code = parsed['code'];
  }
  if (typeof parsed['message'] === 'string') {
    envelope.message = parsed['message'];
  }
  if (typeof parsed['correlation_id'] === 'string') {
    envelope.correlationId = parsed['correlation_id'];
  }
  const topLevelRevision = parsed['current_revision'];
  const details = parsed['details'];
  const nestedRevision = isRecord(details) ? details['current_revision'] : undefined;
  const revision = typeof topLevelRevision === 'number' ? topLevelRevision : nestedRevision;
  if (typeof revision === 'number' && Number.isFinite(revision)) {
    envelope.currentRevision = revision;
  }
  return envelope;
}

export function createApiClient(config: ApiClientConfig): ApiClient {
  const baseUrl = config.baseUrl;
  const defaultTimeoutMs = config.defaultTimeoutMs ?? 30000;
  const makeCorrelationId = config.generateCorrelationId ?? generateCorrelationId;

  async function request<T>(path: string, options: ApiRequestOptions = {}): Promise<T> {
    const method = options.method ?? 'GET';
    const headers: Record<string, string> = { ...(options.headers ?? {}) };
    const url = buildUrl(baseUrl, path, options.query);

    const explicitCorrelation = options.correlationId ?? findHeader(headers, 'X-Correlation-Id');
    const correlationId = explicitCorrelation ?? makeCorrelationId();
    headers['X-Correlation-Id'] = correlationId;

    if (!findHeader(headers, 'Accept')) {
      headers['Accept'] = 'application/json';
    }

    if (!options.skipAuth) {
      const bearerToken = await config.getBearerToken?.();
      if (bearerToken) {
        headers['Authorization'] = `Bearer ${bearerToken}`;
      }
      const apiKey = await config.getApiKey?.();
      if (apiKey) {
        headers['X-Api-Key'] = apiKey;
      }
    }

    let departmentId: string | null | undefined = options.activeDepartmentId;
    if (departmentId === undefined) {
      departmentId = await config.getActiveDepartmentId?.();
    }
    if (departmentId) {
      headers['X-Active-Department-Id'] = departmentId;
    }

    let serializedBody: string | undefined;
    if (options.body !== undefined) {
      serializedBody = JSON.stringify(options.body);
      if (!findHeader(headers, 'Content-Type')) {
        headers['Content-Type'] = 'application/json';
      }
    }

    const timeoutMs = options.timeoutMs ?? defaultTimeoutMs;
    const controller = new AbortController();
    let timedOut = false;
    const timer = setTimeout(() => {
      timedOut = true;
      controller.abort();
    }, timeoutMs);
    const externalSignal = options.signal;
    const onExternalAbort = (): void => {
      controller.abort();
    };
    if (externalSignal) {
      if (externalSignal.aborted) {
        controller.abort();
      } else {
        externalSignal.addEventListener('abort', onExternalAbort, { once: true });
      }
    }

    const transportError = (error: unknown): ApiError => {
      if (timedOut) {
        return new ApiError({
          code: 'REQUEST_TIMEOUT',
          message: `请求超时（${timeoutMs}ms）`,
          status: 0,
          correlationId,
          cause: error,
        });
      }
      if (controller.signal.aborted || (error instanceof Error && error.name === 'AbortError')) {
        return new ApiError({
          code: 'REQUEST_ABORTED',
          message: '请求已取消',
          status: 0,
          correlationId,
          cause: error,
        });
      }
      return new ApiError({
        code: 'NETWORK_ERROR',
        message: '网络请求失败',
        status: 0,
        correlationId,
        cause: error,
      });
    };

    try {
      const fetchImpl = config.fetchImpl ?? globalThis.fetch;
      if (typeof fetchImpl !== 'function') {
        throw new ApiError({
          code: 'CLIENT_UNAVAILABLE',
          message: '当前环境不支持 fetch',
          status: 0,
          correlationId,
        });
      }

      let response: Response;
      try {
        response = await fetchImpl.call(globalThis, url, {
          method,
          headers,
          body: serializedBody,
          signal: controller.signal,
        });
      } catch (error) {
        throw transportError(error);
      }

      let rawText: string;
      try {
        rawText = await response.text();
      } catch (error) {
        throw transportError(error);
      }

      if (!response.ok) {
        const envelope = parseEnvelope(rawText);
        const responseCorrelation =
          envelope?.correlationId ?? response.headers.get('x-correlation-id') ?? correlationId;
        if (envelope?.code && envelope.message) {
          throw new ApiError({
            code: envelope.code,
            message: envelope.message,
            status: response.status,
            correlationId: responseCorrelation,
            diagnostics: envelope.diagnostics,
            currentRevision: envelope.currentRevision,
          });
        }
        throw new ApiError({
          code: `HTTP_${response.status}`,
          message: envelope?.message ?? `HTTP ${response.status} ${response.statusText}`.trim(),
          status: response.status,
          correlationId: responseCorrelation,
          diagnostics: envelope?.diagnostics ?? [],
          currentRevision: envelope?.currentRevision,
        });
      }

      if (response.status === 204 || rawText.trim() === '') {
        return undefined as T;
      }
      try {
        return JSON.parse(rawText) as T;
      } catch (error) {
        throw new ApiError({
          code: 'INVALID_RESPONSE',
          message: '服务端返回了非 JSON 响应',
          status: response.status,
          correlationId: response.headers.get('x-correlation-id') ?? correlationId,
          cause: error,
        });
      }
    } finally {
      clearTimeout(timer);
      if (externalSignal) {
        externalSignal.removeEventListener('abort', onExternalAbort);
      }
    }
  }

  return {
    baseUrl,
    request,
    get: <T>(path: string, options: ApiCallOptions = {}) => request<T>(path, { ...options, method: 'GET' }),
    post: <T>(path: string, body?: unknown, options: ApiCallOptions = {}) =>
      request<T>(path, { ...options, method: 'POST', body }),
    put: <T>(path: string, body?: unknown, options: ApiCallOptions = {}) =>
      request<T>(path, { ...options, method: 'PUT', body }),
    patch: <T>(path: string, body?: unknown, options: ApiCallOptions = {}) =>
      request<T>(path, { ...options, method: 'PATCH', body }),
    delete: <T>(path: string, options: ApiCallOptions = {}) => request<T>(path, { ...options, method: 'DELETE' }),
  };
}
