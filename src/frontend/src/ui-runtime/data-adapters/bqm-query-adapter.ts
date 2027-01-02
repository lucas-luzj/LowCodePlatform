import type { ApiClient } from '../../shared/api-client';
import type {
  BqmAggregateResult,
  BqmAggregateResultRow,
  BqmFieldPermissionProjection,
  BqmQueryRequest,
  BqmQueryResultPage,
  BqmQueryResultRow,
} from './bqm-types';
import {
  normalizeBqmPagination,
  validateBqmQueryRequest,
} from './bqm-types';
import { FIELD_ID_PATTERN, isPlainRecord } from './entity-types';
import {
  createClientValidationError,
  createInvalidResponseError,
  mapApiError,
} from './errors';

export interface BqmQueryAdapterOptions {
  client: ApiClient;
  applicationCode: string;
  defaultTimeoutMs?: number;
}

export interface BqmCallOptions {
  signal?: AbortSignal;
  timeoutMs?: number;
  correlationId?: string;
}

const APPLICATION_CODE_PATTERN = /^[A-Za-z0-9][A-Za-z0-9_.-]{0,149}$/;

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

function parseResultRow(raw: unknown, index: number): BqmQueryResultRow {
  if (!isPlainRecord(raw)) {
    throw createInvalidResponseError(`查询结果第 ${index} 行不是对象`);
  }
  const id = raw['id'];
  const version = raw['version'];
  const data = raw['data'];
  if (typeof id !== 'string' || id.length === 0) {
    throw createInvalidResponseError(`查询结果第 ${index} 行缺少 id`);
  }
  if (typeof version !== 'number' || !Number.isFinite(version)) {
    throw createInvalidResponseError(`查询结果第 ${index} 行缺少 version`);
  }
  if (!isPlainRecord(data)) {
    throw createInvalidResponseError(`查询结果第 ${index} 行缺少 data 对象`);
  }
  const row: BqmQueryResultRow = {
    id,
    version,
    data,
  };
  const relations = raw['relations'];
  if (relations !== undefined && relations !== null) {
    if (!isPlainRecord(relations)) {
      throw createInvalidResponseError(`查询结果第 ${index} 行 relations 必须为对象`);
    }
    const parsedRelations: Record<string, Record<string, unknown> | boolean | null> = {};
    for (const [alias, value] of Object.entries(relations)) {
      if (value === null || value === undefined) {
        parsedRelations[alias] = null;
      } else if (typeof value === 'boolean' || isPlainRecord(value)) {
        parsedRelations[alias] = value;
      } else {
        throw createInvalidResponseError(`查询结果第 ${index} 行 relations.${alias} 结构不合法`);
      }
    }
    row.relations = parsedRelations;
  }
  return row;
}

export function parseQueryResultPage(raw: unknown): BqmQueryResultPage {
  if (!isPlainRecord(raw)) {
    throw createInvalidResponseError('查询响应必须为对象');
  }
  const items = raw['items'];
  if (!Array.isArray(items)) {
    throw createInvalidResponseError('查询响应缺少 items 数组');
  }
  const pageValue = raw['page'];
  const pageSizeValue = raw['page_size'];
  const totalCountValue = raw['total_count'];
  const nextCursorValue = raw['next_cursor'];
  const hasMoreValue = raw['has_more'];
  if (typeof pageValue !== 'number' || !Number.isInteger(pageValue) || pageValue < 1) {
    throw createInvalidResponseError('查询响应 page 不合法');
  }
  if (typeof pageSizeValue !== 'number' || !Number.isInteger(pageSizeValue) || pageSizeValue < 1) {
    throw createInvalidResponseError('查询响应 page_size 不合法');
  }
  if (totalCountValue !== undefined && totalCountValue !== null) {
    if (typeof totalCountValue !== 'number' || !Number.isFinite(totalCountValue)) {
      throw createInvalidResponseError('查询响应 total_count 不合法');
    }
  }
  if (nextCursorValue !== undefined && nextCursorValue !== null && typeof nextCursorValue !== 'string') {
    throw createInvalidResponseError('查询响应 next_cursor 不合法');
  }
  if (hasMoreValue !== undefined && typeof hasMoreValue !== 'boolean') {
    throw createInvalidResponseError('查询响应 has_more 不合法');
  }
  const page: BqmQueryResultPage = {
    items: items.map((item, index) => parseResultRow(item, index)),
    page: pageValue,
    page_size: pageSizeValue,
    total_count: typeof totalCountValue === 'number' ? totalCountValue : null,
    has_more: typeof hasMoreValue === 'boolean' ? hasMoreValue : false,
    field_permissions: {},
  };
  if (typeof nextCursorValue === 'string' && nextCursorValue.length > 0) {
    page.next_cursor = nextCursorValue;
  }

  if (!Object.prototype.hasOwnProperty.call(raw, 'field_permissions')) {
    throw createInvalidResponseError('查询响应缺少 field_permissions 权限状态快照');
  }
  {
    const rawPermissions = raw['field_permissions'];
    if (!isPlainRecord(rawPermissions)) {
      throw createInvalidResponseError('查询响应 field_permissions 必须为对象');
    }
    const fieldPermissions: Record<string, BqmFieldPermissionProjection> = {};
    for (const [fieldId, value] of Object.entries(rawPermissions)) {
      if (!FIELD_ID_PATTERN.test(fieldId) || !isPlainRecord(value)) {
        throw createInvalidResponseError('查询响应 field_permissions 字段结构不合法');
      }
      const states = ['visible', 'masked', 'readonly', 'write_only', 'hidden'] as const;
      if (typeof value['state'] !== 'string' || !(states as readonly string[]).includes(value['state'])) {
        throw createInvalidResponseError(`查询响应 field_permissions.${fieldId}.state 不合法`);
      }
      const booleanKeys = ['can_filter', 'can_sort', 'can_aggregate', 'can_export', 'can_compute'] as const;
      if (booleanKeys.some((key) => typeof value[key] !== 'boolean')) {
        throw createInvalidResponseError(`查询响应 field_permissions.${fieldId} 缺少布尔能力项`);
      }
      fieldPermissions[fieldId] = {
        state: value['state'] as BqmFieldPermissionProjection['state'],
        can_filter: value['can_filter'] as boolean,
        can_sort: value['can_sort'] as boolean,
        can_aggregate: value['can_aggregate'] as boolean,
        can_export: value['can_export'] as boolean,
        can_compute: value['can_compute'] as boolean,
      };
    }
    page.field_permissions = fieldPermissions;
  }

  return page;
}

