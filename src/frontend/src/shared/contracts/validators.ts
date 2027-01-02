import type { Diagnostic, DiagnosticSeverity, ValidationResult } from './types';
import { SUPPORTED_RUNTIME_ABI, UI_SCHEMA_VERSION, RENDER_PLAN_VERSION } from './types';

type Obj = Record<string, unknown>;

export const FORBIDDEN_FIELD_NAMES: ReadonlySet<string> = new Set([
  'sql',
  'raw_sql',
  'query_sql',
  'query_text',
  'statement',
  'script',
  'scripts',
  'javascript',
  'js',
  'source_code',
  'handler',
  'handlers',
  'implementation',
  'eval',
  'function_body',
  'vue',
  'vue_component',
  'sfc',
  'component_source',
  'template',
  'render_function',
  'expression',
  'expression_text',
  'raw_expression',
]);

const PAGE_ID = /^[a-z][a-z0-9_]{0,149}$/;
const SHORT_ID = /^[a-z][a-z0-9_]{0,99}$/;
const COMPONENT_ID = /^[a-z][a-z0-9_.-]{0,149}$/;
const RESOURCE_ID = /^[a-z][a-z0-9_.-]{0,149}$/;
const SEMVER = /^\d+\.\d+\.\d+$/;
const ABI_VERSION = /^\d+\.\d+$/;
const HASH = /^sha256:[a-f0-9]{64}$/;
const NODE_ID = /^[a-zA-Z][a-zA-Z0-9_-]{0,99}$/;
const CONTEXT_PATH = /^[a-zA-Z_][a-zA-Z0-9_.]{0,199}$/;
const ROUTE_PATH = /^\/[a-z0-9_\-/:]*$/;
const TARGET_REF = /^[a-zA-Z][a-zA-Z0-9_.-]{0,99}$/;
const PARAM_NAME = /^[a-z][a-z0-9_]{0,63}$/;
const INPUT_TARGET = /^[a-zA-Z_][a-zA-Z0-9_.]{0,99}$/;
const CAPABILITY = /^[a-z][a-z0-9_.:-]{0,149}$/;
const ERROR_CODE = /^[A-Z][A-Z0-9_]{1,99}$/;
const PROP_NAME = /^[a-zA-Z_][a-zA-Z0-9_]{0,63}$/;
const REGISTRY_KEY = /^[a-z][a-z0-9_.:@-]{0,199}$/;
const THEME_NAME = /^[a-z][a-z0-9_-]{0,63}$/;
const BASIS_VALUE = /^(auto|\d+(\.\d+)?(px|rem|em|%))$/;
const SIGN_KEY_ID = /^[a-zA-Z0-9_.:-]{1,100}$/;
const SIGN_VALUE = /^[A-Za-z0-9+/=_-]{16,}$/;
const ENDPOINT = /^(https:\/\/|\/)[^\s]*$/;
const MAX_LAYOUT_DEPTH = 32;
const MAX_ACTION_DEPTH = 8;
const MAX_PROP_TYPE_DEPTH = 8;
const MAX_PROP_VALUE_DEPTH = 16;

const LAYOUT_TYPES = ['stack', 'grid', 'flex', 'component'] as const;
const STACK_PROP_KEYS = ['direction', 'gap', 'padding', 'align', 'justify', 'wrap'] as const;
const GRID_PROP_KEYS = ['columns', 'gap', 'row_gap', 'padding', 'align', 'min_column_width'] as const;
const FLEX_PROP_KEYS = [
  'direction',
  'wrap',
  'justify',
  'align',
  'gap',
  'padding',
  'grow',
  'shrink',
  'basis',
] as const;
const ACTION_TYPES = [
  'navigation',
  'selection',
  'input',
  'command',
  'presentation',
  'composition',
] as const;
const BREAKPOINTS = ['sm', 'md', 'lg', 'xl'] as const;
const CONTEXT_SOURCES = [
  'current_user',
  'current_department',
  'page',
  'route',
  'view',
  'record',
  'selection',
  'form_state',
] as const;
const TRIGGER_TYPES = [
  'click',
  'submit',
  'change',
  'blur',
  'load',
  'selection_change',
  'row_action',
  'key',
] as const;
const TONES = ['info', 'success', 'warning', 'error'] as const;
const PERMISSIONS = [
  'render',
  'input',
  'focus',
  'clipboard_read',
  'clipboard_write',
  'download',
  'drag',
] as const;
const CAPABILITIES = [
  'container',
  'display',
  'input',
  'selection',
  'date',
  'overlay',
  'tabs',
  'data_display',
  'data_list',
  'pagination',
  'state',
  'picker',
  'tag',
  'money',
  'attachment',
  'navigation',
  'feedback',
] as const;
const PROP_TYPES = [
  'string',
  'number',
  'integer',
  'boolean',
  'enum',
  'array',
  'object',
  'union',
] as const;
const PROP_FORMATS = [
  'plain_text',
  'multiline_text',
  'date',
  'date_time',
  'time',
  'decimal',
  'money',
  'uri',
  'identifier',
] as const;
const SIGNATURE_ALGORITHMS = ['ed25519', 'ecdsa-p256-sha256', 'rsa-pss-sha256'] as const;

function isObj(value: unknown): value is Obj {
  return typeof value === 'object' && value !== null && !Array.isArray(value);
}

function isScalar(value: unknown): boolean {
  return value === null || typeof value === 'string' || typeof value === 'number' || typeof value === 'boolean';
}

function hasOwn(obj: Obj, key: string): boolean {
  return Object.prototype.hasOwnProperty.call(obj, key);
}

function isOneOf<T extends string>(value: unknown, allowed: readonly T[]): value is T {
  return typeof value === 'string' && (allowed as readonly string[]).includes(value);
}

class Validator {
  readonly diagnostics: Diagnostic[] = [];
  private readonly source: string;

  constructor(source: string) {
    this.source = source;
  }

  error(code: string, message: string, path: string): void {
    this.diagnostics.push({ severity: 'error', code, message, path, source: this.source });
  }

  result(): ValidationResult {
    return {
      valid: !this.diagnostics.some((d) => d.severity === 'error'),
      diagnostics: this.diagnostics,
    };
  }
}

interface StringOptions {
  pattern?: RegExp;
  patternName?: string;
  minLength?: number;
  maxLength?: number;
  enum?: readonly string[];
}

function checkString(
  value: unknown,
  label: string,
  path: string,
  v: Validator,
  options: StringOptions = {},
): string | undefined {
  if (typeof value !== 'string') {
    v.error('INVALID_TYPE', `${label} 必须为字符串`, path);
    return undefined;
  }
  if (options.minLength !== undefined && value.length < options.minLength) {
    v.error('VALUE_TOO_SHORT', `${label} 长度不能小于 ${options.minLength}`, path);
  }
  if (options.maxLength !== undefined && value.length > options.maxLength) {
    v.error('VALUE_TOO_LONG', `${label} 长度不能超过 ${options.maxLength}`, path);
  }
  if (options.pattern && !options.pattern.test(value)) {
    v.error('INVALID_FORMAT', `${label} 格式不合法${options.patternName ? `（${options.patternName}）` : ''}`, path);
  }
  if (options.enum && !options.enum.includes(value)) {
    v.error('INVALID_ENUM', `${label} 取值不在允许范围内`, path);
  }
  return value;
}

function requireString(
  obj: Obj,
  key: string,
  path: string,
  v: Validator,
  options: StringOptions = {},
): string | undefined {
  const childPath = `${path}/${key}`;
  if (!hasOwn(obj, key) || obj[key] === undefined) {
    v.error('MISSING_FIELD', `缺少必填字段 ${key}`, childPath);
    return undefined;
  }
  return checkString(obj[key], `字段 ${key}`, childPath, v, options);
}

function optionalString(
  obj: Obj,
  key: string,
  path: string,
  v: Validator,
  options: StringOptions = {},
): string | undefined {
  if (!hasOwn(obj, key) || obj[key] === undefined) {
    return undefined;
  }
  return checkString(obj[key], `字段 ${key}`, `${path}/${key}`, v, options);
}

interface IntOptions {
  min?: number;
  max?: number;
}

function checkInteger(value: unknown, label: string, path: string, v: Validator, options: IntOptions = {}): void {
  if (typeof value !== 'number' || !Number.isInteger(value)) {
    v.error('INVALID_TYPE', `${label} 必须为整数`, path);
    return;
  }
  if (options.min !== undefined && value < options.min) {
    v.error('VALUE_OUT_OF_RANGE', `${label} 不能小于 ${options.min}`, path);
  }
  if (options.max !== undefined && value > options.max) {
    v.error('VALUE_OUT_OF_RANGE', `${label} 不能大于 ${options.max}`, path);
  }
}

function requireInteger(obj: Obj, key: string, path: string, v: Validator, options: IntOptions = {}): number | undefined {
  const childPath = `${path}/${key}`;
  if (!hasOwn(obj, key) || obj[key] === undefined) {
    v.error('MISSING_FIELD', `缺少必填字段 ${key}`, childPath);
    return undefined;
  }
  const value = obj[key];
  checkInteger(value, `字段 ${key}`, childPath, v, options);
  return typeof value === 'number' && Number.isInteger(value) ? value : undefined;
}

function optionalInteger(obj: Obj, key: string, path: string, v: Validator, options: IntOptions = {}): void {
  if (!hasOwn(obj, key) || obj[key] === undefined) {
    return;
  }
  checkInteger(obj[key], `字段 ${key}`, `${path}/${key}`, v, options);
}

