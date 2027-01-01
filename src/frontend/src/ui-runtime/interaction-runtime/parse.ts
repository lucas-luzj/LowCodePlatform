import type { Diagnostic } from '../../shared/contracts';
import { FORBIDDEN_FIELD_NAMES } from '../../shared/contracts';
import type {
  CommandBinding,
  ConditionAst,
  ConditionRef,
  ContextSlot,
  ErrorHandlingRule,
  FeedbackDefinition,
  FeedbackMessage,
  InputMappingEntry,
  InteractionAction,
  InteractionCondition,
  InteractionDefinition,
  InteractionParseResult,
  InteractionTrigger,
  NavigationAction,
  NavigationTarget,
  PermissionRequirement,
  ResultBranch,
  InteractionResultHandling,
} from './types';
import {
  createInteractionDiagnostic,
  FORBIDDEN_PATH_SEGMENTS,
  InteractionError,
} from './types';
import { isConditionRef, isConditionAst, validateConditionAst } from './condition';
import { isPlainRecord, parseContextPath } from './context';

const SHORT_ID = /^[a-z][a-z0-9_]{0,99}$/;
const LONG_ID = /^[a-z][a-z0-9_]{0,149}$/;
const NODE_ID = /^[a-zA-Z][a-zA-Z0-9_-]{0,99}$/;
const TARGET_REF = /^[a-zA-Z][a-zA-Z0-9_.-]{0,99}$/;
const INPUT_TARGET = /^[a-zA-Z_][a-zA-Z0-9_.]{0,99}$/;
const CONTEXT_PATH_PATTERN = /^[a-zA-Z_][a-zA-Z0-9_.]{0,199}$/;
const ROUTE_PATH = /^\/[a-z0-9_\-/:]*$/;
const ERROR_CODE = /^[A-Z][A-Z0-9_]{1,99}$/;
const CAPABILITY = /^[a-z][a-z0-9_.:-]{0,149}$/;
const PARAM_NAME = /^[a-z][a-z0-9_]{0,63}$/;
const PARAM_KEY = /^[a-zA-Z_][a-zA-Z0-9_]{0,63}$/;

const TRIGGER_TYPES = [
  'click',
  'submit',
  'change',
  'blur',
  'load',
  'init',
  'selection_change',
  'row_action',
  'key',
] as const;
const CONTEXT_SOURCES = [
  'current_user',
  'current_department',
  'page',
  'route',
  'view',
  'record',
  'selection',
  'form_state',
  'user',
  'department',
  'form',
] as const;
const ACTION_TYPES = ['navigation', 'selection', 'input', 'command', 'presentation', 'composition'] as const;
const PRESENTATION_OPERATIONS = [
  'show_dialog',
  'hide_dialog',
  'show_toast',
  'show_alert',
  'refresh_view',
  'set_visibility',
] as const;
const TONES = ['info', 'success', 'warning', 'error'] as const;
const FEEDBACK_MODES = ['inline', 'toast', 'dialog', 'field'] as const;
const MAX_ACTION_DEPTH = 8;
const FORBIDDEN_KEYS = new Set<string>([
  ...FORBIDDEN_FIELD_NAMES,
  '__proto__',
  'constructor',
  'prototype',
]);

class InteractionValidator {
  readonly diagnostics: Diagnostic[] = [];

  error(code: string, message: string, path: string): void {
    this.diagnostics.push(createInteractionDiagnostic(code, message, path));
  }

  hasError(): boolean {
    return this.diagnostics.some((item) => item.severity === 'error');
  }
}

function hasOwn(obj: Record<string, unknown>, key: string): boolean {
  return Object.prototype.hasOwnProperty.call(obj, key) && obj[key] !== undefined;
}

function isScalar(value: unknown): value is string | number | boolean | null {
  return value === null || typeof value === 'string' || typeof value === 'number' || typeof value === 'boolean';
}

function isOneOf<T extends string>(value: unknown, allowed: readonly T[]): value is T {
  return typeof value === 'string' && (allowed as readonly string[]).includes(value);
}

