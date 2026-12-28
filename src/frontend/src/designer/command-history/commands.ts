import type {
  Diagnostic,
  InteractionDefinition,
  LayoutNode,
  UiDefinition,
  ViewDefinition,
} from '../../shared/contracts';
import { FORBIDDEN_FIELD_NAMES } from '../../shared/contracts';
import {
  PAGE_NODE_ID,
  cloneNodeWithNewIds,
  collectNodeIds,
  deepClone,
  findInteractionIndex,
  generateUniqueNodeId,
  isDescendantNode,
  locateLayoutNode,
  normalizeDocument,
  resolveTargetContainer,
  viewNodeId,
} from '../workbench/document-utils';
import type {
  AddInteractionPayload,
  AddNodePayload,
  AddViewPayload,
  CommandPlan,
  DesignerCommand,
  DesignerCommandKind,
  DuplicateNodePayload,
  MoveNodePayload,
  RemoveInteractionPayload,
  RemoveNodePayload,
  RemoveViewPayload,
  UpdateInteractionPayload,
  UpdateLayoutPropsPayload,
  UpdateNodePropsPayload,
  UpdatePagePropsPayload,
  UpdateViewPropsPayload,
} from './types';

const NODE_ID_PATTERN = /^[a-zA-Z][a-zA-Z0-9_-]{0,99}$/;
const VIEW_ID_PATTERN = /^[a-z][a-z0-9_]{0,99}$/;
const INTERACTION_ID_PATTERN = /^[a-z][a-z0-9_]{0,99}$/;
const PAGE_PROPS_KEYS = [
  'title',
  'description',
  'route',
  'navigation',
  'presentation',
  'context',
  'application_id',
] as const;
const VIEW_PROPS_KEYS = ['title', 'description', 'data_source', 'context'] as const;

