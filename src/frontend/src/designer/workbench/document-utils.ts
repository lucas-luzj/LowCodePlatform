import type {
  ComponentReference,
  InteractionDefinition,
  LayoutNode,
  StackProps,
  GridProps,
  FlexProps,
  UiDefinition,
  ViewDefinition,
} from '../../shared/contracts';
import { UI_SCHEMA_VERSION } from '../../shared/contracts';
import { resolveComponent } from '../../ui-runtime/component-registry';

export const PAGE_NODE_ID = '$page';

/** 设计器文档与 UI Definition 形状一致，不包含任何可执行源码字段。 */
export type DesignerDocument = UiDefinition;

export type DesignerNodeKind = 'page' | 'view' | 'layout' | 'component';

export interface DesignerNodeInfo {
  nodeId: string;
  kind: DesignerNodeKind;
  label: string;
  parentId: string | null;
  childIds: string[];
  viewId?: string;
  path: string;
  layoutNode?: LayoutNode;
  view?: ViewDefinition;
  componentId?: string;
  componentVersion?: string;
}

export interface NodeLocation {
  nodeId: string;
  node: LayoutNode;
  path: string;
  parentId: string;
  viewId: string;
  indexInParent: number | null;
  parentChildrenPath: string | null;
  parentNodeId: string | null;
  childrenPath: string | null;
  children: LayoutNode[] | null;
  container: boolean;
}

export interface TargetContainer {
  parentId: string;
  containerNodeId: string;
  viewId: string;
  arrayPath: string;
  arrayExists: boolean;
  length: number;
  container: boolean;
  isRoot: boolean;
}

export type LayoutContainerNode = Extract<LayoutNode, { type: 'stack' | 'grid' | 'flex' }>;

export function isRecord(value: unknown): value is Record<string, unknown> {
  return typeof value === 'object' && value !== null && !Array.isArray(value);
}

export function deepClone<T>(value: T): T {
  if (value === undefined) {
    return value;
  }
  return JSON.parse(JSON.stringify(value)) as T;
}

export function viewNodeId(viewId: string): string {
  return `view:${viewId}`;
}

export function isViewNodeId(nodeId: string): boolean {
  return nodeId.startsWith('view:');
}

export function viewIdFromNodeId(nodeId: string): string {
  return nodeId.slice('view:'.length);
}

export function childrenPointerForNode(node: LayoutNode, nodePath: string): { path: string; array: LayoutNode[] | undefined } {
  if (node.type === 'component') {
    return {
      path: `${nodePath}/component/children`,
      array: node.component.children,
    };
  }
  return {
    path: `${nodePath}/children`,
    array: node.children,
  };
}

export function canContainLayoutNode(node: LayoutNode): boolean {
  if (node.type !== 'component') {
    return true;
  }
  const resolution = resolveComponent(node.component.component_id, node.component.version);
  if (!resolution.ok) {
    return false;
  }
  return resolution.entry.manifest.capabilities.includes('container');
}

export function labelForLayoutNode(node: LayoutNode): string {
  if (node.type === 'component') {
    return `${node.component.component_id}@${node.component.version}`;
  }
  return `布局 ${node.type}`;
}

interface WalkContext {
  document: UiDefinition;
  nodes: Map<string, DesignerNodeInfo>;
}

function walkLayoutNode(
  ctx: WalkContext,
  node: LayoutNode,
  viewId: string,
  viewIndex: number,
  parentId: string,
  path: string,
): string {
  const nodeId = node.id ?? `${path}#anon`;
  const childInfos: string[] = [];
  const info: DesignerNodeInfo = {
    nodeId,
    kind: node.type === 'component' ? 'component' : 'layout',
    label: labelForLayoutNode(node),
    parentId,
    childIds: childInfos,
    viewId,
    path,
    layoutNode: node,
    ...(node.type === 'component'
      ? {
          componentId: node.component.component_id,
          componentVersion: node.component.version,
        }
      : {}),
  };
  if (!ctx.nodes.has(nodeId)) {
    ctx.nodes.set(nodeId, info);
  }
  const children = node.type === 'component' ? node.component.children ?? [] : node.children;
  const childPathBase = node.type === 'component' ? 'component/children' : 'children';
  for (const [index, child] of children.entries()) {
    const childId = walkLayoutNode(
      ctx,
      child,
      viewId,
      viewIndex,
      nodeId,
      `${path}/${childPathBase}/${index}`,
    );
    childInfos.push(childId);
  }
  return nodeId;
}