function scanForbidden(value: unknown, path: string, v: InteractionValidator, depth = 0): void {
  if (depth > 32) {
    return;
  }
  if (Array.isArray(value)) {
    for (let index = 0; index < value.length; index += 1) {
      scanForbidden(value[index], `${path}/${index}`, v, depth + 1);
    }
    return;
  }
  if (!isPlainRecord(value)) {
    return;
  }
  for (const [key, child] of Object.entries(value)) {
    const childPath = `${path}/${key}`;
    if (FORBIDDEN_KEYS.has(key.toLowerCase())) {
      v.error('FORBIDDEN_FIELD', `禁止的可执行/源码字段 ${key}`, childPath);
    }
    scanForbidden(child, childPath, v, depth + 1);
  }
}

function checkAllowedKeys(
  raw: Record<string, unknown>,
  allowed: readonly string[],
  path: string,
  v: InteractionValidator,
): void {
  for (const key of Object.keys(raw)) {
    if (!allowed.includes(key) && !FORBIDDEN_KEYS.has(key.toLowerCase())) {
      v.error('UNKNOWN_FIELD', `不允许的字段 ${key}`, `${path}/${key}`);
    }
  }
}

function requireString(
  raw: Record<string, unknown>,
  key: string,
  path: string,
  v: InteractionValidator,
  options: { pattern?: RegExp; enum?: readonly string[]; minLength?: number; maxLength?: number; label?: string } = {},
): string | undefined {
  const childPath = `${path}/${key}`;
  if (!hasOwn(raw, key)) {
    v.error('MISSING_FIELD', `缺少必填字段 ${key}`, childPath);
    return undefined;
  }
  const value = raw[key];
  if (typeof value !== 'string') {
    v.error('INVALID_TYPE', `字段 ${key} 必须为字符串`, childPath);
    return undefined;
  }
  if (options.minLength !== undefined && value.length < options.minLength) {
    v.error('VALUE_OUT_OF_RANGE', `字段 ${key} 长度不能小于 ${options.minLength}`, childPath);
  }
  if (options.maxLength !== undefined && value.length > options.maxLength) {
    v.error('VALUE_OUT_OF_RANGE', `字段 ${key} 长度不能超过 ${options.maxLength}`, childPath);
  }
  if (options.pattern && !options.pattern.test(value)) {
    v.error('INVALID_FORMAT', `字段 ${key} 格式不合法`, childPath);
  }
  if (options.enum && !options.enum.includes(value)) {
    v.error('INVALID_ENUM', `字段 ${key} 取值不在允许范围内`, childPath);
  }
  return value;
}

function optionalString(
  raw: Record<string, unknown>,
  key: string,
  path: string,
  v: InteractionValidator,
  options: { pattern?: RegExp; enum?: readonly string[]; minLength?: number; maxLength?: number } = {},
): void {
  if (!hasOwn(raw, key)) {
    return;
  }
  const childPath = `${path}/${key}`;
  const value = raw[key];
  if (typeof value !== 'string') {
    v.error('INVALID_TYPE', `字段 ${key} 必须为字符串`, childPath);
    return;
  }
  if (options.minLength !== undefined && value.length < options.minLength) {
    v.error('VALUE_OUT_OF_RANGE', `字段 ${key} 长度不能小于 ${options.minLength}`, childPath);
  }
  if (options.maxLength !== undefined && value.length > options.maxLength) {
    v.error('VALUE_OUT_OF_RANGE', `字段 ${key} 长度不能超过 ${options.maxLength}`, childPath);
  }
  if (options.pattern && !options.pattern.test(value)) {
    v.error('INVALID_FORMAT', `字段 ${key} 格式不合法`, childPath);
  }
  if (options.enum && !options.enum.includes(value)) {
    v.error('INVALID_ENUM', `字段 ${key} 取值不在允许范围内`, childPath);
  }
}

