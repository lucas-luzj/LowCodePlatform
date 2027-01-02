/**
 * BQM Query Contract 1.0.0 的 TypeScript 类型与纯结构校验。
 * 与 definitions/schemas/query/bqm-query.schema.json 及
 * Query.Contracts/QueryModels.cs 保持一致；不包含任何 SQL 文本。
 */
import type { Diagnostic } from '../../shared/contracts';
import {
  ALIAS_PATTERN,
  ENTITY_ID_PATTERN,
  FIELD_ID_PATTERN,
  isPlainRecord,
} from './entity-types';

export const BQM_FILTER_OPERATORS = [
  'eq',
  'ne',
  'gt',
  'gte',
  'lt',
  'lte',
  'contains',
  'starts_with',
  'in',
  'not_in',
  'is_null',
  'is_not_null',
  'between',
] as const;

export type BqmFilterOperator = (typeof BQM_FILTER_OPERATORS)[number];

export const BQM_GROUP_OPERATORS = ['and', 'or', 'not'] as const;

export type BqmGroupOperator = (typeof BQM_GROUP_OPERATORS)[number];

export const BQM_AGGREGATE_FUNCTIONS = ['count', 'sum', 'avg', 'min', 'max'] as const;

export type BqmAggregateFunction = (typeof BQM_AGGREGATE_FUNCTIONS)[number];

export const BQM_MAX_PAGE_SIZE = 200;
export const BQM_DEFAULT_PAGE_SIZE = 20;
export const BQM_MAX_PROJECTION_FIELDS = 50;
export const BQM_MAX_SORT_FIELDS = 5;
export const BQM_MAX_RELATIONSHIPS = 10;
export const BQM_MAX_FILTER_CONDITIONS = 50;
export const BQM_MAX_FILTER_DEPTH = 5;
export const BQM_MAX_IN_LIST_ITEMS = 200;

export interface BqmSource {
  entity_id: string;
}

export interface BqmProjectionItem {
  field_id: string;
  alias?: string;
}

export interface BqmFilterCondition {
  field_id: string;
  operator: BqmFilterOperator;
  value?: unknown;
  values?: unknown[];
}

export interface BqmFilterGroup {
  operator: BqmGroupOperator;
  conditions: BqmFilterNode[];
}

export type BqmFilterNode = BqmFilterCondition | BqmFilterGroup;

export interface BqmSortSpec {
  field_id: string;
  direction: 'asc' | 'desc';
}

export interface BqmPagination {
  mode?: 'offset' | 'cursor';
  page?: number;
  page_size?: number;
  cursor?: string | null;
}

export interface BqmRelationshipSpec {
  relationship_id: string;
  alias: string;
  mode?: 'project' | 'exists';
  projection?: BqmProjectionItem[];
  filter?: BqmFilterNode;
  relationships?: BqmRelationshipSpec[];
}

export interface BqmAggregateSpec {
  function: BqmAggregateFunction;
  field_id?: string;
  alias: string;
}

export interface BqmQueryRequest {
  query_id?: string;
  query_version?: number;
  source: BqmSource;
  projection?: BqmProjectionItem[];
  relationships?: BqmRelationshipSpec[];
  filter?: BqmFilterNode;
  group_by?: string[];
  aggregates?: BqmAggregateSpec[];
  sort?: BqmSortSpec[];
  pagination?: BqmPagination;
}

export interface BqmQueryResultRow {
  id: string;
  version: number;
  data: Record<string, unknown>;
  relations?: Record<string, Record<string, unknown> | boolean | null>;
}

export type BqmFieldPermissionState = 'visible' | 'masked' | 'readonly' | 'write_only' | 'hidden';

export interface BqmFieldPermissionProjection {
  state: BqmFieldPermissionState;
  can_filter: boolean;
  can_sort: boolean;
  can_aggregate: boolean;
  can_export: boolean;
  can_compute: boolean;
}

export interface BqmQueryResultPage {
  items: BqmQueryResultRow[];
  page: number;
  page_size: number;
  total_count: number | null;
  next_cursor?: string;
  has_more: boolean;
  field_permissions?: Record<string, BqmFieldPermissionProjection>;
}

export interface BqmAggregateResultRow {
  keys: Record<string, unknown>;
  values: Record<string, unknown>;
}

export interface BqmAggregateResult {
  rows: BqmAggregateResultRow[];
  total_groups: number;
}

export function isBqmFilterOperator(value: unknown): value is BqmFilterOperator {
  return typeof value === 'string' && (BQM_FILTER_OPERATORS as readonly string[]).includes(value);
}

