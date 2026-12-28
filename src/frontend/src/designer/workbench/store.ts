import type { Diagnostic, UiDefinition } from '../../shared/contracts';
import {
  applyPatchesToDocument,
} from '../command-history/patches';
import { commandLabel, planDesignerCommand } from '../command-history/commands';
import { CommandHistory } from '../command-history/history';
import type {
  CommandExecutionResult,
  CommandHistoryState,
  DesignerCommand,
  DesignerPatch,
} from '../command-history/types';
import {
  PAGE_NODE_ID,
  collectDesignerNodes,
  createBlankDocument,
  deepClone,
  getActiveView,
  getChildNodeIds,
  getNodeInfo,
  getParentNodeId,
  isViewNodeId,
  normalizeDocument,
  viewIdFromNodeId,
} from './document-utils';
import type { DesignerNodeInfo } from './document-utils';

export type DesignerMode = 'business' | 'professional';

export interface SaveConflict {
  code: 'REVISION_CONFLICT';
  message: string;
  base_revision: number;
  server_revision?: number;
  details?: unknown;
}

export interface SaveError {
  code: string;
  message: string;
  details?: unknown;
}

export type SaveFnResponse =
  | { ok?: true; revision: number; document?: UiDefinition }
  | { ok: false; status?: number; code?: string; message?: string; revision?: number; server_revision?: number; details?: unknown }
  | { conflict: true; message?: string; server_revision?: number; revision?: number; details?: unknown }
  | { status: 409; message?: string; server_revision?: number; revision?: number; details?: unknown };

export type SaveFn = (
  document: UiDefinition,
  baseRevision: number,
) => Promise<SaveFnResponse> | SaveFnResponse;

export type SaveOutcome =
  | { ok: true; revision: number }
  | { ok: false; conflict: SaveConflict }
  | { ok: false; error: SaveError };

export interface DesignerState {
  document: UiDefinition;
  base_revision: number;
  selectedNodeId: string | null;
  selectedPropertyPath: string | null;
  mode: DesignerMode;
  dirty: boolean;
  activeViewId: string;
  lastConflict: SaveConflict | null;
  lastSaveError: string | null;
  canUndo: boolean;
  canRedo: boolean;
  undoCount: number;
  redoCount: number;
}

export interface DesignerStoreOptions {
  document?: UiDefinition;
  revision?: number;
  mode?: DesignerMode;
  historyLimit?: number;
}

export type DesignerStateListener = (state: DesignerState) => void;

function isRecord(value: unknown): value is Record<string, unknown> {
  return typeof value === 'object' && value !== null && !Array.isArray(value);
}

function extractConflict(value: unknown, baseRevision: number): SaveConflict | null {
  if (!isRecord(value)) {
    return null;
  }
  const nested = value['response'];
  const nestedStatus = isRecord(nested) && typeof nested['status'] === 'number' ? nested['status'] : undefined;
  const directStatus =
    typeof value['status'] === 'number'
      ? value['status']
      : typeof value['statusCode'] === 'number'
        ? value['statusCode']
        : undefined;
  const status = directStatus ?? nestedStatus;
  const code = typeof value['code'] === 'string' ? value['code'] : '';
  const isConflict = value['conflict'] === true || status === 409 || /CONFLICT/i.test(code);
  if (!isConflict) {
    return null;
  }
  const serverRevision =
    typeof value['server_revision'] === 'number'
      ? value['server_revision']
      : typeof value['revision'] === 'number'
        ? value['revision']
        : undefined;
  const rawMessage = typeof value['message'] === 'string' ? value['message'] : '';
  const message =
    rawMessage.length > 0
      ? rawMessage
      : `保存冲突：服务端版本已变更（base_revision=${baseRevision}），本地修改未覆盖服务器版本`;
  return {
    code: 'REVISION_CONFLICT',
    message,
    base_revision: baseRevision,
    ...(serverRevision !== undefined ? { server_revision: serverRevision } : {}),
    details: value['details'] ?? value,
  };
}

