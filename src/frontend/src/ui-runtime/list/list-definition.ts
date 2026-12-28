import type { ConditionRef, Diagnostic } from '../../shared/contracts';
import { FORBIDDEN_FIELD_NAMES } from '../../shared/contracts';
import type {
  BqmFilterOperator,
  BqmRelationshipSpec,
  BqmSortSpec,
  FieldDefinition,
  FieldPermissionLevel,
} from '../data-adapters';
import type {
  ListCardConfig,
  ListColumnDefinition,
  ListColumnWidth,
  ListColumnWidthStrategy,
  ListDefinition,
  ListFilterDefinition,
  ListFormat,
  ListPaginationDefinition,
  ListParseResult,
  ListQueryRef,
  ListRowActionDefinition,
  ListViewMode,
} from './types';
import {
  BQM_FILTER_OPERATORS,
  BQM_MAX_PAGE_SIZE,
  BQM_MAX_SORT_FIELDS,
  ENTITY_ID_PATTERN,
  FIELD_ID_PATTERN,
  SHORT_ID_PATTERN,
  isBqmFilterOperator,
  isFieldPermissionLevel,
  isFieldType,
  isPlainRecord,
  isReadablePermission,
  validateBqmQueryRequest,
} from '../data-adapters';

const LIST_ID_PATTERN = /^[a-z][a-z0-9_]{0,149}$/;
const WIDTH_STRATEGIES: readonly ListColumnWidthStrategy[] = ['auto', 'fixed', 'fill', 'min'];
const FORMATS: readonly ListFormat[] = ['plain', 'date', 'datetime', 'decimal', 'money', 'boolean', 'enum', 'reference'];
const VIEW_MODES: readonly ListViewMode[] = ['table', 'card'];

class ListValidator {
  readonly diagnostics: Diagnostic[] = [];

  error(code: string, message: string, path: string): void {
    this.diagnostics.push({ severity: 'error', code, message, path, source: 'list-definition' });
  }

  warning(code: string, message: string, path: string): void {
    this.diagnostics.push({ severity: 'warning', code, message, path, source: 'list-definition' });
  }

  hasError(): boolean {
    return this.diagnostics.some((item) => item.severity === 'error');
  }
}

function hasOwn(raw: Record<string, unknown>, key: string): boolean {
  return Object.prototype.hasOwnProperty.call(raw, key) && raw[key] !== undefined;
}

function checkAllowedKeys(
  v: ListValidator,
  raw: Record<string, unknown>,
  allowed: readonly string[],
  path: string,
): void {
  for (const key of Object.keys(raw)) {
    if (!allowed.includes(key)) {
      v.error('UNKNOWN_FIELD', `不允许的字段 ${key}`, `${path}/${key}`);
    }
  }
}

function scanForbiddenKeys(value: unknown, path: string, v: ListValidator): void {
  if (Array.isArray(value)) {
    for (const [index, item] of value.entries()) {
      scanForbiddenKeys(item, `${path}/${index}`, v);
    }
    return;
  }
  if (!isPlainRecord(value)) {
    return;
  }
  for (const [key, child] of Object.entries(value)) {
    if (FORBIDDEN_FIELD_NAMES.has(key.toLowerCase())) {
      v.error('FORBIDDEN_FIELD', `禁止的可执行/源码字段 ${key}`, `${path}/${key}`);
    }
    scanForbiddenKeys(child, `${path}/${key}`, v);
  }
}