export function isBqmGroupOperator(value: unknown): value is BqmGroupOperator {
  return typeof value === 'string' && (BQM_GROUP_OPERATORS as readonly string[]).includes(value);
}

export function isBqmAggregateFunction(value: unknown): value is BqmAggregateFunction {
  return typeof value === 'string' && (BQM_AGGREGATE_FUNCTIONS as readonly string[]).includes(value);
}

export function isBqmFilterGroup(node: BqmFilterNode): node is BqmFilterGroup {
  return isBqmGroupOperator(node.operator);
}

export function isBqmFilterCondition(node: BqmFilterNode): node is BqmFilterCondition {
  return isBqmFilterOperator(node.operator);
}

interface ValidationContext {
  diagnostics: Diagnostic[];
}

function pushError(ctx: ValidationContext, code: string, message: string, path: string): void {
  ctx.diagnostics.push({ severity: 'error', code, message, path, source: 'bqm-query' });
}

function isPositiveInteger(value: unknown): value is number {
  return typeof value === 'number' && Number.isInteger(value) && value >= 1;
}

function checkAllowedKeys(
  ctx: ValidationContext,
  raw: Record<string, unknown>,
  allowed: readonly string[],
  path: string,
): void {
  for (const key of Object.keys(raw)) {
    if (!allowed.includes(key)) {
      pushError(ctx, 'BQM_UNKNOWN_FIELD', `不允许的 BQM 字段 ${key}`, `${path}/${key}`);
    }
  }
}

function validateProjection(
  ctx: ValidationContext,
  raw: unknown,
  path: string,
  maxItems: number,
): void {
  if (raw === undefined) {
    return;
  }
  if (!Array.isArray(raw)) {
    pushError(ctx, 'BQM_INVALID_TYPE', 'projection 必须为数组', path);
    return;
  }
  if (raw.length > maxItems) {
    pushError(ctx, 'BQM_BUDGET_EXCEEDED', `projection 不能超过 ${maxItems} 项`, path);
  }
  for (const [index, item] of raw.entries()) {
    const itemPath = `${path}/${index}`;
    if (!isPlainRecord(item)) {
      pushError(ctx, 'BQM_INVALID_TYPE', 'projection 项必须为对象', itemPath);
      continue;
    }
    checkAllowedKeys(ctx, item, ['field_id', 'alias'], itemPath);
    if (typeof item['field_id'] !== 'string' || !FIELD_ID_PATTERN.test(item['field_id'])) {
      pushError(ctx, 'BQM_INVALID_FIELD', 'projection.field_id 格式不合法', `${itemPath}/field_id`);
    }
    if (item['alias'] !== undefined && (typeof item['alias'] !== 'string' || !ALIAS_PATTERN.test(item['alias']))) {
      pushError(ctx, 'BQM_INVALID_FIELD', 'projection.alias 格式不合法', `${itemPath}/alias`);
    }
  }
}

