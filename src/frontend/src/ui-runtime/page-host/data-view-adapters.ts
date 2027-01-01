import type {
  ComponentLayoutNode,
  Diagnostic,
  LayoutNode,
  UiDefinition,
  ViewDefinition,
} from '../../shared/contracts';
import type { FieldType } from '../data-adapters';
import { FIELD_ID_PATTERN, isPlainRecord } from '../data-adapters';
import { parseDetailDefinition } from '../detail';
import type { DetailDefinition, DetailFieldDefinition } from '../detail';
import { parseFormDefinition } from '../form';
import type { FormDefinition } from '../form';
import { parseListDefinition } from '../list';
import type { ListColumnDefinition, ListDefinition, ListFilterDefinition, ListState } from '../list';

export type DataViewKind = 'list' | 'form' | 'detail';

export interface AdaptedListData {
  definition: ListDefinition;
  initialState?: ListState;
}

export interface AdaptedFormData {
  definition: FormDefinition;
  mode: 'create' | 'edit';
  recordId?: string;
  entityCode: string;
  initialValues?: Record<string, unknown>;
  submitInteractionId?: string;
  submitOperation?: { operation_id: string; operation_version: number };
}

export interface AdaptedDetailData {
  definition: DetailDefinition;
  recordId: string;
}

export interface AdaptedDataView {
  view_id: string;
  kind: DataViewKind;
  ok: boolean;
  binding_id?: string;
  diagnostics: Diagnostic[];
  list?: AdaptedListData;
  form?: AdaptedFormData;
  detail?: AdaptedDetailData;
}

export interface AdaptDataViewsOptions {
  routeParams?: Record<string, string>;
  contextRecord?: Record<string, unknown> | null;
}

export interface AdaptDataViewsResult {
  views: AdaptedDataView[];
  diagnostics: Diagnostic[];
}

type LiteralParamValue = string | number | boolean | null;

function diagnostic(
  severity: Diagnostic['severity'],
  code: string,
  message: string,
  path: string,
): Diagnostic {
  return { severity, code, message, path, source: 'page-host' };
}

function literalParameters(view: ViewDefinition): Record<string, LiteralParamValue> {
  const result: Record<string, LiteralParamValue> = {};
  const parameters = view.data_source?.parameters ?? [];
  for (const parameter of parameters) {
    if (!parameter || parameter.source !== 'literal') {
      continue;
    }
    const value = parameter.value;
    if (
      value === null ||
      typeof value === 'string' ||
      typeof value === 'number' ||
      typeof value === 'boolean'
    ) {
      result[parameter.name] = value;
    }
  }
  return result;
}

function readStringParam(params: Record<string, LiteralParamValue>, name: string): string | undefined {
  const value = params[name];
  if (typeof value !== 'string') {
    return undefined;
  }
  const trimmed = value.trim();
  return trimmed.length > 0 ? trimmed : undefined;
}

function readJsonParam(
  params: Record<string, LiteralParamValue>,
  name: string,
  path: string,
  diagnostics: Diagnostic[],
): unknown {
  const value = params[name];
  if (value === undefined || value === null) {
    return undefined;
  }
  if (typeof value !== 'string') {
    diagnostics.push(
      diagnostic('error', 'DATA_VIEW_PARAM_INVALID', `参数 ${name} 必须为 JSON 字符串`, path),
    );
    return undefined;
  }
  try {
    return JSON.parse(value) as unknown;
  } catch {
    diagnostics.push(
      diagnostic('error', 'DATA_VIEW_PARAM_INVALID', `参数 ${name} 不是合法 JSON`, path),
    );
    return undefined;
  }
}

function readCsvParam(params: Record<string, LiteralParamValue>, name: string): string[] {
  const value = readStringParam(params, name);
  if (!value) {
    return [];
  }
  return value
    .split(',')
    .map((item) => item.trim())
    .filter((item) => item.length > 0);
}

function collectComponentNodes(node: LayoutNode, out: ComponentLayoutNode[]): void {
  if (node.type === 'component') {
    out.push(node);
    for (const child of node.component.children ?? []) {
      collectComponentNodes(child, out);
    }
    return;
  }
  for (const child of node.children) {
    collectComponentNodes(child, out);
  }
}

function componentNodes(view: ViewDefinition): ComponentLayoutNode[] {
  const result: ComponentLayoutNode[] = [];
  collectComponentNodes(view.layout, result);
  return result;
}

const INPUT_COMPONENT_IDS = new Set([
  'core.input',
  'core.select',
  'core.date_picker',
  'core.checkbox',
  'core.radio',
]);