function requireInteger(
  raw: Record<string, unknown>,
  key: string,
  path: string,
  v: InteractionValidator,
  options: { min?: number; max?: number } = {},
): number | undefined {
  const childPath = `${path}/${key}`;
  if (!hasOwn(raw, key)) {
    v.error('MISSING_FIELD', `缺少必填字段 ${key}`, childPath);
    return undefined;
  }
  const value = raw[key];
  if (typeof value !== 'number' || !Number.isInteger(value)) {
    v.error('INVALID_TYPE', `字段 ${key} 必须为整数`, childPath);
    return undefined;
  }
  if (options.min !== undefined && value < options.min) {
    v.error('VALUE_OUT_OF_RANGE', `字段 ${key} 不能小于 ${options.min}`, childPath);
  }
  if (options.max !== undefined && value > options.max) {
    v.error('VALUE_OUT_OF_RANGE', `字段 ${key} 不能大于 ${options.max}`, childPath);
  }
  return value;
}

function optionalInteger(
  raw: Record<string, unknown>,
  key: string,
  path: string,
  v: InteractionValidator,
  options: { min?: number; max?: number } = {},
): void {
  if (!hasOwn(raw, key)) {
    return;
  }
  const childPath = `${path}/${key}`;
  const value = raw[key];
  if (typeof value !== 'number' || !Number.isInteger(value)) {
    v.error('INVALID_TYPE', `字段 ${key} 必须为整数`, childPath);
    return;
  }
  if (options.min !== undefined && value < options.min) {
    v.error('VALUE_OUT_OF_RANGE', `字段 ${key} 不能小于 ${options.min}`, childPath);
  }
  if (options.max !== undefined && value > options.max) {
    v.error('VALUE_OUT_OF_RANGE', `字段 ${key} 不能大于 ${options.max}`, childPath);
  }
}

function optionalBoolean(raw: Record<string, unknown>, key: string, path: string, v: InteractionValidator): void {
  if (!hasOwn(raw, key)) {
    return;
  }
  if (typeof raw[key] !== 'boolean') {
    v.error('INVALID_TYPE', `字段 ${key} 必须为布尔值`, `${path}/${key}`);
  }
}

function requireObject(
  raw: Record<string, unknown>,
  key: string,
  path: string,
  v: InteractionValidator,
): Record<string, unknown> | undefined {
  const childPath = `${path}/${key}`;
  if (!hasOwn(raw, key)) {
    v.error('MISSING_FIELD', `缺少必填字段 ${key}`, childPath);
    return undefined;
  }
  const value = raw[key];
  if (!isPlainRecord(value)) {
    v.error('INVALID_TYPE', `字段 ${key} 必须为对象`, childPath);
    return undefined;
  }
  return value;
}

function optionalObject(
  raw: Record<string, unknown>,
  key: string,
  path: string,
  v: InteractionValidator,
): Record<string, unknown> | undefined {
  if (!hasOwn(raw, key)) {
    return undefined;
  }
  const value = raw[key];
  if (!isPlainRecord(value)) {
    v.error('INVALID_TYPE', `字段 ${key} 必须为对象`, `${path}/${key}`);
    return undefined;
  }
  return value;
}

function requireArray(
  raw: Record<string, unknown>,
  key: string,
  path: string,
  v: InteractionValidator,
): unknown[] | undefined {
  const childPath = `${path}/${key}`;
  if (!hasOwn(raw, key)) {
    v.error('MISSING_FIELD', `缺少必填字段 ${key}`, childPath);
    return undefined;
  }
  const value = raw[key];
  if (!Array.isArray(value)) {
    v.error('INVALID_TYPE', `字段 ${key} 必须为数组`, childPath);
    return undefined;
  }
  return value;
}

function optionalArray(
  raw: Record<string, unknown>,
  key: string,
  path: string,
  v: InteractionValidator,
): unknown[] | undefined {
  if (!hasOwn(raw, key)) {
    return undefined;
  }
  const value = raw[key];
  if (!Array.isArray(value)) {
    v.error('INVALID_TYPE', `字段 ${key} 必须为数组`, `${path}/${key}`);
    return undefined;
  }
  return value;
}

function checkWhitelistedPath(value: unknown, path: string, v: InteractionValidator): void {
  if (typeof value !== 'string') {
    v.error('INVALID_TYPE', '上下文路径必须为字符串', path);
    return;
  }
  try {
    parseContextPath(value);
  } catch (error) {
    const code = error instanceof InteractionError ? error.code : 'INVALID_CONTEXT_PATH';
    const message = error instanceof Error ? error.message : '上下文路径不合法';
    v.error(code, message, path);
  }
}