function checkNumber(
  value: unknown,
  label: string,
  path: string,
  v: Validator,
  options: { min?: number; max?: number } = {},
): void {
  if (typeof value !== 'number' || Number.isNaN(value)) {
    v.error('INVALID_TYPE', `${label} 必须为数字`, path);
    return;
  }
  if (options.min !== undefined && value < options.min) {
    v.error('VALUE_OUT_OF_RANGE', `${label} 不能小于 ${options.min}`, path);
  }
  if (options.max !== undefined && value > options.max) {
    v.error('VALUE_OUT_OF_RANGE', `${label} 不能大于 ${options.max}`, path);
  }
}

function optionalBoolean(obj: Obj, key: string, path: string, v: Validator): void {
  if (!hasOwn(obj, key) || obj[key] === undefined) {
    return;
  }
  if (typeof obj[key] !== 'boolean') {
    v.error('INVALID_TYPE', `字段 ${key} 必须为布尔值`, `${path}/${key}`);
  }
}

function requireBoolean(obj: Obj, key: string, path: string, v: Validator): void {
  if (!hasOwn(obj, key) || obj[key] === undefined) {
    v.error('MISSING_FIELD', `缺少必填字段 ${key}`, `${path}/${key}`);
    return;
  }
  if (typeof obj[key] !== 'boolean') {
    v.error('INVALID_TYPE', `字段 ${key} 必须为布尔值`, `${path}/${key}`);
  }
}

function requireObject(obj: Obj, key: string, path: string, v: Validator): Obj | undefined {
  const childPath = `${path}/${key}`;
  if (!hasOwn(obj, key) || obj[key] === undefined) {
    v.error('MISSING_FIELD', `缺少必填字段 ${key}`, childPath);
    return undefined;
  }
  const value = obj[key];
  if (!isObj(value)) {
    v.error('INVALID_TYPE', `字段 ${key} 必须为对象`, childPath);
    return undefined;
  }
  return value;
}

function optionalObject(obj: Obj, key: string, path: string, v: Validator): Obj | undefined {
  if (!hasOwn(obj, key) || obj[key] === undefined) {
    return undefined;
  }
  const value = obj[key];
  if (!isObj(value)) {
    v.error('INVALID_TYPE', `字段 ${key} 必须为对象`, `${path}/${key}`);
    return undefined;
  }
  return value;
}

function requireArray(obj: Obj, key: string, path: string, v: Validator): unknown[] | undefined {
  const childPath = `${path}/${key}`;
  if (!hasOwn(obj, key) || obj[key] === undefined) {
    v.error('MISSING_FIELD', `缺少必填字段 ${key}`, childPath);
    return undefined;
  }
  const value = obj[key];
  if (!Array.isArray(value)) {
    v.error('INVALID_TYPE', `字段 ${key} 必须为数组`, childPath);
    return undefined;
  }
  return value;
}

function optionalArray(obj: Obj, key: string, path: string, v: Validator): unknown[] | undefined {
  if (!hasOwn(obj, key) || obj[key] === undefined) {
    return undefined;
  }
  const value = obj[key];
  if (!Array.isArray(value)) {
    v.error('INVALID_TYPE', `字段 ${key} 必须为数组`, `${path}/${key}`);
    return undefined;
  }
  return value;
}

function checkAllowedKeys(obj: Obj, allowed: readonly string[], path: string, v: Validator): void {
  for (const key of Object.keys(obj)) {
    if (!allowed.includes(key) && !FORBIDDEN_FIELD_NAMES.has(key.toLowerCase())) {
      v.error('UNKNOWN_FIELD', `不允许的字段 ${key}`, `${path}/${key}`);
    }
  }
}

function scanForbidden(value: unknown, path: string, v: Validator): void {
  if (Array.isArray(value)) {
    for (const [index, item] of value.entries()) {
      scanForbidden(item, `${path}/${index}`, v);
    }
    return;
  }
  if (!isObj(value)) {
    return;
  }
  for (const [key, child] of Object.entries(value)) {
    const childPath = `${path}/${key}`;
    if (FORBIDDEN_FIELD_NAMES.has(key.toLowerCase())) {
      v.error('FORBIDDEN_FIELD', `禁止的可执行/源码字段 ${key}`, childPath);
    }
    scanForbidden(child, childPath, v);
  }
}

function validateUniqueStrings(
  list: unknown[],
  label: string,
  path: string,
  v: Validator,
  pattern: RegExp,
  allowed?: readonly string[],
): void {
  const seen = new Set<string>();
  for (const [index, item] of list.entries()) {
    const itemPath = `${path}/${index}`;
    if (typeof item !== 'string') {
      v.error('INVALID_TYPE', `${label} 项必须为字符串`, itemPath);
      continue;
    }
    if (!pattern.test(item)) {
      v.error('INVALID_FORMAT', `${label} 项格式不合法`, itemPath);
    }
    if (allowed && !allowed.includes(item)) {
      v.error('INVALID_ENUM', `${label} 项取值不在允许范围内`, itemPath);
    }
    if (seen.has(item)) {
      v.error('DUPLICATE_VALUE', `${label} 存在重复项 ${item}`, itemPath);
    }
    seen.add(item);
  }
}

/* ------------------------------------------------------------------ */
/* Shared definitions                                                  */
/* ------------------------------------------------------------------ */

function validateConditionRef(raw: unknown, path: string, v: Validator): void {
  if (!isObj(raw)) {
    v.error('INVALID_TYPE', 'condition 必须为受限表达式引用对象', path);
    return;
  }
  checkAllowedKeys(raw, ['expression_id', 'expression_version', 'arguments'], path, v);
  requireString(raw, 'expression_id', path, v, { pattern: PAGE_ID, patternName: 'expression_id' });
  optionalInteger(raw, 'expression_version', path, v, { min: 1 });
  const args = optionalObject(raw, 'arguments', path, v);
  if (args) {
    for (const [name, value] of Object.entries(args)) {
      if (typeof value !== 'string' || !CONTEXT_PATH.test(value)) {
        v.error('INVALID_FORMAT', `条件参数 ${name} 必须为上下文路径`, `${path}/arguments/${name}`);
      }
    }
  }
}

function validateContext(raw: unknown, path: string, v: Validator): void {
  if (!isObj(raw)) {
    v.error('INVALID_TYPE', 'context 必须为对象', path);
    return;
  }
  checkAllowedKeys(raw, ['slots'], path, v);
  const slots = requireArray(raw, 'slots', path, v);
  if (!slots) {
    return;
  }
  if (slots.length > 50) {
    v.error('VALUE_OUT_OF_RANGE', 'context.slots 数量不能超过 50', `${path}/slots`);
  }
  for (const [index, slot] of slots.entries()) {
    const slotPath = `${path}/slots/${index}`;
    if (!isObj(slot)) {
      v.error('INVALID_TYPE', '上下文槽位必须为对象', slotPath);
      continue;
    }
    checkAllowedKeys(slot, ['name', 'source', 'path', 'required'], slotPath, v);
    requireString(slot, 'name', slotPath, v, { pattern: PARAM_NAME, patternName: 'context slot name' });
    requireString(slot, 'source', slotPath, v, { enum: CONTEXT_SOURCES });
    optionalString(slot, 'path', slotPath, v, { pattern: CONTEXT_PATH, patternName: 'context path' });
    optionalBoolean(slot, 'required', slotPath, v);
  }
}

function validateParameters(raw: unknown, path: string, v: Validator): void {
  if (!Array.isArray(raw)) {
    v.error('INVALID_TYPE', 'parameters 必须为数组', path);
    return;
  }
  if (raw.length > 50) {
    v.error('VALUE_OUT_OF_RANGE', 'parameters 数量不能超过 50', path);
  }
  for (const [index, item] of raw.entries()) {
    const itemPath = `${path}/${index}`;
    if (!isObj(item)) {
      v.error('INVALID_TYPE', '参数映射必须为对象', itemPath);
      continue;
    }
    checkAllowedKeys(item, ['name', 'source', 'path', 'value'], itemPath, v);
    requireString(item, 'name', itemPath, v, { pattern: PARAM_NAME, patternName: 'parameter name' });
    const source = requireString(item, 'source', itemPath, v, { enum: ['context', 'literal'] });
    if (source === 'literal') {
      if (!hasOwn(item, 'value') || !isScalar(item['value'])) {
        v.error('MISSING_FIELD', 'literal 参数必须提供标量 value', `${itemPath}/value`);
      }
    } else if (source === 'context') {
      requireString(item, 'path', itemPath, v, { pattern: CONTEXT_PATH, patternName: 'context path' });
    }
  }
}

function validatePagination(raw: unknown, path: string, v: Validator): void {
  if (!isObj(raw)) {
    v.error('INVALID_TYPE', 'pagination 必须为对象', path);
    return;
  }
  checkAllowedKeys(raw, ['mode', 'page_size'], path, v);
  requireString(raw, 'mode', path, v, { enum: ['offset', 'cursor'] });
  requireInteger(raw, 'page_size', path, v, { min: 1, max: 200 });
}

function validateSort(raw: unknown, path: string, v: Validator): void {
  if (!Array.isArray(raw)) {
    v.error('INVALID_TYPE', 'sort 必须为数组', path);
    return;
  }
  for (const [index, item] of raw.entries()) {
    const itemPath = `${path}/${index}`;
    if (!isObj(item)) {
      v.error('INVALID_TYPE', '排序项必须为对象', itemPath);
      continue;
    }
    checkAllowedKeys(item, ['field_id', 'direction'], itemPath, v);
    requireString(item, 'field_id', itemPath, v, { pattern: PAGE_ID, patternName: 'field_id' });
    requireString(item, 'direction', itemPath, v, { enum: ['asc', 'desc'] });
  }
}

