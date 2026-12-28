import { nextTick } from 'vue';
import { mount } from '@vue/test-utils';
import { beforeEach, describe, expect, it } from 'vitest';
import {
  createAddNodeCommand,
  createUpdateNodePropsCommand,
} from '../src/designer/command-history';
import { DesignCanvas, NEW_NODE_DRAG_MIME, NODE_DRAG_MIME } from '../src/designer/canvas';
import { PropertyPanel } from '../src/designer/property-panel';
import { StructureTree } from '../src/designer/structure-tree';
import {
  createComponentNode,
  createDesignerState,
  createLayoutNode,
} from '../src/designer/workbench';
import {
  clearRegistry,
  registerBuiltinComponents,
} from '../src/ui-runtime/component-registry';

interface MockDataTransfer {
  effectAllowed: string;
  dropEffect: string;
  data: Map<string, string>;
  setData: (type: string, value: string) => void;
  getData: (type: string) => string;
}

function createMockDataTransfer(): MockDataTransfer {
  const data = new Map<string, string>();
  return {
    effectAllowed: 'all',
    dropEffect: 'none',
    data,
    setData(type: string, value: string) {
      data.set(type, value);
    },
    getData(type: string) {
      return data.get(type) ?? '';
    },
  };
}

async function dispatchDrag(target: Element, type: string, dataTransfer: MockDataTransfer): Promise<void> {
  const event = new Event(type, { bubbles: true, cancelable: true });
  Object.defineProperty(event, 'dataTransfer', { value: dataTransfer });
  target.dispatchEvent(event);
  await nextTick();
}

function setupStore() {
  const store = createDesignerState();
  store.dispatch(
    createAddNodeCommand({
      parentId: 'view:main_view',
      node: createLayoutNode('stack', { id: 'container_1', props: { direction: 'vertical', gap: 12 } }),
    }),
  );
  store.dispatch(
    createAddNodeCommand({
      parentId: 'container_1',
      node: createComponentNode('core.text', '1.0.0', { text: '初始文本', variant: 'body' }, { id: 'text_a' }),
    }),
  );
  store.dispatch(
    createAddNodeCommand({
      parentId: 'container_1',
      node: createComponentNode('core.button', '1.0.0', { label: '提交' }, { id: 'button_b' }),
    }),
  );
  return store;
}