function resolveActiveViewId(
  document: UiDefinition,
  current: string,
  selectedNodeId: string | null,
): string {
  const views = Array.isArray(document.views) ? document.views : [];
  if (selectedNodeId) {
    if (isViewNodeId(selectedNodeId)) {
      const viewId = viewIdFromNodeId(selectedNodeId);
      if (views.some((view) => view && view.view_id === viewId)) {
        return viewId;
      }
    }
    const info = getNodeInfo(document, selectedNodeId);
    if (info?.viewId && views.some((view) => view && view.view_id === info.viewId)) {
      return info.viewId;
    }
  }
  if (current && views.some((view) => view && view.view_id === current)) {
    return current;
  }
  const first = views.find((view) => view && typeof view === 'object');
  return first?.view_id ?? '';
}

/**
 * 设计器文档状态存储：所有文档修改必须通过 DesignerCommand 或增量 Patch 应用，
 * 支持选中同步、模式切换、Undo/Redo 与带 base_revision 的保存冲突处理。
 */
export class DesignerStore {
  private state: DesignerState;
  private readonly listeners = new Set<DesignerStateListener>();
  private readonly history: CommandHistory;
  private savedSnapshot: string;

  constructor(options: DesignerStoreOptions = {}) {
    const initialDocument = normalizeDocument(options.document ?? createBlankDocument());
    const activeView = getActiveView(initialDocument);
    this.savedSnapshot = JSON.stringify(initialDocument);
    this.history = new CommandHistory(options.historyLimit);
    this.state = {
      document: initialDocument,
      base_revision: options.revision ?? 1,
      selectedNodeId: null,
      selectedPropertyPath: null,
      mode: options.mode ?? 'business',
      dirty: false,
      activeViewId: activeView?.view_id ?? '',
      lastConflict: null,
      lastSaveError: null,
      canUndo: false,
      canRedo: false,
      undoCount: 0,
      redoCount: 0,
    };
  }

  getState(): DesignerState {
    return this.state;
  }

  get document(): UiDefinition {
    return this.state.document;
  }

  getDocument(): UiDefinition {
    return this.state.document;
  }

  get base_revision(): number {
    return this.state.base_revision;
  }

  get selectedNodeId(): string | null {
    return this.state.selectedNodeId;
  }

  get mode(): DesignerMode {
    return this.state.mode;
  }

  get dirty(): boolean {
    return this.state.dirty;
  }

  subscribe(listener: DesignerStateListener): () => void {
    this.listeners.add(listener);
    return () => {
      this.listeners.delete(listener);
    };
  }

  notify(): void {
    for (const listener of this.listeners) {
      listener(this.state);
    }
  }

  private commit(patch: Partial<DesignerState>): void {
    const historyState = this.history.getState();
    this.state = {
      ...this.state,
      ...patch,
      canUndo: historyState.undoStack.length > 0,
      canRedo: historyState.redoStack.length > 0,
      undoCount: historyState.undoStack.length,
      redoCount: historyState.redoStack.length,
    };
    this.notify();
  }

  private isDirtyDocument(document: UiDefinition): boolean {
    return JSON.stringify(document) !== this.savedSnapshot;
  }

  selectNode(nodeId: string | null, propertyPath: string | null = null): void {
    if (nodeId !== null) {
      const info = getNodeInfo(this.state.document, nodeId);
      if (!info) {
        return;
      }
    }
    const activeViewId = resolveActiveViewId(this.state.document, this.state.activeViewId, nodeId);
    this.commit({
      selectedNodeId: nodeId,
      selectedPropertyPath: nodeId === null ? null : propertyPath,
      activeViewId,
    });
  }

  selectProperty(propertyPath: string | null): void {
    this.commit({ selectedPropertyPath: propertyPath });
  }

  setMode(mode: DesignerMode): void {
    if (mode === this.state.mode) {
      return;
    }
    this.commit({ mode });
  }

  getNode(nodeId: string | null | undefined): DesignerNodeInfo | undefined {
    return getNodeInfo(this.state.document, nodeId);
  }

  getParent(nodeId: string | null | undefined): DesignerNodeInfo | undefined {
    const parentId = getParentNodeId(this.state.document, nodeId);
    return parentId ? getNodeInfo(this.state.document, parentId) : undefined;
  }

  getChildren(nodeId: string | null | undefined): DesignerNodeInfo[] {
    const map = collectDesignerNodes(this.state.document);
    const ids = getChildNodeIds(this.state.document, nodeId);
    const result: DesignerNodeInfo[] = [];
    for (const id of ids) {
      const info = map.get(id);
      if (info) {
        result.push(info);
      }
    }
    return result;
  }