function validateSelection(raw: unknown, path: string, v: Validator): void {
  if (!isObj(raw)) {
    v.error('INVALID_TYPE', 'selection 必须为对象', path);
    return;
  }
  checkAllowedKeys(raw, ['mode'], path, v);
  requireString(raw, 'mode', path, v, { enum: ['none', 'single', 'multiple'] });
}

function validateDataSource(raw: unknown, path: string, v: Validator): void {
  if (!isObj(raw)) {
    v.error('INVALID_TYPE', '数据绑定 source 必须为对象', path);
    return;
  }
  const type = raw['type'];
  if (type === 'bqm_query') {
    checkAllowedKeys(raw, ['type', 'query_id', 'query_version'], path, v);
    requireString(raw, 'query_id', path, v, { pattern: PAGE_ID, patternName: 'query_id' });
    requireInteger(raw, 'query_version', path, v, { min: 1 });
  } else if (type === 'readonly_resource') {
    checkAllowedKeys(raw, ['type', 'resource_id', 'resource_version'], path, v);
    requireString(raw, 'resource_id', path, v, { pattern: RESOURCE_ID, patternName: 'resource_id' });
    optionalInteger(raw, 'resource_version', path, v, { min: 1 });
  } else {
    v.error('INVALID_BINDING_SOURCE', '数据绑定 source.type 仅允许 bqm_query 或 readonly_resource', `${path}/type`);
  }
}

function validateDataBinding(raw: unknown, path: string, v: Validator): void {
  if (!isObj(raw)) {
    v.error('INVALID_TYPE', 'data_source 必须为对象', path);
    return;
  }
  checkAllowedKeys(raw, ['binding_id', 'source', 'parameters', 'pagination', 'sort', 'selection'], path, v);
  requireString(raw, 'binding_id', path, v, { pattern: SHORT_ID, patternName: 'binding_id' });
  const source = requireObject(raw, 'source', path, v);
  if (source) {
    validateDataSource(source, `${path}/source`, v);
  }
  const parameters = optionalArray(raw, 'parameters', path, v);
  if (parameters) {
    validateParameters(parameters, `${path}/parameters`, v);
  }
  const pagination = optionalObject(raw, 'pagination', path, v);
  if (pagination) {
    validatePagination(pagination, `${path}/pagination`, v);
  }
  const sort = optionalArray(raw, 'sort', path, v);
  if (sort) {
    validateSort(sort, `${path}/sort`, v);
  }
  const selection = optionalObject(raw, 'selection', path, v);
  if (selection) {
    validateSelection(selection, `${path}/selection`, v);
  }
}

/* ------------------------------------------------------------------ */
/* Layout & Component Reference                                        */
/* ------------------------------------------------------------------ */

function validateJsonValue(value: unknown, path: string, v: Validator, depth: number): void {
  if (depth > MAX_PROP_VALUE_DEPTH) {
    v.error('PROP_VALUE_TOO_DEEP', '组件属性嵌套层级过深', path);
    return;
  }
  if (isScalar(value)) {
    return;
  }
  if (Array.isArray(value)) {
    for (const [index, item] of value.entries()) {
      validateJsonValue(item, `${path}/${index}`, v, depth + 1);
    }
    return;
  }
  if (isObj(value)) {
    for (const [key, child] of Object.entries(value)) {
      if (!PROP_NAME.test(key)) {
        v.error('INVALID_FORMAT', `属性名 ${key} 格式不合法`, `${path}/${key}`);
      }
      validateJsonValue(child, `${path}/${key}`, v, depth + 1);
    }
    return;
  }
  v.error('INVALID_PROP_VALUE', '组件属性值必须为可序列化 JSON 数据', path);
}

function validateResponsive(raw: unknown, path: string, v: Validator): void {
  if (!Array.isArray(raw)) {
    v.error('INVALID_TYPE', 'responsive 必须为数组', path);
    return;
  }
  if (raw.length > 4) {
    v.error('VALUE_OUT_OF_RANGE', 'responsive 覆盖项不能超过 4 个', path);
  }
  for (const [index, item] of raw.entries()) {
    const itemPath = `${path}/${index}`;
    if (!isObj(item)) {
      v.error('INVALID_TYPE', 'responsive 覆盖项必须为对象', itemPath);
      continue;
    }
    checkAllowedKeys(item, ['breakpoint', 'hidden', 'props'], itemPath, v);
    requireString(item, 'breakpoint', itemPath, v, { enum: BREAKPOINTS });
    optionalBoolean(item, 'hidden', itemPath, v);
    const props = optionalObject(item, 'props', itemPath, v);
    if (props) {
      for (const [key, value] of Object.entries(props)) {
        if (!PROP_NAME.test(key)) {
          v.error('INVALID_FORMAT', `响应式属性名 ${key} 格式不合法`, `${itemPath}/props/${key}`);
        }
        validateJsonValue(value, `${itemPath}/props/${key}`, v, 0);
      }
    }
  }
}

function validateLayoutProps(type: string, props: Obj, path: string, v: Validator): void {
  if (type === 'stack') {
    checkAllowedKeys(props, STACK_PROP_KEYS, path, v);
    optionalString(props, 'direction', path, v, { enum: ['vertical', 'horizontal'] });
    optionalInteger(props, 'gap', path, v, { min: 0, max: 96 });
    optionalInteger(props, 'padding', path, v, { min: 0, max: 96 });
    optionalString(props, 'align', path, v, { enum: ['start', 'center', 'end', 'stretch'] });
    optionalString(props, 'justify', path, v, { enum: ['start', 'center', 'end', 'between', 'around'] });
    optionalBoolean(props, 'wrap', path, v);
    return;
  }
  if (type === 'grid') {
    checkAllowedKeys(props, GRID_PROP_KEYS, path, v);
    optionalInteger(props, 'columns', path, v, { min: 1, max: 24 });
    optionalInteger(props, 'gap', path, v, { min: 0, max: 96 });
    optionalInteger(props, 'row_gap', path, v, { min: 0, max: 96 });
    optionalInteger(props, 'padding', path, v, { min: 0, max: 96 });
    optionalString(props, 'align', path, v, { enum: ['start', 'center', 'end', 'stretch'] });
    optionalInteger(props, 'min_column_width', path, v, { min: 0, max: 2000 });
    return;
  }
  checkAllowedKeys(props, FLEX_PROP_KEYS, path, v);
  optionalString(props, 'direction', path, v, { enum: ['row', 'column', 'row-reverse', 'column-reverse'] });
  optionalString(props, 'wrap', path, v, { enum: ['nowrap', 'wrap', 'wrap-reverse'] });
  optionalString(props, 'justify', path, v, { enum: ['start', 'center', 'end', 'between', 'around', 'evenly'] });
  optionalString(props, 'align', path, v, { enum: ['start', 'center', 'end', 'stretch', 'baseline'] });
  optionalInteger(props, 'gap', path, v, { min: 0, max: 96 });
  optionalInteger(props, 'padding', path, v, { min: 0, max: 96 });
  for (const key of ['grow', 'shrink']) {
    if (hasOwn(props, key) && props[key] !== undefined) {
      checkNumber(props[key], `字段 ${key}`, `${path}/${key}`, v, { min: 0, max: 12 });
    }
  }
  optionalString(props, 'basis', path, v, { pattern: BASIS_VALUE, patternName: 'flex basis' });
}

function validateComponentReference(raw: unknown, path: string, v: Validator, depth: number): void {
  if (!isObj(raw)) {
    v.error('INVALID_TYPE', 'component 必须为组件引用对象', path);
    return;
  }
  checkAllowedKeys(raw, ['component_id', 'version', 'props', 'children'], path, v);
  requireString(raw, 'component_id', path, v, { pattern: COMPONENT_ID, patternName: 'component_id' });
  requireString(raw, 'version', path, v, { pattern: SEMVER, patternName: 'semver' });
  const props = optionalObject(raw, 'props', path, v);
  if (props) {
    for (const [key, value] of Object.entries(props)) {
      if (!PROP_NAME.test(key)) {
        v.error('INVALID_FORMAT', `组件属性名 ${key} 格式不合法`, `${path}/props/${key}`);
      }
      validateJsonValue(value, `${path}/props/${key}`, v, 0);
    }
  }
  const children = optionalArray(raw, 'children', path, v);
  if (children) {
    if (children.length > 100) {
      v.error('VALUE_OUT_OF_RANGE', '组件 children 数量不能超过 100', `${path}/children`);
    }
    for (const [index, child] of children.entries()) {
      validateLayoutNode(child, `${path}/children/${index}`, v, depth + 1);
    }
  }
}

