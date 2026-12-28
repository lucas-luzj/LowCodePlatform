import type { ApiClient } from '../../shared/api-client';
import { ApiError } from '../../shared/api-client';
import type {
  InteractionOutcomeStatus,
  OperationExecutionError,
  OperationExecutionOutcome,
  OperationFailureKind,
} from './types';
import { isPlainRecord } from './context';

const APPLICATION_CODE_PATTERN = /^[A-Za-z0-9][A-Za-z0-9_.-]{0,149}$/;
const OPERATION_ID_PATTERN = /^[a-z][a-z0-9_]{0,149}$/;
const EXECUTION_STATUSES: readonly InteractionOutcomeStatus[] = [
  'Succeeded',
  'Rejected',
  'Failed',
  'OutcomeUnknown',
  'InProgress',
];

const FALLBACK_MESSAGES: Record<OperationFailureKind, string> = {
  unauthorized: '登录状态已失效，请重新登录',
  forbidden: '无权执行该操作',
  not_found: '请求的操作或记录不存在',
  conflict: '数据已被修改或请求冲突，请刷新后重试',
  validation: '请求参数不合法',
  unprocessable: '服务端无法处理该请求',
  server: '服务端执行失败，请稍后重试',
  client: '请求不合法',
  timeout: '请求超时，执行结果待确认',
  network: '网络异常，执行结果待确认',
  aborted: '请求已取消，执行结果待确认',
  invalid_response: '服务端响应无法确认执行结果',
  unexpected: '执行结果待确认',
};

export interface OperationApiAdapterOptions {
  client: ApiClient;
  applicationCode: string;
  defaultTimeoutMs?: number;
  generateIdempotencyKey?: (seed: string) => string;
}

export interface OperationExecuteParams {
  operation_id: string;
  operation_version: number;
  input: Record<string, unknown>;
  target_record_id?: string;
  idempotency_key?: string;
  expected_version?: number;
  timeout_ms?: number;
  correlationId?: string;
  signal?: AbortSignal;
}

function isAllowedStatus(value: unknown): value is InteractionOutcomeStatus {
  return typeof value === 'string' && (EXECUTION_STATUSES as readonly string[]).includes(value);
}

export function stableStringify(value: unknown, depth = 0): string {
  if (depth > 16) {
    return '"__depth_limit__"';
  }
  if (value === null || value === undefined) {
    return 'null';
  }
  if (typeof value === 'string') {
    return JSON.stringify(value);
  }
  if (typeof value === 'number') {
    return Number.isFinite(value) ? JSON.stringify(value) : 'null';
  }
  if (typeof value === 'boolean') {
    return value ? 'true' : 'false';
  }
  if (Array.isArray(value)) {
    return `[${value.map((item) => stableStringify(item, depth + 1)).join(',')}]`;
  }
  if (isPlainRecord(value)) {
    const keys = Object.keys(value).sort();
    const entries: string[] = [];
    for (const key of keys) {
      const child = value[key];
      if (child === undefined) {
        continue;
      }
      entries.push(`${JSON.stringify(key)}:${stableStringify(child, depth + 1)}`);
    }
    return `{${entries.join(',')}}`;
  }
  return '"__unsupported__"';
}

function fnv1a(input: string, seed: number): number {
  let hash = seed >>> 0;
  for (let index = 0; index < input.length; index += 1) {
    hash ^= input.charCodeAt(index);
    hash = Math.imul(hash, 0x01000193) >>> 0;
  }
  return hash >>> 0;
}

export function deriveIdempotencyKey(seed: string): string {
  const first = fnv1a(seed, 0x811c9dc5).toString(16).padStart(8, '0');
  const second = fnv1a(`#${seed.length}#${seed}`, 0x9e3779b9).toString(16).padStart(8, '0');
  return `f9-itx-${first}${second}`;
}

export function formatIfMatch(version: number): string {
  return `"${version}"`;
}

function failureKindForStatus(status: number): OperationFailureKind {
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
    case 422:
      return 'unprocessable';
    case 500:
      return 'server';
    default:
      return status >= 400 && status < 500 ? 'client' : 'server';
  }
}

function parseErrorObject(raw: unknown): OperationExecutionError | undefined {
  if (!isPlainRecord(raw)) {
    return undefined;
  }
  const code = typeof raw['code'] === 'string' && raw['code'].length > 0 ? raw['code'] : 'OPERATION_FAILED';
  const message = typeof raw['message'] === 'string' && raw['message'].length > 0 ? raw['message'] : '操作执行失败';
  const error: OperationExecutionError = { code, message };
  if (raw['details'] !== undefined) {
    error.details = raw['details'];
  }
  return error;
}

