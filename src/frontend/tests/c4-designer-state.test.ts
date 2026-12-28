import { beforeEach, describe, expect, it, vi } from 'vitest';
import type { InteractionDefinition, LayoutNode, UiDefinition } from '../src/shared/contracts';
import { validateUiDefinition } from '../src/shared/contracts';
import {
  applyPatchesToDocument,
  createAddInteractionCommand,
  createAddNodeCommand,
  createAddViewCommand,
  createDuplicateNodeCommand,
  createMoveNodeCommand,
  createRemoveNodeCommand,
  createUpdateInteractionCommand,
  createUpdateLayoutPropsCommand,
  createUpdateNodePropsCommand,
  createUpdatePagePropsCommand,
  createUpdateViewPropsCommand,
  planDesignerCommand,
} from '../src/designer/command-history';
import type { SaveFnResponse } from '../src/designer/workbench';
import {
  createBlankDocument,
  createComponentNode,
  createDesignerState,
  createLayoutNode,
  createViewDefinition,
  deepClone,
} from '../src/designer/workbench';
import {
  duplicateNodeInTree,
  moveNodeDown,
  moveNodeInTree,
  moveNodeUp,
  removeNodeFromTree,
} from '../src/designer/structure-tree';
import {
  clearRegistry,
  registerBuiltinComponents,
} from '../src/ui-runtime/component-registry';

function childIds(store: ReturnType<typeof createDesignerState>, parentId: string): string[] {
  const info = store.getNode(parentId);
  return info?.childIds ?? [];
}

function viewChildren(doc: UiDefinition, viewIndex = 0): LayoutNode[] {
  const view = doc.views[viewIndex];
  if (!view || view.layout.type === 'component') {
    return [];
  }
  return view.layout.children;
}

function layoutChildren(store: ReturnType<typeof createDesignerState>, viewIndex = 0): LayoutNode[] {
  return viewChildren(store.getState().document, viewIndex);
}

function setupBlankStore() {
  const store = createDesignerState();
  const viewNodeId = 'view:main_view';
  const container = createLayoutNode('stack', { id: 'container_1', props: { direction: 'vertical', gap: 12 } });
  store.dispatch(createAddNodeCommand({ parentId: viewNodeId, node: container }));
  const text = createComponentNode('core.text', '1.0.0', { text: '你好' }, { id: 'text_a' });
  store.dispatch(createAddNodeCommand({ parentId: 'container_1', node: text }));
  const button = createComponentNode('core.button', '1.0.0', { label: '提交' }, { id: 'button_b' });
  store.dispatch(createAddNodeCommand({ parentId: 'container_1', node: button }));
  return { store, viewNodeId };
}