function validateCondition(raw: unknown, path: string, v: InteractionValidator): void {
  if (typeof raw === 'string') {
    v.error('INVALID_CONDITION', 'condition 不允许为原始表达式字符串，必须为受限 AST 或表达式引用', path);
    return;
  }
  if (!isPlainRecord(raw)) {
    v.error('INVALID_CONDITION', 'condition 必须为受限 AST 或表达式引用对象', path);
    return;
  }
  if (isConditionRef(raw)) {
    checkAllowedKeys(raw, ['expression_id', 'expression_version', 'arguments'], path, v);
    requireString(raw, 'expression_id', path, v, { pattern: LONG_ID });
    optionalInteger(raw, 'expression_version', path, v, { min: 1 });
    const args = optionalObject(raw, 'arguments', path, v);
    if (args) {
      for (const [name, value] of Object.entries(args)) {
        checkWhitelistedPath(value, `${path}/arguments/${name}`, v);
      }
    }
    return;
  }
  if (isConditionAst(raw)) {
    for (const diagnostic of validateConditionAst(raw, path)) {
      v.diagnostics.push(diagnostic);
    }
    return;
  }
  v.error('INVALID_CONDITION', 'condition 必须为受限 AST 或表达式引用对象', path);
}

function validateTrigger(raw: unknown, path: string, v: InteractionValidator): void {
  if (!isPlainRecord(raw)) {
    v.error('INVALID_TYPE', 'trigger 必须为对象', path);
    return;
  }
  checkAllowedKeys(raw, ['type', 'source_node_id', 'event_key'], path, v);
  const type = requireString(raw, 'type', path, v);
  if (type !== undefined && !isOneOf(type, TRIGGER_TYPES)) {
    v.error('INVALID_TRIGGER', `不支持的触发器类型 ${type}`, `${path}/type`);
  }
  optionalString(raw, 'source_node_id', path, v, { pattern: NODE_ID });
  optionalString(raw, 'event_key', path, v, { maxLength: 32 });
}