function validateFilterNode(ctx: ValidationContext, raw: unknown, path: string, depth: number, counter: { count: number }): void {
  if (depth > BQM_MAX_FILTER_DEPTH) {
    pushError(ctx, 'BQM_BUDGET_EXCEEDED', `filter 嵌套深度超过 ${BQM_MAX_FILTER_DEPTH}`, path);
    return;
  }
  if (!isPlainRecord(raw)) {
    pushError(ctx, 'BQM_INVALID_TYPE', 'filter 节点必须为对象', path);
    return;
  }
  const operator = raw['operator'];
  if (isBqmGroupOperator(operator)) {
    checkAllowedKeys(ctx, raw, ['operator', 'conditions'], path);
    const conditions = raw['conditions'];
    if (!Array.isArray(conditions) || conditions.length === 0) {
      pushError(ctx, 'BQM_INVALID_TYPE', 'filter 分组必须包含非空 conditions 数组', `${path}/conditions`);
      return;
    }
    if (operator === 'not' && conditions.length !== 1) {
      pushError(ctx, 'BQM_INVALID_TYPE', 'not 分组必须且只能包含一个子节点', `${path}/conditions`);
    }
    for (const [index, child] of conditions.entries()) {
      validateFilterNode(ctx, child, `${path}/conditions/${index}`, depth + 1, counter);
    }
    return;
  }
  if (!isBqmFilterOperator(operator)) {
    pushError(ctx, 'BQM_OPERATOR_UNSUPPORTED', `不支持的 filter 操作符 ${String(operator)}`, `${path}/operator`);
    return;
  }
  counter.count += 1;
  if (counter.count > BQM_MAX_FILTER_CONDITIONS) {
    pushError(ctx, 'BQM_BUDGET_EXCEEDED', `filter 条件数超过 ${BQM_MAX_FILTER_CONDITIONS}`, path);
  }
  checkAllowedKeys(ctx, raw, ['field_id', 'operator', 'value', 'values'], path);
  if (typeof raw['field_id'] !== 'string' || !FIELD_ID_PATTERN.test(raw['field_id'])) {
    pushError(ctx, 'BQM_INVALID_FIELD', 'filter.field_id 格式不合法', `${path}/field_id`);
  }
  const hasValue = Object.prototype.hasOwnProperty.call(raw, 'value') && raw['value'] !== undefined;
  const hasValues = Object.prototype.hasOwnProperty.call(raw, 'values') && raw['values'] !== undefined;
  if (operator === 'is_null' || operator === 'is_not_null') {
    if (hasValue || hasValues) {
      pushError(ctx, 'BQM_INVALID_FILTER', `${operator} 不接受 value/values`, path);
    }
    return;
  }
  if (operator === 'in' || operator === 'not_in') {
    if (hasValue) {
      pushError(ctx, 'BQM_INVALID_FILTER', `${operator} 必须使用 values`, path);
    }
    if (!hasValues || !Array.isArray(raw['values'])) {
      pushError(ctx, 'BQM_INVALID_FILTER', `${operator} 必须提供 values 数组`, path);
      return;
    }
    if ((raw['values'] as unknown[]).length > BQM_MAX_IN_LIST_ITEMS) {
      pushError(ctx, 'BQM_BUDGET_EXCEEDED', `${operator} values 超过 ${BQM_MAX_IN_LIST_ITEMS}`, path);
    }
    return;
  }
  if (operator === 'between') {
    if (hasValue) {
      pushError(ctx, 'BQM_INVALID_FILTER', 'between 必须使用 values', path);
    }
    if (!hasValues || !Array.isArray(raw['values']) || (raw['values'] as unknown[]).length !== 2) {
      pushError(ctx, 'BQM_INVALID_FILTER', 'between 必须提供恰好 2 个 values', path);
    }
    return;
  }
  if (hasValues) {
    pushError(ctx, 'BQM_INVALID_FILTER', `${operator} 必须使用 value 而非 values`, path);
  }
  if (!hasValue) {
    pushError(ctx, 'BQM_INVALID_FILTER', `${operator} 必须提供 value`, path);
  }
}

function validateRelationship(
  ctx: ValidationContext,
  raw: unknown,
  path: string,
  depth: number,
): void {
  if (depth > 2) {
    pushError(ctx, 'BQM_BUDGET_EXCEEDED', 'relationships 嵌套深度超过 2', path);
    return;
  }
  if (!isPlainRecord(raw)) {
    pushError(ctx, 'BQM_INVALID_TYPE', 'relationship 必须为对象', path);
    return;
  }
  checkAllowedKeys(
    ctx,
    raw,
    ['relationship_id', 'alias', 'mode', 'projection', 'filter', 'relationships'],
    path,
  );
  if (typeof raw['relationship_id'] !== 'string' || !FIELD_ID_PATTERN.test(raw['relationship_id'])) {
    pushError(ctx, 'BQM_INVALID_FIELD', 'relationship_id 格式不合法', `${path}/relationship_id`);
  }
  if (typeof raw['alias'] !== 'string' || !ALIAS_PATTERN.test(raw['alias'])) {
    pushError(ctx, 'BQM_INVALID_FIELD', 'relationship alias 格式不合法', `${path}/alias`);
  }
  if (raw['mode'] !== undefined && raw['mode'] !== 'project' && raw['mode'] !== 'exists') {
    pushError(ctx, 'BQM_INVALID_FIELD', 'relationship mode 仅允许 project/exists', `${path}/mode`);
  }
  validateProjection(ctx, raw['projection'], `${path}/projection`, BQM_MAX_PROJECTION_FIELDS);
  if (raw['filter'] !== undefined) {
    validateFilterNode(ctx, raw['filter'], `${path}/filter`, 1, { count: 0 });
  }
  if (raw['relationships'] !== undefined) {
    if (!Array.isArray(raw['relationships'])) {
      pushError(ctx, 'BQM_INVALID_TYPE', '嵌套 relationships 必须为数组', `${path}/relationships`);
    } else {
      if (raw['relationships'].length > 5) {
        pushError(ctx, 'BQM_BUDGET_EXCEEDED', '嵌套 relationships 不能超过 5 项', `${path}/relationships`);
      }
      for (const [index, child] of raw['relationships'].entries()) {
        validateRelationship(ctx, child, `${path}/relationships/${index}`, depth + 1);
      }
    }
  }
}

