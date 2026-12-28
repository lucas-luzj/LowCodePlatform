import type { Diagnostic } from '../../shared/contracts';
import { FORBIDDEN_FIELD_NAMES } from '../../shared/contracts';
import type {
  DisplayFormat,
  FieldDefinition,
  FieldPermissionLevel,
} from '../data-adapters';
import {
  ALIAS_PATTERN,
  FIELD_ID_PATTERN,
  SHORT_ID_PATTERN,
  isFieldPermissionLevel,
  isFieldType,
  isPlainRecord,
} from '../data-adapters';
import type {
  DetailDefinition,
  DetailFieldDefinition,
  DetailGroupDefinition,
  DetailParseResult,
  DetailRelationshipView,
} from './types';

const DETAIL_ID_PATTERN = /^[a-z][a-z0-9_]{0,149}$/;
const FORMATS: readonly DisplayFormat[] = ['plain', 'date', 'datetime', 'decimal', 'money', 'boolean', 'enum', 'reference'];

class DetailValidator {
  readonly diagnostics: Diagnostic[] = [];

  error(code: string, message: string, path: string): void {
    this.diagnostics.push({ severity: 'error', code, message, path, source: 'detail-definition' });
  }

  hasError(): boolean {
    return this.diagnostics.some((item) => item.severity === 'error');
  }
}

function hasOwn(raw: Record<string, unknown>, key: string): boolean {
  return Object.prototype.hasOwnProperty.call(raw, key) && raw[key] !== undefined;
}