function parseFieldCatalog(
  v: ListValidator,
  raw: unknown,
  path: string,
): FieldDefinition[] {
  if (!Array.isArray(raw)) {
    v.error('INVALID_TYPE', 'entity_fields 必须为字段定义数组', path);
    return [];
  }
  if (raw.length === 0) {
    v.error('MISSING_FIELD', 'entity_fields 不能为空', path);
    return [];
  }
  const result: FieldDefinition[] = [];
  const seen = new Set<string>();
  for (const [index, item] of raw.entries()) {
    const itemPath = `${path}/${index}`;
    if (!isPlainRecord(item)) {
      v.error('INVALID_TYPE', '字段定义必须为对象', itemPath);
      continue;
    }
    checkAllowedKeys(
      v,
      item,
      [
        'field_id',
        'name',
        'description',
        'type',
        'required',
        'readonly',
        'unique',
        'default',
        'constraints',
        'type_config',
        'storage_hint',
        'extensions',
        'permission',
      ],
      itemPath,
    );
    const fieldId = item['field_id'];
    if (typeof fieldId !== 'string' || !FIELD_ID_PATTERN.test(fieldId)) {
      v.error('INVALID_FIELD_ID', 'field_id 格式不合法', `${itemPath}/field_id`);
      continue;
    }
    if (seen.has(fieldId)) {
      v.error('DUPLICATE_FIELD_ID', `字段 ${fieldId} 重复定义`, `${itemPath}/field_id`);
      continue;
    }
    seen.add(fieldId);
    if (!isFieldType(item['type'])) {
      v.error('INVALID_FIELD_TYPE', `字段 ${fieldId} 的 type 不合法`, `${itemPath}/type`);
      continue;
    }
    if (hasOwn(item, 'permission') && !isFieldPermissionLevel(item['permission'])) {
      v.error('INVALID_FIELD_PERMISSION', `字段 ${fieldId} 的 permission 不合法`, `${itemPath}/permission`);
    }
    if (hasOwn(item, 'required') && typeof item['required'] !== 'boolean') {
      v.error('INVALID_TYPE', 'required 必须为布尔值', `${itemPath}/required`);
    }
    if (hasOwn(item, 'readonly') && typeof item['readonly'] !== 'boolean') {
      v.error('INVALID_TYPE', 'readonly 必须为布尔值', `${itemPath}/readonly`);
    }
    const field: FieldDefinition = {
      field_id: fieldId,
      type: item['type'],
    };
    if (typeof item['name'] === 'string') {
      field.name = item['name'];
    }
    if (typeof item['description'] === 'string' || item['description'] === null) {
      field.description = item['description'] as string | null;
    }
    if (typeof item['required'] === 'boolean') {
      field.required = item['required'];
    }
    if (typeof item['readonly'] === 'boolean') {
      field.readonly = item['readonly'];
    }
    if (typeof item['unique'] === 'boolean') {
      field.unique = item['unique'];
    }
    if (hasOwn(item, 'default')) {
      field.default = item['default'];
    }
    if (isPlainRecord(item['constraints'])) {
      field.constraints = item['constraints'] as FieldDefinition['constraints'];
    }
    if (isPlainRecord(item['type_config'])) {
      field.type_config = item['type_config'] as FieldDefinition['type_config'];
    }
    if (isFieldPermissionLevel(item['permission'])) {
      field.permission = item['permission'];
    }
    result.push(field);
  }
  return result;
}

function parseQueryRef(v: ListValidator, raw: unknown, path: string): ListQueryRef | undefined {
  if (raw === undefined) {
    return undefined;
  }
  if (!isPlainRecord(raw)) {
    v.error('INVALID_TYPE', 'query 必须为对象', path);
    return undefined;
  }
  checkAllowedKeys(v, raw, ['query_id', 'query_version'], path);
  const queryId = raw['query_id'];
  if (typeof queryId !== 'string' || !FIELD_ID_PATTERN.test(queryId)) {
    v.error('INVALID_QUERY_REF', 'query.query_id 格式不合法', `${path}/query_id`);
    return undefined;
  }
  const ref: ListQueryRef = { query_id: queryId };
  if (hasOwn(raw, 'query_version')) {
    const version = raw['query_version'];
    if (typeof version !== 'number' || !Number.isInteger(version) || version < 1) {
      v.error('INVALID_QUERY_REF', 'query.query_version 必须为正整数', `${path}/query_version`);
    } else {
      ref.query_version = version;
    }
  }
  return ref;
}