function validateContext(raw: unknown, path: string, v: InteractionValidator): void {
  if (!isPlainRecord(raw)) {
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
  for (let index = 0; index < slots.length; index += 1) {
    const slot = slots[index];
    const slotPath = `${path}/slots/${index}`;
    if (!isPlainRecord(slot)) {
      v.error('INVALID_TYPE', '上下文槽位必须为对象', slotPath);
      continue;
    }
    checkAllowedKeys(slot, ['name', 'source', 'path', 'required'], slotPath, v);
    requireString(slot, 'name', slotPath, v, { pattern: PARAM_NAME });
    const source = requireString(slot, 'source', slotPath, v, { enum: CONTEXT_SOURCES });
    if (source !== undefined && !isOneOf(source, CONTEXT_SOURCES)) {
      v.error('INVALID_CONTEXT_SOURCE', `不支持的上下文来源 ${source}`, `${slotPath}/source`);
    }
    optionalString(slot, 'path', slotPath, v, { pattern: CONTEXT_PATH_PATTERN });
    optionalBoolean(slot, 'required', slotPath, v);
  }
}

function validateInputMapping(raw: unknown, path: string, v: InteractionValidator): void {
  if (!Array.isArray(raw)) {
    v.error('INVALID_TYPE', 'input_mapping 必须为数组', path);
    return;
  }
  if (raw.length > 100) {
    v.error('VALUE_OUT_OF_RANGE', 'input_mapping 数量不能超过 100', path);
  }
  const seenTargets = new Map<string, number>();
  for (let index = 0; index < raw.length; index += 1) {
    const item = raw[index];
    const itemPath = `${path}/${index}`;
    if (!isPlainRecord(item)) {
      v.error('INVALID_TYPE', '输入映射项必须为对象', itemPath);
      continue;
    }
    checkAllowedKeys(item, ['target', 'source', 'path', 'value'], itemPath, v);
    const target = requireString(item, 'target', itemPath, v, { pattern: INPUT_TARGET });
    if (target !== undefined) {
      const segments = target.split('.');
      if (segments.some((segment) => !/^(?:[a-zA-Z_][a-zA-Z0-9_]*|[0-9]{1,3})$/.test(segment))) {
        v.error('INVALID_INPUT_TARGET', '输入映射 target 必须由非空标识符路径段组成', `${itemPath}/target`);
      }
      if (segments.some((segment) => FORBIDDEN_PATH_SEGMENTS.includes(segment))) {
        v.error('FORBIDDEN_INPUT_TARGET', '输入映射 target 包含禁止访问的路径段', `${itemPath}/target`);
      }
      const previousIndex = seenTargets.get(target);
      if (previousIndex !== undefined) {
        v.error('DUPLICATE_INPUT_TARGET', '同一 Operation 输入目标不能重复映射', `${itemPath}/target`);
      } else {
        const conflicting = [...seenTargets.keys()].find((existing) =>
          existing.startsWith(`${target}.`) || target.startsWith(`${existing}.`));
        if (conflicting) {
          v.error('CONFLICTING_INPUT_TARGET', '输入映射目标不能互为父子路径', `${itemPath}/target`);
        }
        seenTargets.set(target, index);
      }
    }
    const source = requireString(item, 'source', itemPath, v, {
      enum: ['context', 'literal', 'form_value', 'selection'],
    });
    if (source === 'literal') {
      if (!hasOwn(item, 'value') || !isScalar(item['value'])) {
        v.error('MISSING_FIELD', 'literal 输入映射必须提供标量 value', `${itemPath}/value`);
      }
      continue;
    }
    if (source === undefined) {
      continue;
    }
    if (!hasOwn(item, 'path')) {
      v.error('MISSING_FIELD', '上下文输入映射缺少 path', `${itemPath}/path`);
      continue;
    }
    checkWhitelistedPath(item['path'], `${itemPath}/path`, v);
    if (typeof item['path'] === 'string') {
      try {
        const parts = parseContextPath(item['path']);
        if (source === 'form_value' && parts.root !== 'form') {
          v.error('CONTEXT_PATH_NOT_ALLOWED', 'form_value 映射只能读取 form 上下文', `${itemPath}/path`);
        }
        if (source === 'selection' && parts.root !== 'selection') {
          v.error('CONTEXT_PATH_NOT_ALLOWED', 'selection 映射只能读取 selection 上下文', `${itemPath}/path`);
        }
      } catch {
        // 路径错误已在 checkWhitelistedPath 中记录
      }
    }
  }
}

function validateNavigationTarget(raw: Record<string, unknown>, path: string, v: InteractionValidator): void {
  checkAllowedKeys(raw, ['mode', 'page_id', 'route_path', 'view_id', 'params'], path, v);
  const mode = requireString(raw, 'mode', path, v, { enum: ['push', 'replace', 'back', 'dialog'] });
  optionalString(raw, 'page_id', path, v, { pattern: LONG_ID });
  optionalString(raw, 'route_path', path, v, { pattern: ROUTE_PATH });
  optionalString(raw, 'view_id', path, v, { pattern: SHORT_ID });
  if (
    (mode === 'push' || mode === 'replace' || mode === 'dialog') &&
    !hasOwn(raw, 'page_id') &&
    !hasOwn(raw, 'route_path')
  ) {
    v.error('INVALID_NAVIGATION_TARGET', '导航目标必须提供 page_id 或 route_path', path);
  }
  const params = optionalObject(raw, 'params', path, v);
  if (params) {
    for (const [name, param] of Object.entries(params)) {
      const paramPath = `${path}/params/${name}`;
      if (!PARAM_KEY.test(name)) {
        v.error('INVALID_FORMAT', `导航参数名 ${name} 格式不合法`, paramPath);
      }
      if (!isPlainRecord(param)) {
        v.error('INVALID_TYPE', '导航参数必须为对象', paramPath);
        continue;
      }
      checkAllowedKeys(param, ['source', 'path', 'value'], paramPath, v);
      const source = requireString(param, 'source', paramPath, v, { enum: ['context', 'literal'] });
      if (source === 'context') {
        if (!hasOwn(param, 'path')) {
          v.error('MISSING_FIELD', 'context 导航参数缺少 path', `${paramPath}/path`);
        } else {
          checkWhitelistedPath(param['path'], `${paramPath}/path`, v);
        }
      } else if (source === 'literal') {
        if (!hasOwn(param, 'value') || !isScalar(param['value'])) {
          v.error('MISSING_FIELD', 'literal 导航参数必须提供标量 value', `${paramPath}/value`);
        }
      }
    }
  }
}

function validateNavigationAction(raw: Record<string, unknown>, path: string, v: InteractionValidator): void {
  checkAllowedKeys(raw, ['type', 'target'], path, v);
  const target = requireObject(raw, 'target', path, v);
  if (target) {
    validateNavigationTarget(target, `${path}/target`, v);
  }
}

function validateCommandBinding(raw: Record<string, unknown>, path: string, v: InteractionValidator): void {
  checkAllowedKeys(raw, ['operation_id', 'operation_version', 'target', 'idempotency', 'timeout_ms'], path, v);
  requireString(raw, 'operation_id', path, v, { pattern: LONG_ID });
  requireInteger(raw, 'operation_version', path, v, { min: 1 });
  const target = optionalObject(raw, 'target', path, v);
  if (target) {
    checkAllowedKeys(target, ['entity_id', 'record_path'], `${path}/target`, v);
    optionalString(target, 'entity_id', `${path}/target`, v, { pattern: LONG_ID });
    if (hasOwn(target, 'record_path')) {
      checkWhitelistedPath(target['record_path'], `${path}/target/record_path`, v);
    }
  }
  const idempotency = optionalObject(raw, 'idempotency', path, v);
  if (idempotency) {
    checkAllowedKeys(idempotency, ['mode', 'key_path', 'required'], `${path}/idempotency`, v);
    optionalString(idempotency, 'mode', `${path}/idempotency`, v, { enum: ['auto', 'provided'] });
    if (hasOwn(idempotency, 'key_path')) {
      checkWhitelistedPath(idempotency['key_path'], `${path}/idempotency/key_path`, v);
    }
    optionalBoolean(idempotency, 'required', `${path}/idempotency`, v);
  }
  optionalInteger(raw, 'timeout_ms', path, v, { min: 100, max: 120000 });
}

function validateAction(raw: unknown, path: string, v: InteractionValidator, depth: number): void {
  if (depth > MAX_ACTION_DEPTH) {
    v.error('ACTION_DEPTH_EXCEEDED', `动作嵌套超过 ${MAX_ACTION_DEPTH} 层`, path);
    return;
  }
  if (!isPlainRecord(raw)) {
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
    case 'selection': {
      checkAllowedKeys(raw, ['type', 'operation', 'target', 'path'], path, v);
      requireString(raw, 'operation', path, v, { enum: ['set', 'clear', 'toggle', 'replace'] });
      optionalString(raw, 'target', path, v, { pattern: TARGET_REF });
      if (hasOwn(raw, 'path')) {
        checkWhitelistedPath(raw['path'], `${path}/path`, v);
      }
      return;
    }
    case 'input': {
      checkAllowedKeys(raw, ['type', 'operation', 'target', 'path'], path, v);
      requireString(raw, 'operation', path, v, { enum: ['set_value', 'reset', 'validate'] });
      requireString(raw, 'target', path, v, { pattern: TARGET_REF });
      if (hasOwn(raw, 'path')) {
        checkWhitelistedPath(raw['path'], `${path}/path`, v);
      }
      return;
    }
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
      requireString(raw, 'operation', path, v, { enum: PRESENTATION_OPERATIONS });
      optionalString(raw, 'target', path, v, { pattern: TARGET_REF });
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
      for (let index = 0; index < steps.length; index += 1) {
        validateAction(steps[index], `${path}/steps/${index}`, v, depth + 1);
      }
      return;
    }
  }
}

