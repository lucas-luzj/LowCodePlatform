import { readFileSync } from 'node:fs';
import path from 'node:path';
import { nextTick } from 'vue';
import { mount } from '@vue/test-utils';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import type {
  CommandBinding,
  ComponentManifest,
  InteractionDefinition,
  LayoutNode,
  UiDefinition,
} from '../src/shared/contracts';
import { validateRenderPlan } from '../src/shared/contracts';
import {
  createAddInteractionCommand,
  createAddNodeCommand,
  createUpdateViewPropsCommand,
} from '../src/designer/command-history';
import { createPreviewPlan, PreviewPanel } from '../src/designer/preview';
import { findComponentReferences, validateDesignerDocument } from '../src/designer/validation';
import type { DesignerReferenceResolver } from '../src/designer/validation';
import {
  compileToRenderPlan,
  createBlankDocument,
  createComponentNode,
  createDesignerState,
  createLayoutNode,
} from '../src/designer/workbench';
import {
  clearRegistry,
  registerBuiltinComponents,
  resolveComponent,
} from '../src/ui-runtime/component-registry';

const REPO_ROOT = path.resolve(process.cwd(), '../..');
const SAMPLE_DIR = path.join(REPO_ROOT, 'definitions/schemas/ui/samples');

function loadSample(name: string): unknown {
  return JSON.parse(readFileSync(path.join(SAMPLE_DIR, name), 'utf8')) as unknown;
}

function docWithChildren(children: LayoutNode[]): UiDefinition {
  const doc = createBlankDocument();
  const view = doc.views[0];
  if (view && view.layout.type !== 'component') {
    view.layout.children = children;
  }
  return doc;
}

