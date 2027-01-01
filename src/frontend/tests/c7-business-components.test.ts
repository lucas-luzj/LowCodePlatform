import { beforeEach, describe, expect, it } from 'vitest';
import type { RenderPlan } from '../src/shared/contracts';
import { clearRegistry, registerBuiltinComponents, resolveComponent } from '../src/ui-runtime/component-registry';
import { applyBindingDataToPlan } from '../src/ui-runtime/page-host/bindings';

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

  it('registers form.form and detail.detail through the builtin allowlist', () => {
    registerBuiltinComponents();
    expect(resolveComponent('form.form', '1.0.0').ok).toBe(true);
    expect(resolveComponent('detail.detail', '1.0.0').ok).toBe(true);
  });

  it('projects a single BQM row into form initial_values without creating a write request', () => {
    const plan = applyBindingDataToPlan(planWith('form.form'), {
      business_binding: {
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

  it('projects a single BQM row into detail.detail and fails closed on binding errors', () => {
    const success = applyBindingDataToPlan(planWith('detail.detail'), {
      business_binding: {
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
      business_binding: { status: 'forbidden', error: 'forbidden' },
    });
    if (failed.root_layout.type !== 'component') throw new Error('expected component root');
    expect(failed.root_layout.component.props).toMatchObject({
      loading: false,
      error: 'forbidden',
    });
    expect(failed.root_layout.component.props?.['record']).toBeUndefined();
  });
});
