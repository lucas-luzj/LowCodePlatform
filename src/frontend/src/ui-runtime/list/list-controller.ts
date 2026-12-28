import { computed, ref } from 'vue';
import type { Ref } from 'vue';
import type {
  BqmQueryRequest,
  BqmSortSpec,
  DataAdapterError,
  ListDataSource,
  ListPageResult,
  ListRecord,
  LoadStatus,
} from '../data-adapters';
import type {
  ListDefinition,
  ListFilterState,
  ListRowActionDefinition,
  ListState,
} from './types';
import {
  BQM_FILTER_OPERATORS,
  createClientValidationError,
  isAbortError,
  isBqmFilterOperator,
  mapApiError,
  statusFromError,
} from '../data-adapters';
import { buildBqmQuery, readableColumns } from './bqm-builder';

export interface UseListOptions {
  definition: ListDefinition;
  dataSource: ListDataSource;
  initialState?: Partial<ListState>;
  autoLoad?: boolean;
}

export interface ListController {
  status: Ref<LoadStatus>;
  error: Ref<DataAdapterError | null>;
  items: Ref<ListRecord[]>;
  page: Ref<number>;
  pageSize: Ref<number>;
  totalCount: Ref<number | null>;
  nextCursor: Ref<string | null>;
  hasMore: Ref<boolean>;
  sort: Ref<BqmSortSpec[]>;
  filters: Ref<ListFilterState[]>;
  lastRequest: Ref<BqmQueryRequest | null>;
  isLoading: Ref<boolean>;
  isEmpty: Ref<boolean>;
  hasError: Ref<boolean>;
  columns: ReturnType<typeof readableColumns>;
  rowActions: ListRowActionDefinition[];
  load: () => Promise<void>;
  refresh: () => Promise<void>;
  retry: () => Promise<void>;
  cancel: () => void;
  goToPage: (page: number) => Promise<void>;
  nextPage: () => Promise<void>;
  prevPage: () => Promise<void>;
  setSort: (fieldId: string, direction: 'asc' | 'desc' | null) => Promise<boolean>;
  toggleSort: (fieldId: string) => Promise<boolean>;
  setFilter: (filter: ListFilterState) => Promise<boolean>;
  removeFilter: (fieldId: string) => Promise<void>;
  clearFilters: () => Promise<void>;
}

function cloneSort(list: BqmSortSpec[] | undefined): BqmSortSpec[] {
  return (list ?? []).map((item) => ({ field_id: item.field_id, direction: item.direction }));
}

function cloneFilters(list: ListFilterState[] | undefined): ListFilterState[] {
  return (list ?? []).map((item) => {
    const cloned: ListFilterState = { field_id: item.field_id, operator: item.operator };
    if (item.value !== undefined) {
      cloned.value = item.value;
    }
    if (item.values !== undefined) {
      cloned.values = [...item.values];
    }
    return cloned;
  });
}