function detectViewKind(view: ViewDefinition): DataViewKind | null {
  const nodes = componentNodes(view);
  // New business semantic components belong exclusively to the RenderPlan path.
  // Never infer a legacy data-view renderer from a matching view_id or private parameters.
  if (nodes.some((node) =>
    ['data.business_list', 'form.form', 'detail.detail'].includes(node.component.component_id),
  )) {
    return null;
  }
  const params = literalParameters(view);
  const explicit = readStringParam(params, 'view_kind');
  if (explicit === 'list' || explicit === 'form' || explicit === 'detail') {
    return explicit;
  }
  if (nodes.some((node) => node.component.component_id === 'data.data_list')) {
    return 'list';
  }
  if (nodes.some((node) => INPUT_COMPONENT_IDS.has(node.component.component_id))) {
    return 'form';
  }
  if (nodes.some((node) => node.component.component_id === 'data.field_display')) {
    return 'detail';
  }
  if (view.data_source) {
    const id = view.view_id.toLowerCase();
    if (/(^|_)(list|table)$/.test(id) || id.includes('_list_')) {
      return 'list';
    }
    if (/(^|_)(form|entry|edit|create)$/.test(id) || id.includes('_form_')) {
      return 'form';
    }
    if (/(^|_)(detail|show)$/.test(id) || id.includes('_detail_')) {
      return 'detail';
    }
  }
  return null;
}

function mapListFormat(format: unknown): ListColumnDefinition['format'] | undefined {
  if (typeof format !== 'string') {
    return undefined;
  }
  switch (format) {
    case 'plain_text':
    case 'plain':
      return 'plain';
    case 'date':
      return 'date';
    case 'datetime':
      return 'datetime';
    case 'decimal':
    case 'number':
      return 'decimal';
    case 'money':
      return 'money';
    case 'boolean':
      return 'boolean';
    case 'enum':
      return 'enum';
    case 'reference':
      return 'reference';
    default:
      return undefined;
  }
}

function fieldTypeFromFormat(format: string | undefined): FieldType {
  switch (format) {
    case 'money':
      return 'money';
    case 'date':
      return 'date';
    case 'datetime':
      return 'datetime';
    case 'decimal':
      return 'decimal';
    case 'boolean':
      return 'boolean';
    case 'enum':
      return 'enum';
    case 'reference':
      return 'reference';
    default:
      return 'string';
  }
}

function normalizeFieldPermissions(
  params: Record<string, LiteralParamValue>,
  path: string,
  diagnostics: Diagnostic[],
): Record<string, string> {
  const permissions: Record<string, string> = {};
  const raw = readJsonParam(params, 'field_permissions', `${path}/field_permissions`, diagnostics);
  if (raw !== undefined) {
    if (!isPlainRecord(raw)) {
      diagnostics.push(
        diagnostic('error', 'DATA_VIEW_PARAM_INVALID', 'field_permissions 必须为对象', `${path}/field_permissions`),
      );
    } else {
      for (const [fieldId, level] of Object.entries(raw)) {
        if (typeof level === 'string') {
          permissions[fieldId] = level;
        }
      }
    }
  }
  for (const fieldId of readCsvParam(params, 'hidden_fields')) {
    permissions[fieldId] = 'hidden';
  }
  for (const fieldId of readCsvParam(params, 'write_only_fields')) {
    permissions[fieldId] = 'write_only';
  }
  return permissions;
}

function ensureCatalogEntries(
  catalog: Array<Record<string, unknown>>,
  permissions: Record<string, string>,
  typeFor: (fieldId: string) => FieldType = () => 'string',
): void {
  const existing = new Set(
    catalog
      .map((item) => item['field_id'])
      .filter((value): value is string => typeof value === 'string'),
  );
  for (const fieldId of Object.keys(permissions)) {
    if (!FIELD_ID_PATTERN.test(fieldId) || existing.has(fieldId)) {
      continue;
    }
    catalog.push({ field_id: fieldId, name: fieldId, type: typeFor(fieldId) });
    existing.add(fieldId);
  }
}