function validateFeedbackMessage(raw: unknown, path: string, v: InteractionValidator): void {
  if (!isPlainRecord(raw)) {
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

function validateFeedback(raw: unknown, path: string, v: InteractionValidator): void {
  if (!isPlainRecord(raw)) {
    v.error('INVALID_TYPE', 'feedback 必须为对象', path);
    return;
  }
  checkAllowedKeys(raw, ['confirm', 'loading', 'success', 'warning', 'error'], path, v);
  for (const key of ['confirm', 'loading', 'success', 'warning', 'error']) {
    if (hasOwn(raw, key)) {
      validateFeedbackMessage(raw[key], `${path}/${key}`, v);
    }
  }
}

function validateResultBranch(raw: unknown, path: string, v: InteractionValidator): void {
  if (!isPlainRecord(raw)) {
    v.error('INVALID_TYPE', '结果分支必须为对象', path);
    return;
  }
  checkAllowedKeys(raw, ['feedback', 'navigation', 'refresh_bindings', 'close_dialog', 'message'], path, v);
  if (hasOwn(raw, 'feedback')) {
    validateFeedback(raw['feedback'], `${path}/feedback`, v);
  }
  if (hasOwn(raw, 'navigation')) {
    const nav = raw['navigation'];
    if (!isPlainRecord(nav) || nav['type'] !== 'navigation') {
      v.error('INVALID_ACTION', '结果分支 navigation 必须为 navigation 动作', `${path}/navigation`);
    } else {
      validateNavigationAction(nav, `${path}/navigation`, v);
    }
  }
  const refresh = optionalArray(raw, 'refresh_bindings', path, v);
  if (refresh) {
    for (let index = 0; index < refresh.length; index += 1) {
      const item = refresh[index];
      if (typeof item !== 'string' || !SHORT_ID.test(item)) {
        v.error('INVALID_FORMAT', 'refresh_bindings 项格式不合法', `${path}/refresh_bindings/${index}`);
      }
    }
  }
  optionalBoolean(raw, 'close_dialog', path, v);
  optionalString(raw, 'message', path, v, { maxLength: 500 });
}

function validateResultHandling(raw: unknown, path: string, v: InteractionValidator): void {
  if (!isPlainRecord(raw)) {
    v.error('INVALID_TYPE', 'result_handling 必须为对象', path);
    return;
  }
  checkAllowedKeys(
    raw,
    ['succeeded', 'success', 'rejected', 'failed', 'in_progress', 'outcome_unknown'],
    path,
    v,
  );
  for (const key of ['succeeded', 'success', 'rejected', 'failed', 'in_progress', 'outcome_unknown']) {
    if (hasOwn(raw, key)) {
      validateResultBranch(raw[key], `${path}/${key}`, v);
    }
  }
}

function clonePlain<T>(value: T): T {
  if (Array.isArray(value)) {
    return value.map((item) => clonePlain(item)) as unknown as T;
  }
  if (isPlainRecord(value)) {
    const copy: Record<string, unknown> = {};
    for (const [key, child] of Object.entries(value)) {
      copy[key] = clonePlain(child);
    }
    return copy as T;
  }
  return value;
}

export function parseInteractionDefinition(raw: unknown): InteractionParseResult {
  const v = new InteractionValidator();
  if (!isPlainRecord(raw)) {
    v.error('INVALID_TYPE', 'Interaction Definition 必须为对象', '');
    return { ok: false, diagnostics: v.diagnostics };
  }
  scanForbidden(raw, '', v);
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
    '',
    v,
  );

  requireString(raw, 'interaction_id', '', v, { pattern: SHORT_ID });
  optionalString(raw, 'description', '', v, { maxLength: 2000 });

  if (!hasOwn(raw, 'trigger')) {
    v.error('MISSING_FIELD', '缺少必填字段 trigger', '/trigger');
  } else {
    validateTrigger(raw['trigger'], '/trigger', v);
  }
  if (hasOwn(raw, 'condition')) {
    validateCondition(raw['condition'], '/condition', v);
  }
  if (hasOwn(raw, 'context')) {
    validateContext(raw['context'], '/context', v);
  }
  if (hasOwn(raw, 'input_mapping')) {
    validateInputMapping(raw['input_mapping'], '/input_mapping', v);
  }
  if (!hasOwn(raw, 'action')) {
    v.error('MISSING_FIELD', '缺少必填字段 action', '/action');
  } else {
    validateAction(raw['action'], '/action', v, 0);
  }
  if (hasOwn(raw, 'result_handling')) {
    validateResultHandling(raw['result_handling'], '/result_handling', v);
  }
  if (hasOwn(raw, 'navigation')) {
    const nav = raw['navigation'];
    if (!isPlainRecord(nav) || nav['type'] !== 'navigation') {
      v.error('INVALID_ACTION', 'interaction.navigation 必须为 navigation 动作', '/navigation');
    } else {
      validateNavigationAction(nav, '/navigation', v);
    }
  }
  if (hasOwn(raw, 'feedback')) {
    validateFeedback(raw['feedback'], '/feedback', v);
  }
  if (hasOwn(raw, 'error_handling')) {
    const rules = optionalArray(raw, 'error_handling', '', v);
    if (rules) {
      if (rules.length > 100) {
        v.error('VALUE_OUT_OF_RANGE', 'error_handling 数量不能超过 100', '/error_handling');
      }
      for (let index = 0; index < rules.length; index += 1) {
        const rule = rules[index];
        const rulePath = `/error_handling/${index}`;
        if (!isPlainRecord(rule)) {
          v.error('INVALID_TYPE', '错误处理规则必须为对象', rulePath);
          continue;
        }
        checkAllowedKeys(rule, ['error_code', 'mode', 'message', 'field_path'], rulePath, v);
        requireString(rule, 'error_code', rulePath, v, { pattern: ERROR_CODE });
        requireString(rule, 'mode', rulePath, v, { enum: FEEDBACK_MODES });
        optionalString(rule, 'message', rulePath, v, { maxLength: 500 });
        optionalString(rule, 'field_path', rulePath, v, { maxLength: 200 });
      }
    }
  }
  if (hasOwn(raw, 'permission_requirements')) {
    const requirements = optionalArray(raw, 'permission_requirements', '', v);
    if (requirements) {
      if (requirements.length > 50) {
        v.error('VALUE_OUT_OF_RANGE', 'permission_requirements 数量不能超过 50', '/permission_requirements');
      }
      for (let index = 0; index < requirements.length; index += 1) {
        const req = requirements[index];
        const reqPath = `/permission_requirements/${index}`;
        if (!isPlainRecord(req)) {
          v.error('INVALID_TYPE', '权限需求必须为对象', reqPath);
          continue;
        }
        checkAllowedKeys(req, ['capability', 'resource', 'description'], reqPath, v);
        requireString(req, 'capability', reqPath, v, { pattern: CAPABILITY });
        optionalString(req, 'resource', reqPath, v, { maxLength: 200 });
        optionalString(req, 'description', reqPath, v, { maxLength: 500 });
      }
    }
  }

  if (v.hasError()) {
    return { ok: false, diagnostics: v.diagnostics };
  }
  return {
    ok: true,
    interaction: clonePlain(raw) as unknown as InteractionDefinition,
    diagnostics: v.diagnostics,
  };
}

/* 类型导出辅助：确保解析结果与运行时动作类型保持一致 */
export type ParsedInteraction = InteractionDefinition;
export type ParsedTrigger = InteractionTrigger;
export type ParsedCondition = InteractionCondition;
export type ParsedConditionRef = ConditionRef;
export type ParsedConditionAst = ConditionAst;
export type ParsedContextSlot = ContextSlot;
export type ParsedInputMapping = InputMappingEntry;
export type ParsedAction = InteractionAction;
export type ParsedNavigationAction = NavigationAction;
export type ParsedNavigationTarget = NavigationTarget;
export type ParsedCommandBinding = CommandBinding;
export type ParsedResultHandling = InteractionResultHandling;
export type ParsedResultBranch = ResultBranch;
export type ParsedFeedback = FeedbackDefinition;
export type ParsedFeedbackMessage = FeedbackMessage;
export type ParsedErrorHandlingRule = ErrorHandlingRule;
export type ParsedPermissionRequirement = PermissionRequirement;