function parseWidth(v: ListValidator, raw: unknown, path: string): ListColumnWidth | undefined {
  if (raw === undefined) {
    return undefined;
  }
  if (!isPlainRecord(raw)) {
    v.error('INVALID_WIDTH', 'width 必须为 { strategy, value? } 对象', path);
    return undefined;
  }
  checkAllowedKeys(v, raw, ['strategy', 'value'], path);
  const strategy = raw['strategy'];
  if (typeof strategy !== 'string' || !(WIDTH_STRATEGIES as readonly string[]).includes(strategy)) {
    v.error('INVALID_WIDTH', 'width.strategy 仅允许 auto/fixed/fill/min', `${path}/strategy`);
    return undefined;
  }
  const width: ListColumnWidth = { strategy: strategy as ListColumnWidthStrategy };
  const value = raw['value'];
  if (value !== undefined) {
    if (typeof value !== 'number' || !Number.isInteger(value) || value <= 0) {
      v.error('INVALID_WIDTH', 'width.value 必须为正整数像素', `${path}/value`);
    } else {
      width.value = value;
    }
  }
  if ((strategy === 'fixed' || strategy === 'min') && width.value === undefined) {
    v.error('INVALID_WIDTH', `width.strategy=${strategy} 必须提供 value`, `${path}/value`);
  }
  return width;
}

function parseColumns(
  v: ListValidator,
  raw: unknown,
  path: string,
  fieldsById: Map<string, FieldDefinition>,
): ListColumnDefinition[] {
  if (!Array.isArray(raw) || raw.length === 0) {
    v.error('MISSING_FIELD', 'columns 必须为非空数组', path);
    return [];
  }
  const result: ListColumnDefinition[] = [];
  const seen = new Set<string>();
  for (const [index, item] of raw.entries()) {
    const itemPath = `${path}/${index}`;
    if (!isPlainRecord(item)) {
      v.error('INVALID_TYPE', '列定义必须为对象', itemPath);
      continue;
    }
    checkAllowedKeys(v, item, ['field_id', 'title', 'width', 'format', 'sortable'], itemPath);
    const fieldId = item['field_id'];
    if (typeof fieldId !== 'string' || !FIELD_ID_PATTERN.test(fieldId)) {
      v.error('INVALID_COLUMN', 'column.field_id 格式不合法', `${itemPath}/field_id`);
      continue;
    }
    if (!fieldsById.has(fieldId)) {
      v.error('UNKNOWN_FIELD_REF', `列引用的字段 ${fieldId} 不在 entity_fields 中`, `${itemPath}/field_id`);
      continue;
    }
    if (seen.has(fieldId)) {
      v.error('DUPLICATE_COLUMN', `列字段 ${fieldId} 重复`, `${itemPath}/field_id`);
      continue;
    }
    seen.add(fieldId);
    const column: ListColumnDefinition = { field_id: fieldId };
    if (hasOwn(item, 'title')) {
      if (typeof item['title'] !== 'string' || item['title'].length === 0 || item['title'].length > 200) {
        v.error('INVALID_COLUMN', 'column.title 必须为 1~200 字符字符串', `${itemPath}/title`);
      } else {
        column.title = item['title'];
      }
    }
    const width = parseWidth(v, item['width'], `${itemPath}/width`);
    if (width) {
      column.width = width;
    }
    if (hasOwn(item, 'format')) {
      if (typeof item['format'] !== 'string' || !(FORMATS as readonly string[]).includes(item['format'])) {
        v.error('INVALID_COLUMN', 'column.format 不合法', `${itemPath}/format`);
      } else {
        column.format = item['format'] as ListFormat;
      }
    }
    if (hasOwn(item, 'sortable')) {
      if (typeof item['sortable'] !== 'boolean') {
        v.error('INVALID_COLUMN', 'column.sortable 必须为布尔值', `${itemPath}/sortable`);
      } else {
        column.sortable = item['sortable'];
      }
    }
    result.push(column);
  }
  return result;
}

