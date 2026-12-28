import { nextTick } from 'vue';
import { mount } from '@vue/test-utils';
import { beforeEach, describe, expect, it } from 'vitest';
import App from '../src/app-shell/App.vue';
import { appRoutes, currentRoute, initRouter, navigate, normalizePath, resolveRoute } from '../src/app-shell/router';
import { designTokens } from '../src/shared/design-tokens';
import { isAbiCompatible } from '../src/ui-runtime/component-registry';
import { resolveBreakpoint } from '../src/ui-runtime/responsive';

describe('app-shell 路由与最小应用壳', () => {
  beforeEach(() => {
    navigate('/');
  });

  it('路由路径归一化与匹配', () => {
    expect(normalizePath('')).toBe('/');
    expect(normalizePath('#/')).toBe('/');
    expect(normalizePath('#/runtime/')).toBe('/runtime');
    expect(normalizePath('/designer?tab=canvas')).toBe('/designer');
    expect(normalizePath('runtime')).toBe('/runtime');
    expect(resolveRoute('/runtime').name).toBe('runtime');
    expect(resolveRoute('/designer').name).toBe('designer');
    expect(resolveRoute('/missing').name).toBe('not_found');
    expect(appRoutes.map((route) => route.path)).toEqual(['/', '/runtime', '/designer']);
  });

  it('navigate 更新当前路由并可监听 hashchange', () => {
    const dispose = initRouter();
    navigate('/runtime');
    expect(currentRoute.value.name).toBe('runtime');
    navigate('/designer');
    expect(currentRoute.value.name).toBe('designer');
    dispose();
  });

  it('App 挂载后展示基线首页，并可切换占位路由', async () => {
    const wrapper = mount(App);
    expect(wrapper.text()).toContain('form9 前端工程基线');
    expect(wrapper.text()).toContain('shared/api-client');

    await wrapper.find('a[href="#/runtime"]').trigger('click');
    await nextTick();
    expect(wrapper.text()).toContain('UI Runtime');
    expect(wrapper.text()).toContain('renderer');

    await wrapper.find('a[href="#/designer"]').trigger('click');
    await nextTick();
    expect(wrapper.text()).toContain('Designer');
    expect(wrapper.text()).toContain('structure-tree');

    wrapper.unmount();
  });
});

describe('ui-runtime 基线工具', () => {
  it('断点解析符合 design tokens', () => {
    expect(resolveBreakpoint(320)).toBe('sm');
    expect(resolveBreakpoint(designTokens.breakpoints.sm)).toBe('sm');
    expect(resolveBreakpoint(designTokens.breakpoints.md)).toBe('md');
    expect(resolveBreakpoint(designTokens.breakpoints.lg)).toBe('lg');
    expect(resolveBreakpoint(designTokens.breakpoints.xl)).toBe('xl');
  });

  it('组件 ABI 仅精确匹配 1.0', () => {
    expect(isAbiCompatible('1.0')).toBe(true);
    expect(isAbiCompatible('2.0')).toBe(false);
    expect(isAbiCompatible('1.1')).toBe(false);
  });
});
