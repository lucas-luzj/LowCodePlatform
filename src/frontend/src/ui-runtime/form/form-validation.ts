import type { Diagnostic } from '../../shared/contracts';
import type {
  BqmFilterOperator,
  FieldConstraints,
  FieldType,
} from '../data-adapters';
import { isPlainRecord } from '../data-adapters';
import type {
  ChildRows,
  FormChildDefinition,
  FormDefinition,
  FormFieldDefinition,
  FormGroupDefinition,
  FormSubmitPayload,
  FormVisibilityCondition,
  FormVisibilityRule,
} from './types';

function isBlank(value: unknown): boolean {
  return value === undefined || value === null || (typeof value === 'string' && value.trim() === '');
}

function looseEquals(left: unknown, right: unknown): boolean {
  if (left === right) {
    return true;
  }
  if (left === null || left === undefined || right === null || right === undefined) {
    return false;
  }
  if (typeof left === 'boolean' || typeof right === 'boolean') {
    return Boolean(left) === Boolean(right);
  }
  return String(left) === String(right);
}

function toComparable(value: unknown): number | string | null {
  if (value === null || value === undefined) {
    return null;
  }
  if (typeof value === 'number') {
    return Number.isFinite(value) ? value : null;
  }
  if (typeof value === 'boolean') {
    return value ? 1 : 0;
  }
  const text = String(value);
  if (text.trim() !== '' && !Number.isNaN(Number(text))) {
    return Number(text);
  }
  return text;
}

function compareValues(left: unknown, right: unknown): number | null {
  const a = toComparable(left);
  const b = toComparable(right);
  if (a === null || b === null) {
    return null;
  }
  if (typeof a === 'number' && typeof b === 'number') {
    return a - b;
  }
  return String(a).localeCompare(String(b));
}

function evaluateCondition(condition: FormVisibilityCondition, values: Record<string, unknown>): boolean {
  const actual = values[condition.field_id];
  const operator: BqmFilterOperator = condition.operator;
  switch (operator) {
    case 'eq':
      return looseEquals(actual, condition.value);
    case 'ne':
      return !looseEquals(actual, condition.value);
    case 'gt': {
      const cmp = compareValues(actual, condition.value);
      return cmp !== null && cmp > 0;
    }
    case 'gte': {
      const cmp = compareValues(actual, condition.value);
      return cmp !== null && cmp >= 0;
    }
    case 'lt': {
      const cmp = compareValues(actual, condition.value);
      return cmp !== null && cmp < 0;
    }
    case 'lte': {
      const cmp = compareValues(actual, condition.value);
      return cmp !== null && cmp <= 0;
    }
    case 'contains':
      return actual !== undefined && actual !== null && String(actual).includes(String(condition.value ?? ''));
    case 'starts_with':
      return actual !== undefined && actual !== null && String(actual).startsWith(String(condition.value ?? ''));
    case 'in':
      return (condition.values ?? []).some((item) => looseEquals(actual, item));
    case 'not_in':
      return !(condition.values ?? []).some((item) => looseEquals(actual, item));
    case 'is_null':
      return isBlank(actual);
    case 'is_not_null':
      return !isBlank(actual);
    case 'between': {
      const values = condition.values ?? [];
      if (values.length !== 2) {
        return false;
      }
      const lower = compareValues(actual, values[0]);
      const upper = compareValues(actual, values[1]);
      return lower !== null && upper !== null && lower >= 0 && upper <= 0;
    }
    default:
      return false;
  }
}

export function evaluateVisibility(rule: FormVisibilityRule | undefined, values: Record<string, unknown>): boolean {
  if (!rule) {
    return true;
  }
  if (rule.conditions.length === 0) {
    return true;
  }
  if (rule.mode === 'any') {
    return rule.conditions.some((condition) => evaluateCondition(condition, values));
  }
  return rule.conditions.every((condition) => evaluateCondition(condition, values));
}