function parseExecutionBody(
  raw: unknown,
  params: OperationExecuteParams,
  idempotencyKey: string,
): OperationExecutionOutcome | null {
  if (!isPlainRecord(raw)) {
    return null;
  }
  const status = raw['status'];
  if (!isAllowedStatus(status)) {
    return null;
  }
  const outcome: OperationExecutionOutcome = {
    status,
    operation_id: typeof raw['operation_id'] === 'string' ? raw['operation_id'] : params.operation_id,
    operation_version:
      typeof raw['operation_version'] === 'number' && Number.isInteger(raw['operation_version'])
        ? raw['operation_version']
        : params.operation_version,
    correlation_id: typeof raw['correlation_id'] === 'string' ? raw['correlation_id'] : '',
    idempotency_key: idempotencyKey,
    idempotency_replayed: raw['idempotency_replayed'] === true,
  };
  if (typeof raw['execution_id'] === 'string') {
    outcome.execution_id = raw['execution_id'];
  }
  if (raw['output'] !== undefined && raw['output'] !== null) {
    outcome.output = raw['output'];
  }
  const error = parseErrorObject(raw['error']);
  if (error) {
    outcome.error = error;
  }
  if (typeof raw['audit_id'] === 'string') {
    outcome.audit_id = raw['audit_id'];
  }
  if (Array.isArray(raw['events'])) {
    outcome.events = raw['events'];
  }
  if (typeof raw['completed_at'] === 'string') {
    outcome.completed_at = raw['completed_at'];
  }
  return outcome;
}

function outcomeUnknown(
  params: OperationExecuteParams,
  idempotencyKey: string,
  kind: OperationFailureKind,
  code: string,
  message: string,
  correlationId: string,
  extra: Partial<OperationExecutionOutcome> = {},
): OperationExecutionOutcome {
  const outcome: OperationExecutionOutcome = {
    status: 'OutcomeUnknown',
    operation_id: params.operation_id,
    operation_version: params.operation_version,
    correlation_id: correlationId,
    idempotency_key: idempotencyKey,
    failure_kind: kind,
    reason: code,
    error: { code, message: message || FALLBACK_MESSAGES[kind] },
  };
  return { ...outcome, ...extra };
}

function failedOutcome(
  params: OperationExecuteParams,
  idempotencyKey: string,
  kind: OperationFailureKind,
  code: string,
  message: string,
  correlationId: string,
  httpStatus?: number,
): OperationExecutionOutcome {
  const outcome: OperationExecutionOutcome = {
    status: 'Failed',
    operation_id: params.operation_id,
    operation_version: params.operation_version,
    correlation_id: correlationId,
    idempotency_key: idempotencyKey,
    failure_kind: kind,
    error: { code, message: message || FALLBACK_MESSAGES[kind] },
  };
  if (httpStatus !== undefined) {
    outcome.http_status = httpStatus;
  }
  return outcome;
}

export class OperationApiAdapter {
  private readonly client: ApiClient;
  private readonly applicationCode: string;
  private readonly defaultTimeoutMs: number;
  private readonly generateKey: (seed: string) => string;

  constructor(options: OperationApiAdapterOptions) {
    this.client = options.client;
    this.applicationCode = options.applicationCode;
    this.defaultTimeoutMs = options.defaultTimeoutMs ?? 30000;
    this.generateKey = options.generateIdempotencyKey ?? deriveIdempotencyKey;
  }

  buildIdempotencyKey(seed: string): string {
    return this.generateKey(seed);
  }

  buildAutoIdempotencyKey(params: OperationExecuteParams): string {
    const seed = stableStringify({
      operation_id: params.operation_id,
      operation_version: params.operation_version,
      input: params.input,
      target_record_id: params.target_record_id ?? null,
      expected_version: params.expected_version ?? null,
    });
    return this.buildIdempotencyKey(seed);
  }