function validateSort(ctx: ValidationContext, raw: unknown, path: string): void {
  if (raw === undefined) {
    return;
  }
  if (!Array.isArray(raw)) {
    pushError(ctx, 'BQM_INVALID_TYPE', 'sort 必须为数组', path);
    return;
  }
  if (raw.length > BQM_MAX_SORT_FIELDS) {
    pushError(ctx, 'BQM_BUDGET_EXCEEDED', `sort 不能超过 ${BQM_MAX_SORT_FIELDS} 项`, path);
  }
  for (const [index, item] of raw.entries()) {
    const itemPath = `${path}/${index}`;
    if (!isPlainRecord(item)) {
      pushError(ctx, 'BQM_INVALID_TYPE', 'sort 项必须为对象', itemPath);
      continue;
    }
    checkAllowedKeys(ctx, item, ['field_id', 'direction'], itemPath);
    if (typeof item['field_id'] !== 'string' || !FIELD_ID_PATTERN.test(item['field_id'])) {
      pushError(ctx, 'BQM_INVALID_FIELD', 'sort.field_id 格式不合法', `${itemPath}/field_id`);
    }
    if (item['direction'] !== 'asc' && item['direction'] !== 'desc') {
      pushError(ctx, 'BQM_INVALID_FIELD', 'sort.direction 仅允许 asc/desc', `${itemPath}/direction`);
    }
  }
}

function validatePagination(ctx: ValidationContext, raw: unknown, path: string): void {
  if (raw === undefined) {
    return;
  }
  if (!isPlainRecord(raw)) {
    pushError(ctx, 'BQM_INVALID_TYPE', 'pagination 必须为对象', path);
    return;
  }
  checkAllowedKeys(ctx, raw, ['mode', 'page', 'page_size', 'cursor'], path);
  if (raw['mode'] !== undefined && raw['mode'] !== 'offset' && raw['mode'] !== 'cursor') {
    pushError(ctx, 'BQM_INVALID_PAGINATION', 'pagination.mode 仅允许 offset/cursor', `${path}/mode`);
  }
  if (raw['page'] !== undefined && !isPositiveInteger(raw['page'])) {
    pushError(ctx, 'BQM_INVALID_PAGINATION', 'pagination.page 必须为正整数', `${path}/page`);
  }
  if (raw['page_size'] !== undefined) {
    if (!isPositiveInteger(raw['page_size']) || raw['page_size'] > BQM_MAX_PAGE_SIZE) {
      pushError(ctx, 'BQM_INVALID_PAGINATION', `pagination.page_size 必须在 1~${BQM_MAX_PAGE_SIZE} 之间`, `${path}/page_size`);
    }
  }
  if (raw['cursor'] !== undefined && raw['cursor'] !== null) {
    if (typeof raw['cursor'] !== 'string' || raw['cursor'].length > 512) {
      pushError(ctx, 'BQM_INVALID_PAGINATION', 'pagination.cursor 必须为不超过 512 字符的字符串', `${path}/cursor`);
    }
  }
}

function validateAggregates(ctx: ValidationContext, raw: unknown, path: string): void {
  if (raw === undefined) {
    return;
  }
  if (!Array.isArray(raw)) {
    pushError(ctx, 'BQM_INVALID_TYPE', 'aggregates 必须为数组', path);
    return;
  }
  if (raw.length > 10) {
    pushError(ctx, 'BQM_BUDGET_EXCEEDED', 'aggregates 不能超过 10 项', path);
  }
  for (const [index, item] of raw.entries()) {
    const itemPath = `${path}/${index}`;
    if (!isPlainRecord(item)) {
      pushError(ctx, 'BQM_INVALID_TYPE', 'aggregate 项必须为对象', itemPath);
      continue;
    }
    checkAllowedKeys(ctx, item, ['function', 'field_id', 'alias'], itemPath);
    if (!isBqmAggregateFunction(item['function'])) {
      pushError(ctx, 'BQM_INVALID_AGGREGATE', 'aggregate.function 不合法', `${itemPath}/function`);
    }
    if (item['field_id'] !== undefined && (typeof item['field_id'] !== 'string' || !FIELD_ID_PATTERN.test(item['field_id']))) {
      pushError(ctx, 'BQM_INVALID_FIELD', 'aggregate.field_id 格式不合法', `${itemPath}/field_id`);
    }
    if (typeof item['alias'] !== 'string' || !ALIAS_PATTERN.test(item['alias'])) {
      pushError(ctx, 'BQM_INVALID_FIELD', 'aggregate.alias 格式不合法', `${itemPath}/alias`);
    }
  }
}

