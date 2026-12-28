import type { ApiClient } from '../../shared/api-client';
import type { RecordSystemMetadata } from './record-types';
import type { CreateRecordPayload } from './data-sources';
import { isPlainRecord } from './entity-types';
import {
  createClientValidationError,
  createInvalidResponseError,
  createPreconditionRequiredError,
  mapApiError,
} from './errors';

export interface RecordApiAdapterOptions {
  client: ApiClient;
  applicationCode: string;
  defaultTimeoutMs?: number;
}

export interface RecordCallOptions {
  signal?: AbortSignal;
  timeoutMs?: number;
  correlationId?: string;
}

export interface RecordWriteOptions extends RecordCallOptions {
  expectedVersion?: number | string | null;
}

export interface BusinessRecordResult {
  id: string;
  application_id: string;
  entity_id: string;
  entity_code: string;
  version: number;
  data: Record<string, unknown>;
  system: RecordSystemMetadata;
  children?: Record<string, BusinessRecordResult[]>;
}

const APPLICATION_CODE_PATTERN = /^[A-Za-z0-9][A-Za-z0-9_.-]{0,149}$/;
const ENTITY_CODE_PATTERN = /^[A-Za-z][A-Za-z0-9_]{0,149}$/;
const RECORD_ID_PATTERN = /^[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}$/;