function parseFilters(
  v: ListValidator,
  raw: unknown,
  path: string,
  fieldsById: Map<string, FieldDefinition>,
  permissions: Record<string, FieldPermissionLevel>,
): ListFilterDefinition[] {
  if (raw === undefined) {
    return [];
  }
  if (!Array.isArray(raw)) {
    v.error('INVALID_TYPE', 'filters 必须为数组', path);
    return [];
  }
  const result: ListFilterDefinition[] = [];
  const seen = new Set<string>();
  for (const [index, item] of raw.entries()) {
    const itemPath = `${path}/${index}`;
    if (!isPlainRecord(item)) {
      v.error('INVALID_TYPE', '筛选定义必须为对象', itemPath);
      continue;
    }
    checkAllowedKeys(v, item, ['field_id', 'label', 'operators', 'default_operator'], itemPath);
    const fieldId = item['field_id'];
    if (typeof fieldId !== 'string' || !FIELD_ID_PATTERN.test(fieldId)) {
      v.error('INVALID_FILTER', 'filter.field_id 格式不合法', `${itemPath}/field_id`);
      continue;
    }
    const field = fieldsById.get(fieldId);
    if (!field) {
      v.error('UNKNOWN_FIELD_REF', `筛选项引用的字段 ${fieldId} 不存在`, `${itemPath}/field_id`);
      continue;
    }
    const permission = permissions[fieldId] ?? field.permission ?? 'edit';
    if (!isReadablePermission(permission)) {
      v.error('FILTER_FIELD_FORBIDDEN', `字段 ${fieldId} 为 Hidden/WriteOnly，不能用于筛选`, `${itemPath}/field_id`);
      continue;
    }
    if (seen.has(fieldId)) {
      v.error('DUPLICATE_FILTER', `筛选项字段 ${fieldId} 重复`, `${itemPath}/field_id`);
      continue;
    }
    seen.add(fieldId);
    const filter: ListFilterDefinition = { field_id: fieldId };
    if (hasOwn(item, 'label')) {
      if (typeof item['label'] !== 'string' || item['label'].length === 0) {
        v.error('INVALID_FILTER', 'filter.label 必须为非空字符串', `${itemPath}/label`);
      } else {
        filter.label = item['label'];
      }
    }
    let operators: BqmFilterOperator[] | undefined;
    if (hasOwn(item, 'operators')) {
      const rawOperators = item['operators'];
      if (!Array.isArray(rawOperators) || rawOperators.length === 0) {
        v.error('INVALID_FILTER', 'filter.operators 必须为非空数组', `${itemPath}/operators`);
      } else {
        const parsed: BqmFilterOperator[] = [];
        for (const [opIndex, op] of rawOperators.entries()) {
          if (!isBqmFilterOperator(op)) {
            v.error(
              'FILTER_OPERATOR_UNSUPPORTED',
              `筛选操作符 ${String(op)} 不在 BQM 支持范围内`,
              `${itemPath}/operators/${opIndex}`,
            );
          } else if (!parsed.includes(op)) {
            parsed.push(op);
          }
        }
        if (parsed.length > 0) {
          operators = parsed;
          filter.operators = parsed;
        }
      }
    }
    if (hasOwn(item, 'default_operator')) {
      const op = item['default_operator'];
      if (!isBqmFilterOperator(op)) {
        v.error('FILTER_OPERATOR_UNSUPPORTED', 'filter.default_operator 不受支持', `${itemPath}/default_operator`);
      } else if (operators && !operators.includes(op)) {
        v.error('INVALID_FILTER', 'filter.default_operator 必须包含在 operators 中', `${itemPath}/default_operator`);
      } else {
        filter.default_operator = op;
      }
    }
    result.push(filter);
  }
  return result;
}

