import type { Diagnostic, LayoutNode, RenderPlan } from '../../shared/contracts';
import { validateRenderPlan } from '../../shared/contracts';

export const MAX_LAYOUT_DEPTH = 32;
export const MAX_LAYOUT_NODES = 2000;

const LAYOUT_TYPES = new Set(['stack', 'grid', 'flex', 'component']);

export interface RenderPlanParseResult {
  valid: boolean;
  plan?: RenderPlan;
  diagnostics: Diagnostic[];
}

function isRecord(value: unknown): value is Record<string, unknown> {
  return typeof value === 'object' && value !== null && !Array.isArray(value);
}

function makeDiagnostic(code: string, message: string, path: string, relatedRef?: string): Diagnostic {
  return {
    severity: 'error',
    code,
    message,
    path,
    source: 'render-plan-parser',
    ...(relatedRef ? { related_ref: relatedRef } : {}),
  };
}

function collectLayoutChildren(node: Record<string, unknown>): Array<{ child: unknown; pathSuffix: string }> {
  if (node['type'] === 'component') {
    const component = node['component'];
    if (!isRecord(component)) {
      return [];
    }
    const children = component['children'];
    if (!Array.isArray(children)) {
      return [];
    }
    return children.map((child, index) => ({
      child,
      pathSuffix: `/component/children/${index}`,
    }));
  }
  const children = node['children'];
  if (!Array.isArray(children)) {
    return [];
  }
  return children.map((child, index) => ({
    child,
    pathSuffix: `/children/${index}`,
  }));
}

function inspectLayoutStructure(root: unknown): Diagnostic[] {
  const diagnostics: Diagnostic[] = [];
  const seenIds = new Set<string>();
  const ancestors = new WeakSet<object>();
  let nodeCount = 0;
  let nodeLimitReported = false;

  function visit(node: unknown, path: string, depth: number): void {
    if (depth > MAX_LAYOUT_DEPTH) {
      diagnostics.push(
        makeDiagnostic('LAYOUT_DEPTH_EXCEEDED', `布局树嵌套超过 ${MAX_LAYOUT_DEPTH} 层`, path),
      );
      return;
    }
    if (!isRecord(node)) {
      diagnostics.push(makeDiagnostic('INVALID_TYPE', '布局节点必须为对象', path));
      return;
    }
    if (ancestors.has(node)) {
      diagnostics.push(makeDiagnostic('LAYOUT_CYCLE_DETECTED', '布局树存在循环引用', path));
      return;
    }
    nodeCount += 1;
    if (nodeCount > MAX_LAYOUT_NODES) {
      if (!nodeLimitReported) {
        nodeLimitReported = true;
        diagnostics.push(
          makeDiagnostic(
            'LAYOUT_NODE_LIMIT_EXCEEDED',
            `布局树节点数量超过上限 ${MAX_LAYOUT_NODES}`,
            path,
          ),
        );
      }
      return;
    }

    ancestors.add(node);
    const type = node['type'];
    if (typeof type !== 'string' || !LAYOUT_TYPES.has(type)) {
      diagnostics.push(
        makeDiagnostic(
          'INVALID_LAYOUT_TYPE',
          `布局节点 type 仅允许 stack/grid/flex/component（实际 ${String(type)}）`,
          `${path}/type`,
        ),
      );
    }
    const id = node['id'];
    if (typeof id === 'string') {
      if (seenIds.has(id)) {
        diagnostics.push(
          makeDiagnostic('DUPLICATE_NODE_ID', `布局节点 id 重复：${id}`, `${path}/id`, id),
        );
      }
      seenIds.add(id);
    }
    for (const { child, pathSuffix } of collectLayoutChildren(node)) {
      visit(child, `${path}${pathSuffix}`, depth + 1);
    }
    ancestors.delete(node);
  }

  visit(root, '/root_layout', 0);
  return diagnostics;
}

function containsObjectCycle(value: unknown): boolean {
  const ancestors = new WeakSet<object>();
  const visited = new WeakSet<object>();

  function walk(node: unknown): boolean {
    if (typeof node !== 'object' || node === null) {
      return false;
    }
    if (ancestors.has(node)) {
      return true;
    }
    if (visited.has(node)) {
      return false;
    }
    visited.add(node);
    ancestors.add(node);
    const entries = Array.isArray(node) ? node : Object.values(node as Record<string, unknown>);
    for (const child of entries) {
      if (walk(child)) {
        return true;
      }
    }
    ancestors.delete(node);
    return false;
  }

  return walk(value);
}

function dedupeDiagnostics(diagnostics: Diagnostic[]): Diagnostic[] {
  const seen = new Set<string>();
  const result: Diagnostic[] = [];
  for (const diagnostic of diagnostics) {
    const key = `${diagnostic.severity}|${diagnostic.code}|${diagnostic.path ?? ''}`;
    if (seen.has(key)) {
      continue;
    }
    seen.add(key);
    result.push(diagnostic);
  }
  return result;
}

/**
 * 解析并校验 Render Plan。仅当返回 valid=true 时才携带 plan，
 * 调用方不得渲染未通过校验的 Render Plan。
 */
export function parseRenderPlan(input: unknown): RenderPlanParseResult {
  let raw: unknown = input;
  if (typeof raw === 'string') {
    try {
      raw = JSON.parse(raw);
    } catch {
      return {
        valid: false,
        diagnostics: [
          makeDiagnostic('INVALID_RENDER_PLAN_JSON', 'Render Plan JSON 解析失败', ''),
        ],
      };
    }
  }
  if (!isRecord(raw)) {
    return {
      valid: false,
      diagnostics: [makeDiagnostic('INVALID_TYPE', 'Render Plan 必须为对象', '')],
    };
  }

  const structural = inspectLayoutStructure(raw['root_layout']);
  if (structural.some((d) => d.code === 'LAYOUT_CYCLE_DETECTED')) {
    return { valid: false, diagnostics: dedupeDiagnostics(structural) };
  }
  if (containsObjectCycle(raw)) {
    return {
      valid: false,
      diagnostics: [makeDiagnostic('RENDER_PLAN_CYCLE_DETECTED', 'Render Plan 存在循环引用', '')],
    };
  }

  const base = validateRenderPlan(raw);
  const diagnostics = dedupeDiagnostics([...structural, ...base.diagnostics]);
  const valid = !diagnostics.some((d) => d.severity === 'error');
  if (!valid) {
    return { valid: false, diagnostics };
  }
  return {
    valid: true,
    plan: raw as unknown as RenderPlan,
    diagnostics,
  };
}

/** 校验布局树节点是否可被递归渲染（供测试与外部预检使用）。 */
export function inspectRenderPlanLayout(root: LayoutNode | unknown): Diagnostic[] {
  return inspectLayoutStructure(root);
}
