import type { RenderPlan } from '../../shared/contracts';

export const RENDERER_CONTRACT_VERSION = '1.0.0';

/**
 * C1 渲染器上下文。渲染器只消费经过校验的 Render Plan，
 * 不执行任何页面内嵌源码。
 */
export interface RendererContext {
  plan: RenderPlan;
  locale: string;
  activeBreakpoint: 'sm' | 'md' | 'lg' | 'xl';
}

export { default as ComponentErrorBoundary } from './ComponentErrorBoundary.vue';
export { default as ComponentHost } from './ComponentHost.vue';
export { default as LayoutNodeRenderer } from './LayoutNodeRenderer.vue';
export { default as RenderPlanRenderer } from './RenderPlanRenderer.vue';
export {
  createRuntimeDiagnostic,
  injectDiagnosticsReporter,
  RENDERER_DIAGNOSTICS_KEY,
} from './diagnostics';
export type { RendererDiagnosticsReporter } from './diagnostics';
export {
  createPageContext,
  injectPageContext,
  PAGE_CONTEXT_KEY,
  providePageContext,
} from './page-context';
export type {
  PageContext,
  PageContextDepartment,
  PageContextInit,
  PageContextUser,
} from './page-context';
export { inspectRenderPlanLayout, MAX_LAYOUT_DEPTH, MAX_LAYOUT_NODES, parseRenderPlan } from './parse-plan';
export type { RenderPlanParseResult } from './parse-plan';
export type { ComponentErrorEventPayload, ComponentEventPayload } from './types';