function parseSort(
  v: ListValidator,
  raw: unknown,
  path: string,
  fieldsById: Map<string, FieldDefinition>,
  permissions: Record<string, FieldPermissionLevel>,
): BqmSortSpec[] {
  if (raw === undefined) {
    return [];
  }
  if (!Array.isArray(raw)) {
    v.error('INVALID_TYPE', 'sort 必须为数组', path);
    return [];
  }
  if (raw.length > BQM_MAX_SORT_FIELDS) {
    v.error('SORT_LIMIT_EXCEEDED', `sort 不能超过 ${BQM_MAX_SORT_FIELDS} 项`, path);
  }
  const result: BqmSortSpec[] = [];
  for (const [index, item] of raw.entries()) {
    const itemPath = `${path}/${index}`;
    if (!isPlainRecord(item)) {
      v.error('INVALID_TYPE', '排序项必须为对象', itemPath);
      continue;
    }
    checkAllowedKeys(v, item, ['field_id', 'direction'], itemPath);
    const fieldId = item['field_id'];
    if (typeof fieldId !== 'string' || !FIELD_ID_PATTERN.test(fieldId)) {
      v.error('INVALID_SORT', 'sort.field_id 格式不合法', `${itemPath}/field_id`);
      continue;
    }
    const field = fieldsById.get(fieldId);
    if (!field) {
      v.error('UNKNOWN_FIELD_REF', `排序引用的字段 ${fieldId} 不存在`, `${itemPath}/field_id`);
      continue;
    }
    const permission = permissions[fieldId] ?? field.permission ?? 'edit';
    if (!isReadablePermission(permission)) {
      v.error('SORT_FIELD_FORBIDDEN', `字段 ${fieldId} 为 Hidden/WriteOnly，不能用于排序`, `${itemPath}/field_id`);
      continue;
    }
    if (item['direction'] !== 'asc' && item['direction'] !== 'desc') {
      v.error('INVALID_SORT', 'sort.direction 仅允许 asc/desc', `${itemPath}/direction`);
      continue;
    }
    result.push({ field_id: fieldId, direction: item['direction'] });
  }
  return result;
}

function parsePagination(v: ListValidator, raw: unknown, path: string): ListPaginationDefinition {
  if (!isPlainRecord(raw)) {
    v.error('MISSING_FIELD', 'pagination 必须为对象', path);
    return { mode: 'offset', page_size: 20 };
  }
  checkAllowedKeys(v, raw, ['mode', 'page_size'], path);
  const mode = raw['mode'];
  if (mode !== 'offset' && mode !== 'cursor') {
    v.error('INVALID_PAGINATION', 'pagination.mode 仅允许 offset/cursor', `${path}/mode`);
  }
  const pageSize = raw['page_size'];
  if (
    typeof pageSize !== 'number' ||
    !Number.isInteger(pageSize) ||
    pageSize < 1 ||
    pageSize > BQM_MAX_PAGE_SIZE
  ) {
    v.error('INVALID_PAGINATION', `pagination.page_size 必须在 1~${BQM_MAX_PAGE_SIZE} 之间`, `${path}/page_size`);
  }
  return {
    mode: mode === 'cursor' ? 'cursor' : 'offset',
    page_size: typeof pageSize === 'number' && Number.isInteger(pageSize) && pageSize >= 1 ? pageSize : 20,
  };
}

function parseViewModes(
  v: ListValidator,
  raw: unknown,
  path: string,
): ListViewMode[] {
  if (raw === undefined) {
    return ['table', 'card'];
  }
  if (!Array.isArray(raw) || raw.length === 0) {
    v.error('INVALID_VIEW_MODES', 'view_modes 必须为非空数组', path);
    return ['table', 'card'];
  }
  const modes: ListViewMode[] = [];
  for (const [index, item] of raw.entries()) {
    if (typeof item !== 'string' || !(VIEW_MODES as readonly string[]).includes(item)) {
      v.error('INVALID_VIEW_MODES', 'view_modes 仅允许 table/card', `${path}/${index}`);
      continue;
    }
    if (!modes.includes(item as ListViewMode)) {
      modes.push(item as ListViewMode);
    }
  }
  if (modes.length === 0) {
    v.error('INVALID_VIEW_MODES', 'view_modes 至少包含一种视图', path);
    return ['table', 'card'];
  }
  return modes;
}

