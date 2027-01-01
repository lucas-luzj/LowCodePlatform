import { nextTick } from 'vue';
import { defineComponent, h } from 'vue';
import { mount } from '@vue/test-utils';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import type { InteractionDefinition, LayoutNode, RenderPlan, UiDefinition } from '../src/shared/contracts';
import { validateRenderPlan } from '../src/shared/contracts';
import {
  ViewportProvider,
  getTouchTargetSize,
  injectViewportContext,
  isTouchTargetSufficient,
  resolveBreakpoint,
  resolveDeviceClass,
  resolveResponsivePlanDetailed,
  useViewport,
} from '../src/ui-runtime/responsive';
import type { MediaQueryListLike, WindowLike } from '../src/ui-runtime/responsive';
import {
  clearRegistry,
  registerBuiltinComponents,
} from '../src/ui-runtime/component-registry';
import {
  compileToRenderPlan,
  createBlankDocument,
  createComponentNode,
  createLayoutNode,
} from '../src/designer/workbench';

function docWithRoot(
  children: LayoutNode[],
  rootProps: Record<string, unknown> = { direction: 'vertical', gap: 16, padding: 16 },
): UiDefinition {
  const doc = createBlankDocument();
  const view = doc.views[0];
  if (view && view.layout.type !== 'component') {
    view.layout.props = { ...rootProps } as typeof view.layout.props;
    view.layout.children = children;
  }
  return doc;
}

function findNode(node: LayoutNode, id: string): LayoutNode | undefined {
  if (node.id === id) {
    return node;
  }
  const children = node.type === 'component' ? node.component.children ?? [] : node.children;
  for (const child of children) {
    const found = findNode(child, id);
    if (found) {
      return found;
    }
  }
  return undefined;
}

function childIds(node: LayoutNode): string[] {
  const children = node.type === 'component' ? node.component.children ?? [] : node.children;
  return children.map((child) => child.id ?? '');
}

function buildResponsiveDocument(): { doc: UiDefinition; interaction: InteractionDefinition } {
  const title = createComponentNode('core.text', '1.0.0', { text: '标题' }, { id: 'title' });
  title.responsive = [{ breakpoint: 'sm', props: { span: 2 } }];

  const lowPriority = createComponentNode('core.text', '1.0.0', { text: '低优先级' }, { id: 'low_priority' });
  lowPriority.responsive = [{ breakpoint: 'sm', props: { priority: 20 } }];

  const highPriority = createComponentNode('core.text', '1.0.0', { text: '高优先级' }, { id: 'high_priority' });
  highPriority.responsive = [{ breakpoint: 'sm', props: { priority: 1 } }];

  const grid = createLayoutNode('grid', {
    id: 'main_grid',
    props: { columns: 3, gap: 16 },
    children: [title, lowPriority, highPriority],
  });
  grid.responsive = [{ breakpoint: 'sm', props: { columns: 1, gap: 8 } }];

  const hidden = createComponentNode('core.text', '1.0.0', { text: '仅 PC 显示' }, { id: 'desktop_only' });
  hidden.responsive = [{ breakpoint: 'sm', hidden: true }];

  const list = createComponentNode(
    'data.data_list',
    '1.0.0',
    {
      binding_id: 'orders_binding',
      columns: [{ field_id: 'order_no', title: '订单号' }],
    },
    { id: 'orders_list' },
  );

  const submit = createComponentNode('core.button', '1.0.0', { label: '提交订单' }, { id: 'submit_btn' });

  const interaction: InteractionDefinition = {
    interaction_id: 'submit_order',
    trigger: { type: 'click', source_node_id: 'submit_btn' },
    action: {
      type: 'command',
      command: {
        operation_id: 'submit_sales_order',
        operation_version: 1,
        target: { entity_id: 'sales_order' },
      },
    },
  };

  const doc = docWithRoot([grid, hidden, list, submit], { direction: 'horizontal', gap: 16, padding: 16 });
  doc.interactions = [interaction];
  return { doc, interaction };
}

function compile(doc: UiDefinition): RenderPlan {
  const result = compileToRenderPlan(doc, {
    resolver: { resolveOperation: () => true, resolveEntity: () => true },
  });
  if (!result.ok) {
    throw new Error(`测试文档应可编译：${result.diagnostics.map((d) => d.code).join(',')}`);
  }
  return result.plan;
}