export function isFieldVisible(field: FormFieldDefinition, values: Record<string, unknown>): boolean {
  if (field.permission === 'hidden') {
    return false;
  }
  return evaluateVisibility(field.visible_when, values);
}

export function isGroupVisible(group: FormGroupDefinition, values: Record<string, unknown>): boolean {
  return evaluateVisibility(group.visible_when, values);
}

export function findGroup(definition: FormDefinition, groupId: string): FormGroupDefinition | undefined {
  return definition.groups.find((group) => group.group_id === groupId);
}

export function isFormFieldVisible(
  definition: FormDefinition,
  field: FormFieldDefinition,
  values: Record<string, unknown>,
): boolean {
  if (!isFieldVisible(field, values)) {
    return false;
  }
  if (field.group) {
    const group = findGroup(definition, field.group);
    if (group && !isGroupVisible(group, values)) {
      return false;
    }
  }
  return true;
}

export interface VisibleFieldGroup {
  group: FormGroupDefinition | null;
  fields: FormFieldDefinition[];
}

export function groupedVisibleFields(
  definition: FormDefinition,
  values: Record<string, unknown>,
): VisibleFieldGroup[] {
  const result: VisibleFieldGroup[] = [];
  for (const group of definition.groups) {
    if (!isGroupVisible(group, values)) {
      continue;
    }
    const fields = definition.fields.filter(
      (field) => field.group === group.group_id && isFieldVisible(field, values),
    );
    if (fields.length > 0) {
      result.push({ group, fields });
    }
  }
  const ungrouped = definition.fields.filter((field) => !field.group && isFieldVisible(field, values));
  if (ungrouped.length > 0) {
    result.push({ group: null, fields: ungrouped });
  }
  return result;
}

export function visibleChildFields(
  child: FormChildDefinition,
  rowValues: Record<string, unknown>,
): FormFieldDefinition[] {
  return child.fields.filter((field) => isFieldVisible(field, rowValues));
}

export function defaultsForFields(fields: FormFieldDefinition[]): Record<string, unknown> {
  const result: Record<string, unknown> = {};
  for (const field of fields) {
    if (field.permission === 'hidden') {
      continue;
    }
    if (field.default_value !== undefined) {
      result[field.field_id] = field.default_value;
    }
  }
  return result;
}

export function buildInitialValues(
  definition: FormDefinition,
  initialValues?: Record<string, unknown>,
): Record<string, unknown> {
  const result = defaultsForFields(definition.fields);
  if (initialValues) {
    for (const field of definition.fields) {
      if (field.permission === 'hidden') {
        continue;
      }
      if (Object.prototype.hasOwnProperty.call(initialValues, field.field_id)) {
        result[field.field_id] = initialValues[field.field_id];
      }
    }
  }
  return result;
}

export function createEmptyChildRow(child: FormChildDefinition): Record<string, unknown> {
  return defaultsForFields(child.fields);
}

export function buildInitialChildRows(
  definition: FormDefinition,
  initialChildRows?: ChildRows,
): ChildRows {
  const result: ChildRows = {};
  for (const child of definition.children) {
    const provided = initialChildRows?.[child.relationship_id];
    if (Array.isArray(provided)) {
      result[child.relationship_id] = provided.map((row) => ({
        ...defaultsForFields(child.fields),
        ...(isPlainRecord(row) ? row : {}),
      }));
      continue;
    }
    const rows: Array<Record<string, unknown>> = [];
    for (let index = 0; index < child.default_rows; index += 1) {
      rows.push(createEmptyChildRow(child));
    }
    result[child.relationship_id] = rows;
  }
  return result;
}

function pushError(errors: Record<string, string[]>, key: string, message: string): void {
  const existing = errors[key];
  if (existing) {
    if (!existing.includes(message)) {
      existing.push(message);
    }
  } else {
    errors[key] = [message];
  }
}