function parseCard(
  v: ListValidator,
  raw: unknown,
  path: string,
  fieldsById: Map<string, FieldDefinition>,
  permissions: Record<string, FieldPermissionLevel>,
): ListCardConfig | undefined {
  if (raw === undefined) {
    return undefined;
  }
  if (!isPlainRecord(raw)) {
    v.error('INVALID_TYPE', 'card 必须为对象', path);
    return undefined;
  }
  checkAllowedKeys(v, raw, ['title_field', 'subtitle_field'], path);
  const card: ListCardConfig = {};
  for (const key of ['title_field', 'subtitle_field'] as const) {
    if (!hasOwn(raw, key)) {
      continue;
    }
    const fieldId = raw[key];
    if (typeof fieldId !== 'string' || !fieldsById.has(fieldId)) {
      v.error('UNKNOWN_FIELD_REF', `card.${key} 引用的字段不存在`, `${path}/${key}`);
      continue;
    }
    const field = fieldsById.get(fieldId);
    const permission = field ? (permissions[fieldId] ?? field.permission ?? 'edit') : 'edit';
    if (!isReadablePermission(permission)) {
      v.error('CARD_FIELD_FORBIDDEN', `card.${key} 不能引用 Hidden/WriteOnly 字段`, `${path}/${key}`);
      continue;
    }
    card[key] = fieldId;
  }
  return card;
}

function parseConditionRef(v: ListValidator, raw: unknown, path: string): ConditionRef | undefined {
  if (raw === undefined) {
    return undefined;
  }
  if (!isPlainRecord(raw)) {
    v.error('INVALID_TYPE', 'visible_when 必须为受限条件引用对象', path);
    return undefined;
  }
  checkAllowedKeys(v, raw, ['expression_id', 'expression_version', 'arguments'], path);
  const expressionId = raw['expression_id'];
  if (typeof expressionId !== 'string' || !FIELD_ID_PATTERN.test(expressionId)) {
    v.error('INVALID_CONDITION', 'visible_when.expression_id 格式不合法', `${path}/expression_id`);
    return undefined;
  }
  const ref: ConditionRef = { expression_id: expressionId };
  if (hasOwn(raw, 'expression_version')) {
    const version = raw['expression_version'];
    if (typeof version !== 'number' || !Number.isInteger(version) || version < 1) {
      v.error('INVALID_CONDITION', 'visible_when.expression_version 必须为正整数', `${path}/expression_version`);
    } else {
      ref.expression_version = version;
    }
  }
  if (isPlainRecord(raw['arguments'])) {
    const args: Record<string, string> = {};
    for (const [key, value] of Object.entries(raw['arguments'])) {
      if (typeof value === 'string') {
        args[key] = value;
      }
    }
    ref.arguments = args;
  }
  return ref;
}

