import type { Diagnostic } from '../../shared/contracts';
import { FORBIDDEN_FIELD_NAMES } from '../../shared/contracts';
import type {
  BqmFilterOperator,
  FieldDefinition,
  FieldPermissionLevel,
  FieldType,
} from '../data-adapters';
import {
  FIELD_ID_PATTERN,
  SHORT_ID_PATTERN,
  isBqmFilterOperator,
  isFieldPermissionLevel,
  isFieldType,
  isPlainRecord,
} from '../data-adapters';
import type {
  FormChildDefinition,
  FormControlType,
  FormDefinition,
  FormFieldDefinition,
  FormGroupDefinition,
  FormParseResult,
  FormVisibilityCondition,
  FormVisibilityRule,
} from './types';

const FORM_ID_PATTERN = /^[a-z][a-z0-9_]{0,149}$/;

const DEFAULT_CONTROL_BY_TYPE: Record<FieldType, FormControlType> = {
  string: 'text',
  integer: 'number',
  decimal: 'number',
  boolean: 'checkbox',
  date: 'date',
  datetime: 'datetime',
  uuid: 'text',
  enum: 'select',
  money: 'number',
  quantity: 'number',
  reference: 'reference',
  phone: 'tel',
  email: 'email',
  file: 'file',
  array: 'json',
  object: 'json',
};

const ALLOWED_CONTROLS_BY_TYPE: Record<FieldType, FormControlType[]> = {
  string: ['text', 'textarea'],
  integer: ['number'],
  decimal: ['number'],
  boolean: ['checkbox'],
  date: ['date'],
  datetime: ['datetime'],
  uuid: ['text'],
  enum: ['select'],
  money: ['number'],
  quantity: ['number'],
  reference: ['reference', 'text'],
  phone: ['tel', 'text'],
  email: ['email', 'text'],
  file: ['file'],
  array: ['json', 'textarea'],
  object: ['json', 'textarea'],
};

const ALL_CONTROLS: readonly FormControlType[] = [
  'text',
  'textarea',
  'email',
  'tel',
  'number',
  'checkbox',
  'select',
  'date',
  'datetime',
  'reference',
  'file',
  'json',
];

class FormValidator {
  readonly diagnostics: Diagnostic[] = [];

  error(code: string, message: string, path: string): void {
    this.diagnostics.push({ severity: 'error', code, message, path, source: 'form-definition' });
  }

  hasError(): boolean {
    return this.diagnostics.some((item) => item.severity === 'error');
  }
}

function hasOwn(raw: Record<string, unknown>, key: string): boolean {
  return Object.prototype.hasOwnProperty.call(raw, key) && raw[key] !== undefined;
}