  getActiveViewId(): string {
    return this.state.activeViewId;
  }

  getHistoryState(): CommandHistoryState {
    return this.history.getState();
  }

  private applyDocumentChange(
    nextDocument: UiDefinition,
    options: {
      preferredSelection?: string | null;
      propertyPath?: string | null;
      clearPropertyPath?: boolean;
      conflict?: SaveConflict | null;
      error?: string | null;
    } = {},
  ): void {
    const selectionCandidate =
      options.preferredSelection !== undefined ? options.preferredSelection : this.state.selectedNodeId;
    let nextSelection: string | null = null;
    if (selectionCandidate) {
      if (selectionCandidate === PAGE_NODE_ID || getNodeInfo(nextDocument, selectionCandidate)) {
        nextSelection = selectionCandidate;
      } else {
        nextSelection = null;
      }
    }
    const activeViewId = resolveActiveViewId(nextDocument, this.state.activeViewId, nextSelection);
    const propertyPath =
      options.clearPropertyPath || nextSelection !== this.state.selectedNodeId
        ? null
        : options.propertyPath !== undefined
          ? options.propertyPath
          : this.state.selectedPropertyPath;
    this.commit({
      document: nextDocument,
      selectedNodeId: nextSelection,
      selectedPropertyPath: propertyPath,
      activeViewId,
      dirty: this.isDirtyDocument(nextDocument),
      ...(options.conflict !== undefined ? { lastConflict: options.conflict } : {}),
      ...(options.error !== undefined ? { lastSaveError: options.error } : {}),
    });
  }

  /**
   * 应用 JSON Patch 风格增量 Patch（由 store 统一应用，不直接改写底层对象）。
   */
  applyPatch(patches: DesignerPatch | DesignerPatch[]): CommandExecutionResult {
    const list = Array.isArray(patches) ? patches : [patches];
    try {
      const nextDocument = applyPatchesToDocument(this.state.document, list);
      this.applyDocumentChange(nextDocument);
      return { ok: true, patches: list };
    } catch (error) {
      return {
        ok: false,
        diagnostics: [
          {
            severity: 'error',
            code: 'PATCH_APPLY_FAILED',
            message: error instanceof Error ? error.message : String(error),
            source: 'designer-store',
          },
        ],
      };
    }
  }

  dispatch(command: DesignerCommand): CommandExecutionResult {
    const plan = planDesignerCommand(this.state.document, command);
    if (!plan.ok) {
      return { ok: false, diagnostics: plan.diagnostics, command };
    }
    if (plan.patches.length === 0) {
      if (plan.selectNodeId) {
        const info = getNodeInfo(this.state.document, plan.selectNodeId);
        if (info) {
          this.commit({
            selectedNodeId: plan.selectNodeId,
            activeViewId: resolveActiveViewId(this.state.document, this.state.activeViewId, plan.selectNodeId),
          });
        }
      }
      return { ok: true, patches: [], command };
    }
    let nextDocument: UiDefinition;
    try {
      nextDocument = applyPatchesToDocument(this.state.document, plan.patches);
    } catch (error) {
      return {
        ok: false,
        diagnostics: [
          {
            severity: 'error',
            code: 'PATCH_APPLY_FAILED',
            message: error instanceof Error ? error.message : String(error),
            source: 'designer-store',
          },
        ],
        command,
      };
    }
    this.history.push({
      command,
      patches: plan.patches,
      inversePatches: plan.inversePatches,
      label: commandLabel(command),
    });
    this.applyDocumentChange(nextDocument, {
      ...(plan.selectNodeId !== undefined ? { preferredSelection: plan.selectNodeId } : {}),
      clearPropertyPath: true,
      conflict: null,
      error: null,
    });
    return { ok: true, patches: plan.patches, command };
  }

  canUndo(): boolean {
    return this.history.canUndo();
  }

  canRedo(): boolean {
    return this.history.canRedo();
  }

  undo(): CommandExecutionResult {
    const entry = this.history.undo();
    if (!entry) {
      return {
        ok: false,
        diagnostics: [
          { severity: 'info', code: 'NOTHING_TO_UNDO', message: '没有可撤销的操作', source: 'designer-store' },
        ],
      };
    }
    const nextDocument = applyPatchesToDocument(this.state.document, entry.inversePatches);
    this.applyDocumentChange(nextDocument, { clearPropertyPath: true, conflict: null, error: null });
    return { ok: true, patches: entry.inversePatches, command: entry.command };
  }

