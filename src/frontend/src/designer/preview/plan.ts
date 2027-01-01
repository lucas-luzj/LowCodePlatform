import type { LayoutNode, RenderPlan, UiDefinition } from '../../shared/contracts';
import type { ResponsiveResolutionInfo, ResolveResponsiveOptions } from '../../ui-runtime/responsive';
import { resolveResponsivePlanDetailed } from '../../ui-runtime/responsive';
import type { DesignerReferenceResolver } from '../validation';
import { compileToRenderPlan } from '../workbench/compile';
import type { CompileRenderPlanResult } from '../workbench/compile';
import { deepClone } from '../workbench/document-utils';
import type { PreviewViewport } from './types';

export const DEFAULT_PREVIEW_TEST_DATA: Record<string, unknown> = {
  rows: [
    {
      id: 'preview_row_1',
      order_no: 'PREVIEW-001',
      title: '预览示例数据',
      customer: '示例客户',
      amount: 100,
      status: 'draft',
    },
  ],
};

/** 预览视口模拟宽度：PC 按 1280px 桌面断点，手机按 375px 窄屏断点。 */
export const PREVIEW_VIEWPORT_WIDTHS: Record<PreviewViewport, number> = {
  pc: 1280,
  mobile: 375,
};

export interface PreviewPlanOptions {
  activeViewId?: string | null;
  revision?: number;
  resolver?: DesignerReferenceResolver;
  testData?: Record<string, unknown>;
  /** 是否注入预览测试数据（默认 true；false 用于与生产编译逐字段一致性验证）。 */
  injectTestData?: boolean;
}

export interface PreviewResponsiveOptions {
  widths?: Partial<Record<PreviewViewport, number>>;
  resolve?: ResolveResponsiveOptions;
}

export interface PreviewResponsiveResult {
  plan: RenderPlan;
  info: ResponsiveResolutionInfo;
  viewportWidth: number;
}

function injectPreviewData(node: LayoutNode, testData: Record<string, unknown>): void {
  if (node.type === 'component') {
    if (['data.data_list', 'data.business_list'].includes(node.component.component_id)) {
      const props = { ...(node.component.props ?? {}) };
      if (props['rows'] === undefined) {
        const rows = testData['rows'];
        props['rows'] = deepClone(Array.isArray(rows) ? rows : DEFAULT_PREVIEW_TEST_DATA['rows']);
      }
      node.component.props = props;
    }
    for (const child of node.component.children ?? []) {
      injectPreviewData(child, testData);
    }
    return;
  }
  for (const child of node.children) {
    injectPreviewData(child, testData);
  }
}

/**
 * 在克隆后的 UiDefinition 上注入预览测试数据，原文档保持不变；注入后的定义随后
 * 交由唯一权威编译器（compileRuntimePlan）统一校验与编译，不在编译结果上二次分叉。
 */
function preparePreviewDocument(document: UiDefinition, options: PreviewPlanOptions): UiDefinition {
  if (options.injectTestData === false) {
    return document;
  }
  let cloned: UiDefinition;
  try {
    cloned = deepClone(document);
  } catch {
    // 循环/不可序列化文档交由权威编译器返回结构化诊断。
    return document;
  }
  if (typeof cloned !== 'object' || cloned === null) {
    return document;
  }
  const views = Array.isArray(cloned.views) ? cloned.views : [];
  const view = options.activeViewId
    ? (views.find((item) => item && item.view_id === options.activeViewId) ?? views[0])
    : views[0];
  if (view && view.layout) {
    const testData = { ...DEFAULT_PREVIEW_TEST_DATA, ...(options.testData ?? {}) };
    injectPreviewData(view.layout, testData);
  }
  return cloned;
}

/**
 * 生成预览用 Render Plan：克隆 UiDefinition → 注入预览测试数据 → 调用与生产
 * RuntimePageHost 相同的权威编译链（compileToRenderPlan → compileRuntimePlan）。
 */
export function createPreviewPlan(
  document: UiDefinition,
  options: PreviewPlanOptions = {},
): CompileRenderPlanResult {
  const prepared = preparePreviewDocument(document, options);
  return compileToRenderPlan(prepared, {
    ...(options.activeViewId !== undefined ? { activeViewId: options.activeViewId } : {}),
    ...(options.revision !== undefined ? { revision: options.revision } : {}),
    ...(options.resolver ? { resolver: options.resolver } : {}),
  });
}

/**
 * 对预览 Render Plan 应用响应式解析（与生产 Runtime 共用 resolveResponsivePlan）。
 */
export function resolvePreviewPlan(
  plan: RenderPlan,
  viewport: PreviewViewport,
  options: PreviewResponsiveOptions = {},
): PreviewResponsiveResult {
  const viewportWidth = options.widths?.[viewport] ?? PREVIEW_VIEWPORT_WIDTHS[viewport];
  const resolution = resolveResponsivePlanDetailed(plan, viewportWidth, options.resolve ?? {});
  return {
    plan: resolution.plan,
    info: resolution.info,
    viewportWidth,
  };
}

/**
 * 一步生成响应式预览计划：compile → resolveResponsivePlan。
 * 仍复用正式 Renderer 消费的 Render Plan 结构。
 */
export function createResponsivePreviewPlan(
  document: UiDefinition,
  viewport: PreviewViewport,
  options: PreviewPlanOptions & PreviewResponsiveOptions = {},
): { ok: true; plan: RenderPlan; info: ResponsiveResolutionInfo; diagnostics: CompileRenderPlanResult['diagnostics'] } | { ok: false; diagnostics: CompileRenderPlanResult['diagnostics'] } {
  const base = createPreviewPlan(document, options);
  if (!base.ok) {
    return { ok: false, diagnostics: base.diagnostics };
  }
  const resolved = resolvePreviewPlan(base.plan, viewport, {
    ...(options.widths ? { widths: options.widths } : {}),
    ...(options.resolve ? { resolve: options.resolve } : {}),
  });
  return { ok: true, plan: resolved.plan, info: resolved.info, diagnostics: base.diagnostics };
}