function validateLayoutNode(raw: unknown, path: string, v: Validator, depth: number): void {
  if (depth > MAX_LAYOUT_DEPTH) {
    v.error('LAYOUT_DEPTH_EXCEEDED', `布局树嵌套超过 ${MAX_LAYOUT_DEPTH} 层`, path);
    return;
  }
  if (!isObj(raw)) {
    v.error('INVALID_TYPE', '布局节点必须为对象', path);
    return;
  }
  const type = raw['type'];
  if (!isOneOf(type, LAYOUT_TYPES)) {
    v.error('INVALID_LAYOUT_TYPE', '布局节点 type 仅允许 stack/grid/flex/component', `${path}/type`);
    return;
  }
  optionalString(raw, 'id', path, v, { pattern: NODE_ID, patternName: 'node id' });
  const responsive = optionalArray(raw, 'responsive', path, v);
  if (responsive) {
    validateResponsive(responsive, `${path}/responsive`, v);
  }
  if (hasOwn(raw, 'visible_when') && raw['visible_when'] !== undefined) {
    validateConditionRef(raw['visible_when'], `${path}/visible_when`, v);
  }
  if (type === 'component') {
    checkAllowedKeys(raw, ['id', 'type', 'component', 'responsive', 'visible_when'], path, v);
    const component = requireObject(raw, 'component', path, v);
    if (component) {
      validateComponentReference(component, `${path}/component`, v, depth);
    }
    return;
  }
  checkAllowedKeys(raw, ['id', 'type', 'props', 'children', 'responsive', 'visible_when'], path, v);
  const props = optionalObject(raw, 'props', path, v);
  if (props) {
    validateLayoutProps(type, props, `${path}/props`, v);
  }
  const children = requireArray(raw, 'children', path, v);
  if (!children) {
    return;
  }
  if (children.length > 200) {
    v.error('VALUE_OUT_OF_RANGE', '布局容器 children 数量不能超过 200', `${path}/children`);
  }
  for (const [index, child] of children.entries()) {
    validateLayoutNode(child, `${path}/children/${index}`, v, depth + 1);
  }
}

/* ------------------------------------------------------------------ */
/* Actions & Interactions                                              */
/* ------------------------------------------------------------------ */

function validateNavigationAction(raw: Obj, path: string, v: Validator): void {
  checkAllowedKeys(raw, ['type', 'target'], path, v);
  const target = requireObject(raw, 'target', path, v);
  if (!target) {
    return;
  }
  const targetPath = `${path}/target`;
  checkAllowedKeys(target, ['mode', 'page_id', 'route_path', 'view_id', 'params'], targetPath, v);
  const mode = requireString(target, 'mode', targetPath, v, { enum: ['push', 'replace', 'back', 'dialog'] });
  optionalString(target, 'page_id', targetPath, v, { pattern: PAGE_ID, patternName: 'page_id' });
  optionalString(target, 'route_path', targetPath, v, { pattern: ROUTE_PATH, patternName: 'route path' });
  optionalString(target, 'view_id', targetPath, v, { pattern: SHORT_ID, patternName: 'view_id' });
  if ((mode === 'push' || mode === 'replace' || mode === 'dialog') && !hasOwn(target, 'page_id') && !hasOwn(target, 'route_path')) {
    v.error('INVALID_NAVIGATION_TARGET', '导航目标必须提供 page_id 或 route_path', targetPath);
  }
  const params = optionalObject(target, 'params', targetPath, v);
  if (params) {
    for (const [name, param] of Object.entries(params)) {
      const paramPath = `${targetPath}/params/${name}`;
      if (!isObj(param)) {
        v.error('INVALID_TYPE', '导航参数必须为对象', paramPath);
        continue;
      }
      checkAllowedKeys(param, ['source', 'path', 'value'], paramPath, v);
      const source = requireString(param, 'source', paramPath, v, { enum: ['context', 'literal'] });
      if (source === 'context') {
        requireString(param, 'path', paramPath, v, { pattern: CONTEXT_PATH, patternName: 'context path' });
      } else if (source === 'literal') {
        if (!hasOwn(param, 'value') || !isScalar(param['value'])) {
          v.error('MISSING_FIELD', 'literal 导航参数必须提供标量 value', `${paramPath}/value`);
        }
      }
    }
  }
}

function validateCommandBinding(raw: unknown, path: string, v: Validator): void {
  if (!isObj(raw)) {
    v.error('INVALID_TYPE', 'command 必须为对象', path);
    return;
  }
  checkAllowedKeys(raw, ['operation_id', 'operation_version', 'target', 'idempotency', 'timeout_ms'], path, v);
  requireString(raw, 'operation_id', path, v, { pattern: PAGE_ID, patternName: 'operation_id' });
  requireInteger(raw, 'operation_version', path, v, { min: 1 });
  const target = optionalObject(raw, 'target', path, v);
  if (target) {
    checkAllowedKeys(target, ['entity_id', 'record_path'], `${path}/target`, v);
    optionalString(target, 'entity_id', `${path}/target`, v, { pattern: PAGE_ID, patternName: 'entity_id' });
    optionalString(target, 'record_path', `${path}/target`, v, {
      pattern: CONTEXT_PATH,
      patternName: 'context path',
    });
  }
  const idempotency = optionalObject(raw, 'idempotency', path, v);
  if (idempotency) {
    checkAllowedKeys(idempotency, ['mode', 'key_path', 'required'], `${path}/idempotency`, v);
    optionalString(idempotency, 'mode', `${path}/idempotency`, v, { enum: ['auto', 'provided'] });
    optionalString(idempotency, 'key_path', `${path}/idempotency`, v, {
      pattern: CONTEXT_PATH,
      patternName: 'context path',
    });
    optionalBoolean(idempotency, 'required', `${path}/idempotency`, v);
  }
  optionalInteger(raw, 'timeout_ms', path, v, { min: 100, max: 120000 });
}

function validateAction(raw: unknown, path: string, v: Validator, depth: number): void {
  if (depth > MAX_ACTION_DEPTH) {
    v.error('ACTION_DEPTH_EXCEEDED', `动作嵌套超过 ${MAX_ACTION_DEPTH} 层`, path);
    return;
  }
  if (!isObj(raw)) {
    v.error('INVALID_TYPE', 'action 必须为对象', path);
    return;
  }
  const type = raw['type'];
  if (!isOneOf(type, ACTION_TYPES)) {
    v.error('UNKNOWN_ACTION_TYPE', `不支持的动作类型 ${String(type)}`, `${path}/type`);
    return;
  }
  switch (type) {
    case 'navigation':
      validateNavigationAction(raw, path, v);
      return;
    case 'selection':
      checkAllowedKeys(raw, ['type', 'operation', 'target', 'path'], path, v);
      requireString(raw, 'operation', path, v, { enum: ['set', 'clear', 'toggle', 'replace'] });
      optionalString(raw, 'target', path, v, { pattern: TARGET_REF, patternName: 'target' });
      optionalString(raw, 'path', path, v, { pattern: CONTEXT_PATH, patternName: 'context path' });
      return;
    case 'input':
      checkAllowedKeys(raw, ['type', 'operation', 'target', 'path'], path, v);
      requireString(raw, 'operation', path, v, { enum: ['set_value', 'reset', 'validate'] });
      requireString(raw, 'target', path, v, { pattern: TARGET_REF, patternName: 'target' });
      optionalString(raw, 'path', path, v, { pattern: CONTEXT_PATH, patternName: 'context path' });
      return;
    case 'command': {
      checkAllowedKeys(raw, ['type', 'command'], path, v);
      const command = requireObject(raw, 'command', path, v);
      if (command) {
        validateCommandBinding(command, `${path}/command`, v);
      }
      return;
    }
    case 'presentation':
      checkAllowedKeys(raw, ['type', 'operation', 'target', 'message', 'tone'], path, v);
      requireString(raw, 'operation', path, v, {
        enum: ['show_dialog', 'hide_dialog', 'show_toast', 'refresh_view', 'set_visibility'],
      });
      optionalString(raw, 'target', path, v, { pattern: TARGET_REF, patternName: 'target' });
      optionalString(raw, 'message', path, v, { maxLength: 500 });
      optionalString(raw, 'tone', path, v, { enum: TONES });
      return;
    case 'composition': {
      checkAllowedKeys(raw, ['type', 'steps'], path, v);
      const steps = requireArray(raw, 'steps', path, v);
      if (!steps) {
        return;
      }
      if (steps.length < 1 || steps.length > 20) {
        v.error('VALUE_OUT_OF_RANGE', 'composition steps 数量必须在 1~20 之间', `${path}/steps`);
      }
      for (const [index, step] of steps.entries()) {
        validateAction(step, `${path}/steps/${index}`, v, depth + 1);
      }
      return;
    }
  }
}

function validateInputMapping(raw: unknown, path: string, v: Validator): void {
  if (!Array.isArray(raw)) {
    v.error('INVALID_TYPE', 'input_mapping 必须为数组', path);
    return;
  }
  if (raw.length > 100) {
    v.error('VALUE_OUT_OF_RANGE', 'input_mapping 数量不能超过 100', path);
  }
  for (const [index, item] of raw.entries()) {
    const itemPath = `${path}/${index}`;
    if (!isObj(item)) {
      v.error('INVALID_TYPE', '输入映射项必须为对象', itemPath);
      continue;
    }
    checkAllowedKeys(item, ['target', 'source', 'path', 'value'], itemPath, v);
    requireString(item, 'target', itemPath, v, { pattern: INPUT_TARGET, patternName: 'input target' });
    const source = requireString(item, 'source', itemPath, v, {
      enum: ['context', 'literal', 'form_value', 'selection'],
    });
    if (source === 'literal') {
      if (!hasOwn(item, 'value') || !isScalar(item['value'])) {
        v.error('MISSING_FIELD', 'literal 输入映射必须提供标量 value', `${itemPath}/value`);
      }
    } else if (source !== undefined) {
      requireString(item, 'path', itemPath, v, { pattern: CONTEXT_PATH, patternName: 'context path' });
    }
  }
}

