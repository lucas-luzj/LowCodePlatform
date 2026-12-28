import { nextTick } from 'vue';
import { mount } from '@vue/test-utils';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import type { RenderPlan, UiDefinition } from '../src/shared/contracts';
import {
  applyTheme,
  checkContrast,
  contrastRatio,
  designTokens,
  getThemeTokens,
  meetsContrast,
  resolveTokenColor,
  themeColorPairs,
  themeToCssText,
  themeToCssVariables,
} from '../src/shared/design-tokens';
import type { ThemeTarget } from '../src/shared/design-tokens';
import {
  PreviewPanel,
  createPreviewPlan,
  createResponsivePreviewPlan,
  resolvePreviewPlan,
} from '../src/designer/preview';
import { RenderPlanRenderer } from '../src/ui-runtime/renderer';
import {
  clearRegistry,
  registerBuiltinComponents,
} from '../src/ui-runtime/component-registry';
import {
  createAddInteractionCommand,
  createAddNodeCommand,
} from '../src/designer/command-history';
import {
  compileToRenderPlan,
  createBlankDocument,
  createComponentNode,
  createDesignerState,
  createLayoutNode,
} from '../src/designer/workbench';
import type { ResponsiveResolutionInfo } from '../src/ui-runtime/responsive';

function createMockTarget(): ThemeTarget & { props: Record<string, string>; attributes: Record<string, string> } {
  const props: Record<string, string> = {};
  const attributes: Record<string, string> = {};
  return {
    props,
    attributes,
    style: {
      setProperty: (name: string, value: string) => {
        props[name] = value;
      },
    },
    setAttribute: (name: string, value: string) => {
      attributes[name] = value;
    },
  };
}

function buildPreviewDocument(): UiDefinition {
  const doc = createBlankDocument({ page_id: 'preview_orders', title: '预览订单页' });
  const view = doc.views[0];
  if (!view || view.layout.type === 'component') {
    return doc;
  }
  const grid = createLayoutNode('grid', {
    id: 'preview_grid',
    props: { columns: 3, gap: 12 },
    children: [
      createComponentNode('core.text', '1.0.0', { text: '订单标题' }, { id: 'preview_title' }),
      createComponentNode('core.text', '1.0.0', { text: '订单说明' }, { id: 'preview_desc' }),
      createComponentNode('core.text', '1.0.0', { text: '订单备注' }, { id: 'preview_note' }),
    ],
  });
  const list = createComponentNode(
    'data.data_list',
    '1.0.0',
    {
      binding_id: 'orders_binding',
      title: '订单列表',
      columns: [{ field_id: 'order_no', title: '订单号' }],
    },
    { id: 'preview_list' },
  );
  const button = createComponentNode('core.button', '1.0.0', { label: '提交订单' }, { id: 'preview_submit' });
  view.layout.children = [grid, list, button];
  doc.interactions = [
    {
      interaction_id: 'submit_order',
      trigger: { type: 'click', source_node_id: 'preview_submit' },
      action: {
        type: 'command',
        command: {
          operation_id: 'submit_sales_order',
          operation_version: 1,
          target: { entity_id: 'sales_order' },
        },
      },
      result_handling: {
        success: {
          feedback: {
            success: { message: '订单已提交', tone: 'success' },
          },
        },
      },
      feedback: {
        loading: { message: '正在提交订单...' },
      },
    },
  ];
  return doc;
}