const SOURCE_CODE_PATTERN =
  /(export\s+default|<template[\s>]|<\/template>|<script[\s>]|new\s+Function\s*\(|\beval\s*\(|=>\s*\{|\bfunction\s*\([^)]*\)\s*\{)/i;

function commandError(code: string, message: string, path = ''): Diagnostic {
  return { severity: 'error', code, message, path, source: 'designer-command' };
}

function failure(code: string, message: string, path = ''): CommandPlan {
  return { ok: false, diagnostics: [commandError(code, message, path)] };
}

/**
 * 扫描禁止字段名（script/eval/sql/vue 源码等）以及明显源码字符串。
 */
export function scanForbiddenDesignerContent(value: unknown, path = ''): Diagnostic[] {
  const diagnostics: Diagnostic[] = [];
  const visit = (current: unknown, currentPath: string): void => {
    if (typeof current === 'string') {
      if (SOURCE_CODE_PATTERN.test(current)) {
        diagnostics.push(
          commandError('FORBIDDEN_SOURCE_CODE', '设计器禁止保存可执行源码/脚本字符串', currentPath),
        );
      }
      return;
    }
    if (Array.isArray(current)) {
      for (const [index, item] of current.entries()) {
        visit(item, `${currentPath}/${index}`);
      }
      return;
    }
    if (typeof current === 'object' && current !== null) {
      for (const [key, child] of Object.entries(current as Record<string, unknown>)) {
        const childPath = `${currentPath}/${key}`;
        if (FORBIDDEN_FIELD_NAMES.has(key.toLowerCase())) {
          diagnostics.push(commandError('FORBIDDEN_FIELD', `禁止的字段 ${key}`, childPath));
        }
        visit(child, childPath);
      }
    }
  };
  visit(value, path);
  return diagnostics;
}

function hasForbiddenContent(value: unknown, path = ''): CommandPlan | null {
  const diagnostics = scanForbiddenDesignerContent(value, path);
  if (diagnostics.length === 0) {
    return null;
  }
  return { ok: false, diagnostics };
}

function validateNodeIdsForInsert(document: UiDefinition, node: LayoutNode): Diagnostic | null {
  const existing = collectNodeIds(document);
  const visit = (current: LayoutNode): Diagnostic | null => {
    if (typeof current.id === 'string' && current.id.length > 0) {
      if (!NODE_ID_PATTERN.test(current.id)) {
        return commandError('INVALID_FORMAT', `节点 id 格式不合法：${current.id}`, '/id');
      }
      if (existing.has(current.id)) {
        return commandError('DUPLICATE_NODE_ID', `节点 id 重复：${current.id}`, '/id');
      }
      existing.add(current.id);
    }
    const children = current.type === 'component' ? current.component.children ?? [] : current.children;
    for (const child of children) {
      const nested = visit(child);
      if (nested) {
        return nested;
      }
    }
    return null;
  };
  const result = visit(node);
  if (result) {
    return result;
  }
  return null;
}

function planAddNode(document: UiDefinition, payload: AddNodePayload): CommandPlan {
  const targetResult = resolveTargetContainer(document, payload.parentId);
  if (!targetResult.ok) {
    return failure(targetResult.code, targetResult.message, '/parentId');
  }
  const target = targetResult.target;
  if (!target.container) {
    return failure('INVALID_PARENT', `节点 ${payload.parentId} 不是可容纳子节点的容器`, '/parentId');
  }
  const rawNode: unknown = payload.node;
  if (rawNode === null || typeof rawNode !== 'object' || Array.isArray(rawNode)) {
    return failure('INVALID_NODE', '待添加节点必须为对象', '/node');
  }
  const rawType = (rawNode as Record<string, unknown>)['type'];
  if (rawType !== 'stack' && rawType !== 'grid' && rawType !== 'flex' && rawType !== 'component') {
    return failure('INVALID_LAYOUT_TYPE', `不支持的布局节点类型：${String(rawType)}`, '/node/type');
  }
  const node = deepClone(rawNode as LayoutNode);
  if (node.type === 'component') {
    const ref = node.component;
    if (!ref || typeof ref.component_id !== 'string' || typeof ref.version !== 'string') {
      return failure('INVALID_COMPONENT_REFERENCE', '组件节点必须提供 component_id 与 version', '/node/component');
    }
  }
  const forbidden = hasForbiddenContent(node, '/node');
  if (forbidden) {
    return forbidden;
  }
  if (typeof node.id !== 'string' || node.id.length === 0) {
    node.id = generateUniqueNodeId(document, node.type === 'component' ? 'component' : node.type);
  }
  const duplicate = validateNodeIdsForInsert(document, node);
  if (duplicate) {
    return { ok: false, diagnostics: [duplicate] };
  }
  const index = payload.index ?? target.length;
  if (!Number.isInteger(index) || index < 0 || index > target.length) {
    return failure('INVALID_INDEX', `插入索引越界：${index}`, '/index');
  }
  const insertedId = node.id;
  if (!target.arrayExists) {
    if (index !== 0) {
      return failure('INVALID_INDEX', '目标容器尚无子节点数组，索引只能为 0', '/index');
    }
    return {
      ok: true,
      patches: [{ op: 'add', path: target.arrayPath, value: [node] }],
      inversePatches: [{ op: 'remove', path: target.arrayPath }],
      selectNodeId: insertedId,
    };
  }
  return {
    ok: true,
    patches: [{ op: 'add', path: `${target.arrayPath}/${index}`, value: node }],
    inversePatches: [{ op: 'remove', path: `${target.arrayPath}/${index}` }],
    selectNodeId: insertedId,
  };
}

function planRemoveNode(document: UiDefinition, payload: RemoveNodePayload): CommandPlan {
  const loc = locateLayoutNode(document, payload.nodeId);
  if (!loc) {
    return failure('NODE_NOT_FOUND', `节点 ${payload.nodeId} 不存在`);
  }
  if (loc.parentChildrenPath === null || loc.indexInParent === null) {
    return failure('CANNOT_REMOVE_ROOT', '不能删除视图根布局节点');
  }
  const nodePath = `${loc.parentChildrenPath}/${loc.indexInParent}`;
  return {
    ok: true,
    patches: [{ op: 'remove', path: nodePath }],
    inversePatches: [{ op: 'add', path: nodePath, value: deepClone(loc.node) }],
    selectNodeId: loc.parentId,
  };
}

function planMoveNode(document: UiDefinition, payload: MoveNodePayload): CommandPlan {
  const targetParentId = payload.targetParentId ?? payload.parentId;
  if (!targetParentId) {
    return failure('MISSING_TARGET_PARENT', 'MoveNode 必须提供 targetParentId');
  }
  const loc = locateLayoutNode(document, payload.nodeId);
  if (!loc) {
    return failure('NODE_NOT_FOUND', `节点 ${payload.nodeId} 不存在`);
  }
  if (loc.parentChildrenPath === null || loc.indexInParent === null) {
    return failure('CANNOT_MOVE_ROOT', '不能移动视图根布局节点');
  }
  const targetResult = resolveTargetContainer(document, targetParentId);
  if (!targetResult.ok) {
    return failure(targetResult.code, targetResult.message, '/targetParentId');
  }
  const target = targetResult.target;
  if (!target.container) {
    return failure('INVALID_PARENT', `目标节点 ${targetParentId} 不是可容纳子节点的容器`, '/targetParentId');
  }
  if (isDescendantNode(document, payload.nodeId, target.containerNodeId)) {
    return failure('LAYOUT_CYCLE_DETECTED', '不能把节点移动到自身或其子孙容器中', '/targetParentId');
  }
  const sourceArrayPath = loc.parentChildrenPath;
  const sourceIndex = loc.indexInParent;
  const sourceNodePath = `${sourceArrayPath}/${sourceIndex}`;
  const sameArray = sourceArrayPath === target.arrayPath;
  const availableLength = sameArray ? target.length - 1 : target.length;
  const finalIndex = payload.index ?? availableLength;
  if (!Number.isInteger(finalIndex) || finalIndex < 0 || finalIndex > availableLength) {
    return failure('INVALID_INDEX', `移动目标索引越界：${finalIndex}`, '/index');
  }
  if (!target.arrayExists) {
    if (!sameArray && finalIndex !== 0) {
      return failure('INVALID_INDEX', '目标容器尚无子节点数组，索引只能为 0', '/index');
    }
    return {
      ok: true,
      patches: [
        { op: 'remove', path: sourceNodePath },
        { op: 'add', path: target.arrayPath, value: [deepClone(loc.node)] },
      ],
      inversePatches: [
        { op: 'remove', path: target.arrayPath },
        { op: 'add', path: sourceNodePath, value: deepClone(loc.node) },
      ],
      selectNodeId: payload.nodeId,
    };
  }
  const targetNodePath = `${target.arrayPath}/${finalIndex}`;
  return {
    ok: true,
    patches: [
      { op: 'remove', path: sourceNodePath },
      { op: 'add', path: targetNodePath, value: deepClone(loc.node) },
    ],
    inversePatches: [
      { op: 'remove', path: targetNodePath },
      { op: 'add', path: sourceNodePath, value: deepClone(loc.node) },
    ],
    selectNodeId: payload.nodeId,
  };
}

function planDuplicateNode(document: UiDefinition, payload: DuplicateNodePayload): CommandPlan {
  const loc = locateLayoutNode(document, payload.nodeId);
  if (!loc) {
    return failure('NODE_NOT_FOUND', `节点 ${payload.nodeId} 不存在`);
  }
  if (loc.parentChildrenPath === null || loc.indexInParent === null) {
    return failure('CANNOT_DUPLICATE_ROOT', '不能复制视图根布局节点');
  }
  const cloned = cloneNodeWithNewIds(loc.node, document);
  const insertIndex = loc.indexInParent + 1;
  const insertPath = `${loc.parentChildrenPath}/${insertIndex}`;
  return {
    ok: true,
    patches: [{ op: 'add', path: insertPath, value: cloned }],
    inversePatches: [{ op: 'remove', path: insertPath }],
    selectNodeId: cloned.id,
  };
}

function planUpdateNodeProps(document: UiDefinition, payload: UpdateNodePropsPayload): CommandPlan {
  const loc = locateLayoutNode(document, payload.nodeId);
  if (!loc) {
    return failure('NODE_NOT_FOUND', `节点 ${payload.nodeId} 不存在`);
  }
  if (loc.node.type !== 'component') {
    return failure('INVALID_NODE_TYPE', 'UpdateNodeProps 只能用于组件节点', '/nodeId');
  }
  if (!payload.props || typeof payload.props !== 'object' || Array.isArray(payload.props)) {
    return failure('INVALID_PROPS', 'props 必须为对象', '/props');
  }
  const forbidden = hasForbiddenContent(payload.props, '/props');
  if (forbidden) {
    return forbidden;
  }
  const propsPath = `${loc.path}/component/props`;
  const oldProps = loc.node.component.props;
  const newProps = deepClone(payload.props);
  if (oldProps === undefined) {
    return {
      ok: true,
      patches: [{ op: 'add', path: propsPath, value: newProps }],
      inversePatches: [{ op: 'remove', path: propsPath }],
      selectNodeId: payload.nodeId,
    };
  }
  return {
    ok: true,
    patches: [{ op: 'replace', path: propsPath, value: newProps }],
    inversePatches: [{ op: 'replace', path: propsPath, value: deepClone(oldProps) }],
    selectNodeId: payload.nodeId,
  };
}

function planUpdateLayoutProps(document: UiDefinition, payload: UpdateLayoutPropsPayload): CommandPlan {
  const loc = locateLayoutNode(document, payload.nodeId);
  if (!loc) {
    return failure('NODE_NOT_FOUND', `节点 ${payload.nodeId} 不存在`);
  }
  if (loc.node.type === 'component') {
    return failure('INVALID_NODE_TYPE', 'UpdateLayoutProps 只能用于布局节点', '/nodeId');
  }
  if (!payload.props || typeof payload.props !== 'object' || Array.isArray(payload.props)) {
    return failure('INVALID_PROPS', 'props 必须为对象', '/props');
  }
  const forbidden = hasForbiddenContent(payload.props, '/props');
  if (forbidden) {
    return forbidden;
  }
  const propsPath = `${loc.path}/props`;
  const oldProps = loc.node.props;
  const newProps = deepClone(payload.props);
  if (oldProps === undefined) {
    return {
      ok: true,
      patches: [{ op: 'add', path: propsPath, value: newProps }],
      inversePatches: [{ op: 'remove', path: propsPath }],
      selectNodeId: payload.nodeId,
    };
  }
  return {
    ok: true,
    patches: [{ op: 'replace', path: propsPath, value: newProps }],
    inversePatches: [{ op: 'replace', path: propsPath, value: deepClone(oldProps) }],
    selectNodeId: payload.nodeId,
  };
}

function planUpdatePageProps(document: UiDefinition, payload: UpdatePagePropsPayload): CommandPlan {
  if (!payload.props || typeof payload.props !== 'object') {
    return failure('INVALID_PROPS', '页面属性必须为对象', '/props');
  }
  const forbidden = hasForbiddenContent(payload.props, '/props');
  if (forbidden) {
    return forbidden;
  }
  const patches = [];
  const inversePatches = [];
  const record = document as unknown as Record<string, unknown>;
  for (const key of PAGE_PROPS_KEYS) {
    if (!(key in payload.props)) {
      continue;
    }
    const value = payload.props[key];
    if (value === undefined) {
      continue;
    }
    const oldValue = record[key];
    if (oldValue === undefined) {
      patches.push({ op: 'add' as const, path: `/${key}`, value: deepClone(value) });
      inversePatches.push({ op: 'remove' as const, path: `/${key}` });
    } else {
      patches.push({ op: 'replace' as const, path: `/${key}`, value: deepClone(value) });
      inversePatches.push({ op: 'replace' as const, path: `/${key}`, value: deepClone(oldValue) });
    }
  }
  if (patches.length === 0) {
    return { ok: true, patches: [], inversePatches: [], selectNodeId: PAGE_NODE_ID };
  }
  return { ok: true, patches, inversePatches, selectNodeId: PAGE_NODE_ID };
}

function planUpdateViewProps(document: UiDefinition, payload: UpdateViewPropsPayload): CommandPlan {
  const views = Array.isArray(document.views) ? document.views : [];
  const viewIndex = views.findIndex((view) => view && view.view_id === payload.viewId);
  if (viewIndex < 0) {
    return failure('VIEW_NOT_FOUND', `视图 ${payload.viewId} 不存在`);
  }
  if (!payload.props || typeof payload.props !== 'object') {
    return failure('INVALID_PROPS', '视图属性必须为对象', '/props');
  }
  const forbidden = hasForbiddenContent(payload.props, '/props');
  if (forbidden) {
    return forbidden;
  }
  const patches = [];
  const inversePatches = [];
  const view = views[viewIndex];
  if (!view) {
    return failure('VIEW_NOT_FOUND', `视图 ${payload.viewId} 不存在`);
  }
  const record = view as unknown as Record<string, unknown>;
  for (const key of VIEW_PROPS_KEYS) {
    if (!(key in payload.props)) {
      continue;
    }
    const value = payload.props[key];
    const oldValue = record[key];
    const keyPath = `/views/${viewIndex}/${key}`;
    if (value === undefined) {
      if (oldValue !== undefined) {
        patches.push({ op: 'remove' as const, path: keyPath });
        inversePatches.push({ op: 'add' as const, path: keyPath, value: deepClone(oldValue) });
      }
      continue;
    }
    if (oldValue === undefined) {
      patches.push({ op: 'add' as const, path: keyPath, value: deepClone(value) });
      inversePatches.push({ op: 'remove' as const, path: keyPath });
    } else {
      patches.push({ op: 'replace' as const, path: keyPath, value: deepClone(value) });
      inversePatches.push({ op: 'replace' as const, path: keyPath, value: deepClone(oldValue) });
    }
  }
  return { ok: true, patches, inversePatches, selectNodeId: viewNodeId(payload.viewId) };
}

function planAddView(document: UiDefinition, payload: AddViewPayload): CommandPlan {
  const view = payload.view;
  if (!view || typeof view !== 'object') {
    return failure('INVALID_VIEW', '视图必须为对象', '/view');
  }
  if (typeof view.view_id !== 'string' || !VIEW_ID_PATTERN.test(view.view_id)) {
    return failure('INVALID_FORMAT', 'view_id 格式不合法', '/view/view_id');
  }
  if (!view.layout || typeof view.layout !== 'object') {
    return failure('MISSING_FIELD', '视图缺少 layout', '/view/layout');
  }
  const views = Array.isArray(document.views) ? document.views : [];
  if (views.some((item) => item && item.view_id === view.view_id)) {
    return failure('DUPLICATE_VIEW_ID', `view_id 重复：${view.view_id}`, '/view/view_id');
  }
  const forbidden = hasForbiddenContent(view, '/view');
  if (forbidden) {
    return forbidden;
  }
  const cloned = deepClone(view);
  if (typeof cloned.layout.id !== 'string' || cloned.layout.id.length === 0) {
    cloned.layout.id = generateUniqueNodeId(document, `view_${cloned.view_id}_root`);
  }
  const duplicate = validateNodeIdsForInsert(document, cloned.layout);
  if (duplicate) {
    return { ok: false, diagnostics: [duplicate] };
  }
  const insertIndex = views.length;
  return {
    ok: true,
    patches: [{ op: 'add', path: `/views/${insertIndex}`, value: cloned }],
    inversePatches: [{ op: 'remove', path: `/views/${insertIndex}` }],
    selectNodeId: viewNodeId(cloned.view_id),
  };
}

function planRemoveView(document: UiDefinition, payload: RemoveViewPayload): CommandPlan {
  const views = Array.isArray(document.views) ? document.views : [];
  if (views.length <= 1) {
    return failure('LAST_VIEW', '至少保留一个视图，不能删除最后一个视图');
  }
  const viewIndex = views.findIndex((view) => view && view.view_id === payload.viewId);
  if (viewIndex < 0) {
    return failure('VIEW_NOT_FOUND', `视图 ${payload.viewId} 不存在`);
  }
  const view = views[viewIndex];
  if (!view) {
    return failure('VIEW_NOT_FOUND', `视图 ${payload.viewId} 不存在`);
  }
  return {
    ok: true,
    patches: [{ op: 'remove', path: `/views/${viewIndex}` }],
    inversePatches: [{ op: 'add', path: `/views/${viewIndex}`, value: deepClone(view) }],
    selectNodeId: PAGE_NODE_ID,
  };
}

function planAddInteraction(document: UiDefinition, payload: AddInteractionPayload): CommandPlan {
  const interaction = payload.interaction;
  if (!interaction || typeof interaction !== 'object') {
    return failure('INVALID_INTERACTION', '交互必须为对象', '/interaction');
  }
  if (typeof interaction.interaction_id !== 'string' || !INTERACTION_ID_PATTERN.test(interaction.interaction_id)) {
    return failure('INVALID_FORMAT', 'interaction_id 格式不合法', '/interaction/interaction_id');
  }
  const forbidden = hasForbiddenContent(interaction, '/interaction');
  if (forbidden) {
    return forbidden;
  }
  if (findInteractionIndex(document, interaction.interaction_id) >= 0) {
    return failure(
      'DUPLICATE_INTERACTION_ID',
      `interaction_id 重复：${interaction.interaction_id}`,
      '/interaction/interaction_id',
    );
  }
  const interactions = Array.isArray(document.interactions) ? document.interactions : [];
  if (!Array.isArray(document.interactions)) {
    return {
      ok: true,
      patches: [{ op: 'add', path: '/interactions', value: [deepClone(interaction)] }],
      inversePatches: [{ op: 'remove', path: '/interactions' }],
    };
  }
  const index = interactions.length;
  return {
    ok: true,
    patches: [{ op: 'add', path: `/interactions/${index}`, value: deepClone(interaction) }],
    inversePatches: [{ op: 'remove', path: `/interactions/${index}` }],
  };
}

function planUpdateInteraction(document: UiDefinition, payload: UpdateInteractionPayload): CommandPlan {
  const index = findInteractionIndex(document, payload.interactionId);
  if (index < 0) {
    return failure('INTERACTION_NOT_FOUND', `交互 ${payload.interactionId} 不存在`);
  }
  const interaction: InteractionDefinition | undefined = document.interactions?.[index];
  if (!interaction) {
    return failure('INTERACTION_NOT_FOUND', `交互 ${payload.interactionId} 不存在`);
  }
  if (!payload.interaction || typeof payload.interaction !== 'object') {
    return failure('INVALID_INTERACTION', '交互必须为对象', '/interaction');
  }
  const forbidden = hasForbiddenContent(payload.interaction, '/interaction');
  if (forbidden) {
    return forbidden;
  }
  return {
    ok: true,
    patches: [{ op: 'replace', path: `/interactions/${index}`, value: deepClone(payload.interaction) }],
    inversePatches: [{ op: 'replace', path: `/interactions/${index}`, value: deepClone(interaction) }],
  };
}

function planRemoveInteraction(document: UiDefinition, payload: RemoveInteractionPayload): CommandPlan {
  const index = findInteractionIndex(document, payload.interactionId);
  if (index < 0) {
    return failure('INTERACTION_NOT_FOUND', `交互 ${payload.interactionId} 不存在`);
  }
  const interaction = document.interactions?.[index];
  if (!interaction) {
    return failure('INTERACTION_NOT_FOUND', `交互 ${payload.interactionId} 不存在`);
  }
  return {
    ok: true,
    patches: [{ op: 'remove', path: `/interactions/${index}` }],
    inversePatches: [{ op: 'add', path: `/interactions/${index}`, value: deepClone(interaction) }],
  };
}

/**
 * 将 DesignerCommand 规划为增量 Patch 与逆 Patch，不修改原文档。
 */
export function planDesignerCommand(document: UiDefinition, command: DesignerCommand): CommandPlan {
  const normalized = normalizeDocument(document);
  switch (command.kind) {
    case 'AddNode':
      return planAddNode(normalized, command.payload);
    case 'RemoveNode':
      return planRemoveNode(normalized, command.payload);
    case 'MoveNode':
      return planMoveNode(normalized, command.payload);
    case 'DuplicateNode':
      return planDuplicateNode(normalized, command.payload);
    case 'UpdateNodeProps':
      return planUpdateNodeProps(normalized, command.payload);
    case 'UpdateLayoutProps':
      return planUpdateLayoutProps(normalized, command.payload);
    case 'UpdatePageProps':
      return planUpdatePageProps(normalized, command.payload);
    case 'UpdateViewProps':
      return planUpdateViewProps(normalized, command.payload);
    case 'AddView':
      return planAddView(normalized, command.payload);
    case 'RemoveView':
      return planRemoveView(normalized, command.payload);
    case 'AddInteraction':
      return planAddInteraction(normalized, command.payload);
    case 'UpdateInteraction':
      return planUpdateInteraction(normalized, command.payload);
    case 'RemoveInteraction':
      return planRemoveInteraction(normalized, command.payload);
    default: {
      const unknownKind = (command as unknown as { kind?: string }).kind ?? 'unknown';
      return failure('UNKNOWN_COMMAND', `未知的设计器命令：${unknownKind}`);
    }
  }
}

let commandCounter = 0;

export function nextCommandId(prefix = 'cmd'): string {
  commandCounter += 1;
  return `${prefix}_${Date.now().toString(36)}_${commandCounter}`;
}

export function createDesignerCommand<K extends DesignerCommandKind>(
  kind: K,
  payload: Extract<DesignerCommand, { kind: K }>['payload'],
  options: { commandId?: string; label?: string; timestamp?: number } = {},
): Extract<DesignerCommand, { kind: K }> {
  return {
    commandId: options.commandId ?? nextCommandId(),
    kind,
    payload,
    ...(options.label ? { label: options.label } : {}),
    ...(options.timestamp !== undefined ? { timestamp: options.timestamp } : {}),
  } as Extract<DesignerCommand, { kind: K }>;
}

export function createAddNodeCommand(payload: AddNodePayload, options?: { commandId?: string; label?: string }) {
  return createDesignerCommand('AddNode', payload, options);
}

export function createRemoveNodeCommand(payload: RemoveNodePayload, options?: { commandId?: string; label?: string }) {
  return createDesignerCommand('RemoveNode', payload, options);
}

export function createMoveNodeCommand(payload: MoveNodePayload, options?: { commandId?: string; label?: string }) {
  return createDesignerCommand('MoveNode', payload, options);
}

export function createDuplicateNodeCommand(
  payload: DuplicateNodePayload,
  options?: { commandId?: string; label?: string },
) {
  return createDesignerCommand('DuplicateNode', payload, options);
}

export function createUpdateNodePropsCommand(
  payload: UpdateNodePropsPayload,
  options?: { commandId?: string; label?: string },
) {
  return createDesignerCommand('UpdateNodeProps', payload, options);
}

export function createUpdateLayoutPropsCommand(
  payload: UpdateLayoutPropsPayload,
  options?: { commandId?: string; label?: string },
) {
  return createDesignerCommand('UpdateLayoutProps', payload, options);
}

export function createUpdatePagePropsCommand(
  payload: UpdatePagePropsPayload,
  options?: { commandId?: string; label?: string },
) {
  return createDesignerCommand('UpdatePageProps', payload, options);
}

export function createUpdateViewPropsCommand(
  payload: UpdateViewPropsPayload,
  options?: { commandId?: string; label?: string },
) {
  return createDesignerCommand('UpdateViewProps', payload, options);
}

export function createAddViewCommand(payload: AddViewPayload, options?: { commandId?: string; label?: string }) {
  return createDesignerCommand('AddView', payload, options);
}

export function createRemoveViewCommand(payload: RemoveViewPayload, options?: { commandId?: string; label?: string }) {
  return createDesignerCommand('RemoveView', payload, options);
}

export function createAddInteractionCommand(
  payload: AddInteractionPayload,
  options?: { commandId?: string; label?: string },
) {
  return createDesignerCommand('AddInteraction', payload, options);
}

export function createUpdateInteractionCommand(
  payload: UpdateInteractionPayload,
  options?: { commandId?: string; label?: string },
) {
  return createDesignerCommand('UpdateInteraction', payload, options);
}

export function createRemoveInteractionCommand(
  payload: RemoveInteractionPayload,
  options?: { commandId?: string; label?: string },
) {
  return createDesignerCommand('RemoveInteraction', payload, options);
}

export function commandLabel(command: DesignerCommand): string {
  if (command.label) {
    return command.label;
  }
  switch (command.kind) {
    case 'AddNode':
      return '添加节点';
    case 'RemoveNode':
      return '删除节点';
    case 'MoveNode':
      return '移动节点';
    case 'DuplicateNode':
      return '复制节点';
    case 'UpdateNodeProps':
      return '更新组件属性';
    case 'UpdateLayoutProps':
      return '更新布局属性';
    case 'UpdatePageProps':
      return '更新页面属性';
    case 'UpdateViewProps':
      return '更新视图属性';
    case 'AddView':
      return '添加视图';
    case 'RemoveView':
      return '删除视图';
    case 'AddInteraction':
      return '添加交互';
    case 'UpdateInteraction':
      return '更新交互';
    case 'RemoveInteraction':
      return '删除交互';
    default:
      return '未知命令';
  }
}

export function isViewDefinition(value: unknown): value is ViewDefinition {
  return typeof value === 'object' && value !== null && typeof (value as { view_id?: unknown }).view_id === 'string';
}
