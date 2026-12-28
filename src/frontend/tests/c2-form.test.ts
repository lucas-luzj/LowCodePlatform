import { flushPromises, mount } from '@vue/test-utils';
import { describe, expect, it, vi } from 'vitest';
import type {
  BusinessRecordResult,
  FieldDefinition,
  FormDataSource,
} from '../src/ui-runtime/data-adapters';
import { DataAdapterError as DataAdapterErrorClass } from '../src/ui-runtime/data-adapters';
import type { FormDefinition, FormSubmitContext, FormSubmitPayload } from '../src/ui-runtime/form';
import {
  FormRenderer,
  buildRecordPayload,
  buildUpdateData,
  createFormController,
  parseFormDefinition,
} from '../src/ui-runtime/form';

const FIELDS_ORDER: FieldDefinition[] = [
  {
    field_id: 'order_no',
    name: '订单号',
    type: 'string',
    required: true,
    constraints: { max_length: 32 },
  },
  { field_id: 'customer_name', name: '客户', type: 'string', required: true },
  {
    field_id: 'order_type',
    name: '类型',
    type: 'enum',
    type_config: { values: ['normal', 'urgent'] },
    default: 'normal',
  },
  { field_id: 'amount', name: '金额', type: 'decimal', constraints: { min: 0 } },
  { field_id: 'is_paid', name: '已支付', type: 'boolean' },
  { field_id: 'order_date', name: '日期', type: 'date' },
  { field_id: 'remark', name: '备注', type: 'string' },
  { field_id: 'contact_phone', name: '联系电话', type: 'string', permission: 'masked' },
  { field_id: 'access_token', name: '访问令牌', type: 'string', permission: 'write_only' },
  { field_id: 'secret_flag', name: '隐藏标记', type: 'string', permission: 'hidden' },
  { field_id: 'locked_code', name: '锁定编号', type: 'string', readonly: true },
];

const FIELDS_ITEM: FieldDefinition[] = [
  { field_id: 'product_name', name: '商品', type: 'string', required: true },
  { field_id: 'quantity', name: '数量', type: 'integer', required: true, constraints: { min: 1 } },
  { field_id: 'price', name: '单价', type: 'decimal' },
  { field_id: 'internal_note', name: '内部备注', type: 'string', permission: 'hidden' },
];

const FIELDS_CUSTOMER: FieldDefinition[] = [
  { field_id: 'customer_name', name: '客户名称', type: 'string', required: true },
  { field_id: 'level', name: '等级', type: 'enum', type_config: { values: ['A', 'B'] } },
  { field_id: 'vip', name: 'VIP', type: 'boolean' },
  { field_id: 'credit_limit', name: '信用额度', type: 'decimal' },
];

function rawOrderForm() {
  return {
    form_id: 'sales_order_form',
    title: '销售订单',
    entity_id: 'sales_order',
    entity_code: 'SalesOrder',
    entity_fields: FIELDS_ORDER,
    fields: [
      { field_id: 'order_no', group: 'basic', label: '订单号' },
      { field_id: 'customer_name', group: 'basic' },
      { field_id: 'order_type', group: 'basic' },
      { field_id: 'amount', group: 'basic' },
      { field_id: 'is_paid', group: 'basic' },
      { field_id: 'order_date', group: 'basic' },
      { field_id: 'contact_phone', group: 'basic' },
      { field_id: 'access_token', group: 'basic' },
      { field_id: 'locked_code', group: 'basic' },
      { field_id: 'secret_flag', group: 'basic' },
      {
        field_id: 'remark',
        group: 'advanced',
        visible_when: { field_id: 'order_type', operator: 'eq', value: 'urgent' },
      },
    ],
    groups: [
      { group_id: 'basic', title: '基本信息' },
      {
        group_id: 'advanced',
        title: '附加信息',
        visible_when: { field_id: 'amount', operator: 'gt', value: 0 },
      },
    ],
    children: [
      {
        relationship_id: 'sales_order_item',
        title: '订单明细',
        entity_id: 'sales_order_item',
        entity_fields: FIELDS_ITEM,
        fields: [
          { field_id: 'product_name' },
          { field_id: 'quantity' },
          { field_id: 'price' },
          { field_id: 'internal_note' },
        ],
        min_rows: 0,
        max_rows: 5,
        default_rows: 1,
        allow_add: true,
        allow_remove: true,
      },
    ],
  };
}

