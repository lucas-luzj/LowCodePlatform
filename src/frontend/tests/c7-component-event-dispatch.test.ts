import { describe, expect, it } from 'vitest';
import type { InteractionDefinition } from '../src/shared/contracts';
import { resolveRowActionDispatch } from '../src/ui-runtime/page-host/component-event-dispatch';
import type { ComponentEventPayload } from '../src/ui-runtime/renderer';

function rowActionInteraction(overrides: Partial<InteractionDefinition> = {}): InteractionDefinition {
  return {
    interaction_id: 'open_order',
    trigger: { type: 'row_action', source_node_id: 'orders_list', event_key: 'open_order' },
    input_mapping: [
      { target: 'order_id', source: 'context', path: 'selection.primary.id' },
      { target: 'expected_version', source: 'context', path: 'selection.primary.version' },
    ],
    action: {
      type: 'command',
      command: { operation_id: 'open_sales_order', operation_version: 2, target: { entity_id: 'sales_order' } },
    },
    ...overrides,
  };
}

describe('RenderPlan component row-action dispatch', () => {
  it('matches the declared row action and supplies the selected record to InteractionContext', () => {
    const payload: ComponentEventPayload = {
      event: 'row-action',
      component_id: 'data.data_list',
      node_id: 'orders_list',
      payload: {
        action: 'open_order',
        index: 0,
        row: { id: 'order-7', version: 4, data: { order_no: 'SO-007', total: 88 } },
      },
    };
    const base = { page: { id: 'orders' }, selection: { ids: ['order-7'] } };
    const result = resolveRowActionDispatch(payload, [rowActionInteraction()], base);

    expect(result?.interactions.map((item) => item.interaction_id)).toEqual(['open_order']);
    expect(result?.context.selection).toEqual({
      ids: ['order-7'],
      primary: { order_no: 'SO-007', total: 88, id: 'order-7', version: 4 },
    });
    expect(result?.context.page).toEqual({ id: 'orders' });
  });

  it('accepts the registered business list component using the same row-action contract', () => {
    const payload: ComponentEventPayload = {
      event: 'row-action',
      component_id: 'data.business_list',
      node_id: 'orders_list',
      payload: { action: 'open_order', row: { id: 'order-10', version: 2 }, index: 0 },
    };

    const result = resolveRowActionDispatch(payload, [rowActionInteraction()], {});

    expect(result?.interactions.map((item) => item.interaction_id)).toEqual(['open_order']);
    expect(result?.context.selection?.primary).toMatchObject({ id: 'order-10', version: 2 });
  });

  it('fails closed for unknown action ids, wrong source nodes and non-row events', () => {
    const payload: ComponentEventPayload = {
      event: 'row-action',
      component_id: 'data.data_list',
      node_id: 'orders_list',
      payload: { action: 'delete_order', row: { id: 'order-7' }, index: 0 },
    };
    expect(resolveRowActionDispatch(payload, [rowActionInteraction()], {})).toBeNull();
    expect(resolveRowActionDispatch(
      { ...payload, payload: { action: 'open_order', row: { id: 'order-7' }, index: 0 } },
      [rowActionInteraction({ trigger: { type: 'row_action', source_node_id: 'other_list' } })],
      {},
    )).toBeNull();
    expect(resolveRowActionDispatch({ ...payload, event: 'click' }, [rowActionInteraction()], {})).toBeNull();
    expect(resolveRowActionDispatch(
      { ...payload, component_id: 'core.button' },
      [rowActionInteraction()],
      {},
    )).toBeNull();
  });

  it('matches the component action event_key independently from interaction_id', () => {
    const payload: ComponentEventPayload = {
      event: 'row-action',
      component_id: 'data.data_list',
      node_id: 'orders_list',
      payload: { action: 'open-details', row: { id: 'order-8' }, index: 0 },
    };
    const interaction = rowActionInteraction({
      interaction_id: 'sales_order_open_detail_v2',
      trigger: { type: 'row_action', source_node_id: 'orders_list', event_key: 'open-details' },
    });

    const result = resolveRowActionDispatch(payload, [interaction], {});
    expect(result?.interactions.map((item) => item.interaction_id)).toEqual(['sales_order_open_detail_v2']);
    expect(result?.context.selection?.primary).toMatchObject({ id: 'order-8' });
  });

  it('fails closed when a row id is numeric instead of a BQM string identifier', () => {
    const payload: ComponentEventPayload = {
      event: 'row-action',
      component_id: 'data.data_list',
      node_id: 'orders_list',
      payload: { action: 'open_order', row: { id: 77, version: 1 }, index: 0 },
    };
    expect(resolveRowActionDispatch(payload, [rowActionInteraction()], {})).toBeNull();
  });

  it('fails closed when an action key ambiguously matches multiple interactions', () => {
    const payload: ComponentEventPayload = {
      event: 'row-action',
      component_id: 'data.data_list',
      node_id: 'orders_list',
      payload: { action: 'open_order', row: { id: 'order-9' }, index: 0 },
    };
    const first = rowActionInteraction({
      interaction_id: 'open_order_a',
      trigger: { type: 'row_action', event_key: 'open_order' },
    });
    const second = rowActionInteraction({
      interaction_id: 'open_order_b',
      trigger: { type: 'row_action', event_key: 'open_order' },
    });

    expect(resolveRowActionDispatch(payload, [first, second], {})).toBeNull();
  });

  it('fails closed when the row has no stable record id', () => {
    const payload: ComponentEventPayload = {
      event: 'row-action',
      component_id: 'data.data_list',
      node_id: 'orders_list',
      payload: { action: 'open_order', row: { order_no: 'SO-007' }, index: 0 },
    };
    expect(resolveRowActionDispatch(payload, [rowActionInteraction()], {})).toBeNull();
  });
});
