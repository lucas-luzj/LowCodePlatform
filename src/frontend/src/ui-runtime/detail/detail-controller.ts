import { ref } from 'vue';
import type { Ref } from 'vue';
import type {
  DataAdapterError,
  ListRecord,
  LoadStatus,
} from '../data-adapters';
import {
  isAbortError,
  mapApiError,
  statusFromError,
} from '../data-adapters';
import type { DetailDataSource, DetailDefinition } from './types';

export interface UseDetailOptions {
  definition: DetailDefinition;
  dataSource: DetailDataSource;
  recordId: string;
  autoLoad?: boolean;
}

export interface DetailController {
  status: Ref<LoadStatus>;
  error: Ref<DataAdapterError | null>;
  record: Ref<ListRecord | null>;
  load: () => Promise<void>;
  reload: () => Promise<void>;
  retry: () => Promise<void>;
  cancel: () => void;
}

export function useDetail(options: UseDetailOptions): DetailController {
  const { definition, dataSource } = options;
  const status = ref<LoadStatus>('idle');
  const error = ref<DataAdapterError | null>(null);
  const record = ref<ListRecord | null>(null);
  let abortController: AbortController | null = null;
  let sequence = 0;

  async function load(): Promise<void> {
    if (abortController) {
      abortController.abort();
    }
    const controller = new AbortController();
    abortController = controller;
    const current = ++sequence;
    status.value = 'loading';
    error.value = null;
    try {
      const result = await dataSource.load(definition, options.recordId, { signal: controller.signal });
      if (current !== sequence) {
        return;
      }
      if (result === null) {
        record.value = null;
        status.value = 'empty';
        return;
      }
      record.value = result;
      status.value = 'success';
    } catch (loadError) {
      if (current !== sequence) {
        return;
      }
      if (isAbortError(loadError)) {
        status.value = 'idle';
        return;
      }
      const mapped = mapApiError(loadError);
      error.value = mapped;
      record.value = null;
      status.value = statusFromError(mapped);
    } finally {
      if (abortController === controller) {
        abortController = null;
      }
    }
  }

  function cancel(): void {
    sequence += 1;
    if (abortController) {
      abortController.abort();
      abortController = null;
    }
    if (status.value === 'loading') {
      status.value = 'idle';
    }
  }

  async function reload(): Promise<void> {
    await load();
  }

  async function retry(): Promise<void> {
    await load();
  }

  return { status, error, record, load, reload, retry, cancel };
}
