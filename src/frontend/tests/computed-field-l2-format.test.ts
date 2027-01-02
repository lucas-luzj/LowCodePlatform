import { describe, expect, it } from 'vitest';
import { formatFieldValue } from '../src/ui-runtime/components/l2/format';

describe('L2 computed result formatting', () => {
  it('unwraps typed scalar results and respects masking', () => {
    const result = {
      kind: 'result',
      protocol_version: '1.1.0',
      field_id: 'computed_amount',
      computed: true,
      masked: false,
      value: { value_type: 'decimal', value: '12.50' },
      definition_version: 1,
      engine_semantic_version: '2.0.0',
    };
    expect(formatFieldValue(result, 'decimal')).toBe('12.50');
    expect(formatFieldValue({ ...result, masked: true }, 'decimal')).toBe('—');
  });

  it('formats typed money and quantity values', () => {
    expect(formatFieldValue({
      kind: 'result',
      protocol_version: '1.1.0',
      field_id: 'computed_money',
      computed: true,
      masked: false,
      value: { value_type: 'money', value: { amount: '15.25', currency: 'CNY' } },
      definition_version: 1,
      engine_semantic_version: '2.0.0',
    }, 'money')).toBe('CNY 15.25');
    expect(formatFieldValue({
      kind: 'result',
      protocol_version: '1.1.0',
      field_id: 'computed_quantity',
      computed: true,
      masked: false,
      value: { value_type: 'quantity', value: { value: '3', unit: 'kg' } },
      definition_version: 1,
      engine_semantic_version: '2.0.0',
    }, 'plain_text')).toBe('3 kg');
  });
});
