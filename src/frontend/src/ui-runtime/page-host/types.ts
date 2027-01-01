import type { Diagnostic, RenderPlan, ResolvedBinding, UiDefinition } from '../../shared/contracts';
import type { FormDataSource, ListDataSource } from '../data-adapters';
import type { DetailDataSource } from '../detail';
import type { InteractionContext, InteractionExecutionResult } from '../interaction-runtime';
import type { PageContextDepartment, PageContextUser } from '../renderer';

export type RuntimePageStatus =
  | 'idle'
  | 'loading'
  | 'ready'
  | 'empty'
  | 'unsaved'
  | 'invalid'
  | 'error'
  | 'unauthorized'
  | 'forbidden';

export type RuntimeViewport = 'pc' | 'mobile' | number | { width: number; height?: number };

export interface RuntimePagePrincipal {
  user?: PageContextUser | null;
  department?: PageContextDepartment | null;
}

export type RuntimeBindingLoader = (
  binding: ResolvedBinding,
  context: InteractionContext,
  requestOptions?: { page: number },
) => Promise<unknown> | unknown;

/**
 * 可注入的数据源桥接：
 * - loadBinding：按 Render Plan binding 加载只读数据（测试可注入 fake data source）；
 * - list / form / detail：C2 数据源接口，保留给列表/表单/详情组件桥接使用。
 */
export interface RuntimePageDataSources {
  loadBinding?: RuntimeBindingLoader;
  list?: ListDataSource;
  form?: FormDataSource;
  detail?: DetailDataSource;
}

export interface BindingLoadState {
  binding_id: string;
  status: 'idle' | 'loading' | 'success' | 'empty' | 'error' | 'forbidden';
  data: unknown;
  error?: string;
}

export interface RuntimeCompileOptions {
  revision?: number;
  activeViewId?: string | null;
}

export interface RuntimeCompileSuccess {
  ok: true;
  plan: RenderPlan;
  diagnostics: Diagnostic[];
}

export interface RuntimeCompileFailure {
  ok: false;
  diagnostics: Diagnostic[];
}

export type RuntimeCompileResult = RuntimeCompileSuccess | RuntimeCompileFailure;

export interface RuntimeViewportInfo {
  width: number;
  height?: number;
  breakpoint: 'sm' | 'md' | 'lg' | 'xl';
  device: 'mobile' | 'tablet' | 'desktop';
  isMobile: boolean;
  isTablet: boolean;
  isDesktop: boolean;
}

export interface RuntimePageHostExpose {
  pageId: string;
  revision: number;
  viewport: RuntimeViewportInfo;
  plan: RenderPlan | null;
  status: RuntimePageStatus;
  diagnostics: Diagnostic[];
  load: () => Promise<void>;
  refresh: () => Promise<void>;
  getPageId: () => string;
  getRevision: () => number;
  getStatus: () => RuntimePageStatus;
  getViewport: () => RuntimeViewportInfo;
  getPlan: () => RenderPlan | null;
  getDefinition: () => UiDefinition | null;
  getDiagnostics: () => Diagnostic[];
  getBindingStates: () => BindingLoadState[];
  getInteractionContext: () => InteractionContext;
  getFeedback: () => InteractionExecutionResult[];
}
