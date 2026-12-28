import type { LayoutNode } from '../../shared/contracts';
import {
  createAddNodeCommand,
  createMoveNodeCommand,
} from '../command-history';
import type { CommandExecutionResult } from '../command-history';
import type { DesignerStore } from '../workbench/store';
import {
  PAGE_NODE_ID,
  canContainLayoutNode,
  getActiveView,
} from '../workbench/document-utils';
import { createNodeFromSpec } from '../workbench/node-factory';
import type { PaletteNodeSpec } from '../workbench/node-factory';

export const NODE_DRAG_MIME = 'application/x-form9-node';
export const NEW_NODE_DRAG_MIME = 'application/x-form9-new-node';

export function parseNewNodeSpec(raw: string): PaletteNodeSpec | null {
  if (!raw) {
    return null;
  }
  try {
    const parsed: unknown = JSON.parse(raw);
    if (typeof parsed !== 'object' || parsed === null) {
      return null;
    }
    const record = parsed as Record<string, unknown>;
    if (record['kind'] === 'layout') {
      const layoutType = record['layoutType'];
      if (layoutType === 'stack' || layoutType === 'grid' || layoutType === 'flex') {
        return {
          kind: 'layout',
          layoutType,
          ...(typeof record['id'] === 'string' ? { id: record['id'] } : {}),
          ...(typeof record['props'] === 'object' && record['props'] !== null
            ? { props: record['props'] as Record<string, unknown> }
            : {}),
        };
      }
      return null;
    }
    if (record['kind'] === 'component') {
      const componentId = record['componentId'];
      if (typeof componentId !== 'string' || componentId.length === 0) {
        return null;
      }
      return {
        kind: 'component',
        componentId,
        ...(typeof record['version'] === 'string' ? { version: record['version'] } : {}),
        ...(typeof record['id'] === 'string' ? { id: record['id'] } : {}),
        ...(typeof record['props'] === 'object' && record['props'] !== null
          ? { props: record['props'] as Record<string, unknown> }
          : {}),
      };
    }
    return null;
  } catch {
    return null;
  }
}

export function serializeNewNodeSpec(spec: PaletteNodeSpec): string {
  return JSON.stringify(spec);
}

function activeViewParent(store: DesignerStore): string {
  const state = store.getState();
  const view = getActiveView(state.document, state.activeViewId);
  return view ? `view:${view.view_id}` : PAGE_NODE_ID;
}

/**
 * 解析拖放目标对应的父容器：容器节点本身；非容器节点则回退到其父容器；
 * 未指定目标时使用当前激活视图。
 */
export function resolveDropParentId(store: DesignerStore, targetNodeId: string | null): string {
  if (!targetNodeId) {
    return activeViewParent(store);
  }
  if (targetNodeId.startsWith('view:')) {
    return targetNodeId;
  }
  const info = store.getNode(targetNodeId);
  if (!info) {
    return activeViewParent(store);
  }
  if (info.layoutNode && canContainLayoutNode(info.layoutNode)) {
    return info.nodeId;
  }
  if (info.parentId) {
    return info.parentId;
  }
  return activeViewParent(store);
}

export function dropNewNodeOnCanvas(
  store: DesignerStore,
  targetNodeId: string | null,
  spec: PaletteNodeSpec,
  index?: number,
): CommandExecutionResult {
  const parentId = resolveDropParentId(store, targetNodeId);
  const node: LayoutNode = createNodeFromSpec(spec);
  return store.dispatch(
    createAddNodeCommand({
      parentId,
      node,
      ...(index !== undefined ? { index } : {}),
    }),
  );
}

export function dropExistingNodeOnCanvas(
  store: DesignerStore,
  nodeId: string,
  targetNodeId: string | null,
  index?: number,
): CommandExecutionResult {
  const targetParentId = resolveDropParentId(store, targetNodeId);
  return store.dispatch(
    createMoveNodeCommand({
      nodeId,
      targetParentId,
      ...(index !== undefined ? { index } : {}),
    }),
  );
}

export function readDragNodeId(event: DragEvent): string {
  return event.dataTransfer?.getData(NODE_DRAG_MIME) ?? '';
}

export function readDragNewNodeSpec(event: DragEvent): PaletteNodeSpec | null {
  const raw = event.dataTransfer?.getData(NEW_NODE_DRAG_MIME) ?? '';
  return parseNewNodeSpec(raw);
}