function parseRowActions(
  v: ListValidator,
  raw: unknown,
  path: string,
): ListRowActionDefinition[] {
  if (raw === undefined) {
    return [];
  }
  if (!Array.isArray(raw)) {
    v.error('INVALID_TYPE', 'row_actions 必须为数组', path);
    return [];
  }
  const result: ListRowActionDefinition[] = [];
  const seen = new Set<string>();
  for (const [index, item] of raw.entries()) {
    const itemPath = `${path}/${index}`;
    if (!isPlainRecord(item)) {
      v.error('INVALID_TYPE', '行操作必须为对象', itemPath);
      continue;
    }
    checkAllowedKeys(v, item, ['action_id', 'label', 'interaction_id', 'operation', 'visible_when'], itemPath);
    const actionId = item['action_id'];
    if (typeof actionId !== 'string' || !SHORT_ID_PATTERN.test(actionId)) {
      v.error('INVALID_ROW_ACTION', 'row_action.action_id 格式不合法', `${itemPath}/action_id`);
      continue;
    }
    if (seen.has(actionId)) {
      v.error('DUPLICATE_ROW_ACTION', `行操作 ${actionId} 重复`, `${itemPath}/action_id`);
      continue;
    }
    seen.add(actionId);
    if (typeof item['label'] !== 'string' || item['label'].length === 0 || item['label'].length > 100) {
      v.error('INVALID_ROW_ACTION', 'row_action.label 必须为 1~100 字符字符串', `${itemPath}/label`);
      continue;
    }
    const action: ListRowActionDefinition = { action_id: actionId, label: item['label'] };
    let hasReference = false;
    if (hasOwn(item, 'interaction_id')) {
      const interactionId = item['interaction_id'];
      if (typeof interactionId !== 'string' || !SHORT_ID_PATTERN.test(interactionId)) {
        v.error('INVALID_ROW_ACTION', 'row_action.interaction_id 格式不合法', `${itemPath}/interaction_id`);
      } else {
        action.interaction_id = interactionId;
        hasReference = true;
      }
    }
    if (hasOwn(item, 'operation')) {
      const op = item['operation'];
      if (!isPlainRecord(op)) {
        v.error('INVALID_ROW_ACTION', 'row_action.operation 必须为对象', `${itemPath}/operation`);
      } else {
        checkAllowedKeys(v, op, ['operation_id', 'operation_version'], `${itemPath}/operation`);
        const operationId = op['operation_id'];
        const operationVersion = op['operation_version'];
        if (typeof operationId !== 'string' || !FIELD_ID_PATTERN.test(operationId)) {
          v.error('INVALID_ROW_ACTION', 'operation.operation_id 格式不合法', `${itemPath}/operation/operation_id`);
        } else if (typeof operationVersion !== 'number' || !Number.isInteger(operationVersion) || operationVersion < 1) {
          v.error(
            'INVALID_ROW_ACTION',
            'operation.operation_version 必须为正整数',
            `${itemPath}/operation/operation_version`,
          );
        } else {
          action.operation = { operation_id: operationId, operation_version: operationVersion };
          hasReference = true;
        }
      }
    }
    if (!hasReference) {
      v.error(
        'ROW_ACTION_REFERENCE_REQUIRED',
        '行操作必须引用 interaction_id 或 operation，不能内联业务写入',
        itemPath,
      );
    }
    const visibleWhen = parseConditionRef(v, item['visible_when'], `${itemPath}/visible_when`);
    if (visibleWhen) {
      action.visible_when = visibleWhen;
    }
    result.push(action);
  }
  return result;
}

