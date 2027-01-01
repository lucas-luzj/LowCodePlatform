import type {
  InteractionDefinition,
  LayoutNode,
  UiDefinition,
  ViewDefinition,
} from '../shared/contracts';

export interface BusinessModuleViewField {
  field_id: string;
  label?: string;
  visible?: boolean;
  readonly?: boolean;
}

export interface BusinessModuleViewAction {
  action_id: string;
  operation_id: string;
  operation_version: number;
  label?: string;
  trigger?: 'click' | 'submit' | 'row_action' | 'load';
}

export interface BusinessModuleViewDefinition {
  schema_version: '1.0.0';
  view_id: string;
  module_code?: string;
  title?: string;
  view_type: 'list' | 'form' | 'detail' | 'workspace';
  entity: { entity_id: string; definition_version: number };
  fields: BusinessModuleViewField[];
  query?: { query_code: string; query_version: number; page_size?: number };
  form?: { submit_action_id: string };
  detail?: { groups?: Array<{ group_id: string; label?: string; fields: string[] }> };
  actions: BusinessModuleViewAction[];
  permissions?: { field_states?: Array<{ field_id: string; state: string }>; note?: string };
}

export interface BusinessModuleViewAdapterContext {
  applicationCode: string;
  applicationId: string;
  moduleCode: string;
  moduleVersion: number;
  routePath: string;
  pageVersion: number;
  entityDefinitionVersion: number;
  publishedEntityFields: ReadonlySet<string>;
  publishedEntityFieldTypes: ReadonlyMap<string, FieldType>;
  publishedEntityRequiredFields: ReadonlySet<string>;
  publishedOperations: ReadonlySet<string>;
  publishedQueries: ReadonlySet<string>;
  publishedOperationKinds: ReadonlyMap<string, 'create' | 'update' | 'delete'>;
  publishedOperationInputFields: ReadonlyMap<string, ReadonlySet<string>>;
  publishedOperationInputFieldTypes: ReadonlyMap<string, ReadonlyMap<string, string>>;
  publishedOperationRequiredInputFields: ReadonlyMap<string, ReadonlySet<string>>;
}

export interface ViewAdapterDiagnostic {
  code: string;
  path: string;
  message: string;
}

export type ViewAdapterResult =
  | { ok: true; definition: UiDefinition }
  | { ok: false; diagnostics: ViewAdapterDiagnostic[] };

const COMPONENT_VERSION = '1.0.0';

function fail(code: string, path: string, message: string): ViewAdapterResult {
  return { ok: false, diagnostics: [{ code, path, message }] };
}

function isSafeRoutePath(value: unknown): value is string {
  return typeof value === 'string'
    && value.length > 0
    && value.length <= 2048
    && value.startsWith('/')
    && !value.startsWith('//')
    && !value.includes('..')
    && !/[\u0000-\u0020\u007f]/.test(value)
    && !value.includes('\\')
    && !value.includes('%')
    && !value.includes('?')
    && !value.includes('#');
}

function isValidIdentifier(value: string): boolean {
  return /^[a-z][a-z0-9_]{0,149}$/.test(value);
}

function operationKey(operationId: string, version: number): string {
  return `${operationId}@${version}`;
}

function component(
  componentId: string,
  nodeId: string,
  props: Record<string, unknown>,
): LayoutNode {
  return {
    type: 'component',
    id: nodeId,
    component: { component_id: componentId, version: COMPONENT_VERSION, props },
  };
}

function bindingId(viewId: string): string {
  return `view_${viewId}`;
}

