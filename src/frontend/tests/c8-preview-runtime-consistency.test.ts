import { nextTick } from 'vue';
import { flushPromises, mount } from '@vue/test-utils';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import type {
  InteractionDefinition,
  LayoutNode,
  UiDefinition,
} from '../src/shared/contracts';
import { createApiClient, UiDefinitionApiClient } from '../src/shared/api-client';
import {
  clearRegistry,
  registerBuiltinComponents,
} from '../src/ui-runtime/component-registry';
import {
  createBlankDocument,
  createComponentNode,
  createLayoutNode,
} from '../src/designer/workbench';
import { createPreviewPlan, resolvePreviewPlan } from '../src/designer/preview';
import PreviewPanel from '../src/designer/preview/PreviewPanel.vue';
import { compileRuntimePlan } from '../src/ui-runtime/page-host';
import { resolveResponsivePlanDetailed } from '../src/ui-runtime/responsive';
import RuntimePageHost from '../src/ui-runtime/page-host/RuntimePageHost.vue';
import RenderPlanRenderer from '../src/ui-runtime/renderer/RenderPlanRenderer.vue';

function buildConsistencyDocument(): UiDefinition {
  const doc = createBlankDocument({
    page_id: 'consistency_page',
    title: '一致性测试页',
    routePath: '/consistency',
  });
  const view = doc.views[0];
  if (!view || view.layout.type === 'component') {
    return doc;
  }

  const heading = createComponentNode(
    'core.text',
    '1.0.0',
    { text: '订单列表标题', variant: 'heading' },
    { id: 'consistency_heading' },
  );
  heading.visible_when = { expression_id: 'expr_show_heading', expression_version: 1 };

  const submit = createComponentNode(
    'core.button',
    '1.0.0',
    { label: '提交订单', interaction_id: 'submit_order' },
    { id: 'consistency_submit' },
  );
  const note = createComponentNode(
    'core.text',
    '1.0.0',
    { text: '条件显示说明' },
    { id: 'consistency_note' },
  );
  note.visible_when = { expression_id: 'expr_show_note', expression_version: 1 };

  const grid = createLayoutNode('grid', {
    id: 'consistency_grid',
    props: { columns: 3, gap: 12 },
    children: [heading, note],
  });
  grid.responsive = [{ breakpoint: 'sm', props: { columns: 1 } }];
  view.layout.children = [grid, submit];
  view.data_source = {
    binding_id: 'orders_binding',
    source: { type: 'bqm_query', query_id: 'sales_order_list_query', query_version: 1 },
    parameters: [{ name: 'entity_id', source: 'literal', value: 'sales_order' }],
    pagination: { mode: 'offset', page_size: 20 },
    sort: [{ field_id: 'order_no', direction: 'asc' }],
  };
  doc.interactions = [
    {
      interaction_id: 'submit_order',
      description: '提交订单',
      trigger: { type: 'click', source_node_id: 'consistency_submit' },
      action: {
        type: 'command',
        command: {
          operation_id: 'submit_sales_order',
          operation_version: 1,
          target: { entity_id: 'sales_order' },
        },
      },
    },
  ] satisfies InteractionDefinition[];
  doc.presentation = {
    display_rules: [
      {
        rule_id: 'hide_note',
        condition: { expression_id: 'expr_show_note', expression_version: 1 },
        target: 'consistency_note',
        effect: 'hide',
      },
      {
        rule_id: 'disable_submit',
        condition: { expression_id: 'expr_disable_submit', expression_version: 1 },
        target: 'consistency_submit',
        effect: 'disable',
      },
    ],
  };
  return doc;
}

function buildListDocument(componentId: 'data.data_list' | 'data.business_list' = 'data.data_list'): UiDefinition {
  const doc = createBlankDocument({ page_id: 'preview_list_page', title: '预览列表' });
  const view = doc.views[0];
  if (!view || view.layout.type === 'component') {
    return doc;
  }
  view.layout.children = [
    createComponentNode(
      componentId,
      '1.0.0',
      {
        binding_id: 'orders_binding',
        columns: [{ field_id: 'order_no', title: '订单号' }],
      },
      { id: 'preview_orders_list' },
    ),
  ];
  return doc;
}