export function parseListDefinition(
  input: unknown,
  options: { entityFields?: FieldDefinition[] } = {},
): ListParseResult {
  const v = new ListValidator();
  if (!isPlainRecord(input)) {
    v.error('INVALID_TYPE', 'ListDefinition 必须为对象', '');
    return { ok: false, diagnostics: v.diagnostics };
  }
  scanForbiddenKeys(input, '', v);
  checkAllowedKeys(
    v,
    input,
    [
      'list_id',
      'title',
      'entity_id',
      'query',
      'entity_fields',
      'field_permissions',
      'columns',
      'filters',
      'sort',
      'pagination',
      'view_modes',
      'default_view_mode',
      'card',
      'row_actions',
      'relationships',
    ],
    '',
  );
  const listId = input['list_id'];
  if (typeof listId !== 'string' || !LIST_ID_PATTERN.test(listId)) {
    v.error('INVALID_LIST_ID', 'list_id 格式不合法', '/list_id');
  }
  if (hasOwn(input, 'title')) {
    if (typeof input['title'] !== 'string' || input['title'].length === 0 || input['title'].length > 200) {
      v.error('INVALID_TITLE', 'title 必须为 1~200 字符字符串', '/title');
    }
  }
  const entityId = input['entity_id'];
  if (typeof entityId !== 'string' || !ENTITY_ID_PATTERN.test(entityId)) {
    v.error('INVALID_ENTITY_ID', 'entity_id 格式不合法', '/entity_id');
  }

  const rawFields = options.entityFields ?? input['entity_fields'];
  const entityFields = parseFieldCatalog(v, rawFields, '/entity_fields');
  const fieldsById = new Map<string, FieldDefinition>();
  for (const field of entityFields) {
    fieldsById.set(field.field_id, field);
  }

  const permissions: Record<string, FieldPermissionLevel> = {};
  if (hasOwn(input, 'field_permissions')) {
    const rawPermissions = input['field_permissions'];
    if (!isPlainRecord(rawPermissions)) {
      v.error('INVALID_TYPE', 'field_permissions 必须为对象', '/field_permissions');
    } else {
      for (const [fieldId, level] of Object.entries(rawPermissions)) {
        if (!fieldsById.has(fieldId)) {
          v.error('UNKNOWN_FIELD_REF', `field_permissions 引用未知字段 ${fieldId}`, `/field_permissions/${fieldId}`);
          continue;
        }
        if (!isFieldPermissionLevel(level)) {
          v.error('INVALID_FIELD_PERMISSION', `字段 ${fieldId} 的权限级别不合法`, `/field_permissions/${fieldId}`);
          continue;
        }
        permissions[fieldId] = level;
      }
    }
  }

  const query = parseQueryRef(v, input['query'], '/query');
  const columns = parseColumns(v, input['columns'], '/columns', fieldsById);
  const filters = parseFilters(v, input['filters'], '/filters', fieldsById, permissions);
  const sort = parseSort(v, input['sort'], '/sort', fieldsById, permissions);
  const pagination = parsePagination(v, input['pagination'], '/pagination');
  const viewModes = parseViewModes(v, input['view_modes'], '/view_modes');
  let defaultViewMode: ListViewMode = viewModes.includes('table') ? 'table' : (viewModes[0] ?? 'table');
  if (hasOwn(input, 'default_view_mode')) {
    const candidate = input['default_view_mode'];
    if (candidate !== 'table' && candidate !== 'card') {
      v.error('INVALID_VIEW_MODES', 'default_view_mode 仅允许 table/card', '/default_view_mode');
    } else if (!viewModes.includes(candidate)) {
      v.error('INVALID_VIEW_MODES', 'default_view_mode 必须包含在 view_modes 中', '/default_view_mode');
    } else {
      defaultViewMode = candidate;
    }
  }
  const card = parseCard(v, input['card'], '/card', fieldsById, permissions);
  const rowActions = parseRowActions(v, input['row_actions'], '/row_actions');

  let relationships: BqmRelationshipSpec[] | undefined;
  if (hasOwn(input, 'relationships')) {
    if (typeof entityId === 'string' && ENTITY_ID_PATTERN.test(entityId)) {
      const relationshipDiagnostics = validateBqmQueryRequest({
        source: { entity_id: entityId },
        relationships: input['relationships'],
      });
      for (const diagnostic of relationshipDiagnostics) {
        v.diagnostics.push(diagnostic);
      }
      if (!relationshipDiagnostics.some((item) => item.severity === 'error') && Array.isArray(input['relationships'])) {
        relationships = input['relationships'] as BqmRelationshipSpec[];
      }
    } else {
      v.error('INVALID_RELATIONSHIPS', 'relationships 校验依赖合法 entity_id', '/relationships');
    }
  }

  if (v.hasError()) {
    return { ok: false, diagnostics: v.diagnostics };
  }

  const definition: ListDefinition = {
    list_id: listId as string,
    entity_id: entityId as string,
    entity_fields: entityFields,
    field_permissions: permissions,
    columns,
    filters,
    sort,
    pagination,
    view_modes: viewModes,
    default_view_mode: defaultViewMode,
    row_actions: rowActions,
  };
  if (hasOwn(input, 'title')) {
    definition.title = input['title'] as string;
  }
  if (query) {
    definition.query = query;
  }
  if (card) {
    definition.card = card;
  }
  if (relationships) {
    definition.relationships = relationships;
  }
  return { ok: true, definition, diagnostics: v.diagnostics };
}

export function isSupportedListOperator(operator: unknown): operator is BqmFilterOperator {
  return typeof operator === 'string' && (BQM_FILTER_OPERATORS as readonly string[]).includes(operator);
}
