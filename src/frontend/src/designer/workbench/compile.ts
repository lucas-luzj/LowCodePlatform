import type { Diagnostic, RenderPlan, UiDefinition } from '../../shared/contracts';
import { compileRuntimePlan } from '../../ui-runtime/page-host/compile';
import { validateDesignerDocument } from '../validation';
import type { DesignerDiagnostic, DesignerReferenceResolver } from '../validation';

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

function toDesignerDiagnostic(diagnostic: Diagnostic): DesignerDiagnostic {
  return {
    severity: diagnostic.severity,
    level: diagnostic.severity,
    code: diagnostic.code,
    message: diagnostic.message,
    ...(diagnostic.path ? { path: diagnostic.path, propertyPath: diagnostic.path } : {}),
    ...(diagnostic.source ? { source: diagnostic.source } : {}),
    ...(diagnostic.related_ref ? { related_ref: diagnostic.related_ref } : {}),
  };
}

/**
 * 设计器侧 Render Plan 编译适配层：唯一权威编译器是
 * `ui-runtime/page-host/compile.ts#compileRuntimePlan`（Schema、组件 Registry/ABI/props、
 * 绑定、交互解析与 Render Plan 校验均在其中完成）。本函数不再保留独立的组件解析、
 * 绑定构造或 RenderPlan 组装逻辑，仅负责：
 * 1. 将设计器选项（activeViewId/revision）转交权威编译器；
 * 2. 当传入设计器专用的 `resolver`/`maxDepth` 时，用 `validateDesignerDocument`
 *    补充引用可解析性与布局深度诊断（不参与 RenderPlan 组装）；
 * 3. 将权威诊断映射为 `DesignerDiagnostic`。
 */
export function compileToRenderPlan(
  document: UiDefinition,
  options: CompileToRenderPlanOptions = {},
): CompileRenderPlanResult {
  const compiled = compileRuntimePlan(document, {
    ...(options.activeViewId !== undefined ? { activeViewId: options.activeViewId } : {}),
    ...(options.revision !== undefined ? { revision: options.revision } : {}),
  });
  if (!compiled.ok) {
    return { ok: false, diagnostics: compiled.diagnostics.map(toDesignerDiagnostic) };
  }

  if (options.resolver || options.maxDepth !== undefined) {
    const report = validateDesignerDocument(document, {
      ...(options.resolver ? { resolver: options.resolver } : {}),
      ...(options.maxDepth !== undefined ? { maxDepth: options.maxDepth } : {}),
      designQuality: false,
      source: 'designer-compile',
    });
    if (!report.valid) {
      return { ok: false, diagnostics: report.diagnostics };
    }
  }

  return {
    ok: true,
    plan: compiled.plan,
    diagnostics: compiled.diagnostics.map(toDesignerDiagnostic),
  };
}
