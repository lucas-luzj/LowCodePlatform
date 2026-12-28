import { inject, provide } from 'vue';
import type { InjectionKey } from 'vue';

export interface PageContextUser {
  id: string;
  name?: string;
  roles?: string[];
}

export interface PageContextDepartment {
  id: string;
  name?: string;
}

export interface PageContextInit {
  page_id: string;
  revision: number;
  route_params?: Record<string, string>;
  params?: Record<string, string>;
  user?: PageContextUser | null;
  department?: PageContextDepartment | null;
}

export interface PageContext {
  readonly page_id: string;
  readonly revision: number;
  readonly route_params: Readonly<Record<string, string>>;
  readonly params: Readonly<Record<string, string>>;
  readonly user: PageContextUser | null;
  readonly department: PageContextDepartment | null;
}

export const PAGE_CONTEXT_KEY: InjectionKey<PageContext> = Symbol('form9.page-context');

export function createPageContext(init: PageContextInit): PageContext {
  const routeParams = { ...(init.route_params ?? init.params ?? {}) };
  const params = { ...(init.params ?? init.route_params ?? {}) };
  const user = init.user ? { ...init.user } : null;
  const department = init.department ? { ...init.department } : null;
  return Object.freeze({
    page_id: init.page_id,
    revision: init.revision,
    route_params: Object.freeze(routeParams),
    params: Object.freeze(params),
    user: user ? Object.freeze(user) : null,
    department: department ? Object.freeze(department) : null,
  });
}

export function providePageContext(context: PageContext): PageContext {
  provide(PAGE_CONTEXT_KEY, context);
  return context;
}

export function injectPageContext(): PageContext | undefined {
  return inject(PAGE_CONTEXT_KEY, undefined);
}