  redo(): CommandExecutionResult {
    const entry = this.history.redo();
    if (!entry) {
      return {
        ok: false,
        diagnostics: [
          { severity: 'info', code: 'NOTHING_TO_REDO', message: '没有可重做的操作', source: 'designer-store' },
        ],
      };
    }
    const nextDocument = applyPatchesToDocument(this.state.document, entry.patches);
    this.applyDocumentChange(nextDocument, { clearPropertyPath: true, conflict: null, error: null });
    return { ok: true, patches: entry.patches, command: entry.command };
  }

  /** 序列化为合法 UI Definition 的深拷贝（不含任何可执行源码字段）。 */
  serialize(): UiDefinition {
    return deepClone(this.state.document);
  }

  load(document: UiDefinition, revision = 1): void {
    const nextDocument = normalizeDocument(document);
    this.history.clear();
    this.savedSnapshot = JSON.stringify(nextDocument);
    const activeView = getActiveView(nextDocument);
    this.state = {
      document: nextDocument,
      base_revision: revision,
      selectedNodeId: null,
      selectedPropertyPath: null,
      mode: this.state.mode,
      dirty: false,
      activeViewId: activeView?.view_id ?? '',
      lastConflict: null,
      lastSaveError: null,
      canUndo: false,
      canRedo: false,
      undoCount: 0,
      redoCount: 0,
    };
    this.notify();
  }

  /**
   * 带 base_revision 保存。服务端返回 409/冲突时返回显式冲突信息，
   * 不静默覆盖服务器新版本，保留本地文档与冲突详情。
   */
  async save(baseRevision: number, saveFn: SaveFn): Promise<SaveOutcome> {
    if (typeof saveFn !== 'function') {
      return {
        ok: false,
        error: { code: 'INVALID_SAVE_FN', message: '保存回调必须为函数' },
      };
    }
    const snapshot = this.serialize();
    let response: unknown;
    try {
      response = await saveFn(snapshot, baseRevision);
    } catch (error) {
      const conflict = extractConflict(error, baseRevision);
      if (conflict) {
        this.commit({ lastConflict: conflict, lastSaveError: null });
        return { ok: false, conflict };
      }
      const message = error instanceof Error ? error.message : String(error);
      const code =
        isRecord(error) && typeof error['code'] === 'string' ? (error['code'] as string) : 'SAVE_FAILED';
      this.commit({ lastSaveError: message });
      return { ok: false, error: { code, message, details: error } };
    }
    const conflict = extractConflict(response, baseRevision);
    if (conflict) {
      this.commit({ lastConflict: conflict, lastSaveError: null });
      return { ok: false, conflict };
    }
    if (isRecord(response) && response['ok'] === false) {
      const message =
        typeof response['message'] === 'string' ? response['message'] : '保存失败';
      const code = typeof response['code'] === 'string' ? response['code'] : 'SAVE_FAILED';
      this.commit({ lastSaveError: message });
      return { ok: false, error: { code, message, details: response } };
    }
    if (isRecord(response) && typeof response['revision'] === 'number') {
      const revision = response['revision'];
      this.savedSnapshot = JSON.stringify(this.state.document);
      this.commit({
        base_revision: revision,
        dirty: false,
        lastConflict: null,
        lastSaveError: null,
      });
      return { ok: true, revision };
    }
    const message = '保存回调返回了无法识别的响应';
    this.commit({ lastSaveError: message });
    return { ok: false, error: { code: 'INVALID_SAVE_RESPONSE', message, details: response } };
  }

  /** 清除冲突状态（在用户显式选择重新加载或合并后使用）。 */
  clearConflict(): void {
    if (this.state.lastConflict === null && this.state.lastSaveError === null) {
      return;
    }
    this.commit({ lastConflict: null, lastSaveError: null });
  }

  validateWith(validate: (document: UiDefinition) => Diagnostic[]): Diagnostic[] {
    return validate(this.state.document);
  }
}

export function createDesignerState(options: DesignerStoreOptions = {}): DesignerStore {
  return new DesignerStore(options);
}

export function createDesignerStore(options: DesignerStoreOptions = {}): DesignerStore {
  return new DesignerStore(options);
}