function validateFeedbackMessage(raw: unknown, path: string, v: Validator): void {
  if (!isObj(raw)) {
    v.error('INVALID_TYPE', '反馈消息必须为对象', path);
    return;
  }
  checkAllowedKeys(raw, ['title', 'message', 'tone', 'confirm_label', 'cancel_label'], path, v);
  optionalString(raw, 'title', path, v, { maxLength: 200 });
  optionalString(raw, 'message', path, v, { maxLength: 500 });
  optionalString(raw, 'tone', path, v, { enum: TONES });
  optionalString(raw, 'confirm_label', path, v, { maxLength: 60 });
  optionalString(raw, 'cancel_label', path, v, { maxLength: 60 });
}

function validateFeedback(raw: unknown, path: string, v: Validator): void {
  if (!isObj(raw)) {
    v.error('INVALID_TYPE', 'feedback 必须为对象', path);
    return;
  }
  checkAllowedKeys(raw, ['confirm', 'loading', 'success', 'warning', 'error'], path, v);
  for (const key of ['confirm', 'loading', 'success', 'warning', 'error']) {
    if (hasOwn(raw, key) && raw[key] !== undefined) {
      validateFeedbackMessage(raw[key], `${path}/${key}`, v);
    }
  }
}

function validateResultHandling(raw: unknown, path: string, v: Validator): void {
  if (!isObj(raw)) {
    v.error('INVALID_TYPE', 'result_handling 必须为对象', path);
    return;
  }
  checkAllowedKeys(raw, ['success', 'rejected', 'failed', 'outcome_unknown'], path, v);
  for (const key of ['success', 'rejected', 'failed', 'outcome_unknown']) {
    if (!hasOwn(raw, key) || raw[key] === undefined) {
      continue;
    }
    const branch = raw[key];
    const branchPath = `${path}/${key}`;
    if (!isObj(branch)) {
      v.error('INVALID_TYPE', '结果分支必须为对象', branchPath);
      continue;
    }
    checkAllowedKeys(branch, ['feedback', 'navigation', 'refresh_bindings', 'close_dialog', 'message'], branchPath, v);
    if (hasOwn(branch, 'feedback') && branch['feedback'] !== undefined) {
      validateFeedback(branch['feedback'], `${branchPath}/feedback`, v);
    }
    if (hasOwn(branch, 'navigation') && branch['navigation'] !== undefined) {
      const nav = branch['navigation'];
      if (!isObj(nav) || nav['type'] !== 'navigation') {
        v.error('INVALID_ACTION', '结果分支 navigation 必须为 navigation 动作', `${branchPath}/navigation`);
      } else {
        validateNavigationAction(nav, `${branchPath}/navigation`, v);
      }
    }
    const refresh = optionalArray(branch, 'refresh_bindings', branchPath, v);
    if (refresh) {
      validateUniqueStrings(refresh, 'refresh_bindings', `${branchPath}/refresh_bindings`, v, SHORT_ID);
    }
    optionalBoolean(branch, 'close_dialog', branchPath, v);
    optionalString(branch, 'message', branchPath, v, { maxLength: 500 });
  }
}

function validateInteraction(raw: unknown, path: string, v: Validator): void {
  if (!isObj(raw)) {
    v.error('INVALID_TYPE', 'interaction 必须为对象', path);
    return;
  }
  checkAllowedKeys(
    raw,
    [
      'interaction_id',
      'description',
      'trigger',
      'condition',
      'context',
      'input_mapping',
      'action',
      'result_handling',
      'navigation',
      'feedback',
      'error_handling',
      'permission_requirements',
    ],
    path,
    v,
  );
  requireString(raw, 'interaction_id', path, v, { pattern: SHORT_ID, patternName: 'interaction_id' });
  optionalString(raw, 'description', path, v, { maxLength: 2000 });

  const trigger = requireObject(raw, 'trigger', path, v);
  if (trigger) {
    const triggerPath = `${path}/trigger`;
    checkAllowedKeys(trigger, ['type', 'source_node_id', 'event_key'], triggerPath, v);
    requireString(trigger, 'type', triggerPath, v, { enum: TRIGGER_TYPES });
    optionalString(trigger, 'source_node_id', triggerPath, v, { pattern: NODE_ID, patternName: 'node id' });
    optionalString(trigger, 'event_key', triggerPath, v, { maxLength: 32 });
  }
  if (hasOwn(raw, 'condition') && raw['condition'] !== undefined) {
    validateConditionRef(raw['condition'], `${path}/condition`, v);
  }
  if (hasOwn(raw, 'context') && raw['context'] !== undefined) {
    validateContext(raw['context'], `${path}/context`, v);
  }
  const mapping = optionalArray(raw, 'input_mapping', path, v);
  if (mapping) {
    validateInputMapping(mapping, `${path}/input_mapping`, v);
  }
  if (!hasOwn(raw, 'action') || raw['action'] === undefined) {
    v.error('MISSING_FIELD', '缺少必填字段 action', `${path}/action`);
  } else {
    validateAction(raw['action'], `${path}/action`, v, 0);
  }
  if (hasOwn(raw, 'result_handling') && raw['result_handling'] !== undefined) {
    validateResultHandling(raw['result_handling'], `${path}/result_handling`, v);
  }
  if (hasOwn(raw, 'navigation') && raw['navigation'] !== undefined) {
    const nav = raw['navigation'];
    if (!isObj(nav) || nav['type'] !== 'navigation') {
      v.error('INVALID_ACTION', 'interaction.navigation 必须为 navigation 动作', `${path}/navigation`);
    } else {
      validateNavigationAction(nav, `${path}/navigation`, v);
    }
  }
  if (hasOwn(raw, 'feedback') && raw['feedback'] !== undefined) {
    validateFeedback(raw['feedback'], `${path}/feedback`, v);
  }
  const errorHandling = optionalArray(raw, 'error_handling', path, v);
  if (errorHandling) {
    for (const [index, rule] of errorHandling.entries()) {
      const rulePath = `${path}/error_handling/${index}`;
      if (!isObj(rule)) {
        v.error('INVALID_TYPE', '错误处理规则必须为对象', rulePath);
        continue;
      }
      checkAllowedKeys(rule, ['error_code', 'mode', 'message', 'field_path'], rulePath, v);
      requireString(rule, 'error_code', rulePath, v, { pattern: ERROR_CODE, patternName: 'error_code' });
      requireString(rule, 'mode', rulePath, v, { enum: ['inline', 'toast', 'dialog', 'field'] });
      optionalString(rule, 'message', rulePath, v, { maxLength: 500 });
      optionalString(rule, 'field_path', rulePath, v, { maxLength: 200 });
    }
  }
  const permissions = optionalArray(raw, 'permission_requirements', path, v);
  if (permissions) {
    for (const [index, req] of permissions.entries()) {
      const reqPath = `${path}/permission_requirements/${index}`;
      if (!isObj(req)) {
        v.error('INVALID_TYPE', '权限需求必须为对象', reqPath);
        continue;
      }
      checkAllowedKeys(req, ['capability', 'resource', 'description'], reqPath, v);
      requireString(req, 'capability', reqPath, v, { pattern: CAPABILITY, patternName: 'capability' });
      optionalString(req, 'resource', reqPath, v, { maxLength: 200 });
      optionalString(req, 'description', reqPath, v, { maxLength: 500 });
    }
  }
}

/* ------------------------------------------------------------------ */
/* UI Definition                                                       */
/* ------------------------------------------------------------------ */

function validateView(raw: unknown, path: string, v: Validator): void {
  if (!isObj(raw)) {
    v.error('INVALID_TYPE', 'view 必须为对象', path);
    return;
  }
  checkAllowedKeys(raw, ['view_id', 'title', 'description', 'data_source', 'context', 'layout'], path, v);
  requireString(raw, 'view_id', path, v, { pattern: SHORT_ID, patternName: 'view_id' });
  optionalString(raw, 'title', path, v, { minLength: 1, maxLength: 200 });
  optionalString(raw, 'description', path, v, { maxLength: 2000 });
  if (hasOwn(raw, 'data_source') && raw['data_source'] !== undefined) {
    validateDataBinding(raw['data_source'], `${path}/data_source`, v);
  }
  if (hasOwn(raw, 'context') && raw['context'] !== undefined) {
    validateContext(raw['context'], `${path}/context`, v);
  }
  if (!hasOwn(raw, 'layout') || raw['layout'] === undefined) {
    v.error('MISSING_FIELD', '缺少必填字段 layout', `${path}/layout`);
  } else {
    validateLayoutNode(raw['layout'], `${path}/layout`, v, 0);
  }
}

function validateRoute(raw: unknown, path: string, v: Validator): void {
  if (!isObj(raw)) {
    v.error('INVALID_TYPE', 'route 必须为对象', path);
    return;
  }
  checkAllowedKeys(raw, ['path', 'name'], path, v);
  requireString(raw, 'path', path, v, { pattern: ROUTE_PATH, patternName: 'route path', maxLength: 300 });
  optionalString(raw, 'name', path, v, { pattern: SHORT_ID, patternName: 'route name' });
}

function validateNavigationMeta(raw: unknown, path: string, v: Validator): void {
  if (!isObj(raw)) {
    v.error('INVALID_TYPE', 'navigation 必须为对象', path);
    return;
  }
  checkAllowedKeys(raw, ['label', 'icon', 'group', 'order', 'hidden', 'parent_page_id'], path, v);
  optionalString(raw, 'label', path, v, { minLength: 1, maxLength: 100 });
  optionalString(raw, 'icon', path, v, { maxLength: 64 });
  optionalString(raw, 'group', path, v, { maxLength: 100 });
  optionalInteger(raw, 'order', path, v, { min: 0, max: 10000 });
  optionalBoolean(raw, 'hidden', path, v);
  optionalString(raw, 'parent_page_id', path, v, { pattern: PAGE_ID, patternName: 'page_id' });
}

