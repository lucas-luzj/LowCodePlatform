import type {
  Diagnostic,
  LayoutNode,
  RenderPlan,
  ResolvedBinding,
  ResolvedComponentRef,
  UiDefinition,
  ViewDefinition,
} from '../../shared/contracts';
import { RENDER_PLAN_VERSION, validateRenderPlan } from '../../shared/contracts';
import { resolveComponent } from '../../ui-runtime/component-registry';
import { deterministicPackageHash } from '../../ui-runtime/component-registry/manifest-helpers';
import { validateDesignerDocument } from '../validation';
import type { DesignerDiagnostic, DesignerReferenceResolver } from '../validation';
import { deepClone, getActiveView } from './document-utils';

export interface CompileToRenderPlanOptions {
  activeViewId?: string | null;
  revision?: number;
  resolver?: DesignerReferenceResolver;
  maxDepth?: number;
}

export interface CompileRenderPlanSuccess {
  ok: true;
  plan: RenderPlan;
  diagnostics: DesignerDiagnostic[];
}

export interface CompileRenderPlanFailure {
  ok: false;
  diagnostics: DesignerDiagnostic[];
}

export type CompileRenderPlanResult = CompileRenderPlanSuccess | CompileRenderPlanFailure;

function toPlainDiagnostic(diagnostic: DesignerDiagnostic): Diagnostic {
  return {
    severity: diagnostic.severity,
    code: diagnostic.code,
    message: diagnostic.message,
    ...(diagnostic.path ? { path: diagnostic.path } : {}),
    ...(diagnostic.source ? { source: diagnostic.source } : {}),
    ...(diagnostic.related_ref ? { related_ref: diagnostic.related_ref } : {}),
  };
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

function buildResolvedComponents(
  rootLayout: LayoutNode,
  resolver?: DesignerReferenceResolver,
): { ok: true; components: ResolvedComponentRef[] } | { ok: false; diagnostics: DesignerDiagnostic[] } {
  const refs = new Map<string, { componentId: string; version: string }>();
  collectComponentRefs(rootLayout, refs);
  const components: ResolvedComponentRef[] = [];
  const diagnostics: DesignerDiagnostic[] = [];
  for (const { componentId, version } of refs.values()) {
    let manifestPackageHash: string | undefined;
    let abiVersion: string | undefined;
    const custom = resolver?.resolveComponent?.(componentId, version);
    if (custom === false) {
      diagnostics.push({
        severity: 'error',
        level: 'error',
        code: 'UNRESOLVED_COMPONENT',
        message: `组件 ${componentId}@${version} 不可解析`,
        path: '/root_layout',
        source: 'designer-compile',
      });
      continue;
    }
    if (typeof custom === 'object' && custom !== null) {
      if (custom.manifest && typeof custom.manifest.package_hash === 'string') {
        manifestPackageHash = custom.manifest.package_hash;
      }
      if (typeof custom.abi_version === 'string') {
        abiVersion = custom.abi_version;
      } else if (custom.manifest && typeof custom.manifest.supported_runtime_abi === 'string') {
        abiVersion = custom.manifest.supported_runtime_abi;
      }
    }
    if (abiVersion === undefined) {
      const resolution = resolveComponent(componentId, version);
      if (!resolution.ok) {
        for (const diagnostic of resolution.diagnostics) {
          diagnostics.push({
            ...diagnostic,
            level: diagnostic.severity,
            source: diagnostic.source ?? 'component-registry',
          });
        }
        continue;
      }
      manifestPackageHash = resolution.entry.manifest.package_hash;
      abiVersion = resolution.entry.manifest.supported_runtime_abi;
    }
    components.push({
      registry_key: `${componentId}@${version}`,
      component_id: componentId,
      version,
      abi_version: abiVersion,
      package_hash: manifestPackageHash ?? deterministicPackageHash(`${componentId}@${version}`),
    });
  }
  if (diagnostics.length > 0) {
    return { ok: false, diagnostics };
  }
  return { ok: true, components };
}

function buildBindings(views: ViewDefinition[]): ResolvedBinding[] {
  const bindings: ResolvedBinding[] = [];
  for (const view of views) {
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
            ...(source.resource_version !== undefined ? { resource_version: source.resource_version } : {}),
          }),
      ...(dataSource.parameters ? { parameters: deepClone(dataSource.parameters) } : {}),
      ...(dataSource.pagination ? { pagination: deepClone(dataSource.pagination) } : {}),
      ...(dataSource.sort ? { sort: deepClone(dataSource.sort) } : {}),
      ...(dataSource.selection ? { selection: deepClone(dataSource.selection) } : {}),
    };
    bindings.push(base);
  }
  return bindings;
}

/**
 * 将设计器文档编译为可运行 Render Plan。存在 error 诊断时拒绝产出 plan，
 * 保证无效定义不会进入 Renderer。
 */
export function compileToRenderPlan(
  document: UiDefinition,
  options: CompileToRenderPlanOptions = {},
): CompileRenderPlanResult {
  const report = validateDesignerDocument(document, {
    ...(options.resolver ? { resolver: options.resolver } : {}),
    ...(options.maxDepth !== undefined ? { maxDepth: options.maxDepth } : {}),
    source: 'designer-compile',
  });
  if (!report.valid) {
    return { ok: false, diagnostics: report.diagnostics };
  }
  const view = getActiveView(document, options.activeViewId);
  if (!view) {
    return {
      ok: false,
      diagnostics: [
        {
          severity: 'error',
          level: 'error',
          code: 'MISSING_VIEW',
          message: '页面至少需要一个 View 才能编译 Render Plan',
          path: '/views',
          source: 'designer-compile',
        },
      ],
    };
  }
  const rootLayout = deepClone(view.layout);
  const componentResult = buildResolvedComponents(rootLayout, options.resolver);
  if (!componentResult.ok) {
    return { ok: false, diagnostics: componentResult.diagnostics };
  }
  const diagnostics: DesignerDiagnostic[] = report.diagnostics.filter((d) => d.level !== 'error');
  const revision = options.revision ?? Math.max(1, document.version ?? 1);
  const plan: RenderPlan = {
    plan_version: RENDER_PLAN_VERSION,
    page_id: document.page_id,
    page_title: document.title,
    revision,
    source: { definition_version: Math.max(1, document.version ?? 1) },
    root_layout: rootLayout,
    components: componentResult.components,
    bindings: buildBindings(Array.isArray(document.views) ? document.views : []),
    interactions: deepClone(Array.isArray(document.interactions) ? document.interactions : []),
    diagnostics: diagnostics.map(toPlainDiagnostic),
  };
  const planValidation = validateRenderPlan(plan);
  if (!planValidation.valid) {
    return {
      ok: false,
      diagnostics: planValidation.diagnostics.map((diagnostic) => ({
        ...diagnostic,
        level: diagnostic.severity,
        source: diagnostic.source ?? 'render-plan',
      })),
    };
  }
  return { ok: true, plan, diagnostics };
}
