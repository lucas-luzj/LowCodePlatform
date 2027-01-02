import { beforeEach, describe, expect, it } from 'vitest';
import { clearRegistry, registerBuiltinComponents } from '../src/ui-runtime/component-registry';
import type { FieldType } from '../src/ui-runtime/data-adapters/entity-types';
import { compileRuntimePlan } from '../src/ui-runtime/page-host/compile';
import { toBusinessModuleUiDefinition } from '../src/business-module/view-adapter';
import type {
  BusinessModuleViewAdapterContext,
  BusinessModuleViewDefinition,
} from '../src/business-module/view-adapter';

const context: BusinessModuleViewAdapterContext = {
  applicationCode: 'sales',
  applicationId: 'sales_app',
  moduleCode: 'order_center',
  moduleVersion: 2,
  routePath: '/sales/orders',
  pageVersion: 4,
  entityDefinitionVersion: 3,
  publishedEntityFields: new Set(['order_no', 'status', 'amount']),
  publishedQueries: new Set(['sales_order_list@2']),
  publishedEntityFieldTypes: new Map<string, FieldType>([['order_no', 'string'], ['status', 'string'], ['amount', 'decimal']]),
  publishedEntityRequiredFields: new Set(['order_no']),
  publishedOperations: new Set(['create_order@2', 'open_order@1']),
  publishedOperationKinds: new Map<string, 'create' | 'update' | 'delete'>([['create_order@2', 'create'], ['open_order@1', 'update']]),
  publishedOperationInputFields: new Map([['create_order@2', new Set(['order_no'])]]),
  publishedOperationInputFieldTypes: new Map([['create_order@2', new Map([['order_no', 'string']])]]),
  publishedOperationRequiredInputFields: new Map([['create_order@2', new Set<string>()]]),
};

function view(overrides: Partial<BusinessModuleViewDefinition> = {}): BusinessModuleViewDefinition {
  return {
    schema_version: '1.0.0',
    view_id: 'sales_order_list',
    title: '销售订单',
    view_type: 'list',
    entity: { entity_id: 'sales_order', definition_version: 3 },
    fields: [
      { field_id: 'order_no', label: '订单号' },
      { field_id: 'status', label: '状态' },
      { field_id: 'amount', label: '金额', visible: false },
    ],
    query: { query_code: 'sales_order_list', query_version: 2, page_size: 30 },
    actions: [{
      action_id: 'open_order',
      operation_id: 'open_order',
      operation_version: 1,
      label: '查看',
      trigger: 'row_action',
    }],
    ...overrides,
  };
}

