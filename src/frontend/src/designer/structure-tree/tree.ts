import type { UiDefinition } from '../../shared/contracts';
import {
  PAGE_NODE_ID,
  canContainLayoutNode,
  collectDesignerNodes,
} from '../workbench/document-utils';

export interface StructureTreeNode {
  nodeId: string;
  kind: 'page' | 'view' | 'layout' | 'component';
  label: string;
  children: StructureTreeNode[];
  nodeType?: string;
  componentId?: string;
  version?: string;
  viewId?: string;
  path?: string;
  canContain: boolean;
  canMove: boolean;
}

const ROOT_LAYOUT_PATH = /\/layout$/;

export function buildStructureTree(document: UiDefinition): StructureTreeNode {
  const map = collectDesignerNodes(document);
  const build = (nodeId: string): StructureTreeNode | undefined => {
    const info = map.get(nodeId);
    if (!info) {
      return undefined;
    }
    const layoutNode = info.layoutNode;
    const isRootLayout = info.path !== undefined && ROOT_LAYOUT_PATH.test(info.path);
    const canContain =
      info.kind === 'page' ||
      info.kind === 'view' ||
      (layoutNode !== undefined && canContainLayoutNode(layoutNode));
    const canMove = (info.kind === 'layout' || info.kind === 'component') && !isRootLayout;
    const children: StructureTreeNode[] = [];
    for (const childId of info.childIds) {
      const child = build(childId);
      if (child) {
        children.push(child);
      }
    }
    return {
      nodeId: info.nodeId,
      kind: info.kind,
      label: info.label,
      children,
      ...(layoutNode ? { nodeType: layoutNode.type } : {}),
      ...(info.componentId ? { componentId: info.componentId } : {}),
      ...(info.componentVersion ? { version: info.componentVersion } : {}),
      ...(info.viewId ? { viewId: info.viewId } : {}),
      ...(info.path !== undefined ? { path: info.path } : {}),
      canContain,
      canMove,
    };
  };
  return (
    build(PAGE_NODE_ID) ?? {
      nodeId: PAGE_NODE_ID,
      kind: 'page',
      label: document.title || document.page_id,
      children: [],
      canContain: false,
      canMove: false,
    }
  );
}

export function findStructureTreeNode(
  root: StructureTreeNode,
  nodeId: string,
): StructureTreeNode | undefined {
  if (root.nodeId === nodeId) {
    return root;
  }
  for (const child of root.children) {
    const found = findStructureTreeNode(child, nodeId);
    if (found) {
      return found;
    }
  }
  return undefined;
}
