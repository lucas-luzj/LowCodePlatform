import { describe, expect, it } from 'vitest';
import { formatFieldValue } from '../src/ui-runtime/data-adapters/format';

function result(value: unknown, masked = false) {
  return {
    kind: 'result',
    protocol_version: '1.1.0',
    field_id: 'computed_total',
    computed: true,
    masked,
    value,
    definition_version: 3,
    engine_semantic_version: '2.0.0',
  };
}

describe('computed field result formatting', () => {
  it('formats typed decimal and boolean values as ordinary field values', () => {
    expect(formatFieldValue(result({ value_type: 'decimal', value: '123.45' }), 'decimal')).toBe('123.45');
    expect(formatFieldValue(result({ value_type: 'boolean', value: true }), 'boolean')).toBe('是');
  });

  it('formats money and quantity result payloads', () => {
    expect(formatFieldValue(result({
      value_type: 'money',
      value: { amount: '88.50', currency: 'CNY' },
    }), 'money')).toBe('CNY 88.50');
    expect(formatFieldValue(result({
      value_type: 'quantity',
      value: { value: '5', unit: 'kg' },
    }), 'plain')).toBe('5 kg');
  });

  it('never reveals masked or null computed results', () => {
    expect(formatFieldValue(result({ value_type: 'decimal', value: '999.99' }, true), 'decimal')).toBe('—');
    expect(formatFieldValue(result({ value_type: 'null' }), 'decimal')).toBe('—');
  });
});
