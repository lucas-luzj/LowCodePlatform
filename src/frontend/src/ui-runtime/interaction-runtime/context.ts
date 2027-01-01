import type {
  InputMappingEntry,
  InteractionContext,
  InteractionScalar,
} from './types';
import {
  ALLOWED_CONTEXT_ROOTS,
  FORBIDDEN_PATH_SEGMENTS,
  InteractionError,
} from './types';

const FORBIDDEN_SEGMENTS = new Set<string>([
  ...FORBIDDEN_PATH_SEGMENTS,
  'toString',
  'valueOf',
  'hasOwnProperty',
  'isPrototypeOf',
  'propertyIsEnumerable',
  'toLocaleString',
  '__defineGetter__',
  '__defineSetter__',
  '__lookupGetter__',
  '__lookupSetter__',
]);

const PATH_SEGMENT = /^(?:[a-zA-Z_][a-zA-Z0-9_]*|[0-9]{1,3})$/;
const MAX_PATH_DEPTH = 8;
const MAX_PATH_LENGTH = 200;

export function isPlainRecord(value: unknown): value is Record<string, unknown> {
  return typeof value === 'object' && value !== null && !Array.isArray(value);
}

function hasOwn(target: object, key: string): boolean {
  return Object.prototype.hasOwnProperty.call(target, key);
}

export interface ContextPathParts {
  root: string;
  segments: string[];
}

export function parseContextPath(path: unknown): ContextPathParts {
  if (typeof path !== 'string' || path.length === 0 || path.length > MAX_PATH_LENGTH) {
    throw new InteractionError({
      code: 'INVALID_CONTEXT_PATH',
      message: '上下文路径不合法',
      path: typeof path === 'string' ? path : '',
    });
  }
  const parts = path.split('.');
  if (parts.length > MAX_PATH_DEPTH + 1) {
    throw new InteractionError({
      code: 'INVALID_CONTEXT_PATH',
      message: '上下文路径层级过深',
      path,
    });
  }
  const root = parts[0] ?? '';
  if (!ALLOWED_CONTEXT_ROOTS.includes(root)) {
    throw new InteractionError({
      code: 'CONTEXT_PATH_NOT_ALLOWED',
      message: `上下文根键 ${root} 不在白名单内`,
      path,
    });
  }
  const segments: string[] = [];
  for (let index = 1; index < parts.length; index += 1) {
    const segment = parts[index] ?? '';
    if (!PATH_SEGMENT.test(segment)) {
      throw new InteractionError({
        code: 'INVALID_CONTEXT_PATH',
        message: `上下文路径段 ${segment} 格式不合法`,
        path,
      });
    }
    if (FORBIDDEN_SEGMENTS.has(segment)) {
      throw new InteractionError({
        code: 'FORBIDDEN_CONTEXT_PATH',
        message: `上下文路径包含禁止访问的段 ${segment}`,
        path,
      });
    }
    segments.push(segment);
  }
  return { root, segments };
}

export function isAllowedContextPath(path: unknown): boolean {
  try {
    parseContextPath(path);
    return true;
  } catch {
    return false;
  }
}

export function resolveContextPath(path: string, context: InteractionContext): unknown {
  const { root, segments } = parseContextPath(path);
  if (!isPlainRecord(context) && typeof context !== 'object') {
    return undefined;
  }
  const rootObject = context as unknown as Record<string, unknown>;
  if (!hasOwn(rootObject, root)) {
    return undefined;
  }
  let current: unknown = rootObject[root];
  for (const segment of segments) {
    if (Array.isArray(current)) {
      if (!/^[0-9]{1,3}$/.test(segment)) {
        return undefined;
      }
      const index = Number.parseInt(segment, 10);
      if (!Number.isInteger(index) || index < 0 || index >= current.length) {
        return undefined;
      }
      current = current[index];
      continue;
    }
    if (!isPlainRecord(current)) {
      return undefined;
    }
    if (!hasOwn(current, segment)) {
      return undefined;
    }
    current = current[segment];
  }
  return current;
}

function assertTargetPath(target: string): string[] {
  if (typeof target !== 'string' || target.length === 0 || target.length > 100) {
    throw new InteractionError({
      code: 'INVALID_INPUT_TARGET',
      message: '输入映射 target 不合法',
      path: target,
    });
  }
  const parts = target.split('.');
  if (parts.length > MAX_PATH_DEPTH) {
    throw new InteractionError({
      code: 'INVALID_INPUT_TARGET',
      message: '输入映射 target 层级过深',
      path: target,
    });
  }
  for (const part of parts) {
    if (!PATH_SEGMENT.test(part) || FORBIDDEN_SEGMENTS.has(part)) {
      throw new InteractionError({
        code: 'INVALID_INPUT_TARGET',
        message: `输入映射 target 包含非法段 ${part}`,
        path: target,
      });
    }
  }
  return parts;
}

