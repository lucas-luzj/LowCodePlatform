import type { LayoutNode, UiDefinition } from '../../shared/contracts';
import {
  createAddNodeCommand,
  createAddViewCommand,
  createDuplicateNodeCommand,
  createMoveNodeCommand,
  createRemoveNodeCommand,
} from '../command-history';
import type { CommandExecutionResult } from '../command-history';
import type { DesignerStore } from '../workbench/store';
import {
  PAGE_NODE_ID,
  canContainLayoutNode,
  createViewDefinition,
  getActiveView,
} from '../workbench/document-utils';
import { createComponentNode } from '../workbench/node-factory';

function failure(code: string, message: string): CommandExecutionResult {
  return {
    ok: false,
    diagnostics: [{ severity: 'error', code, message, source: 'structure-tree' }],
  };
}

export function createUniqueViewId(document: UiDefinition, prefix = 'view'): string {
  const views = Array.isArray(document.views) ? document.views : [];
  const used = new Set(views.map((view) => view?.view_id));
  let counter = 1;
  let candidate = `${prefix}_${counter}`;
  while (used.has(candidate)) {
    counter += 1;
    candidate = `${prefix}_${counter}`;
  }
  return candidate;
}

export function addNodeToParent(
  store: DesignerStore,
  parentId: string,
  node: LayoutNode,
  index?: number,
): CommandExecutionResult {
  return store.dispatch(
    createAddNodeCommand({
      parentId,
      node,
      ...(index !== undefined ? { index } : {}),
    }),
  );
}

export function addViewToTree(
  store: DesignerStore,
  options: { viewId?: string; title?: string } = {},
): CommandExecutionResult {
  const document = store.getState().document;
  const viewId = options.viewId ?? createUniqueViewId(document);
  const view = createViewDefinition(viewId, { title: options.title ?? `视图 ${viewId}` });
  return store.dispatch(createAddViewCommand({ view }));
}

export function addDefaultChild(store: DesignerStore, parentId: string): CommandExecutionResult {
  if (parentId === PAGE_NODE_ID) {
    return addViewToTree(store);
  }
  const node = createComponentNode('core.text', '1.0.0', { text: '文本' });
  return addNodeToParent(store, parentId, node);
}

export function removeNodeFromTree(store: DesignerStore, nodeId: string): CommandExecutionResult {
  return store.dispatch(createRemoveNodeCommand({ nodeId }));
}

export function duplicateNodeInTree(store: DesignerStore, nodeId: string): CommandExecutionResult {
  return store.dispatch(createDuplicateNodeCommand({ nodeId }));
}

export function moveNodeInTree(
  store: DesignerStore,
  nodeId: string,
  targetParentId: string,
  index?: number,
): CommandExecutionResult {
  return store.dispatch(
    createMoveNodeCommand({
      nodeId,
      targetParentId,
      ...(index !== undefined ? { index } : {}),
    }),
  );
}

function siblingInfo(
  store: DesignerStore,
  nodeId: string,
): { parentId: string; index: number; length: number } | undefined {
  const parent = store.getParent(nodeId);
  if (!parent) {
    return undefined;
  }
  const index = parent.childIds.indexOf(nodeId);
  if (index < 0) {
    return undefined;
  }
  return { parentId: parent.nodeId, index, length: parent.childIds.length };
}

export function moveNodeUp(store: DesignerStore, nodeId: string): CommandExecutionResult {
  const info = siblingInfo(store, nodeId);
  if (!info) {
    return failure('NODE_NOT_FOUND', `节点 ${nodeId} 没有可移动的父节点`);
  }
  if (info.index <= 0) {
    return failure('ALREADY_FIRST', '节点已经在最前，无法上移');
  }
  return moveNodeInTree(store, nodeId, info.parentId, info.index - 1);
}

export function moveNodeDown(store: DesignerStore, nodeId: string): CommandExecutionResult {
  const info = siblingInfo(store, nodeId);
  if (!info) {
    return failure('NODE_NOT_FOUND', `节点 ${nodeId} 没有可移动的父节点`);
  }
  if (info.index >= info.length - 1) {
    return failure('ALREADY_LAST', '节点已经在最后，无法下移');
  }
  return moveNodeInTree(store, nodeId, info.parentId, info.index + 1);
}

/** 解析新增/拖放时的默认父节点：选中容器优先，否则回退到当前激活视图根布局。 */
export function resolveDefaultParentId(store: DesignerStore): string {
  const state = store.getState();
  const selected = state.selectedNodeId;
  if (selected) {
    if (selected === PAGE_NODE_ID) {
      return activeViewParentId(store);
    }
    const info = store.getNode(selected);
    if (info) {
      if (info.kind === 'view') {
        return info.nodeId;
      }
      if (info.layoutNode && canContainLayoutNode(info.layoutNode)) {
        return info.nodeId;
      }
      if (info.parentId) {
        const parent = store.getNode(info.parentId);
        if (parent && (parent.kind === 'view' || (parent.layoutNode && canContainLayoutNode(parent.layoutNode)))) {
          return parent.nodeId;
        }
      }
    }
  }
  return activeViewParentId(store);
}

function activeViewParentId(store: DesignerStore): string {
  const state = store.getState();
  const view = getActiveView(state.document, state.activeViewId);
  if (view) {
    return `view:${view.view_id}`;
  }
  return PAGE_NODE_ID;
}