export function collectDesignerNodes(document: UiDefinition): Map<string, DesignerNodeInfo> {
  const ctx: WalkContext = { document, nodes: new Map<string, DesignerNodeInfo>() };
  const views = Array.isArray(document.views) ? document.views : [];
  const pageChildren: string[] = [];
  ctx.nodes.set(PAGE_NODE_ID, {
    nodeId: PAGE_NODE_ID,
    kind: 'page',
    label: document.title || document.page_id,
    parentId: null,
    childIds: pageChildren,
    path: '',
  });
  for (const [viewIndex, view] of views.entries()) {
    if (!view || typeof view !== 'object') {
      continue;
    }
    const viewNid = viewNodeId(view.view_id);
    pageChildren.push(viewNid);
    const viewInfo: DesignerNodeInfo = {
      nodeId: viewNid,
      kind: 'view',
      label: view.title || view.view_id,
      parentId: PAGE_NODE_ID,
      childIds: [],
      viewId: view.view_id,
      path: `/views/${viewIndex}`,
      view,
    };
    ctx.nodes.set(viewNid, viewInfo);
    if (view.layout && typeof view.layout === 'object') {
      const rootId = walkLayoutNode(ctx, view.layout, view.view_id, viewIndex, viewNid, `/views/${viewIndex}/layout`);
      viewInfo.childIds.push(rootId);
    }
  }
  return ctx.nodes;
}

export function getNodeInfo(document: UiDefinition, nodeId: string | null | undefined): DesignerNodeInfo | undefined {
  if (!nodeId) {
    return undefined;
  }
  return collectDesignerNodes(document).get(nodeId);
}

export function getParentNodeId(document: UiDefinition, nodeId: string | null | undefined): string | null {
  return getNodeInfo(document, nodeId)?.parentId ?? null;
}

export function getChildNodeIds(document: UiDefinition, nodeId: string | null | undefined): string[] {
  return [...(getNodeInfo(document, nodeId)?.childIds ?? [])];
}

function locateInLayout(
  node: LayoutNode,
  nodeId: string,
  viewId: string,
  path: string,
  parentId: string,
  parentNodeId: string | null,
  parentChildrenPath: string | null,
  indexInParent: number | null,
): NodeLocation | undefined {
  if (node.id === nodeId) {
    const childPtr = childrenPointerForNode(node, path);
    return {
      nodeId,
      node,
      path,
      parentId,
      viewId,
      indexInParent,
      parentChildrenPath,
      parentNodeId,
      childrenPath: childPtr.path,
      children: childPtr.array ?? null,
      container: canContainLayoutNode(node),
    };
  }
  const isComponent = node.type === 'component';
  const children = isComponent ? node.component.children ?? [] : node.children;
  const childPathBase = isComponent ? 'component/children' : 'children';
  for (const [index, child] of children.entries()) {
    const found = locateInLayout(
      child,
      nodeId,
      viewId,
      `${path}/${childPathBase}/${index}`,
      node.id ?? parentId,
      node.id ?? parentNodeId,
      `${path}/${childPathBase}`,
      index,
    );
    if (found) {
      return found;
    }
  }
  return undefined;
}

export function locateLayoutNode(document: UiDefinition, nodeId: string): NodeLocation | undefined {
  const views = Array.isArray(document.views) ? document.views : [];
  for (const [viewIndex, view] of views.entries()) {
    if (!view || !view.layout) {
      continue;
    }
    const found = locateInLayout(
      view.layout,
      nodeId,
      view.view_id,
      `/views/${viewIndex}/layout`,
      viewNodeId(view.view_id),
      null,
      null,
      null,
    );
    if (found) {
      return found;
    }
  }
  return undefined;
}