describe('C4-01 Designer Document State 与命令模型', () => {
  beforeEach(() => {
    clearRegistry();
    registerBuiltinComponents();
  });

  it('空白页初始化至少包含一个 View 与根 layout stack，并输出合法 UI Definition', () => {
    const store = createDesignerState();
    const state = store.getState();
    expect(state.document.schema_version).toBe('1.0.0');
    expect(state.document.page_id).toBe('untitled_page');
    expect(state.document.views).toHaveLength(1);
    expect(state.document.views[0]?.layout.type).toBe('stack');
    expect(state.document.layout.type).toBe('stack');
    expect(state.base_revision).toBe(1);
    expect(state.mode).toBe('business');
    expect(state.dirty).toBe(false);
    expect(state.selectedNodeId).toBeNull();

    const serialized = store.serialize();
    const validation = validateUiDefinition(serialized);
    expect(validation.valid).toBe(true);
    expect(validation.diagnostics).toEqual([]);

    expect(store.getNode('$page')?.kind).toBe('page');
    expect(store.getNode('view:main_view')?.kind).toBe('view');
    expect(store.getNode('view_main_view_root')?.kind).toBe('layout');
    expect(store.getParent('view:main_view')?.nodeId).toBe('$page');
    expect(store.getChildren('view:main_view').map((node) => node.nodeId)).toEqual(['view_main_view_root']);
  });

  it('通过 DesignerCommand 从空白 Page 添加 View、容器和基础组件', () => {
    const store = createDesignerState();
    const addView = store.dispatch(
      createAddViewCommand({ view: createViewDefinition('second_view', { title: '第二视图' }) }),
    );
    expect(addView.ok).toBe(true);
    expect(store.getState().document.views).toHaveLength(2);
    expect(store.getState().selectedNodeId).toBe('view:second_view');
    expect(store.getState().activeViewId).toBe('second_view');

    store.selectNode('view:main_view');
    const addStack = store.dispatch(
      createAddNodeCommand({
        parentId: 'view:main_view',
        node: createLayoutNode('stack', { id: 'container_1' }),
      }),
    );
    expect(addStack.ok).toBe(true);
    expect(store.getState().selectedNodeId).toBe('container_1');

    store.dispatch(
      createAddNodeCommand({
        parentId: 'container_1',
        node: createComponentNode('core.text', '1.0.0', { text: '标题' }, { id: 'text_1' }),
      }),
    );
    store.dispatch(
      createAddNodeCommand({
        parentId: 'container_1',
        node: createComponentNode('core.button', '1.0.0', { label: '保存' }, { id: 'button_1' }),
      }),
    );
    store.dispatch(
      createAddNodeCommand({
        parentId: 'container_1',
        node: createLayoutNode('grid', { id: 'grid_1' }),
      }),
    );
    expect(childIds(store, 'container_1')).toEqual(['text_1', 'button_1', 'grid_1']);
    expect(store.getState().dirty).toBe(true);

    const serialized = store.serialize();
    expect(validateUiDefinition(serialized).valid).toBe(true);
    expect(serialized.views).toHaveLength(2);
  });

  it('Command 产出 JSON Patch 风格增量 Patch，由 store 统一应用且不直接改写原文档', () => {
    const store = createDesignerState();
    const before = store.serialize();
    const command = createAddNodeCommand({
      parentId: 'view:main_view',
      node: createLayoutNode('stack', { id: 'container_1' }),
    });
    const plan = planDesignerCommand(before, command);
    expect(plan.ok).toBe(true);
    if (plan.ok) {
      expect(plan.patches).toEqual([
        { op: 'add', path: '/views/0/layout/children/0', value: expect.objectContaining({ id: 'container_1' }) },
      ]);
      expect(plan.inversePatches).toEqual([{ op: 'remove', path: '/views/0/layout/children/0' }]);
    }

    // applyPatchesToDocument 不修改原文档
    if (plan.ok) {
      const patched = applyPatchesToDocument(before, plan.patches);
      expect(viewChildren(patched)).toHaveLength(1);
      expect(viewChildren(before)).toHaveLength(0);
      expect(before).toEqual(store.serialize());
    }

    const result = store.dispatch(command);
    expect(result.ok).toBe(true);
    expect(result.patches?.length).toBe(1);
    expect(viewChildren(store.getState().document)).toHaveLength(1);

    const updatePlan = planDesignerCommand(
      store.getState().document,
      createUpdateNodePropsCommand({ nodeId: 'text_a', props: { text: '新值' } }),
    );
    expect(updatePlan.ok).toBe(false);
    store.dispatch(
      createAddNodeCommand({
        parentId: 'container_1',
        node: createComponentNode('core.text', '1.0.0', { text: '初始' }, { id: 'text_a' }),
      }),
    );
    const updateOk = planDesignerCommand(
      store.getState().document,
      createUpdateNodePropsCommand({ nodeId: 'text_a', props: { text: '新值' } }),
    );
    expect(updateOk.ok).toBe(true);
    if (updateOk.ok) {
      expect(updateOk.patches).toEqual([
        {
          op: 'replace',
          path: '/views/0/layout/children/0/children/0/component/props',
          value: { text: '新值' },
        },
      ]);
    }
    const layoutPlan = planDesignerCommand(
      store.getState().document,
      createUpdateLayoutPropsCommand({ nodeId: 'container_1', props: { direction: 'horizontal', gap: 8 } }),
    );
    expect(layoutPlan.ok).toBe(true);
    if (layoutPlan.ok) {
      expect(layoutPlan.patches[0]?.path).toBe('/views/0/layout/children/0/props');
      expect(layoutPlan.patches[0]?.op).toBe('replace');
    }
  });

  it('结构树命令：复制/删除/上移/下移/重排，并拒绝非法移动（Page 外、循环、非容器）', () => {
    const { store } = setupBlankStore();
    const third = createComponentNode('core.text', '1.0.0', { text: '第三项' }, { id: 'text_c' });
    store.dispatch(createAddNodeCommand({ parentId: 'container_1', node: third }));
    expect(childIds(store, 'container_1')).toEqual(['text_a', 'button_b', 'text_c']);

    // 上移/下移
    expect(moveNodeUp(store, 'button_b').ok).toBe(true);
    expect(childIds(store, 'container_1')).toEqual(['button_b', 'text_a', 'text_c']);
    expect(moveNodeDown(store, 'button_b').ok).toBe(true);
    expect(childIds(store, 'container_1')).toEqual(['text_a', 'button_b', 'text_c']);

    // 重排到首位
    expect(moveNodeInTree(store, 'text_c', 'container_1', 0).ok).toBe(true);
    expect(childIds(store, 'container_1')).toEqual(['text_c', 'text_a', 'button_b']);

    // 复制：新节点 id 唯一，插入在原节点之后
    const duplicate = duplicateNodeInTree(store, 'text_a');
    expect(duplicate.ok).toBe(true);
    const afterDuplicate = childIds(store, 'container_1');
    expect(afterDuplicate).toHaveLength(4);
    expect(afterDuplicate[1]).toBe('text_a');
    const cloneId = afterDuplicate[2] ?? '';
    expect(cloneId).not.toBe('text_a');
    expect(store.getNode(cloneId)?.layoutNode?.type).toBe('component');

    // 删除复制节点
    expect(removeNodeFromTree(store, cloneId).ok).toBe(true);
    expect(childIds(store, 'container_1')).toEqual(['text_c', 'text_a', 'button_b']);

    // 非法移动：移动到非容器组件（core.text）被拒绝
    const intoText = store.dispatch(
      createMoveNodeCommand({ nodeId: 'button_b', targetParentId: 'text_a' }),
    );
    expect(intoText.ok).toBe(false);
    expect(intoText.diagnostics?.[0]?.code).toBe('INVALID_PARENT');

    // 非法移动：移动到自身/子孙形成循环
    const intoSelf = store.dispatch(
      createMoveNodeCommand({ nodeId: 'container_1', targetParentId: 'container_1' }),
    );
    expect(intoSelf.ok).toBe(false);
    expect(intoSelf.diagnostics?.[0]?.code).toBe('LAYOUT_CYCLE_DETECTED');

    // 非法移动：Page 节点不是合法容器父节点
    const intoPage = store.dispatch(
      createMoveNodeCommand({ nodeId: 'text_a', targetParentId: '$page' }),
    );
    expect(intoPage.ok).toBe(false);

    // 不能删除/移动视图根布局
    const removeRoot = store.dispatch(createRemoveNodeCommand({ nodeId: 'view_main_view_root' }));
    expect(removeRoot.ok).toBe(false);
    expect(removeRoot.diagnostics?.[0]?.code).toBe('CANNOT_REMOVE_ROOT');
    const moveRoot = store.dispatch(
      createMoveNodeCommand({ nodeId: 'view_main_view_root', targetParentId: 'view:main_view' }),
    );
    expect(moveRoot.ok).toBe(false);
    expect(moveRoot.diagnostics?.[0]?.code).toBe('CANNOT_MOVE_ROOT');
  });

  it('Undo/Redo 基于命令历史可逆，且不丢失其他节点修改', () => {
    const { store } = setupBlankStore();
    const originalText = store.getNode('text_a')?.layoutNode;
    expect(originalText?.type).toBe('component');

    // 修改 text_a
    store.dispatch(createUpdateNodePropsCommand({ nodeId: 'text_a', props: { text: '修改后的文本' } }));
    expect(store.getState().canUndo).toBe(true);
    // 再修改 button_b
    store.dispatch(createUpdateNodePropsCommand({ nodeId: 'button_b', props: { label: '新按钮' } }));
    expect(store.getState().undoCount).toBe(5);

    // 撤销按钮修改：text_a 的修改保留
    expect(store.undo().ok).toBe(true);
    expect(store.getNode('button_b')?.layoutNode?.type).toBe('component');
    const buttonAfterUndo = store.getNode('button_b')?.layoutNode;
    expect(buttonAfterUndo?.type === 'component' ? buttonAfterUndo.component.props?.['label'] : undefined).toBe('提交');
    const textAfterUndo = store.getNode('text_a')?.layoutNode;
    expect(textAfterUndo?.type === 'component' ? textAfterUndo.component.props?.['text'] : undefined).toBe(
      '修改后的文本',
    );

    // 继续撤销 text_a 修改
    expect(store.undo().ok).toBe(true);
    const textReverted = store.getNode('text_a')?.layoutNode;
    expect(textReverted?.type === 'component' ? textReverted.component.props?.['text'] : undefined).toBe('你好');

    // 重做恢复 text_a 修改
    expect(store.redo().ok).toBe(true);
    const textRedone = store.getNode('text_a')?.layoutNode;
    expect(textRedone?.type === 'component' ? textRedone.component.props?.['text'] : undefined).toBe(
      '修改后的文本',
    );
    expect(store.getState().canRedo).toBe(true);

    // 执行新命令清空 redo 栈
    store.dispatch(createUpdateNodePropsCommand({ nodeId: 'text_a', props: { text: '第三次修改' } }));
    expect(store.getState().canRedo).toBe(false);
    expect(store.redo().ok).toBe(false);

    // 撤销新增节点：节点消失；重做后恢复
    const addNode = createAddNodeCommand({
      parentId: 'container_1',
      node: createComponentNode('core.text', '1.0.0', { text: '临时节点' }, { id: 'text_temp' }),
    });
    expect(store.dispatch(addNode).ok).toBe(true);
    expect(store.getNode('text_temp')).toBeDefined();
    expect(store.undo().ok).toBe(true);
    expect(store.getNode('text_temp')).toBeUndefined();
    expect(store.redo().ok).toBe(true);
    expect(store.getNode('text_temp')).toBeDefined();
  });

  it('序列化后重新 load，结构与属性保持一致', () => {
    const { store } = setupBlankStore();
    store.dispatch(createUpdateNodePropsCommand({ nodeId: 'text_a', props: { text: '往返文本', variant: 'heading' } }));
    store.dispatch(
      createUpdateLayoutPropsCommand({ nodeId: 'container_1', props: { direction: 'horizontal', gap: 20 } }),
    );
    store.dispatch(createUpdatePagePropsCommand({ props: { title: '销售订单', route: { path: '/orders' } } }));
    store.dispatch(createUpdateViewPropsCommand({ viewId: 'main_view', props: { title: '订单视图' } }));
    const interaction: InteractionDefinition = {
      interaction_id: 'submit_order',
      trigger: { type: 'click', source_node_id: 'button_b' },
      action: {
        type: 'command',
        command: { operation_id: 'submit_sales_order', operation_version: 1 },
      },
    };
    expect(store.dispatch(createAddInteractionCommand({ interaction })).ok).toBe(true);

    const serialized = store.serialize();
    expect(validateUiDefinition(serialized).valid).toBe(true);
    expect(serialized.title).toBe('销售订单');
    expect(serialized.route.path).toBe('/orders');
    expect(serialized.interactions).toHaveLength(1);

    const reloaded = createDesignerState();
    reloaded.load(serialized, 7);
    expect(reloaded.getState().base_revision).toBe(7);
    expect(reloaded.getState().dirty).toBe(false);
    expect(reloaded.getState().selectedNodeId).toBeNull();
    expect(reloaded.getState().canUndo).toBe(false);
    expect(reloaded.serialize()).toEqual(serialized);

    const textNode = reloaded.getNode('text_a')?.layoutNode;
    expect(textNode?.type === 'component' ? textNode.component.props : undefined).toEqual({
      text: '往返文本',
      variant: 'heading',
    });
    const containerNode = reloaded.getNode('container_1')?.layoutNode;
    expect(containerNode?.type === 'stack' ? containerNode.props : undefined).toEqual({
      direction: 'horizontal',
      gap: 20,
    });
    expect(reloaded.getNode('view:main_view')?.view?.title).toBe('订单视图');
  });

  it('保存携带 base_revision；成功更新 revision 并清除 dirty，保存结果可重新 load 一致', async () => {
    const { store } = setupBlankStore();
    let savedDocument: UiDefinition | undefined;
    const saveFn = vi.fn(
      async (document: UiDefinition, baseRevision: number): Promise<SaveFnResponse> => {
        savedDocument = deepClone(document);
        return { ok: true, revision: baseRevision + 1 };
      },
    );
    const outcome = await store.save(1, saveFn);
    expect(saveFn).toHaveBeenCalledTimes(1);
    expect(saveFn.mock.calls[0]?.[1]).toBe(1);
    expect(outcome).toEqual({ ok: true, revision: 2 });
    expect(store.getState().base_revision).toBe(2);
    expect(store.getState().dirty).toBe(false);
    expect(store.getState().lastConflict).toBeNull();

    expect(savedDocument).toBeDefined();
    if (savedDocument) {
      const reloaded = createDesignerState();
      reloaded.load(savedDocument, 2);
      expect(reloaded.serialize()).toEqual(store.serialize());
      expect(reloaded.getNode('text_a')?.layoutNode).toEqual(store.getNode('text_a')?.layoutNode);
      expect(reloaded.getNode('container_1')?.layoutNode).toEqual(store.getNode('container_1')?.layoutNode);
    }
  });

  it('并发 revision 冲突（409）阻止覆盖并保留本地文档与冲突详情', async () => {
    const { store } = setupBlankStore();
    const localBefore = store.serialize();
    expect(store.getState().dirty).toBe(true);

    const conflictFn = vi.fn(
      async (): Promise<SaveFnResponse> => ({
        ok: false,
        status: 409,
        server_revision: 5,
        message: '页面已被其他人修改',
        details: { current_revision: 5 },
      }),
    );
    const outcome = await store.save(1, conflictFn);
    expect(outcome.ok).toBe(false);
    if (!outcome.ok && 'conflict' in outcome) {
      expect(outcome.conflict.code).toBe('REVISION_CONFLICT');
      expect(outcome.conflict.base_revision).toBe(1);
      expect(outcome.conflict.server_revision).toBe(5);
      expect(outcome.conflict.message).toBe('页面已被其他人修改');
      expect(outcome.conflict.details).toEqual({ current_revision: 5 });
    } else {
      throw new Error('期望返回冲突结果');
    }

    // 本地文档未被覆盖，dirty 与 base_revision 保持
    expect(store.serialize()).toEqual(localBefore);
    expect(store.getState().dirty).toBe(true);
    expect(store.getState().base_revision).toBe(1);
    expect(store.getState().lastConflict?.server_revision).toBe(5);

    // 抛出带 status=409 的错误同样识别为冲突
    const throwingFn = vi.fn(async () => {
      const error = new Error('版本冲突') as Error & { status: number; server_revision: number };
      error.status = 409;
      error.server_revision = 6;
      throw error;
    });
    const thrownOutcome = await store.save(1, throwingFn);
    expect(thrownOutcome.ok).toBe(false);
    if (!thrownOutcome.ok && 'conflict' in thrownOutcome) {
      expect(thrownOutcome.conflict.code).toBe('REVISION_CONFLICT');
      expect(thrownOutcome.conflict.server_revision).toBe(6);
    }
    expect(store.serialize()).toEqual(localBefore);
    expect(store.getState().lastConflict?.server_revision).toBe(6);

    // 非冲突错误返回 error，不当作冲突
    const failOutcome = await store.save(1, async () => ({ ok: false, status: 500, message: '服务端错误' }));
    expect(failOutcome.ok).toBe(false);
    if (!failOutcome.ok && 'error' in failOutcome) {
      expect(failOutcome.error.code).toBe('SAVE_FAILED');
      expect(failOutcome.error.message).toBe('服务端错误');
    }
    expect(store.getState().dirty).toBe(true);
  });

  it('拒绝保存源码/脚本字段，序列化结果不含 script/Vue 源码字段', () => {
    const { store } = setupBlankStore();
    const before = store.serialize();

    const scriptResult = store.dispatch(
      createUpdateNodePropsCommand({ nodeId: 'text_a', props: { text: 'x', script: 'alert(1)' } }),
    );
    expect(scriptResult.ok).toBe(false);
    expect(scriptResult.diagnostics?.[0]?.code).toBe('FORBIDDEN_FIELD');
    expect(store.serialize()).toEqual(before);

    const sourceResult = store.dispatch(
      createUpdateNodePropsCommand({
        nodeId: 'text_a',
        props: { text: 'export default { render() { return null } }' },
      }),
    );
    expect(sourceResult.ok).toBe(false);
    expect(sourceResult.diagnostics?.[0]?.code).toBe('FORBIDDEN_SOURCE_CODE');

    const nodeResult = store.dispatch(
      createAddNodeCommand({
        parentId: 'container_1',
        node: createComponentNode('core.text', '1.0.0', { text: 'x', vue_component: '<template />' }, { id: 'bad_node' }),
      }),
    );
    expect(nodeResult.ok).toBe(false);
    expect(nodeResult.diagnostics?.some((d) => d.code === 'FORBIDDEN_FIELD')).toBe(true);
    expect(store.getNode('bad_node')).toBeUndefined();

    const serializedJson = JSON.stringify(store.serialize());
    expect(serializedJson).not.toMatch(/"script"/);
    expect(serializedJson).not.toMatch(/"javascript"/);
    expect(serializedJson).not.toMatch(/vue_component/);
    expect(serializedJson).not.toMatch(/export default/);
  });

  it('交互命令支持 AddInteraction / UpdateInteraction 并可撤销', () => {
    const { store } = setupBlankStore();
    const interaction: InteractionDefinition = {
      interaction_id: 'submit_order',
      trigger: { type: 'click', source_node_id: 'button_b' },
      action: { type: 'command', command: { operation_id: 'submit_order', operation_version: 1 } },
    };
    expect(store.dispatch(createAddInteractionCommand({ interaction })).ok).toBe(true);
    expect(store.getState().document.interactions).toHaveLength(1);

    const duplicate = store.dispatch(createAddInteractionCommand({ interaction }));
    expect(duplicate.ok).toBe(false);
    expect(duplicate.diagnostics?.[0]?.code).toBe('DUPLICATE_INTERACTION_ID');

    const updated: InteractionDefinition = {
      ...interaction,
      description: '更新后的交互',
    };
    expect(store.dispatch(createUpdateInteractionCommand({ interactionId: 'submit_order', interaction: updated })).ok).toBe(
      true,
    );
    expect(store.getState().document.interactions?.[0]?.description).toBe('更新后的交互');

    expect(store.undo().ok).toBe(true);
    expect(store.getState().document.interactions?.[0]?.description).toBeUndefined();
    expect(store.undo().ok).toBe(true);
    expect(store.getState().document.interactions).toHaveLength(0);
  });

  it('自定义文档与 revision 载入后可继续编辑', () => {
    const doc: UiDefinition = deepClone(createBlankDocument({ page_id: 'custom_page', title: '自定义页' }));
    const store = createDesignerState({ document: doc, revision: 3, mode: 'professional' });
    expect(store.getState().base_revision).toBe(3);
    expect(store.getState().mode).toBe('professional');
    expect(store.getState().document.page_id).toBe('custom_page');
    store.setMode('business');
    expect(store.getState().mode).toBe('business');
    expect(store.dispatch(createDuplicateNodeCommand({ nodeId: 'view_main_view_root' })).ok).toBe(false);
    expect(layoutChildren(store)).toHaveLength(0);
  });
});
