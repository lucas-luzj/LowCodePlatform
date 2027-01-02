export type CellFormat =
  | 'plain_text'
  | 'money'
  | 'date'
  | 'date_time'
  | 'decimal'
  | 'number'
  | 'boolean';

function formatNumber(value: unknown): number | null {
  if (typeof value === 'number' && Number.isFinite(value)) {
    return value;
  }
  if (typeof value === 'string' && value.trim() !== '') {
    const parsed = Number(value);
    if (Number.isFinite(parsed)) {
      return parsed;
    }
  }
  return null;
}

export function formatFieldValue(
  value: unknown,
  format: CellFormat | string | undefined = 'plain_text',
  emptyText = '—',
): string {
  if (value === null || value === undefined || value === '') {
    return emptyText;
  }
  if (typeof value === 'object' && !Array.isArray(value)) {
    const result = value as Record<string, unknown>;
    if (result['kind'] === 'result' && result['protocol_version'] === '1.1.0') {
      if (result['masked'] === true) {
        return emptyText;
      }
      const typed = result['value'];
      if (typed === null || typeof typed !== 'object' || Array.isArray(typed)) {
        return emptyText;
      }
      const typedValue = typed as Record<string, unknown>;
      if (typedValue['value_type'] === 'null') {
        return emptyText;
      }
      const inner = typedValue['value'];
      if (typedValue['value_type'] === 'money' && inner !== null && typeof inner === 'object') {
        const money = inner as Record<string, unknown>;
        const numeric = formatNumber(money['amount']);
        const amount = numeric === null ? String(money['amount'] ?? emptyText) : numeric.toFixed(2);
        const currency = typeof money['currency'] === 'string' ? money['currency'] : '';
        return currency ? `${currency} ${amount}` : `¥${amount}`;
      }
      if (typedValue['value_type'] === 'quantity' && inner !== null && typeof inner === 'object') {
        const quantity = inner as Record<string, unknown>;
        const amount = quantity['value'];
        const unit = quantity['unit'];
        return typeof unit === 'string' && unit.length > 0
          ? `${String(amount ?? emptyText)} ${unit}`.trim()
          : String(amount ?? emptyText);
      }
      return formatFieldValue(inner, format, emptyText);
    }
  }
  if (typeof value === 'boolean') {
    return value ? '是' : '否';
  }
  if (format === 'boolean') {
    if (value === 'true' || value === 1) {
      return '是';
    }
    if (value === 'false' || value === 0) {
      return '否';
    }
  }
  if (format === 'money') {
    const numeric = formatNumber(value);
    return numeric === null ? String(value) : `¥${numeric.toFixed(2)}`;
  }
  if (format === 'decimal') {
    const numeric = formatNumber(value);
    return numeric === null ? String(value) : numeric.toFixed(2);
  }
  if (format === 'number') {
    const numeric = formatNumber(value);
    return numeric === null ? String(value) : String(numeric);
  }
  if (format === 'date') {
    return String(value).slice(0, 10);
  }
  if (format === 'date_time') {
    return String(value).replace('T', ' ').slice(0, 19);
  }
  return String(value);
}