export function validateBqmQueryRequest(input: unknown): Diagnostic[] {
  const ctx: ValidationContext = { diagnostics: [] };
  if (!isPlainRecord(input)) {
    pushError(ctx, 'BQM_INVALID_TYPE', 'BQM 请求必须为对象', '');
    return ctx.diagnostics;
  }
  checkAllowedKeys(
    ctx,
    input,
    [
      'query_id',
      'query_version',
      'source',
      'projection',
      'relationships',
      'filter',
      'group_by',
      'aggregates',
      'sort',
      'pagination',
    ],
    '',
  );
  if (input['query_id'] !== undefined && (typeof input['query_id'] !== 'string' || !FIELD_ID_PATTERN.test(input['query_id']))) {
    pushError(ctx, 'BQM_INVALID_FIELD', 'query_id 格式不合法', '/query_id');
  }
  if (input['query_version'] !== undefined && !isPositiveInteger(input['query_version'])) {
    pushError(ctx, 'BQM_INVALID_FIELD', 'query_version 必须为正整数', '/query_version');
  }
  const source = input['source'];
  if (!isPlainRecord(source)) {
    pushError(ctx, 'BQM_INVALID_TYPE', 'source 必须为对象', '/source');
  } else {
    checkAllowedKeys(ctx, source, ['entity_id'], '/source');
    if (typeof source['entity_id'] !== 'string' || !ENTITY_ID_PATTERN.test(source['entity_id'])) {
      pushError(ctx, 'BQM_INVALID_FIELD', 'source.entity_id 格式不合法', '/source/entity_id');
    }
  }
  validateProjection(ctx, input['projection'], '/projection', BQM_MAX_PROJECTION_FIELDS);
  if (input['relationships'] !== undefined) {
    if (!Array.isArray(input['relationships'])) {
      pushError(ctx, 'BQM_INVALID_TYPE', 'relationships 必须为数组', '/relationships');
    } else {
      if (input['relationships'].length > BQM_MAX_RELATIONSHIPS) {
        pushError(ctx, 'BQM_BUDGET_EXCEEDED', `relationships 不能超过 ${BQM_MAX_RELATIONSHIPS} 项`, '/relationships');
      }
      for (const [index, item] of input['relationships'].entries()) {
        validateRelationship(ctx, item, `/relationships/${index}`, 1);
      }
    }
  }
  if (input['filter'] !== undefined) {
    validateFilterNode(ctx, input['filter'], '/filter', 1, { count: 0 });
  }
  if (input['group_by'] !== undefined) {
    if (!Array.isArray(input['group_by'])) {
      pushError(ctx, 'BQM_INVALID_TYPE', 'group_by 必须为数组', '/group_by');
    } else {
      if (input['group_by'].length > 5) {
        pushError(ctx, 'BQM_BUDGET_EXCEEDED', 'group_by 不能超过 5 项', '/group_by');
      }
      for (const [index, item] of input['group_by'].entries()) {
        if (typeof item !== 'string' || !FIELD_ID_PATTERN.test(item)) {
          pushError(ctx, 'BQM_INVALID_FIELD', 'group_by 字段格式不合法', `/group_by/${index}`);
        }
      }
    }
  }
  validateAggregates(ctx, input['aggregates'], '/aggregates');
  validateSort(ctx, input['sort'], '/sort');
  validatePagination(ctx, input['pagination'], '/pagination');
  return ctx.diagnostics;
}

export function normalizeBqmPagination(pagination: BqmPagination | undefined): Required<Pick<BqmPagination, 'mode' | 'page_size'>> & BqmPagination {
  const mode = pagination?.mode ?? 'offset';
  const pageSize = pagination?.page_size ?? BQM_DEFAULT_PAGE_SIZE;
  const normalized: Required<Pick<BqmPagination, 'mode' | 'page_size'>> & BqmPagination = {
    mode,
    page_size: pageSize,
  };
  if (mode === 'offset') {
    normalized.page = pagination?.page ?? 1;
  } else if (typeof pagination?.cursor === 'string' && pagination.cursor.length > 0) {
    normalized.cursor = pagination.cursor;
  }
  return normalized;
}