function adaptListView(
  view: ViewDefinition,
  viewPath: string,
): { view: AdaptedDataView; diagnostics: Diagnostic[] } {
  const diagnostics: Diagnostic[] = [];
  const params = literalParameters(view);
  const nodes = componentNodes(view);
  const dataListNode = nodes.find((node) => node.component.component_id === 'data.data_list');
  const componentProps = dataListNode?.component.props ?? {};
  const bindingId = view.data_source?.binding_id;

  const entityId = readStringParam(params, 'entity_id');
  if (!entityId) {
    diagnostics.push(
      diagnostic(
        'error',
        'DATA_VIEW_ENTITY_ID_MISSING',
        '列表视图缺少 entity_id 绑定参数，无法构造 BQM 列表定义',
        viewPath,
      ),
    );
    return {
      view: {
        view_id: view.view_id,
        kind: 'list',
        ok: false,
        ...(bindingId ? { binding_id: bindingId } : {}),
        diagnostics,
      },
      diagnostics,
    };
  }

  const rawColumns = readJsonParam(params, 'columns', `${viewPath}/columns`, diagnostics);
  const columnsSource = Array.isArray(rawColumns)
    ? rawColumns
    : Array.isArray(componentProps['columns'])
      ? componentProps['columns']
      : [];
  const columns: Array<Record<string, unknown>> = [];
  for (const item of columnsSource) {
    if (!isPlainRecord(item) || typeof item['field_id'] !== 'string') {
      continue;
    }
    const column: Record<string, unknown> = { field_id: item['field_id'] };
    if (typeof item['title'] === 'string' && item['title'].length > 0) {
      column['title'] = item['title'];
    }
    const format = mapListFormat(item['format']);
    if (format) {
      column['format'] = format;
    }
    column['sortable'] = typeof item['sortable'] === 'boolean' ? item['sortable'] : true;
    columns.push(column);
  }
  if (columns.length === 0) {
    diagnostics.push(
      diagnostic(
        'error',
        'DATA_VIEW_COLUMNS_MISSING',
        '列表视图缺少可映射的 columns 定义',
        viewPath,
      ),
    );
    return {
      view: {
        view_id: view.view_id,
        kind: 'list',
        ok: false,
        ...(bindingId ? { binding_id: bindingId } : {}),
        diagnostics,
      },
      diagnostics,
    };
  }

  const permissions = normalizeFieldPermissions(params, viewPath, diagnostics);
  const rawEntityFields = readJsonParam(params, 'entity_fields', `${viewPath}/entity_fields`, diagnostics);
  const catalog: Array<Record<string, unknown>> = [];
  if (Array.isArray(rawEntityFields)) {
    for (const item of rawEntityFields) {
      if (isPlainRecord(item)) {
        catalog.push({ ...item });
      }
    }
  }
  const catalogIds = new Set(
    catalog
      .map((item) => item['field_id'])
      .filter((value): value is string => typeof value === 'string'),
  );
  for (const column of columns) {
    const fieldId = column['field_id'];
    if (typeof fieldId !== 'string' || catalogIds.has(fieldId)) {
      continue;
    }
    const format = typeof column['format'] === 'string' ? column['format'] : undefined;
    catalog.push({
      field_id: fieldId,
      name: typeof column['title'] === 'string' ? column['title'] : fieldId,
      type: fieldTypeFromFormat(format),
    });
    catalogIds.add(fieldId);
  }
  ensureCatalogEntries(catalog, permissions);

  const filtersRaw = readJsonParam(params, 'filters', `${viewPath}/filters`, diagnostics);
  const filters = Array.isArray(filtersRaw)
    ? filtersRaw.filter((item): item is ListFilterDefinition => isPlainRecord(item))
    : [];

  const sort: Array<{ field_id: string; direction: 'asc' | 'desc' }> = [];
  for (const item of view.data_source?.sort ?? []) {
    if (item && typeof item.field_id === 'string' && (item.direction === 'asc' || item.direction === 'desc')) {
      sort.push({ field_id: item.field_id, direction: item.direction });
    }
  }
  const sortParam = readJsonParam(params, 'sort', `${viewPath}/sort`, diagnostics);
  if (sort.length === 0 && Array.isArray(sortParam)) {
    for (const item of sortParam) {
      if (isPlainRecord(item) && typeof item['field_id'] === 'string') {
        const direction = item['direction'] === 'desc' ? 'desc' : 'asc';
        sort.push({ field_id: item['field_id'], direction });
      }
    }
  }

  const componentPageSize =
    typeof componentProps['page_size'] === 'number' && Number.isInteger(componentProps['page_size'])
      ? componentProps['page_size']
      : undefined;
  const pagination = view.data_source?.pagination
    ? { mode: view.data_source.pagination.mode, page_size: view.data_source.pagination.page_size }
    : { mode: 'offset' as const, page_size: componentPageSize ?? 20 };

  const viewModesParam = readJsonParam(params, 'view_modes', `${viewPath}/view_modes`, diagnostics);
  let viewModes: Array<'table' | 'card'>;
  if (
    Array.isArray(viewModesParam) &&
    viewModesParam.every((item) => item === 'table' || item === 'card')
  ) {
    viewModes = viewModesParam as Array<'table' | 'card'>;
  } else {
    const componentViewMode = componentProps['view_mode'];
    if (componentViewMode === 'table') {
      viewModes = ['table'];
    } else if (componentViewMode === 'cards') {
      viewModes = ['card'];
    } else {
      viewModes = ['table', 'card'];
    }
  }
  if (viewModes.length === 0) {
    viewModes = ['table', 'card'];
  }
  const defaultViewModeParam = readStringParam(params, 'default_view_mode');
  const defaultViewMode: 'table' | 'card' =
    defaultViewModeParam === 'table' || defaultViewModeParam === 'card'
      ? defaultViewModeParam
      : viewModes.includes('table')
        ? 'table'
        : (viewModes[0] ?? 'table');

  const title =
    (typeof componentProps['title'] === 'string' && componentProps['title'].length > 0
      ? componentProps['title']
      : undefined) ?? view.title;

  const initialFiltersRaw = readJsonParam(
    params,
    'initial_filters',
    `${viewPath}/initial_filters`,
    diagnostics,
  );
  const referencedFieldIds = new Set<string>();
  for (const filter of filters) {
    if (typeof filter.field_id === 'string') {
      referencedFieldIds.add(filter.field_id);
    }
  }
  for (const item of sort) {
    referencedFieldIds.add(item.field_id);
  }
  if (Array.isArray(initialFiltersRaw)) {
    for (const item of initialFiltersRaw) {
      if (isPlainRecord(item) && typeof item['field_id'] === 'string') {
        referencedFieldIds.add(item['field_id']);
      }
    }
  }
  for (const fieldId of referencedFieldIds) {
    if (!FIELD_ID_PATTERN.test(fieldId) || catalogIds.has(fieldId)) {
      continue;
    }
    catalog.push({ field_id: fieldId, name: fieldId, type: 'string' });
    catalogIds.add(fieldId);
  }

  const rawDefinition: Record<string, unknown> = {
    list_id: view.view_id,
    entity_id: entityId,
    entity_fields: catalog,
    columns,
    pagination,
    view_modes: viewModes,
    default_view_mode: defaultViewMode,
  };
  if (title) {
    rawDefinition['title'] = title;
  }
  if (view.data_source?.source.type === 'bqm_query') {
    rawDefinition['query'] = {
      query_id: view.data_source.source.query_id,
      query_version: view.data_source.source.query_version,
    };
  }
  if (Object.keys(permissions).length > 0) {
    rawDefinition['field_permissions'] = permissions;
  }
  if (filters.length > 0) {
    rawDefinition['filters'] = filters;
  }
  if (sort.length > 0) {
    rawDefinition['sort'] = sort;
  }
  const card = readJsonParam(params, 'card', `${viewPath}/card`, diagnostics);
  if (isPlainRecord(card)) {
    rawDefinition['card'] = card;
  }
  const rowActions = readJsonParam(params, 'row_actions', `${viewPath}/row_actions`, diagnostics);
  if (Array.isArray(rowActions)) {
    rawDefinition['row_actions'] = rowActions;
  }
  const relationships = readJsonParam(params, 'relationships', `${viewPath}/relationships`, diagnostics);
  if (Array.isArray(relationships)) {
    rawDefinition['relationships'] = relationships;
  }

  const parsed = parseListDefinition(rawDefinition);
  if (!parsed.ok || !parsed.definition) {
    const parseDiagnostics = parsed.diagnostics.map((item) => ({
      ...item,
      source: item.source ?? 'page-host',
    }));
    diagnostics.push(...parseDiagnostics);
    return {
      view: {
        view_id: view.view_id,
        kind: 'list',
        ok: false,
        ...(bindingId ? { binding_id: bindingId } : {}),
        diagnostics,
      },
      diagnostics,
    };
  }

  const initialState: ListState = {};
  if (Array.isArray(initialFiltersRaw)) {
    initialState.filters = initialFiltersRaw
      .filter((item) => isPlainRecord(item) && typeof item['field_id'] === 'string')
      .map((item) => {
        const record = item as Record<string, unknown>;
        const filter: NonNullable<ListState['filters']>[number] = {
          field_id: record['field_id'] as string,
          operator: (typeof record['operator'] === 'string' ? record['operator'] : 'eq') as NonNullable<
            ListState['filters']
          >[number]['operator'],
        };
        if (record['value'] !== undefined) {
          filter.value = record['value'];
        }
        if (Array.isArray(record['values'])) {
          filter.values = [...record['values']];
        }
        return filter;
      });
  }
  const initialSort = readJsonParam(params, 'initial_sort', `${viewPath}/initial_sort`, diagnostics);
  if (Array.isArray(initialSort) && initialSort.length > 0) {
    const parsedSort: Array<{ field_id: string; direction: 'asc' | 'desc' }> = [];
    for (const item of initialSort) {
      if (isPlainRecord(item) && typeof item['field_id'] === 'string') {
        parsedSort.push({
          field_id: item['field_id'],
          direction: item['direction'] === 'desc' ? 'desc' : 'asc',
        });
      }
    }
    if (parsedSort.length > 0) {
      initialState.sort = parsedSort;
    }
  }
  const pageParam = params['initial_page'];
  if (typeof pageParam === 'number' && Number.isInteger(pageParam) && pageParam >= 1) {
    initialState.page = pageParam;
  }
  const pageSizeParam = params['page_size'];
  if (typeof pageSizeParam === 'number' && Number.isInteger(pageSizeParam) && pageSizeParam >= 1) {
    initialState.page_size = pageSizeParam;
  }

  return {
    view: {
      view_id: view.view_id,
      kind: 'list',
      ok: true,
      ...(bindingId ? { binding_id: bindingId } : {}),
      diagnostics,
      list: {
        definition: parsed.definition,
        ...(Object.keys(initialState).length > 0 ? { initialState } : {}),
      },
    },
    diagnostics,
  };
}

