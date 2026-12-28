import { ApiError } from '../../shared/api-client';
import type { Diagnostic } from '../../shared/contracts';

export type DataErrorKind =
  | 'validation'
  | 'unauthorized'
  | 'forbidden'
  | 'not_found'
  | 'payload_too_large'
  | 'unprocessable'
  | 'timeout'
  | 'conflict'
  | 'precondition_required'
  | 'aborted'
  | 'network'
  | 'invalid_response'
  | 'unknown';

export interface DataAdapterErrorInit {
  kind: DataErrorKind;
  code: string;
  message: string;
  status?: number;
  correlationId?: string;
  diagnostics?: Diagnostic[];
  cause?: unknown;
}

export class DataAdapterError extends Error {
  readonly kind: DataErrorKind;
  readonly code: string;
  readonly status: number;
  readonly correlationId: string;
  readonly diagnostics: Diagnostic[];
  readonly retryable: boolean;

  constructor(init: DataAdapterErrorInit) {
    super(init.message);
    this.name = 'DataAdapterError';
    this.kind = init.kind;
    this.code = init.code;
    this.status = init.status ?? 0;
    this.correlationId = init.correlationId ?? '';
    this.diagnostics = init.diagnostics ?? [];
    this.retryable = isRetryableKind(init.kind);
    if (init.cause !== undefined) {
      this.cause = init.cause;
    }
  }
}

export function isRetryableKind(kind: DataErrorKind): boolean {
  return kind === 'timeout' || kind === 'network' || kind === 'unknown';
}

export function isDataAdapterError(error: unknown): error is DataAdapterError {
  return error instanceof DataAdapterError;
}

export function errorKindForStatus(status: number): DataErrorKind {
  switch (status) {
    case 400:
      return 'validation';
    case 401:
      return 'unauthorized';
    case 403:
      return 'forbidden';
    case 404:
      return 'not_found';
    case 409:
      return 'conflict';
    case 413:
      return 'payload_too_large';
    case 422:
      return 'unprocessable';
    case 428:
      return 'precondition_required';
    case 504:
      return 'timeout';
    default:
      return 'unknown';
  }
}

function kindForApiError(error: ApiError): DataErrorKind {
  switch (error.code) {
    case 'REQUEST_TIMEOUT':
      return 'timeout';
    case 'REQUEST_ABORTED':
      return 'aborted';
    case 'NETWORK_ERROR':
    case 'CLIENT_UNAVAILABLE':
      return 'network';
    case 'INVALID_RESPONSE':
      return 'invalid_response';
    case 'INVALID_REQUEST':
      return 'validation';
    case 'PRECONDITION_REQUIRED':
      return 'precondition_required';
    case 'RECORD_VERSION_CONFLICT':
      return 'conflict';
    case 'QUERY_TIMEOUT':
      return 'timeout';
    default:
      return errorKindForStatus(error.status);
  }
}

const FALLBACK_MESSAGES: Record<DataErrorKind, string> = {
  validation: '请求参数不合法',
  unauthorized: '未认证或认证已失效',
  forbidden: '无权访问该数据',
  not_found: '请求的数据不存在',
  payload_too_large: '请求体超出服务端限制',
  unprocessable: '服务端无法处理该请求',
  timeout: '请求超时，请稍后重试',
  conflict: '数据已被其他用户修改',
  precondition_required: '缺少版本前置条件（If-Match）',
  aborted: '请求已取消',
  network: '网络请求失败',
  invalid_response: '服务端返回了无法解析的数据',
  unknown: '请求失败',
};

export function mapApiError(error: unknown): DataAdapterError {
  if (error instanceof DataAdapterError) {
    return error;
  }
  if (error instanceof ApiError) {
    const kind = kindForApiError(error);
    return new DataAdapterError({
      kind,
      code: error.code,
      message: error.message || FALLBACK_MESSAGES[kind],
      status: error.status,
      correlationId: error.correlationId,
      diagnostics: error.diagnostics,
      cause: error,
    });
  }
  if (error instanceof Error && error.name === 'AbortError') {
    return new DataAdapterError({
      kind: 'aborted',
      code: 'REQUEST_ABORTED',
      message: FALLBACK_MESSAGES.aborted,
      cause: error,
    });
  }
  const message = error instanceof Error && error.message.length > 0 ? error.message : FALLBACK_MESSAGES.unknown;
  return new DataAdapterError({
    kind: 'unknown',
    code: 'UNKNOWN_ERROR',
    message,
    cause: error,
  });
}

export function createClientValidationError(
  code: string,
  message: string,
  diagnostics: Diagnostic[] = [],
): DataAdapterError {
  return new DataAdapterError({
    kind: 'validation',
    code,
    message,
    status: 0,
    diagnostics,
  });
}

export function createInvalidResponseError(message: string): DataAdapterError {
  return new DataAdapterError({
    kind: 'invalid_response',
    code: 'INVALID_RESPONSE',
    message,
    status: 0,
  });
}

export function createPreconditionRequiredError(message?: string): DataAdapterError {
  return new DataAdapterError({
    kind: 'precondition_required',
    code: 'PRECONDITION_REQUIRED',
    message: message ?? FALLBACK_MESSAGES.precondition_required,
    status: 428,
  });
}
