import type {
  BqmFilterCondition,
  BqmFilterNode,
  BqmPagination,
  BqmProjectionItem,
  BqmQueryRequest,
  BqmSortSpec,
  FieldDefinition,
  FieldPermissionLevel,
} from '../data-adapters';
import type {
  ListColumnDefinition,
  ListDefinition,
  ListFilterState,
  ListState,
} from './types';
import {
  BQM_MAX_PAGE_SIZE,
  BQM_MAX_SORT_FIELDS,
  createClientValidationError,
  isBqmFilterOperator,
  isPlainRecord,
  isReadablePermission,
} from '../data-adapters';

export interface ReadableListColumn {
  column: ListColumnDefinition;
  field: FieldDefinition;
  permission: FieldPermissionLevel;
}

export function resolveListFieldPermission(definition: ListDefinition, fieldId: string): FieldPermissionLevel {
  const override = definition.field_permissions[fieldId];
  if (override !== undefined) {
    return override;
  }
  const field = definition.entity_fields.find((item) => item.field_id === fieldId);
  return field?.permission ?? 'edit';
}

export function isListFieldReadable(definition: ListDefinition, fieldId: string): boolean {
  const field = definition.entity_fields.find((item) => item.field_id === fieldId);
  if (!field) {
    return false;
  }
  return isReadablePermission(resolveListFieldPermission(definition, fieldId));
}

/**
 * 过滤出可读列：Hidden / WriteOnly 字段不渲染、不进入 projection。
 */
export function readableColumns(definition: ListDefinition): ReadableListColumn[] {
  const fieldsById = new Map<string, FieldDefinition>();
  for (const field of definition.entity_fields) {
    fieldsById.set(field.field_id, field);
  }
  const result: ReadableListColumn[] = [];
  for (const column of definition.columns) {
    const field = fieldsById.get(column.field_id);
    if (!field) {
      continue;
    }
    const permission = resolveListFieldPermission(definition, column.field_id);
    if (!isReadablePermission(permission)) {
      continue;
    }
    result.push({ column, field, permission });
  }
  return result;
}

function buildFilterCondition(filter: ListFilterState): BqmFilterCondition {
  const operator = filter.operator;
  if (!isBqmFilterOperator(operator)) {
    throw createClientValidationError('LIST_FILTER_OPERATOR_UNSUPPORTED', `不支持的筛选操作符 ${String(operator)}`);
  }
  if (operator === 'is_null' || operator === 'is_not_null') {
    return { field_id: filter.field_id, operator };
  }
  if (operator === 'in' || operator === 'not_in') {
    const values = Array.isArray(filter.values)
      ? filter.values
      : Array.isArray(filter.value)
        ? filter.value
        : undefined;
    if (!values || values.length === 0) {
      throw createClientValidationError('LIST_FILTER_VALUE_REQUIRED', `${operator} 需要非空 values 数组`);
    }
    return { field_id: filter.field_id, operator, values: [...values] };
  }
  if (operator === 'between') {
    const values = Array.isArray(filter.values)
      ? filter.values
      : Array.isArray(filter.value)
        ? filter.value
        : undefined;
    if (!values || values.length !== 2) {
      throw createClientValidationError('LIST_FILTER_VALUE_REQUIRED', 'between 需要恰好 2 个 values');
    }
    return { field_id: filter.field_id, operator, values: [...values] };
  }
  if (filter.value === undefined) {
    throw createClientValidationError('LIST_FILTER_VALUE_REQUIRED', `${operator} 需要 value`);
  }
  return { field_id: filter.field_id, operator, value: filter.value };
}