interface DerivedFormField {
  config: Record<string, unknown>;
  fieldType: FieldType;
}

function deriveFormFieldFromComponent(
  node: ComponentLayoutNode,
  radiosByName: Map<string, ComponentLayoutNode[]>,
): DerivedFormField | null {
  const props = node.component.props ?? {};
  const nameProp = typeof props['name'] === 'string' ? props['name'] : undefined;
  const candidateId = nameProp ?? node.id;
  const componentId = node.component.component_id;
  if (!candidateId || !FIELD_ID_PATTERN.test(candidateId)) {
    return null;
  }
  const label = typeof props['label'] === 'string' && props['label'].length > 0 ? props['label'] : candidateId;
  const base: Record<string, unknown> = { field_id: candidateId, label };
  if (typeof props['required'] === 'boolean') {
    base['required'] = props['required'];
  }
  if (typeof props['readonly'] === 'boolean') {
    base['readonly'] = props['readonly'];
  }
  if (typeof props['disabled'] === 'boolean') {
    base['disabled'] = props['disabled'];
  }
  if (typeof props['placeholder'] === 'string' && props['placeholder'].length > 0) {
    base['placeholder'] = props['placeholder'];
  }

  if (componentId === 'core.select') {
    const options = Array.isArray(props['options'])
      ? props['options']
          .filter((item): item is Record<string, unknown> => isPlainRecord(item))
          .map((item) => (item['value'] === undefined || item['value'] === null ? '' : String(item['value'])))
          .filter((item) => item.length > 0)
      : [];
    base['control'] = 'select';
    if (options.length > 0) {
      base['options'] = options;
    }
    return { config: base, fieldType: 'enum' };
  }
  if (componentId === 'core.date_picker') {
    return { config: { ...base, control: 'date' }, fieldType: 'date' };
  }
  if (componentId === 'core.checkbox') {
    return { config: { ...base, control: 'checkbox' }, fieldType: 'boolean' };
  }
  if (componentId === 'core.radio') {
    const group = radiosByName.get(candidateId) ?? [node];
    const options = group
      .map((item) => {
        const value = (item.component.props ?? {})['option_value'];
        return value === undefined || value === null ? '' : String(value);
      })
      .filter((item) => item.length > 0);
    base['control'] = 'select';
    if (options.length > 0) {
      base['options'] = options;
    }
    return { config: base, fieldType: 'enum' };
  }
  if (componentId === 'core.input') {
    const inputType = typeof props['type'] === 'string' ? props['type'] : 'text';
    if (inputType === 'number') {
      return { config: { ...base, control: 'number' }, fieldType: 'decimal' };
    }
    if (inputType === 'email') {
      return { config: { ...base, control: 'email' }, fieldType: 'email' };
    }
    if (inputType === 'tel') {
      return { config: { ...base, control: 'tel' }, fieldType: 'phone' };
    }
    return { config: { ...base, control: 'text' }, fieldType: 'string' };
  }
  return null;
}

