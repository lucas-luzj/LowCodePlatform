import type { DataBinding } from '../../shared/contracts';

/**
 * C2 数据适配器入口：仅允许 BQM query 与只读资源两类数据源，
 * 适配器不拼接 SQL，也不访问数据库。
 */
export interface DataAdapter {
  readonly kind: DataBinding['source']['type'];
  load(binding: DataBinding, resolvedParameters: Record<string, unknown>): Promise<unknown>;
}

export * from './entity-types';
export * from './bqm-types';
export * from './errors';
export * from './bqm-query-adapter';
export * from './record-types';
export * from './record-api-adapter';
export * from './data-sources';
export * from './state';
export * from './format';
export * from './state-components';