const EMAIL_PATTERN = /^[^\s@]+@[^\s@]+\.[^\s@]+$/;
const PHONE_PATTERN = /^[0-9+\-\s()]{5,32}$/;
const UUID_PATTERN = /^[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}$/;
const DATE_PATTERN = /^\d{4}-\d{2}-\d{2}$/;

function numericValue(value: unknown): number | null {
  if (typeof value === 'number') {
    return Number.isFinite(value) ? value : null;
  }
  if (typeof value === 'string' && value.trim() !== '') {
    const parsed = Number(value);
    return Number.isFinite(parsed) ? parsed : null;
  }
  return null;
}

function validateConstraints(
  field: FormFieldDefinition,
  value: unknown,
  key: string,
  errors: Record<string, string[]>,
): void {
  const constraints: FieldConstraints | undefined = field.constraints;
  if (!constraints) {
    return;
  }
  if (typeof value === 'string') {
    if (constraints.min_length !== undefined && value.length < constraints.min_length) {
      pushError(errors, key, `${field.label} 长度不能小于 ${constraints.min_length}`);
    }
    if (constraints.max_length !== undefined && value.length > constraints.max_length) {
      pushError(errors, key, `${field.label} 长度不能超过 ${constraints.max_length}`);
    }
    if (constraints.pattern) {
      try {
        const pattern = new RegExp(constraints.pattern);
        if (!pattern.test(value)) {
          pushError(errors, key, `${field.label} 格式不合法`);
        }
      } catch {
        // 定义中的 pattern 无法编译时不在客户端阻断，由服务端最终校验。
      }
    }
  }
  if (
    field.field_type === 'integer' ||
    field.field_type === 'decimal' ||
    field.field_type === 'money' ||
    field.field_type === 'quantity'
  ) {
    const numeric = numericValue(value);
    if (numeric !== null) {
      const min = numericValue(constraints.min);
      const max = numericValue(constraints.max);
      if (min !== null && numeric < min) {
        pushError(errors, key, `${field.label} 不能小于 ${min}`);
      }
      if (max !== null && numeric > max) {
        pushError(errors, key, `${field.label} 不能大于 ${max}`);
      }
    }
  }
}

function validateTypeValue(
  field: FormFieldDefinition,
  value: unknown,
  key: string,
  errors: Record<string, string[]>,
): void {
  const type: FieldType = field.field_type;
  switch (type) {
    case 'string':
    case 'phone':
    case 'email':
    case 'file':
    case 'reference':
    case 'uuid':
    case 'date':
    case 'datetime': {
      if (typeof value !== 'string') {
        pushError(errors, key, `${field.label} 必须为字符串`);
        return;
      }
      if (type === 'email' && !EMAIL_PATTERN.test(value)) {
        pushError(errors, key, `${field.label} 邮箱格式不合法`);
      }
      if (type === 'phone' && !PHONE_PATTERN.test(value)) {
        pushError(errors, key, `${field.label} 电话格式不合法`);
      }
      if (type === 'uuid' && !UUID_PATTERN.test(value)) {
        pushError(errors, key, `${field.label} 必须为合法 UUID`);
      }
      if (type === 'date' && (!DATE_PATTERN.test(value) || Number.isNaN(Date.parse(value)))) {
        pushError(errors, key, `${field.label} 日期格式不合法`);
      }
      if (type === 'datetime' && Number.isNaN(Date.parse(value))) {
        pushError(errors, key, `${field.label} 日期时间格式不合法`);
      }
      break;
    }
    case 'integer': {
      const numeric = numericValue(value);
      if (numeric === null || !Number.isInteger(numeric)) {
        pushError(errors, key, `${field.label} 必须为整数`);
      }
      break;
    }
    case 'decimal':
    case 'quantity': {
      if (numericValue(value) === null) {
        pushError(errors, key, `${field.label} 必须为数字`);
      }
      break;
    }
    case 'money': {
      if (isPlainRecord(value)) {
        if (numericValue(value['amount']) === null) {
          pushError(errors, key, `${field.label} 金额不合法`);
        }
      } else if (numericValue(value) === null) {
        pushError(errors, key, `${field.label} 必须为金额`);
      }
      break;
    }
    case 'boolean': {
      if (typeof value !== 'boolean') {
        pushError(errors, key, `${field.label} 必须为布尔值`);
      }
      break;
    }
    case 'enum': {
      const options = field.options;
      if (options && options.length > 0 && !options.includes(String(value))) {
        pushError(errors, key, `${field.label} 取值不在允许范围内`);
      }
      break;
    }
    case 'array': {
      if (Array.isArray(value)) {
        break;
      }
      if (typeof value === 'string') {
        try {
          const parsed: unknown = JSON.parse(value);
          if (Array.isArray(parsed)) {
            break;
          }
        } catch {
          // fallthrough
        }
      }
      pushError(errors, key, `${field.label} 必须为数组`);
      break;
    }
    case 'object': {
      if (isPlainRecord(value)) {
        break;
      }
      if (typeof value === 'string') {
        try {
          const parsed: unknown = JSON.parse(value);
          if (isPlainRecord(parsed)) {
            break;
          }
        } catch {
          // fallthrough
        }
      }
      pushError(errors, key, `${field.label} 必须为对象`);
      break;
    }
    default:
      break;
  }
  validateConstraints(field, value, key, errors);
}

