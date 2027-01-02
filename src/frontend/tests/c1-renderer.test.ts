import { readFileSync } from 'node:fs';
import path from 'node:path';
import { defineComponent, h, nextTick, type Component } from 'vue';
import { mount } from '@vue/test-utils';
import { beforeEach, describe, expect, it } from 'vitest';
import type { ComponentManifest, Diagnostic, LayoutNode, RenderPlan } from '../src/shared/contracts';
import {
  clearRegistry,
  registerBuiltinComponents,
  registerComponentPackage,
} from '../src/ui-runtime/component-registry';
import {
  createPageContext,
  injectPageContext,
  LayoutNodeRenderer,
  parseRenderPlan,
  RenderPlanRenderer,
} from '../src/ui-runtime/renderer';
import type { ComponentEventPayload } from '../src/ui-runtime/renderer';

const REPO_ROOT = path.resolve(process.cwd(), '../..');
const SAMPLE_PLAN_PATH = path.join(REPO_ROOT, 'definitions/schemas/ui/samples/render-plan.valid.json');
const HASH = `sha256:${'b'.repeat(64)}`;

function loadSamplePlan(): RenderPlan {
  return JSON.parse(readFileSync(SAMPLE_PLAN_PATH, 'utf8')) as RenderPlan;
}

function createTestManifest(
  componentId: string,
  propsSchema: ComponentManifest['props_schema'] = { type: 'object', properties: {} },
): ComponentManifest {
  return {
    component_id: componentId,
    version: '1.0.0',
    author: { name: 'test' },
    package_hash: HASH,
    signature: {
      algorithm: 'ed25519',
      key_id: 'test-key',
      value: 'c2lnbmF0dXJlLWRlbW8tdmFsdWUtMDAwMDAwMDAwMDAw',
    },
    permissions: ['render'],
    capabilities: ['display'],
    network_access: { allowed: false },
    data_bindings: { supported_kinds: [] },
    supported_runtime_abi: '1.0',
    props_schema: propsSchema,
  };
}

/**
 * BC-FIX-006：registerComponent 仅接受内置白名单组件，非内置测试组件改由
 * registerComponentPackage 的 verified_package 通道注册（测试桩 verifier 恒通过）。
 */
function registerTestComponent(manifest: ComponentManifest, component: Component): void {
  registerComponentPackage(
    { source: 'verified_package', manifest, component },
    { verify: () => true },
  );
}

function resolvedRef(componentId: string, abiVersion = '1.0'): RenderPlan['components'][number] {
  return {
    registry_key: `${componentId}@1.0.0`,
    component_id: componentId,
    version: '1.0.0',
    abi_version: abiVersion,
    package_hash: HASH,
  };
}

function createPlan(rootLayout: LayoutNode, components: RenderPlan['components']): RenderPlan {
  return {
    plan_version: '1.0.0',
    page_id: 'renderer_test_page',
    revision: 1,
    root_layout: rootLayout,
    components,
    bindings: [],
    interactions: [],
    diagnostics: [],
  };
}

const throwState = { enabled: true };

const ThrowerWidget = defineComponent({
  name: 'ThrowerWidget',
  render() {
    if (throwState.enabled) {
      throw new Error('boom from widget');
    }
    return h('div');
  },
});

const OkWidget = defineComponent({
  name: 'OkWidget',
  render() {
    return h('div', { class: 'ok-widget' }, '正常组件');
  },
});

const ContextProbeWidget = defineComponent({
  name: 'ContextProbeWidget',
  setup() {
    const context = injectPageContext();
    return () =>
      h(
        'div',
        { class: 'ctx-probe' },
        JSON.stringify({
          page_id: context?.page_id,
          revision: context?.revision,
          user: context?.user?.id,
          department: context?.department?.id,
          route_id: context?.route_params['id'],
        }),
      );
  },
});

