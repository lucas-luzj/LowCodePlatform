import { beforeEach, describe, expect, it } from 'vitest';
import { mount } from '@vue/test-utils';
import type { RenderPlan } from '../src/shared/contracts';
import { clearRegistry, registerBuiltinComponents, resolveComponent } from '../src/ui-runtime/component-registry';
import { applyBindingDataToPlan } from '../src/ui-runtime/page-host/bindings';
import { adaptPageDataViews } from '../src/ui-runtime/page-host/data-view-adapters';
import { createBlankDocument, createComponentNode } from '../src/designer/workbench';
import BusinessForm from '../src/ui-runtime/components/l2/BusinessForm.vue';
import BusinessDetail from '../src/ui-runtime/components/l2/BusinessDetail.vue';

function planWith(componentId: string): RenderPlan {
  return {
    plan_version: '1.0.0',
    page_id: 'business_page',
    revision: 1,
    root_layout: {
      type: 'component',
      id: 'business_component',
      component: {
        component_id: componentId,
        version: '1.0.0',
        props: { binding_id: 'business_binding' },
      },
    },
    components: [],
    bindings: [],
    interactions: [],
    diagnostics: [],
  };
}

describe('RenderPlan business form/detail components', () => {
  beforeEach(() => clearRegistry());

  it('renders a business form, validates required editable fields, and emits only its values', async () => {
    const wrapper = mount(BusinessForm, {
      props: {
        fields: [
          { field_id: 'order_no', label: '订单号', required: true },
          { field_id: 'status', label: '状态', readonly: true, required: true },
        ],
        initial_values: {},
      },
    });

    expect(wrapper.find('input[name="status"]').attributes('readonly')).toBeDefined();
    await wrapper.find('form').trigger('submit');
    expect(wrapper.text()).toContain('请填写订单号');
    expect(wrapper.emitted('submit')).toBeUndefined();

    await wrapper.find('input[name="order_no"]').setValue('SO-201');
    await wrapper.find('form').trigger('submit');

    const submitted = wrapper.emitted('submit')?.[0]?.[0] as { values: Record<string, unknown> };
    expect(submitted.values).toEqual({ order_no: 'SO-201' });
    wrapper.unmount();
  });

  it('does not render or submit a form when its binding is in error and exposes retry', async () => {
    const wrapper = mount(BusinessForm, {
      props: {
        fields: [{ field_id: 'order_no', label: '订单号' }],
        error: 'SINGLE_RECORD_BINDING_REQUIRED',
      },
    });

    expect(wrapper.find('form').exists()).toBe(false);
    expect(wrapper.text()).toContain('SINGLE_RECORD_BINDING_REQUIRED');
    await wrapper.find('button').trigger('click');
    expect(wrapper.emitted('retry')).toHaveLength(1);
    expect(wrapper.emitted('submit')).toBeUndefined();
    wrapper.unmount();
  });

  it('renders business detail values as read-only text', () => {
    const wrapper = mount(BusinessDetail, {
      props: {
        fields: [
          { field_id: 'order_no', label: '订单号' },
          { field_id: 'status', label: '状态' },
        ],
        record: { order_no: 'SO-202', status: 'approved' },
      },
    });

    expect(wrapper.text()).toContain('SO-202');
    expect(wrapper.text()).toContain('approved');
    expect(wrapper.find('input').exists()).toBe(false);
    wrapper.unmount();
  });

  it('does not route business form/detail semantic components through legacy data-view adapters', () => {
    for (const [pageId, componentId] of [
      ['sales_form', 'form.form'],
      ['sales_detail', 'detail.detail'],
    ] as const) {
      const document = createBlankDocument({ page_id: pageId, title: pageId, viewId: pageId });
      const view = document.views[0];
      if (!view || view.layout.type === 'component') throw new Error('expected root layout container');
      view.data_source = {
        binding_id: 'business_binding',
        source: { type: 'bqm_query', query_id: 'published_query', query_version: 2 },
      };
      view.layout.children = [createComponentNode(componentId, '1.0.0', {
        binding_id: 'business_binding',
        fields: [{ field_id: 'name', label: '名称' }],
      }, { id: 'business_semantic_node' })];

      expect(adaptPageDataViews(document).views).toEqual([]);
    }
  });

  it('registers form.form and detail.detail through the builtin allowlist', () => {
    registerBuiltinComponents();
    expect(resolveComponent('form.form', '1.0.0').ok).toBe(true);
    expect(resolveComponent('detail.detail', '1.0.0').ok).toBe(true);
  });

  it('projects BQM pagination metadata without inferring missing values', () => {
    const planWithBinding = planWith('data.business_list');
    planWithBinding.bindings = [{
      binding_id: 'business_binding',
      kind: 'bqm_query',
      query_id: 'published_query',
      query_version: 2,
      pagination: { mode: 'offset', page_size: 25 },
    }];
    const plan = applyBindingDataToPlan(planWithBinding, {
      business_binding: {
        binding_id: 'business_binding',
        status: 'success',
        data: {
          items: [{ id: 'row-1', data: { name: 'Alice' } }],
          page: 2,
          page_size: 25,
          total_count: 51,
          has_more: true,
        },
      },
    });
    if (plan.root_layout.type !== 'component') throw new Error('expected component root');
    expect(plan.root_layout.component.props).toMatchObject({
      page: 2,
      page_size: 25,
      total_count: 51,
      has_more: true,
      rows: [{ id: 'row-1', name: 'Alice' }],
    });
  });

  it('projects a single BQM row into form initial_values without creating a write request', () => {
    const plan = applyBindingDataToPlan(planWith('form.form'), {
      business_binding: {
        binding_id: 'business_binding',
        status: 'success',
        data: { rows: [{ id: 'record-1', version: 3, data: { name: 'Alice', amount: 12 } }] },
      },
    });
    if (plan.root_layout.type !== 'component') throw new Error('expected component root');
    expect(plan.root_layout.component.props).toMatchObject({
      loading: false,
      error: null,
      initial_values: { id: 'record-1', version: 3, name: 'Alice', amount: 12 },
    });
  });

  it('exposes retry for detail binding errors', async () => {
    const wrapper = mount(BusinessDetail, {
      props: {
        fields: [{ field_id: 'order_no', label: '订单号' }],
        error: 'SINGLE_RECORD_BINDING_REQUIRED',
      },
    });

    expect(wrapper.text()).toContain('SINGLE_RECORD_BINDING_REQUIRED');
    await wrapper.find('button').trigger('click');
    expect(wrapper.emitted('retry')).toHaveLength(1);
    wrapper.unmount();
  });

  it('does not select an arbitrary row for single-record form/detail bindings', () => {
    for (const componentId of ['form.form', 'detail.detail']) {
      const plan = applyBindingDataToPlan(planWith(componentId), {
        business_binding: {
          binding_id: 'business_binding',
          status: 'success',
          data: {
            rows: [
              { id: 'record-1', version: 1, data: { name: 'Alice' } },
              { id: 'record-2', version: 1, data: { name: 'Bob' } },
            ],
          },
        },
      });
      if (plan.root_layout.type !== 'component') throw new Error('expected component root');
      expect(plan.root_layout.component.props).toMatchObject({
        loading: false,
        error: 'SINGLE_RECORD_BINDING_REQUIRED',
      });
      if (componentId === 'form.form') {
        expect(plan.root_layout.component.props?.['initial_values']).toEqual({});
      } else {
        expect(plan.root_layout.component.props?.['record']).toBeNull();
      }
    }
  });

  it('projects a single BQM row into detail.detail and fails closed on binding errors', () => {
    const success = applyBindingDataToPlan(planWith('detail.detail'), {
      business_binding: {
        binding_id: 'business_binding',
        status: 'success',
        data: { rows: [{ id: 'record-2', data: { name: 'Bob' } }] },
      },
    });
    if (success.root_layout.type !== 'component') throw new Error('expected component root');
    expect(success.root_layout.component.props).toMatchObject({
      loading: false,
      error: null,
      record: { id: 'record-2', name: 'Bob' },
    });

    const failed = applyBindingDataToPlan(planWith('detail.detail'), {
      business_binding: { binding_id: 'business_binding', status: 'forbidden', data: null, error: 'forbidden' },
    });
    if (failed.root_layout.type !== 'component') throw new Error('expected component root');
    expect(failed.root_layout.component.props).toMatchObject({
      loading: false,
      error: 'forbidden',
    });
    expect(failed.root_layout.component.props?.['record']).toBeUndefined();
  });
});