function rawCustomerForm() {
  return {
    form_id: 'customer_form',
    title: '客户表单',
    entity_id: 'customer',
    entity_fields: FIELDS_CUSTOMER,
    fields: [
      { field_id: 'customer_name' },
      { field_id: 'level' },
      { field_id: 'vip' },
      { field_id: 'credit_limit' },
    ],
  };
}

function parseOk(raw: unknown): FormDefinition {
  const result = parseFormDefinition(raw);
  expect(result.ok).toBe(true);
  expect(result.definition).toBeDefined();
  return result.definition as FormDefinition;
}

function validValues(): Record<string, unknown> {
  return {
    order_no: 'SO-001',
    customer_name: '客户甲',
    order_type: 'urgent',
    amount: 100,
    is_paid: true,
    order_date: '2026-01-02',
    remark: '加急处理',
    access_token: 'tok-123',
    secret_flag: 'secret-value',
    locked_code: 'LOCK-1',
  };
}

function validChildRows(): Record<string, Array<Record<string, unknown>>> {
  return {
    sales_order_item: [
      { product_name: '商品A', quantity: 2, price: 10, internal_note: 'hidden-note' },
    ],
  };
}

function makeRecord(version = 3): BusinessRecordResult {
  return {
    id: '11111111-1111-4111-8111-111111111111',
    application_id: 'app-1',
    entity_id: 'entity-1',
    entity_code: 'SalesOrder',
    version,
    data: { order_no: 'SO-001' },
    system: {
      created_by: 'u1',
      created_at: '2026-01-01T00:00:00Z',
      modified_by: 'u1',
      modified_at: '2026-01-02T00:00:00Z',
      definition_version: 1,
      mapping_version: 1,
    },
  };
}

describe('FormDefinition 解析与字段类型驱动控件', () => {
  it('绑定 Definition 字段并按字段类型推导控件、默认值与分组', () => {
    const definition = parseOk(rawOrderForm());
    expect(definition.form_id).toBe('sales_order_form');
    expect(definition.entity_code).toBe('SalesOrder');
    const byId = new Map(definition.fields.map((field) => [field.field_id, field]));
    expect(byId.get('order_no')).toMatchObject({
      field_id: 'order_no',
      label: '订单号',
      control: 'text',
      required: true,
      readonly: false,
      disabled: false,
      permission: 'edit',
      group: 'basic',
    });
    expect(byId.get('order_type')).toMatchObject({
      control: 'select',
      default_value: 'normal',
      options: ['normal', 'urgent'],
    });
    expect(byId.get('is_paid')?.control).toBe('checkbox');
    expect(byId.get('order_date')?.control).toBe('date');
    expect(byId.get('amount')?.control).toBe('number');
    expect(byId.get('locked_code')?.readonly).toBe(true);
    expect(byId.get('access_token')?.permission).toBe('write_only');
    expect(byId.get('secret_flag')?.permission).toBe('hidden');
    expect(definition.groups.map((group) => group.group_id)).toEqual(['basic', 'advanced']);

    expect(definition.children).toHaveLength(1);
    const child = definition.children[0];
    expect(child?.relationship_id).toBe('sales_order_item');
    expect(child?.fields.find((field) => field.field_id === 'quantity')?.control).toBe('number');
    expect(child?.fields.find((field) => field.field_id === 'internal_note')?.permission).toBe('hidden');
  });

  it('拒绝不存在的字段引用、错误控件类型、未知分组与源码字段', () => {
    const base = rawOrderForm();
    const unknownField = parseFormDefinition({
      ...base,
      fields: [{ field_id: 'not_in_definition', group: 'basic' }],
    });
    expect(unknownField.ok).toBe(false);
    expect(unknownField.diagnostics.some((item) => item.code === 'FORM_FIELD_UNKNOWN')).toBe(true);

    const mismatch = parseFormDefinition({
      ...base,
      fields: [{ field_id: 'order_no', control: 'checkbox', group: 'basic' }],
    });
    expect(mismatch.ok).toBe(false);
    expect(mismatch.diagnostics.some((item) => item.code === 'CONTROL_TYPE_MISMATCH')).toBe(true);

    const badGroup = parseFormDefinition({
      ...base,
      fields: [{ field_id: 'order_no', group: 'missing_group' }],
    });
    expect(badGroup.ok).toBe(false);
    expect(badGroup.diagnostics.some((item) => item.code === 'UNKNOWN_GROUP')).toBe(true);

    const scriptField = parseFormDefinition({ ...base, handler: 'evil()' });
    expect(scriptField.ok).toBe(false);
    expect(scriptField.diagnostics.some((item) => item.code === 'FORBIDDEN_FIELD')).toBe(true);
  });
});

