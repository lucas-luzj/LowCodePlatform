import { nextTick } from 'vue';
import { flushPromises, mount } from '@vue/test-utils';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import type { UiDefinition } from '../src/shared/contracts';
import { createApiClient, UiDefinitionApiClient } from '../src/shared/api-client';
import App from '../src/app-shell/App.vue';
import DesignerRouteView from '../src/app-shell/views/DesignerRouteView.vue';
import {
  appRoutes,
  currentRoute,
  initRouter,
  navigate,
  normalizePath,
  resolveRoute,
} from '../src/app-shell/router';
import {
  clearRegistry,
  registerBuiltinComponents,
} from '../src/ui-runtime/component-registry';
import { createBlankDocument, createComponentNode } from '../src/designer/workbench';

interface MockResponseInit {
  status?: number;
  body?: unknown;
}

function mockResponse(init: MockResponseInit = {}): Response {
  const status = init.status ?? 200;
  const rawBody = init.body === undefined ? '' : JSON.stringify(init.body);
  const response = {
    ok: status >= 200 && status < 300,
    status,
    statusText: '',
    headers: { get: () => null },
    text: () => Promise.resolve(rawBody),
  };
  return response as unknown as Response;
}

function buildRuntimePage(): UiDefinition {
  const doc = createBlankDocument({ page_id: 'sales_order_list', title: '销售订单列表' });
  const view = doc.views[0];
  if (view && view.layout.type !== 'component') {
    view.layout.children = [
      createComponentNode('core.text', '1.0.0', { text: '运行时页面内容' }, { id: 'runtime_text' }),
    ];
  }
  return doc;
}

function createBackend(definition: UiDefinition | null) {
  const calls: Array<{ url: string; method: string }> = [];
  const fetchImpl = vi.fn<typeof fetch>(async (input, init) => {
    const url = typeof input === 'string' ? input : input instanceof URL ? input.toString() : input.url;
    const method = init?.method ?? 'GET';
    calls.push({ url, method });
    const path = new URL(url).pathname;
    const uiMatch = /\/ui-definitions\/([^/]+)$/.exec(path);
    if (uiMatch && method === 'GET') {
      const pageId = decodeURIComponent(uiMatch[1] ?? '');
      if (!definition || pageId !== definition.page_id) {
        return mockResponse({
          status: 404,
          body: { code: 'UI_DEFINITION_NOT_FOUND', message: 'not found', correlation_id: 'corr-404' },
        });
      }
      return mockResponse({
        body: {
          page_id: definition.page_id,
          revision: 4,
          status: 'draft',
          schema_version: '1.0.0',
          content: definition,
          content_hash: 'sha256:' + 'a'.repeat(64),
          created_at: '2026-12-28T00:00:00+00:00',
          updated_at: '2026-12-28T00:00:00+00:00',
        },
      });
    }
    return mockResponse({ status: 404, body: { code: 'NOT_FOUND', message: `unexpected ${method} ${url}` } });
  });
  const apiClient = createApiClient({ baseUrl: 'https://api.form9.local', fetchImpl });
  return { fetchImpl, calls, apiClient };
}