function findNodeById(node: LayoutNode, id: string): LayoutNode | undefined {
  if (node.id === id) {
    return node;
  }
  const children = node.type === 'component' ? node.component.children ?? [] : node.children;
  for (const child of children) {
    const found = findNodeById(child, id);
    if (found) {
      return found;
    }
  }
  return undefined;
}

function mockUiRecord(pageId: string, content: UiDefinition, revision: number): Response {
  const body = JSON.stringify({
    page_id: pageId,
    revision,
    status: 'draft',
    schema_version: '1.0.0',
    content,
    content_hash: 'sha256:' + 'b'.repeat(64),
    created_at: '2026-12-28T00:00:00+00:00',
    updated_at: '2026-12-28T00:00:00+00:00',
  });
  const response = {
    ok: true,
    status: 200,
    statusText: '',
    headers: { get: () => null },
    text: () => Promise.resolve(body),
  };
  return response as unknown as Response;
}

describe('C8 预览与生产统一编译链一致性', () => {
  beforeEach(() => {
    clearRegistry();
    registerBuiltinComponents();
  });

  it('同一 UiDefinition 的预览与生产编译产出 deep-equal RenderPlan（PC/Mobile 均一致）', () => {
    const doc = buildConsistencyDocument();
    const production = compileRuntimePlan(doc, { revision: 4 });
    const preview = createPreviewPlan(doc, { revision: 4 });
    expect(production.ok).toBe(true);
    expect(preview.ok).toBe(true);
    if (!production.ok || !preview.ok) {
      return;
    }

    expect(preview.plan).toEqual(production.plan);
    expect(preview.diagnostics.map((d) => d.code)).toEqual(production.diagnostics.map((d) => d.code));

    const pcPreview = resolvePreviewPlan(preview.plan, 'pc');
    const pcProduction = resolveResponsivePlanDetailed(production.plan, 1280);
    expect(pcPreview.plan).toEqual(pcProduction.plan);
    expect(pcPreview.info.breakpoint).toBe(pcProduction.info.breakpoint);
    expect(pcPreview.info.device).toBe('desktop');

    const mobilePreview = resolvePreviewPlan(preview.plan, 'mobile');
    const mobileProduction = resolveResponsivePlanDetailed(production.plan, 375);
    expect(mobilePreview.plan).toEqual(mobileProduction.plan);
    expect(mobilePreview.info.breakpoint).toBe(mobileProduction.info.breakpoint);
    expect(mobilePreview.info.device).toBe('mobile');
    expect(mobilePreview.info.isMobile).toBe(true);

    // 条件显示、绑定与交互在两个路径中保持逐字段一致
    const heading = findNodeById(preview.plan.root_layout, 'consistency_heading');
    expect(heading?.visible_when).toEqual({
      expression_id: 'expr_show_heading',
      expression_version: 1,
    });
    expect(preview.plan.bindings).toEqual(production.plan.bindings);
    expect(preview.plan.interactions).toEqual(production.plan.interactions);
    expect(preview.plan.display_rules).toEqual(doc.presentation?.display_rules);
    expect(preview.plan.components).toEqual(production.plan.components);
  });

  it('PreviewPanel 与 RuntimePageHost 在 PC/Mobile 视口下产出 deep-equal RenderPlan', async () => {
    const doc = buildConsistencyDocument();
    const apiClient = createApiClient({
      baseUrl: 'https://api.form9.local',
      fetchImpl: vi.fn<typeof fetch>().mockResolvedValue(mockUiRecord('consistency_page', doc, 1)),
      getApiKey: () => 'test-key',
      generateCorrelationId: () => 'corr-consistency',
    });

    const conditionResolver = (condition: { expression_id: string }) =>
      condition.expression_id === 'expr_show_heading'
      || condition.expression_id === 'expr_show_note'
      || condition.expression_id === 'expr_disable_submit';
    const conditionContext = { page: { id: 'consistency_page', revision: 1 } };
    const hostWrapper = mount(RuntimePageHost, {
      props: {
        appCode: 'sales_demo',
        pageId: 'consistency_page',
        apiClient,
        uiDefinitionApiClient: new UiDefinitionApiClient(apiClient),
        viewport: 'pc',
        conditionResolver,
      },
    });
    const previewWrapper = mount(PreviewPanel, {
      props: {
        document: doc,
        initialViewport: 'pc',
        conditionResolver,
        conditionContext,
      },
    });
    await flushPromises();
    await nextTick();

    const hostVm = hostWrapper.vm as unknown as {
      getPlan: () => unknown;
      getStatus: () => string;
    };
    const previewVm = previewWrapper.vm as unknown as {
      getPlan: () => unknown;
      setViewport: (viewport: 'pc' | 'mobile') => void;
    };

    expect(hostVm.getStatus()).toBe('ready');
    const hostPcPlan = hostVm.getPlan();
    const previewPcPlan = previewVm.getPlan();
    expect(hostPcPlan).not.toBeNull();
    expect(previewPcPlan).toEqual(hostPcPlan);
    expect(hostWrapper.text()).toContain('订单列表标题');
    expect(previewWrapper.text()).toContain('订单列表标题');
    expect(hostWrapper.text()).not.toContain('条件显示说明');
    expect(previewWrapper.text()).not.toContain('条件显示说明');
    expect(hostWrapper.find('.f9-button').attributes('disabled')).toBeDefined();
    expect(previewWrapper.find('.f9-preview__viewport .f9-button').attributes('disabled')).toBeDefined();

    await hostWrapper.setProps({ viewport: 'mobile' });
    previewVm.setViewport('mobile');
    await nextTick();

    const hostMobilePlan = hostVm.getPlan();
    const previewMobilePlan = previewVm.getPlan();
    expect(hostMobilePlan).not.toBeNull();
    expect(previewMobilePlan).toEqual(hostMobilePlan);
    expect((hostMobilePlan as { revision?: number }).revision).toBe(1);

    hostWrapper.unmount();
    previewWrapper.unmount();
  });

  it('预览测试数据注入在克隆 UiDefinition 上完成，原文档不被修改且仍走权威编译器', () => {
    const doc = buildListDocument();
    const originalJson = JSON.stringify(doc);

    const preview = createPreviewPlan(doc);
    expect(preview.ok).toBe(true);
    if (preview.ok) {
      const listNode = findNodeById(preview.plan.root_layout, 'preview_orders_list');
      expect(listNode?.type).toBe('component');
      if (listNode?.type === 'component') {
        const rows = listNode.component.props?.['rows'];
        expect(Array.isArray(rows)).toBe(true);
        expect((rows as unknown[]).length).toBeGreaterThan(0);
      }
    }
    expect(JSON.stringify(doc)).toBe(originalJson);

    // 显式关闭测试数据注入后，预览与生产编译对同一文档逐字段一致
    const production = compileRuntimePlan(doc, { revision: 2 });
    const previewNoData = createPreviewPlan(doc, { revision: 2, injectTestData: false });
    expect(production.ok).toBe(true);
    expect(previewNoData.ok).toBe(true);
    if (production.ok && previewNoData.ok) {
      expect(previewNoData.plan).toEqual(production.plan);
    }
  });

  it('business_list 的预览测试数据也在克隆文档上注入并与生产编译可关闭注入对齐', () => {
    const doc = buildListDocument('data.business_list');
    const originalJson = JSON.stringify(doc);

    const preview = createPreviewPlan(doc);
    expect(preview.ok).toBe(true);
    if (preview.ok) {
      const listNode = findNodeById(preview.plan.root_layout, 'preview_orders_list');
      expect(listNode?.type).toBe('component');
      if (listNode?.type === 'component') {
        expect(listNode.component.component_id).toBe('data.business_list');
        const rows = listNode.component.props?.['rows'];
        expect(Array.isArray(rows)).toBe(true);
        expect((rows as unknown[]).length).toBeGreaterThan(0);
      }
    }
    expect(JSON.stringify(doc)).toBe(originalJson);

    const production = compileRuntimePlan(doc, { revision: 3 });
    const previewNoData = createPreviewPlan(doc, { revision: 3, injectTestData: false });
    expect(production.ok).toBe(true);
    expect(previewNoData.ok).toBe(true);
    if (production.ok && previewNoData.ok) {
      expect(previewNoData.plan).toEqual(production.plan);
    }
  });

  it('show/enable rules act as positive gates when their conditions are false', async () => {
    const doc = createBlankDocument({ page_id: 'display_rule_positive_gate', title: '正向显示门控' });
    const view = doc.views[0];
    if (!view || view.layout.type === 'component') return;
    view.layout.children = [
      createComponentNode('core.text', '1.0.0', { text: '仅条件满足时显示' }, { id: 'gated_text' }),
      createComponentNode('core.button', '1.0.0', { label: '仅条件满足时启用' }, { id: 'gated_button' }),
    ];
    doc.presentation = {
      display_rules: [
        {
          rule_id: 'show_when_allowed',
          condition: { expression_id: 'expr_allowed', expression_version: 1 },
          target: 'gated_text',
          effect: 'show',
        },
        {
          rule_id: 'enable_when_allowed',
          condition: { expression_id: 'expr_allowed', expression_version: 1 },
          target: 'gated_button',
          effect: 'enable',
        },
      ],
    };

    const compiled = compileRuntimePlan(doc);
    expect(compiled.ok).toBe(true);
    if (!compiled.ok) return;
    const wrapper = mount(RenderPlanRenderer, {
      props: { plan: compiled.plan, conditionEvaluator: () => false },
    });
    await nextTick();

    expect(wrapper.text()).not.toContain('仅条件满足时显示');
    expect(wrapper.find('button').attributes('disabled')).toBeDefined();
    wrapper.unmount();
  });

  it('display rules apply required/readonly and cannot relax a statically disabled component', async () => {
    const doc = createBlankDocument({ page_id: 'display_rule_abi', title: '显示规则 ABI' });
    const view = doc.views[0];
    if (!view || view.layout.type === 'component') return;
    view.layout.children = [
      createComponentNode('core.input', '1.0.0', { label: '客户名称' }, { id: 'customer_name_input' }),
      createComponentNode('core.button', '1.0.0', { label: '不可启用', disabled: true }, { id: 'locked_button' }),
    ];
    doc.presentation = {
      display_rules: [
        {
          rule_id: 'require_name',
          condition: { expression_id: 'expr_true', expression_version: 1 },
          target: 'customer_name_input',
          effect: 'require',
        },
        {
          rule_id: 'readonly_name',
          condition: { expression_id: 'expr_true', expression_version: 1 },
          target: 'customer_name_input',
          effect: 'readonly',
        },
        {
          rule_id: 'enable_locked_button',
          condition: { expression_id: 'expr_true', expression_version: 1 },
          target: 'locked_button',
          effect: 'enable',
        },
      ],
    };

    const compiled = compileRuntimePlan(doc);
    expect(compiled.ok).toBe(true);
    if (!compiled.ok) return;
    const wrapper = mount(RenderPlanRenderer, {
      props: { plan: compiled.plan, conditionEvaluator: () => true },
    });
    await nextTick();

    const input = wrapper.find('input');
    expect(input.attributes('required')).toBeDefined();
    expect(input.attributes('readonly')).toBeDefined();
    const button = wrapper.find('button');
    expect(button.attributes('disabled')).toBeDefined();
    wrapper.unmount();
  });

  it('display rule ConditionRef 缺少解析器时按限制效果处理并报告诊断', async () => {
    const compiled = compileRuntimePlan(buildConsistencyDocument());
    expect(compiled.ok).toBe(true);
    if (!compiled.ok) return;

    const wrapper = mount(RenderPlanRenderer, { props: { plan: compiled.plan } });
    await nextTick();

    expect(wrapper.find('button').attributes('disabled')).toBeDefined();
    expect(wrapper.text()).not.toContain('条件显示说明');
    const diagnostics = wrapper.emitted('diagnostic') ?? [];
    expect(diagnostics.flat().some((item) =>
      typeof item === 'object' && item !== null && 'code' in item && item.code === 'CONDITION_UNRESOLVED',
    )).toBe(true);
    wrapper.unmount();
  });

  it('display_rules 对不存在或重复的 target fail-closed', () => {
    const missing = createBlankDocument({ page_id: 'display_rules_missing', title: '目标缺失' });
    missing.presentation = {
      display_rules: [{
        rule_id: 'hide_missing',
        condition: { expression_id: 'expr_hide_missing', expression_version: 1 },
        target: 'missing_node',
        effect: 'hide',
      }],
    };
    const missingProduction = compileRuntimePlan(missing);
    const missingPreview = createPreviewPlan(missing);
    expect(missingProduction.ok).toBe(false);
    expect(missingPreview.ok).toBe(false);
    if (!missingProduction.ok && !missingPreview.ok) {
      expect(missingProduction.diagnostics.some((item) => item.code === 'DISPLAY_RULE_TARGET_NOT_FOUND')).toBe(true);
      expect(missingPreview.diagnostics.some((item) => item.code === 'DISPLAY_RULE_TARGET_NOT_FOUND')).toBe(true);
    }

    const ambiguous = createBlankDocument({ page_id: 'display_rules_ambiguous', title: '目标歧义' });
    const view = ambiguous.views[0];
    if (view && view.layout.type !== 'component') {
      view.layout.children = [
        createComponentNode('core.text', '1.0.0', { text: 'A' }, { id: 'ambiguous_a' }),
        createComponentNode('core.text', '1.0.0', { text: 'B' }, { id: 'ambiguous_b' }),
      ];
    }
    ambiguous.presentation = {
      display_rules: [{
        rule_id: 'hide_text',
        condition: { expression_id: 'expr_hide_text', expression_version: 1 },
        target: 'core.text',
        effect: 'hide',
      }],
    };
    const ambiguousProduction = compileRuntimePlan(ambiguous);
    expect(ambiguousProduction.ok).toBe(false);
    if (!ambiguousProduction.ok) {
      expect(ambiguousProduction.diagnostics.some((item) => item.code === 'DISPLAY_RULE_TARGET_AMBIGUOUS')).toBe(true);
    }
  });

  it('未知组件、未知 ABI 与非法 props 仍由权威编译器统一拒绝', () => {
    const unknownDoc = createBlankDocument({ page_id: 'unknown_page', title: '未知组件' });
    const unknownView = unknownDoc.views[0];
    if (unknownView && unknownView.layout.type !== 'component') {
      unknownView.layout.children = [
        createComponentNode('core.unknown', '1.0.0', {}, { id: 'unknown_1' }),
      ];
    }
    const unknownPreview = createPreviewPlan(unknownDoc);
    const unknownProduction = compileRuntimePlan(unknownDoc);
    expect(unknownPreview.ok).toBe(false);
    expect(unknownProduction.ok).toBe(false);
    if (!unknownPreview.ok && !unknownProduction.ok) {
      expect(unknownPreview.diagnostics.some((d) => d.code === 'UNKNOWN_COMPONENT')).toBe(true);
      expect(unknownProduction.diagnostics.some((d) => d.code === 'UNKNOWN_COMPONENT')).toBe(true);
    }

    const badPropsDoc = createBlankDocument({ page_id: 'bad_props_page', title: '非法属性' });
    const badPropsView = badPropsDoc.views[0];
    if (badPropsView && badPropsView.layout.type !== 'component') {
      badPropsView.layout.children = [
        createComponentNode('core.text', '1.0.0', { text: 123 }, { id: 'bad_props' }),
      ];
    }
    const badPropsPreview = createPreviewPlan(badPropsDoc);
    const badPropsProduction = compileRuntimePlan(badPropsDoc);
    expect(badPropsPreview.ok).toBe(false);
    expect(badPropsProduction.ok).toBe(false);
    if (!badPropsPreview.ok && !badPropsProduction.ok) {
      expect(badPropsPreview.diagnostics.some((d) => d.code === 'INVALID_PROP_TYPE')).toBe(true);
      expect(badPropsProduction.diagnostics.some((d) => d.code === 'INVALID_PROP_TYPE')).toBe(true);
    }

    const unknownAbiDoc = createBlankDocument({ page_id: 'unknown_abi_page', title: '未知ABI' });
    const unknownAbiView = unknownAbiDoc.views[0];
    if (unknownAbiView && unknownAbiView.layout.type !== 'component') {
      unknownAbiView.layout.children = [
        createComponentNode('core.text', '1.0.0', { text: 'ok' }, { id: 'abi_text' }),
      ];
    }
    const abiPreview = createPreviewPlan(unknownAbiDoc, {
      resolver: { resolveComponent: () => ({ abi_version: '9.9' }) },
    });
    expect(abiPreview.ok).toBe(false);
    if (!abiPreview.ok) {
      expect(abiPreview.diagnostics.some((d) => d.code === 'UNSUPPORTED_ABI')).toBe(true);
    }
  });
});