function deriveFormFieldsFromLayout(view: ViewDefinition): DerivedFormField[] {
  const nodes = componentNodes(view);
  const radiosByName = new Map<string, ComponentLayoutNode[]>();
  for (const node of nodes) {
    if (node.component.component_id !== 'core.radio') {
      continue;
    }
    const props = node.component.props ?? {};
    const name = typeof props['name'] === 'string' ? props['name'] : node.id;
    if (!name) {
      continue;
    }
    const list = radiosByName.get(name) ?? [];
    list.push(node);
    radiosByName.set(name, list);
  }
  const fields: DerivedFormField[] = [];
  const seen = new Set<string>();
  for (const node of nodes) {
    if (!INPUT_COMPONENT_IDS.has(node.component.component_id)) {
      continue;
    }
    if (node.component.component_id === 'core.radio') {
      const props = node.component.props ?? {};
      const name = typeof props['name'] === 'string' ? props['name'] : node.id;
      if (name && seen.has(name)) {
        continue;
      }
    }
    const field = deriveFormFieldFromComponent(node, radiosByName);
    if (!field) {
      continue;
    }
    const fieldId = field.config['field_id'];
    if (typeof fieldId !== 'string' || seen.has(fieldId)) {
      continue;
    }
    seen.add(fieldId);
    fields.push(field);
  }
  return fields;
}

function resolveRecordId(
  params: Record<string, LiteralParamValue>,
  options: AdaptDataViewsOptions,
): string | undefined {
  const fromParam = readStringParam(params, 'record_id');
  if (fromParam) {
    return fromParam;
  }
  const routeRecord = options.routeParams?.['record_id'] ?? options.routeParams?.['id'];
  if (typeof routeRecord === 'string' && routeRecord.trim().length > 0) {
    return routeRecord.trim();
  }
  const contextRecordId = options.contextRecord?.['id'];
  if (typeof contextRecordId === 'string' && contextRecordId.trim().length > 0) {
    return contextRecordId.trim();
  }
  return undefined;
}

