import type {
  BqmFieldPermissionProjection,
  BqmQueryRequest,
  BqmQueryResultPage,
  BqmQueryResultRow,
} from './bqm-types';
import type { BqmQueryAdapter, BqmCallOptions } from './bqm-query-adapter';
import type { BusinessRecordResult, RecordApiAdapter, RecordCallOptions } from './record-api-adapter';

export interface CreateRecordPayload {
  data: Record<string, unknown>;
  children?: Record<string, Array<Record<string, unknown>>>;
}

export interface ListRecord {
  id: string;
  version: number;
  data: Record<string, unknown>;
  relations?: Record<string, Record<string, unknown> | boolean | null>;
}

export interface ListPageResult {
  items: ListRecord[];
  page: number;
  page_size: number;
  total_count: number | null;
  next_cursor?: string;
  has_more: boolean;
  field_permissions?: Record<string, BqmFieldPermissionProjection>;
}

export interface ListDataSource {
  list(request: BqmQueryRequest, options?: BqmCallOptions): Promise<ListPageResult>;
}

/**
 * 表单数据源只负责读取已有记录。业务写入必须通过绑定的 Operation 执行。
 */
export interface FormDataSource {
  load?(entityCode: string, recordId: string, options?: RecordCallOptions): Promise<BusinessRecordResult>;
}

export function toListRecord(row: BqmQueryResultRow): ListRecord {
  const record: ListRecord = {
    id: row.id,
    version: row.version,
    data: row.data,
  };
  if (row.relations !== undefined) {
    record.relations = row.relations;
  }
  return record;
}

export function toListPageResult(page: BqmQueryResultPage): ListPageResult {
  const result: ListPageResult = {
    items: page.items.map(toListRecord),
    page: page.page,
    page_size: page.page_size,
    total_count: page.total_count,
    has_more: page.has_more,
  };
  if (page.next_cursor !== undefined) {
    result.next_cursor = page.next_cursor;
  }
  if (page.field_permissions !== undefined) {
    result.field_permissions = page.field_permissions;
  }
  return result;
}

/**
 * 通过 BQM Query Adapter 加载列表页的数据源实现。
 * 分页始终由服务端 page_size/page/cursor 完成，不在浏览器端截取全量数据。
 */
export class HttpListDataSource implements ListDataSource {
  private readonly adapter: BqmQueryAdapter;

  constructor(adapter: BqmQueryAdapter) {
    this.adapter = adapter;
  }

  async list(request: BqmQueryRequest, options: BqmCallOptions = {}): Promise<ListPageResult> {
    const page = await this.adapter.query(request, options);
    return toListPageResult(page);
  }
}

/**
 * 通过 RecordApiAdapter 读取表单记录。该数据源不暴露任何业务写入方法。
 */
export class RecordFormDataSource implements FormDataSource {
  private readonly adapter: RecordApiAdapter;

  constructor(adapter: RecordApiAdapter) {
    this.adapter = adapter;
  }

  load(entityCode: string, recordId: string, options: RecordCallOptions = {}): Promise<BusinessRecordResult> {
    return this.adapter.get(entityCode, recordId, options);
  }
}