export function toBusinessModuleUiDefinition(
  view: BusinessModuleViewDefinition,
  context: BusinessModuleViewAdapterContext,
): ViewAdapterResult {
  if (!view || view.schema_version !== '1.0.0') {
    return fail('ADAPTER_SCHEMA_VERSION_UNSUPPORTED', '$.schema_version', '只支持 BusinessModule View Definition 1.0.0。');
  }
  if (!context
    || typeof context !== 'object'
    || typeof context.applicationCode !== 'string'
    || typeof context.applicationId !== 'string'
    || typeof context.moduleCode !== 'string'
    || typeof context.routePath !== 'string'
    || !(context.publishedEntityFields && typeof context.publishedEntityFields.has === 'function')
    || !(context.publishedEntityFieldTypes && typeof context.publishedEntityFieldTypes.get === 'function')
    || !(context.publishedEntityRequiredFields && typeof context.publishedEntityRequiredFields.has === 'function')
    || !(context.publishedOperations && typeof context.publishedOperations.has === 'function')
    || !(context.publishedQueries && typeof context.publishedQueries.has === 'function')
    || !(context.publishedOperationKinds && typeof context.publishedOperationKinds.get === 'function')
    || !(context.publishedOperationInputFields && typeof context.publishedOperationInputFields.get === 'function')
    || !(context.publishedOperationInputFieldTypes && typeof context.publishedOperationInputFieldTypes.get === 'function')
    || !(context.publishedOperationRequiredInputFields && typeof context.publishedOperationRequiredInputFields.get === 'function')) {
    return fail('ADAPTER_CONTEXT_INVALID', '$', '适配器上下文或已发布快照索引缺失。');
  }
  if (!isValidIdentifier(view.view_id) || view.view_id.length > 100) {
    return fail('ADAPTER_INVALID_PAGE_ID', '$.view_id', 'view_id 必须符合 UiDefinition page_id 的长度和标识符约束。');
  }
  if (!view.entity || !/^[A-Za-z][A-Za-z0-9_]{0,149}$/.test(view.entity.entity_id) || !Number.isInteger(view.entity.definition_version) || view.entity.definition_version < 1) {
    return fail('ADAPTER_ENTITY_REFERENCE_INVALID', '$.entity', '必须提供有效且固定版本的已发布实体引用。');
  }
  if (context.entityDefinitionVersion !== view.entity.definition_version) {
    return fail('ADAPTER_ENTITY_VERSION_MISMATCH', '$.entity.definition_version', '实体快照版本与 View Definition 引用版本不一致。');
  }
  if (!isValidIdentifier(context.applicationCode) || !isValidIdentifier(context.applicationId) || !isValidIdentifier(context.moduleCode) || !Number.isInteger(context.moduleVersion) || context.moduleVersion < 1 || !isSafeRoutePath(context.routePath) || !Number.isInteger(context.pageVersion) || context.pageVersion < 1) {
    return fail('ADAPTER_CONTEXT_INVALID', '$', '适配器上下文必须提供 applicationId、绝对 routePath 和正整数 pageVersion。');
  }
  if (view.module_code && view.module_code !== context.moduleCode) {
    return fail('ADAPTER_MODULE_REFERENCE_MISMATCH', '$.module_code', 'View Definition 所属模块与已发布模块快照不一致。');
  }
  if (!Array.isArray(view.fields) || view.fields.length === 0) {
    return fail('ADAPTER_FIELDS_REQUIRED', '$.fields', '视图必须至少声明一个字段。');
  }
  if (!Array.isArray(view.actions)) {
    return fail('ADAPTER_ACTIONS_INVALID', '$.actions', '视图动作必须是数组。');
  }
  const seenFieldIds = new Set<string>();
  for (const [index, field] of view.fields.entries()) {
    if (!field || typeof field !== 'object' || !isValidIdentifier(field.field_id)) {
      return fail('ADAPTER_FIELD_INVALID', `$.fields[${index}]`, '字段引用无效。');
    }
    if (seenFieldIds.has(field.field_id)) {
      return fail('ADAPTER_FIELD_DUPLICATE', `$.fields[${index}].field_id`, '视图字段不能重复声明。');
    }
    seenFieldIds.add(field.field_id);
  }
  const seenActionIds = new Set<string>();
  for (const [index, action] of view.actions.entries()) {
    if (!action || typeof action !== 'object' || !isValidIdentifier(action.action_id)) {
      return fail('ADAPTER_ACTION_INVALID', `$.actions[${index}]`, '视图动作引用无效。');
    }
    if (seenActionIds.has(action.action_id)) {
      return fail('ADAPTER_ACTION_DUPLICATE', `$.actions[${index}].action_id`, '视图动作 ID 不能重复。');
    }
    seenActionIds.add(action.action_id);
  }
  const seenFields = new Set<string>();
  for (const [index, field] of view.fields.entries()) {
    if (!field || !isValidIdentifier(field.field_id) || seenFields.has(field.field_id)) {
      return fail('ADAPTER_FIELD_REFERENCE_INVALID', `$.fields[${index}].field_id`, '字段引用无效或重复。');
    }
    if (!context.publishedEntityFields.has(field.field_id)) {
      return fail('ADAPTER_FIELD_NOT_IN_ENTITY_SNAPSHOT', `$.fields[${index}].field_id`, '字段不属于指定版本的已发布实体快照。');
    }
    seenFields.add(field.field_id);
  }
  if (view.query && (
    !isValidIdentifier(view.query.query_code)
    || !Number.isInteger(view.query.query_version)
    || view.query.query_version < 1
    || (view.query.page_size !== undefined && (!Number.isInteger(view.query.page_size) || view.query.page_size < 1 || view.query.page_size > 200))
  )) {
    return fail('ADAPTER_QUERY_REFERENCE_INVALID', '$.query', 'Query 必须引用固定的已发布版本，page_size 必须在 1 到 200 之间。');
  }
  if ((view.permissions?.field_states?.length ?? 0) > 0) {
    return fail('ADAPTER_PERMISSION_STATE_UNSUPPORTED', '$.permissions.field_states', '字段权限状态通道属于未启用的扩展能力，适配器拒绝猜测或替代服务端授权。');
  }
  if (!['list', 'form', 'detail'].includes(view.view_type)) {
    return fail('ADAPTER_UNSUPPORTED_VIEW_TYPE', '$.view_type', 'workspace 视图尚无冻结的 RenderPlan 映射，拒绝生成不完整页面。');
  }

  const nodeId = `view_${view.view_id}`;
  const interactions: InteractionDefinition[] = [];
  const actionsById = new Map<string, BusinessModuleViewAction>();
  for (const [index, action] of view.actions.entries()) {
    if (!action || !isValidIdentifier(action.action_id) || actionsById.has(action.action_id)) {
      return fail('ADAPTER_ACTION_INVALID', `$.actions[${index}]`, 'action_id 无效或重复。');
    }
    if (!isValidIdentifier(action.operation_id) || !Number.isInteger(action.operation_version) || action.operation_version < 1) {
      return fail('ADAPTER_ACTION_OPERATION_INVALID', `$.actions[${index}]`, '动作必须绑定精确的 operation_id 和正整数 operation_version。');
    }
    if (!context.publishedOperations.has(operationKey(action.operation_id, action.operation_version))) {
      return fail('ADAPTER_ACTION_VERSION_UNPUBLISHED', `$.actions[${index}]`, '动作引用的 Operation 版本未出现在已发布快照中。');
    }
    actionsById.set(action.action_id, action);
  }

  const visibleFields = view.fields.filter((field) => field.visible !== false);
  if (visibleFields.length === 0) {
    return fail('ADAPTER_NO_VISIBLE_FIELDS', '$.fields', '视图至少需要一个可见字段，避免生成不可用的空视图。');
  }
  const readFields = visibleFields;
  const queryBinding = view.query ? {
    binding_id: bindingId(view.view_id),
    source: { type: 'bqm_query' as const, query_id: view.query.query_code, query_version: view.query.query_version },
    parameters: [{ name: 'entity_id', source: 'literal' as const, value: view.entity.entity_id }],
    pagination: { mode: 'offset' as const, page_size: view.query.page_size ?? 20 },
  } : undefined;

  let viewNode: LayoutNode;
  if (view.view_type === 'list') {
    if (!view.query || !isValidIdentifier(view.query.query_code) || !Number.isInteger(view.query.query_version) || view.query.query_version < 1) {
      return fail('ADAPTER_LIST_QUERY_REQUIRED', '$.query', '列表视图必须绑定固定版本的 BQM Query。');
    }
    if (!context.publishedQueries.has(`${view.query.query_code}@${view.query.query_version}`)) {
      return fail('ADAPTER_QUERY_NOT_PUBLISHED', '$.query', 'Query 精确版本不在已发布查询快照中。');
    }
    const rowActions = view.actions.filter((action) => (action.trigger ?? 'click') === 'row_action');
    for (const action of view.actions) {
      const trigger = action.trigger ?? 'click';
      if (trigger !== 'row_action') {
        return fail('ADAPTER_ACTION_TRIGGER_UNSUPPORTED', '$.actions', '列表视图当前只支持有明确行记录上下文的 row_action 动作。');
      }
      const operationKind = context.publishedOperationKinds.get(operationKey(action.operation_id, action.operation_version));
      if (operationKind !== 'update' && operationKind !== 'delete') {
        return fail('ADAPTER_ROW_ACTION_KIND_UNSUPPORTED', `$.actions[${action.action_id}]`, '行操作必须绑定 update 或 delete Operation。');
      }
      interactions.push({
        interaction_id: action.action_id,
        description: action.label,
        trigger: trigger === 'row_action'
          ? { type: 'row_action', source_node_id: nodeId, event_key: action.action_id }
          : { type: 'click', source_node_id: nodeId, event_key: action.action_id },
        action: {
          type: 'command',
          command: {
            operation_id: action.operation_id,
            operation_version: action.operation_version,
            target: { entity_id: view.entity.entity_id },
            idempotency: { mode: 'auto', required: true },
          },
        },
        ...(trigger === 'row_action' ? {
          input_mapping: [
            { target: 'target_record_id', source: 'context' as const, path: 'selection.primary.id' },
            { target: 'expected_version', source: 'context' as const, path: 'selection.primary.version' },
          ],
        } : {}),
      });
    }
    viewNode = component('data.business_list', nodeId, {
      binding_id: bindingId(view.view_id),
      title: view.title ?? view.view_id,
      columns: readFields.map((field) => ({ field_id: field.field_id, title: field.label ?? field.field_id })),
      row_actions: rowActions.map((action) => ({ id: action.action_id, label: action.label ?? action.action_id })),
      page_size: view.query.page_size ?? 20,
      view_mode: 'auto',
    });
  } else if (view.view_type === 'form') {
    if (view.query) {
      return fail('ADAPTER_FORM_QUERY_UNSUPPORTED', '$.query', '当前冻结 View 契约没有表单记录定位参数映射；为避免读取错误记录，表单编辑加载保持关闭。');
    }
    if (readFields.some((field) => field.readonly === true)) {
      return fail('ADAPTER_FORM_READONLY_FIELD_UNSUPPORTED', '$.fields', 'create-only BusinessForm 无法展示缺少初始值映射的 readonly 字段。');
    }
    if (!view.form || !actionsById.has(view.form.submit_action_id)) {
      return fail('ADAPTER_MISSING_SUBMIT_OPERATION', '$.form.submit_action_id', '表单必须引用 actions 中的已发布提交 Operation。');
    }
    const submitAction = actionsById.get(view.form.submit_action_id)!;
    if (context.publishedOperationKinds.get(operationKey(submitAction.operation_id, submitAction.operation_version)) !== 'create') {
      return fail('ADAPTER_FORM_OPERATION_KIND_UNSUPPORTED', '$.form.submit_action_id', '当前表单适配器仅接受已确认的 create Operation；update/delete 必须提供冻结的记录定位上下文。');
    }
    if ((submitAction.trigger ?? 'click') !== 'submit') {
      return fail('ADAPTER_SUBMIT_TRIGGER_INVALID', '$.form.submit_action_id', '表单提交动作的 trigger 必须为 submit。');
    }
    const editableFormFields = readFields.filter((field) => field.readonly !== true);
    if (editableFormFields.some((field) => !context.publishedEntityFieldTypes.has(field.field_id))) {
      return fail('ADAPTER_ENTITY_FIELD_TYPE_UNAVAILABLE', '$.fields', '已发布实体字段快照缺少可编辑字段的类型信息。');
    }
    if (editableFormFields.some((field) => context.publishedEntityFieldTypes.get(field.field_id) !== 'string')) {
      return fail('ADAPTER_FORM_FIELD_TYPE_UNSUPPORTED', '$.fields', '当前 BusinessForm 仅支持 string 类型的可编辑字段；其他字段类型必须等待对应控件与校验 ABI。');
    }
    if (editableFormFields.some((field) => !operationInputFieldTypes.has(field.field_id))) {
      return fail('ADAPTER_OPERATION_INPUT_SCHEMA_UNAVAILABLE', '$.form.submit_action_id', '已发布 Operation 快照缺少表单字段的 input schema 类型。');
    }
    if (editableFormFields.some((field) => operationInputFieldTypes.get(field.field_id) !== 'string')) {
      return fail('ADAPTER_OPERATION_INPUT_TYPE_MISMATCH', '$.form.submit_action_id', 'BusinessForm 的 string 输入必须与精确 Operation input schema 的字段类型一致。');
    }
    const acceptedInputFields = context.publishedOperationInputFields.get(
      operationKey(submitAction.operation_id, submitAction.operation_version),
    );
    if (!acceptedInputFields || typeof acceptedInputFields.has !== 'function') {
      return fail('ADAPTER_OPERATION_INPUT_SCHEMA_UNAVAILABLE', '$.form.submit_action_id', '已发布 Operation 快照缺少精确版本的 input schema 字段集合。');
    }
    const operationInputFieldTypes = context.publishedOperationInputFieldTypes.get(
      operationKey(submitAction.operation_id, submitAction.operation_version),
    );
    if (!operationInputFieldTypes || typeof operationInputFieldTypes.get !== 'function') {
      return fail('ADAPTER_OPERATION_INPUT_SCHEMA_UNAVAILABLE', '$.form.submit_action_id', '已发布 Operation 快照缺少精确版本的 input schema 类型集合。');
    }
    const requiredInputFields = context.publishedOperationRequiredInputFields.get(
      operationKey(submitAction.operation_id, submitAction.operation_version),
    );
    if (!requiredInputFields || typeof requiredInputFields[Symbol.iterator] !== 'function') {
      return fail('ADAPTER_OPERATION_INPUT_SCHEMA_UNAVAILABLE', '$.form.submit_action_id', '已发布 Operation 快照缺少精确版本的 required input 字段集合。');
    }
    const unmappedOperationFields = readFields
      .filter((field) => field.readonly !== true)
      .filter((field) => !acceptedInputFields.has(field.field_id));
    if (unmappedOperationFields.length > 0) {
      return fail('ADAPTER_FORM_INPUT_FIELD_UNSUPPORTED', '$.fields', '表单包含未被提交 Operation input schema 接受的可编辑字段。');
    }
    const editableFieldIds = new Set(readFields
      .filter((field) => field.readonly !== true)
      .map((field) => field.field_id));
    if ([...context.publishedEntityRequiredFields].some((fieldId) => !editableFieldIds.has(fieldId))) {
      return fail('ADAPTER_FORM_REQUIRED_ENTITY_FIELD_MISSING', '$.fields', '表单未提供实体定义要求的全部必填字段。');
    }
    if ([...requiredInputFields].some((fieldId) => !editableFieldIds.has(fieldId))) {
      return fail('ADAPTER_FORM_REQUIRED_INPUT_MISSING', '$.fields', '表单未提供提交 Operation input schema 要求的全部必填字段。');
    }
    for (const action of view.actions) {
      if (action.action_id !== submitAction.action_id || (action.trigger ?? 'click') !== 'submit') {
        return fail('ADAPTER_ACTION_TRIGGER_UNSUPPORTED', '$.actions', '当前表单组件只实现唯一 submit 动作；其他动作必须由独立声明式组件承载。');
      }
      interactions.push({
        interaction_id: action.action_id,
        description: action.label,
        trigger: { type: action.trigger === 'submit' ? 'submit' : 'click', source_node_id: nodeId, event_key: action.action_id },
        ...(action.action_id === submitAction.action_id ? {
          input_mapping: readFields.filter((field) => field.readonly !== true).map((field) => ({
            target: field.field_id,
            source: 'form_value' as const,
            path: `form.${field.field_id}`,
          })),
        } : {}),
        action: {
          type: 'command',
          command: {
            operation_id: action.operation_id,
            operation_version: action.operation_version,
            target: { entity_id: view.entity.entity_id },
            idempotency: { mode: 'auto', required: true },
          },
        },
      });
    }
    viewNode = component('form.form', nodeId, {
      ...(queryBinding ? { binding_id: queryBinding.binding_id } : {}),
      title: view.title ?? view.view_id,
      fields: readFields.map((field) => ({
        field_id: field.field_id,
        label: field.label ?? field.field_id,
        visible: true,
        readonly: field.readonly ?? false,
        required: field.readonly !== true && context.publishedEntityRequiredFields.has(field.field_id),
      })),
      submit_label: submitAction.label ?? '提交',
    });
  } else {
    return fail('ADAPTER_DETAIL_QUERY_BINDING_UNAVAILABLE', '$.query', '当前冻结 View 契约未定义详情记录 ID 到 BQM Query 参数的绑定；详情查询保持 fail-closed。');
  }

  const root: LayoutNode = { type: 'stack', id: `root_${view.view_id}`, props: { direction: 'vertical', gap: 3 }, children: [viewNode] };
  const viewDefinition: ViewDefinition = {
    view_id: view.view_id,
    title: view.title ?? view.view_id,
    layout: root,
    ...(queryBinding ? { data_source: queryBinding } : {}),
  };
  const definition: UiDefinition = {
    schema_version: '1.0.0',
    application_id: context.applicationId,
    page_id: view.view_id,
    title: view.title ?? view.view_id,
    version: context.pageVersion,
    route: { path: context.routePath, name: view.view_id },
    views: [viewDefinition],
    layout: root,
    ...(interactions.length > 0 ? { interactions } : {}),
  };
  return { ok: true, definition };
}
, '适配器上下文或已发布快照索引缺失。');
  }
  if (!isValidIdentifier(view.view_id) || view.view_id.length > 100) {
    return fail('ADAPTER_INVALID_PAGE_ID', '$.view_id', 'view_id 必须符合 UiDefinition page_id 的长度和标识符约束。');
  }
  if (!view.entity || !/^[A-Za-z][A-Za-z0-9_]{0,149}$/.test(view.entity.entity_id) || !Number.isInteger(view.entity.definition_version) || view.entity.definition_version < 1) {
    return fail('ADAPTER_ENTITY_REFERENCE_INVALID', '$.entity', '必须提供有效且固定版本的已发布实体引用。');
  }
  if (context.entityDefinitionVersion !== view.entity.definition_version) {
    return fail('ADAPTER_ENTITY_VERSION_MISMATCH', '$.entity.definition_version', '实体快照版本与 View Definition 引用版本不一致。');
  }
  if (!isValidIdentifier(context.applicationCode) || !context.applicationId || !isValidIdentifier(context.moduleCode) || !Number.isInteger(context.moduleVersion) || context.moduleVersion < 1 || !isSafeRoutePath(context.routePath) || !Number.isInteger(context.pageVersion) || context.pageVersion < 1) {
    return fail('ADAPTER_CONTEXT_INVALID', '$', '适配器上下文必须提供 applicationId、绝对 routePath 和正整数 pageVersion。');
  }
  if (view.module_code && view.module_code !== context.moduleCode) {
    return fail('ADAPTER_MODULE_REFERENCE_MISMATCH', '$.module_code', 'View Definition 所属模块与已发布模块快照不一致。');
  }
  if (!Array.isArray(view.fields) || view.fields.length === 0) {
    return fail('ADAPTER_FIELDS_REQUIRED', '$.fields', '视图必须至少声明一个字段。');
  }
  const seenFields = new Set<string>();
  for (const [index, field] of view.fields.entries()) {
    if (!field || !isValidIdentifier(field.field_id) || seenFields.has(field.field_id)) {
      return fail('ADAPTER_FIELD_REFERENCE_INVALID', `$.fields[${index}].field_id`, '字段引用无效或重复。');
    }
    if (!context.publishedEntityFields.has(field.field_id)) {
      return fail('ADAPTER_FIELD_NOT_IN_ENTITY_SNAPSHOT', `$.fields[${index}].field_id`, '字段不属于指定版本的已发布实体快照。');
    }
    seenFields.add(field.field_id);
  }
  if (view.query && (
    !isValidIdentifier(view.query.query_code)
    || !Number.isInteger(view.query.query_version)
    || view.query.query_version < 1
    || (view.query.page_size !== undefined && (!Number.isInteger(view.query.page_size) || view.query.page_size < 1 || view.query.page_size > 200))
  )) {
    return fail('ADAPTER_QUERY_REFERENCE_INVALID', '$.query', 'Query 必须引用固定的已发布版本，page_size 必须在 1 到 200 之间。');
  }
  if ((view.permissions?.field_states?.length ?? 0) > 0) {
    return fail('ADAPTER_PERMISSION_STATE_UNSUPPORTED', '$.permissions.field_states', '字段权限状态通道属于未启用的扩展能力，适配器拒绝猜测或替代服务端授权。');
  }
  if (!['list', 'form', 'detail'].includes(view.view_type)) {
    return fail('ADAPTER_UNSUPPORTED_VIEW_TYPE', '$.view_type', 'workspace 视图尚无冻结的 RenderPlan 映射，拒绝生成不完整页面。');
  }

  const nodeId = `view_${view.view_id}`;
  const interactions: InteractionDefinition[] = [];
  const actionsById = new Map<string, BusinessModuleViewAction>();
  for (const [index, action] of view.actions.entries()) {
    if (!action || !isValidIdentifier(action.action_id) || actionsById.has(action.action_id)) {
      return fail('ADAPTER_ACTION_INVALID', `$.actions[${index}]`, 'action_id 无效或重复。');
    }
    if (!isValidIdentifier(action.operation_id) || !Number.isInteger(action.operation_version) || action.operation_version < 1) {
      return fail('ADAPTER_ACTION_OPERATION_INVALID', `$.actions[${index}]`, '动作必须绑定精确的 operation_id 和正整数 operation_version。');
    }
    if (!context.publishedOperations.has(operationKey(action.operation_id, action.operation_version))) {
      return fail('ADAPTER_ACTION_VERSION_UNPUBLISHED', `$.actions[${index}]`, '动作引用的 Operation 版本未出现在已发布快照中。');
    }
    actionsById.set(action.action_id, action);
  }

  const visibleFields = view.fields.filter((field) => field.visible !== false);
  if (visibleFields.length === 0) {
    return fail('ADAPTER_NO_VISIBLE_FIELDS', '$.fields', '视图至少需要一个可见字段，避免生成不可用的空视图。');
  }
  const readFields = visibleFields;
  const queryBinding = view.query ? {
    binding_id: bindingId(view.view_id),
    source: { type: 'bqm_query' as const, query_id: view.query.query_code, query_version: view.query.query_version },
    parameters: [{ name: 'entity_id', source: 'literal' as const, value: view.entity.entity_id }],
    pagination: { mode: 'offset' as const, page_size: view.query.page_size ?? 20 },
  } : undefined;

  let viewNode: LayoutNode;
  if (view.view_type === 'list') {
    if (!view.query || !isValidIdentifier(view.query.query_code) || !Number.isInteger(view.query.query_version) || view.query.query_version < 1) {
      return fail('ADAPTER_LIST_QUERY_REQUIRED', '$.query', '列表视图必须绑定固定版本的 BQM Query。');
    }
    if (!context.publishedQueries.has(`${view.query.query_code}@${view.query.query_version}`)) {
      return fail('ADAPTER_QUERY_NOT_PUBLISHED', '$.query', 'Query 精确版本不在已发布查询快照中。');
    }
    const rowActions = view.actions.filter((action) => (action.trigger ?? 'click') === 'row_action');
    for (const action of view.actions) {
      const trigger = action.trigger ?? 'click';
      if (trigger !== 'row_action') {
        return fail('ADAPTER_ACTION_TRIGGER_UNSUPPORTED', '$.actions', '列表视图当前只支持有明确行记录上下文的 row_action 动作。');
      }
      const operationKind = context.publishedOperationKinds.get(operationKey(action.operation_id, action.operation_version));
      if (operationKind !== 'update' && operationKind !== 'delete') {
        return fail('ADAPTER_ROW_ACTION_KIND_UNSUPPORTED', `$.actions[${action.action_id}]`, '行操作必须绑定 update 或 delete Operation。');
      }
      interactions.push({
        interaction_id: action.action_id,
        description: action.label,
        trigger: trigger === 'row_action'
          ? { type: 'row_action', source_node_id: nodeId, event_key: action.action_id }
          : { type: 'click', source_node_id: nodeId, event_key: action.action_id },
        action: {
          type: 'command',
          command: {
            operation_id: action.operation_id,
            operation_version: action.operation_version,
            target: { entity_id: view.entity.entity_id },
            idempotency: { mode: 'auto', required: true },
          },
        },
        ...(trigger === 'row_action' ? {
          input_mapping: [
            { target: 'target_record_id', source: 'context' as const, path: 'selection.primary.id' },
            { target: 'expected_version', source: 'context' as const, path: 'selection.primary.version' },
          ],
        } : {}),
      });
    }
    viewNode = component('data.business_list', nodeId, {
      binding_id: bindingId(view.view_id),
      title: view.title ?? view.view_id,
      columns: readFields.map((field) => ({ field_id: field.field_id, title: field.label ?? field.field_id })),
      row_actions: rowActions.map((action) => ({ id: action.action_id, label: action.label ?? action.action_id })),
      page_size: view.query.page_size ?? 20,
      view_mode: 'auto',
    });
  } else if (view.view_type === 'form') {
    if (view.query) {
      return fail('ADAPTER_FORM_QUERY_UNSUPPORTED', '$.query', '当前冻结 View 契约没有表单记录定位参数映射；为避免读取错误记录，表单编辑加载保持关闭。');
    }
    if (!view.form || !actionsById.has(view.form.submit_action_id)) {
      return fail('ADAPTER_MISSING_SUBMIT_OPERATION', '$.form.submit_action_id', '表单必须引用 actions 中的已发布提交 Operation。');
    }
    const submitAction = actionsById.get(view.form.submit_action_id)!;
    if (context.publishedOperationKinds.get(operationKey(submitAction.operation_id, submitAction.operation_version)) !== 'create') {
      return fail('ADAPTER_FORM_OPERATION_KIND_UNSUPPORTED', '$.form.submit_action_id', '当前表单适配器仅接受已确认的 create Operation；update/delete 必须提供冻结的记录定位上下文。');
    }
    if ((submitAction.trigger ?? 'click') !== 'submit') {
      return fail('ADAPTER_SUBMIT_TRIGGER_INVALID', '$.form.submit_action_id', '表单提交动作的 trigger 必须为 submit。');
    }
    for (const action of view.actions) {
      if (action.action_id !== submitAction.action_id || (action.trigger ?? 'click') !== 'submit') {
        return fail('ADAPTER_ACTION_TRIGGER_UNSUPPORTED', '$.actions', '当前表单组件只实现唯一 submit 动作；其他动作必须由独立声明式组件承载。');
      }
      interactions.push({
        interaction_id: action.action_id,
        description: action.label,
        trigger: { type: action.trigger === 'submit' ? 'submit' : 'click', source_node_id: nodeId, event_key: action.action_id },
        ...(action.action_id === submitAction.action_id ? {
          input_mapping: readFields.filter((field) => field.readonly !== true).map((field) => ({
            target: field.field_id,
            source: 'form_value' as const,
            path: `form.${field.field_id}`,
          })),
        } : {}),
        action: {
          type: 'command',
          command: {
            operation_id: action.operation_id,
            operation_version: action.operation_version,
            target: { entity_id: view.entity.entity_id },
            idempotency: { mode: 'auto', required: true },
          },
        },
      });
    }
    viewNode = component('form.form', nodeId, {
      ...(queryBinding ? { binding_id: queryBinding.binding_id } : {}),
      title: view.title ?? view.view_id,
      fields: readFields.map((field) => ({
        field_id: field.field_id,
        label: field.label ?? field.field_id,
        visible: true,
        readonly: field.readonly ?? false,
      })),
      submit_label: submitAction.label ?? '提交',
    });
  } else {
    return fail('ADAPTER_DETAIL_QUERY_BINDING_UNAVAILABLE', '$.query', '当前冻结 View 契约未定义详情记录 ID 到 BQM Query 参数的绑定；详情查询保持 fail-closed。');
  }

  const root: LayoutNode = { type: 'stack', id: `root_${view.view_id}`, props: { direction: 'vertical', gap: 3 }, children: [viewNode] };
  const viewDefinition: ViewDefinition = {
    view_id: view.view_id,
    title: view.title ?? view.view_id,
    layout: root,
    ...(queryBinding ? { data_source: queryBinding } : {}),
  };
  const definition: UiDefinition = {
    schema_version: '1.0.0',
    application_id: context.applicationId,
    page_id: view.view_id,
    title: view.title ?? view.view_id,
    version: context.pageVersion,
    route: { path: context.routePath, name: view.view_id },
    views: [viewDefinition],
    layout: root,
    ...(interactions.length > 0 ? { interactions } : {}),
  };
  return { ok: true, definition };
}
, '适配器上下文或已发布快照索引缺失。');
  }
  if (!isValidIdentifier(view.view_id) || view.view_id.length > 100) {
    return fail('ADAPTER_INVALID_PAGE_ID', '$.view_id', 'view_id 必须符合 UiDefinition page_id 的长度和标识符约束。');
  }
  if (!view.entity || !/^[A-Za-z][A-Za-z0-9_]{0,149}$/.test(view.entity.entity_id) || !Number.isInteger(view.entity.definition_version) || view.entity.definition_version < 1) {
    return fail('ADAPTER_ENTITY_REFERENCE_INVALID', '$.entity', '必须提供有效且固定版本的已发布实体引用。');
  }
  if (context.entityDefinitionVersion !== view.entity.definition_version) {
    return fail('ADAPTER_ENTITY_VERSION_MISMATCH', '$.entity.definition_version', '实体快照版本与 View Definition 引用版本不一致。');
  }
  if (!isValidIdentifier(context.applicationCode) || !context.applicationId || !isValidIdentifier(context.moduleCode) || !Number.isInteger(context.moduleVersion) || context.moduleVersion < 1 || !isSafeRoutePath(context.routePath) || !Number.isInteger(context.pageVersion) || context.pageVersion < 1) {
    return fail('ADAPTER_CONTEXT_INVALID', '$', '适配器上下文必须提供 applicationId、绝对 routePath 和正整数 pageVersion。');
  }
  if (view.module_code && view.module_code !== context.moduleCode) {
    return fail('ADAPTER_MODULE_REFERENCE_MISMATCH', '$.module_code', 'View Definition 所属模块与已发布模块快照不一致。');
  }
  if (!Array.isArray(view.fields) || view.fields.length === 0) {
    return fail('ADAPTER_FIELDS_REQUIRED', '$.fields', '视图必须至少声明一个字段。');
  }
  if (!Array.isArray(view.actions)) {
    return fail('ADAPTER_ACTIONS_INVALID', '$.actions', '视图动作必须是数组。');
  }
  const seenFieldIds = new Set<string>();
  for (const [index, field] of view.fields.entries()) {
    if (!field || typeof field !== 'object' || !isValidIdentifier(field.field_id)) {
      return fail('ADAPTER_FIELD_INVALID', `$.fields[${index}]`, '字段引用无效。');
    }
    if (seenFieldIds.has(field.field_id)) {
      return fail('ADAPTER_FIELD_DUPLICATE', `$.fields[${index}].field_id`, '视图字段不能重复声明。');
    }
    seenFieldIds.add(field.field_id);
  }
  const seenActionIds = new Set<string>();
  for (const [index, action] of view.actions.entries()) {
    if (!action || typeof action !== 'object' || !isValidIdentifier(action.action_id)) {
      return fail('ADAPTER_ACTION_INVALID', `$.actions[${index}]`, '视图动作引用无效。');
    }
    if (seenActionIds.has(action.action_id)) {
      return fail('ADAPTER_ACTION_DUPLICATE', `$.actions[${index}].action_id`, '视图动作 ID 不能重复。');
    }
    seenActionIds.add(action.action_id);
  }
  const seenFields = new Set<string>();
  for (const [index, field] of view.fields.entries()) {
    if (!field || !isValidIdentifier(field.field_id) || seenFields.has(field.field_id)) {
      return fail('ADAPTER_FIELD_REFERENCE_INVALID', `$.fields[${index}].field_id`, '字段引用无效或重复。');
    }
    if (!context.publishedEntityFields.has(field.field_id)) {
      return fail('ADAPTER_FIELD_NOT_IN_ENTITY_SNAPSHOT', `$.fields[${index}].field_id`, '字段不属于指定版本的已发布实体快照。');
    }
    seenFields.add(field.field_id);
  }
  if (view.query && (
    !isValidIdentifier(view.query.query_code)
    || !Number.isInteger(view.query.query_version)
    || view.query.query_version < 1
    || (view.query.page_size !== undefined && (!Number.isInteger(view.query.page_size) || view.query.page_size < 1 || view.query.page_size > 200))
  )) {
    return fail('ADAPTER_QUERY_REFERENCE_INVALID', '$.query', 'Query 必须引用固定的已发布版本，page_size 必须在 1 到 200 之间。');
  }
  if ((view.permissions?.field_states?.length ?? 0) > 0) {
    return fail('ADAPTER_PERMISSION_STATE_UNSUPPORTED', '$.permissions.field_states', '字段权限状态通道属于未启用的扩展能力，适配器拒绝猜测或替代服务端授权。');
  }
  if (!['list', 'form', 'detail'].includes(view.view_type)) {
    return fail('ADAPTER_UNSUPPORTED_VIEW_TYPE', '$.view_type', 'workspace 视图尚无冻结的 RenderPlan 映射，拒绝生成不完整页面。');
  }

  const nodeId = `view_${view.view_id}`;
  const interactions: InteractionDefinition[] = [];
  const actionsById = new Map<string, BusinessModuleViewAction>();
  for (const [index, action] of view.actions.entries()) {
    if (!action || !isValidIdentifier(action.action_id) || actionsById.has(action.action_id)) {
      return fail('ADAPTER_ACTION_INVALID', `$.actions[${index}]`, 'action_id 无效或重复。');
    }
    if (!isValidIdentifier(action.operation_id) || !Number.isInteger(action.operation_version) || action.operation_version < 1) {
      return fail('ADAPTER_ACTION_OPERATION_INVALID', `$.actions[${index}]`, '动作必须绑定精确的 operation_id 和正整数 operation_version。');
    }
    if (!context.publishedOperations.has(operationKey(action.operation_id, action.operation_version))) {
      return fail('ADAPTER_ACTION_VERSION_UNPUBLISHED', `$.actions[${index}]`, '动作引用的 Operation 版本未出现在已发布快照中。');
    }
    actionsById.set(action.action_id, action);
  }

  const visibleFields = view.fields.filter((field) => field.visible !== false);
  if (visibleFields.length === 0) {
    return fail('ADAPTER_NO_VISIBLE_FIELDS', '$.fields', '视图至少需要一个可见字段，避免生成不可用的空视图。');
  }
  const readFields = visibleFields;
  const queryBinding = view.query ? {
    binding_id: bindingId(view.view_id),
    source: { type: 'bqm_query' as const, query_id: view.query.query_code, query_version: view.query.query_version },
    parameters: [{ name: 'entity_id', source: 'literal' as const, value: view.entity.entity_id }],
    pagination: { mode: 'offset' as const, page_size: view.query.page_size ?? 20 },
  } : undefined;

  let viewNode: LayoutNode;
  if (view.view_type === 'list') {
    if (!view.query || !isValidIdentifier(view.query.query_code) || !Number.isInteger(view.query.query_version) || view.query.query_version < 1) {
      return fail('ADAPTER_LIST_QUERY_REQUIRED', '$.query', '列表视图必须绑定固定版本的 BQM Query。');
    }
    if (!context.publishedQueries.has(`${view.query.query_code}@${view.query.query_version}`)) {
      return fail('ADAPTER_QUERY_NOT_PUBLISHED', '$.query', 'Query 精确版本不在已发布查询快照中。');
    }
    const rowActions = view.actions.filter((action) => (action.trigger ?? 'click') === 'row_action');
    for (const action of view.actions) {
      const trigger = action.trigger ?? 'click';
      if (trigger !== 'row_action') {
        return fail('ADAPTER_ACTION_TRIGGER_UNSUPPORTED', '$.actions', '列表视图当前只支持有明确行记录上下文的 row_action 动作。');
      }
      const operationKind = context.publishedOperationKinds.get(operationKey(action.operation_id, action.operation_version));
      if (operationKind !== 'update' && operationKind !== 'delete') {
        return fail('ADAPTER_ROW_ACTION_KIND_UNSUPPORTED', `$.actions[${action.action_id}]`, '行操作必须绑定 update 或 delete Operation。');
      }
      interactions.push({
        interaction_id: action.action_id,
        description: action.label,
        trigger: trigger === 'row_action'
          ? { type: 'row_action', source_node_id: nodeId, event_key: action.action_id }
          : { type: 'click', source_node_id: nodeId, event_key: action.action_id },
        action: {
          type: 'command',
          command: {
            operation_id: action.operation_id,
            operation_version: action.operation_version,
            target: { entity_id: view.entity.entity_id },
            idempotency: { mode: 'auto', required: true },
          },
        },
        ...(trigger === 'row_action' ? {
          input_mapping: [
            { target: 'target_record_id', source: 'context' as const, path: 'selection.primary.id' },
            { target: 'expected_version', source: 'context' as const, path: 'selection.primary.version' },
          ],
        } : {}),
      });
    }
    viewNode = component('data.business_list', nodeId, {
      binding_id: bindingId(view.view_id),
      title: view.title ?? view.view_id,
      columns: readFields.map((field) => ({ field_id: field.field_id, title: field.label ?? field.field_id })),
      row_actions: rowActions.map((action) => ({ id: action.action_id, label: action.label ?? action.action_id })),
      page_size: view.query.page_size ?? 20,
      view_mode: 'auto',
    });
  } else if (view.view_type === 'form') {
    if (view.query) {
      return fail('ADAPTER_FORM_QUERY_UNSUPPORTED', '$.query', '当前冻结 View 契约没有表单记录定位参数映射；为避免读取错误记录，表单编辑加载保持关闭。');
    }
    if (!view.form || !actionsById.has(view.form.submit_action_id)) {
      return fail('ADAPTER_MISSING_SUBMIT_OPERATION', '$.form.submit_action_id', '表单必须引用 actions 中的已发布提交 Operation。');
    }
    const submitAction = actionsById.get(view.form.submit_action_id)!;
    if (context.publishedOperationKinds.get(operationKey(submitAction.operation_id, submitAction.operation_version)) !== 'create') {
      return fail('ADAPTER_FORM_OPERATION_KIND_UNSUPPORTED', '$.form.submit_action_id', '当前表单适配器仅接受已确认的 create Operation；update/delete 必须提供冻结的记录定位上下文。');
    }
    if ((submitAction.trigger ?? 'click') !== 'submit') {
      return fail('ADAPTER_SUBMIT_TRIGGER_INVALID', '$.form.submit_action_id', '表单提交动作的 trigger 必须为 submit。');
    }
    const acceptedInputFields = context.publishedOperationInputFields.get(
      operationKey(submitAction.operation_id, submitAction.operation_version),
    );
    if (!acceptedInputFields || typeof acceptedInputFields.has !== 'function') {
      return fail('ADAPTER_OPERATION_INPUT_SCHEMA_UNAVAILABLE', '$.form.submit_action_id', '已发布 Operation 快照缺少精确版本的 input schema 字段集合。');
    }
    const requiredInputFields = context.publishedOperationRequiredInputFields.get(
      operationKey(submitAction.operation_id, submitAction.operation_version),
    );
    if (!requiredInputFields || typeof requiredInputFields[Symbol.iterator] !== 'function') {
      return fail('ADAPTER_OPERATION_INPUT_SCHEMA_UNAVAILABLE', '$.form.submit_action_id', '已发布 Operation 快照缺少精确版本的 required input 字段集合。');
    }
    const unmappedOperationFields = readFields
      .filter((field) => field.readonly !== true)
      .filter((field) => !acceptedInputFields.has(field.field_id));
    if (unmappedOperationFields.length > 0) {
      return fail('ADAPTER_FORM_INPUT_FIELD_UNSUPPORTED', '$.fields', '表单包含未被提交 Operation input schema 接受的可编辑字段。');
    }
    const editableFieldIds = new Set(readFields
      .filter((field) => field.readonly !== true)
      .map((field) => field.field_id));
    if ([...requiredInputFields].some((fieldId) => !editableFieldIds.has(fieldId))) {
      return fail('ADAPTER_FORM_REQUIRED_INPUT_MISSING', '$.fields', '表单未提供提交 Operation input schema 要求的全部必填字段。');
    }
    for (const action of view.actions) {
      if (action.action_id !== submitAction.action_id || (action.trigger ?? 'click') !== 'submit') {
        return fail('ADAPTER_ACTION_TRIGGER_UNSUPPORTED', '$.actions', '当前表单组件只实现唯一 submit 动作；其他动作必须由独立声明式组件承载。');
      }
      interactions.push({
        interaction_id: action.action_id,
        description: action.label,
        trigger: { type: action.trigger === 'submit' ? 'submit' : 'click', source_node_id: nodeId, event_key: action.action_id },
        ...(action.action_id === submitAction.action_id ? {
          input_mapping: readFields.filter((field) => field.readonly !== true).map((field) => ({
            target: field.field_id,
            source: 'form_value' as const,
            path: `form.${field.field_id}`,
          })),
        } : {}),
        action: {
          type: 'command',
          command: {
            operation_id: action.operation_id,
            operation_version: action.operation_version,
            target: { entity_id: view.entity.entity_id },
            idempotency: { mode: 'auto', required: true },
          },
        },
      });
    }
    viewNode = component('form.form', nodeId, {
      ...(queryBinding ? { binding_id: queryBinding.binding_id } : {}),
      title: view.title ?? view.view_id,
      fields: readFields.map((field) => ({
        field_id: field.field_id,
        label: field.label ?? field.field_id,
        visible: true,
        readonly: field.readonly ?? false,
      })),
      submit_label: submitAction.label ?? '提交',
    });
  } else {
    return fail('ADAPTER_DETAIL_QUERY_BINDING_UNAVAILABLE', '$.query', '当前冻结 View 契约未定义详情记录 ID 到 BQM Query 参数的绑定；详情查询保持 fail-closed。');
  }

  const root: LayoutNode = { type: 'stack', id: `root_${view.view_id}`, props: { direction: 'vertical', gap: 3 }, children: [viewNode] };
  const viewDefinition: ViewDefinition = {
    view_id: view.view_id,
    title: view.title ?? view.view_id,
    layout: root,
    ...(queryBinding ? { data_source: queryBinding } : {}),
  };
  const definition: UiDefinition = {
    schema_version: '1.0.0',
    application_id: context.applicationId,
    page_id: view.view_id,
    title: view.title ?? view.view_id,
    version: context.pageVersion,
    route: { path: context.routePath, name: view.view_id },
    views: [viewDefinition],
    layout: root,
    ...(interactions.length > 0 ? { interactions } : {}),
  };
  return { ok: true, definition };
}
, '适配器上下文或已发布快照索引缺失。');
  }
  if (!isValidIdentifier(view.view_id) || view.view_id.length > 100) {
    return fail('ADAPTER_INVALID_PAGE_ID', '$.view_id', 'view_id 必须符合 UiDefinition page_id 的长度和标识符约束。');
  }
  if (!view.entity || !/^[A-Za-z][A-Za-z0-9_]{0,149}$/.test(view.entity.entity_id) || !Number.isInteger(view.entity.definition_version) || view.entity.definition_version < 1) {
    return fail('ADAPTER_ENTITY_REFERENCE_INVALID', '$.entity', '必须提供有效且固定版本的已发布实体引用。');
  }
  if (context.entityDefinitionVersion !== view.entity.definition_version) {
    return fail('ADAPTER_ENTITY_VERSION_MISMATCH', '$.entity.definition_version', '实体快照版本与 View Definition 引用版本不一致。');
  }
  if (!isValidIdentifier(context.applicationCode) || !context.applicationId || !isValidIdentifier(context.moduleCode) || !Number.isInteger(context.moduleVersion) || context.moduleVersion < 1 || !isSafeRoutePath(context.routePath) || !Number.isInteger(context.pageVersion) || context.pageVersion < 1) {
    return fail('ADAPTER_CONTEXT_INVALID', '$', '适配器上下文必须提供 applicationId、绝对 routePath 和正整数 pageVersion。');
  }
  if (view.module_code && view.module_code !== context.moduleCode) {
    return fail('ADAPTER_MODULE_REFERENCE_MISMATCH', '$.module_code', 'View Definition 所属模块与已发布模块快照不一致。');
  }
  if (!Array.isArray(view.fields) || view.fields.length === 0) {
    return fail('ADAPTER_FIELDS_REQUIRED', '$.fields', '视图必须至少声明一个字段。');
  }
  const seenFields = new Set<string>();
  for (const [index, field] of view.fields.entries()) {
    if (!field || !isValidIdentifier(field.field_id) || seenFields.has(field.field_id)) {
      return fail('ADAPTER_FIELD_REFERENCE_INVALID', `$.fields[${index}].field_id`, '字段引用无效或重复。');
    }
    if (!context.publishedEntityFields.has(field.field_id)) {
      return fail('ADAPTER_FIELD_NOT_IN_ENTITY_SNAPSHOT', `$.fields[${index}].field_id`, '字段不属于指定版本的已发布实体快照。');
    }
    seenFields.add(field.field_id);
  }
  if (view.query && (
    !isValidIdentifier(view.query.query_code)
    || !Number.isInteger(view.query.query_version)
    || view.query.query_version < 1
    || (view.query.page_size !== undefined && (!Number.isInteger(view.query.page_size) || view.query.page_size < 1 || view.query.page_size > 200))
  )) {
    return fail('ADAPTER_QUERY_REFERENCE_INVALID', '$.query', 'Query 必须引用固定的已发布版本，page_size 必须在 1 到 200 之间。');
  }
  if ((view.permissions?.field_states?.length ?? 0) > 0) {
    return fail('ADAPTER_PERMISSION_STATE_UNSUPPORTED', '$.permissions.field_states', '字段权限状态通道属于未启用的扩展能力，适配器拒绝猜测或替代服务端授权。');
  }
  if (!['list', 'form', 'detail'].includes(view.view_type)) {
    return fail('ADAPTER_UNSUPPORTED_VIEW_TYPE', '$.view_type', 'workspace 视图尚无冻结的 RenderPlan 映射，拒绝生成不完整页面。');
  }

  const nodeId = `view_${view.view_id}`;
  const interactions: InteractionDefinition[] = [];
  const actionsById = new Map<string, BusinessModuleViewAction>();
  for (const [index, action] of view.actions.entries()) {
    if (!action || !isValidIdentifier(action.action_id) || actionsById.has(action.action_id)) {
      return fail('ADAPTER_ACTION_INVALID', `$.actions[${index}]`, 'action_id 无效或重复。');
    }
    if (!isValidIdentifier(action.operation_id) || !Number.isInteger(action.operation_version) || action.operation_version < 1) {
      return fail('ADAPTER_ACTION_OPERATION_INVALID', `$.actions[${index}]`, '动作必须绑定精确的 operation_id 和正整数 operation_version。');
    }
    if (!context.publishedOperations.has(operationKey(action.operation_id, action.operation_version))) {
      return fail('ADAPTER_ACTION_VERSION_UNPUBLISHED', `$.actions[${index}]`, '动作引用的 Operation 版本未出现在已发布快照中。');
    }
    actionsById.set(action.action_id, action);
  }

  const visibleFields = view.fields.filter((field) => field.visible !== false);
  if (visibleFields.length === 0) {
    return fail('ADAPTER_NO_VISIBLE_FIELDS', '$.fields', '视图至少需要一个可见字段，避免生成不可用的空视图。');
  }
  const readFields = visibleFields;
  const queryBinding = view.query ? {
    binding_id: bindingId(view.view_id),
    source: { type: 'bqm_query' as const, query_id: view.query.query_code, query_version: view.query.query_version },
    parameters: [{ name: 'entity_id', source: 'literal' as const, value: view.entity.entity_id }],
    pagination: { mode: 'offset' as const, page_size: view.query.page_size ?? 20 },
  } : undefined;

  let viewNode: LayoutNode;
  if (view.view_type === 'list') {
    if (!view.query || !isValidIdentifier(view.query.query_code) || !Number.isInteger(view.query.query_version) || view.query.query_version < 1) {
      return fail('ADAPTER_LIST_QUERY_REQUIRED', '$.query', '列表视图必须绑定固定版本的 BQM Query。');
    }
    if (!context.publishedQueries.has(`${view.query.query_code}@${view.query.query_version}`)) {
      return fail('ADAPTER_QUERY_NOT_PUBLISHED', '$.query', 'Query 精确版本不在已发布查询快照中。');
    }
    const rowActions = view.actions.filter((action) => (action.trigger ?? 'click') === 'row_action');
    for (const action of view.actions) {
      const trigger = action.trigger ?? 'click';
      if (trigger !== 'row_action') {
        return fail('ADAPTER_ACTION_TRIGGER_UNSUPPORTED', '$.actions', '列表视图当前只支持有明确行记录上下文的 row_action 动作。');
      }
      const operationKind = context.publishedOperationKinds.get(operationKey(action.operation_id, action.operation_version));
      if (operationKind !== 'update' && operationKind !== 'delete') {
        return fail('ADAPTER_ROW_ACTION_KIND_UNSUPPORTED', `$.actions[${action.action_id}]`, '行操作必须绑定 update 或 delete Operation。');
      }
      interactions.push({
        interaction_id: action.action_id,
        description: action.label,
        trigger: trigger === 'row_action'
          ? { type: 'row_action', source_node_id: nodeId, event_key: action.action_id }
          : { type: 'click', source_node_id: nodeId, event_key: action.action_id },
        action: {
          type: 'command',
          command: {
            operation_id: action.operation_id,
            operation_version: action.operation_version,
            target: { entity_id: view.entity.entity_id },
            idempotency: { mode: 'auto', required: true },
          },
        },
        ...(trigger === 'row_action' ? {
          input_mapping: [
            { target: 'target_record_id', source: 'context' as const, path: 'selection.primary.id' },
            { target: 'expected_version', source: 'context' as const, path: 'selection.primary.version' },
          ],
        } : {}),
      });
    }
    viewNode = component('data.business_list', nodeId, {
      binding_id: bindingId(view.view_id),
      title: view.title ?? view.view_id,
      columns: readFields.map((field) => ({ field_id: field.field_id, title: field.label ?? field.field_id })),
      row_actions: rowActions.map((action) => ({ id: action.action_id, label: action.label ?? action.action_id })),
      page_size: view.query.page_size ?? 20,
      view_mode: 'auto',
    });
  } else if (view.view_type === 'form') {
    if (view.query) {
      return fail('ADAPTER_FORM_QUERY_UNSUPPORTED', '$.query', '当前冻结 View 契约没有表单记录定位参数映射；为避免读取错误记录，表单编辑加载保持关闭。');
    }
    if (!view.form || !actionsById.has(view.form.submit_action_id)) {
      return fail('ADAPTER_MISSING_SUBMIT_OPERATION', '$.form.submit_action_id', '表单必须引用 actions 中的已发布提交 Operation。');
    }
    const submitAction = actionsById.get(view.form.submit_action_id)!;
    if (context.publishedOperationKinds.get(operationKey(submitAction.operation_id, submitAction.operation_version)) !== 'create') {
      return fail('ADAPTER_FORM_OPERATION_KIND_UNSUPPORTED', '$.form.submit_action_id', '当前表单适配器仅接受已确认的 create Operation；update/delete 必须提供冻结的记录定位上下文。');
    }
    if ((submitAction.trigger ?? 'click') !== 'submit') {
      return fail('ADAPTER_SUBMIT_TRIGGER_INVALID', '$.form.submit_action_id', '表单提交动作的 trigger 必须为 submit。');
    }
    for (const action of view.actions) {
      if (action.action_id !== submitAction.action_id || (action.trigger ?? 'click') !== 'submit') {
        return fail('ADAPTER_ACTION_TRIGGER_UNSUPPORTED', '$.actions', '当前表单组件只实现唯一 submit 动作；其他动作必须由独立声明式组件承载。');
      }
      interactions.push({
        interaction_id: action.action_id,
        description: action.label,
        trigger: { type: action.trigger === 'submit' ? 'submit' : 'click', source_node_id: nodeId, event_key: action.action_id },
        ...(action.action_id === submitAction.action_id ? {
          input_mapping: readFields.filter((field) => field.readonly !== true).map((field) => ({
            target: field.field_id,
            source: 'form_value' as const,
            path: `form.${field.field_id}`,
          })),
        } : {}),
        action: {
          type: 'command',
          command: {
            operation_id: action.operation_id,
            operation_version: action.operation_version,
            target: { entity_id: view.entity.entity_id },
            idempotency: { mode: 'auto', required: true },
          },
        },
      });
    }
    viewNode = component('form.form', nodeId, {
      ...(queryBinding ? { binding_id: queryBinding.binding_id } : {}),
      title: view.title ?? view.view_id,
      fields: readFields.map((field) => ({
        field_id: field.field_id,
        label: field.label ?? field.field_id,
        visible: true,
        readonly: field.readonly ?? false,
      })),
      submit_label: submitAction.label ?? '提交',
    });
  } else {
    return fail('ADAPTER_DETAIL_QUERY_BINDING_UNAVAILABLE', '$.query', '当前冻结 View 契约未定义详情记录 ID 到 BQM Query 参数的绑定；详情查询保持 fail-closed。');
  }

  const root: LayoutNode = { type: 'stack', id: `root_${view.view_id}`, props: { direction: 'vertical', gap: 3 }, children: [viewNode] };
  const viewDefinition: ViewDefinition = {
    view_id: view.view_id,
    title: view.title ?? view.view_id,
    layout: root,
    ...(queryBinding ? { data_source: queryBinding } : {}),
  };
  const definition: UiDefinition = {
    schema_version: '1.0.0',
    application_id: context.applicationId,
    page_id: view.view_id,
    title: view.title ?? view.view_id,
    version: context.pageVersion,
    route: { path: context.routePath, name: view.view_id },
    views: [viewDefinition],
    layout: root,
    ...(interactions.length > 0 ? { interactions } : {}),
  };
  return { ok: true, definition };
}