describe('C7 app-shell 路由与页面接线', () => {
  beforeEach(() => {
    clearRegistry();
    registerBuiltinComponents();
    navigate('/');
  });

  it('hash 路由解析动态 designer/runtime 路径并保留既有基础路由', () => {
    expect(appRoutes.map((route) => route.path)).toEqual(['/', '/runtime', '/designer']);
    expect(resolveRoute('/').name).toBe('home');
    expect(resolveRoute('/runtime').name).toBe('runtime');
    expect(resolveRoute('/designer').name).toBe('designer');
    expect(resolveRoute('/missing').name).toBe('not_found');

    const designerRoute = resolveRoute('#/designer/sales_demo/sales_order_entry?tab=canvas');
    expect(designerRoute.name).toBe('designer_page');
    expect(designerRoute.params).toEqual({ appCode: 'sales_demo', pageId: 'sales_order_entry' });
    expect(designerRoute.path).toBe('/designer/sales_demo/sales_order_entry');

    const runtimeRoute = resolveRoute('/runtime/sales_demo/sales_order_list');
    expect(runtimeRoute.name).toBe('runtime_page');
    expect(runtimeRoute.params).toEqual({ appCode: 'sales_demo', pageId: 'sales_order_list' });

    const encodedRoute = resolveRoute('/runtime/sales%5Fdemo/sales%5Forder_list');
    expect(encodedRoute.params).toEqual({ appCode: 'sales_demo', pageId: 'sales_order_list' });

    expect(resolveRoute('/runtime/only_one').name).toBe('not_found');
    expect(resolveRoute('/runtime/a/b/c').name).toBe('not_found');
    expect(resolveRoute('/designer/bad%20segment/page_x').name).toBe('not_found');
    expect(normalizePath('#/designer/sales_demo/sales_order_entry/')).toBe(
      '/designer/sales_demo/sales_order_entry',
    );
  });

  it('navigate 更新 hash 并响应 hashchange 事件', async () => {
    const dispose = initRouter();
    navigate('/runtime/sales_demo/sales_order_list');
    expect(window.location.hash).toBe('#/runtime/sales_demo/sales_order_list');
    expect(currentRoute.value.name).toBe('runtime_page');

    window.location.hash = '#/designer/sales_demo/sales_order_entry';
    window.dispatchEvent(new Event('hashchange'));
    await nextTick();
    expect(currentRoute.value.name).toBe('designer_page');
    expect(currentRoute.value.params).toEqual({
      appCode: 'sales_demo',
      pageId: 'sales_order_entry',
    });

    navigate('/designer');
    expect(currentRoute.value.name).toBe('designer');
    dispose();
  });

  it('App 按 hash 路由切换 Designer / Runtime 视图，并支持主题切换', async () => {
    const definition = buildRuntimePage();
    const backend = createBackend(definition);
    navigate('/runtime/sales_demo/sales_order_list');
    const wrapper = mount(App, { props: { apiClient: backend.apiClient } });
    await flushPromises();
    await nextTick();

    expect(wrapper.find('[data-route="runtime"]').exists()).toBe(true);
    const host = wrapper.find('[data-testid="runtime-page-host"]');
    expect(host.attributes('data-state')).toBe('ready');
    expect(wrapper.find('.f9-text').text()).toBe('运行时页面内容');

    // 主题切换（C5 applyTheme）
    expect(document.documentElement.getAttribute('data-f9-theme')).toBe('light');
    await wrapper.find('[data-action="toggle-theme"]').trigger('click');
    expect(document.documentElement.getAttribute('data-f9-theme')).toBe('dark');
    await wrapper.find('[data-action="toggle-theme"]').trigger('click');
    expect(document.documentElement.getAttribute('data-f9-theme')).toBe('light');

    // 切换到设计器路由：404 → 空白页设计器
    navigate('/designer/sales_demo/sales_order_entry');
    await nextTick();
    await flushPromises();
    await nextTick();
    expect(wrapper.find('[data-route="designer"]').exists()).toBe(true);
    expect(wrapper.find('[data-testid="designer-workbench"]').exists()).toBe(true);
    expect(wrapper.find('[data-revision="true"]').text()).toContain('revision 0');

    // 未匹配路由展示不存在页面
    navigate('/not-registered');
    await nextTick();
    expect(wrapper.text()).toContain('页面不存在');

    wrapper.unmount();
  });

  it('Designer 路由加载 403/401 时展示明确错误信息', async () => {
    const forbiddenFetch = vi.fn<typeof fetch>().mockResolvedValue(
      mockResponse({
        status: 403,
        body: { code: 'FORBIDDEN', message: '无权访问设计器页面', correlation_id: 'corr-d-403' },
      }),
    );
    const forbiddenClient = createApiClient({
      baseUrl: 'https://api.form9.local',
      fetchImpl: forbiddenFetch,
    });
    const forbiddenWrapper = mount(DesignerRouteView, {
      props: {
        appCode: 'sales_demo',
        pageId: 'sales_order_entry',
        uiDefinitionApiClient: new UiDefinitionApiClient(forbiddenClient),
      },
    });
    await flushPromises();
    expect(forbiddenWrapper.attributes('data-state')).toBe('forbidden');
    const forbiddenPanel = forbiddenWrapper.find('[data-state-panel="forbidden"]');
    expect(forbiddenPanel.text()).toContain('403');
    expect(forbiddenPanel.text()).toContain('无权访问设计器页面');
    expect(forbiddenPanel.text()).toContain('corr-d-403');
    forbiddenWrapper.unmount();

    const unauthorizedFetch = vi.fn<typeof fetch>().mockResolvedValue(
      mockResponse({
        status: 401,
        body: { code: 'AUTH_UNAUTHORIZED', message: '未登录', correlation_id: 'corr-d-401' },
      }),
    );
    const unauthorizedClient = createApiClient({
      baseUrl: 'https://api.form9.local',
      fetchImpl: unauthorizedFetch,
    });
    const unauthorizedWrapper = mount(DesignerRouteView, {
      props: {
        appCode: 'sales_demo',
        pageId: 'sales_order_entry',
        uiDefinitionApiClient: new UiDefinitionApiClient(unauthorizedClient),
      },
    });
    await flushPromises();
    expect(unauthorizedWrapper.attributes('data-state')).toBe('unauthorized');
    const unauthorizedPanel = unauthorizedWrapper.find('[data-state-panel="unauthorized"]');
    expect(unauthorizedPanel.text()).toContain('401');
    expect(unauthorizedPanel.text()).toContain('未登录');
    unauthorizedWrapper.unmount();
  });
});
