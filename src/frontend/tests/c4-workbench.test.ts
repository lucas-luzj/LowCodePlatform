import { nextTick } from 'vue';
import { flushPromises, mount } from '@vue/test-utils';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import {
  createAddNodeCommand,
  createUpdateNodePropsCommand,
} from '../src/designer/command-history';
import {
  createComponentNode,
  createDesignerState,
  createLayoutNode,
  DesignerWorkbench,
} from '../src/designer/workbench';
import type { SaveFnResponse } from '../src/designer/workbench';
import {
  clearRegistry,
  registerBuiltinComponents,
} from '../src/ui-runtime/component-registry';

function setupStore() {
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
      node: createComponentNode('core.text', '1.0.0', { text: '标题文本' }, { id: 'text_a' }),
    }),
  );
  return store;
}

describe('C4-08 DesignerWorkbench 工作台集成', () => {
  beforeEach(() => {
    clearRegistry();
    registerBuiltinComponents();
  });

  it('布局包含结构树/画布/属性面板/工具栏/诊断区，并支持面板添加、Undo/Redo、模式切换与预览', async () => {
    const store = createDesignerState();
    const wrapper = mount(DesignerWorkbench, { props: { store } });
    await nextTick();

    expect(wrapper.find('[data-testid="structure-tree"]').exists()).toBe(true);
    expect(wrapper.find('[data-testid="design-canvas"]').exists()).toBe(true);
    expect(wrapper.find('[data-testid="property-panel"]').exists()).toBe(true);
    expect(wrapper.find('[data-testid="workbench-toolbar"]').exists()).toBe(true);
    expect(wrapper.find('[data-testid="workbench-diagnostics"]').exists()).toBe(true);
    expect(wrapper.find('[data-action="undo"]').attributes('disabled')).toBeDefined();
    expect(wrapper.find('[data-action="redo"]').attributes('disabled')).toBeDefined();

    // 从空白 Page 添加容器与基础组件
    await wrapper.find('[data-palette-item="add-stack"]').trigger('click');
    await nextTick();
    const stackId = store.getState().selectedNodeId ?? '';
    expect(stackId).not.toBe('');
    expect(store.getNode(stackId)?.kind).toBe('layout');
    const viewLayout = store.getState().document.views[0]?.layout;
    expect(viewLayout && viewLayout.type !== 'component' ? viewLayout.children : []).toHaveLength(1);

    await wrapper.find('[data-palette-item="add-text"]').trigger('click');
    await nextTick();
    const textId = store.getState().selectedNodeId ?? '';
    expect(store.getParent(textId)?.nodeId).toBe(stackId);
    expect(wrapper.find('[data-testid="design-canvas"] .f9-text').text()).toBe('文本');
    expect(wrapper.find('[data-testid="property-panel"]').attributes('data-selected-node-id')).toBe(textId);
    expect(wrapper.find('[data-action="undo"]').attributes('disabled')).toBeUndefined();

    // Undo/Redo 工具栏
    await wrapper.find('[data-action="undo"]').trigger('click');
    await nextTick();
    expect(store.getNode(textId)).toBeUndefined();
    expect(wrapper.find('[data-action="redo"]').attributes('disabled')).toBeUndefined();
    await wrapper.find('[data-action="redo"]').trigger('click');
    await nextTick();
    expect(store.getNode(textId)).toBeDefined();

    // 校验按钮
    await wrapper.find('[data-action="validate"]').trigger('click');
    expect(wrapper.emitted('validate')).toHaveLength(1);
    expect(wrapper.find('[data-validation-summary="true"]').text()).toContain('错误 0');

    // 模式切换影响属性面板
    await wrapper.find('[data-action="mode-professional"]').trigger('click');
    await nextTick();
    expect(store.getState().mode).toBe('professional');
    expect(wrapper.find('[data-testid="property-panel"]').attributes('data-mode')).toBe('professional');
    expect(wrapper.emitted('mode-change')?.[0]?.[0]).toBe('professional');
    await wrapper.find('[data-action="mode-business"]').trigger('click');
    await nextTick();
    expect(wrapper.find('[data-testid="property-panel"]').attributes('data-mode')).toBe('business');

    // 预览切换
    await wrapper.find('[data-action="preview"]').trigger('click');
    await nextTick();
    expect(wrapper.find('[data-testid="preview-panel"]').exists()).toBe(true);
    expect(wrapper.find('[data-testid="design-canvas"]').exists()).toBe(false);
    await wrapper.find('[data-action="preview"]').trigger('click');
    await nextTick();
    expect(wrapper.find('[data-testid="design-canvas"]').exists()).toBe(true);
  });

  it('点击底部诊断列表可定位节点与属性路径并高亮属性面板字段', async () => {
    const store = setupStore();
    const wrapper = mount(DesignerWorkbench, { props: { store } });
    await nextTick();

    // 注入非法属性，触发实时诊断
    store.dispatch(createUpdateNodePropsCommand({ nodeId: 'text_a', props: { text: 123 } }));
    await nextTick();

    const diagItem = wrapper.find(
      '[data-testid="workbench-diagnostics"] [data-diagnostic-code="INVALID_PROP_TYPE"]',
    );
    expect(diagItem.exists()).toBe(true);
    expect(diagItem.attributes('data-diagnostic-level')).toBe('error');
    expect(diagItem.attributes('data-diagnostic-node-id')).toBe('text_a');
    expect(diagItem.attributes('data-diagnostic-path')).toBe(
      '/views/0/layout/children/0/children/0/component/props/text',
    );

    await diagItem.trigger('click');
    await nextTick();
    expect(store.getState().selectedNodeId).toBe('text_a');
    expect(store.getState().selectedPropertyPath).toBe('/component/props/text');
    expect(wrapper.find('[data-testid="property-panel"]').attributes('data-selected-node-id')).toBe('text_a');
    expect(wrapper.find('[data-testid="property-panel"] [data-field="text"]').attributes('data-highlighted')).toBe(
      'true',
    );
  });

  it('注入保存回调：冲突时阻止覆盖并显示冲突信息，成功保存后更新 revision 与 dirty', async () => {
    const store = setupStore();
    let response: SaveFnResponse = {
      ok: false,
      status: 409,
      server_revision: 9,
      message: '服务端已有新版本，保存被拒绝',
    };
    const saveFn = vi.fn(async (_document: unknown, _baseRevision: number): Promise<SaveFnResponse> => response);
    const wrapper = mount(DesignerWorkbench, { props: { store, saveFn } });
    await nextTick();

    expect(store.getState().dirty).toBe(true);
    const localDocumentJson = JSON.stringify(store.serialize());

    await wrapper.find('[data-action="save"]').trigger('click');
    await flushPromises();
    await nextTick();

    expect(saveFn).toHaveBeenCalledTimes(1);
    expect(saveFn.mock.calls[0]?.[1]).toBe(1);
    const conflictBanner = wrapper.find('[data-conflict="true"]');
    expect(conflictBanner.exists()).toBe(true);
    expect(conflictBanner.text()).toContain('服务端已有新版本，保存被拒绝');
    expect(wrapper.find('[data-conflict-server-revision="true"]').text()).toContain('server_revision=9');
    expect(JSON.stringify(store.serialize())).toBe(localDocumentJson);
    expect(store.getState().dirty).toBe(true);
    expect(store.getState().base_revision).toBe(1);
    expect(store.getState().lastConflict?.code).toBe('REVISION_CONFLICT');
    expect(wrapper.emitted('conflict')).toHaveLength(1);

    // 第二次保存成功
    response = { ok: true, revision: 2 };
    await wrapper.find('[data-action="save"]').trigger('click');
    await flushPromises();
    await nextTick();

    expect(saveFn).toHaveBeenCalledTimes(2);
    expect(store.getState().base_revision).toBe(2);
    expect(store.getState().dirty).toBe(false);
    expect(store.getState().lastConflict).toBeNull();
    expect(wrapper.find('[data-conflict="true"]').exists()).toBe(false);
    expect(wrapper.find('[data-save-status="true"]').text()).toContain('revision 2');
    expect(wrapper.emitted('saved')?.[0]?.[0]).toEqual({ revision: 2 });
  });
});
