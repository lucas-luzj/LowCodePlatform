import { computed, ref } from 'vue';

export interface AppRouteParams {
  appCode?: string;
  pageId?: string;
}

export interface AppRoute {
  path: string;
  name: string;
  title: string;
  description: string;
  params?: AppRouteParams;
}

export const appRoutes: readonly AppRoute[] = [
  {
    path: '/',
    name: 'home',
    title: '工作台',
    description: 'form9 前端工程基线（C0-04）：契约类型、API 客户端、Design Tokens 与目录分层。',
  },
  {
    path: '/runtime',
    name: 'runtime',
    title: 'UI Runtime',
    description:
      'ui-runtime 分层：renderer / component-registry / data-adapters / interaction-runtime / responsive / page-host；使用 #/runtime/{appCode}/{pageId} 渲染已保存页面。',
  },
  {
    path: '/designer',
    name: 'designer',
    title: 'Designer',
    description:
      'designer 分层：workbench / structure-tree / canvas / property-panel / command-history / validation / preview；使用 #/designer/{appCode}/{pageId} 打开页面设计器。',
  },
];

const NOT_FOUND_ROUTE: Omit<AppRoute, 'path'> = {
  name: 'not_found',
  title: '页面不存在',
  description: '未匹配到已注册的前端路由。',
};

const SEGMENT_PATTERN = /^[A-Za-z0-9][A-Za-z0-9_.-]{0,149}$/;

function decodeSegment(value: string): string | null {
  try {
    const decoded = decodeURIComponent(value);
    return SEGMENT_PATTERN.test(decoded) ? decoded : null;
  } catch {
    return null;
  }
}

export function normalizePath(raw: string): string {
  const withoutHash = raw.replace(/^#/, '');
  const withoutQuery = withoutHash.split('?')[0] ?? '';
  if (withoutQuery === '' || withoutQuery === '/') {
    return '/';
  }
  const trimmed = withoutQuery.replace(/\/+$/, '');
  return trimmed.startsWith('/') ? trimmed : `/${trimmed}`;
}

export function resolveRoute(path: string): AppRoute {
  const normalized = normalizePath(path);
  const matched = appRoutes.find((route) => route.path === normalized);
  if (matched) {
    return matched;
  }
  const segments = normalized.split('/').filter((segment) => segment.length > 0);
  if (segments.length === 1 && segments[0] === 'tasks') {
    return {
      path: normalized,
      name: 'tasks',
      title: '审批任务',
      description: '审批任务入口：加载当前主体待办 HumanTask，支持认领/完成/拒绝/转交（授权由服务端裁决）。',
    };
  }
  if (segments.length === 2 && segments[0] === 'tasks') {
    const appCode = decodeSegment(segments[1] ?? '');
    if (appCode) {
      return {
        path: normalized,
        name: 'tasks',
        title: '审批任务',
        description: `审批任务入口（应用 ${appCode}）`,
        params: { appCode },
      };
    }
  }
  if (segments.length === 3 && (segments[0] === 'designer' || segments[0] === 'runtime')) {
    const appCode = decodeSegment(segments[1] ?? '');
    const pageId = decodeSegment(segments[2] ?? '');
    if (appCode && pageId) {
      const isDesigner = segments[0] === 'designer';
      return {
        path: normalized,
        name: isDesigner ? 'designer_page' : 'runtime_page',
        title: isDesigner ? 'Designer 页面' : 'UI Runtime 页面',
        description: isDesigner
          ? `设计页面 ${pageId}（应用 ${appCode}）`
          : `运行页面 ${pageId}（应用 ${appCode}）`,
        params: { appCode, pageId },
      };
    }
  }
  return { ...NOT_FOUND_ROUTE, path: normalized };
}

const currentPath = ref(normalizePath(typeof window === 'undefined' ? '/' : window.location.hash));

export const currentRoute = computed<AppRoute>(() => resolveRoute(currentPath.value));

export function navigate(path: string): void {
  const normalized = normalizePath(path);
  currentPath.value = normalized;
  if (typeof window !== 'undefined' && normalizePath(window.location.hash) !== normalized) {
    window.location.hash = `#${normalized}`;
  }
}

export function initRouter(): () => void {
  if (typeof window === 'undefined') {
    return () => undefined;
  }
  const sync = (): void => {
    currentPath.value = normalizePath(window.location.hash);
  };
  window.addEventListener('hashchange', sync);
  sync();
  return () => {
    window.removeEventListener('hashchange', sync);
  };
}