describe('C5-03 Design Tokens 与主题', () => {
  it('扩展 tokens 保留既有导出并提供语义颜色、密度、断点、触控与对比度 token', () => {
    expect(designTokens.breakpoints).toEqual({ sm: 480, md: 768, lg: 1024, xl: 1280 });
    expect(designTokens.spacing.md).toBe(12);
    expect(designTokens.density.compact.controlHeight).toBeLessThan(designTokens.density.comfortable.controlHeight);
    expect(designTokens.touchTarget.min).toBe(44);
    expect(designTokens.contrast.normalText).toBe(4.5);
    expect(designTokens.devices.mobileMax).toBe(767);
    expect(designTokens.devices.desktopMin).toBe(1024);
    expect(designTokens.color.focusRing).toBeTruthy();

    const light = getThemeTokens('light');
    const dark = getThemeTokens('dark');
    expect(light.name).toBe('light');
    expect(dark.name).toBe('dark');
    expect(light.color.bgCanvas).not.toBe(dark.color.bgCanvas);
    expect(light.color.textPrimary).not.toBe(dark.color.textPrimary);
    expect(getThemeTokens('default').name).toBe('light');
    expect(getThemeTokens('unknown-theme').name).toBe('light');
  });

  it('applyTheme / CSS 变量输出只影响 Presentation，不修改 UI Definition 与 Operation 语义', () => {
    const doc = buildPreviewDocument();
    const before = JSON.stringify(doc);
    const planBefore = compileToRenderPlan(doc, {
      resolver: { resolveOperation: () => true, resolveEntity: () => true },
    });
    expect(planBefore.ok).toBe(true);
    if (!planBefore.ok) {
      return;
    }

    const target = createMockTarget();
    const applied = applyTheme('dark', target);
    expect(applied.theme).toBe('dark');
    expect(target.attributes['data-f9-theme']).toBe('dark');
    expect(target.props['--f9-color-bg-canvas']).toBe('#0f172a');
    expect(target.props['--f9-touch-target-min']).toBe('44px');
    expect(applied.variables['--f9-color-text-primary']).toBe(darkColor('textPrimary'));
    expect(themeToCssVariables('light')['--f9-color-bg-surface']).toBe('#ffffff');
    expect(themeToCssVariables('dark')['--f9-color-bg-surface']).toBe('#1e293b');
    expect(themeToCssText('dark')).toContain(":root[data-f9-theme='dark']");
    expect(themeToCssText('dark')).toContain('--f9-color-bg-canvas: #0f172a;');
    expect(themeToCssVariables('dark')['--f9-font-base']).toContain('Segoe UI');

    // 定义与编译结果（绑定/交互/组件）不因主题改变
    expect(JSON.stringify(doc)).toBe(before);
    const planAfter = compileToRenderPlan(doc, {
      resolver: { resolveOperation: () => true, resolveEntity: () => true },
    });
    expect(planAfter.ok).toBe(true);
    if (planAfter.ok) {
      expect(planAfter.plan.interactions).toEqual(planBefore.plan.interactions);
      expect(planAfter.plan.bindings).toEqual(planBefore.plan.bindings);
      expect(planAfter.plan.components).toEqual(planBefore.plan.components);
      expect(planAfter.plan.root_layout).toEqual(planBefore.plan.root_layout);
    }
  });

  it('基于 token 颜色计算 WCAG 对比度并判定阈值', () => {
    const ratio = contrastRatio('#000000', '#ffffff');
    expect(ratio).not.toBeNull();
    expect(ratio ?? 0).toBeGreaterThan(20);
    expect(contrastRatio('#ffffff', '#ffffff')).toBe(1);
    expect(meetsContrast('#000000', '#ffffff')).toBe(true);
    expect(meetsContrast('#eeeeee', '#ffffff')).toBe(false);

    const passing = checkContrast('textPrimary', 'bgSurface', { theme: 'light' });
    expect(passing?.passes).toBe(true);
    const failing = checkContrast('#eeeeee', '#ffffff');
    expect(failing?.passes).toBe(false);
    expect(failing?.ratio ?? 0).toBeLessThan(4.5);

    expect(resolveTokenColor('var(--f9-color-primary)', 'light')).toBe('#2563eb');
    expect(resolveTokenColor('--f9-color-text-primary', 'dark')).toBe('#f1f5f9');
    expect(resolveTokenColor('#123456')).toBe('#123456');
    expect(resolveTokenColor('not-a-token')).toBeNull();

    for (const theme of ['light', 'dark'] as const) {
      for (const pair of themeColorPairs(theme)) {
        const result = checkContrast(pair.foreground, pair.background, {
          theme,
          threshold: pair.threshold,
        });
        expect(result, `${theme}:${pair.name}`).not.toBeNull();
        expect(result?.passes, `${theme}:${pair.name} ratio=${result?.ratio}`).toBe(true);
      }
    }
  });
});