function validateFieldValue(
  field: FormFieldDefinition,
  value: unknown,
  key: string,
  errors: Record<string, string[]>,
): void {
  if (field.permission === 'hidden' || field.readonly) {
    return;
  }
  if (isBlank(value)) {
    if (field.required) {
      pushError(errors, key, `${field.label} 为必填项`);
    }
    return;
  }
  validateTypeValue(field, value, key, errors);
}

export interface FormValidationResult {
  valid: boolean;
  errors: Record<string, string[]>;
}

export function validateFormValues(
  definition: FormDefinition,
  values: Record<string, unknown>,
  childRows: ChildRows,
): FormValidationResult {
  const errors: Record<string, string[]> = {};
  for (const group of definition.groups) {
    if (!isGroupVisible(group, values)) {
      continue;
    }
    const fields = definition.fields.filter((field) => field.group === group.group_id);
    for (const field of fields) {
      if (!isFieldVisible(field, values)) {
        continue;
      }
      validateFieldValue(field, values[field.field_id], field.field_id, errors);
    }
  }
  for (const field of definition.fields) {
    if (field.group) {
      continue;
    }
    if (!isFieldVisible(field, values)) {
      continue;
    }
    validateFieldValue(field, values[field.field_id], field.field_id, errors);
  }
  for (const child of definition.children) {
    const rows = childRows[child.relationship_id] ?? [];
    if (rows.length < child.min_rows) {
      pushError(errors, child.relationship_id, `至少需要 ${child.min_rows} 行明细`);
    }
    if (rows.length > child.max_rows) {
      pushError(errors, child.relationship_id, `最多允许 ${child.max_rows} 行明细`);
    }
    for (const [index, row] of rows.entries()) {
      for (const field of child.fields) {
        if (!isFieldVisible(field, row)) {
          continue;
        }
        validateFieldValue(field, row[field.field_id], `${child.relationship_id}[${index}].${field.field_id}`, errors);
      }
    }
  }
  return { valid: Object.keys(errors).length === 0, errors };
}