export function useList(options: UseListOptions): ListController {
  const { definition, dataSource } = options;
  const status = ref<LoadStatus>('idle');
  const error = ref<DataAdapterError | null>(null);
  const items = ref<ListRecord[]>([]);
  const page = ref<number>(options.initialState?.page ?? 1);
  const pageSize = ref<number>(options.initialState?.page_size ?? definition.pagination.page_size);
  const totalCount = ref<number | null>(null);
  const nextCursor = ref<string | null>(options.initialState?.cursor ?? null);
  const hasMore = ref(false);
  const sort = ref<BqmSortSpec[]>(cloneSort(options.initialState?.sort ?? definition.sort));
  const filters = ref<ListFilterState[]>(cloneFilters(options.initialState?.filters));
  const lastRequest = ref<BqmQueryRequest | null>(null);

  let abortController: AbortController | null = null;
  let requestSequence = 0;

  const isLoading = computed(() => status.value === 'loading');
  const isEmpty = computed(() => status.value === 'empty');
  const hasError = computed(() => status.value === 'error' || status.value === 'forbidden' || status.value === 'conflict');
  const columns = readableColumns(definition);
  const rowActions = definition.row_actions;

  function buildState(): ListState {
    return {
      page: page.value,
      page_size: pageSize.value,
      cursor: nextCursor.value,
      sort: cloneSort(sort.value),
      filters: cloneFilters(filters.value),
    };
  }

  async function load(): Promise<void> {
    if (abortController) {
      abortController.abort();
    }
    const controller = new AbortController();
    abortController = controller;
    const sequence = ++requestSequence;
    error.value = null;
    status.value = 'loading';
    let request: BqmQueryRequest;
    try {
      request = buildBqmQuery(definition, buildState());
      lastRequest.value = request;
    } catch (buildError) {
      const mapped = mapApiError(buildError);
      error.value = mapped;
      status.value = statusFromError(mapped);
      items.value = [];
      return;
    }
    try {
      const result: ListPageResult = await dataSource.list(request, { signal: controller.signal });
      if (sequence !== requestSequence) {
        return;
      }
      items.value = result.items;
      page.value = result.page;
      pageSize.value = result.page_size;
      totalCount.value = result.total_count;
      nextCursor.value = result.next_cursor ?? null;
      hasMore.value = result.has_more;
      status.value = result.items.length === 0 ? 'empty' : 'success';
    } catch (loadError) {
      if (sequence !== requestSequence) {
        return;
      }
      if (isAbortError(loadError)) {
        status.value = 'idle';
        return;
      }
      const mapped = mapApiError(loadError);
      error.value = mapped;
      status.value = statusFromError(mapped);
      items.value = [];
    } finally {
      if (abortController === controller) {
        abortController = null;
      }
    }
  }

  function cancel(): void {
    requestSequence += 1;
    if (abortController) {
      abortController.abort();
      abortController = null;
    }
    if (status.value === 'loading') {
      status.value = 'idle';
    }
  }

  async function refresh(): Promise<void> {
    await load();
  }

  async function retry(): Promise<void> {
    await load();
  }

  async function goToPage(nextPageNumber: number): Promise<void> {
    if (!Number.isInteger(nextPageNumber) || nextPageNumber < 1) {
      return;
    }
    page.value = nextPageNumber;
    if (definition.pagination.mode === 'cursor') {
      nextCursor.value = null;
    }
    await load();
  }

  async function nextPage(): Promise<void> {
    if (definition.pagination.mode === 'cursor') {
      if (!hasMore.value || !nextCursor.value) {
        return;
      }
      page.value += 1;
      await load();
      return;
    }
    if (!hasMore.value && totalCount.value !== null && page.value * pageSize.value >= totalCount.value) {
      return;
    }
    await goToPage(page.value + 1);
  }

  async function prevPage(): Promise<void> {
    if (definition.pagination.mode === 'cursor') {
      return;
    }
    if (page.value <= 1) {
      return;
    }
    await goToPage(page.value - 1);
  }

  function findSortableColumn(fieldId: string): boolean {
    const column = definition.columns.find((item) => item.field_id === fieldId);
    return Boolean(column?.sortable);
  }

  async function setSort(fieldId: string, direction: 'asc' | 'desc' | null): Promise<boolean> {
    if (!findSortableColumn(fieldId)) {
      return false;
    }
    if (direction === null) {
      sort.value = sort.value.filter((item) => item.field_id !== fieldId);
    } else if (direction === 'asc' || direction === 'desc') {
      sort.value = [{ field_id: fieldId, direction }];
    } else {
      return false;
    }
    page.value = 1;
    nextCursor.value = null;
    await load();
    return true;
  }

  async function toggleSort(fieldId: string): Promise<boolean> {
    if (!findSortableColumn(fieldId)) {
      return false;
    }
    const current = sort.value.find((item) => item.field_id === fieldId);
    if (!current) {
      return setSort(fieldId, 'asc');
    }
    if (current.direction === 'asc') {
      return setSort(fieldId, 'desc');
    }
    return setSort(fieldId, null);
  }

  async function setFilter(filter: ListFilterState): Promise<boolean> {
    if (!isBqmFilterOperator(filter.operator)) {
      error.value = createClientValidationError(
        'LIST_FILTER_OPERATOR_UNSUPPORTED',
        `不支持的筛选操作符 ${String(filter.operator)}`,
      );
      status.value = 'error';
      return false;
    }
    if (!(BQM_FILTER_OPERATORS as readonly string[]).includes(filter.operator)) {
      return false;
    }
    const declared = definition.filters.find((item) => item.field_id === filter.field_id);
    if (!declared) {
      error.value = createClientValidationError('LIST_FILTER_UNKNOWN', `未定义的筛选项 ${filter.field_id}`);
      status.value = 'error';
      return false;
    }
    if (declared.operators && !declared.operators.includes(filter.operator)) {
      error.value = createClientValidationError(
        'LIST_FILTER_OPERATOR_UNSUPPORTED',
        `筛选项 ${filter.field_id} 不支持操作符 ${filter.operator}`,
      );
      status.value = 'error';
      return false;
    }
    const cloned: ListFilterState = { field_id: filter.field_id, operator: filter.operator };
    if (filter.value !== undefined) {
      cloned.value = filter.value;
    }
    if (filter.values !== undefined) {
      cloned.values = [...filter.values];
    }
    filters.value = [...filters.value.filter((item) => item.field_id !== filter.field_id), cloned];
    page.value = 1;
    nextCursor.value = null;
    await load();
    return true;
  }

  async function removeFilter(fieldId: string): Promise<void> {
    filters.value = filters.value.filter((item) => item.field_id !== fieldId);
    page.value = 1;
    nextCursor.value = null;
    await load();
  }

  async function clearFilters(): Promise<void> {
    if (filters.value.length === 0) {
      return;
    }
    filters.value = [];
    page.value = 1;
    nextCursor.value = null;
    await load();
  }

  return {
    status,
    error,
    items,
    page,
    pageSize,
    totalCount,
    nextCursor,
    hasMore,
    sort,
    filters,
    lastRequest,
    isLoading,
    isEmpty,
    hasError,
    columns,
    rowActions,
    load,
    refresh,
    retry,
    cancel,
    goToPage,
    nextPage,
    prevPage,
    setSort,
    toggleSort,
    setFilter,
    removeFilter,
    clearFilters,
  };
}

export const createListController = useList;
