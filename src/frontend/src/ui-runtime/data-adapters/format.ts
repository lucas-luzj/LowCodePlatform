export type DisplayFormat = 'plain' | 'date' | 'datetime' | 'decimal' | 'money' | 'boolean' | 'enum' | 'reference';

function isPlainRecord(value: unknown): value is Record<string, unknown> {
  return typeof value === 'object' && value !== null && !Array.isArray(value);
}

/**
 * 仅做只读展示格式化，不执行脱敏或还原。
 * Masked 字段直接展示服务端返回的脱敏值。
 */
export function formatFieldValue(value: unknown, format?: DisplayFormat): string {
  if (value === null || value === undefined) {
    return '—';
  }
  if (typeof value === 'boolean') {
    return value ? '是' : '否';
  }
  if (Array.isArray(value)) {
    return value.map((item) => formatFieldValue(item)).join(', ');
  }
  if (isPlainRecord(value)) {
    if (value['kind'] === 'result' && value['protocol_version'] === '1.1.0') {
      if (value['masked'] === true) {
        return '—';
      }
      const typedValue = value['value'];
      if (!isPlainRecord(typedValue) || typedValue['value_type'] === 'null') {
        return '—';
      }
      const innerValue = typedValue['value'];
      if (typedValue['value_type'] === 'quantity' && isPlainRecord(innerValue)) {
        const amount = innerValue['value'];
        const unit = innerValue['unit'];
        return typeof unit === 'string' && unit.length > 0
          ? `${String(amount ?? '')} ${unit}`.trim()
          : String(amount ?? '');
      }
      if (typedValue['value_type'] === 'money') {
        return formatFieldValue(innerValue, 'money');
      }
      return formatFieldValue(innerValue, format);
    }
    if (format === 'money' && 'amount' in value) {
      const amount = value['amount'];
      const currency = value['currency'];
      if (typeof currency === 'string' && currency.length > 0) {
        return `${currency} ${String(amount ?? '')}`.trim();
      }
      return String(amount ?? '');
    }
    try {
      return JSON.stringify(value);
    } catch {
      return String(value);
    }
  }
  if (format === 'datetime' && typeof value === 'string') {
    return value.replace('T', ' ');
  }
  return String(value);
}

export function isBlankValue(value: unknown): boolean {
  return value === undefined || value === null || (typeof value === 'string' && value.trim() === '');
}