function checkAllowedKeys(
  v: DetailValidator,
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

function scanForbiddenKeys(value: unknown, path: string, v: DetailValidator): void {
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

function parseFieldCatalog(v: DetailValidator, raw: unknown, path: string): FieldDefinition[] {
  if (!Array.isArray(raw) || raw.length === 0) {
    v.error('MISSING_FIELD', 'entity_fields 必须为非空字段定义数组', path);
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
    if (typeof item['required'] === 'boolean') {
      field.required = item['required'];
    }
    if (typeof item['readonly'] === 'boolean') {
      field.readonly = item['readonly'];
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

function parseDisplayField(
  v: DetailValidator,
  raw: unknown,
  path: string,
  requireCatalog: boolean,
  catalogById: Map<string, FieldDefinition>,
): DetailFieldDefinition | undefined {
  if (!isPlainRecord(raw)) {
    v.error('INVALID_TYPE', '展示字段必须为对象', path);
    return undefined;
  }
  checkAllowedKeys(v, raw, ['field_id', 'label', 'format', 'group', 'permission'], path);
  const fieldId = raw['field_id'];
  if (typeof fieldId !== 'string' || !FIELD_ID_PATTERN.test(fieldId)) {
    v.error('INVALID_FIELD_ID', 'field_id 格式不合法', `${path}/field_id`);
    return undefined;
  }
  if (requireCatalog && !catalogById.has(fieldId)) {
    v.error('UNKNOWN_FIELD_REF', `字段 ${fieldId} 不在 entity_fields 中`, `${path}/field_id`);
    return undefined;
  }
  const field: DetailFieldDefinition = { field_id: fieldId };
  if (hasOwn(raw, 'label')) {
    if (typeof raw['label'] !== 'string' || raw['label'].length === 0) {
      v.error('INVALID_FIELD_CONFIG', 'label 必须为非空字符串', `${path}/label`);
    } else {
      field.label = raw['label'];
    }
  }
  if (hasOwn(raw, 'format')) {
    if (typeof raw['format'] !== 'string' || !(FORMATS as readonly string[]).includes(raw['format'])) {
      v.error('INVALID_FIELD_CONFIG', 'format 不合法', `${path}/format`);
    } else {
      field.format = raw['format'] as DisplayFormat;
    }
  }
  if (hasOwn(raw, 'group')) {
    if (typeof raw['group'] !== 'string' || raw['group'].length === 0) {
      v.error('INVALID_FIELD_CONFIG', 'group 必须为非空字符串', `${path}/group`);
    } else {
      field.group = raw['group'];
    }
  }
  if (hasOwn(raw, 'permission')) {
    if (!isFieldPermissionLevel(raw['permission'])) {
      v.error('INVALID_FIELD_PERMISSION', 'permission 不合法', `${path}/permission`);
    } else {
      field.permission = raw['permission'];
    }
  }
  return field;
}

function parseGroups(v: DetailValidator, raw: unknown, path: string): DetailGroupDefinition[] {
  if (raw === undefined) {
    return [];
  }
  if (!Array.isArray(raw)) {
    v.error('INVALID_TYPE', 'groups 必须为数组', path);
    return [];
  }
  const result: DetailGroupDefinition[] = [];
  const seen = new Set<string>();
  for (const [index, item] of raw.entries()) {
    const itemPath = `${path}/${index}`;
    if (!isPlainRecord(item)) {
      v.error('INVALID_TYPE', '分组定义必须为对象', itemPath);
      continue;
    }
    checkAllowedKeys(v, item, ['group_id', 'title'], itemPath);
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
    const group: DetailGroupDefinition = { group_id: groupId };
    if (hasOwn(item, 'title')) {
      if (typeof item['title'] !== 'string' || item['title'].length === 0) {
        v.error('INVALID_GROUP', 'group.title 必须为非空字符串', `${itemPath}/title`);
      } else {
        group.title = item['title'];
      }
    }
    result.push(group);
  }
  return result;
}

function parsePermissions(
  v: DetailValidator,
  raw: unknown,
  path: string,
  allowedIds?: Set<string>,
): Record<string, FieldPermissionLevel> {
  const result: Record<string, FieldPermissionLevel> = {};
  if (raw === undefined) {
    return result;
  }
  if (!isPlainRecord(raw)) {
    v.error('INVALID_TYPE', 'field_permissions 必须为对象', path);
    return result;
  }
  for (const [fieldId, level] of Object.entries(raw)) {
    if (allowedIds && !allowedIds.has(fieldId)) {
      v.error('UNKNOWN_FIELD_REF', `field_permissions 引用未知字段 ${fieldId}`, `${path}/${fieldId}`);
      continue;
    }
    if (!isFieldPermissionLevel(level)) {
      v.error('INVALID_FIELD_PERMISSION', `字段 ${fieldId} 的权限级别不合法`, `${path}/${fieldId}`);
      continue;
    }
    result[fieldId] = level;
  }
  return result;
}

function parseRelationships(
  v: DetailValidator,
  raw: unknown,
  path: string,
): DetailRelationshipView[] {
  if (raw === undefined) {
    return [];
  }
  if (!Array.isArray(raw)) {
    v.error('INVALID_TYPE', 'relationships 必须为数组', path);
    return [];
  }
  const result: DetailRelationshipView[] = [];
  const seen = new Set<string>();
  for (const [index, item] of raw.entries()) {
    const itemPath = `${path}/${index}`;
    if (!isPlainRecord(item)) {
      v.error('INVALID_TYPE', '关联视图必须为对象', itemPath);
      continue;
    }
    checkAllowedKeys(
      v,
      item,
      ['relationship_id', 'alias', 'mode', 'title', 'fields', 'field_permissions'],
      itemPath,
    );
    const relationshipId = item['relationship_id'];
    if (typeof relationshipId !== 'string' || !FIELD_ID_PATTERN.test(relationshipId)) {
      v.error('INVALID_RELATIONSHIP', 'relationship_id 格式不合法', `${itemPath}/relationship_id`);
      continue;
    }
    if (seen.has(relationshipId)) {
      v.error('DUPLICATE_RELATIONSHIP', `关联视图 ${relationshipId} 重复`, `${itemPath}/relationship_id`);
      continue;
    }
    seen.add(relationshipId);
    let alias = relationshipId;
    if (hasOwn(item, 'alias')) {
      if (typeof item['alias'] !== 'string' || !ALIAS_PATTERN.test(item['alias'])) {
        v.error('INVALID_RELATIONSHIP', 'alias 格式不合法', `${itemPath}/alias`);
      } else {
        alias = item['alias'];
      }
    }
    const mode = item['mode'] === undefined ? 'project' : item['mode'];
    if (mode !== 'project' && mode !== 'exists') {
      v.error('INVALID_RELATIONSHIP', 'mode 仅允许 project/exists', `${itemPath}/mode`);
    }
    const view: DetailRelationshipView = {
      relationship_id: relationshipId,
      alias,
      mode: mode === 'exists' ? 'exists' : 'project',
    };
    if (hasOwn(item, 'title')) {
      if (typeof item['title'] !== 'string' || item['title'].length === 0) {
        v.error('INVALID_RELATIONSHIP', 'title 必须为非空字符串', `${itemPath}/title`);
      } else {
        view.title = item['title'];
      }
    }
    if (hasOwn(item, 'fields')) {
      if (!Array.isArray(item['fields'])) {
        v.error('INVALID_TYPE', 'relationship.fields 必须为数组', `${itemPath}/fields`);
      } else {
        const fields: DetailFieldDefinition[] = [];
        const fieldSeen = new Set<string>();
        for (const [fieldIndex, fieldRaw] of item['fields'].entries()) {
          const parsed = parseDisplayField(v, fieldRaw, `${itemPath}/fields/${fieldIndex}`, false, new Map());
          if (!parsed) {
            continue;
          }
          if (fieldSeen.has(parsed.field_id)) {
            v.error('DUPLICATE_FIELD', `关联字段 ${parsed.field_id} 重复`, `${itemPath}/fields/${fieldIndex}/field_id`);
            continue;
          }
          fieldSeen.add(parsed.field_id);
          fields.push(parsed);
        }
        view.fields = fields;
      }
    }
    const permissions = parsePermissions(v, item['field_permissions'], `${itemPath}/field_permissions`);
    if (Object.keys(permissions).length > 0) {
      view.field_permissions = permissions;
    }
    result.push(view);
  }
  return result;
}

export function parseDetailDefinition(
  input: unknown,
  options: { entityFields?: FieldDefinition[] } = {},
): DetailParseResult {
  const v = new DetailValidator();
  if (!isPlainRecord(input)) {
    v.error('INVALID_TYPE', 'DetailDefinition 必须为对象', '');
    return { ok: false, diagnostics: v.diagnostics };
  }
  scanForbiddenKeys(input, '', v);
  checkAllowedKeys(
    v,
    input,
    ['detail_id', 'title', 'entity_id', 'entity_fields', 'field_permissions', 'fields', 'groups', 'relationships'],
    '',
  );
  const detailId = input['detail_id'];
  if (typeof detailId !== 'string' || !DETAIL_ID_PATTERN.test(detailId)) {
    v.error('INVALID_DETAIL_ID', 'detail_id 格式不合法', '/detail_id');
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
  const entityFields = parseFieldCatalog(v, options.entityFields ?? input['entity_fields'], '/entity_fields');
  const catalogById = new Map<string, FieldDefinition>();
  for (const field of entityFields) {
    catalogById.set(field.field_id, field);
  }
  const permissions = parsePermissions(
    v,
    input['field_permissions'],
    '/field_permissions',
    new Set(catalogById.keys()),
  );
  if (!Array.isArray(input['fields']) || input['fields'].length === 0) {
    v.error('MISSING_FIELD', 'fields 必须为非空数组', '/fields');
  }
  const fields: DetailFieldDefinition[] = [];
  if (Array.isArray(input['fields'])) {
    const seen = new Set<string>();
    for (const [index, rawField] of input['fields'].entries()) {
      const parsed = parseDisplayField(v, rawField, `/fields/${index}`, true, catalogById);
      if (!parsed) {
        continue;
      }
      if (seen.has(parsed.field_id)) {
        v.error('DUPLICATE_FIELD', `展示字段 ${parsed.field_id} 重复`, `/fields/${index}/field_id`);
        continue;
      }
      seen.add(parsed.field_id);
      fields.push(parsed);
    }
  }
  const groups = parseGroups(v, input['groups'], '/groups');
  const groupIds = new Set(groups.map((group) => group.group_id));
  if (groups.length === 0 && fields.some((field) => field.group !== undefined)) {
    v.error('UNKNOWN_GROUP', '字段引用了 group，但未定义 groups', '/fields');
  }
  for (const field of fields) {
    if (field.group !== undefined && !groupIds.has(field.group)) {
      v.error('UNKNOWN_GROUP', `字段 ${field.field_id} 引用了未定义分组 ${field.group}`, '/fields');
    }
  }
  const relationships = parseRelationships(v, input['relationships'], '/relationships');

  if (v.hasError()) {
    return { ok: false, diagnostics: v.diagnostics };
  }

  const definition: DetailDefinition = {
    detail_id: detailId as string,
    entity_id: entityId as string,
    entity_fields: entityFields,
    field_permissions: permissions,
    fields,
    groups,
    relationships,
  };
  if (hasOwn(input, 'title')) {
    definition.title = input['title'] as string;
  }
  return { ok: true, definition, diagnostics: v.diagnostics };
}

export function resolveDetailFieldPermission(
  definition: DetailDefinition,
  field: DetailFieldDefinition,
): FieldPermissionLevel {
  const override = definition.field_permissions[field.field_id];
  if (override !== undefined) {
    return override;
  }
  if (field.permission !== undefined) {
    return field.permission;
  }
  const catalog = definition.entity_fields.find((item) => item.field_id === field.field_id);
  return catalog?.permission ?? 'edit';
}

export function resolveRelationFieldPermission(
  view: DetailRelationshipView,
  field: DetailFieldDefinition,
): FieldPermissionLevel {
  const override = view.field_permissions?.[field.field_id];
  if (override !== undefined) {
    return override;
  }
  return field.permission ?? 'edit';
}

export function isReadableDetailPermission(level: FieldPermissionLevel): boolean {
  return level !== 'hidden' && level !== 'write_only';
}

export function visibleDetailFields(definition: DetailDefinition): DetailFieldDefinition[] {
  return definition.fields.filter((field) => {
    return isReadableDetailPermission(resolveDetailFieldPermission(definition, field));
  });
}