function buildFilterNode(
  definition: ListDefinition,
  filters: ListFilterState[] | undefined,
): BqmFilterNode | undefined {
  if (!filters || filters.length === 0) {
    return undefined;
  }
  const conditions: BqmFilterNode[] = [];
  for (const filter of filters) {
    if (!isPlainRecord(filter) || typeof filter.field_id !== 'string') {
      throw createClientValidationError('LIST_FILTER_INVALID', '筛选条件结构不合法');
    }
    // Hidden / WriteOnly / 未知字段一律不进入请求，避免通过筛选绕过字段权限。
    if (!isListFieldReadable(definition, filter.field_id)) {
      continue;
    }
    const declaredFilter = definition.filters.find((item) => item.field_id === filter.field_id);
    if (definition.filters.length > 0 && !declaredFilter) {
      continue;
    }
    if (declaredFilter?.operators && !declaredFilter.operators.includes(filter.operator)) {
      throw createClientValidationError(
        'LIST_FILTER_OPERATOR_UNSUPPORTED',
        `字段 ${filter.field_id} 不支持操作符 ${String(filter.operator)}`,
      );
    }
    conditions.push(buildFilterCondition(filter));
  }
  if (conditions.length === 0) {
    return undefined;
  }
  return { operator: 'and', conditions };
}

function buildSort(definition: ListDefinition, state: ListState): BqmSortSpec[] | undefined {
  const source = state.sort ?? definition.sort;
  if (!source || source.length === 0) {
    return undefined;
  }
  const readable = new Set<string>();
  for (const item of definition.entity_fields) {
    if (isReadablePermission(resolveListFieldPermission(definition, item.field_id))) {
      readable.add(item.field_id);
    }
  }
  const sort: BqmSortSpec[] = [];
  for (const item of source) {
    if (!readable.has(item.field_id)) {
      continue;
    }
    if (item.direction !== 'asc' && item.direction !== 'desc') {
      throw createClientValidationError('LIST_SORT_INVALID', '排序方向仅允许 asc/desc');
    }
    sort.push({ field_id: item.field_id, direction: item.direction });
  }
  if (sort.length > BQM_MAX_SORT_FIELDS) {
    throw createClientValidationError('LIST_SORT_LIMIT_EXCEEDED', `排序字段不能超过 ${BQM_MAX_SORT_FIELDS} 个`);
  }
  return sort.length > 0 ? sort : undefined;
}

function buildPagination(definition: ListDefinition, state: ListState): BqmPagination {
  const pageSize = state.page_size ?? definition.pagination.page_size;
  if (!Number.isInteger(pageSize) || pageSize < 1 || pageSize > BQM_MAX_PAGE_SIZE) {
    throw createClientValidationError('LIST_PAGINATION_INVALID', `page_size 必须在 1~${BQM_MAX_PAGE_SIZE} 之间`);
  }
  if (definition.pagination.mode === 'cursor') {
    const pagination: BqmPagination = { mode: 'cursor', page_size: pageSize };
    if (typeof state.cursor === 'string' && state.cursor.length > 0) {
      pagination.cursor = state.cursor;
    }
    return pagination;
  }
  const page = state.page ?? 1;
  if (!Number.isInteger(page) || page < 1) {
    throw createClientValidationError('LIST_PAGINATION_INVALID', 'page 必须为正整数');
  }
  return { mode: 'offset', page, page_size: pageSize };
}

/**
 * 依据 ListDefinition 与当前列表状态生成合法 BQM 请求。
 * projection 仅包含可读列；筛选/排序仅使用白名单操作符与可读字段。
 */
export function buildBqmQuery(definition: ListDefinition, state: ListState = {}): BqmQueryRequest {
  const projection: BqmProjectionItem[] = [];
  const seen = new Set<string>();
  for (const item of readableColumns(definition)) {
    if (!seen.has(item.column.field_id)) {
      seen.add(item.column.field_id);
      projection.push({ field_id: item.column.field_id });
    }
  }
  if (projection.length === 0) {
    throw createClientValidationError('LIST_NO_READABLE_COLUMNS', '列表没有可读列，拒绝发起无投影查询');
  }
  const request: BqmQueryRequest = {
    source: { entity_id: definition.entity_id },
    projection,
    pagination: buildPagination(definition, state),
  };
  if (definition.query) {
    request.query_id = definition.query.query_id;
    if (definition.query.query_version !== undefined) {
      request.query_version = definition.query.query_version;
    }
  }
  const filter = buildFilterNode(definition, state.filters);
  if (filter) {
    request.filter = filter;
  }
  const sort = buildSort(definition, state);
  if (sort) {
    request.sort = sort;
  }
  if (definition.relationships && definition.relationships.length > 0) {
    request.relationships = definition.relationships;
  }
  return request;
}