function nestLayout(depth: number): LayoutNode {
  let node: LayoutNode = createComponentNode('core.text', '1.0.0', { text: '深层节点' }, { id: 'deep_text' });
  for (let index = depth; index >= 1; index -= 1) {
    node = createLayoutNode('stack', { id: `nest_${index}`, children: [node] });
  }
  return node;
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

function commandInteraction(overrides: Partial<CommandBinding> = {}): InteractionDefinition {
  return {
    interaction_id: 'submit_order',
    trigger: { type: 'click', source_node_id: 'submit_btn' },
    action: {
      type: 'command',
      command: {
        operation_id: 'submit_sales_order',
        operation_version: 1,
        target: { entity_id: 'sales_order' },
        ...overrides,
      },
    },
  };
}

describe('C4-07 校验诊断与组件引用分析', () => {
  beforeEach(() => {
    clearRegistry();
    registerBuiltinComponents();
  });

  it('未知组件、ABI 不兼容与 props_schema 非法均产生可定位 error 诊断', () => {
    const unknownDoc = docWithChildren([
      createComponentNode('core.unknown', '1.0.0', {}, { id: 'unknown_1' }),
    ]);
    const unknownReport = validateDesignerDocument(unknownDoc);
    expect(unknownReport.valid).toBe(false);
    const unknownDiag = unknownReport.diagnostics.find((d) => d.code === 'UNKNOWN_COMPONENT');
    expect(unknownDiag).toBeDefined();
    expect(unknownDiag?.level).toBe('error');
    expect(unknownDiag?.nodeId).toBe('unknown_1');
    expect(unknownDiag?.path).toContain('/views/0/layout/children/0/component');
    expect(unknownDiag?.fix?.label).toBeTruthy();

    const resolution = resolveComponent('core.text', '1.0.0');
    expect(resolution.ok).toBe(true);
    if (!resolution.ok) {
      throw new Error('内置 core.text 应可解析');
    }
    const badManifest: ComponentManifest = {
      ...resolution.entry.manifest,
      supported_runtime_abi: '2.0',
    };
    const abiDoc = docWithChildren([
      createComponentNode('core.text', '1.0.0', { text: 'hi' }, { id: 'text_abi' }),
    ]);
    const abiReport = validateDesignerDocument(abiDoc, {
      resolver: { resolveComponent: () => ({ manifest: badManifest }) },
    });
    expect(abiReport.valid).toBe(false);
    const abiDiag = abiReport.diagnostics.find((d) => d.code === 'UNSUPPORTED_ABI');
    expect(abiDiag?.level).toBe('error');
    expect(abiDiag?.nodeId).toBe('text_abi');

    const unresolvedReport = validateDesignerDocument(abiDoc, {
      resolver: { resolveComponent: () => false },
    });
    expect(unresolvedReport.diagnostics.some((d) => d.code === 'UNRESOLVED_COMPONENT')).toBe(true);

    // props 类型非法与缺失必填属性
    const missingNode = createComponentNode('core.text', '1.0.0', {}, { id: 'text_missing' });
    if (missingNode.type === 'component') {
      missingNode.component.props = {};
    }
    const badPropsDoc = docWithChildren([
      createComponentNode('core.text', '1.0.0', { text: 123 }, { id: 'text_bad_props' }),
      missingNode,
    ]);
    const propsReport = validateDesignerDocument(badPropsDoc);
    expect(propsReport.valid).toBe(false);
    const typeDiag = propsReport.diagnostics.find(
      (d) => d.code === 'INVALID_PROP_TYPE' && d.nodeId === 'text_bad_props',
    );
    expect(typeDiag).toBeDefined();
    expect(typeDiag?.level).toBe('error');
    expect(typeDiag?.propertyPath).toBe('/component/props/text');
    expect(typeDiag?.path).toBe('/views/0/layout/children/0/component/props/text');
    expect(typeDiag?.fix?.label).toBeTruthy();

    const missingDiag = propsReport.diagnostics.find(
      (d) => d.code === 'MISSING_PROP' && d.nodeId === 'text_missing',
    );
    expect(missingDiag).toBeDefined();
    expect(missingDiag?.path).toBe('/views/0/layout/children/1/component/props/text');

    // 未知属性
    const unknownPropDoc = docWithChildren([
      createComponentNode('core.text', '1.0.0', { text: 'ok', unknown_prop: true }, { id: 'text_unknown_prop' }),
    ]);
    const unknownPropReport = validateDesignerDocument(unknownPropDoc);
    expect(
      unknownPropReport.diagnostics.some(
        (d) => d.code === 'UNKNOWN_PROP' && d.nodeId === 'text_unknown_prop',
      ),
    ).toBe(true);
  });

  it('非法布局（非法 type、重复 id、循环引用、超深）产生结构化诊断', () => {
    const invalidTypeDoc = docWithChildren([
      { id: 'bad_type', type: 'marquee', children: [] } as unknown as LayoutNode,
    ]);
    const invalidTypeReport = validateDesignerDocument(invalidTypeDoc);
    expect(invalidTypeReport.valid).toBe(false);
    expect(invalidTypeReport.diagnostics.some((d) => d.code === 'INVALID_LAYOUT_TYPE')).toBe(true);

    const duplicateDoc = docWithChildren([
      createComponentNode('core.text', '1.0.0', { text: 'a' }, { id: 'dup_node' }),
      createComponentNode('core.text', '1.0.0', { text: 'b' }, { id: 'dup_node' }),
    ]);
    const duplicateReport = validateDesignerDocument(duplicateDoc);
    const duplicateDiag = duplicateReport.diagnostics.find((d) => d.code === 'DUPLICATE_NODE_ID');
    expect(duplicateDiag).toBeDefined();
    expect(duplicateDiag?.level).toBe('error');

    const cycleDoc = createBlankDocument();
    const view = cycleDoc.views[0];
    if (view && view.layout.type !== 'component') {
      view.layout.children.push(view.layout);
    }
    const cycleReport = validateDesignerDocument(cycleDoc);
    expect(cycleReport.valid).toBe(false);
    expect(cycleReport.diagnostics.some((d) => d.code === 'LAYOUT_CYCLE_DETECTED')).toBe(true);

    const deepDoc = docWithChildren([nestLayout(6)]);
    const deepReport = validateDesignerDocument(deepDoc, { maxDepth: 3 });
    const depthDiag = deepReport.diagnostics.find((d) => d.code === 'LAYOUT_DEPTH_EXCEEDED');
    expect(depthDiag).toBeDefined();
    expect(depthDiag?.level).toBe('error');
  });

  it('非法绑定：缺失 query/version、SQL 字符串、command 缺失字段与不可解析引用', () => {
    const missingQueryDoc = createBlankDocument();
    const missingView = missingQueryDoc.views[0];
    if (missingView) {
      missingView.data_source = {
        binding_id: 'orders_binding',
        source: { type: 'bqm_query', query_id: 'orders_query' },
      } as unknown as typeof missingView.data_source;
    }
    const missingReport = validateDesignerDocument(missingQueryDoc);
    const missingDiag = missingReport.diagnostics.find((d) => d.code === 'BINDING_MISSING_QUERY');
    expect(missingDiag).toBeDefined();
    expect(missingDiag?.level).toBe('error');
    expect(missingDiag?.nodeId).toBe('view:main_view');
    expect(missingDiag?.propertyPath).toBe('/data_source/source/query_version');

    const sqlDoc = createBlankDocument();
    const sqlView = sqlDoc.views[0];
    if (sqlView) {
      sqlView.data_source = {
        binding_id: 'orders_binding',
        source: {
          type: 'bqm_query',
          query_id: 'orders_query',
          query_version: 1,
          sql: 'SELECT * FROM sales_order',
        },
        parameters: [
          { name: 'filter', source: 'literal', value: 'DELETE FROM sales_order' },
        ],
      } as unknown as typeof sqlView.data_source;
    }
    const sqlReport = validateDesignerDocument(sqlDoc);
    expect(sqlReport.valid).toBe(false);
    expect(sqlReport.diagnostics.some((d) => d.code === 'SQL_IN_BINDING')).toBe(true);
    expect(sqlReport.diagnostics.some((d) => d.code === 'FORBIDDEN_FIELD')).toBe(true);
    expect(
      sqlReport.diagnostics.some(
        (d) => d.code === 'SQL_IN_BINDING' && (d.path ?? '').endsWith('/parameters/0/value'),
      ),
    ).toBe(true);

    const missingVersionDoc = docWithChildren([
      createComponentNode('core.button', '1.0.0', { label: '提交' }, { id: 'submit_btn' }),
    ]);
    missingVersionDoc.interactions = [
      {
        interaction_id: 'submit_order',
        trigger: { type: 'click', source_node_id: 'submit_btn' },
        action: {
          type: 'command',
          command: { operation_id: 'submit_sales_order' } as unknown as CommandBinding,
        },
      },
    ];
    const missingVersionReport = validateDesignerDocument(missingVersionDoc);
    const versionDiag = missingVersionReport.diagnostics.find((d) => d.code === 'COMMAND_MISSING_VERSION');
    expect(versionDiag).toBeDefined();
    expect(versionDiag?.level).toBe('error');
    expect(versionDiag?.path).toBe('/interactions/0/action/command/operation_version');
    expect(versionDiag?.fix?.label).toContain('operation_version');

    missingVersionDoc.interactions = [
      {
        interaction_id: 'submit_order',
        trigger: { type: 'click', source_node_id: 'submit_btn' },
        action: {
          type: 'command',
          command: { operation_version: 1 } as unknown as CommandBinding,
        },
      },
    ];
    const missingIdReport = validateDesignerDocument(missingVersionDoc);
    expect(missingIdReport.diagnostics.some((d) => d.code === 'COMMAND_MISSING_OPERATION_ID')).toBe(true);

    // 注入 resolver：false 产生 error，未提供产生 warning
    const refDoc = docWithChildren([
      createComponentNode('core.button', '1.0.0', { label: '提交' }, { id: 'submit_btn' }),
    ]);
    refDoc.interactions = [commandInteraction()];
    const emptyResolverReport = validateDesignerDocument(refDoc);
    expect(emptyResolverReport.valid).toBe(true);
    expect(emptyResolverReport.diagnostics.some((d) => d.code === 'UNVERIFIED_OPERATION' && d.level === 'warning')).toBe(
      true,
    );
    expect(emptyResolverReport.diagnostics.some((d) => d.code === 'UNVERIFIED_ENTITY' && d.level === 'warning')).toBe(
      true,
    );

    const rejectingResolver: DesignerReferenceResolver = {
      resolveOperation: () => false,
      resolveEntity: () => false,
      resolveQuery: () => false,
      resolveExpression: () => false,
      resolvePage: () => false,
    };
    const rejectedReport = validateDesignerDocument(refDoc, { resolver: rejectingResolver });
    expect(rejectedReport.valid).toBe(false);
    expect(rejectedReport.diagnostics.some((d) => d.code === 'UNRESOLVED_OPERATION')).toBe(true);
    expect(rejectedReport.diagnostics.some((d) => d.code === 'UNRESOLVED_ENTITY')).toBe(true);

    const acceptingResolver: DesignerReferenceResolver = {
      resolveOperation: () => true,
      resolveEntity: () => true,
      resolveQuery: () => true,
      resolveExpression: () => true,
      resolvePage: () => true,
    };
    const acceptedReport = validateDesignerDocument(refDoc, { resolver: acceptingResolver });
    expect(acceptedReport.valid).toBe(true);
    expect(acceptedReport.diagnostics.some((d) => d.code.startsWith('UNRESOLVED'))).toBe(false);

    // 不可解析的 query / source_node_id / expression / navigation page
    const refDoc2 = createBlankDocument();
    const view2 = refDoc2.views[0];
    if (view2) {
      view2.data_source = {
        binding_id: 'orders_binding',
        source: { type: 'bqm_query', query_id: 'orders_query', query_version: 1 },
      };
    }
    refDoc2.interactions = [
      {
        interaction_id: 'open_detail',
        trigger: { type: 'click', source_node_id: 'missing_node' },
        condition: { expression_id: 'selection_not_empty', expression_version: 1 },
        action: { type: 'navigation', target: { mode: 'push', page_id: 'sales_order_detail' } },
      },
    ];
    const refReport2 = validateDesignerDocument(refDoc2, { resolver: rejectingResolver });
    expect(refReport2.diagnostics.some((d) => d.code === 'UNRESOLVED_QUERY')).toBe(true);
    expect(refReport2.diagnostics.some((d) => d.code === 'UNRESOLVED_SOURCE_NODE')).toBe(true);
    expect(refReport2.diagnostics.some((d) => d.code === 'UNRESOLVED_EXPRESSION')).toBe(true);
    expect(refReport2.diagnostics.some((d) => d.code === 'UNRESOLVED_PAGE')).toBe(true);
  });

  it('禁止字段与源码/脚本内容产生 error 诊断，非法样例文件均可诊断', () => {
    const scriptDoc = docWithChildren([
      createComponentNode('core.text', '1.0.0', { text: 'hello' }, { id: 'text_forbidden' }),
    ]);
    const view = scriptDoc.views[0];
    const node = view && view.layout.type !== 'component' ? view.layout.children[0] : undefined;
    if (node && node.type === 'component') {
      node.component.props = { text: 'hello', script: 'alert(1)' };
    }
    const scriptReport = validateDesignerDocument(scriptDoc);
    expect(scriptReport.valid).toBe(false);
    const forbidden = scriptReport.diagnostics.find((d) => d.code === 'FORBIDDEN_FIELD');
    expect(forbidden?.nodeId).toBe('text_forbidden');
    expect(forbidden?.path).toBe('/views/0/layout/children/0/component/props/script');

    const sourceDoc = docWithChildren([
      createComponentNode(
        'core.text',
        '1.0.0',
        { text: '<template><div>evil</div></template>' },
        { id: 'text_source' },
      ),
    ]);
    const sourceReport = validateDesignerDocument(sourceDoc);
    expect(sourceReport.valid).toBe(false);
    expect(
      sourceReport.diagnostics.some(
        (d) => d.code === 'FORBIDDEN_SOURCE_CODE' && d.nodeId === 'text_source',
      ),
    ).toBe(true);

    const rawScriptReport = validateDesignerDocument(loadSample('ui-definition.invalid-raw-script.json'));
    expect(rawScriptReport.valid).toBe(false);
    expect(rawScriptReport.diagnostics.some((d) => d.code === 'FORBIDDEN_FIELD')).toBe(true);

    const sqlSampleReport = validateDesignerDocument(loadSample('ui-definition.invalid-sql-binding.json'));
    expect(sqlSampleReport.valid).toBe(false);
    expect(sqlSampleReport.diagnostics.some((d) => d.code === 'SQL_IN_BINDING')).toBe(true);

    const commandSampleReport = validateDesignerDocument(
      loadSample('ui-definition.invalid-command-missing-version.json'),
    );
    expect(commandSampleReport.valid).toBe(false);
    expect(commandSampleReport.diagnostics.some((d) => d.code === 'COMMAND_MISSING_VERSION')).toBe(true);

    const duplicateViewReport = validateDesignerDocument(loadSample('ui-definition.invalid-duplicate-view.json'));
    expect(duplicateViewReport.diagnostics.some((d) => d.code === 'DUPLICATE_VIEW_ID')).toBe(true);

    const unknownFieldReport = validateDesignerDocument(loadSample('ui-definition.invalid-unknown-field.json'));
    expect(unknownFieldReport.diagnostics.some((d) => d.code === 'UNKNOWN_FIELD')).toBe(true);
  });

  it('findComponentReferences 返回引用组件的页面/节点，用于升级或删除影响分析', () => {
    const store = createDesignerState();
    store.dispatch(
      createAddNodeCommand({
        parentId: 'view:main_view',
        node: createLayoutNode('stack', { id: 'container_1' }),
      }),
    );
    store.dispatch(
      createAddNodeCommand({
        parentId: 'container_1',
        node: createComponentNode('core.text', '1.0.0', { text: '标题' }, { id: 'title_text' }),
      }),
    );
    store.dispatch(
      createAddNodeCommand({
        parentId: 'container_1',
        node: createComponentNode('core.button', '1.0.0', { label: '提交' }, { id: 'submit_btn' }),
      }),
    );
    store.dispatch(
      createAddNodeCommand({
        parentId: 'container_1',
        node: createComponentNode('core.text', '1.0.0', { text: '说明' }, { id: 'desc_text' }),
      }),
    );
    const doc = store.getState().document;
    const textRefs = findComponentReferences(doc, 'core.text');
    expect(textRefs).toHaveLength(2);
    expect(textRefs.map((ref) => ref.nodeId)).toEqual(['title_text', 'desc_text']);
    expect(textRefs.every((ref) => ref.pageId === doc.page_id && ref.viewId === 'main_view')).toBe(true);
    expect(textRefs[0]?.path).toBe('/views/0/layout/children/0/children/0/component');
    expect(findComponentReferences(doc, 'core.button')).toHaveLength(1);
    expect(findComponentReferences(doc, 'core.unknown')).toEqual([]);
  });
});

describe('C4 Render Plan 编译与预览', () => {
  beforeEach(() => {
    clearRegistry();
    registerBuiltinComponents();
  });

  it('无效定义不得进入可运行 Render Plan；合法定义编译结果通过 Render Plan 校验', () => {
    const invalidDoc = docWithChildren([
      createComponentNode('core.unknown', '1.0.0', {}, { id: 'unknown_1' }),
    ]);
    const invalidResult = compileToRenderPlan(invalidDoc);
    expect(invalidResult.ok).toBe(false);
    if (!invalidResult.ok) {
      expect(invalidResult.diagnostics.some((d) => d.level === 'error')).toBe(true);
    }

    const store = createDesignerState();
    store.dispatch(
      createAddNodeCommand({
        parentId: 'view:main_view',
        node: createLayoutNode('stack', { id: 'container_1' }),
      }),
    );
    store.dispatch(
      createAddNodeCommand({
        parentId: 'container_1',
        node: createComponentNode('core.text', '1.0.0', { text: '销售订单', variant: 'heading' }, { id: 'title_text' }),
      }),
    );
    store.dispatch(
      createAddNodeCommand({
        parentId: 'container_1',
        node: createComponentNode('core.button', '1.0.0', { label: '提交订单' }, { id: 'submit_btn' }),
      }),
    );
    store.dispatch(
      createUpdateViewPropsCommand({
        viewId: 'main_view',
        props: {
          data_source: {
            binding_id: 'orders_binding',
            source: { type: 'bqm_query', query_id: 'sales_order_list_query', query_version: 1 },
            pagination: { mode: 'offset', page_size: 20 },
          },
        },
      }),
    );
    store.dispatch(createAddInteractionCommand({ interaction: commandInteraction() }));

    const result = compileToRenderPlan(store.getState().document, {
      resolver: { resolveQuery: () => true, resolveOperation: () => true, resolveEntity: () => true },
    });
    expect(result.ok).toBe(true);
    if (!result.ok) {
      return;
    }
    const plan = result.plan;
    expect(plan.plan_version).toBe('1.0.0');
    expect(plan.page_id).toBe(store.getState().document.page_id);
    expect(plan.components.map((item) => item.component_id).sort()).toEqual(['core.button', 'core.text']);
    expect(plan.components.every((item) => item.abi_version === '1.0' && item.package_hash.startsWith('sha256:'))).toBe(
      true,
    );
    expect(plan.bindings).toHaveLength(1);
    expect(plan.bindings[0]?.kind).toBe('bqm_query');
    expect(plan.bindings[0]?.query_id).toBe('sales_order_list_query');
    expect(plan.interactions).toHaveLength(1);
    expect(plan.diagnostics.every((d) => d.severity !== 'error')).toBe(true);
    expect(validateRenderPlan(plan).valid).toBe(true);
  });

  it('PreviewPanel 复用 RenderPlanRenderer，支持 PC/手机切换且不触发真实 Operation', async () => {
    const store = createDesignerState();
    store.dispatch(
      createAddNodeCommand({
        parentId: 'view:main_view',
        node: createLayoutNode('stack', { id: 'container_1' }),
      }),
    );
    store.dispatch(
      createAddNodeCommand({
        parentId: 'container_1',
        node: createComponentNode('core.text', '1.0.0', { text: '预览标题' }, { id: 'preview_title' }),
      }),
    );
    store.dispatch(
      createAddNodeCommand({
        parentId: 'container_1',
        node: createComponentNode('core.button', '1.0.0', { label: '提交订单' }, { id: 'submit_btn' }),
      }),
    );
    store.dispatch(createAddInteractionCommand({ interaction: commandInteraction() }));

    const fetchSpy = vi.spyOn(globalThis, 'fetch');
    const wrapper = mount(PreviewPanel, { props: { store } });
    await nextTick();

    // 复用正式 Renderer 渲染
    expect(wrapper.find('.f9-renderer').exists()).toBe(true);
    expect(wrapper.find('.f9-renderer').text()).toContain('预览标题');
    expect(wrapper.find('button.f9-button').text()).toContain('提交订单');
    expect(wrapper.find('.f9-preview__viewport--pc').exists()).toBe(true);

    // 点击按钮触发模拟交互，不调用真实 Operation / fetch
    await wrapper.find('button.f9-button').trigger('click');
    await nextTick();
    const logItems = wrapper.findAll('[data-preview-log="true"] li');
    expect(logItems).toHaveLength(1);
    expect(logItems[0]?.attributes('data-simulated-kind')).toBe('command');
    expect(logItems[0]?.attributes('data-simulated-interaction')).toBe('submit_order');
    expect(logItems[0]?.attributes('data-simulated-status')).toBe('simulated');
    expect(logItems[0]?.text()).toContain('submit_sales_order');
    expect(logItems[0]?.text()).toContain('未触发真实业务副作用');
    expect(fetchSpy).not.toHaveBeenCalled();

    const simulatedEvents = wrapper.emitted('simulated-command');
    expect(simulatedEvents).toHaveLength(1);
    const payload = simulatedEvents?.[0]?.[0] as { operationId?: string; status?: string } | undefined;
    expect(payload?.operationId).toBe('submit_sales_order');
    expect(payload?.status).toBe('simulated');

    // PC / 手机视口切换
    await wrapper.find('[data-viewport-switch="mobile"]').trigger('click');
    expect(wrapper.find('.f9-preview__viewport--mobile').exists()).toBe(true);
    expect(wrapper.find('[data-viewport-active="mobile"]').exists()).toBe(true);
    expect(wrapper.find('[data-preview-width="375"]').exists()).toBe(true);
    expect(wrapper.emitted('viewport-change')?.[0]?.[0]).toBe('mobile');

    await wrapper.find('[data-viewport-switch="pc"]').trigger('click');
    expect(wrapper.find('.f9-preview__viewport--pc').exists()).toBe(true);
    fetchSpy.mockRestore();
  });

  it('PreviewPanel 对无效定义显示诊断且不渲染 Renderer；预览测试数据不写回设计器文档', async () => {
    const store = createDesignerState();
    store.dispatch(
      createAddNodeCommand({
        parentId: 'view:main_view',
        node: createComponentNode('core.unknown', '1.0.0', {}, { id: 'unknown_1' }),
      }),
    );
    const invalidWrapper = mount(PreviewPanel, { props: { store } });
    await nextTick();
    expect(invalidWrapper.find('[data-preview-invalid="true"]').exists()).toBe(true);
    expect(invalidWrapper.find('.f9-renderer').exists()).toBe(false);
    expect(invalidWrapper.text()).toContain('UNKNOWN_COMPONENT');

    // 预览测试数据注入
    const dataStore = createDesignerState();
    dataStore.dispatch(
      createAddNodeCommand({
        parentId: 'view:main_view',
        node: createComponentNode(
          'data.data_list',
          '1.0.0',
          { binding_id: 'orders_binding', columns: [{ field_id: 'order_no', title: '订单号' }] },
          { id: 'orders_list' },
        ),
      }),
    );
    const originalDoc = dataStore.getState().document;
    const previewResult = createPreviewPlan(originalDoc);
    expect(previewResult.ok).toBe(true);
    if (previewResult.ok) {
      const listNode = findNodeById(previewResult.plan.root_layout, 'orders_list');
      expect(listNode?.type).toBe('component');
      if (listNode?.type === 'component') {
        const rows = listNode.component.props?.['rows'];
        expect(Array.isArray(rows)).toBe(true);
        expect((rows as unknown[]).length).toBeGreaterThan(0);
      }
    }
    // 原文档未被注入测试数据
    const originalList = findNodeById(originalDoc.views[0]?.layout ?? originalDoc.layout, 'orders_list');
    expect(originalList?.type).toBe('component');
    if (originalList?.type === 'component') {
      expect(originalList.component.props?.['rows']).toBeUndefined();
    }
  });
});