function validateDisplayRules(raw: Obj, path: string, v: Validator): void {
  const rules = optionalArray(raw, 'display_rules', path, v);
  if (!rules) {
    return;
  }
  if (rules.length > 200) {
    v.error('VALUE_OUT_OF_RANGE', 'display_rules 数量不能超过 200', `${path}/display_rules`);
  }
  for (const [index, rule] of rules.entries()) {
    const rulePath = `${path}/display_rules/${index}`;
    if (!isObj(rule)) {
      v.error('INVALID_TYPE', '展示规则必须为对象', rulePath);
      continue;
    }
    checkAllowedKeys(rule, ['rule_id', 'condition', 'target', 'effect'], rulePath, v);
    requireString(rule, 'rule_id', rulePath, v, { pattern: SHORT_ID, patternName: 'rule_id' });
    if (!hasOwn(rule, 'condition') || rule['condition'] === undefined) {
      v.error('MISSING_FIELD', '缺少必填字段 condition', `${rulePath}/condition`);
    } else {
      validateConditionRef(rule['condition'], `${rulePath}/condition`, v);
    }
    requireString(rule, 'target', rulePath, v, { pattern: TARGET_REF, patternName: 'target' });
    requireString(rule, 'effect', rulePath, v, {
      enum: ['show', 'hide', 'enable', 'disable', 'require', 'readonly'],
    });
  }
}

function validatePresentation(raw: unknown, path: string, v: Validator): void {
  if (!isObj(raw)) {
    v.error('INVALID_TYPE', 'presentation 必须为对象', path);
    return;
  }
  checkAllowedKeys(raw, ['theme', 'density', 'display_rules'], path, v);
  optionalString(raw, 'theme', path, v, { pattern: THEME_NAME, patternName: 'theme' });
  optionalString(raw, 'density', path, v, { enum: ['compact', 'comfortable', 'spacious'] });
  validateDisplayRules(raw, path, v);
}

export function validateUiDefinition(input: unknown): ValidationResult {
  const v = new Validator('ui-definition');
  if (!isObj(input)) {
    v.error('INVALID_TYPE', 'UI Definition 必须为对象', '');
    return v.result();
  }
  scanForbidden(input, '', v);
  checkAllowedKeys(
    input,
    [
      'schema_version',
      'application_id',
      'page_id',
      'title',
      'description',
      'version',
      'route',
      'navigation',
      'views',
      'layout',
      'interactions',
      'presentation',
      'context',
    ],
    '',
    v,
  );

  const schemaVersion = requireString(input, 'schema_version', '', v);
  if (schemaVersion !== undefined && schemaVersion !== UI_SCHEMA_VERSION) {
    v.error('INVALID_SCHEMA_VERSION', `schema_version 必须为 ${UI_SCHEMA_VERSION}`, '/schema_version');
  }
  optionalString(input, 'application_id', '', v, { pattern: PAGE_ID, patternName: 'application_id' });
  requireString(input, 'page_id', '', v, { pattern: PAGE_ID, patternName: 'page_id' });
  requireString(input, 'title', '', v, { minLength: 1, maxLength: 200 });
  optionalString(input, 'description', '', v, { maxLength: 4000 });
  requireInteger(input, 'version', '', v, { min: 1 });

  if (!hasOwn(input, 'route') || input['route'] === undefined) {
    v.error('MISSING_FIELD', '缺少必填字段 route', '/route');
  } else {
    validateRoute(input['route'], '/route', v);
  }
  if (hasOwn(input, 'navigation') && input['navigation'] !== undefined) {
    validateNavigationMeta(input['navigation'], '/navigation', v);
  }

  const views = requireArray(input, 'views', '', v);
  if (views) {
    if (views.length < 1 || views.length > 50) {
      v.error('VALUE_OUT_OF_RANGE', 'views 数量必须在 1~50 之间', '/views');
    }
    const seenViewIds = new Set<string>();
    for (const [index, view] of views.entries()) {
      const viewPath = `/views/${index}`;
      validateView(view, viewPath, v);
      if (isObj(view) && typeof view['view_id'] === 'string') {
        if (seenViewIds.has(view['view_id'])) {
          v.error('DUPLICATE_VIEW_ID', `view_id 重复：${view['view_id']}`, `${viewPath}/view_id`);
        }
        seenViewIds.add(view['view_id']);
      }
    }
  }

  if (!hasOwn(input, 'layout') || input['layout'] === undefined) {
    v.error('MISSING_FIELD', '缺少必填字段 layout', '/layout');
  } else {
    validateLayoutNode(input['layout'], '/layout', v, 0);
  }

  if (hasOwn(input, 'interactions') && input['interactions'] !== undefined) {
    const interactions = input['interactions'];
    if (!Array.isArray(interactions)) {
      v.error('INVALID_TYPE', 'interactions 必须为数组', '/interactions');
    } else {
      if (interactions.length > 200) {
        v.error('VALUE_OUT_OF_RANGE', 'interactions 数量不能超过 200', '/interactions');
      }
      const seenIds = new Set<string>();
      for (const [index, interaction] of interactions.entries()) {
        const itemPath = `/interactions/${index}`;
        validateInteraction(interaction, itemPath, v);
        if (isObj(interaction) && typeof interaction['interaction_id'] === 'string') {
          if (seenIds.has(interaction['interaction_id'])) {
            v.error(
              'DUPLICATE_INTERACTION_ID',
              `interaction_id 重复：${interaction['interaction_id']}`,
              `${itemPath}/interaction_id`,
            );
          }
          seenIds.add(interaction['interaction_id']);
        }
      }
    }
  }
  if (hasOwn(input, 'presentation') && input['presentation'] !== undefined) {
    validatePresentation(input['presentation'], '/presentation', v);
  }
  if (hasOwn(input, 'context') && input['context'] !== undefined) {
    validateContext(input['context'], '/context', v);
  }
  return v.result();
}

/* ------------------------------------------------------------------ */
/* Render Plan                                                         */
/* ------------------------------------------------------------------ */

function validateResolvedBinding(raw: unknown, path: string, v: Validator): void {
  if (!isObj(raw)) {
    v.error('INVALID_TYPE', 'binding 必须为对象', path);
    return;
  }
  checkAllowedKeys(
    raw,
    [
      'binding_id',
      'kind',
      'query_id',
      'query_version',
      'resource_id',
      'resource_version',
      'parameters',
      'pagination',
      'sort',
      'selection',
    ],
    path,
    v,
  );
  requireString(raw, 'binding_id', path, v, { pattern: SHORT_ID, patternName: 'binding_id' });
  const kind = requireString(raw, 'kind', path, v, { enum: ['bqm_query', 'readonly_resource'] });
  if (kind === 'bqm_query') {
    requireString(raw, 'query_id', path, v, { pattern: PAGE_ID, patternName: 'query_id' });
    requireInteger(raw, 'query_version', path, v, { min: 1 });
  } else if (kind === 'readonly_resource') {
    requireString(raw, 'resource_id', path, v, { pattern: RESOURCE_ID, patternName: 'resource_id' });
    optionalInteger(raw, 'resource_version', path, v, { min: 1 });
  }
  const parameters = optionalArray(raw, 'parameters', path, v);
  if (parameters) {
    validateParameters(parameters, `${path}/parameters`, v);
  }
  const pagination = optionalObject(raw, 'pagination', path, v);
  if (pagination) {
    validatePagination(pagination, `${path}/pagination`, v);
  }
  const sort = optionalArray(raw, 'sort', path, v);
  if (sort) {
    validateSort(sort, `${path}/sort`, v);
  }
  const selection = optionalObject(raw, 'selection', path, v);
  if (selection) {
    validateSelection(selection, `${path}/selection`, v);
  }
}

function collectComponentRefs(
  node: unknown,
  path: string,
  out: Array<{ componentId: string; version: string; path: string }>,
): void {
  if (!isObj(node)) {
    return;
  }
  if (node['type'] === 'component' && isObj(node['component'])) {
    const comp = node['component'];
    const componentId = comp['component_id'];
    const version = comp['version'];
    if (typeof componentId === 'string' && typeof version === 'string') {
      out.push({ componentId, version, path: `${path}/component` });
    }
    const children = comp['children'];
    if (Array.isArray(children)) {
      for (const [index, child] of children.entries()) {
        collectComponentRefs(child, `${path}/component/children/${index}`, out);
      }
    }
    return;
  }
  const children = node['children'];
  if (Array.isArray(children)) {
    for (const [index, child] of children.entries()) {
      collectComponentRefs(child, `${path}/children/${index}`, out);
    }
  }
}