describe('RenderPlanRenderer 从固定 JSON Render Plan 渲染页面', () => {
  beforeEach(() => {
    clearRegistry();
    registerBuiltinComponents();
  });

  it('从固定样例 Render Plan 渲染出页面，无需手写业务页面组件', async () => {
    const plan = loadSamplePlan();
    const wrapper = mount(RenderPlanRenderer, { props: { plan } });
    await nextTick();

    expect(wrapper.find('[data-error-code="INVALID_RENDER_PLAN"]').exists()).toBe(false);
    expect(wrapper.find('[data-error-code="UNKNOWN_COMPONENT"]').exists()).toBe(false);
    expect(wrapper.find('.f9-layout-stack').exists()).toBe(true);
    expect(wrapper.find('h1').text()).toContain('销售订单');
    expect(wrapper.text()).toContain('订单列表');
    expect(wrapper.text()).toContain('提交订单');
    expect(wrapper.find('button.f9-button').exists()).toBe(true);
    expect(wrapper.find('.f9-datalist').exists()).toBe(true);

    const readyEvents = wrapper.emitted('ready');
    expect(readyEvents).toHaveLength(1);
    expect((readyEvents?.[0]?.[0] as RenderPlan).page_id).toBe('sales_order_list');
    const lifecycle = (wrapper.emitted('lifecycle') ?? []).map((args) => args[0]);
    expect(lifecycle).toContain('mounted');
    expect(lifecycle).toContain('ready');

    wrapper.unmount();
  });

  it('未知组件显示明确错误占位并输出结构化诊断', async () => {
    const plan = createPlan(
      {
        type: 'component',
        id: 'unknown_node',
        component: { component_id: 'core.unknown', version: '1.0.0' },
      },
      [resolvedRef('core.unknown')],
    );
    expect(parseRenderPlan(plan).valid).toBe(true);

    const wrapper = mount(RenderPlanRenderer, { props: { plan } });
    await nextTick();

    const placeholder = wrapper.find('[data-error-code="UNKNOWN_COMPONENT"]');
    expect(placeholder.exists()).toBe(true);
    expect(placeholder.text()).toContain('组件不可用：core.unknown@1.0.0');
    expect(placeholder.text()).toContain('UNKNOWN_COMPONENT');

    const diagnostics = (wrapper.emitted('diagnostic') ?? []).map((args) => args[0] as Diagnostic);
    expect(diagnostics.some((d) => d.code === 'UNKNOWN_COMPONENT')).toBe(true);

    wrapper.unmount();
  });

  it('ABI 不兼容的 Render Plan 被拒绝并展示诊断，不渲染布局', async () => {
    const plan = createPlan(
      {
        type: 'component',
        component: { component_id: 'core.text', version: '1.0.0', props: { text: 'hello' } },
      },
      [resolvedRef('core.text', '2.0')],
    );

    const wrapper = mount(RenderPlanRenderer, { props: { plan } });
    await nextTick();

    const invalid = wrapper.find('[data-error-code="INVALID_RENDER_PLAN"]');
    expect(invalid.exists()).toBe(true);
    expect(invalid.text()).toContain('UNSUPPORTED_ABI');
    expect(wrapper.find('.f9-text').exists()).toBe(false);

    wrapper.unmount();
  });

  it('非法属性显示错误占位并产生诊断', async () => {
    const plan = createPlan(
      {
        type: 'component',
        id: 'bad_props_node',
        component: {
          component_id: 'core.text',
          version: '1.0.0',
          props: { variant: 'heading', unknown_prop: true },
        },
      },
      [resolvedRef('core.text')],
    );
    expect(parseRenderPlan(plan).valid).toBe(true);

    const wrapper = mount(RenderPlanRenderer, { props: { plan } });
    await nextTick();

    const placeholder = wrapper.find('[data-error-code="MISSING_PROP"]');
    expect(placeholder.exists()).toBe(true);
    expect(placeholder.text()).toContain('UNKNOWN_PROP');
    expect(placeholder.text()).toContain('MISSING_PROP');

    const diagnostics = (wrapper.emitted('diagnostic') ?? []).map((args) => args[0] as Diagnostic);
    const codes = diagnostics.map((d) => d.code);
    expect(codes).toContain('MISSING_PROP');
    expect(codes).toContain('UNKNOWN_PROP');

    wrapper.unmount();
  });

  it('单个组件抛错被局部错误边界捕获，不影响其他组件与整页', async () => {
    registerTestComponent(createTestManifest('test.thrower'), ThrowerWidget);
    registerTestComponent(createTestManifest('test.ok'), OkWidget);

    const plan = createPlan(
      {
        type: 'stack',
        id: 'root_stack',
        props: { direction: 'vertical', gap: 8 },
        children: [
          {
            type: 'component',
            id: 'thrower_node',
            component: { component_id: 'test.thrower', version: '1.0.0' },
          },
          {
            type: 'component',
            id: 'ok_node',
            component: { component_id: 'test.ok', version: '1.0.0' },
          },
        ],
      },
      [resolvedRef('test.thrower'), resolvedRef('test.ok')],
    );

    const wrapper = mount(RenderPlanRenderer, { props: { plan } });
    await nextTick();

    expect(wrapper.find('.ok-widget').exists()).toBe(true);
    expect(wrapper.text()).toContain('正常组件');
    const errorPlaceholder = wrapper.find('[data-error-code="COMPONENT_RENDER_ERROR"]');
    expect(errorPlaceholder.exists()).toBe(true);
    expect(errorPlaceholder.text()).toContain('test.thrower');
    expect(errorPlaceholder.text()).toContain('boom from widget');
    expect(wrapper.find('[data-error-code="PAGE_RENDER_ERROR"]').exists()).toBe(false);

    const diagnostics = (wrapper.emitted('diagnostic') ?? []).map((args) => args[0] as Diagnostic);
    expect(diagnostics.some((d) => d.code === 'COMPONENT_RENDER_ERROR')).toBe(true);
    const errorEvents = wrapper.emitted('error') ?? [];
    expect(errorEvents.length).toBeGreaterThan(0);

    wrapper.unmount();
  });

  it('页面上下文通过 provide/inject 传递给组件', async () => {
    registerTestComponent(createTestManifest('test.context_probe'), ContextProbeWidget);
    const plan = createPlan(
      {
        type: 'component',
        id: 'context_node',
        component: { component_id: 'test.context_probe', version: '1.0.0' },
      },
      [resolvedRef('test.context_probe')],
    );
    plan.page_id = 'ctx_page';
    plan.revision = 5;

    const wrapper = mount(RenderPlanRenderer, {
      props: {
        plan,
        route_params: { id: '42' },
        user: { id: 'u1', name: '张三' },
        department: { id: 'd1', name: '销售部' },
      },
    });
    await nextTick();

    const probe = wrapper.find('.ctx-probe');
    expect(probe.exists()).toBe(true);
    const payload = JSON.parse(probe.text()) as Record<string, unknown>;
    expect(payload['page_id']).toBe('ctx_page');
    expect(payload['revision']).toBe(5);
    expect(payload['user']).toBe('u1');
    expect(payload['department']).toBe('d1');
    expect(payload['route_id']).toBe('42');

    wrapper.unmount();
  });


  it('RenderPlan 节点 visible_when 由宿主条件解析器求值，false 时不挂载节点', async () => {
    const plan = createPlan(
      {
        type: 'stack',
        id: 'visibility_root',
        children: [
          {
            type: 'component',
            id: 'conditional_text',
            visible_when: {
              expression_id: 'show_sensitive_panel',
              expression_version: 2,
              arguments: {},
            },
            component: {
              component_id: 'core.text',
              version: '1.0.0',
              props: { text: '条件面板内容' },
            },
          },
        ],
      },
      [resolvedRef('core.text')],
    );

    const hidden = mount(RenderPlanRenderer, {
      props: { plan, conditionEvaluator: () => false },
    });
    await nextTick();
    expect(hidden.text()).not.toContain('条件面板内容');
    hidden.unmount();

    const shown = mount(RenderPlanRenderer, {
      props: { plan, conditionEvaluator: () => true },
    });
    await nextTick();
    expect(shown.text()).toContain('条件面板内容');
    shown.unmount();
  });


  it('RenderPlan visible_when 解析器抛错时隐藏节点并保留错误码诊断', async () => {
    const plan = createPlan(
      {
        type: 'component',
        id: 'failed_visibility',
        visible_when: {
          expression_id: 'broken_expression',
          expression_version: 3,
          arguments: {},
        },
        component: {
          component_id: 'core.text',
          version: '1.0.0',
          props: { text: '解析异常时不得显示' },
        },
      },
      [resolvedRef('core.text')],
    );

    const wrapper = mount(RenderPlanRenderer, {
      props: {
        plan,
        conditionEvaluator: () => {
          throw Object.assign(new Error('expression version unavailable'), {
            code: 'EXPRESSION_VERSION_UNAVAILABLE',
          });
        },
      },
    });
    await nextTick();

    expect(wrapper.text()).not.toContain('解析异常时不得显示');
    const diagnostics = (wrapper.emitted('diagnostic') ?? []).map((args) => args[0] as Diagnostic);
    expect(diagnostics.some((diagnostic) => diagnostic.code === 'EXPRESSION_VERSION_UNAVAILABLE')).toBe(true);
    expect(diagnostics.some((diagnostic) => diagnostic.message.includes('expression version unavailable'))).toBe(false);
    wrapper.unmount();
  });

  it('RenderPlan visible_when 缺少解析器时 fail-closed 并报告诊断', async () => {
    const plan = createPlan(
      {
        type: 'component',
        id: 'unresolved_visibility',
        visible_when: {
          expression_id: 'unregistered_expression',
          expression_version: 1,
          arguments: {},
        },
        component: {
          component_id: 'core.text',
          version: '1.0.0',
          props: { text: '不得显示' },
        },
      },
      [resolvedRef('core.text')],
    );

    const wrapper = mount(RenderPlanRenderer, { props: { plan } });
    await nextTick();

    expect(wrapper.text()).not.toContain('不得显示');
    const diagnostics = (wrapper.emitted('diagnostic') ?? []).map((args) => args[0] as Diagnostic);
    expect(diagnostics.some((diagnostic) => diagnostic.code === 'CONDITION_UNRESOLVED')).toBe(true);
    wrapper.unmount();
  });

  it('createPageContext 支持可选 route params/user/department 并冻结上下文', () => {
    const minimal = createPageContext({ page_id: 'page_a', revision: 2 });
    expect(minimal.page_id).toBe('page_a');
    expect(minimal.revision).toBe(2);
    expect(minimal.route_params).toEqual({});
    expect(minimal.user).toBeNull();
    expect(minimal.department).toBeNull();
    expect(Object.isFrozen(minimal)).toBe(true);

    const full = createPageContext({
      page_id: 'page_b',
      revision: 3,
      params: { id: '7' },
      user: { id: 'u2' },
      department: { id: 'd2' },
    });
    expect(full.route_params['id']).toBe('7');
    expect(full.params['id']).toBe('7');
    expect(full.user?.id).toBe('u2');
    expect(full.department?.id).toBe('d2');
  });

  it('Stack/Grid/Flex 布局按声明渲染样式', async () => {
    const textNode = (id: string, text: string): LayoutNode => ({
      type: 'component',
      id,
      component: { component_id: 'core.text', version: '1.0.0', props: { text } },
    });
    const plan = createPlan(
      {
        type: 'stack',
        id: 'root',
        props: { direction: 'horizontal', gap: 16, padding: 8 },
        children: [
          {
            type: 'grid',
            id: 'grid',
            props: { columns: 2, gap: 12 },
            children: [textNode('cell_a', 'A'), textNode('cell_b', 'B')],
          },
          {
            type: 'flex',
            id: 'flex',
            props: { direction: 'column', justify: 'between', align: 'center', gap: 4 },
            children: [textNode('cell_c', 'C')],
          },
        ],
      },
      [resolvedRef('core.text')],
    );
    expect(parseRenderPlan(plan).valid).toBe(true);

    const wrapper = mount(RenderPlanRenderer, { props: { plan } });
    await nextTick();

    const stackStyle = wrapper.find('.f9-layout-stack').attributes('style') ?? '';
    expect(stackStyle).toContain('flex-direction: row');
    expect(stackStyle).toContain('gap: 16px');
    expect(stackStyle).toContain('padding: 8px');

    const gridStyle = wrapper.find('.f9-layout-grid').attributes('style') ?? '';
    expect(gridStyle).toContain('grid-template-columns: repeat(2, minmax(0, 1fr))');

    const flexStyle = wrapper.find('.f9-layout-flex').attributes('style') ?? '';
    expect(flexStyle).toContain('flex-direction: column');
    expect(flexStyle).toContain('justify-content: space-between');
    expect(flexStyle).toContain('align-items: center');

    wrapper.unmount();
  });

  it('Grid 子节点支持 span 列宽（直接渲染布局节点）', async () => {
    const gridNode = {
      type: 'grid',
      id: 'grid_span',
      props: { columns: 3, gap: 8 },
      children: [
        { type: 'stack', id: 'span_cell', span: 2, props: { direction: 'vertical' }, children: [] },
      ],
    } as unknown as LayoutNode;

    const wrapper = mount(LayoutNodeRenderer, { props: { node: gridNode } });
    await nextTick();
    const cell = wrapper.find('.f9-layout-grid__cell');
    expect(cell.exists()).toBe(true);
    expect(cell.attributes('style') ?? '').toContain('grid-column: span 2');
    wrapper.unmount();
  });

  it('组件事件通过渲染器向上转发', async () => {
    const plan = createPlan(
      {
        type: 'component',
        id: 'submit_btn',
        component: {
          component_id: 'core.button',
          version: '1.0.0',
          props: { label: '提交', interaction_id: 'submit_order' },
        },
      },
      [resolvedRef('core.button')],
    );
    const wrapper = mount(RenderPlanRenderer, { props: { plan } });
    await nextTick();

    await wrapper.find('button').trigger('click');
    const events = (wrapper.emitted('component-event') ?? []).map(
      (args) => args[0] as ComponentEventPayload,
    );
    expect(events).toHaveLength(1);
    expect(events[0]?.event).toBe('click');
    expect(events[0]?.component_id).toBe('core.button');
    expect(events[0]?.node_id).toBe('submit_btn');

    wrapper.unmount();
  });

  it('非法 Render Plan 不渲染布局并展示结构化诊断', async () => {
    const wrapper = mount(RenderPlanRenderer, { props: { plan: { plan_version: '1.0.0' } } });
    await nextTick();

    const invalid = wrapper.find('[data-error-code="INVALID_RENDER_PLAN"]');
    expect(invalid.exists()).toBe(true);
    expect(invalid.text()).toContain('MISSING_FIELD');
    expect(wrapper.emitted('error')).toBeTruthy();

    wrapper.unmount();
  });

  it('injectPageContext 在无 Provider 时返回 undefined', () => {
    let injected: ReturnType<typeof injectPageContext> = undefined;
    const Probe = defineComponent({
      setup() {
        injected = injectPageContext();
        return () => h('div');
      },
    });
    const wrapper = mount(Probe);
    expect(injected).toBeUndefined();
    wrapper.unmount();
  });
});