function adaptFormView(
  view: ViewDefinition,
  viewPath: string,
  options: AdaptDataViewsOptions,
): { view: AdaptedDataView; diagnostics: Diagnostic[] } {
  const diagnostics: Diagnostic[] = [];
  const params = literalParameters(view);
  const bindingId = view.data_source?.binding_id;

  const entityId = readStringParam(params, 'entity_id');
  if (!entityId) {
    diagnostics.push(
      diagnostic(
        'error',
        'DATA_VIEW_ENTITY_ID_MISSING',
        '表单视图缺少 entity_id 绑定参数，无法构造表单定义',
        viewPath,
      ),
    );
    return {
      view: {
        view_id: view.view_id,
        kind: 'form',
        ok: false,
        ...(bindingId ? { binding_id: bindingId } : {}),
        diagnostics,
      },
      diagnostics,
    };
  }
  const entityCode = readStringParam(params, 'entity_code') ?? entityId;
  const recordId = resolveRecordId(params, options);
  const modeParam = readStringParam(params, 'mode');
  const mode: 'create' | 'edit' = modeParam === 'edit' || (modeParam === undefined && Boolean(recordId))
    ? 'edit'
    : 'create';

  const rawFieldsParam =
    readJsonParam(params, 'form_fields', `${viewPath}/form_fields`, diagnostics) ??
    readJsonParam(params, 'fields', `${viewPath}/fields`, diagnostics);
  const fields: Array<Record<string, unknown>> = [];
  const fieldTypes = new Map<string, FieldType>();
  if (Array.isArray(rawFieldsParam)) {
    for (const item of rawFieldsParam) {
      if (!isPlainRecord(item)) {
        continue;
      }
      const config: Record<string, unknown> = { ...item };
      const declaredType = config['field_type'];
      delete config['field_type'];
      if (typeof config['field_id'] === 'string' && typeof declaredType === 'string') {
        fieldTypes.set(config['field_id'], declaredType as FieldType);
      }
      fields.push(config);
    }
  } else {
    for (const derived of deriveFormFieldsFromLayout(view)) {
      fields.push(derived.config);
      const fieldId = derived.config['field_id'];
      if (typeof fieldId === 'string') {
        fieldTypes.set(fieldId, derived.fieldType);
      }
    }
  }
  if (fields.length === 0) {
    diagnostics.push(
      diagnostic(
        'error',
        'DATA_VIEW_FIELDS_MISSING',
        '表单视图缺少可映射的字段定义',
        viewPath,
      ),
    );
    return {
      view: {
        view_id: view.view_id,
        kind: 'form',
        ok: false,
        ...(bindingId ? { binding_id: bindingId } : {}),
        diagnostics,
      },
      diagnostics,
    };
  }

  const permissions = normalizeFieldPermissions(params, viewPath, diagnostics);
  const rawEntityFields = readJsonParam(params, 'entity_fields', `${viewPath}/entity_fields`, diagnostics);
  const catalog: Array<Record<string, unknown>> = [];
  if (Array.isArray(rawEntityFields)) {
    for (const item of rawEntityFields) {
      if (isPlainRecord(item)) {
        catalog.push({ ...item });
      }
    }
  }
  const catalogById = new Map<string, Record<string, unknown>>();
  for (const item of catalog) {
    if (typeof item['field_id'] === 'string') {
      catalogById.set(item['field_id'], item);
    }
  }
  for (const field of fields) {
    const fieldId = field['field_id'];
    if (typeof fieldId !== 'string' || catalogById.has(fieldId)) {
      continue;
    }
    const fieldType = fieldTypes.get(fieldId) ?? 'string';
    const entry: Record<string, unknown> = {
      field_id: fieldId,
      name: typeof field['label'] === 'string' ? field['label'] : fieldId,
      type: fieldType,
    };
    if (typeof field['required'] === 'boolean') {
      entry['required'] = field['required'];
    }
    if (typeof field['readonly'] === 'boolean') {
      entry['readonly'] = field['readonly'];
    }
    if (Array.isArray(field['options'])) {
      entry['type_config'] = { values: [...field['options']] };
    }
    catalog.push(entry);
    catalogById.set(fieldId, entry);
  }
  ensureCatalogEntries(catalog, permissions);

  const groups = readJsonParam(params, 'groups', `${viewPath}/groups`, diagnostics);
  const children = readJsonParam(params, 'children', `${viewPath}/children`, diagnostics);
  const rawDefinition: Record<string, unknown> = {
    form_id: view.view_id,
    entity_id: entityId,
    entity_code: entityCode,
    mode,
    entity_fields: catalog,
    fields,
  };
  if (view.title) {
    rawDefinition['title'] = view.title;
  }
  if (Object.keys(permissions).length > 0) {
    rawDefinition['field_permissions'] = permissions;
  }
  if (Array.isArray(groups)) {
    rawDefinition['groups'] = groups;
  }
  if (Array.isArray(children)) {
    rawDefinition['children'] = children;
  }

  const parsed = parseFormDefinition(rawDefinition);
  if (!parsed.ok || !parsed.definition) {
    const parseDiagnostics = parsed.diagnostics.map((item) => ({
      ...item,
      source: item.source ?? 'page-host',
    }));
    diagnostics.push(...parseDiagnostics);
    return {
      view: {
        view_id: view.view_id,
        kind: 'form',
        ok: false,
        ...(bindingId ? { binding_id: bindingId } : {}),
        diagnostics,
      },
      diagnostics,
    };
  }

  const initialValuesParam = readJsonParam(params, 'initial_values', `${viewPath}/initial_values`, diagnostics);
  const initialValues = isPlainRecord(initialValuesParam) ? { ...initialValuesParam } : undefined;
  const submitInteractionId = readStringParam(params, 'submit_interaction_id');
  const submitOperationId = readStringParam(params, 'submit_operation_id');
  const submitOperationVersionRaw = params['submit_operation_version'];
  const submitOperationVersion =
    typeof submitOperationVersionRaw === 'number' && Number.isInteger(submitOperationVersionRaw)
      ? submitOperationVersionRaw
      : typeof submitOperationVersionRaw === 'string' && /^\d+$/.test(submitOperationVersionRaw)
        ? Number.parseInt(submitOperationVersionRaw, 10)
        : undefined;
  const submitOperation =
    submitOperationId && submitOperationVersion && submitOperationVersion >= 1
      ? { operation_id: submitOperationId, operation_version: submitOperationVersion }
      : undefined;

  return {
    view: {
      view_id: view.view_id,
      kind: 'form',
      ok: true,
      ...(bindingId ? { binding_id: bindingId } : {}),
      diagnostics,
      form: {
        definition: parsed.definition,
        mode,
        entityCode,
        ...(recordId ? { recordId } : {}),
        ...(initialValues ? { initialValues } : {}),
        ...(submitInteractionId ? { submitInteractionId } : {}),
        ...(submitOperation ? { submitOperation } : {}),
      },
    },
    diagnostics,
  };
}