export function validateRenderPlan(input: unknown): ValidationResult {
  const v = new Validator('render-plan');
  if (!isObj(input)) {
    v.error('INVALID_TYPE', 'Render Plan 必须为对象', '');
    return v.result();
  }
  scanForbidden(input, '', v);
  checkAllowedKeys(
    input,
    [
      'plan_version',
      'page_id',
      'page_title',
      'revision',
      'source',
      'root_layout',
      'components',
      'bindings',
      'interactions',
      'display_rules',
      'diagnostics',
    ],
    '',
    v,
  );

  const planVersion = requireString(input, 'plan_version', '', v);
  if (planVersion !== undefined && planVersion !== RENDER_PLAN_VERSION) {
    v.error('INVALID_PLAN_VERSION', `plan_version 必须为 ${RENDER_PLAN_VERSION}`, '/plan_version');
  }
  requireString(input, 'page_id', '', v, { pattern: PAGE_ID, patternName: 'page_id' });
  optionalString(input, 'page_title', '', v, { minLength: 1, maxLength: 200 });
  requireInteger(input, 'revision', '', v, { min: 1 });

  const source = optionalObject(input, 'source', '', v);
  if (source) {
    checkAllowedKeys(source, ['definition_version', 'content_hash'], '/source', v);
    optionalInteger(source, 'definition_version', '/source', v, { min: 1 });
    optionalString(source, 'content_hash', '/source', v, { pattern: HASH, patternName: 'sha256 hash' });
  }

  if (!hasOwn(input, 'root_layout') || input['root_layout'] === undefined) {
    v.error('MISSING_FIELD', '缺少必填字段 root_layout', '/root_layout');
  } else {
    validateLayoutNode(input['root_layout'], '/root_layout', v, 0);
  }

  const resolvedKeys = new Set<string>();
  const components = requireArray(input, 'components', '', v);
  if (components) {
    if (components.length > 500) {
      v.error('VALUE_OUT_OF_RANGE', 'components 数量不能超过 500', '/components');
    }
    for (const [index, item] of components.entries()) {
      const itemPath = `/components/${index}`;
      if (!isObj(item)) {
        v.error('INVALID_TYPE', '已解析组件引用必须为对象', itemPath);
        continue;
      }
      checkAllowedKeys(
        item,
        ['registry_key', 'component_id', 'version', 'abi_version', 'package_hash', 'props_schema_hash'],
        itemPath,
        v,
      );
      requireString(item, 'registry_key', itemPath, v, { pattern: REGISTRY_KEY, patternName: 'registry_key' });
      const componentId = requireString(item, 'component_id', itemPath, v, {
        pattern: COMPONENT_ID,
        patternName: 'component_id',
      });
      const version = requireString(item, 'version', itemPath, v, { pattern: SEMVER, patternName: 'semver' });
      const abiVersion = requireString(item, 'abi_version', itemPath, v, {
        pattern: ABI_VERSION,
        patternName: 'abi_version',
      });
      if (abiVersion !== undefined && abiVersion !== SUPPORTED_RUNTIME_ABI) {
        v.error(
          'UNSUPPORTED_ABI',
          `组件 ${componentId ?? '?'}@${version ?? '?'} 的 ABI 版本 ${abiVersion} 与运行时 ${SUPPORTED_RUNTIME_ABI} 不匹配`,
          `${itemPath}/abi_version`,
        );
      }
      requireString(item, 'package_hash', itemPath, v, { pattern: HASH, patternName: 'sha256 hash' });
      optionalString(item, 'props_schema_hash', itemPath, v, { pattern: HASH, patternName: 'sha256 hash' });
      if (componentId !== undefined && version !== undefined) {
        resolvedKeys.add(`${componentId}@${version}`);
      }
    }
  }

  if (hasOwn(input, 'root_layout') && input['root_layout'] !== undefined) {
    const refs: Array<{ componentId: string; version: string; path: string }> = [];
    collectComponentRefs(input['root_layout'], '/root_layout', refs);
    for (const ref of refs) {
      if (!resolvedKeys.has(`${ref.componentId}@${ref.version}`)) {
        v.error(
          'UNRESOLVED_COMPONENT',
          `布局引用的组件 ${ref.componentId}@${ref.version} 未在 components registry 中解析`,
          ref.path,
        );
      }
    }
  }

  const bindings = requireArray(input, 'bindings', '', v);
  if (bindings) {
    if (bindings.length > 200) {
      v.error('VALUE_OUT_OF_RANGE', 'bindings 数量不能超过 200', '/bindings');
    }
    for (const [index, binding] of bindings.entries()) {
      validateResolvedBinding(binding, `/bindings/${index}`, v);
    }
  }

  const interactions = requireArray(input, 'interactions', '', v);
  if (interactions) {
    if (interactions.length > 200) {
      v.error('VALUE_OUT_OF_RANGE', 'interactions 数量不能超过 200', '/interactions');
    }
    for (const [index, interaction] of interactions.entries()) {
      validateInteraction(interaction, `/interactions/${index}`, v);
    }
  }

  validateDisplayRules(input, '', v);

  const diagnostics = requireArray(input, 'diagnostics', '', v);
  if (diagnostics) {
    let hasError = false;
    for (const [index, diag] of diagnostics.entries()) {
      const diagPath = `/diagnostics/${index}`;
      if (!isObj(diag)) {
        v.error('INVALID_TYPE', '诊断项必须为对象', diagPath);
        continue;
      }
      checkAllowedKeys(diag, ['severity', 'code', 'message', 'path', 'source', 'related_ref'], diagPath, v);
      const severity = requireString(diag, 'severity', diagPath, v, { enum: ['error', 'warning', 'info'] });
      if (severity === 'error') {
        hasError = true;
      }
      requireString(diag, 'code', diagPath, v, { pattern: ERROR_CODE, patternName: 'diagnostic code' });
      requireString(diag, 'message', diagPath, v, { minLength: 1, maxLength: 2000 });
      optionalString(diag, 'path', diagPath, v, { maxLength: 500 });
      optionalString(diag, 'source', diagPath, v, { maxLength: 200 });
      optionalString(diag, 'related_ref', diagPath, v, { maxLength: 300 });
    }
    if (hasError) {
      v.error('RENDER_PLAN_BLOCKED', 'Render Plan 包含 error 级诊断，禁止执行', '/diagnostics');
    }
  }
  return v.result();
}

/* ------------------------------------------------------------------ */
/* Component Manifest & ABI                                            */
/* ------------------------------------------------------------------ */

function validatePropTypeDefinition(raw: unknown, path: string, v: Validator, depth: number): void {
  if (depth > MAX_PROP_TYPE_DEPTH) {
    v.error('PROP_TYPE_DEPTH_EXCEEDED', `属性类型定义嵌套超过 ${MAX_PROP_TYPE_DEPTH} 层`, path);
    return;
  }
  if (!isObj(raw)) {
    v.error('INVALID_TYPE', '属性类型定义必须为对象', path);
    return;
  }
  checkAllowedKeys(
    raw,
    [
      'type',
      'description',
      'nullable',
      'enum',
      'items',
      'properties',
      'required',
      'any_of',
      'format',
      'minimum',
      'maximum',
      'min_length',
      'max_length',
      'pattern',
      'default',
    ],
    path,
    v,
  );
  const type = requireString(raw, 'type', path, v, { enum: PROP_TYPES });
  optionalString(raw, 'description', path, v, { maxLength: 500 });
  optionalBoolean(raw, 'nullable', path, v);
  optionalString(raw, 'format', path, v, { enum: PROP_FORMATS });
  optionalInteger(raw, 'min_length', path, v, { min: 0, max: 100000 });
  optionalInteger(raw, 'max_length', path, v, { min: 0, max: 100000 });
  optionalString(raw, 'pattern', path, v, { minLength: 1, maxLength: 200 });
  for (const key of ['minimum', 'maximum']) {
    if (hasOwn(raw, key) && raw[key] !== undefined) {
      checkNumber(raw[key], `字段 ${key}`, `${path}/${key}`, v);
    }
  }
  if (hasOwn(raw, 'default') && raw['default'] !== undefined) {
    if (!isScalar(raw['default'])) {
      v.error('INVALID_TYPE', 'default 必须为标量', `${path}/default`);
    }
  }
  if (type === 'enum') {
    const list = requireArray(raw, 'enum', path, v);
    if (list) {
      if (list.length < 1 || list.length > 100) {
        v.error('VALUE_OUT_OF_RANGE', 'enum 取值数量必须在 1~100 之间', `${path}/enum`);
      }
      for (const [index, item] of list.entries()) {
        if (!isScalar(item)) {
          v.error('INVALID_TYPE', 'enum 取值必须为标量', `${path}/enum/${index}`);
        }
      }
    }
  }
  if (type === 'array') {
    if (!hasOwn(raw, 'items') || raw['items'] === undefined) {
      v.error('MISSING_FIELD', 'array 类型必须提供 items', `${path}/items`);
    } else {
      validatePropTypeDefinition(raw['items'], `${path}/items`, v, depth + 1);
    }
  }
  if (type === 'object') {
    const properties = requireObject(raw, 'properties', path, v);
    const propertyNames = new Set<string>();
    if (properties) {
      if (Object.keys(properties).length > 128) {
        v.error('VALUE_OUT_OF_RANGE', 'object 属性数量不能超过 128', `${path}/properties`);
      }
      for (const [name, def] of Object.entries(properties)) {
        if (!PROP_NAME.test(name)) {
          v.error('INVALID_FORMAT', `属性名 ${name} 格式不合法`, `${path}/properties/${name}`);
        }
        propertyNames.add(name);
        validatePropTypeDefinition(def, `${path}/properties/${name}`, v, depth + 1);
      }
    }
    const required = optionalArray(raw, 'required', path, v);
    if (required) {
      validateUniqueStrings(required, 'required', `${path}/required`, v, PROP_NAME);
      for (const [index, name] of required.entries()) {
        if (typeof name === 'string' && !propertyNames.has(name)) {
          v.error('REQUIRED_PROP_NOT_DEFINED', `required 属性 ${name} 未在 properties 中定义`, `${path}/required/${index}`);
        }
      }
    }
  }
  if (type === 'union') {
    const anyOf = requireArray(raw, 'any_of', path, v);
    if (anyOf) {
      if (anyOf.length < 2 || anyOf.length > 16) {
        v.error('VALUE_OUT_OF_RANGE', 'union any_of 数量必须在 2~16 之间', `${path}/any_of`);
      }
      for (const [index, item] of anyOf.entries()) {
        validatePropTypeDefinition(item, `${path}/any_of/${index}`, v, depth + 1);
      }
    }
  }
}