describe('C5-01/C5-02 响应式断点与响应式解析', () => {
  beforeEach(() => {
    clearRegistry();
    registerBuiltinComponents();
  });

  it('断点与设备类别可配置，默认 mobile <768 / tablet 768-1023 / desktop >=1024', () => {
    expect(resolveBreakpoint(375)).toBe('sm');
    expect(resolveBreakpoint(768)).toBe('md');
    expect(resolveBreakpoint(1024)).toBe('lg');
    expect(resolveBreakpoint(1280)).toBe('xl');
    expect(resolveBreakpoint(750, { sm: 400, md: 700, lg: 900, xl: 1200 })).toBe('md');
    expect(resolveBreakpoint(950, { sm: 400, md: 700, lg: 900, xl: 1200 })).toBe('lg');

    expect(resolveDeviceClass(375)).toBe('mobile');
    expect(resolveDeviceClass(767)).toBe('mobile');
    expect(resolveDeviceClass(768)).toBe('tablet');
    expect(resolveDeviceClass(1023)).toBe('tablet');
    expect(resolveDeviceClass(1024)).toBe('desktop');
    expect(resolveDeviceClass(1280)).toBe('desktop');

    const custom = { mobileMax: 600, tabletMin: 601, tabletMax: 900, desktopMin: 901 };
    expect(resolveDeviceClass(500, custom)).toBe('mobile');
    expect(resolveDeviceClass(700, custom)).toBe('tablet');
    expect(resolveDeviceClass(950, custom)).toBe('desktop');
  });

  it('同一业务定义在 PC 与手机端布局不同但绑定与交互语义一致', () => {
    const { doc } = buildResponsiveDocument();
    const plan = compile(doc);
    const pc = resolveResponsivePlanDetailed(plan, { width: 1280 }, { cascade: true });
    const mobile = resolveResponsivePlanDetailed(plan, 375, { cascade: true });

    // PC：横向 Stack、3 列 Grid、桌面节点可见、列表保持原始 view_mode
    expect(pc.info.device).toBe('desktop');
    expect(pc.info.breakpoint).toBe('xl');
    expect(pc.plan.root_layout.type).toBe('stack');
    if (pc.plan.root_layout.type === 'stack') {
      expect(pc.plan.root_layout.props?.direction).toBe('horizontal');
      expect(childIds(pc.plan.root_layout)).toContain('desktop_only');
    }
    const pcGrid = findNode(pc.plan.root_layout, 'main_grid');
    expect(pcGrid?.type).toBe('grid');
    if (pcGrid?.type === 'grid') {
      expect(pcGrid.props?.columns).toBe(3);
      expect(childIds(pcGrid)).toEqual(['title', 'low_priority', 'high_priority']);
    }
    const pcList = findNode(pc.plan.root_layout, 'orders_list');
    if (pcList?.type === 'component') {
      expect(pcList.component.props?.['view_mode']).toBeUndefined();
    }

    // 手机：Stack 纵向、Grid 单列 + 覆盖 gap、隐藏桌面节点、优先级重排、列表降级为卡片
    expect(mobile.info.device).toBe('mobile');
    expect(mobile.info.breakpoint).toBe('sm');
    expect(mobile.info.isMobile).toBe(true);
    expect(mobile.info.touchTargetMin).toBe(44);
    expect(mobile.info.noForcedHorizontalScroll).toBe(true);
    expect(mobile.info.mobileDegradationApplied).toBe(true);
    expect(mobile.info.hiddenNodeIds).toContain('desktop_only');
    expect(mobile.info.priorityReordered).toBe(true);
    expect(mobile.info.appliedOverrides.length).toBeGreaterThan(0);

    if (mobile.plan.root_layout.type === 'stack') {
      expect(mobile.plan.root_layout.props?.direction).toBe('vertical');
      expect(childIds(mobile.plan.root_layout)).not.toContain('desktop_only');
    }
    const mobileGrid = findNode(mobile.plan.root_layout, 'main_grid');
    expect(mobileGrid?.type).toBe('grid');
    if (mobileGrid?.type === 'grid') {
      expect(mobileGrid.props?.columns).toBe(1);
      expect(mobileGrid.props?.gap).toBe(8);
      expect(childIds(mobileGrid)).toEqual(['high_priority', 'low_priority', 'title']);
      const titleNode = findNode(mobileGrid, 'title') as unknown as Record<string, unknown>;
      expect(titleNode['span']).toBe(2);
    }
    const mobileList = findNode(mobile.plan.root_layout, 'orders_list');
    expect(mobileList?.type).toBe('component');
    if (mobileList?.type === 'component') {
      expect(mobileList.component.props?.['view_mode']).toBe('cards');
    }
    expect(mobile.info.tableStrategies['orders_list']).toBe('cards');

    // 业务语义不变量：绑定、交互、组件清单完全一致，且响应式结果仍为合法 Render Plan
    expect(mobile.plan.bindings).toEqual(plan.bindings);
    expect(mobile.plan.interactions).toEqual(plan.interactions);
    expect(mobile.plan.components).toEqual(plan.components);
    expect(mobile.plan.page_id).toBe(plan.page_id);
    expect(validateRenderPlan(mobile.plan).valid).toBe(true);
    expect(validateRenderPlan(pc.plan).valid).toBe(true);
  });

  it('business_list 在移动端同样自动降级为卡片视图', () => {
    const list = createComponentNode(
      'data.business_list',
      '1.0.0',
      {
        binding_id: 'business_orders',
        columns: [{ field_id: 'order_no', title: '订单号' }],
        view_mode: 'auto',
      },
      { id: 'business_orders_list' },
    );
    const plan = compile(docWithRoot([list]));
    const mobile = resolveResponsivePlanDetailed(plan, 375, { cascade: true });
    const mobileList = findNode(mobile.plan.root_layout, 'business_orders_list');

    expect(mobileList?.type).toBe('component');
    if (mobileList?.type === 'component') {
      expect(mobileList.component.component_id).toBe('data.business_list');
      expect(mobileList.component.props?.['view_mode']).toBe('cards');
    }
    expect(mobile.info.tableStrategies['business_orders_list']).toBe('cards');
  });

  it('响应式覆盖支持级联开关、span/交互属性变化与显式表格降级策略', () => {
    const text = createComponentNode('core.text', '1.0.0', { text: '内容' }, { id: 'cascade_text' });
    text.responsive = [
      { breakpoint: 'md', hidden: true },
      { breakpoint: 'sm', props: { label: '覆盖', interaction_id: 'mobile_action' } },
    ];
    const button = createComponentNode('core.button', '1.0.0', { label: '按钮' }, { id: 'action_btn' });
    button.responsive = [{ breakpoint: 'sm', props: { interaction_id: 'mobile_submit' } }];
    const list = createComponentNode(
      'data.data_list',
      '1.0.0',
      {
        binding_id: 'orders_binding',
        columns: [{ field_id: 'order_no', title: '订单号' }],
        view_mode: 'table',
      },
      { id: 'pro_table' },
    );
    const doc = docWithRoot([text, button, list]);
    const plan = compile(doc);

    const cascaded = resolveResponsivePlanDetailed(plan, 375, { cascade: true });
    expect(cascaded.info.hiddenNodeIds).toContain('cascade_text');
    const mobileButton = findNode(cascaded.plan.root_layout, 'action_btn');
    if (mobileButton?.type === 'component') {
      expect(mobileButton.component.props?.['interaction_id']).toBe('mobile_submit');
    }
    expect(cascaded.info.tableStrategies['pro_table']).toBe('contained-scroll');
    const tableNode = findNode(cascaded.plan.root_layout, 'pro_table');
    if (tableNode?.type === 'component') {
      expect(tableNode.component.props?.['view_mode']).toBe('table');
    }

    const noCascade = resolveResponsivePlanDetailed(plan, 375, { cascade: false });
    expect(noCascade.info.hiddenNodeIds).not.toContain('cascade_text');
    const stillThere = findNode(noCascade.plan.root_layout, 'cascade_text');
    expect(stillThere).toBeDefined();

    // 显式 sm 覆盖 view_mode=card 归一化为 cards，优先于手机默认降级
    const cardDoc = createBlankDocument();
    const view = cardDoc.views[0];
    const cardList = createComponentNode(
      'data.data_list',
      '1.0.0',
      {
        binding_id: 'orders_binding',
        columns: [{ field_id: 'order_no', title: '订单号' }],
        view_mode: 'table',
      },
      { id: 'override_list' },
    );
    cardList.responsive = [{ breakpoint: 'sm', props: { view_mode: 'card' } }];
    if (view && view.layout.type !== 'component') {
      view.layout.children = [cardList];
    }
    const cardPlan = compile(cardDoc);
    const cardResolved = resolveResponsivePlanDetailed(cardPlan, 375);
    const overrideNode = findNode(cardResolved.plan.root_layout, 'override_list');
    if (overrideNode?.type === 'component') {
      expect(overrideNode.component.props?.['view_mode']).toBe('cards');
    }
    expect(cardResolved.info.tableStrategies['override_list']).toBe('cards');
  });

  it('触控区域工具函数返回手机 44px 最小尺寸并校验尺寸是否足够', () => {
    expect(getTouchTargetSize(375)).toBe(44);
    expect(getTouchTargetSize(1280)).toBe(32);
    expect(isTouchTargetSufficient(44)).toBe(true);
    expect(isTouchTargetSufficient(43)).toBe(false);
    expect(isTouchTargetSufficient(24)).toBe(false);
  });

  it('useViewport 响应注入的 window resize 与 matchMedia，并可停止监听', async () => {
    const resizeListeners = new Set<() => void>();
    const removed: string[] = [];
    const matchMedia = vi.fn((query: string): MediaQueryListLike => ({
      matches: false,
      media: query,
      addEventListener: () => undefined,
      removeEventListener: () => undefined,
    }));
    const mockWindow: WindowLike = {
      innerWidth: 375,
      innerHeight: 812,
      addEventListener: (type, listener) => {
        if (type === 'resize') {
          resizeListeners.add(listener);
        }
      },
      removeEventListener: (type, listener) => {
        if (type === 'resize') {
          resizeListeners.delete(listener);
          removed.push(type);
        }
      },
      matchMedia,
    };

    const viewport = useViewport({ window: mockWindow });
    expect(viewport.width.value).toBe(375);
    expect(viewport.breakpoint.value).toBe('sm');
    expect(viewport.device.value).toBe('mobile');
    expect(viewport.isMobile.value).toBe(true);
    expect(matchMedia).toHaveBeenCalledTimes(3);
    expect(matchMedia).toHaveBeenCalledWith('(max-width: 767px)');

    mockWindow.innerWidth = 800;
    mockWindow.innerHeight = 1024;
    for (const listener of resizeListeners) {
      listener();
    }
    await nextTick();
    expect(viewport.width.value).toBe(800);
    expect(viewport.breakpoint.value).toBe('md');
    expect(viewport.device.value).toBe('tablet');
    expect(viewport.isTablet.value).toBe(true);

    mockWindow.innerWidth = 1280;
    for (const listener of resizeListeners) {
      listener();
    }
    await nextTick();
    expect(viewport.breakpoint.value).toBe('xl');
    expect(viewport.device.value).toBe('desktop');
    expect(viewport.isDesktop.value).toBe(true);

    viewport.stop();
    expect(resizeListeners.size).toBe(0);
    expect(removed).toContain('resize');
  });

  it('useViewport 支持注入 matchMedia mock（无 resize 时按媒体查询推断设备）', async () => {
    const desktopListeners: Array<(event: { matches: boolean }) => void> = [];
    const queries: Record<string, MediaQueryListLike> = {
      '(max-width: 767px)': { matches: true, addEventListener: () => undefined, removeEventListener: () => undefined },
      '(min-width: 768px) and (max-width: 1023px)': {
        matches: false,
        addEventListener: () => undefined,
        removeEventListener: () => undefined,
      },
      '(min-width: 1024px)': {
        matches: false,
        addEventListener: (type, listener) => {
          if (type === 'change') {
            desktopListeners.push(listener);
          }
        },
        removeEventListener: () => undefined,
      },
    };
    const viewport = useViewport({
      window: { innerWidth: 375 },
      initialWidth: 375,
      matchMedia: (query) => queries[query] ?? { matches: false },
    });
    expect(viewport.isMobile.value).toBe(true);
    if (queries['(min-width: 1024px)']) {
      queries['(min-width: 1024px)'].matches = true;
    }
    if (queries['(max-width: 767px)']) {
      queries['(max-width: 767px)'].matches = false;
    }
    for (const listener of desktopListeners) {
      listener({ matches: true });
    }
    await nextTick();
    expect(viewport.width.value).toBe(1024);
    expect(viewport.device.value).toBe('desktop');
    viewport.stop();
  });

  it('ViewportProvider 通过 provide/inject 向下共享视口上下文', async () => {
    const Child = defineComponent({
      setup() {
        const ctx = injectViewportContext();
        return () =>
          h(
            'div',
            { 'data-testid': 'viewport-child' },
            ctx ? `${ctx.device.value}/${ctx.breakpoint.value}/${ctx.isMobile.value}` : 'missing',
          );
      },
    });
    const wrapper = mount(ViewportProvider, {
      props: { initialWidth: 375, initialHeight: 800 },
      slots: { default: () => h(Child) },
    });
    await nextTick();
    expect(wrapper.find('[data-testid="viewport-child"]').text()).toBe('mobile/sm/true');
    expect(wrapper.find('.f9-viewport-provider').attributes('data-breakpoint')).toBe('sm');
    expect(wrapper.find('.f9-viewport-provider').attributes('data-device')).toBe('mobile');
    wrapper.unmount();
  });
});
