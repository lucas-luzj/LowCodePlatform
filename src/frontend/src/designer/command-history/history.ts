import type { CommandHistoryState, DesignerCommand, DesignerPatch, HistoryEntry } from './types';

export const DEFAULT_HISTORY_LIMIT = 100;

/**
 * 基于命令的撤销/重做历史栈。每条记录保存命令产生的正向/逆向增量 Patch。
 */
export class CommandHistory {
  private readonly limit: number;
  private undoStack: HistoryEntry[] = [];
  private redoStack: HistoryEntry[] = [];

  constructor(limit: number = DEFAULT_HISTORY_LIMIT) {
    this.limit = Math.max(1, limit);
  }

  push(entry: HistoryEntry): void {
    this.undoStack.push(entry);
    while (this.undoStack.length > this.limit) {
      this.undoStack.shift();
    }
    this.redoStack = [];
  }

  undo(): HistoryEntry | undefined {
    const entry = this.undoStack.pop();
    if (!entry) {
      return undefined;
    }
    this.redoStack.push(entry);
    return entry;
  }

  redo(): HistoryEntry | undefined {
    const entry = this.redoStack.pop();
    if (!entry) {
      return undefined;
    }
    this.undoStack.push(entry);
    return entry;
  }

  clear(): void {
    this.undoStack = [];
    this.redoStack = [];
  }

  canUndo(): boolean {
    return this.undoStack.length > 0;
  }

  canRedo(): boolean {
    return this.redoStack.length > 0;
  }

  getState(): CommandHistoryState {
    return {
      undoStack: [...this.undoStack],
      redoStack: [...this.redoStack],
      limit: this.limit,
    };
  }

  peekUndo(): HistoryEntry | undefined {
    return this.undoStack[this.undoStack.length - 1];
  }

  peekRedo(): HistoryEntry | undefined {
    return this.redoStack[this.redoStack.length - 1];
  }
}

export function createHistoryEntry(
  command: DesignerCommand,
  patches: DesignerPatch[],
  inversePatches: DesignerPatch[],
  label: string,
): HistoryEntry {
  return { command, patches, inversePatches, label };
}