describe('未硬编码 Entity Definition 驱动动态表单', () => {
  it('两份不同字段配置渲染各自控件', async () => {
    const orderDef = parseOk(rawOrderForm());
    const orderWrapper = mount(FormRenderer, {
      props: { definition: orderDef, initialValues: { amount: 100 } },
    });
    expect(orderWrapper.text()).toContain('订单号');
    expect(orderWrapper.text()).toContain('客户');
    expect(orderWrapper.find('[data-field-id="order_no"] input[type="text"]').exists()).toBe(true);
    expect(orderWrapper.find('[data-field-id="is_paid"] input[type="checkbox"]').exists()).toBe(true);
    expect(orderWrapper.find('[data-field-id="order_date"] input[type="date"]').exists()).toBe(true);
    const typeOptions = orderWrapper
      .findAll('[data-field-id="order_type"] select option')
      .map((option) => option.element.getAttribute('value'));
    expect(typeOptions).toContain('normal');
    expect(typeOptions).toContain('urgent');
    expect(orderWrapper.find('[data-field-id="secret_flag"]').exists()).toBe(false);
    expect(orderWrapper.find('[data-field-id="access_token"]').exists()).toBe(true);
    orderWrapper.unmount();

    const customerDef = parseOk(rawCustomerForm());
    const customerWrapper = mount(FormRenderer, { props: { definition: customerDef } });
    expect(customerWrapper.text()).toContain('客户名称');
    expect(customerWrapper.text()).toContain('等级');
    expect(customerWrapper.find('[data-field-id="vip"] input[type="checkbox"]').exists()).toBe(true);
    expect(customerWrapper.find('[data-field-id="credit_limit"] input[type="number"]').exists()).toBe(true);
    expect(customerWrapper.text()).not.toContain('订单号');
    expect(customerWrapper.find('[data-field-id="order_no"]').exists()).toBe(false);
    customerWrapper.unmount();
  });
});

describe('条件显示、分组与默认值', () => {
  it('字段与分组 visible_when 根据值联动', () => {
    const definition = parseOk(rawOrderForm());
    const controller = createFormController({ definition, initialValues: { amount: 0 } });
    expect(controller.values.value.order_type).toBe('normal');
    const groupIds = () => controller.visibleGroups.value.map((entry) => entry.group?.group_id ?? null);
    expect(groupIds()).toEqual(['basic']);
    expect(controller.visibleChildFields('sales_order_item', {}).map((field) => field.field_id)).toEqual([
      'product_name',
      'quantity',
      'price',
    ]);

    controller.setValue('amount', 100);
    expect(groupIds()).toEqual(['basic']);
    controller.setValue('order_type', 'urgent');
    expect(groupIds()).toEqual(['basic', 'advanced']);
    const advanced = controller.visibleGroups.value.find((entry) => entry.group?.group_id === 'advanced');
    expect(advanced?.fields.map((field) => field.field_id)).toEqual(['remark']);

    controller.setValue('amount', 0);
    expect(groupIds()).toEqual(['basic']);
  });

  it('FormRenderer 按条件显示/隐藏字段', async () => {
    const definition = parseOk(rawOrderForm());
    const wrapper = mount(FormRenderer, {
      props: { definition, initialValues: { amount: 100, order_type: 'normal' } },
    });
    expect(wrapper.find('[data-field-id="remark"]').exists()).toBe(false);
    await wrapper.find('[data-field-id="order_type"] select').setValue('urgent');
    expect(wrapper.find('[data-field-id="remark"]').exists()).toBe(true);
    await wrapper.find('[data-field-id="amount"] input').setValue('0');
    expect(wrapper.find('[data-field-id="remark"]').exists()).toBe(false);
    wrapper.unmount();
  });
});

