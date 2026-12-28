import type { DataAdapterError } from './errors';
import { isDataAdapterError } from './errors';

export type LoadStatus = 'idle' | 'loading' | 'success' | 'empty' | 'error' | 'forbidden' | 'conflict';

export interface AsyncStateModel<T> {
  status: LoadStatus;
  data: T | null;
  error: DataAdapterError | null;
}

export function createIdleState<T>(): AsyncStateModel<T> {
  return { status: 'idle', data: null, error: null };
}

export function createLoadingState<T>(previous: T | null = null): AsyncStateModel<T> {
  return { status: 'loading', data: previous, error: null };
}

export function createSuccessState<T>(data: T, empty = false): AsyncStateModel<T> {
  return { status: empty ? 'empty' : 'success', data, error: null };
}

export function statusFromError(error: DataAdapterError): LoadStatus {
  if (error.kind === 'forbidden' || error.kind === 'unauthorized') {
    return 'forbidden';
  }
  if (error.kind === 'conflict') {
    return 'conflict';
  }
  return 'error';
}

export function createErrorState<T>(error: DataAdapterError): AsyncStateModel<T> {
  return { status: statusFromError(error), data: null, error };
}

export function isAbortError(error: unknown): boolean {
  return isDataAdapterError(error) && error.kind === 'aborted';
}

export function isForbiddenStatus(status: LoadStatus): boolean {
  return status === 'forbidden';
}

export function isConflictStatus(status: LoadStatus): boolean {
  return status === 'conflict';
}

export function isFailureStatus(status: LoadStatus): boolean {
  return status === 'error' || status === 'forbidden' || status === 'conflict';
}