function mapDetailFormat(format: unknown): DetailFieldDefinition['format'] | undefined {
  if (typeof format !== 'string') {
    return undefined;
  }
  switch (format) {
    case 'plain_text':
    case 'plain':
      return 'plain';
    case 'date':
      return 'date';
    case 'date_time':
    case 'datetime':
      return 'datetime';
    case 'decimal':
    case 'number':
      return 'decimal';
    case 'money':
      return 'money';
    case 'boolean':
      return 'boolean';
    case 'enum':
      return 'enum';
    case 'reference':
      return 'reference';
    default:
      return undefined;
  }
}

function adaptDetailView(
  view: ViewDefinition,
  viewPath: string,
  options: AdaptDataViewsOptions,
): { view: AdaptedDataView; diagnostics: Diagnostic[] } {
  const diagnostics: Diagnostic[] = [];
  const params = literalParameters(view);
  const bindingId = view.data_source?.binding_id;

  const entityId = readStringParam(params, 'entity_id');
  if (!entityId) {
    diagnostics.push(
      diagnostic(
        'error',
        'DATA_VIEW_ENTITY_ID_MISSING',
        '详情视图缺少 entity_id 绑定参数，无法构造详情定义',
        viewPath,
      ),
    );
    return {
      view: {
        view_id: view.view_id,
        kind: 'detail',
        ok: false,
        ...(bindingId ? { binding_id: bindingId } : {}),
        diagnostics,
      },
      diagnostics,
    };
  }
  const recordId = resolveRecordId(params, options);
  if (!recordId) {
    diagnostics.push(
      diagnostic(
        'error',
        'DATA_VIEW_RECORD_ID_MISSING',
        '详情视图缺少 record_id（参数/路由/上下文），无法加载详情',
        viewPath,
      ),
    );
    return {
      view: {
        view_id: view.view_id,
        kind: 'detail',
        ok: false,
        ...(bindingId ? { binding_id: bindingId } : {}),
        diagnostics,
      },
      diagnostics,
    };
  }

  const rawFieldsParam =
    readJsonParam(params, 'detail_fields', `${viewPath}/detail_fields`, diagnostics) ??
    readJsonParam(params, 'fields', `${viewPath}/fields`, diagnostics);
  let fields: Array<Record<string, unknown>>;
  if (Array.isArray(rawFieldsParam)) {
    fields = rawFieldsParam.filter((item): item is Record<string, unknown> => isPlainRecord(item)).map((item) => ({ ...item }));
  } else {
    fields = [];
    for (const node of componentNodes(view)) {
      if (node.component.component_id !== 'data.field_display') {
        continue;
      }
      const props = node.component.props ?? {};
      const fieldId = node.id;
      if (!fieldId || !FIELD_ID_PATTERN.test(fieldId)) {
        continue;
      }
      const field: Record<string, unknown> = { field_id: fieldId };
      if (typeof props['label'] === 'string' && props['label'].length > 0) {
        field['label'] = props['label'];
      }
      const format = mapDetailFormat(props['format']);
      if (format) {
        field['format'] = format;
      }
      fields.push(field);
    }
  }
  if (fields.length === 0) {
    diagnostics.push(
      diagnostic(
        'error',
        'DATA_VIEW_FIELDS_MISSING',
        '详情视图缺少可映射的展示字段',
        viewPath,
      ),
    );
    return {
      view: {
        view_id: view.view_id,
        kind: 'detail',
        ok: false,
        ...(bindingId ? { binding_id: bindingId } : {}),
        diagnostics,
      },
      diagnostics,
    };
  }

  const permissions = normalizeFieldPermissions(params, viewPath, diagnostics);
  const rawEntityFields = readJsonParam(params, 'entity_fields', `${viewPath}/entity_fields`, diagnostics);
  const catalog: Array<Record<string, unknown>> = [];
  if (Array.isArray(rawEntityFields)) {
    for (const item of rawEntityFields) {
      if (isPlainRecord(item)) {
        catalog.push({ ...item });
      }
    }
  }
  const catalogById = new Map<string, Record<string, unknown>>();
  for (const item of catalog) {
    if (typeof item['field_id'] === 'string') {
      catalogById.set(item['field_id'], item);
    }
  }
  for (const field of fields) {
    const fieldId = field['field_id'];
    if (typeof fieldId !== 'string' || catalogById.has(fieldId)) {
      continue;
    }
    const format = typeof field['format'] === 'string' ? field['format'] : undefined;
    const entry: Record<string, unknown> = {
      field_id: fieldId,
      name: typeof field['label'] === 'string' ? field['label'] : fieldId,
      type: fieldTypeFromFormat(format),
    };
    catalog.push(entry);
    catalogById.set(fieldId, entry);
  }
  ensureCatalogEntries(catalog, permissions);

  const groups = readJsonParam(params, 'groups', `${viewPath}/groups`, diagnostics);
  const relationships = readJsonParam(params, 'relationships', `${viewPath}/relationships`, diagnostics);
  const rawDefinition: Record<string, unknown> = {
    detail_id: view.view_id,
    entity_id: entityId,
    entity_fields: catalog,
    fields,
    groups: Array.isArray(groups) ? groups : [],
    relationships: Array.isArray(relationships) ? relationships : [],
  };
  if (view.title) {
    rawDefinition['title'] = view.title;
  }
  if (Object.keys(permissions).length > 0) {
    rawDefinition['field_permissions'] = permissions;
  }

  const parsed = parseDetailDefinition(rawDefinition);
  if (!parsed.ok || !parsed.definition) {
    const parseDiagnostics = parsed.diagnostics.map((item) => ({
      ...item,
      source: item.source ?? 'page-host',
    }));
    diagnostics.push(...parseDiagnostics);
    return {
      view: {
        view_id: view.view_id,
        kind: 'detail',
        ok: false,
        ...(bindingId ? { binding_id: bindingId } : {}),
        diagnostics,
      },
      diagnostics,
    };
  }

  return {
    view: {
      view_id: view.view_id,
      kind: 'detail',
      ok: true,
      ...(bindingId ? { binding_id: bindingId } : {}),
      diagnostics,
      detail: { definition: parsed.definition, recordId },
    },
    diagnostics,
  };
}

