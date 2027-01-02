import type {
  Diagnostic,
  LayoutNode,
  RenderPlan,
  ResolvedBinding,
  ResolvedComponentRef,
  UiDefinition,
  ViewDefinition,
} from '../../shared/contracts';
import {
  RENDER_PLAN_VERSION,
  SUPPORTED_RUNTIME_ABI,
  validateRenderPlan,
  validateUiDefinition,
} from '../../shared/contracts';
import { resolveComponent, validateProps } from '../component-registry';
import { parseInteractionDefinition } from '../interaction-runtime/parse';
import type { RuntimeCompileOptions, RuntimeCompileResult } from './types';

function isRecord(value: unknown): value is Record<string, unknown> {
  return typeof value === 'object' && value !== null && !Array.isArray(value);
}

function cloneJson<T>(value: T): T {
  return JSON.parse(JSON.stringify(value)) as T;
}

function hasObjectCycle(value: unknown): boolean {
  const ancestors = new WeakSet<object>();
  const visited = new WeakSet<object>();
  const walk = (node: unknown): boolean => {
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
  };
  return walk(value);
}

function errorDiagnostic(code: string, message: string, path: string): Diagnostic {
  return { severity: 'error', code, message, path, source: 'page-host' };
}

function collectComponentRefs(
  node: LayoutNode,
  out: Map<string, { componentId: string; version: string }>,
): void {
  if (node.type === 'component') {
    const key = `${node.component.component_id}@${node.component.version}`;
    if (!out.has(key)) {
      out.set(key, {
        componentId: node.component.component_id,
        version: node.component.version,
      });
    }
    for (const child of node.component.children ?? []) {
      collectComponentRefs(child, out);
    }
    return;
  }
  for (const child of node.children) {
    collectComponentRefs(child, out);
  }
}

function validateLayoutComponents(node: LayoutNode, path: string, diagnostics: Diagnostic[]): void {
  if (node.type === 'component') {
    const { component_id: componentId, version } = node.component;
    const resolution = resolveComponent(componentId, version, SUPPORTED_RUNTIME_ABI);
    if (!resolution.ok) {
      for (const diagnostic of resolution.diagnostics) {
        diagnostics.push({
          ...diagnostic,
          source: diagnostic.source ?? 'component-registry',
        });
      }
    } else {
      const propsValidation = validateProps(
        node.component.props ?? {},
        resolution.entry.manifest.props_schema,
        `${path}/component/props`,
      );
      diagnostics.push(...propsValidation.diagnostics);
    }
    for (const [index, child] of (node.component.children ?? []).entries()) {
      validateLayoutComponents(child, `${path}/component/children/${index}`, diagnostics);
    }
    return;
  }
  for (const [index, child] of node.children.entries()) {
    validateLayoutComponents(child, `${path}/children/${index}`, diagnostics);
  }
}

function buildResolvedComponents(
  rootLayout: LayoutNode,
  diagnostics: Diagnostic[],
): ResolvedComponentRef[] {
  const refs = new Map<string, { componentId: string; version: string }>();
  collectComponentRefs(rootLayout, refs);
  const components: ResolvedComponentRef[] = [];
  for (const { componentId, version } of refs.values()) {
    const resolution = resolveComponent(componentId, version, SUPPORTED_RUNTIME_ABI);
    if (!resolution.ok) {
      for (const diagnostic of resolution.diagnostics) {
        diagnostics.push({ ...diagnostic, source: diagnostic.source ?? 'component-registry' });
      }
      continue;
    }
    components.push({
      registry_key: `${componentId}@${version}`,
      component_id: componentId,
      version,
      abi_version: resolution.entry.manifest.supported_runtime_abi,
      package_hash: resolution.entry.manifest.package_hash,
    });
  }
  return components;
}

function buildBindings(views: ViewDefinition[]): ResolvedBinding[] {
  const bindings: ResolvedBinding[] = [];
  for (const view of views) {
    if (!view || typeof view !== 'object') {
      continue;
    }
    const dataSource = view.data_source;
    if (!dataSource) {
      continue;
    }
    const source = dataSource.source;
    const base: ResolvedBinding = {
      binding_id: dataSource.binding_id,
      kind: source.type,
      ...(source.type === 'bqm_query'
        ? { query_id: source.query_id, query_version: source.query_version }
        : {
            resource_id: source.resource_id,
            ...(source.resource_version !== undefined
              ? { resource_version: source.resource_version }
              : {}),
          }),
      ...(dataSource.parameters ? { parameters: cloneJson(dataSource.parameters) } : {}),
      ...(dataSource.pagination ? { pagination: cloneJson(dataSource.pagination) } : {}),
      ...(dataSource.sort ? { sort: cloneJson(dataSource.sort) } : {}),
      ...(dataSource.selection ? { selection: cloneJson(dataSource.selection) } : {}),
    };
    bindings.push(base);
  }
  return bindings;
}