function darkColor(name: keyof ReturnType<typeof getThemeTokens>['color']): string {
  return getThemeTokens('dark').color[name];
}

describe('C5-04 Preview 与生产 Runtime 共用 Renderer', () => {
  beforeEach(() => {
    clearRegistry();
    registerBuiltinComponents();
  });

  it('PreviewPanel 通过 compile → resolveResponsivePlan → RenderPlanRenderer 渲染，PC/手机布局不同', async () => {
    const store = createDesignerState();
    store.dispatch(
      createAddNodeCommand({
        parentId: 'view:main_view',
        node: createLayoutNode('grid', { id: 'preview_grid', props: { columns: 3, gap: 12 } }),
      }),
    );
    store.dispatch(
      createAddNodeCommand({
        parentId: 'preview_grid',
        node: createComponentNode('core.text', '1.0.0', { text: '订单标题' }, { id: 'preview_title' }),
      }),
    );
    store.dispatch(
      createAddNodeCommand({
        parentId: 'preview_grid',
        node: createComponentNode('core.text', '1.0.0', { text: '订单说明' }, { id: 'preview_desc' }),
      }),
    );
    store.dispatch(
      createAddNodeCommand({
        parentId: 'preview_grid',
        node: createComponentNode('core.text', '1.0.0', { text: '订单备注' }, { id: 'preview_note' }),
      }),
    );
    store.dispatch(
      createAddNodeCommand({
        parentId: 'view:main_view',
        node: createComponentNode(
          'data.data_list',
          '1.0.0',
          {
            binding_id: 'orders_binding',
            columns: [{ field_id: 'order_no', title: '订单号' }],
          },
          { id: 'preview_list' },
        ),
      }),
    );
    store.dispatch(
      createAddNodeCommand({
        parentId: 'view:main_view',
        node: createComponentNode('core.button', '1.0.0', { label: '提交订单' }, { id: 'preview_submit' }),
      }),
    );
    store.dispatch(
      createAddInteractionCommand({
        interaction: {
          interaction_id: 'submit_order',
          trigger: { type: 'click', source_node_id: 'preview_submit' },
          action: {
            type: 'command',
            command: {
              operation_id: 'submit_sales_order',
              operation_version: 1,
              target: { entity_id: 'sales_order' },
            },
          },
          result_handling: {
            success: { feedback: { success: { message: '订单已提交', tone: 'success' } } },
          },
          feedback: { loading: { message: '正在提交订单...' } },
        },
      }),
    );

    const fetchSpy = vi.spyOn(globalThis, 'fetch');
    const wrapper = mount(PreviewPanel, { props: { store } });
    await nextTick();

    // 与生产 Runtime 共用 RenderPlanRenderer 与 Component Registry
    expect(wrapper.findComponent(RenderPlanRenderer).exists()).toBe(true);
    expect(wrapper.find('.f9-renderer').exists()).toBe(true);

    // PC 视口：1280px / desktop / xl / 3 列网格 / 列表 auto
    expect(wrapper.find('[data-testid="preview-panel"]').attributes('data-breakpoint')).toBe('xl');
    expect(wrapper.find('[data-testid="preview-panel"]').attributes('data-device')).toBe('desktop');
    expect(wrapper.find('[data-viewport-active="pc"]').attributes('data-viewport-width')).toBe('1280');
    expect(wrapper.find('.f9-layout-grid').attributes('style')).toContain('repeat(3, minmax(0, 1fr))');
    expect(wrapper.find('.f9-datalist').classes()).toContain('f9-datalist--auto');

    const vm = wrapper.vm as unknown as {
      getPlan: () => RenderPlan | null;
      getBreakpoint: () => string | null;
      getDevice: () => string | null;
      getResponsiveInfo: () => ResponsiveResolutionInfo | null;
    };
    expect(vm.getBreakpoint()).toBe('xl');
    expect(vm.getDevice()).toBe('desktop');
    expect(vm.getPlan()?.interactions[0]?.action.type).toBe('command');

    // 手机视口：375px / mobile / sm / 单列网格 / 列表降级为卡片
    await wrapper.find('[data-viewport-switch="mobile"]').trigger('click');
    await nextTick();
    expect(wrapper.find('[data-viewport-active="mobile"]').attributes('data-viewport-width')).toBe('375');
    expect(wrapper.find('[data-testid="preview-panel"]').attributes('data-breakpoint')).toBe('sm');
    expect(wrapper.find('[data-testid="preview-panel"]').attributes('data-device')).toBe('mobile');
    expect(wrapper.find('.f9-layout-grid').attributes('style')).toContain('repeat(1, minmax(0, 1fr))');
    expect(wrapper.find('.f9-datalist').classes()).toContain('f9-datalist--cards');
    expect(vm.getBreakpoint()).toBe('sm');
    expect(vm.getResponsiveInfo()?.noForcedHorizontalScroll).toBe(true);
    expect(vm.getPlan()?.interactions).toEqual(
      (() => {
        const base = createPreviewPlan(store.getState().document);
        return base.ok ? base.plan.interactions : [];
      })(),
    );

    // 模拟交互：显示模拟反馈，不发起真实 fetch / Operation
    await wrapper.find('button.f9-button').trigger('click');
    await nextTick();
    const logItems = wrapper.findAll('[data-preview-log="true"] li');
    expect(logItems).toHaveLength(1);
    expect(logItems[0]?.attributes('data-simulated-kind')).toBe('command');
    expect(logItems[0]?.attributes('data-simulated-feedback')).toBe('订单已提交');
    expect(logItems[0]?.text()).toContain('submit_sales_order');
    expect(logItems[0]?.text()).toContain('未触发真实业务副作用');
    expect(logItems[0]?.text()).toContain('订单已提交');
    expect(fetchSpy).not.toHaveBeenCalled();
    expect(wrapper.emitted('simulated-command')).toHaveLength(1);

    fetchSpy.mockRestore();
    wrapper.unmount();
  });

  it('createResponsivePreviewPlan / resolvePreviewPlan 复用响应式解析与测试数据注入', () => {
    const doc = buildPreviewDocument();
    const original = JSON.stringify(doc);
    const pc = createResponsivePreviewPlan(doc, 'pc');
    const mobile = createResponsivePreviewPlan(doc, 'mobile');
    expect(pc.ok).toBe(true);
    expect(mobile.ok).toBe(true);
    if (!pc.ok || !mobile.ok) {
      return;
    }
    expect(pc.info.device).toBe('desktop');
    expect(mobile.info.device).toBe('mobile');
    const pcGrid = findLayoutNode(pc.plan.root_layout, 'preview_grid');
    const mobileGrid = findLayoutNode(mobile.plan.root_layout, 'preview_grid');
    expect(pcGrid?.type === 'grid' ? pcGrid.props?.columns : null).toBe(3);
    expect(mobileGrid?.type === 'grid' ? mobileGrid.props?.columns : null).toBe(1);
    const mobileList = findLayoutNode(mobile.plan.root_layout, 'preview_list');
    expect(mobileList?.type).toBe('component');
    if (mobileList?.type === 'component') {
      expect(mobileList.component.props?.['view_mode']).toBe('cards');
      expect(Array.isArray(mobileList.component.props?.['rows'])).toBe(true);
    }
    expect(JSON.stringify(doc)).toBe(original);
    expect(mobile.plan.interactions).toEqual(pc.plan.interactions);
    expect(mobile.plan.bindings).toEqual(pc.plan.bindings);

    // resolvePreviewPlan 对已编译计划做响应式解析
    const base = createPreviewPlan(doc);
    expect(base.ok).toBe(true);
    if (base.ok) {
      const resolved = resolvePreviewPlan(base.plan, 'mobile', { widths: { mobile: 360 } });
      expect(resolved.viewportWidth).toBe(360);
      expect(resolved.info.isMobile).toBe(true);
      expect(resolved.plan.interactions).toEqual(base.plan.interactions);
    }
  });
});

function findLayoutNode(node: UiDefinition['layout'], id: string): UiDefinition['layout'] | undefined {
  if (node.id === id) {
    return node;
  }
  const children = node.type === 'component' ? node.component.children ?? [] : node.children;
  for (const child of children) {
    const found = findLayoutNode(child, id);
    if (found) {
      return found;
    }
  }
  return undefined;
}