describe('必填/格式校验与主从明细', () => {
  it('本地校验覆盖主字段与明细行，并支持明细增删与局部校验', () => {
    const definition = parseOk(rawOrderForm());
    const controller = createFormController({ definition, initialValues: { amount: 100, order_type: 'urgent' } });
    expect(controller.childRows.value.sales_order_item).toHaveLength(1);

    expect(controller.validate()).toBe(false);
    expect(controller.errors.value.order_no?.length).toBeGreaterThan(0);
    expect(controller.errors.value.customer_name?.length).toBeGreaterThan(0);
    expect(controller.errors.value['sales_order_item[0].product_name']?.length).toBeGreaterThan(0);
    expect(controller.errors.value['sales_order_item[0].quantity']?.length).toBeGreaterThan(0);

    controller.setValue('order_no', 'SO-001');
    controller.setValue('customer_name', '客户甲');
    controller.setValue('order_date', 'bad-date');
    controller.setValue('amount', -1);
    controller.setChildValue('sales_order_item', 0, 'product_name', '商品A');
    controller.setChildValue('sales_order_item', 0, 'quantity', 0);
    expect(controller.validate()).toBe(false);
    expect(controller.errors.value.order_date?.some((message) => message.includes('日期'))).toBe(true);
    expect(controller.errors.value.amount?.some((message) => message.includes('不能小于'))).toBe(true);
    expect(controller.errors.value['sales_order_item[0].quantity']?.some((message) => message.includes('不能小于'))).toBe(true);

    controller.setValue('order_date', '2026-01-02');
    controller.setValue('amount', 100);
    controller.setChildValue('sales_order_item', 0, 'quantity', 2);
    expect(controller.validate()).toBe(true);

    expect(controller.addChildRow('sales_order_item')).toBe(true);
    expect(controller.childRows.value.sales_order_item).toHaveLength(2);
    expect(controller.validate()).toBe(false);
    expect(controller.errors.value['sales_order_item[1].product_name']?.length).toBeGreaterThan(0);
    expect(controller.removeChildRow('sales_order_item', 1)).toBe(true);
    expect(controller.childRows.value.sales_order_item).toHaveLength(1);
    expect(controller.validate()).toBe(true);
  });

  it('min_rows/max_rows 约束明细增删', () => {
    const definition = parseOk(rawOrderForm());
    const child = definition.children[0];
    if (!child) {
      throw new Error('缺少明细定义');
    }
    child.min_rows = 1;
    child.max_rows = 1;
    const controller = createFormController({ definition, initialChildRows: { sales_order_item: [] } });
    expect(controller.addChildRow('sales_order_item')).toBe(true);
    expect(controller.addChildRow('sales_order_item')).toBe(false);
    expect(controller.removeChildRow('sales_order_item', 0)).toBe(false);
  });
});

describe('A-2 主从提交结构与字段权限', () => {
  it('buildRecordPayload 构造 { data, children: { relationshipCode: [...] } }', () => {
    const definition = parseOk(rawOrderForm());
    const payload = buildRecordPayload(definition, validValues(), validChildRows());
    expect(payload).toEqual({
      data: {
        order_no: 'SO-001',
        customer_name: '客户甲',
        order_type: 'urgent',
        amount: 100,
        is_paid: true,
        order_date: '2026-01-02',
        remark: '加急处理',
        access_token: 'tok-123',
      },
      children: {
        sales_order_item: [{ product_name: '商品A', quantity: 2, price: 10 }],
      },
    });
    expect(payload.data.secret_flag).toBeUndefined();
    expect(payload.data.locked_code).toBeUndefined();
    expect(payload.children?.sales_order_item?.[0]?.internal_note).toBeUndefined();

    const updateData = buildUpdateData(definition, validValues());
    expect(updateData).not.toHaveProperty('children');
    expect(updateData.order_no).toBe('SO-001');
  });

  it('无明细行时不输出 children，条件隐藏字段不提交', () => {
    const definition = parseOk(rawOrderForm());
    const values = { ...validValues(), order_type: 'normal' };
    const payload = buildRecordPayload(definition, values, { sales_order_item: [] });
    expect(payload.children).toBeUndefined();
    expect(payload.data.remark).toBeUndefined();
  });
});