function setNestedValue(target: Record<string, unknown>, parts: string[], value: unknown): void {
  let current = target;
  for (let index = 0; index < parts.length - 1; index += 1) {
    const segment = parts[index] ?? '';
    const existing = hasOwn(current, segment) ? current[segment] : undefined;
    if (!isPlainRecord(existing)) {
      const next: Record<string, unknown> = {};
      current[segment] = next;
      current = next;
    } else {
      current = existing;
    }
  }
  const last = parts[parts.length - 1] ?? '';
  current[last] = value;
}

function validateMappingSourcePath(entry: InputMappingEntry): string {
  if (typeof entry.path !== 'string') {
    throw new InteractionError({
      code: 'INVALID_CONTEXT_PATH',
      message: '输入映射缺少 path',
      path: entry.target,
    });
  }
  const parts = parseContextPath(entry.path);
  if (entry.source === 'form_value' && parts.root !== 'form') {
    throw new InteractionError({
      code: 'CONTEXT_PATH_NOT_ALLOWED',
      message: 'form_value 映射只能读取 form 上下文',
      path: entry.path,
    });
  }
  if (entry.source === 'selection' && parts.root !== 'selection') {
    throw new InteractionError({
      code: 'CONTEXT_PATH_NOT_ALLOWED',
      message: 'selection 映射只能读取 selection 上下文',
      path: entry.path,
    });
  }
  return entry.path;
}

/**
 * 按 input_mapping 从白名单上下文中解析 Operation 输入。
 * 任何非白名单根键、原型链段或全局变量路径都会抛出 InteractionError。
 */
export function resolveInputMapping(
  mapping: readonly InputMappingEntry[],
  context: InteractionContext,
): Record<string, unknown> {
  const result: Record<string, unknown> = {};
  const mappedTargets = new Set<string>();
  for (const entry of mapping) {
    const targetParts = assertTargetPath(entry.target);
    const targetPath = targetParts.join('.');
    if ([...mappedTargets].some((existing) =>
      existing === targetPath
      || existing.startsWith(`${targetPath}.`)
      || targetPath.startsWith(`${existing}.`))) {
      throw new InteractionError({
        code: 'CONFLICTING_INPUT_TARGET',
        message: '输入映射目标重复或存在父子路径冲突',
        path: targetPath,
      });
    }
    mappedTargets.add(targetPath);
    let value: unknown;
    if (entry.source === 'literal') {
      if (!hasOwn(entry, 'value')) {
        throw new InteractionError({
          code: 'INVALID_INPUT_MAPPING',
          message: 'literal 映射必须提供 value',
          path: entry.target,
        });
      }
      const literal = entry.value as InteractionScalar | undefined;
      value = literal;
    } else if (
      entry.source === 'context' ||
      entry.source === 'form_value' ||
      entry.source === 'selection'
    ) {
      const sourcePath = validateMappingSourcePath(entry);
      value = resolveContextPath(sourcePath, context);
    } else {
      throw new InteractionError({
        code: 'INVALID_INPUT_MAPPING',
        message: `不支持的映射来源 ${String(entry.source)}`,
        path: entry.target,
      });
    }
    setNestedValue(result, targetParts, value);
  }
  return result;
}

/**
 * 解析导航参数中的上下文引用，仅允许白名单路径。
 */
export function resolveNavigationParams(
  params: Record<string, { source: 'context' | 'literal'; path?: string; value?: InteractionScalar }> | undefined,
  context: InteractionContext,
): Record<string, unknown> {
  const resolved: Record<string, unknown> = {};
  if (!params) {
    return resolved;
  }
  for (const [name, param] of Object.entries(params)) {
    if (param.source === 'literal') {
      resolved[name] = param.value;
      continue;
    }
    if (typeof param.path !== 'string') {
      throw new InteractionError({
        code: 'INVALID_CONTEXT_PATH',
        message: `导航参数 ${name} 缺少 path`,
        path: `navigation.params.${name}`,
      });
    }
    resolved[name] = resolveContextPath(param.path, context);
  }
  return resolved;
}
