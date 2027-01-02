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
      condition.expression_id === 'expr_show_heading';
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

  it('未实现 display_rules 的 target/effect 语义时，预览与生产编译均 fail-closed', () => {
    const doc = createBlankDocument({ page_id: 'display_rules_blocked', title: '未支持展示规则' });
    doc.presentation = {
      display_rules: [
        {
          rule_id: 'disable_submit',
          condition: { expression_id: 'expr_can_submit', expression_version: 1 },
          target: 'submit_button',
          effect: 'disable',
        },
      ],
    };

    const production = compileRuntimePlan(doc);
    const preview = createPreviewPlan(doc);

    expect(production.ok).toBe(false);
    expect(preview.ok).toBe(false);
    if (!production.ok && !preview.ok) {
      expect(production.diagnostics).toContainEqual(
        expect.objectContaining({
          severity: 'error',
          code: 'DISPLAY_RULES_UNSUPPORTED',
          path: '/presentation/display_rules',
        }),
      );
      expect(preview.diagnostics.some((diagnostic) => diagnostic.code === 'DISPLAY_RULES_UNSUPPORTED')).toBe(true);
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