export function parseAggregateResult(raw: unknown): BqmAggregateResult {
  if (!isPlainRecord(raw)) {
    throw createInvalidResponseError('聚合查询响应必须为对象');
  }
  const rows = raw['rows'];
  if (!Array.isArray(rows)) {
    throw createInvalidResponseError('聚合查询响应缺少 rows 数组');
  }
  const totalGroups = raw['total_groups'];
  if (typeof totalGroups !== 'number' || !Number.isInteger(totalGroups) || totalGroups < 0) {
    throw createInvalidResponseError('聚合查询响应 total_groups 不合法');
  }
  const parsedRows: BqmAggregateResultRow[] = rows.map((row, index) => {
    if (!isPlainRecord(row)) {
      throw createInvalidResponseError(`聚合结果第 ${index} 行不是对象`);
    }
    const keys = row['keys'];
    const values = row['values'];
    if (!isPlainRecord(keys) || !isPlainRecord(values)) {
      throw createInvalidResponseError(`聚合结果第 ${index} 行缺少 keys/values`);
    }
    return { keys, values };
  });
  return { rows: parsedRows, total_groups: totalGroups };
}

function buildRequestPayload(request: BqmQueryRequest): BqmQueryRequest {
  const candidate: Record<string, unknown> = { ...request };
  candidate['pagination'] = normalizeBqmPagination(request.pagination);
  const diagnostics = validateBqmQueryRequest(candidate);
  if (diagnostics.some((item) => item.severity === 'error')) {
    throw createClientValidationError('BQM_REQUEST_INVALID', 'BQM 请求未通过客户端校验', diagnostics);
  }
  const payload: BqmQueryRequest = {
    source: { entity_id: request.source.entity_id },
    pagination: normalizeBqmPagination(request.pagination),
  };
  if (request.query_id !== undefined) {
    payload.query_id = request.query_id;
  }
  if (request.query_version !== undefined) {
    payload.query_version = request.query_version;
  }
  if (request.projection !== undefined) {
    payload.projection = request.projection.map((item) => ({ ...item }));
  }
  if (request.relationships !== undefined) {
    payload.relationships = request.relationships;
  }
  if (request.filter !== undefined) {
    payload.filter = request.filter;
  }
  if (request.group_by !== undefined) {
    payload.group_by = [...request.group_by];
  }
  if (request.aggregates !== undefined) {
    payload.aggregates = request.aggregates.map((item) => ({ ...item }));
  }
  if (request.sort !== undefined) {
    payload.sort = request.sort.map((item) => ({ ...item }));
  }
  return payload;
}

/**
 * BQM Query Adapter：只通过 shared/api-client 发送结构化 BQM 请求，
 * 不生成任何 SQL 文本，也不在浏览器端加载全量数据模拟分页。
 */
export class BqmQueryAdapter {
  private readonly client: ApiClient;
  private readonly queryPath: string;
  private readonly aggregatePath: string;
  private readonly defaultTimeoutMs: number | undefined;

  constructor(options: BqmQueryAdapterOptions) {
    if (!options || !options.client) {
      throw createClientValidationError('INVALID_CLIENT', 'BqmQueryAdapter 需要 ApiClient');
    }
    const encodedApp = assertApplicationCode(options.applicationCode);
    this.client = options.client;
    this.queryPath = `/api/v1/runtime/applications/${encodedApp}/query`;
    this.aggregatePath = `${this.queryPath}/aggregate`;
    this.defaultTimeoutMs = options.defaultTimeoutMs;
  }

  async query(request: BqmQueryRequest, options: BqmCallOptions = {}): Promise<BqmQueryResultPage> {
    const payload = buildRequestPayload(request);
    try {
      const raw = await this.client.post<unknown>(this.queryPath, payload, {
        signal: options.signal,
        timeoutMs: options.timeoutMs ?? this.defaultTimeoutMs,
        correlationId: options.correlationId,
      });
      return parseQueryResultPage(raw);
    } catch (error) {
      throw mapApiError(error);
    }
  }

  async aggregate(request: BqmQueryRequest, options: BqmCallOptions = {}): Promise<BqmAggregateResult> {
    const payload = buildRequestPayload(request);
    if ((payload.aggregates === undefined || payload.aggregates.length === 0) && (payload.group_by === undefined || payload.group_by.length === 0)) {
      throw createClientValidationError('BQM_AGGREGATE_INVALID', '聚合查询必须包含 aggregates 或 group_by');
    }
    try {
      const raw = await this.client.post<unknown>(this.aggregatePath, payload, {
        signal: options.signal,
        timeoutMs: options.timeoutMs ?? this.defaultTimeoutMs,
        correlationId: options.correlationId,
      });
      return parseAggregateResult(raw);
    } catch (error) {
      throw mapApiError(error);
    }
  }
}