describe('C4 结构树、画布、属性面板组件', () => {
  beforeEach(() => {
    clearRegistry();
    registerBuiltinComponents();
  });

  it('StructureTree 展示 Page→View→Layout→Component 树并支持选择/复制/删除/上移下移/添加子节点', async () => {
    const store = setupStore();
    const wrapper = mount(StructureTree, { props: { store } });
    await nextTick();

    expect(wrapper.find('[data-tree-node-id="$page"]').exists()).toBe(true);
    expect(wrapper.find('[data-tree-node-id="view:main_view"]').exists()).toBe(true);
    expect(wrapper.find('[data-tree-node-id="view_main_view_root"]').exists()).toBe(true);
    expect(wrapper.find('[data-tree-node-id="container_1"]').exists()).toBe(true);
    expect(wrapper.find('[data-tree-node-id="text_a"]').exists()).toBe(true);
    expect(wrapper.find('[data-tree-node-id="button_b"]').exists()).toBe(true);
    expect(wrapper.find('[data-tree-node-id="$page"]').attributes('data-node-kind')).toBe('page');
    expect(wrapper.find('[data-tree-node-id="view:main_view"]').attributes('data-node-kind')).toBe('view');
    expect(wrapper.find('[data-tree-node-id="container_1"]').attributes('data-node-kind')).toBe('layout');
    expect(wrapper.find('[data-tree-node-id="text_a"]').attributes('data-node-kind')).toBe('component');

    // 点击选择同步到 store
    await wrapper.find('[data-tree-node-id="text_a"] > .f9-tree-row').trigger('click');
    expect(store.getState().selectedNodeId).toBe('text_a');
    expect(wrapper.find('[data-tree-node-id="text_a"]').attributes('data-selected')).toBe('true');

    // 复制 text_a
    await wrapper.find('[data-tree-node-id="text_a"] > .f9-tree-row [data-action="duplicate"]').trigger('click');
    const childrenAfterDuplicate = store.getChildren('container_1').map((node) => node.nodeId);
    expect(childrenAfterDuplicate).toHaveLength(3);
    const cloneId = childrenAfterDuplicate[1] ?? '';
    expect(cloneId).not.toBe('text_a');
    expect(childrenAfterDuplicate).toEqual(['text_a', cloneId, 'button_b']);
    await nextTick();
    expect(wrapper.find(`[data-tree-node-id="${cloneId}"]`).exists()).toBe(true);

    // 删除复制节点
    await wrapper
      .find(`[data-tree-node-id="${cloneId}"] > .f9-tree-row [data-action="delete"]`)
      .trigger('click');
    expect(store.getChildren('container_1').map((node) => node.nodeId)).toEqual(['text_a', 'button_b']);

    // 上移/下移 button_b
    await wrapper.find('[data-tree-node-id="button_b"] > .f9-tree-row [data-action="move-up"]').trigger('click');
    expect(store.getChildren('container_1').map((node) => node.nodeId)).toEqual(['button_b', 'text_a']);
    await wrapper.find('[data-tree-node-id="button_b"] > .f9-tree-row [data-action="move-down"]').trigger('click');
    expect(store.getChildren('container_1').map((node) => node.nodeId)).toEqual(['text_a', 'button_b']);

    // 在 container_1 添加子节点（默认文本组件）
    await wrapper.find('[data-tree-node-id="container_1"] > .f9-tree-row [data-action="add-child"]').trigger('click');
    const children = store.getChildren('container_1');
    expect(children).toHaveLength(3);
    expect(children[2]?.componentId).toBe('core.text');

    // 在 Page 上添加视图
    await wrapper.find('[data-tree-node-id="$page"] > .f9-tree-row [data-action="add-child"]').trigger('click');
    expect(store.getState().document.views).toHaveLength(2);
  });

  it('DesignCanvas 使用共享 Registry 渲染，支持点击选中、空白容器放置与拖拽移动', async () => {
    const store = setupStore();
    store.dispatch(
      createAddNodeCommand({
        parentId: 'view:main_view',
        node: createLayoutNode('stack', { id: 'container_2', props: { direction: 'vertical', gap: 8 } }),
      }),
    );
    const wrapper = mount(DesignCanvas, { props: { store } });
    await nextTick();

    // 使用 C1 ComponentHost/Registry 渲染 core.text 与 core.button
    expect(wrapper.find('[data-node-id="container_1"]').exists()).toBe(true);
    expect(wrapper.find('[data-node-id="text_a"]').exists()).toBe(true);
    expect(wrapper.find('[data-node-id="text_a"] .f9-text').text()).toBe('初始文本');
    expect(wrapper.find('[data-node-id="button_b"] .f9-button').text()).toContain('提交');
    expect(wrapper.find('[data-node-id="container_2"] [data-empty-container="true"]').exists()).toBe(true);

    // 点击画布节点选中
    await wrapper.find('[data-node-id="text_a"]').trigger('click');
    expect(store.getState().selectedNodeId).toBe('text_a');
    await nextTick();
    expect(wrapper.find('[data-node-id="text_a"]').attributes('data-selected')).toBe('true');

    // 从组件面板拖入新组件到空白容器
    const newSpecTransfer = createMockDataTransfer();
    newSpecTransfer.setData(
      NEW_NODE_DRAG_MIME,
      JSON.stringify({
        kind: 'component',
        componentId: 'core.button',
        version: '1.0.0',
        props: { label: '拖入按钮' },
      }),
    );
    await dispatchDrag(wrapper.find('[data-node-id="container_2"]').element, 'dragover', newSpecTransfer);
    await dispatchDrag(wrapper.find('[data-node-id="container_2"]').element, 'drop', newSpecTransfer);
    const container2Children = store.getChildren('container_2');
    expect(container2Children).toHaveLength(1);
    expect(container2Children[0]?.componentId).toBe('core.button');
    await nextTick();
    expect(wrapper.find('[data-node-id="container_2"] .f9-button').text()).toContain('拖入按钮');

    // 拖拽已有节点 text_a 到 container_2（转为 MoveNode Command）
    const moveTransfer = createMockDataTransfer();
    moveTransfer.setData(NODE_DRAG_MIME, 'text_a');
    await dispatchDrag(wrapper.find('[data-node-id="text_a"]').element, 'dragstart', moveTransfer);
    await dispatchDrag(wrapper.find('[data-node-id="container_2"]').element, 'drop', moveTransfer);
    expect(store.getChildren('container_1').map((node) => node.nodeId)).toEqual(['button_b']);
    expect(store.getChildren('container_2').map((node) => node.nodeId)).toEqual([
      container2Children[0]?.nodeId ?? '',
      'text_a',
    ]);
    expect(store.getState().selectedNodeId).toBe('text_a');
  });

  it('PropertyPanel 根据组件 props_schema 动态生成并编辑，模式切换影响高级属性可见性', async () => {
    const store = setupStore();
    store.selectNode('text_a');
    const wrapper = mount(PropertyPanel, { props: { store } });
    await nextTick();

    expect(wrapper.attributes('data-mode')).toBe('business');
    expect(wrapper.find('[data-prop="text"]').exists()).toBe(true);
    expect(wrapper.find('[data-prop="variant"]').exists()).toBe(true);
    expect(wrapper.find('[data-prop="tone"]').exists()).toBe(true);
    expect(wrapper.find('[data-prop="aria_label"]').exists()).toBe(false);

    // 编辑 string 属性
    await wrapper.find('[data-prop="text"]').setValue('更新后的文本');
    const textNode = store.getNode('text_a')?.layoutNode;
    expect(textNode?.type === 'component' ? textNode.component.props?.['text'] : undefined).toBe('更新后的文本');

    // 编辑 enum 属性
    await wrapper.find('[data-prop="variant"]').setValue('1');
    const afterVariant = store.getNode('text_a')?.layoutNode;
    expect(afterVariant?.type === 'component' ? afterVariant.component.props?.['variant'] : undefined).toBe('heading');

    // 编辑 boolean 属性（核心按钮）
    store.selectNode('button_b');
    await nextTick();
    expect(wrapper.find('[data-prop="disabled"]').exists()).toBe(true);
    await wrapper.find('[data-prop="disabled"]').setValue(true);
    const buttonNode = store.getNode('button_b')?.layoutNode;
    expect(buttonNode?.type === 'component' ? buttonNode.component.props?.['disabled'] : undefined).toBe(true);
    await wrapper.find('[data-prop="label"]').setValue('已保存');
    const buttonLabel = store.getNode('button_b')?.layoutNode;
    expect(buttonLabel?.type === 'component' ? buttonLabel.component.props?.['label'] : undefined).toBe('已保存');

    // 专业人员模式显示高级属性
    store.setMode('professional');
    await nextTick();
    expect(wrapper.attributes('data-mode')).toBe('professional');
    expect(wrapper.find('[data-prop="aria_label"]').exists()).toBe(true);
    await wrapper.find('[data-prop="aria_label"]').setValue('提交按钮');
    const withAria = store.getNode('button_b')?.layoutNode;
    expect(withAria?.type === 'component' ? withAria.component.props?.['aria_label'] : undefined).toBe(
      '提交按钮',
    );

    // 布局节点属性：stack 的 gap/direction 常用，padding 为高级属性
    store.setMode('business');
    store.selectNode('container_1');
    await nextTick();
    expect(wrapper.find('[data-prop="gap"]').exists()).toBe(true);
    expect(wrapper.find('[data-prop="direction"]').exists()).toBe(true);
    expect(wrapper.find('[data-prop="padding"]').exists()).toBe(false);
    await wrapper.find('[data-prop="gap"]').setValue('24');
    const layoutNode = store.getNode('container_1')?.layoutNode;
    expect(layoutNode?.type === 'stack' ? layoutNode.props?.gap : undefined).toBe(24);

    store.setMode('professional');
    await nextTick();
    expect(wrapper.find('[data-prop="padding"]').exists()).toBe(true);
    await wrapper.find('[data-prop="padding"]').setValue('32');
    const layoutNode2 = store.getNode('container_1')?.layoutNode;
    expect(layoutNode2?.type === 'stack' ? layoutNode2.props?.padding : undefined).toBe(32);

    // 页面与视图属性
    store.selectNode('$page');
    await nextTick();
    await wrapper.find('[data-prop="title"]').setValue('销售订单');
    expect(store.getState().document.title).toBe('销售订单');
    await wrapper.find('[data-prop="route_path"]').setValue('/sales-orders');
    expect(store.getState().document.route.path).toBe('/sales-orders');

    store.selectNode('view:main_view');
    await nextTick();
    await wrapper.find('[data-prop="title"]').setValue('订单视图');
    expect(store.getNode('view:main_view')?.view?.title).toBe('订单视图');
    await wrapper.find('[data-prop="binding_id"]').setValue('orders_binding');
    const view = store.getNode('view:main_view')?.view;
    expect(view?.data_source?.binding_id).toBe('orders_binding');
    expect(view?.data_source?.source.type).toBe('bqm_query');
    await wrapper.find('[data-prop="query_id"]').setValue('orders_query');
    expect(store.getNode('view:main_view')?.view?.data_source?.source).toEqual({
      type: 'bqm_query',
      query_id: 'orders_query',
      query_version: 1,
    });
  });

  it('结构树、画布与属性面板选中状态一致，属性编辑同步到画布', async () => {
    const store = setupStore();
    const tree = mount(StructureTree, { props: { store } });
    const canvas = mount(DesignCanvas, { props: { store } });
    const panel = mount(PropertyPanel, { props: { store } });
    await nextTick();

    // 结构树选中 text_a
    await tree.find('[data-tree-node-id="text_a"] > .f9-tree-row').trigger('click');
    await nextTick();
    expect(canvas.find('[data-node-id="text_a"]').attributes('data-selected')).toBe('true');
    expect(panel.attributes('data-selected-node-id')).toBe('text_a');
    expect(panel.find('[data-prop="text"]').exists()).toBe(true);

    // 画布选中 button_b
    await canvas.find('[data-node-id="button_b"]').trigger('click');
    await nextTick();
    expect(tree.find('[data-tree-node-id="button_b"]').attributes('data-selected')).toBe('true');
    expect(tree.find('[data-tree-node-id="text_a"]').attributes('data-selected')).toBeUndefined();
    expect(panel.attributes('data-selected-node-id')).toBe('button_b');
    expect(panel.find('[data-prop="label"]').exists()).toBe(true);

    // 属性面板编辑 label，画布同步渲染
    await panel.find('[data-prop="label"]').setValue('提交订单');
    await nextTick();
    expect(canvas.find('[data-node-id="button_b"] .f9-button').text()).toContain('提交订单');
  });

  it('属性面板展示校验错误并支持诊断定位高亮', async () => {
    const store = setupStore();
    store.selectNode('text_a');
    const wrapper = mount(PropertyPanel, { props: { store } });
    await nextTick();

    // 注入非法属性类型（text 应为 string）
    store.dispatch(createUpdateNodePropsCommand({ nodeId: 'text_a', props: { text: 123 } }));
    await nextTick();

    const field = wrapper.find('[data-field="text"]');
    expect(field.exists()).toBe(true);
    expect(field.classes()).toContain('f9-prop-field--error');
    const fieldDiagnostics = wrapper.findAll('[data-field="text"] [data-field-diagnostic]');
    expect(fieldDiagnostics.length).toBeGreaterThan(0);
    expect(fieldDiagnostics.some((item) => item.attributes('data-diagnostic-code') === 'INVALID_PROP_TYPE')).toBe(
      true,
    );
    expect(wrapper.find('[data-panel-diagnostics="true"]').exists()).toBe(true);

    // 诊断定位到属性路径后高亮字段
    store.selectNode('text_a', '/component/props/text');
    await nextTick();
    expect(wrapper.find('[data-field="text"]').attributes('data-highlighted')).toBe('true');
  });
});