export function validateComponentAbi(input: unknown): ValidationResult {
  const v = new Validator('component-abi');
  if (!isObj(input)) {
    v.error('INVALID_TYPE', 'Component ABI 必须为对象', '');
    return v.result();
  }
  scanForbidden(input, '', v);
  checkAllowedKeys(input, ['abi_version', 'description', 'prop_types', 'limits'], '', v);

  const abiVersion = requireString(input, 'abi_version', '', v, { pattern: ABI_VERSION, patternName: 'abi_version' });
  if (abiVersion !== undefined && abiVersion !== SUPPORTED_RUNTIME_ABI) {
    v.error('UNSUPPORTED_ABI', `abi_version 必须为 ${SUPPORTED_RUNTIME_ABI}`, '/abi_version');
  }
  optionalString(input, 'description', '', v, { maxLength: 2000 });

  const propTypes = requireObject(input, 'prop_types', '', v);
  if (propTypes) {
    const entries = Object.entries(propTypes);
    if (entries.length < 1 || entries.length > 256) {
      v.error('VALUE_OUT_OF_RANGE', 'prop_types 数量必须在 1~256 之间', '/prop_types');
    }
    for (const [name, def] of entries) {
      if (!PARAM_NAME.test(name)) {
        v.error('INVALID_FORMAT', `prop_types 名称 ${name} 格式不合法`, `/prop_types/${name}`);
      }
      validatePropTypeDefinition(def, `/prop_types/${name}`, v, 0);
    }
  }

  const limits = optionalObject(input, 'limits', '', v);
  if (limits) {
    checkAllowedKeys(limits, ['max_props', 'max_prop_depth', 'max_children'], '/limits', v);
    optionalInteger(limits, 'max_props', '/limits', v, { min: 1, max: 256 });
    optionalInteger(limits, 'max_prop_depth', '/limits', v, { min: 1, max: 16 });
    optionalInteger(limits, 'max_children', '/limits', v, { min: 0, max: 1000 });
  }
  return v.result();
}

export function validateComponentManifest(input: unknown): ValidationResult {
  const v = new Validator('component-manifest');
  if (!isObj(input)) {
    v.error('INVALID_TYPE', 'Component Manifest 必须为对象', '');
    return v.result();
  }
  scanForbidden(input, '', v);
  checkAllowedKeys(
    input,
    [
      'component_id',
      'version',
      'description',
      'author',
      'package_hash',
      'signature',
      'permissions',
      'capabilities',
      'network_access',
      'data_bindings',
      'supported_runtime_abi',
      'props_schema',
    ],
    '',
    v,
  );

  requireString(input, 'component_id', '', v, { pattern: COMPONENT_ID, patternName: 'component_id' });
  requireString(input, 'version', '', v, { pattern: SEMVER, patternName: 'semver' });
  optionalString(input, 'description', '', v, { maxLength: 2000 });

  const author = requireObject(input, 'author', '', v);
  if (author) {
    checkAllowedKeys(author, ['name', 'organization', 'contact'], '/author', v);
    requireString(author, 'name', '/author', v, { minLength: 1, maxLength: 200 });
    optionalString(author, 'organization', '/author', v, { maxLength: 200 });
    optionalString(author, 'contact', '/author', v, { maxLength: 200 });
  }

  requireString(input, 'package_hash', '', v, { pattern: HASH, patternName: 'sha256 hash' });

  const signature = requireObject(input, 'signature', '', v);
  if (signature) {
    checkAllowedKeys(signature, ['algorithm', 'key_id', 'value'], '/signature', v);
    requireString(signature, 'algorithm', '/signature', v, { enum: SIGNATURE_ALGORITHMS });
    requireString(signature, 'key_id', '/signature', v, { pattern: SIGN_KEY_ID, patternName: 'key_id' });
    requireString(signature, 'value', '/signature', v, { pattern: SIGN_VALUE, patternName: 'signature value' });
  }

  const permissions = requireArray(input, 'permissions', '', v);
  if (permissions) {
    validateUniqueStrings(permissions, 'permissions', '/permissions', v, /^[a-z_]+$/, PERMISSIONS);
  }

  const capabilities = requireArray(input, 'capabilities', '', v);
  if (capabilities) {
    if (capabilities.length < 1 || capabilities.length > 30) {
      v.error('VALUE_OUT_OF_RANGE', 'capabilities 数量必须在 1~30 之间', '/capabilities');
    }
    validateUniqueStrings(capabilities, 'capabilities', '/capabilities', v, /^[a-z_]+$/, CAPABILITIES);
  }

  const networkAccess = requireObject(input, 'network_access', '', v);
  if (networkAccess) {
    checkAllowedKeys(networkAccess, ['allowed', 'endpoints'], '/network_access', v);
    requireBoolean(networkAccess, 'allowed', '/network_access', v);
    const endpoints = optionalArray(networkAccess, 'endpoints', '/network_access', v);
    if (endpoints) {
      if (endpoints.length > 20) {
        v.error('VALUE_OUT_OF_RANGE', 'network_access.endpoints 数量不能超过 20', '/network_access/endpoints');
      }
      for (const [index, endpoint] of endpoints.entries()) {
        const endpointPath = `/network_access/endpoints/${index}`;
        if (typeof endpoint !== 'string' || !ENDPOINT.test(endpoint) || endpoint.length > 500) {
          v.error('INVALID_FORMAT', '网络端点必须为 https:// 或站内绝对路径', endpointPath);
        }
      }
      if (networkAccess['allowed'] === false && endpoints.length > 0) {
        v.error('NETWORK_ACCESS_VIOLATION', 'network_access.allowed=false 时不允许声明 endpoints', '/network_access');
      }
    }
  }

  const dataBindings = requireObject(input, 'data_bindings', '', v);
  if (dataBindings) {
    checkAllowedKeys(dataBindings, ['supported_kinds', 'max_bindings'], '/data_bindings', v);
    const kinds = requireArray(dataBindings, 'supported_kinds', '/data_bindings', v);
    if (kinds) {
      validateUniqueStrings(
        kinds,
        'supported_kinds',
        '/data_bindings/supported_kinds',
        v,
        /^[a-z_]+$/,
        ['bqm_query', 'readonly_resource'],
      );
    }
    optionalInteger(dataBindings, 'max_bindings', '/data_bindings', v, { min: 0, max: 16 });
  }

  const runtimeAbi = requireString(input, 'supported_runtime_abi', '', v, {
    pattern: ABI_VERSION,
    patternName: 'supported_runtime_abi',
  });
  if (runtimeAbi !== undefined && runtimeAbi !== SUPPORTED_RUNTIME_ABI) {
    v.error(
      'UNSUPPORTED_RUNTIME_ABI',
      `supported_runtime_abi ${runtimeAbi} 与运行时 ABI ${SUPPORTED_RUNTIME_ABI} 不匹配，拒绝加载`,
      '/supported_runtime_abi',
    );
  }

  const propsSchema = requireObject(input, 'props_schema', '', v);
  if (propsSchema) {
    checkAllowedKeys(propsSchema, ['type', 'description', 'properties', 'required'], '/props_schema', v);
    const schemaType = requireString(propsSchema, 'type', '/props_schema', v);
    if (schemaType !== undefined && schemaType !== 'object') {
      v.error('INVALID_PROPS_SCHEMA', 'props_schema.type 必须为 object', '/props_schema/type');
    }
    optionalString(propsSchema, 'description', '/props_schema', v, { maxLength: 500 });
    const properties = requireObject(propsSchema, 'properties', '/props_schema', v);
    const propertyNames = new Set<string>();
    if (properties) {
      if (Object.keys(properties).length > 128) {
        v.error('VALUE_OUT_OF_RANGE', 'props_schema.properties 数量不能超过 128', '/props_schema/properties');
      }
      for (const [name, def] of Object.entries(properties)) {
        if (!PROP_NAME.test(name)) {
          v.error('INVALID_FORMAT', `属性名 ${name} 格式不合法`, `/props_schema/properties/${name}`);
        }
        propertyNames.add(name);
        validatePropTypeDefinition(def, `/props_schema/properties/${name}`, v, 0);
      }
    }
    const required = optionalArray(propsSchema, 'required', '/props_schema', v);
    if (required) {
      validateUniqueStrings(required, 'required', '/props_schema/required', v, PROP_NAME);
      for (const [index, name] of required.entries()) {
        if (typeof name === 'string' && !propertyNames.has(name)) {
          v.error(
            'REQUIRED_PROP_NOT_DEFINED',
            `required 属性 ${name} 未在 props_schema.properties 中定义`,
            `/props_schema/required/${index}`,
          );
        }
      }
    }
  }
  return v.result();
}

export function formatDiagnostics(diagnostics: Diagnostic[], severity: DiagnosticSeverity = 'error'): string[] {
  return diagnostics.filter((d) => d.severity === severity).map((d) => `[${d.code}] ${d.path}: ${d.message}`);
}