/**
 * 将 UI Definition 的视图/绑定信息适配为 C2 的 List/Form/Detail 定义。
 * 字段映射完全由视图 data_source 参数与 layout 组件属性驱动，不硬编码业务字段；
 * 无法识别或解析失败时返回结构化诊断，由 page-host 渲染占位而不崩溃。
 */
export function adaptPageDataViews(
  definition: UiDefinition | null,
  options: AdaptDataViewsOptions = {},
): AdaptDataViewsResult {
  if (!definition || !Array.isArray(definition.views)) {
    return { views: [], diagnostics: [] };
  }
  const views: AdaptedDataView[] = [];
  const diagnostics: Diagnostic[] = [];
  for (const [index, view] of definition.views.entries()) {
    if (!view || typeof view !== 'object') {
      continue;
    }
    const viewPath = `/views/${index}`;
    const kind = detectViewKind(view);
    if (!kind) {
      if (view.data_source) {
        diagnostics.push(
          diagnostic(
            'warning',
            'DATA_VIEW_KIND_UNRECOGNIZED',
            `视图 ${view.view_id} 的数据绑定无法识别为列表/表单/详情视图`,
            viewPath,
          ),
        );
      }
      continue;
    }
    if (view.data_source && view.data_source.source.type !== 'bqm_query') {
      diagnostics.push(
        diagnostic(
          'warning',
          'DATA_BINDING_UNSUPPORTED',
          `视图 ${view.view_id} 使用了不受支持的只读资源绑定，已保留原渲染行为`,
          viewPath,
        ),
      );
      continue;
    }
    let adapted: { view: AdaptedDataView; diagnostics: Diagnostic[] };
    if (kind === 'list') {
      adapted = adaptListView(view, viewPath);
    } else if (kind === 'form') {
      adapted = adaptFormView(view, viewPath, options);
    } else {
      adapted = adaptDetailView(view, viewPath, options);
    }
    views.push(adapted.view);
  }
  return { views, diagnostics };
}

export function dataViewKindLabel(kind: DataViewKind): string {
  switch (kind) {
    case 'list':
      return '列表';
    case 'form':
      return '表单';
    case 'detail':
      return '详情';
  }
}