function checkAllowedKeys(
  v: FormValidator,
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

function scanForbiddenKeys(value: unknown, path: string, v: FormValidator): void {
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

function parseFieldCatalog(v: FormValidator, raw: unknown, path: string): FieldDefinition[] {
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
    const field: FieldDefinition = { field_id: fieldId, type: item['type'] };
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

function parseVisibilityCondition(
  v: FormValidator,
  raw: unknown,
  path: string,
  fieldIds: Set<string>,
): FormVisibilityCondition | undefined {
  if (!isPlainRecord(raw)) {
    v.error('INVALID_TYPE', '条件项必须为对象', path);
    return undefined;
  }
  checkAllowedKeys(v, raw, ['field_id', 'operator', 'value', 'values'], path);
  const fieldId = raw['field_id'];
  if (typeof fieldId !== 'string' || !FIELD_ID_PATTERN.test(fieldId)) {
    v.error('INVALID_CONDITION', '条件 field_id 格式不合法', `${path}/field_id`);
    return undefined;
  }
  if (!fieldIds.has(fieldId)) {
    v.error('UNKNOWN_FIELD_REF', `条件引用的字段 ${fieldId} 不在表单字段中`, `${path}/field_id`);
  }
  const operator = raw['operator'];
  if (!isBqmFilterOperator(operator)) {
    v.error('CONDITION_OPERATOR_UNSUPPORTED', `条件操作符 ${String(operator)} 不受支持`, `${path}/operator`);
    return undefined;
  }
  const condition: FormVisibilityCondition = { field_id: fieldId, operator };
  const hasValue = hasOwn(raw, 'value');
  const hasValues = hasOwn(raw, 'values');
  if (operator === 'is_null' || operator === 'is_not_null') {
    if (hasValue || hasValues) {
      v.error('INVALID_CONDITION', `${operator} 不接受 value/values`, path);
    }
    return condition;
  }
  if (operator === 'in' || operator === 'not_in') {
    if (!Array.isArray(raw['values'])) {
      v.error('INVALID_CONDITION', `${operator} 必须提供 values 数组`, `${path}/values`);
      return condition;
    }
    condition.values = raw['values'] as unknown[];
    return condition;
  }
  if (operator === 'between') {
    if (!Array.isArray(raw['values']) || (raw['values'] as unknown[]).length !== 2) {
      v.error('INVALID_CONDITION', 'between 必须提供 2 个 values', `${path}/values`);
      return condition;
    }
    condition.values = raw['values'] as unknown[];
    return condition;
  }
  if (!hasValue) {
    v.error('INVALID_CONDITION', `${operator} 必须提供 value`, `${path}/value`);
    return condition;
  }
  condition.value = raw['value'];
  return condition;
}

function parseVisibility(
  v: FormValidator,
  raw: unknown,
  path: string,
  fieldIds: Set<string>,
): FormVisibilityRule | undefined {
  if (raw === undefined) {
    return undefined;
  }
  if (!isPlainRecord(raw)) {
    v.error('INVALID_TYPE', 'visible_when 必须为对象', path);
    return undefined;
  }
  if (hasOwn(raw, 'conditions')) {
    checkAllowedKeys(v, raw, ['mode', 'conditions'], path);
    const mode = raw['mode'] === undefined ? 'all' : raw['mode'];
    if (mode !== 'all' && mode !== 'any') {
      v.error('INVALID_CONDITION', 'visible_when.mode 仅允许 all/any', `${path}/mode`);
    }
    if (!Array.isArray(raw['conditions']) || raw['conditions'].length === 0) {
      v.error('INVALID_CONDITION', 'visible_when.conditions 必须为非空数组', `${path}/conditions`);
      return undefined;
    }
    const conditions: FormVisibilityCondition[] = [];
    for (const [index, item] of raw['conditions'].entries()) {
      const parsed = parseVisibilityCondition(v, item, `${path}/conditions/${index}`, fieldIds);
      if (parsed) {
        conditions.push(parsed);
      }
    }
    return { mode: mode === 'any' ? 'any' : 'all', conditions };
  }
  const single = parseVisibilityCondition(v, raw, path, fieldIds);
  return single ? { mode: 'all', conditions: [single] } : undefined;
}

function resolveOptions(
  v: FormValidator,
  raw: Record<string, unknown>,
  field: FieldDefinition,
  path: string,
): string[] | undefined {
  if (hasOwn(raw, 'options')) {
    const options = raw['options'];
    if (!Array.isArray(options) || options.some((item) => typeof item !== 'string')) {
      v.error('INVALID_FIELD_CONFIG', 'options 必须为字符串数组', `${path}/options`);
      return undefined;
    }
    return options as string[];
  }
  if (field.type === 'enum' && field.type_config && Array.isArray(field.type_config.values)) {
    return field.type_config.values.filter((item): item is string => typeof item === 'string');
  }
  return undefined;
}

function parseFieldList(
  v: FormValidator,
  rawList: unknown,
  path: string,
  catalog: FieldDefinition[],
  permissions: Record<string, FieldPermissionLevel>,
  includeGroup: boolean,
): FormFieldDefinition[] {
  if (!Array.isArray(rawList) || rawList.length === 0) {
    v.error('MISSING_FIELD', 'fields 必须为非空数组', path);
    return [];
  }
  const catalogById = new Map<string, FieldDefinition>();
  for (const field of catalog) {
    catalogById.set(field.field_id, field);
  }
  const fieldIds = new Set<string>();
  for (const item of rawList) {
    if (isPlainRecord(item) && typeof item['field_id'] === 'string') {
      fieldIds.add(item['field_id']);
    }
  }
  const allowedKeys = [
    'field_id',
    'label',
    'control',
    'required',
    'readonly',
    'disabled',
    'default_value',
    'visible_when',
    'placeholder',
    'help_text',
    'options',
  ];
  if (includeGroup) {
    allowedKeys.push('group');
  }
  const result: FormFieldDefinition[] = [];
  const seen = new Set<string>();
  for (const [index, item] of rawList.entries()) {
    const itemPath = `${path}/${index}`;
    if (!isPlainRecord(item)) {
      v.error('INVALID_TYPE', '表单字段必须为对象', itemPath);
      continue;
    }
    checkAllowedKeys(v, item, allowedKeys, itemPath);
    const fieldId = item['field_id'];
    if (typeof fieldId !== 'string' || !FIELD_ID_PATTERN.test(fieldId)) {
      v.error('INVALID_FIELD_ID', 'field_id 格式不合法', `${itemPath}/field_id`);
      continue;
    }
    const catalogField = catalogById.get(fieldId);
    if (!catalogField) {
      v.error('FORM_FIELD_UNKNOWN', `字段 ${fieldId} 未在已发布 Definition 的 entity_fields 中定义`, `${itemPath}/field_id`);
      continue;
    }
    if (seen.has(fieldId)) {
      v.error('DUPLICATE_FORM_FIELD', `表单字段 ${fieldId} 重复`, `${itemPath}/field_id`);
      continue;
    }
    seen.add(fieldId);
    const fieldType = catalogField.type;
    let control = DEFAULT_CONTROL_BY_TYPE[fieldType];
    if (hasOwn(item, 'control')) {
      const requested = item['control'];
      if (typeof requested !== 'string' || !(ALL_CONTROLS as readonly string[]).includes(requested)) {
        v.error('INVALID_CONTROL', 'control 类型不合法', `${itemPath}/control`);
      } else if (!ALLOWED_CONTROLS_BY_TYPE[fieldType].includes(requested as FormControlType)) {
        v.error(
          'CONTROL_TYPE_MISMATCH',
          `字段类型 ${fieldType} 不支持控件 ${requested}，控件类型由字段类型决定`,
          `${itemPath}/control`,
        );
      } else {
        control = requested as FormControlType;
      }
    }
    const permission = permissions[fieldId] ?? catalogField.permission ?? 'edit';
    const field: FormFieldDefinition = {
      field_id: fieldId,
      label: catalogField.name && catalogField.name.trim().length > 0 ? catalogField.name : fieldId,
      field_type: fieldType,
      control,
      required: typeof item['required'] === 'boolean' ? item['required'] : Boolean(catalogField.required),
      readonly: typeof item['readonly'] === 'boolean' ? item['readonly'] : Boolean(catalogField.readonly),
      disabled: typeof item['disabled'] === 'boolean' ? item['disabled'] : false,
      permission,
    };
    if (hasOwn(item, 'label')) {
      if (typeof item['label'] !== 'string' || item['label'].length === 0) {
        v.error('INVALID_FIELD_CONFIG', 'label 必须为非空字符串', `${itemPath}/label`);
      } else {
        field.label = item['label'];
      }
    }
    if (hasOwn(item, 'default_value')) {
      field.default_value = item['default_value'];
    } else if (catalogField.default !== undefined) {
      field.default_value = catalogField.default;
    }
    if (hasOwn(item, 'group')) {
      if (typeof item['group'] !== 'string' || item['group'].length === 0) {
        v.error('INVALID_FIELD_CONFIG', 'group 必须为非空字符串', `${itemPath}/group`);
      } else {
        field.group = item['group'];
      }
    }
    if (hasOwn(item, 'placeholder')) {
      if (typeof item['placeholder'] !== 'string') {
        v.error('INVALID_FIELD_CONFIG', 'placeholder 必须为字符串', `${itemPath}/placeholder`);
      } else {
        field.placeholder = item['placeholder'];
      }
    }
    if (hasOwn(item, 'help_text')) {
      if (typeof item['help_text'] !== 'string') {
        v.error('INVALID_FIELD_CONFIG', 'help_text 必须为字符串', `${itemPath}/help_text`);
      } else {
        field.help_text = item['help_text'];
      }
    }
    const visibleWhen = parseVisibility(v, item['visible_when'], `${itemPath}/visible_when`, fieldIds);
    if (visibleWhen) {
      field.visible_when = visibleWhen;
    }
    const options = resolveOptions(v, item, catalogField, itemPath);
    if (options) {
      field.options = options;
    }
    if (catalogField.constraints) {
      field.constraints = catalogField.constraints;
    }
    if (catalogField.type_config) {
      field.type_config = catalogField.type_config;
    }
    result.push(field);
  }
  return result;
}

function parseGroups(
  v: FormValidator,
  raw: unknown,
  path: string,
  fieldIds: Set<string>,
  fields: FormFieldDefinition[],
): FormGroupDefinition[] {
  if (raw === undefined) {
    if (fields.some((field) => field.group !== undefined)) {
      v.error('UNKNOWN_GROUP', '字段引用了 group，但未定义 groups', path);
    }
    return [];
  }
  if (!Array.isArray(raw)) {
    v.error('INVALID_TYPE', 'groups 必须为数组', path);
    return [];
  }
  const result: FormGroupDefinition[] = [];
  const seen = new Set<string>();
  for (const [index, item] of raw.entries()) {
    const itemPath = `${path}/${index}`;
    if (!isPlainRecord(item)) {
      v.error('INVALID_TYPE', '分组定义必须为对象', itemPath);
      continue;
    }
    checkAllowedKeys(v, item, ['group_id', 'title', 'visible_when'], itemPath);
    const groupId = item['group_id'];
    if (typeof groupId !== 'string' || !SHORT_ID_PATTERN.test(groupId)) {
      v.error('INVALID_GROUP', 'group_id 格式不合法', `${itemPath}/group_id`);
      continue;
    }
    if (seen.has(groupId)) {
      v.error('DUPLICATE_GROUP', `分组 ${groupId} 重复`, `${itemPath}/group_id`);
      continue;
    }
    seen.add(groupId);
    const group: FormGroupDefinition = { group_id: groupId };
    if (hasOwn(item, 'title')) {
      if (typeof item['title'] !== 'string' || item['title'].length === 0) {
        v.error('INVALID_GROUP', 'group.title 必须为非空字符串', `${itemPath}/title`);
      } else {
        group.title = item['title'];
      }
    }
    const visibleWhen = parseVisibility(v, item['visible_when'], `${itemPath}/visible_when`, fieldIds);
    if (visibleWhen) {
      group.visible_when = visibleWhen;
    }
    result.push(group);
  }
  for (const field of fields) {
    if (field.group !== undefined && !seen.has(field.group)) {
      v.error('UNKNOWN_GROUP', `字段 ${field.field_id} 引用了未定义的分组 ${field.group}`, '/fields');
    }
  }
  return result;
}

function parseChildren(
  v: FormValidator,
  raw: unknown,
  path: string,
  options: { childEntityFields?: Record<string, FieldDefinition[]> },
): FormChildDefinition[] {
  if (raw === undefined) {
    return [];
  }
  if (!Array.isArray(raw)) {
    v.error('INVALID_TYPE', 'children 必须为数组', path);
    return [];
  }
  const result: FormChildDefinition[] = [];
  const seen = new Set<string>();
  for (const [index, item] of raw.entries()) {
    const itemPath = `${path}/${index}`;
    if (!isPlainRecord(item)) {
      v.error('INVALID_TYPE', '主从明细定义必须为对象', itemPath);
      continue;
    }
    checkAllowedKeys(
      v,
      item,
      [
        'relationship_id',
        'title',
        'entity_id',
        'entity_fields',
        'fields',
        'min_rows',
        'max_rows',
        'default_rows',
        'allow_add',
        'allow_remove',
      ],
      itemPath,
    );
    const relationshipId = item['relationship_id'];
    if (typeof relationshipId !== 'string' || !FIELD_ID_PATTERN.test(relationshipId)) {
      v.error('INVALID_CHILD_DEFINITION', 'relationship_id 格式不合法', `${itemPath}/relationship_id`);
      continue;
    }
    if (seen.has(relationshipId)) {
      v.error('DUPLICATE_CHILD_DEFINITION', `主从关系 ${relationshipId} 重复`, `${itemPath}/relationship_id`);
      continue;
    }
    seen.add(relationshipId);
    const rawCatalog = options.childEntityFields?.[relationshipId] ?? item['entity_fields'];
    const catalog = parseFieldCatalog(v, rawCatalog, `${itemPath}/entity_fields`);
    const childFields = parseFieldList(
      v,
      item['fields'],
      `${itemPath}/fields`,
      catalog,
      {},
      false,
    );
    const minRows = hasOwn(item, 'min_rows') ? item['min_rows'] : 0;
    const maxRows = hasOwn(item, 'max_rows') ? item['max_rows'] : 200;
    const defaultRows = hasOwn(item, 'default_rows') ? item['default_rows'] : 0;
    if (typeof minRows !== 'number' || !Number.isInteger(minRows) || minRows < 0) {
      v.error('INVALID_CHILD_DEFINITION', 'min_rows 必须为非负整数', `${itemPath}/min_rows`);
    }
    if (typeof maxRows !== 'number' || !Number.isInteger(maxRows) || maxRows < 1) {
      v.error('INVALID_CHILD_DEFINITION', 'max_rows 必须为正整数', `${itemPath}/max_rows`);
    }
    if (typeof defaultRows !== 'number' || !Number.isInteger(defaultRows) || defaultRows < 0) {
      v.error('INVALID_CHILD_DEFINITION', 'default_rows 必须为非负整数', `${itemPath}/default_rows`);
    }
    if (
      typeof minRows === 'number' &&
      typeof maxRows === 'number' &&
      Number.isInteger(minRows) &&
      Number.isInteger(maxRows) &&
      minRows > maxRows
    ) {
      v.error('INVALID_CHILD_DEFINITION', 'min_rows 不能大于 max_rows', itemPath);
    }
    if (
      typeof defaultRows === 'number' &&
      typeof maxRows === 'number' &&
      Number.isInteger(defaultRows) &&
      Number.isInteger(maxRows) &&
      defaultRows > maxRows
    ) {
      v.error('INVALID_CHILD_DEFINITION', 'default_rows 不能大于 max_rows', itemPath);
    }
    const child: FormChildDefinition = {
      relationship_id: relationshipId,
      entity_fields: catalog,
      fields: childFields,
      min_rows: typeof minRows === 'number' && Number.isInteger(minRows) && minRows >= 0 ? minRows : 0,
      max_rows: typeof maxRows === 'number' && Number.isInteger(maxRows) && maxRows >= 1 ? maxRows : 200,
      default_rows: typeof defaultRows === 'number' && Number.isInteger(defaultRows) && defaultRows >= 0 ? defaultRows : 0,
      allow_add: typeof item['allow_add'] === 'boolean' ? item['allow_add'] : true,
      allow_remove: typeof item['allow_remove'] === 'boolean' ? item['allow_remove'] : true,
    };
    if (hasOwn(item, 'title')) {
      if (typeof item['title'] !== 'string' || item['title'].length === 0) {
        v.error('INVALID_CHILD_DEFINITION', 'child.title 必须为非空字符串', `${itemPath}/title`);
      } else {
        child.title = item['title'];
      }
    }
    if (hasOwn(item, 'entity_id')) {
      if (typeof item['entity_id'] !== 'string' || !FIELD_ID_PATTERN.test(item['entity_id'])) {
        v.error('INVALID_CHILD_DEFINITION', 'child.entity_id 格式不合法', `${itemPath}/entity_id`);
      } else {
        child.entity_id = item['entity_id'];
      }
    }
    result.push(child);
  }
  return result;
}

export function parseFormDefinition(
  input: unknown,
  options: { entityFields?: FieldDefinition[]; childEntityFields?: Record<string, FieldDefinition[]> } = {},
): FormParseResult {
  const v = new FormValidator();
  if (!isPlainRecord(input)) {
    v.error('INVALID_TYPE', 'FormDefinition 必须为对象', '');
    return { ok: false, diagnostics: v.diagnostics };
  }
  scanForbiddenKeys(input, '', v);
  checkAllowedKeys(
    v,
    input,
    [
      'form_id',
      'title',
      'entity_id',
      'entity_code',
      'mode',
      'entity_fields',
      'field_permissions',
      'fields',
      'groups',
      'children',
    ],
    '',
  );
  const formId = input['form_id'];
  if (typeof formId !== 'string' || !FORM_ID_PATTERN.test(formId)) {
    v.error('INVALID_FORM_ID', 'form_id 格式不合法', '/form_id');
  }
  if (hasOwn(input, 'title')) {
    if (typeof input['title'] !== 'string' || input['title'].length === 0 || input['title'].length > 200) {
      v.error('INVALID_TITLE', 'title 必须为 1~200 字符字符串', '/title');
    }
  }
  const entityId = input['entity_id'];
  if (typeof entityId !== 'string' || !FIELD_ID_PATTERN.test(entityId)) {
    v.error('INVALID_ENTITY_ID', 'entity_id 格式不合法', '/entity_id');
  }
  if (hasOwn(input, 'entity_code')) {
    if (typeof input['entity_code'] !== 'string' || !/^[A-Za-z][A-Za-z0-9_]{0,149}$/.test(input['entity_code'])) {
      v.error('INVALID_ENTITY_CODE', 'entity_code 格式不合法', '/entity_code');
    }
  }
  if (hasOwn(input, 'mode') && input['mode'] !== 'create' && input['mode'] !== 'edit') {
    v.error('INVALID_MODE', 'mode 仅允许 create/edit', '/mode');
  }

  const rawCatalog = options.entityFields ?? input['entity_fields'];
  const entityFields = parseFieldCatalog(v, rawCatalog, '/entity_fields');
  const catalogById = new Map<string, FieldDefinition>();
  for (const field of entityFields) {
    catalogById.set(field.field_id, field);
  }

  const permissions: Record<string, FieldPermissionLevel> = {};
  if (hasOwn(input, 'field_permissions')) {
    const rawPermissions = input['field_permissions'];
    if (!isPlainRecord(rawPermissions)) {
      v.error('INVALID_TYPE', 'field_permissions 必须为对象', '/field_permissions');
    } else {
      for (const [fieldId, level] of Object.entries(rawPermissions)) {
        if (!catalogById.has(fieldId)) {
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

  const fields = parseFieldList(v, input['fields'], '/fields', entityFields, permissions, true);
  const fieldIds = new Set(fields.map((field) => field.field_id));
  const groups = parseGroups(v, input['groups'], '/groups', fieldIds, fields);
  const children = parseChildren(v, input['children'], '/children', {
    childEntityFields: options.childEntityFields,
  });

  if (v.hasError()) {
    return { ok: false, diagnostics: v.diagnostics };
  }

  const definition: FormDefinition = {
    form_id: formId as string,
    entity_id: entityId as string,
    entity_fields: entityFields,
    field_permissions: permissions,
    fields,
    groups,
    children,
  };
  if (hasOwn(input, 'title')) {
    definition.title = input['title'] as string;
  }
  if (hasOwn(input, 'entity_code')) {
    definition.entity_code = input['entity_code'] as string;
  }
  if (hasOwn(input, 'mode')) {
    definition.mode = input['mode'] as 'create' | 'edit';
  }
  return { ok: true, definition, diagnostics: v.diagnostics };
}

export function isSupportedConditionOperator(operator: unknown): operator is BqmFilterOperator {
  return isBqmFilterOperator(operator);
}