export function buildRecordPayload(
  definition: FormDefinition,
  values: Record<string, unknown>,
  childRows: ChildRows,
): FormSubmitPayload {
  const data: Record<string, unknown> = {};
  for (const field of definition.fields) {
    if (field.permission === 'hidden' || field.readonly) {
      continue;
    }
    if (!isFormFieldVisible(definition, field, values)) {
      continue;
    }
    const value = values[field.field_id];
    if (value !== undefined) {
      data[field.field_id] = value;
    }
  }
  const payload: FormSubmitPayload = { data };
  const children: Record<string, Array<Record<string, unknown>>> = {};
  for (const child of definition.children) {
    const rows = childRows[child.relationship_id] ?? [];
    if (rows.length === 0) {
      continue;
    }
    const builtRows: Array<Record<string, unknown>> = [];
    for (const row of rows) {
      const builtRow: Record<string, unknown> = {};
      for (const field of child.fields) {
        if (field.permission === 'hidden' || field.readonly) {
          continue;
        }
        if (!isFieldVisible(field, row)) {
          continue;
        }
        const value = row[field.field_id];
        if (value !== undefined) {
          builtRow[field.field_id] = value;
        }
      }
      builtRows.push(builtRow);
    }
    if (builtRows.length > 0) {
      children[child.relationship_id] = builtRows;
    }
  }
  if (Object.keys(children).length > 0) {
    payload.children = children;
  }
  return payload;
}

export function buildUpdateData(
  definition: FormDefinition,
  values: Record<string, unknown>,
): Record<string, unknown> {
  return buildRecordPayload(definition, values, {}).data;
}

export interface MappedDiagnostics {
  fieldErrors: Record<string, Diagnostic[]>;
  general: Diagnostic[];
}

function normalizeDiagnosticPath(rawPath: string): string {
  return rawPath.replace(/^\/+/, '').replace(/^\//, '');
}

export function diagnosticPathToFieldPath(rawPath: string | undefined): string | null {
  if (!rawPath) {
    return null;
  }
  const path = normalizeDiagnosticPath(rawPath);
  const masterMatch = /^data[./](.+)$/.exec(path);
  if (masterMatch && masterMatch[1]) {
    return masterMatch[1];
  }
  const childBracket = /^children[./]([a-z][a-z0-9_]*)\[(\d+)\](?:[./](.+))?$/.exec(path);
  if (childBracket && childBracket[1] && childBracket[2]) {
    const rel = childBracket[1];
    const index = childBracket[2];
    let field = childBracket[3];
    if (field) {
      field = field.replace(/^data[./]/, '');
    }
    return field ? `${rel}[${index}].${field}` : `${rel}[${index}]`;
  }
  const childSlash = /^children[./]([a-z][a-z0-9_]*)[./](\d+)(?:[./](.+))?$/.exec(path);
  if (childSlash && childSlash[1] && childSlash[2]) {
    const rel = childSlash[1];
    const index = childSlash[2];
    let field = childSlash[3];
    if (field) {
      field = field.replace(/^data[./]/, '');
    }
    return field ? `${rel}[${index}].${field}` : `${rel}[${index}]`;
  }
  if (/^[a-z][a-z0-9_]{0,149}$/.test(path)) {
    return path;
  }
  return null;
}

export function mapServerDiagnostics(
  diagnostics: Diagnostic[],
  definition: FormDefinition,
): MappedDiagnostics {
  const fieldErrors: Record<string, Diagnostic[]> = {};
  const general: Diagnostic[] = [];
  const masterFieldIds = new Set(definition.fields.map((field) => field.field_id));
  for (const diagnostic of diagnostics) {
    const fieldPath = diagnosticPathToFieldPath(diagnostic.path);
    if (fieldPath) {
      const rootField = fieldPath.split('.')[0] ?? fieldPath;
      const isChildPath = fieldPath.includes('[');
      if (isChildPath || masterFieldIds.has(rootField)) {
        const existing = fieldErrors[fieldPath];
        if (existing) {
          existing.push(diagnostic);
        } else {
          fieldErrors[fieldPath] = [diagnostic];
        }
        continue;
      }
    }
    general.push(diagnostic);
  }
  return { fieldErrors, general };
}
