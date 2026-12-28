import type { BqmQueryRequest, BqmQueryResultPage, BqmQueryResultRow } from './bqm-types';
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
}

export interface ListDataSource {
  list(request: BqmQueryRequest, options?: BqmCallOptions): Promise<ListPageResult>;
}

export interface FormDataSource {
  load?(entityCode: string, recordId: string, options?: RecordCallOptions): Promise<BusinessRecordResult>;
  create?(entityCode: string, payload: CreateRecordPayload, options?: RecordCallOptions): Promise<BusinessRecordResult>;
  update?(
    entityCode: string,
    recordId: string,
    data: Record<string, unknown>,
    expectedVersion: number,
    options?: RecordCallOptions,
  ): Promise<BusinessRecordResult>;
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
 * 通过 RecordApiAdapter 实现表单记录读写的数据源。
 */
export class RecordFormDataSource implements FormDataSource {
  private readonly adapter: RecordApiAdapter;

  constructor(adapter: RecordApiAdapter) {
    this.adapter = adapter;
  }

  load(entityCode: string, recordId: string, options: RecordCallOptions = {}): Promise<BusinessRecordResult> {
    return this.adapter.get(entityCode, recordId, options);
  }

  create(entityCode: string, payload: CreateRecordPayload, options: RecordCallOptions = {}): Promise<BusinessRecordResult> {
    return this.adapter.create(entityCode, payload, options);
  }

  update(
    entityCode: string,
    recordId: string,
    data: Record<string, unknown>,
    expectedVersion: number,
    options: RecordCallOptions = {},
  ): Promise<BusinessRecordResult> {
    return this.adapter.update(entityCode, recordId, data, { ...options, expectedVersion });
  }
}
