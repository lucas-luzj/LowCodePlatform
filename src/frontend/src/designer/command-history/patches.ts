import type { UiDefinition } from '../../shared/contracts';
import { deepClone } from '../workbench/document-utils';
import type { DesignerPatch } from './types';

export function escapePointerSegment(segment: string): string {
  return segment.replace(/~/g, '~0').replace(/\//g, '~1');
}

export function unescapePointerSegment(segment: string): string {
  return segment.replace(/~1/g, '/').replace(/~0/g, '~');
}

export function buildPointer(segments: Array<string | number>): string {
  if (segments.length === 0) {
    return '';
  }
  return `/${segments.map((segment) => escapePointerSegment(String(segment))).join('/')}`;
}

export function parsePointer(path: string): string[] {
  if (path === '') {
    return [];
  }
  if (!path.startsWith('/')) {
    throw new Error(`非法 JSON Pointer：${path}`);
  }
  return path
    .slice(1)
    .split('/')
    .map((segment) => unescapePointerSegment(segment));
}

function cloneValue<T>(value: T): T {
  return value === undefined ? value : deepClone(value);
}

function resolveParent(root: unknown, segments: string[]): { parent: unknown; key: string } {
  let current: unknown = root;
  for (let index = 0; index < segments.length - 1; index += 1) {
    const segment = segments[index];
    if (segment === undefined) {
      throw new Error('JSON Pointer 段缺失');
    }
    if (Array.isArray(current)) {
      const numeric = Number(segment);
      if (!Number.isInteger(numeric) || numeric < 0 || numeric >= current.length) {
        throw new Error(`JSON Pointer 数组索引越界：${segment}`);
      }
      current = current[numeric];
    } else if (typeof current === 'object' && current !== null) {
      const record = current as Record<string, unknown>;
      if (!(segment in record)) {
        throw new Error(`JSON Pointer 路径不存在：${segment}`);
      }
      current = record[segment];
    } else {
      throw new Error(`JSON Pointer 无法继续解析：${segment}`);
    }
  }
  const key = segments[segments.length - 1];
  if (key === undefined) {
    throw new Error('JSON Pointer 缺少目标段');
  }
  return { parent: current, key };
}

function applySinglePatch(root: Record<string, unknown>, patch: DesignerPatch): void {
  const segments = parsePointer(patch.path);
  if (segments.length === 0) {
    if (patch.op === 'replace' && typeof patch.value === 'object' && patch.value !== null && !Array.isArray(patch.value)) {
      const next = patch.value as Record<string, unknown>;
      for (const key of Object.keys(root)) {
        delete root[key];
      }
      Object.assign(root, next);
      return;
    }
    throw new Error(`不支持的根节点补丁操作：${patch.op}`);
  }
  const { parent, key } = resolveParent(root, segments);
  if (Array.isArray(parent)) {
    if (patch.op === 'add') {
      if (key === '-') {
        parent.push(cloneValue(patch.value));
        return;
      }
      const index = Number(key);
      if (!Number.isInteger(index) || index < 0 || index > parent.length) {
        throw new Error(`add 数组索引非法：${patch.path}`);
      }
      parent.splice(index, 0, cloneValue(patch.value));
      return;
    }
    const index = Number(key);
    if (!Number.isInteger(index) || index < 0 || index >= parent.length) {
      throw new Error(`${patch.op} 数组索引非法：${patch.path}`);
    }
    if (patch.op === 'remove') {
      parent.splice(index, 1);
      return;
    }
    parent[index] = cloneValue(patch.value);
    return;
  }
  if (typeof parent !== 'object' || parent === null) {
    throw new Error(`补丁目标不是对象：${patch.path}`);
  }
  const record = parent as Record<string, unknown>;
  if (patch.op === 'remove') {
    if (!(key in record)) {
      throw new Error(`remove 目标不存在：${patch.path}`);
    }
    delete record[key];
    return;
  }
  record[key] = cloneValue(patch.value);
}

/** 将 JSON Patch 风格增量补丁应用到文档副本，不修改原文档。 */
export function applyPatchesToDocument(document: UiDefinition, patches: DesignerPatch[]): UiDefinition {
  const next = deepClone(document) as unknown as Record<string, unknown>;
  for (const patch of patches) {
    applySinglePatch(next, patch);
  }
  return next as unknown as UiDefinition;
}

export function getValueAtPointer(document: unknown, path: string): unknown {
  const segments = parsePointer(path);
  let current: unknown = document;
  for (const segment of segments) {
    if (Array.isArray(current)) {
      const index = Number(segment);
      if (!Number.isInteger(index) || index < 0 || index >= current.length) {
        return undefined;
      }
      current = current[index];
    } else if (typeof current === 'object' && current !== null) {
      const record = current as Record<string, unknown>;
      if (!(segment in record)) {
        return undefined;
      }
      current = record[segment];
    } else {
      return undefined;
    }
  }
  return current;
}