export function resolveTargetContainer(
  document: UiDefinition,
  parentId: string,
):
  | { ok: true; target: TargetContainer }
  | { ok: false; code: string; message: string } {
  if (isViewNodeId(parentId)) {
    const viewId = viewIdFromNodeId(parentId);
    const views = Array.isArray(document.views) ? document.views : [];
    const viewIndex = views.findIndex((view) => view && view.view_id === viewId);
    if (viewIndex < 0) {
      return { ok: false, code: 'VIEW_NOT_FOUND', message: `视图 ${viewId} 不存在` };
    }
    const view = views[viewIndex];
    if (!view || !view.layout) {
      return { ok: false, code: 'INVALID_PARENT', message: `视图 ${viewId} 缺少根布局` };
    }
    const rootPath = `/views/${viewIndex}/layout`;
    const childPtr = childrenPointerForNode(view.layout, rootPath);
    const container = canContainLayoutNode(view.layout);
    return {
      ok: true,
      target: {
        parentId,
        containerNodeId: view.layout.id ?? '',
        viewId,
        arrayPath: childPtr.path,
        arrayExists: Array.isArray(childPtr.array),
        length: childPtr.array?.length ?? 0,
        container,
        isRoot: true,
      },
    };
  }
  const loc = locateLayoutNode(document, parentId);
  if (!loc) {
    return { ok: false, code: 'NODE_NOT_FOUND', message: `父节点 ${parentId} 不存在` };
  }
  if (!loc.container || !loc.childrenPath) {
    return { ok: false, code: 'INVALID_PARENT', message: `节点 ${parentId} 不能包含子节点` };
  }
  return {
    ok: true,
    target: {
      parentId,
      containerNodeId: loc.nodeId,
      viewId: loc.viewId,
      arrayPath: loc.childrenPath,
      arrayExists: loc.children !== null,
      length: loc.children?.length ?? 0,
      container: true,
      isRoot: loc.indexInParent === null,
    },
  };
}

export function isDescendantNode(document: UiDefinition, ancestorNodeId: string, candidateNodeId: string): boolean {
  if (ancestorNodeId === candidateNodeId) {
    return true;
  }
  const nodes = collectDesignerNodes(document);
  let current = nodes.get(candidateNodeId);
  while (current && current.parentId) {
    if (current.parentId === ancestorNodeId) {
      return true;
    }
    current = nodes.get(current.parentId);
  }
  return false;
}

export function collectNodeIds(document: UiDefinition): Set<string> {
  const ids = new Set<string>();
  const visit = (node: LayoutNode): void => {
    if (typeof node.id === 'string' && node.id.length > 0) {
      ids.add(node.id);
    }
    if (node.type === 'component') {
      for (const child of node.component.children ?? []) {
        visit(child);
      }
    } else {
      for (const child of node.children) {
        visit(child);
      }
    }
  };
  const views = Array.isArray(document.views) ? document.views : [];
  for (const view of views) {
    if (view && view.layout) {
      visit(view.layout);
    }
  }
  if (document.layout) {
    visit(document.layout);
  }
  return ids;
}

export function generateUniqueNodeId(document: UiDefinition, prefix = 'node'): string {
  const used = collectNodeIds(document);
  let counter = used.size + 1;
  let candidate = `${prefix}_${counter}`;
  while (used.has(candidate)) {
    counter += 1;
    candidate = `${prefix}_${counter}`;
  }
  return candidate;
}

function nextIdFromSet(used: Set<string>, prefix: string): string {
  let counter = used.size + 1;
  let candidate = `${prefix}_${counter}`;
  while (used.has(candidate)) {
    counter += 1;
    candidate = `${prefix}_${counter}`;
  }
  used.add(candidate);
  return candidate;
}

function cloneLayoutNodeWithNewIds(node: LayoutNode, used: Set<string>): LayoutNode {
  const cloned = deepClone(node);
  const prefix = cloned.type === 'component' ? 'component' : cloned.type;
  cloned.id = nextIdFromSet(used, prefix);
  if (cloned.type === 'component') {
    if (Array.isArray(cloned.component.children)) {
      cloned.component.children = cloned.component.children.map((child) => cloneLayoutNodeWithNewIds(child, used));
    }
  } else {
    cloned.children = cloned.children.map((child) => cloneLayoutNodeWithNewIds(child, used));
  }
  return cloned;
}

export function cloneNodeWithNewIds(node: LayoutNode, document: UiDefinition): LayoutNode {
  const used = collectNodeIds(document);
  return cloneLayoutNodeWithNewIds(node, used);
}

function ensureIdsInLayout(node: LayoutNode, used: Set<string>, fallbackPrefix: string): void {
  if (typeof node.id !== 'string' || node.id.length === 0) {
    node.id = nextIdFromSet(used, fallbackPrefix);
  } else {
    used.add(node.id);
  }
  if (node.type === 'component') {
    if (Array.isArray(node.component.children)) {
      for (const child of node.component.children) {
        ensureIdsInLayout(child, used, 'component');
      }
    }
    return;
  }
  for (const child of node.children) {
    ensureIdsInLayout(child, used, node.type);
  }
}

