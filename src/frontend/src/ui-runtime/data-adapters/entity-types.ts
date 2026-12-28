/**
 * 前端侧实体字段定义视图：字段元数据来源于已发布的 A-1 Definition，
 * 字段权限级别来源于服务端授权结果。此处仅做声明式数据建模，
 * 不包含任何可执行逻辑。
 */

export const FIELD_TYPES = [
  'string',
  'integer',
  'decimal',
  'boolean',
  'date',
  'datetime',
  'uuid',
  'enum',
  'money',
  'quantity',
  'reference',
  'phone',
  'email',
  'file',
  'array',
  'object',
] as const;

export type FieldType = (typeof FIELD_TYPES)[number];

export const FIELD_PERMISSION_LEVELS = ['hidden', 'write_only', 'masked', 'read', 'edit'] as const;

export type FieldPermissionLevel = (typeof FIELD_PERMISSION_LEVELS)[number];

export interface FieldConstraints {
  min_length?: number;
  max_length?: number;
  pattern?: string;
  min?: number | string;
  max?: number | string;
  nullable?: boolean;
}

export interface FieldTypeConfig {
  values?: string[];
  target_entity_id?: string;
  currency?: string;
  precision?: number;
  scale?: number;
  rounding?: string;
  unit?: string;
  [key: string]: unknown;
}

export interface FieldDefinition {
  field_id: string;
  name?: string;
  description?: string | null;
  type: FieldType;
  required?: boolean;
  readonly?: boolean;
  unique?: boolean;
  default?: unknown;
  constraints?: FieldConstraints;
  type_config?: FieldTypeConfig;
  /** 由授权元数据携带的字段权限级别；缺省视为可读。 */
  permission?: FieldPermissionLevel;
}

export const FIELD_ID_PATTERN = /^[a-z][a-z0-9_]{0,149}$/;
export const ENTITY_ID_PATTERN = /^[a-z][a-z0-9_]{0,149}$/;
export const ENTITY_CODE_PATTERN = /^[A-Za-z][A-Za-z0-9_]{0,149}$/;
export const ALIAS_PATTERN = /^[a-z][a-z0-9_]{0,63}$/;
export const SHORT_ID_PATTERN = /^[a-z][a-z0-9_]{0,99}$/;

export function isFieldType(value: unknown): value is FieldType {
  return typeof value === 'string' && (FIELD_TYPES as readonly string[]).includes(value);
}

export function isFieldPermissionLevel(value: unknown): value is FieldPermissionLevel {
  return typeof value === 'string' && (FIELD_PERMISSION_LEVELS as readonly string[]).includes(value);
}

export function isReadablePermission(level: FieldPermissionLevel | undefined): boolean {
  return level !== 'hidden' && level !== 'write_only';
}

export function isWritablePermission(level: FieldPermissionLevel | undefined): boolean {
  return level !== 'hidden';
}

export function resolveFieldPermission(
  field: Pick<FieldDefinition, 'field_id' | 'permission'>,
  overrides?: Record<string, FieldPermissionLevel>,
): FieldPermissionLevel {
  const override = overrides?.[field.field_id];
  if (override !== undefined) {
    return override;
  }
  return field.permission ?? 'edit';
}

export function isProjectableField(
  field: Pick<FieldDefinition, 'field_id' | 'permission'>,
  overrides?: Record<string, FieldPermissionLevel>,
): boolean {
  return isReadablePermission(resolveFieldPermission(field, overrides));
}

export function fieldLabel(field: Pick<FieldDefinition, 'field_id' | 'name'>): string {
  const name = typeof field.name === 'string' ? field.name.trim() : '';
  return name.length > 0 ? name : field.field_id;
}

export function isPlainRecord(value: unknown): value is Record<string, unknown> {
  return typeof value === 'object' && value !== null && !Array.isArray(value);
}

export function cloneJsonValue<T>(value: T): T {
  if (Array.isArray(value)) {
    return value.map((item) => cloneJsonValue(item)) as unknown as T;
  }
  if (isPlainRecord(value)) {
    const result: Record<string, unknown> = {};
    for (const [key, child] of Object.entries(value)) {
      result[key] = cloneJsonValue(child);
    }
    return result as T;
  }
  return value;
}