describe('BusinessModule View Definition adapter', () => {
  beforeEach(() => {
    clearRegistry();
    registerBuiltinComponents();
  });

  it('maps list view to one standard UiDefinition, exact BQM binding and declared row action', () => {
    const result = toBusinessModuleUiDefinition(view(), context);
    expect(result.ok).toBe(true);
    if (!result.ok) return;

    expect(result.definition.page_id).toBe('sales_order_list');
    expect(result.definition.application_id).toBe('sales_app');
    expect(result.definition.route.path).toBe('/sales/orders');
    expect(toBusinessModuleUiDefinition(view({
      query: { query_code: 'sales_order_list', query_version: 3, page_size: 30 },
    }), context)).toMatchObject({
      ok: false,
      diagnostics: [{ code: 'ADAPTER_QUERY_NOT_PUBLISHED' }],
    });

    expect(result.definition.views[0]?.data_source).toMatchObject({
      source: { type: 'bqm_query', query_id: 'sales_order_list', query_version: 2 },
      parameters: [{ name: 'entity_id', source: 'literal', value: 'sales_order' }],
      pagination: { mode: 'offset', page_size: 30 },
    });
    const component = result.definition.layout.type === 'stack'
      ? result.definition.layout.children[0]
      : undefined;
    expect(component?.type).toBe('component');
    if (component?.type === 'component') {
      expect(component.component.component_id).toBe('data.business_list');
      expect(component.component.props?.['columns']).toEqual([
        { field_id: 'order_no', title: '订单号' },
        { field_id: 'status', title: '状态' },
      ]);
      expect(component.component.props?.['row_actions']).toEqual([{ id: 'open_order', label: '查看' }]);
    }
    expect(toBusinessModuleUiDefinition(view({
      actions: [{
        action_id: 'create_from_row',
        operation_id: 'create_order',
        operation_version: 2,
        label: '复制',
        trigger: 'row_action',
      }],
    }), context)).toMatchObject({
      ok: false,
      diagnostics: [{ code: 'ADAPTER_ROW_ACTION_KIND_UNSUPPORTED' }],
    });

    expect(result.definition.interactions?.[0]).toMatchObject({
      interaction_id: 'open_order',
      trigger: { type: 'row_action', source_node_id: 'view_sales_order_list', event_key: 'open_order' },
      action: { type: 'command', command: { operation_id: 'open_order', operation_version: 1 } },
    });
  });

  it('returns diagnostics instead of throwing for malformed runtime adapter context', () => {
    expect(toBusinessModuleUiDefinition(
      view(),
      null as unknown as BusinessModuleViewAdapterContext,
    )).toMatchObject({
      ok: false,
      diagnostics: [{ code: 'ADAPTER_CONTEXT_INVALID' }],
    });
  });

  it('rejects hidden fields that do not exist in the exact published entity snapshot', () => {
    expect(toBusinessModuleUiDefinition(view({
      fields: [{ field_id: 'not_published', label: '不存在字段', visible: false }],
    }), context)).toMatchObject({
      ok: false,
      diagnostics: [{ code: 'ADAPTER_FIELD_NOT_IN_PUBLISHED_ENTITY' }],
    });
  });

  it('rejects duplicate field and action identifiers before building a RenderPlan', () => {
    expect(toBusinessModuleUiDefinition(view({
      fields: [
        { field_id: 'order_no', label: '订单号' },
        { field_id: 'order_no', label: '重复订单号' },
      ],
    }), context)).toMatchObject({
      ok: false,
      diagnostics: [{ code: 'ADAPTER_FIELD_DUPLICATE' }],
    });

    expect(toBusinessModuleUiDefinition(view({
      actions: [
        { action_id: 'open_order', operation_id: 'open_order', operation_version: 1, label: '查看', trigger: 'row_action' },
        { action_id: 'open_order', operation_id: 'open_order', operation_version: 1, label: '再次查看', trigger: 'row_action' },
      ],
    }), context)).toMatchObject({
      ok: false,
      diagnostics: [{ code: 'ADAPTER_ACTION_DUPLICATE' }],
    });
  });

  it('rejects a view whose fields are all hidden', () => {
    const result = toBusinessModuleUiDefinition(view({
      fields: [
        { field_id: 'order_no', visible: false },
        { field_id: 'status', visible: false },
      ],
    }), context);

    expect(result).toMatchObject({
      ok: false,
      diagnostics: [{ code: 'ADAPTER_NO_VISIBLE_FIELDS' }],
    });
  });

  it('emits list and create-form definitions accepted by the one shared Runtime Compiler', () => {
    const list = toBusinessModuleUiDefinition(view(), context);
    expect(list.ok).toBe(true);
    if (!list.ok) return;
    const listPlan = compileRuntimePlan(list.definition, { revision: 4 });
    expect(listPlan.ok).toBe(true);

    const form = toBusinessModuleUiDefinition(view({
      view_id: 'sales_order_form',
      view_type: 'form',
      fields: [
        { field_id: 'order_no', label: '订单号' },
        { field_id: 'amount', label: '金额', visible: false },
      ],
      query: undefined,
      form: { submit_action_id: 'create_order' },
      actions: [{
        action_id: 'create_order',
        operation_id: 'create_order',
        operation_version: 2,
        label: '保存',
        trigger: 'submit',
      }],
    }), context);
    expect(form.ok).toBe(true);
    if (!form.ok) return;
    const formLayoutJson = JSON.stringify(form.definition.layout);
    expect(formLayoutJson).toContain('"field_id":"order_no","type":"string","label":"订单号","visible":true,"readonly":false,"required":true');
    const formPlan = compileRuntimePlan(form.definition, { revision: 4 });
    expect(formPlan.ok).toBe(true);
  });

  it('marks Operation-required inputs as required even when the entity field is optional', () => {
    const result = toBusinessModuleUiDefinition(view({
      view_id: 'sales_order_form',
      view_type: 'form',
      fields: [{ field_id: 'order_no', label: '订单号' }],
      query: undefined,
      form: { submit_action_id: 'create_order' },
      actions: [{
        action_id: 'create_order',
        operation_id: 'create_order',
        operation_version: 2,
        trigger: 'submit',
      }],
    }), {
      ...context,
      publishedEntityRequiredFields: new Set(),
      publishedOperationRequiredInputFields: new Map([['create_order@2', new Set(['order_no'])]]),
    });

    expect(result.ok).toBe(true);
    if (!result.ok) return;
    expect(JSON.stringify(result.definition.layout)).toContain('"required":true');
  });

  it('rejects create-form readonly fields when no initial-value binding exists', () => {
    expect(toBusinessModuleUiDefinition(view({
      view_id: 'sales_order_form',
      view_type: 'form',
      fields: [
        { field_id: 'order_no', label: '订单号' },
        { field_id: 'status', label: '状态', readonly: true },
      ],
      query: undefined,
      form: { submit_action_id: 'create_order' },
      actions: [{
        action_id: 'create_order',
        operation_id: 'create_order',
        operation_version: 2,
        trigger: 'submit',
      }],
    }), context)).toMatchObject({
      ok: false,
      diagnostics: [{ code: 'ADAPTER_FORM_READONLY_FIELD_UNSUPPORTED' }],
    });
  });

  it('supports all BusinessForm field types with matching published Operation input schemas', () => {
    const formView = view({
      view_id: 'sales_order_form',
      view_type: 'form',
      fields: [
        { field_id: 'order_no', label: '订单号' },
        { field_id: 'amount', label: '金额' },
        { field_id: 'quantity', label: '数量' },
        { field_id: 'enabled', label: '启用' },
        { field_id: 'due_date', label: '到期日期' },
        { field_id: 'created_at', label: '创建时间' },
        { field_id: 'external_id', label: '外部编号' },
      ],
      query: undefined,
      form: { submit_action_id: 'create_order' },
      actions: [{
        action_id: 'create_order',
        operation_id: 'create_order',
        operation_version: 2,
        trigger: 'submit',
      }],
    });
    const typedContext: BusinessModuleViewAdapterContext = {
      ...context,
      publishedEntityFields: new Set(['order_no', 'amount', 'quantity', 'enabled', 'due_date', 'created_at', 'external_id']),
      publishedEntityFieldTypes: new Map<string, FieldType>([
        ['order_no', 'string'],
        ['amount', 'decimal'],
        ['quantity', 'integer'],
        ['enabled', 'boolean'],
        ['due_date', 'date'],
        ['created_at', 'datetime'],
        ['external_id', 'uuid'],
      ]),
      publishedOperationInputFields: new Map([[
        'create_order@2',
        new Set(['order_no', 'amount', 'quantity', 'enabled', 'due_date', 'created_at', 'external_id']),
      ]]),
      publishedOperationInputFieldTypes: new Map([[
        'create_order@2',
        new Map([
          ['order_no', 'string'],
          ['amount', 'number'],
          ['quantity', 'integer'],
          ['enabled', 'boolean'],
          ['due_date', 'string'],
          ['created_at', 'string'],
          ['external_id', 'string'],
        ]),
      ]]),
    };

    const result = toBusinessModuleUiDefinition(formView, typedContext);
    expect(result.ok).toBe(true);
    if (result.ok) {
      const component = result.definition.layout.type === 'stack'
        ? result.definition.layout.children[0]
        : undefined;
      expect(component?.type).toBe('component');
      if (component?.type === 'component') {
        expect(component.component.component_id).toBe('form.form');
        expect(component.component.props?.['fields']).toEqual([
          { field_id: 'order_no', type: 'string', label: '订单号', visible: true, readonly: false, required: true },
          { field_id: 'amount', type: 'decimal', label: '金额', visible: true, readonly: false, required: false },
          { field_id: 'quantity', type: 'integer', label: '数量', visible: true, readonly: false, required: false },
          { field_id: 'enabled', type: 'boolean', label: '启用', visible: true, readonly: false, required: false },
          { field_id: 'due_date', type: 'date', label: '到期日期', visible: true, readonly: false, required: false },
          { field_id: 'created_at', type: 'datetime', label: '创建时间', visible: true, readonly: false, required: false },
          { field_id: 'external_id', type: 'uuid', label: '外部编号', visible: true, readonly: false, required: false },
        ]);
      }
    }

    expect(toBusinessModuleUiDefinition(formView, {
      ...typedContext,
      publishedEntityFieldTypes: new Map(typedContext.publishedEntityFieldTypes).set('amount', 'money'),
    })).toMatchObject({
      ok: false,
      diagnostics: [{ code: 'ADAPTER_FORM_FIELD_TYPE_UNSUPPORTED' }],
    });
    expect(toBusinessModuleUiDefinition(formView, {
      ...context,
      publishedEntityFields: new Set(['order_no', 'amount', 'quantity', 'enabled', 'due_date', 'created_at', 'external_id']),
      publishedEntityFieldTypes: new Map<string, FieldType>([['order_no', 'string']]),
    })).toMatchObject({
      ok: false,
      diagnostics: [{ code: 'ADAPTER_ENTITY_FIELD_TYPE_UNAVAILABLE' }],
    });
  });

  it('rejects forms that omit required entity fields from the visible editable field set', () => {
    expect(toBusinessModuleUiDefinition(view({
      view_id: 'sales_order_form',
      view_type: 'form',
      fields: [
        { field_id: 'order_no', label: '订单号' },
        { field_id: 'status', label: '状态', visible: false },
      ],
      query: undefined,
      form: { submit_action_id: 'create_order' },
      actions: [{
        action_id: 'create_order',
        operation_id: 'create_order',
        operation_version: 2,
        trigger: 'submit',
      }],
    }), {
      ...context,
      publishedEntityRequiredFields: new Set(['order_no', 'status']),
    })).toMatchObject({
      ok: false,
      diagnostics: [{ code: 'ADAPTER_FORM_REQUIRED_ENTITY_FIELD_MISSING' }],
    });
  });

  it('requires exact published Operation input fields for every editable form field', () => {
    const formView = view({
      view_id: 'sales_order_form',
      view_type: 'form',
      fields: [
        { field_id: 'order_no', label: '订单号' },
        { field_id: 'status', label: '状态' },
      ],
      query: undefined,
      form: { submit_action_id: 'create_order' },
      actions: [{
        action_id: 'create_order',
        operation_id: 'create_order',
        operation_version: 2,
        trigger: 'submit',
      }],
    });

    expect(toBusinessModuleUiDefinition(formView, {
      ...context,
      publishedOperationInputFields: new Map(),
    })).toMatchObject({
      ok: false,
      diagnostics: [{ code: 'ADAPTER_OPERATION_INPUT_SCHEMA_UNAVAILABLE' }],
    });
    expect(toBusinessModuleUiDefinition(formView, {
      ...context,
      publishedOperationInputFieldTypes: new Map([['create_order@2', new Map([['order_no', 'integer']])]]),
    })).toMatchObject({
      ok: false,
      diagnostics: [{ code: 'ADAPTER_OPERATION_INPUT_TYPE_MISMATCH' }],
    });
    expect(toBusinessModuleUiDefinition(formView, {
      ...context,
      publishedOperationInputFieldTypes: new Map([['create_order@2', new Map()]]),
    })).toMatchObject({
      ok: false,
      diagnostics: [{ code: 'ADAPTER_OPERATION_INPUT_SCHEMA_UNAVAILABLE' }],
    });
    expect(toBusinessModuleUiDefinition(formView, context)).toMatchObject({
      ok: false,
      diagnostics: [{ code: 'ADAPTER_FORM_INPUT_FIELD_UNSUPPORTED' }],
    });
    expect(toBusinessModuleUiDefinition(view({
      view_id: 'sales_order_form',
      view_type: 'form',
      fields: [
        { field_id: 'order_no', label: '订单号' },
        { field_id: 'status', label: '状态', visible: false },
        { field_id: 'amount', label: '金额', visible: false },
      ],
      query: undefined,
      form: { submit_action_id: 'create_order' },
      actions: [{
        action_id: 'create_order',
        operation_id: 'create_order',
        operation_version: 2,
        trigger: 'submit',
      }],
    }), {
      ...context,
      publishedOperationRequiredInputFields: new Map([['create_order@2', new Set(['order_no', 'status', 'amount'])]]),
    })).toMatchObject({
      ok: false,
      diagnostics: [{ code: 'ADAPTER_FORM_REQUIRED_INPUT_MISSING' }],
    });
  });

  it('maps a form submit only when it resolves to an exact published Operation version', () => {
    const result = toBusinessModuleUiDefinition(view({
      view_id: 'sales_order_form',
      view_type: 'form',
      fields: [
        { field_id: 'order_no', label: '订单号' },
        { field_id: 'amount', label: '金额', visible: false },
      ],
      query: undefined,
      form: { submit_action_id: 'create_order' },
      actions: [{
        action_id: 'create_order',
        operation_id: 'create_order',
        operation_version: 2,
        label: '保存',
        trigger: 'submit',
      }],
    }), context);
    expect(result.ok).toBe(true);
    if (!result.ok) return;
    expect(result.definition.interactions).toHaveLength(1);
    expect(result.definition.interactions?.[0]).toMatchObject({
      trigger: { type: 'submit', source_node_id: 'view_sales_order_form' },
      input_mapping: [
        { target: 'order_no', source: 'form_value', path: 'form.order_no' },
      ],
    });
    const component = result.definition.layout.type === 'stack'
      ? result.definition.layout.children[0]
      : undefined;
    expect(component?.type).toBe('component');
    if (component?.type === 'component') {
      expect(component.component.component_id).toBe('form.form');
    }
  });

  it('rejects update Operations for create-only forms until record targeting is frozen', () => {
    const result = toBusinessModuleUiDefinition(view({
      view_id: 'sales_order_form',
      view_type: 'form',
      query: undefined,
      form: { submit_action_id: 'update_order' },
      actions: [{
        action_id: 'update_order',
        operation_id: 'open_order',
        operation_version: 1,
        trigger: 'submit',
      }],
    }), context);
    expect(result).toMatchObject({
      ok: false,
      diagnostics: [{ code: 'ADAPTER_FORM_OPERATION_KIND_UNSUPPORTED' }],
    });
  });

  it('fails closed for detail views until record-id query parameter binding is frozen', () => {
    const result = toBusinessModuleUiDefinition(view({
      view_id: 'sales_order_detail',
      view_type: 'detail',
      actions: [],
      detail: {
        groups: [{ group_id: 'basic', label: '基本信息', fields: ['order_no', 'status'] }],
      },
    }), context);
    expect(result).toMatchObject({
      ok: false,
      diagnostics: [{ code: 'ADAPTER_DETAIL_QUERY_BINDING_UNAVAILABLE' }],
    });
  });

  it('fails closed for missing field snapshots, mismatched entity versions and unapproved UI capabilities', () => {
    expect(toBusinessModuleUiDefinition(view(), {
      ...context,
      publishedEntityFields: new Set(['order_no']),
    })).toMatchObject({ ok: false, diagnostics: [{ code: 'ADAPTER_FIELD_NOT_IN_ENTITY_SNAPSHOT' }] });

    expect(toBusinessModuleUiDefinition(view(), {
      ...context,
      entityDefinitionVersion: 2,
    })).toMatchObject({ ok: false, diagnostics: [{ code: 'ADAPTER_ENTITY_VERSION_MISMATCH' }] });

    expect(toBusinessModuleUiDefinition(view(), { ...context, routePath: '//external.example/path' }))
      .toMatchObject({ ok: false, diagnostics: [{ code: 'ADAPTER_CONTEXT_INVALID' }] });
    expect(toBusinessModuleUiDefinition(view(), { ...context, routePath: '/sales/../admin' }))
      .toMatchObject({ ok: false, diagnostics: [{ code: 'ADAPTER_CONTEXT_INVALID' }] });
    expect(toBusinessModuleUiDefinition(view(), { ...context, routePath: '/sales/\norders' }))
      .toMatchObject({ ok: false, diagnostics: [{ code: 'ADAPTER_CONTEXT_INVALID' }] });

    expect(toBusinessModuleUiDefinition(view({ module_code: 'other_module' }), context))
      .toMatchObject({ ok: false, diagnostics: [{ code: 'ADAPTER_MODULE_REFERENCE_MISMATCH' }] });

    expect(toBusinessModuleUiDefinition(view({ module_code: '' }), context))
      .toMatchObject({ ok: false, diagnostics: [{ code: 'ADAPTER_MODULE_REFERENCE_MISMATCH' }] });
    expect(toBusinessModuleUiDefinition(view(), { ...context, applicationId: '   ' }))
      .toMatchObject({ ok: false, diagnostics: [{ code: 'ADAPTER_CONTEXT_INVALID' }] });

    expect(toBusinessModuleUiDefinition(view({ view_type: 'workspace' }), context))
      .toMatchObject({ ok: false, diagnostics: [{ code: 'ADAPTER_UNSUPPORTED_VIEW_TYPE' }] });

    expect(toBusinessModuleUiDefinition(view({
      permissions: { field_states: [{ field_id: 'status', state: 'masked' }] },
    }), context)).toMatchObject({
      ok: false,
      diagnostics: [{ code: 'ADAPTER_PERMISSION_STATE_UNSUPPORTED' }],
    });
  });

  it('rejects unrendered actions and Operation versions not present in the published snapshot', () => {
    expect(toBusinessModuleUiDefinition(view({
      actions: [{ action_id: 'open_order', operation_id: 'open_order', operation_version: 2, trigger: 'row_action' }],
    }), context)).toMatchObject({
      ok: false,
      diagnostics: [{ code: 'ADAPTER_ACTION_VERSION_UNPUBLISHED' }],
    });

    expect(toBusinessModuleUiDefinition(view({
      actions: [{ action_id: 'open_order', operation_id: 'open_order', operation_version: 1, trigger: 'click' }],
    }), context)).toMatchObject({
      ok: false,
      diagnostics: [{ code: 'ADAPTER_ACTION_TRIGGER_UNSUPPORTED' }],
    });
  });
});