export function formatEtag(version: number | string): string {
  const cleaned = String(version).trim().replace(/^W\//i, '').replace(/^"|"$/g, '');
  return `"${cleaned}"`;
}

export function parseVersionFromEtag(etag: string | null | undefined): number | null {
  if (typeof etag !== 'string') {
    return null;
  }
  let value = etag.trim();
  if (value.toLowerCase().startsWith('w/')) {
    value = value.slice(2).trim();
  }
  if (value.startsWith('"') && value.endsWith('"')) {
    value = value.slice(1, -1).trim();
  }
  if (!/^\d+$/.test(value)) {
    return null;
  }
  const parsed = Number.parseInt(value, 10);
  return Number.isInteger(parsed) && parsed >= 1 ? parsed : null;
}

function assertApplicationCode(applicationCode: string): string {
  if (
    typeof applicationCode !== 'string' ||
    !APPLICATION_CODE_PATTERN.test(applicationCode) ||
    applicationCode.includes('..')
  ) {
    throw createClientValidationError('INVALID_APPLICATION_CODE', 'applicationCode 格式不合法');
  }
  return encodeURIComponent(applicationCode);
}

function assertEntityCode(entityCode: string): string {
  if (typeof entityCode !== 'string' || !ENTITY_CODE_PATTERN.test(entityCode)) {
    throw createClientValidationError('INVALID_ENTITY_CODE', 'entityCode 格式不合法');
  }
  return encodeURIComponent(entityCode);
}

function assertRecordId(recordId: string): string {
  if (typeof recordId !== 'string' || !RECORD_ID_PATTERN.test(recordId)) {
    throw createClientValidationError('INVALID_RECORD_ID', 'recordId 必须为合法 UUID');
  }
  return encodeURIComponent(recordId);
}

function requireExpectedVersion(expectedVersion: number | string | null | undefined): number {
  if (expectedVersion === undefined || expectedVersion === null || expectedVersion === '') {
    throw createPreconditionRequiredError('缺少 expected_version/If-Match，按 A-2 契约拒绝覆盖');
  }
  const parsed = typeof expectedVersion === 'number' ? expectedVersion : Number.parseInt(String(expectedVersion), 10);
  if (!Number.isInteger(parsed) || parsed < 1) {
    throw createPreconditionRequiredError('expected_version/If-Match 必须为正整数版本');
  }
  return parsed;
}

function parseRecordResult(raw: unknown, label: string): BusinessRecordResult {
  if (!isPlainRecord(raw)) {
    throw createInvalidResponseError(`${label}响应必须为对象`);
  }
  const id = raw['id'];
  const version = raw['version'];
  const data = raw['data'];
  if (typeof id !== 'string' || id.length === 0) {
    throw createInvalidResponseError(`${label}响应缺少 id`);
  }
  if (typeof version !== 'number' || !Number.isFinite(version)) {
    throw createInvalidResponseError(`${label}响应缺少 version`);
  }
  if (!isPlainRecord(data)) {
    throw createInvalidResponseError(`${label}响应缺少 data 对象`);
  }
  const systemRaw = raw['system'];
  const system: RecordSystemMetadata = isPlainRecord(systemRaw)
    ? {
        owner_department_id: typeof systemRaw['owner_department_id'] === 'string' ? systemRaw['owner_department_id'] : undefined,
        owner_user_id: typeof systemRaw['owner_user_id'] === 'string' ? systemRaw['owner_user_id'] : undefined,
        created_by: typeof systemRaw['created_by'] === 'string' ? systemRaw['created_by'] : '',
        created_at: typeof systemRaw['created_at'] === 'string' ? systemRaw['created_at'] : '',
        modified_by: typeof systemRaw['modified_by'] === 'string' ? systemRaw['modified_by'] : '',
        modified_at: typeof systemRaw['modified_at'] === 'string' ? systemRaw['modified_at'] : '',
        definition_version: typeof systemRaw['definition_version'] === 'number' ? systemRaw['definition_version'] : 0,
        mapping_version: typeof systemRaw['mapping_version'] === 'number' ? systemRaw['mapping_version'] : 0,
      }
    : {
        created_by: '',
        created_at: '',
        modified_by: '',
        modified_at: '',
        definition_version: 0,
        mapping_version: 0,
      };
  const result: BusinessRecordResult = {
    id,
    application_id: typeof raw['application_id'] === 'string' ? raw['application_id'] : '',
    entity_id: typeof raw['entity_id'] === 'string' ? raw['entity_id'] : '',
    entity_code: typeof raw['entity_code'] === 'string' ? raw['entity_code'] : '',
    version,
    data,
    system,
  };
  const childrenRaw = raw['children'];
  if (childrenRaw !== undefined && childrenRaw !== null) {
    if (!isPlainRecord(childrenRaw)) {
      throw createInvalidResponseError(`${label}响应 children 必须为对象`);
    }
    const children: Record<string, BusinessRecordResult[]> = {};
    for (const [relationshipCode, list] of Object.entries(childrenRaw)) {
      if (!Array.isArray(list)) {
        throw createInvalidResponseError(`${label}响应 children.${relationshipCode} 必须为数组`);
      }
      children[relationshipCode] = list.map((item) => parseRecordResult(item, label));
    }
    result.children = children;
  }
  return result;
}

/**
 * 运行时记录 API 适配器：调用 A-2 的 records POST/GET/PATCH/DELETE，
 * 使用 If-Match 携带版本前置条件，映射 409/428/422 为类型化错误。
 */
export class RecordApiAdapter {
  private readonly client: ApiClient;
  private readonly basePath: string;
  private readonly defaultTimeoutMs: number | undefined;

  constructor(options: RecordApiAdapterOptions) {
    if (!options || !options.client) {
      throw createClientValidationError('INVALID_CLIENT', 'RecordApiAdapter 需要 ApiClient');
    }
    const encodedApp = assertApplicationCode(options.applicationCode);
    this.client = options.client;
    this.basePath = `/api/v1/runtime/applications/${encodedApp}/entities`;
    this.defaultTimeoutMs = options.defaultTimeoutMs;
  }

  private collectionPath(entityCode: string): string {
    return `${this.basePath}/${assertEntityCode(entityCode)}/records`;
  }

  private itemPath(entityCode: string, recordId: string): string {
    return `${this.collectionPath(entityCode)}/${assertRecordId(recordId)}`;
  }

  async create(
    entityCode: string,
    payload: CreateRecordPayload,
    options: RecordCallOptions = {},
  ): Promise<BusinessRecordResult> {
    if (!isPlainRecord(payload) || !isPlainRecord(payload.data)) {
      throw createClientValidationError('INVALID_RECORD_PAYLOAD', '创建记录必须提供 data 对象');
    }
    const body: Record<string, unknown> = { data: payload.data };
    if (payload.children !== undefined) {
      if (!isPlainRecord(payload.children)) {
        throw createClientValidationError('INVALID_RECORD_PAYLOAD', 'children 必须为按关系编码分组的对象');
      }
      for (const [relationshipCode, rows] of Object.entries(payload.children)) {
        if (!Array.isArray(rows) || rows.some((row) => !isPlainRecord(row))) {
          throw createClientValidationError('INVALID_RECORD_PAYLOAD', `children.${relationshipCode} 必须为对象数组`);
        }
      }
      body['children'] = payload.children;
    }
    try {
      const raw = await this.client.post<unknown>(this.collectionPath(entityCode), body, {
        signal: options.signal,
        timeoutMs: options.timeoutMs ?? this.defaultTimeoutMs,
        correlationId: options.correlationId,
      });
      return parseRecordResult(raw, '创建记录');
    } catch (error) {
      throw mapApiError(error);
    }
  }

  async get(entityCode: string, recordId: string, options: RecordCallOptions = {}): Promise<BusinessRecordResult> {
    try {
      const raw = await this.client.get<unknown>(this.itemPath(entityCode, recordId), {
        signal: options.signal,
        timeoutMs: options.timeoutMs ?? this.defaultTimeoutMs,
        correlationId: options.correlationId,
      });
      return parseRecordResult(raw, '读取记录');
    } catch (error) {
      throw mapApiError(error);
    }
  }

  async update(
    entityCode: string,
    recordId: string,
    data: Record<string, unknown>,
    options: RecordWriteOptions = {},
  ): Promise<BusinessRecordResult> {
    const expectedVersion = requireExpectedVersion(options.expectedVersion);
    if (!isPlainRecord(data)) {
      throw createClientValidationError('INVALID_RECORD_PAYLOAD', '更新记录必须提供 data 对象');
    }
    try {
      const raw = await this.client.patch<unknown>(
        this.itemPath(entityCode, recordId),
        { data },
        {
          signal: options.signal,
          timeoutMs: options.timeoutMs ?? this.defaultTimeoutMs,
          correlationId: options.correlationId,
          headers: { 'If-Match': formatEtag(expectedVersion) },
        },
      );
      return parseRecordResult(raw, '更新记录');
    } catch (error) {
      throw mapApiError(error);
    }
  }

  async delete(entityCode: string, recordId: string, options: RecordWriteOptions = {}): Promise<void> {
    const expectedVersion = requireExpectedVersion(options.expectedVersion);
    try {
      await this.client.delete<unknown>(this.itemPath(entityCode, recordId), {
        signal: options.signal,
        timeoutMs: options.timeoutMs ?? this.defaultTimeoutMs,
        correlationId: options.correlationId,
        headers: { 'If-Match': formatEtag(expectedVersion) },
      });
    } catch (error) {
      throw mapApiError(error);
    }
  }
}
