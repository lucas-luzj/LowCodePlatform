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