/**
 * 规范化设计器文档：深拷贝并确保所有布局节点拥有唯一 id（不改动已有 id）。
 */
export function normalizeDocument(input: UiDefinition): UiDefinition {
  const doc = deepClone(input);
  const used = new Set<string>();
  const views = Array.isArray(doc.views) ? doc.views : [];
  for (const view of views) {
    if (view && view.layout) {
      ensureIdsInLayout(view.layout, used, `view_${view.view_id}_root`);
    }
  }
  if (doc.layout && typeof doc.layout === 'object') {
    ensureIdsInLayout(doc.layout, used, 'page_root');
  }
  return doc;
}

export interface BlankDocumentOptions {
  page_id?: string;
  title?: string;
  routePath?: string;
  viewId?: string;
}

export function createViewDefinition(
  viewId: string,
  options: { title?: string; layout?: LayoutNode } = {},
): ViewDefinition {
  const layout: LayoutNode =
    options.layout ??
    ({
      id: `view_${viewId}_root`,
      type: 'stack',
      props: { direction: 'vertical', gap: 16, padding: 16 },
      children: [],
    } as LayoutNode);
  return {
    view_id: viewId,
    ...(options.title !== undefined ? { title: options.title } : {}),
    layout,
  };
}

/**
 * 空白页面初始化：至少一个 View 与根 layout stack，且顶层 layout 同样合法。
 */
export function createBlankDocument(options: BlankDocumentOptions = {}): UiDefinition {
  const pageId = options.page_id ?? 'untitled_page';
  const title = options.title ?? '未命名页面';
  const routePath = options.routePath ?? '/untitled-page';
  const viewId = options.viewId ?? 'main_view';
  return {
    schema_version: UI_SCHEMA_VERSION,
    page_id: pageId,
    title,
    version: 1,
    route: { path: routePath },
    views: [createViewDefinition(viewId, { title: '主视图' })],
    layout: {
      id: 'page_root',
      type: 'stack',
      props: { direction: 'vertical', gap: 16, padding: 16 },
      children: [],
    },
    interactions: [],
    presentation: { theme: 'default', density: 'comfortable' },
  };
}

export function getActiveView(document: UiDefinition, activeViewId?: string | null): ViewDefinition | undefined {
  const views = Array.isArray(document.views) ? document.views : [];
  if (activeViewId) {
    const matched = views.find((view) => view && view.view_id === activeViewId);
    if (matched) {
      return matched;
    }
  }
  return views.find((view) => view && typeof view === 'object');
}

export function listLayoutNodes(document: UiDefinition): Array<{ node: LayoutNode; path: string; viewId?: string }> {
  const result: Array<{ node: LayoutNode; path: string; viewId?: string }> = [];
  const visit = (node: LayoutNode, path: string, viewId?: string): void => {
    result.push({ node, path, ...(viewId ? { viewId } : {}) });
    if (node.type === 'component') {
      for (const [index, child] of (node.component.children ?? []).entries()) {
        visit(child, `${path}/component/children/${index}`, viewId);
      }
    } else {
      for (const [index, child] of node.children.entries()) {
        visit(child, `${path}/children/${index}`, viewId);
      }
    }
  };
  const views = Array.isArray(document.views) ? document.views : [];
  for (const [viewIndex, view] of views.entries()) {
    if (view && view.layout) {
      visit(view.layout, `/views/${viewIndex}/layout`, view.view_id);
    }
  }
  if (document.layout && typeof document.layout === 'object') {
    visit(document.layout, '/layout');
  }
  return result;
}

export function findInteractionIndex(document: UiDefinition, interactionId: string): number {
  const interactions: InteractionDefinition[] = Array.isArray(document.interactions) ? document.interactions : [];
  return interactions.findIndex((item) => item && item.interaction_id === interactionId);
}

export function componentReferenceOf(node: LayoutNode): ComponentReference | undefined {
  return node.type === 'component' ? node.component : undefined;
}

export type LayoutNodeProps = StackProps | GridProps | FlexProps;

export function isLayoutContainerNode(node: LayoutNode): node is LayoutContainerNode {
  return node.type === 'stack' || node.type === 'grid' || node.type === 'flex';
}