  private validate(params: OperationExecuteParams): OperationExecutionOutcome | null {
    const key = params.idempotency_key ?? '';
    if (
      typeof this.applicationCode !== 'string' ||
      !APPLICATION_CODE_PATTERN.test(this.applicationCode) ||
      this.applicationCode.includes('..')
    ) {
      return failedOutcome(params, key, 'client', 'INVALID_APPLICATION_CODE', 'applicationCode 格式不合法', '');
    }
    if (typeof params.operation_id !== 'string' || !OPERATION_ID_PATTERN.test(params.operation_id)) {
      return failedOutcome(params, key, 'client', 'INVALID_OPERATION_ID', 'operation_id 格式不合法', '');
    }
    if (
      typeof params.operation_version !== 'number' ||
      !Number.isInteger(params.operation_version) ||
      params.operation_version < 1
    ) {
      return failedOutcome(params, key, 'client', 'INVALID_OPERATION_VERSION', 'operation_version 必须为正整数', '');
    }
    if (!isPlainRecord(params.input)) {
      return failedOutcome(params, key, 'client', 'INVALID_OPERATION_INPUT', 'operation input 必须为对象', '');
    }
    if (
      params.expected_version !== undefined &&
      (typeof params.expected_version !== 'number' ||
        !Number.isInteger(params.expected_version) ||
        params.expected_version < 1)
    ) {
      return failedOutcome(params, key, 'client', 'INVALID_EXPECTED_VERSION', 'expected_version 必须为正整数', '');
    }
    if (
      params.idempotency_key !== undefined &&
      (typeof params.idempotency_key !== 'string' ||
        params.idempotency_key.length === 0 ||
        params.idempotency_key.length > 200)
    ) {
      return failedOutcome(params, key, 'client', 'INVALID_IDEMPOTENCY_KEY', 'idempotency_key 不合法', '');
    }
    return null;
  }

  /**
   * 调用 B 阶段正式 Operation API。不提供任何 A2 CRUD 写入路径，也不自动重试。
   * 超时、网络错误、响应无法确认统一映射为 OutcomeUnknown。
   */
  async execute(params: OperationExecuteParams): Promise<OperationExecutionOutcome> {
    const validationFailure = this.validate(params);
    if (validationFailure) {
      return validationFailure;
    }
    const idempotencyKey =
      params.idempotency_key && params.idempotency_key.length > 0
        ? params.idempotency_key
        : this.buildAutoIdempotencyKey(params);

    const path =
      `/api/v1/runtime/applications/${encodeURIComponent(this.applicationCode)}` +
      `/operations/${encodeURIComponent(params.operation_id)}/execute`;

    const body: Record<string, unknown> = {
      operation_version: params.operation_version,
      input: params.input,
      idempotency_key: idempotencyKey,
    };
    if (params.target_record_id !== undefined) {
      body['target_record_id'] = params.target_record_id;
    }
    if (params.expected_version !== undefined) {
      body['expected_version'] = params.expected_version;
    }

    const headers: Record<string, string> = {};
    if (params.expected_version !== undefined) {
      headers['If-Match'] = formatIfMatch(params.expected_version);
    }

    const timeoutMs = params.timeout_ms ?? this.defaultTimeoutMs;

    try {
      const raw = await this.client.post<unknown>(path, body, {
        headers,
        timeoutMs,
        correlationId: params.correlationId,
        signal: params.signal,
      });
      const parsed = parseExecutionBody(raw, params, idempotencyKey);
      if (!parsed) {
        return outcomeUnknown(
          params,
          idempotencyKey,
          'invalid_response',
          'INVALID_RESPONSE',
          FALLBACK_MESSAGES.invalid_response,
          '',
          { http_status: 200 },
        );
      }
      return parsed;
    } catch (error) {
      if (error instanceof ApiError) {
        if (
          error.code === 'REQUEST_TIMEOUT' ||
          error.code === 'REQUEST_ABORTED' ||
          error.code === 'NETWORK_ERROR' ||
          error.code === 'CLIENT_UNAVAILABLE' ||
          error.code === 'INVALID_RESPONSE'
        ) {
          let kind: OperationFailureKind = 'network';
          if (error.code === 'REQUEST_TIMEOUT') kind = 'timeout';
          else if (error.code === 'REQUEST_ABORTED') kind = 'aborted';
          else if (error.code === 'INVALID_RESPONSE') kind = 'invalid_response';
          return outcomeUnknown(
            params,
            idempotencyKey,
            kind,
            error.code,
            error.message || FALLBACK_MESSAGES[kind],
            error.correlationId,
          );
        }
        if (error.status === 502 || error.status === 503 || error.status === 504) {
          return outcomeUnknown(
            params,
            idempotencyKey,
            error.status === 504 ? 'timeout' : 'server',
            error.code,
            error.message || FALLBACK_MESSAGES.server,
            error.correlationId,
            { http_status: error.status },
          );
        }
        const kind = failureKindForStatus(error.status);
        return failedOutcome(
          params,
          idempotencyKey,
          kind,
          error.code,
          error.message || FALLBACK_MESSAGES[kind],
          error.correlationId,
          error.status,
        );
      }
      const message = error instanceof Error && error.message.length > 0 ? error.message : FALLBACK_MESSAGES.unexpected;
      return outcomeUnknown(params, idempotencyKey, 'unexpected', 'UNEXPECTED_ERROR', message, '');
    }
  }
}

export function createOperationApiAdapter(options: OperationApiAdapterOptions): OperationApiAdapter {
  return new OperationApiAdapter(options);
}