/**
 * Runtime 侧轻量编译函数：复用 shared/contracts 校验器、Component Registry 与
 * C3 Interaction 解析器，将已保存的 UI Definition 编译为 Render Plan。
 * 任意 error 诊断都会拒绝产出 plan，保证无效定义不会进入 Renderer。
 */
export function compileRuntimePlan(
  document: unknown,
  options: RuntimeCompileOptions = {},
): RuntimeCompileResult {
  if (hasObjectCycle(document)) {
    return {
      ok: false,
      diagnostics: [
        errorDiagnostic('LAYOUT_CYCLE_DETECTED', 'UI Definition 存在循环引用', ''),
      ],
    };
  }
  if (!isRecord(document)) {
    return {
      ok: false,
      diagnostics: [errorDiagnostic('INVALID_DEFINITION', 'UI Definition 必须为对象', '')],
    };
  }

  const diagnostics: Diagnostic[] = [];
  const schema = validateUiDefinition(document);
  diagnostics.push(...schema.diagnostics);

  const doc = document as unknown as UiDefinition;
  const displayRules = doc.presentation?.display_rules;
  if (Array.isArray(displayRules) && displayRules.length > 0) {
    diagnostics.push(
      errorDiagnostic(
        'DISPLAY_RULES_UNSUPPORTED',
        '页面包含 display_rules，但当前 Runtime 尚未实现其 target/effect 执行语义。',
        '/presentation/display_rules',
      ),
    );
  }
  const interactions = Array.isArray(doc.interactions) ? doc.interactions : [];
  for (const [index, raw] of interactions.entries()) {
    const parsed = parseInteractionDefinition(raw);
    if (!parsed.ok) {
      for (const diagnostic of parsed.diagnostics) {
        diagnostics.push({
          ...diagnostic,
          path: diagnostic.path
            ? `/interactions/${index}${diagnostic.path}`
            : `/interactions/${index}`,
        });
      }
    }
  }

  const views = Array.isArray(doc.views) ? doc.views : [];
  const view = options.activeViewId
    ? (views.find((item) => item && item.view_id === options.activeViewId) ?? views[0])
    : views[0];
  if (!view || typeof view !== 'object' || !view.layout) {
    diagnostics.push(
      errorDiagnostic('MISSING_VIEW', '页面至少需要一个 View 才能编译 Render Plan', '/views'),
    );
  } else {
    validateLayoutComponents(view.layout, '/root_layout', diagnostics);
  }

  if (diagnostics.some((diagnostic) => diagnostic.severity === 'error')) {
    return { ok: false, diagnostics };
  }

  const activeView = view as ViewDefinition;
  const rootLayout = cloneJson(activeView.layout);
  const components = buildResolvedComponents(activeView.layout, diagnostics);
  if (diagnostics.some((diagnostic) => diagnostic.severity === 'error')) {
    return { ok: false, diagnostics };
  }

  const definitionVersion = Math.max(1, Math.trunc(doc.version ?? 1) || 1);
  const revision = Math.max(1, Math.trunc(options.revision ?? definitionVersion) || 1);
  const plan: RenderPlan = {
    plan_version: RENDER_PLAN_VERSION,
    page_id: doc.page_id,
    ...(typeof doc.title === 'string' && doc.title.length > 0 ? { page_title: doc.title } : {}),
    revision,
    source: { definition_version: definitionVersion },
    root_layout: rootLayout,
    components,
    bindings: buildBindings(views),
    interactions: cloneJson(interactions),
    diagnostics: diagnostics.filter((diagnostic) => diagnostic.severity !== 'error'),
  };

  const planValidation = validateRenderPlan(plan);
  if (!planValidation.valid) {
    return { ok: false, diagnostics: planValidation.diagnostics };
  }

  const warnings = planValidation.diagnostics.filter(
    (diagnostic) => diagnostic.severity !== 'error',
  );
  return { ok: true, plan, diagnostics: [...diagnostics, ...warnings] };
}