describe('提交、服务端诊断映射与乐观并发', () => {
  it('onSubmit 携带 expected_version/If-Match，成功后更新版本', async () => {
    const definition = parseOk(rawOrderForm());
    const onSubmit = vi.fn(async (_payload: FormSubmitPayload, _context: FormSubmitContext) => ({
      record: makeRecord(3),
    }));
    const controller = createFormController({
      definition,
      initialValues: validValues(),
      initialChildRows: validChildRows(),
      recordId: '11111111-1111-4111-8111-111111111111',
      expectedVersion: 2,
      onSubmit,
    });
    const outcome = await controller.submit();
    expect(outcome.ok).toBe(true);
    expect(onSubmit).toHaveBeenCalledTimes(1);
    const [payload, context] = onSubmit.mock.calls[0] ?? [];
    expect(payload).toEqual({
      data: {
        order_no: 'SO-001',
        customer_name: '客户甲',
        order_type: 'urgent',
        amount: 100,
        is_paid: true,
        order_date: '2026-01-02',
        remark: '加急处理',
        access_token: 'tok-123',
      },
      children: {
        sales_order_item: [{ product_name: '商品A', quantity: 2, price: 10 }],
      },
    });
    expect(context).toMatchObject({
      mode: 'edit',
      entityId: 'sales_order',
      entityCode: 'SalesOrder',
      recordId: '11111111-1111-4111-8111-111111111111',
      expectedVersion: 2,
      ifMatch: '"2"',
    });
    expect(controller.status.value).toBe('success');
    expect(controller.recordVersion.value).toBe(3);
    expect(controller.etag.value).toBe('"3"');
  });

  it('编辑模式缺少版本信息时按 A-2 契约拒绝提交，不静默覆盖', async () => {
    const definition = parseOk(rawOrderForm());
    const onSubmit = vi.fn();
    const controller = createFormController({
      definition,
      initialValues: validValues(),
      initialChildRows: validChildRows(),
      recordId: '11111111-1111-4111-8111-111111111111',
      mode: 'edit',
      onSubmit,
    });
    const outcome = await controller.submit();
    expect(outcome.ok).toBe(false);
    if (!outcome.ok) {
      expect(outcome.reason).toBe('precondition');
    }
    expect(onSubmit).not.toHaveBeenCalled();
    expect(controller.status.value).toBe('error');
    expect(controller.error.value?.code).toBe('PRECONDITION_REQUIRED');
    expect(controller.error.value?.kind).toBe('precondition_required');
  });

  it('409 冲突明确提示且不覆盖本地值/版本', async () => {
    const definition = parseOk(rawOrderForm());
    const conflictError = new DataAdapterErrorClass({
      kind: 'conflict',
      code: 'RECORD_VERSION_CONFLICT',
      message: '记录已被其他用户修改',
      status: 409,
      correlationId: 'corr-409',
    });
    const onSubmit = vi.fn().mockRejectedValue(conflictError);
    const controller = createFormController({
      definition,
      initialValues: validValues(),
      initialChildRows: validChildRows(),
      recordId: '11111111-1111-4111-8111-111111111111',
      expectedVersion: 2,
      onSubmit,
    });
    const outcome = await controller.submit();
    expect(outcome.ok).toBe(false);
    if (!outcome.ok) {
      expect(outcome.reason).toBe('conflict');
    }
    expect(controller.status.value).toBe('conflict');
    expect(controller.conflict.value).toBe(true);
    expect(controller.error.value?.code).toBe('RECORD_VERSION_CONFLICT');
    expect(controller.values.value.customer_name).toBe('客户甲');
    expect(controller.recordVersion.value).toBe(2);
    expect(onSubmit).toHaveBeenCalledTimes(1);
  });

  it('422 服务端字段诊断按字段路径映射到主表与明细控件', async () => {
    const definition = parseOk(rawOrderForm());
    const validationError = new DataAdapterErrorClass({
      kind: 'unprocessable',
      code: 'VALIDATION_FAILED',
      message: '字段校验失败',
      status: 422,
      diagnostics: [
        { severity: 'error', code: 'FIELD_REQUIRED', message: '订单号已存在', path: 'data.order_no' },
        { severity: 'error', code: 'FIELD_FORMAT_INVALID', message: '日期格式错误', path: 'data.order_date' },
        {
          severity: 'error',
          code: 'FIELD_VALUE_OUT_OF_RANGE',
          message: '数量必须大于 0',
          path: 'children.sales_order_item[0].data.quantity',
        },
        { severity: 'error', code: 'GENERAL_ERROR', message: '服务端通用错误', path: '' },
      ],
    });
    const onSubmit = vi.fn().mockRejectedValue(validationError);
    const controller = createFormController({
      definition,
      initialValues: validValues(),
      initialChildRows: validChildRows(),
      onSubmit,
    });
    const outcome = await controller.submit();
    expect(outcome.ok).toBe(false);
    if (!outcome.ok) {
      expect(outcome.reason).toBe('validation');
    }
    expect(controller.status.value).toBe('validation_error');
    expect(controller.errors.value.order_no).toContain('订单号已存在');
    expect(controller.errors.value.order_date).toContain('日期格式错误');
    expect(controller.errors.value['sales_order_item[0].quantity']).toContain('数量必须大于 0');
    expect(controller.diagnosticsByPath.value.order_no?.[0]?.code).toBe('FIELD_REQUIRED');
    expect(controller.diagnosticsByPath.value['sales_order_item[0].quantity']?.[0]?.code).toBe(
      'FIELD_VALUE_OUT_OF_RANGE',
    );
    expect(controller.generalErrors.value[0]?.code).toBe('GENERAL_ERROR');
    expect(controller.fieldErrors('sales_order_item[0].quantity')).toContain('数量必须大于 0');
  });

  it('FormRenderer 展示服务端字段错误与 409 冲突提示', async () => {
    const definition = parseOk(rawOrderForm());
    const validationError = new DataAdapterErrorClass({
      kind: 'unprocessable',
      code: 'VALIDATION_FAILED',
      message: '字段校验失败',
      status: 422,
      diagnostics: [
        { severity: 'error', code: 'FIELD_REQUIRED', message: '订单号已存在', path: 'data.order_no' },
        {
          severity: 'error',
          code: 'FIELD_VALUE_OUT_OF_RANGE',
          message: '数量必须大于 0',
          path: 'children.sales_order_item[0].data.quantity',
        },
      ],
    });
    const errorWrapper = mount(FormRenderer, {
      props: {
        definition,
        initialValues: validValues(),
        initialChildRows: validChildRows(),
        onSubmit: vi.fn().mockRejectedValue(validationError),
      },
    });
    await errorWrapper.find('form.f9-form').trigger('submit');
    await flushPromises();
    expect(errorWrapper.find('[data-field-id="order_no"] [data-field-error="order_no"]').text()).toContain('订单号已存在');
    expect(
      errorWrapper.find('[data-relationship-id="sales_order_item"] [data-field-error="quantity"]').text(),
    ).toContain('数量必须大于 0');
    errorWrapper.unmount();

    const conflictError = new DataAdapterErrorClass({
      kind: 'conflict',
      code: 'RECORD_VERSION_CONFLICT',
      message: '记录已被其他用户修改',
      status: 409,
    });
    const conflictWrapper = mount(FormRenderer, {
      props: {
        definition,
        initialValues: validValues(),
        initialChildRows: validChildRows(),
        recordId: '11111111-1111-4111-8111-111111111111',
        expectedVersion: 2,
        onSubmit: vi.fn().mockRejectedValue(conflictError),
      },
    });
    await conflictWrapper.find('form.f9-form').trigger('submit');
    await flushPromises();
    expect(conflictWrapper.find('[data-form-state="conflict"]').exists()).toBe(true);
    expect(conflictWrapper.find('[data-form-state="conflict"]').text()).toContain('数据已被其他用户修改');
    expect(conflictWrapper.emitted('conflict')).toBeDefined();
    const orderNoInput = conflictWrapper.find('[data-field-id="order_no"] input').element as HTMLInputElement;
    expect(orderNoInput.value).toBe('SO-001');
    conflictWrapper.unmount();
  });

  it('FormController 通过 FormDataSource 创建与更新记录', async () => {
    const definition = parseOk(rawOrderForm());
    const create = vi.fn().mockResolvedValue(makeRecord(1));
    const update = vi.fn().mockResolvedValue(makeRecord(2));
    const dataSource: FormDataSource = { create, update };
    const createController = createFormController({
      definition,
      dataSource,
      initialValues: validValues(),
      initialChildRows: validChildRows(),
      mode: 'create',
    });
    const created = await createController.submit();
    expect(created.ok).toBe(true);
    expect(create).toHaveBeenCalledTimes(1);
    expect(create.mock.calls[0]?.[0]).toBe('SalesOrder');
    expect(create.mock.calls[0]?.[1]).toEqual({
      data: {
        order_no: 'SO-001',
        customer_name: '客户甲',
        order_type: 'urgent',
        amount: 100,
        is_paid: true,
        order_date: '2026-01-02',
        remark: '加急处理',
        access_token: 'tok-123',
      },
      children: {
        sales_order_item: [{ product_name: '商品A', quantity: 2, price: 10 }],
      },
    });

    const updateController = createFormController({
      definition,
      dataSource,
      initialValues: validValues(),
      initialChildRows: validChildRows(),
      recordId: '11111111-1111-4111-8111-111111111111',
      expectedVersion: 5,
      mode: 'edit',
    });
    const updated = await updateController.submit();
    expect(updated.ok).toBe(true);
    expect(update).toHaveBeenCalledTimes(1);
    expect(update.mock.calls[0]?.[3]).toBe(5);
    expect(update.mock.calls[0]?.[2]).not.toHaveProperty('children');
  });
});
