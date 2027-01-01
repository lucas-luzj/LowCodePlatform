import type { InteractionDefinition } from '../../shared/contracts';
import type { InteractionContext } from '../interaction-runtime/types';
import type { ComponentEventPayload } from '../renderer';

export interface RowActionDispatch {
  interactions: InteractionDefinition[];
  context: InteractionContext;
}

/** Resolve a DataList row-action event into existing, declared Interaction commands. */
export function resolveRowActionDispatch(
  payload: ComponentEventPayload,
  interactions: InteractionDefinition[],
  baseContext: InteractionContext,
): RowActionDispatch | null {
  // Only the registered data list component may originate row actions. Do not let an
  // arbitrary/custom component forge a row-action payload for a node with an interaction.
  if (payload.event !== 'row-action'
    || !['data.data_list', 'data.business_list'].includes(payload.component_id)
    || !isRecord(payload.payload)) {
    return null;
  }
  const actionId = payload.payload['action'];
  if (typeof actionId !== 'string' || actionId.length === 0) {
    return null;
  }

  const row = payload.payload['row'];
  if (!isRecord(row)) {
    return null;
  }
  const rowData = isRecord(row['data']) ? row['data'] : row;
  // BQM record identifiers are strings. Numeric values are not a valid
  // target_record_id and must not be coerced into a business operation target.
  const recordId = typeof row['id'] === 'string' && row['id'].length > 0
    ? row['id']
    : undefined;
  if (recordId === undefined) {
    return null;
  }
  const recordVersion = typeof row['version'] === 'number' && Number.isInteger(row['version']) && row['version'] >= 1
    ? row['version']
    : undefined;

  const matched = interactions.filter((interaction) => {
    if (interaction.trigger?.type !== 'row_action') {
      return false;
    }
    if (interaction.trigger.source_node_id && interaction.trigger.source_node_id !== payload.node_id) {
      return false;
    }
    // event_key is the component-facing action identifier; it is intentionally
    // independent from interaction_id, which is the runtime's internal identity.
    return interaction.trigger.event_key
      ? interaction.trigger.event_key === actionId
      : interaction.interaction_id === actionId;
  });
  // An action key must resolve to exactly one declared interaction. Dispatching
  // several matches would turn an ambiguous UI event into multiple commands.
  if (matched.length !== 1) {
    return null;
  }

  return {
    interactions: matched,
    context: {
      ...baseContext,
      selection: {
        ...(baseContext.selection ?? {}),
        primary: {
          ...rowData,
          ...(recordId !== undefined ? { id: recordId } : {}),
          ...(recordVersion !== undefined ? { version: recordVersion } : {}),
        },
      },
    },
  };
}

function isRecord(value: unknown): value is Record<string, unknown> {
  return typeof value === 'object' && value !== null && !Array.isArray(value);
}
