import type {
  Diagnostic,
  PropTypeDefinition,
  PropsSchema,
  Scalar,
  ValidationResult,
} from '../../shared/contracts';

const MAX_PROP_VALUE_DEPTH = 16;
const PROP_NAME = /^[a-zA-Z_][a-zA-Z0-9_]{0,63}$/;

const FORMAT_PATTERNS: Record<string, RegExp> = {
  identifier: /^[a-zA-Z_][a-zA-Z0-9_.-]{0,149}$/,
  date: /^\d{4}-\d{2}-\d{2}$/,
  date_time: /^\d{4}-\d{2}-\d{2}[T ]\d{2}:\d{2}(:\d{2})?(\.\d+)?(Z|[+-]\d{2}:?\d{2})?$/,
  time: /^\d{2}:\d{2}(:\d{2})?$/,
  uri: /^(https:\/\/|\/)[^\s]*$/,
};

type Obj = Record<string, unknown>;

function isObj(value: unknown): value is Obj {
  return typeof value === 'object' && value !== null && !Array.isArray(value);
}

function isScalar(value: unknown): value is Scalar {
  return (
    value === null ||
    typeof value === 'string' ||
    typeof value === 'boolean' ||
    (typeof value === 'number' && Number.isFinite(value))
  );
}

function pushError(diagnostics: Diagnostic[], code: string, message: string, path: string): void {
  diagnostics.push({
    severity: 'error',
    code,
    message,
    path,
    source: 'component-props',
  });
}

function describeValue(value: unknown): string {
  if (value === null) {
    return 'null';
  }
  if (Array.isArray(value)) {
    return 'array';
  }
  return typeof value;
}

function matchesScalar(actual: unknown, expected: Scalar): boolean {
  if (expected === null) {
    return actual === null;
  }
  return actual === expected;
}

function validateString(
  value: string,
  def: PropTypeDefinition,
  path: string,
  diagnostics: Diagnostic[],
): void {
  if (def.min_length !== undefined && value.length < def.min_length) {
    pushError(diagnostics, 'PROP_VALUE_TOO_SHORT', `属性 ${path} 长度不能小于 ${def.min_length}`, path);
  }
  if (def.max_length !== undefined && value.length > def.max_length) {
    pushError(diagnostics, 'PROP_VALUE_TOO_LONG', `属性 ${path} 长度不能超过 ${def.max_length}`, path);
  }
  if (def.pattern) {
    let pattern: RegExp | undefined;
    try {
      pattern = new RegExp(def.pattern);
    } catch {
      pushError(diagnostics, 'INVALID_PROP_SCHEMA_PATTERN', `属性 ${path} 的 pattern 不是合法正则`, path);
    }
    if (pattern && !pattern.test(value)) {
      pushError(diagnostics, 'INVALID_PROP_FORMAT', `属性 ${path} 不匹配声明的 pattern`, path);
    }
  }
  if (def.format) {
    const formatPattern = FORMAT_PATTERNS[def.format];
    if (formatPattern && !formatPattern.test(value)) {
      pushError(diagnostics, 'INVALID_PROP_FORMAT', `属性 ${path} 不符合 format ${def.format}`, path);
    }
  }
}

function validateNumberValue(
  value: number,
  def: PropTypeDefinition,
  path: string,
  diagnostics: Diagnostic[],
): void {
  if (!Number.isFinite(value)) {
    pushError(diagnostics, 'INVALID_PROP_VALUE', `属性 ${path} 必须为有限数字`, path);
    return;
  }
  if (def.minimum !== undefined && value < def.minimum) {
    pushError(diagnostics, 'PROP_VALUE_OUT_OF_RANGE', `属性 ${path} 不能小于 ${def.minimum}`, path);
  }
  if (def.maximum !== undefined && value > def.maximum) {
    pushError(diagnostics, 'PROP_VALUE_OUT_OF_RANGE', `属性 ${path} 不能大于 ${def.maximum}`, path);
  }
}

function validateArray(
  value: unknown[],
  def: PropTypeDefinition,
  path: string,
  diagnostics: Diagnostic[],
  depth: number,
): void {
  if (!def.items) {
    pushError(diagnostics, 'INVALID_PROP_SCHEMA', `属性 ${path} 的数组定义缺少 items`, path);
    return;
  }
  for (const [index, item] of value.entries()) {
    validatePropValue(item, def.items, `${path}/${index}`, diagnostics, depth + 1);
  }
}

function validateObject(
  value: Obj,
  def: PropTypeDefinition,
  path: string,
  diagnostics: Diagnostic[],
  depth: number,
): void {
  const properties = def.properties ?? {};
  const propertyNames = Object.keys(properties);
  const required = def.required ?? [];
  for (const name of required) {
    if (!Object.prototype.hasOwnProperty.call(value, name) || value[name] === undefined) {
      pushError(diagnostics, 'MISSING_PROP', `属性 ${path} 缺少必填字段 ${name}`, `${path}/${name}`);
    }
  }
  for (const [key, child] of Object.entries(value)) {
    if (!PROP_NAME.test(key)) {
      pushError(diagnostics, 'INVALID_PROP_NAME', `属性 ${path} 的字段名 ${key} 格式不合法`, `${path}/${key}`);
      continue;
    }
    const childDef = properties[key];
    if (childDef) {
      validatePropValue(child, childDef, `${path}/${key}`, diagnostics, depth + 1);
    } else if (propertyNames.length > 0) {
      // 已声明具体属性时拒绝未知字段（additionalProperties: false）
      pushError(diagnostics, 'UNKNOWN_PROP', `属性 ${path} 不允许未知字段 ${key}`, `${path}/${key}`);
    } else {
      validateJsonValue(child, `${path}/${key}`, diagnostics, depth + 1);
    }
  }
}

function validateUnion(
  value: unknown,
  def: PropTypeDefinition,
  path: string,
  diagnostics: Diagnostic[],
  depth: number,
): void {
  const branches = def.any_of ?? [];
  if (branches.length === 0) {
    pushError(diagnostics, 'INVALID_PROP_SCHEMA', `属性 ${path} 的 union 定义缺少 any_of`, path);
    return;
  }
  for (const branch of branches) {
    const branchDiagnostics: Diagnostic[] = [];
    validatePropValue(value, branch, path, branchDiagnostics, depth + 1);
    if (!branchDiagnostics.some((d) => d.severity === 'error')) {
      return;
    }
  }
  pushError(diagnostics, 'INVALID_PROP_TYPE', `属性 ${path} 不满足 union 任一分支类型（实际 ${describeValue(value)}）`, path);
}

function validateJsonValue(value: unknown, path: string, diagnostics: Diagnostic[], depth: number): void {
  if (depth > MAX_PROP_VALUE_DEPTH) {
    pushError(diagnostics, 'PROP_VALUE_TOO_DEEP', `属性 ${path} 嵌套层级超过 ${MAX_PROP_VALUE_DEPTH}`, path);
    return;
  }
  if (isScalar(value)) {
    return;
  }
  if (Array.isArray(value)) {
    for (const [index, item] of value.entries()) {
      validateJsonValue(item, `${path}/${index}`, diagnostics, depth + 1);
    }
    return;
  }
  if (isObj(value)) {
    for (const [key, child] of Object.entries(value)) {
      if (!PROP_NAME.test(key)) {
        pushError(diagnostics, 'INVALID_PROP_NAME', `属性 ${path} 的字段名 ${key} 格式不合法`, `${path}/${key}`);
      }
      validateJsonValue(child, `${path}/${key}`, diagnostics, depth + 1);
    }
    return;
  }
  pushError(diagnostics, 'INVALID_PROP_VALUE', `属性 ${path} 必须为可序列化 JSON 数据`, path);
}

function validatePropValue(
  value: unknown,
  def: PropTypeDefinition,
  path: string,
  diagnostics: Diagnostic[],
  depth: number,
): void {
  if (depth > MAX_PROP_VALUE_DEPTH) {
    pushError(diagnostics, 'PROP_VALUE_TOO_DEEP', `属性 ${path} 嵌套层级超过 ${MAX_PROP_VALUE_DEPTH}`, path);
    return;
  }
  if (value === undefined) {
    pushError(diagnostics, 'INVALID_PROP_TYPE', `属性 ${path} 不能为 undefined`, path);
    return;
  }
  if (value === null) {
    if (def.nullable) {
      return;
    }
    if (def.type === 'enum' && Array.isArray(def.enum) && def.enum.includes(null)) {
      return;
    }
    pushError(diagnostics, 'INVALID_PROP_TYPE', `属性 ${path} 不能为 null`, path);
    return;
  }

  switch (def.type) {
    case 'string':
      if (typeof value !== 'string') {
        pushError(diagnostics, 'INVALID_PROP_TYPE', `属性 ${path} 必须为字符串（实际 ${describeValue(value)}）`, path);
        return;
      }
      validateString(value, def, path, diagnostics);
      return;
    case 'number':
      if (typeof value !== 'number') {
        pushError(diagnostics, 'INVALID_PROP_TYPE', `属性 ${path} 必须为数字（实际 ${describeValue(value)}）`, path);
        return;
      }
      validateNumberValue(value, def, path, diagnostics);
      return;
    case 'integer':
      if (typeof value !== 'number' || !Number.isInteger(value)) {
        pushError(diagnostics, 'INVALID_PROP_TYPE', `属性 ${path} 必须为整数（实际 ${describeValue(value)}）`, path);
        return;
      }
      validateNumberValue(value, def, path, diagnostics);
      return;
    case 'boolean':
      if (typeof value !== 'boolean') {
        pushError(diagnostics, 'INVALID_PROP_TYPE', `属性 ${path} 必须为布尔值（实际 ${describeValue(value)}）`, path);
      }
      return;
    case 'enum': {
      const allowed = def.enum ?? [];
      if (!allowed.some((item) => matchesScalar(value, item))) {
        pushError(diagnostics, 'INVALID_PROP_ENUM', `属性 ${path} 取值不在允许的枚举范围内`, path);
      }
      return;
    }
    case 'array':
      if (!Array.isArray(value)) {
        pushError(diagnostics, 'INVALID_PROP_TYPE', `属性 ${path} 必须为数组（实际 ${describeValue(value)}）`, path);
        return;
      }
      validateArray(value, def, path, diagnostics, depth);
      return;
    case 'object':
      if (!isObj(value)) {
        pushError(diagnostics, 'INVALID_PROP_TYPE', `属性 ${path} 必须为对象（实际 ${describeValue(value)}）`, path);
        return;
      }
      validateObject(value, def, path, diagnostics, depth);
      return;
    case 'union':
      validateUnion(value, def, path, diagnostics, depth);
      return;
    default:
      pushError(diagnostics, 'INVALID_PROP_SCHEMA', `属性 ${path} 使用了不支持的属性类型`, path);
  }
}

/**
 * 按 Component Manifest 的 props_schema 校验组件属性。
 * 顶层对象固定 additionalProperties: false，未知属性一律产生结构化诊断。
 */
export function validateProps(
  props: unknown,
  schema: PropsSchema,
  pathPrefix = '/props',
): ValidationResult {
  const diagnostics: Diagnostic[] = [];
  if (!isObj(props)) {
    pushError(diagnostics, 'INVALID_PROPS', '组件 props 必须为对象', pathPrefix);
    return { valid: false, diagnostics };
  }
  const properties = schema.properties ?? {};
  const required = schema.required ?? [];

  for (const name of required) {
    if (!Object.prototype.hasOwnProperty.call(props, name) || props[name] === undefined) {
      pushError(diagnostics, 'MISSING_PROP', `缺少必填属性 ${name}`, `${pathPrefix}/${name}`);
    }
  }

  for (const [key, value] of Object.entries(props)) {
    if (!PROP_NAME.test(key)) {
      pushError(diagnostics, 'INVALID_PROP_NAME', `属性名 ${key} 格式不合法`, `${pathPrefix}/${key}`);
      continue;
    }
    const def = properties[key];
    if (!def) {
      pushError(diagnostics, 'UNKNOWN_PROP', `不允许的未知属性 ${key}`, `${pathPrefix}/${key}`);
      continue;
    }
    if (value === undefined) {
      if (required.includes(key)) {
        pushError(diagnostics, 'MISSING_PROP', `缺少必填属性 ${key}`, `${pathPrefix}/${key}`);
      }
      continue;
    }
    validatePropValue(value, def, `${pathPrefix}/${key}`, diagnostics, 0);
  }

  return {
    valid: !diagnostics.some((d) => d.severity === 'error'),
    diagnostics,
  };
}

/** 将 props_schema 中声明的默认值填充到副本上（不修改原始 props）。 */
export function applyPropDefaults(props: Record<string, unknown>, schema: PropsSchema): Record<string, unknown> {
  const result: Record<string, unknown> = { ...props };
  for (const [name, def] of Object.entries(schema.properties ?? {})) {
    if (result[name] === undefined && def.default !== undefined) {
      result[name] = def.default;
    }
  }
  return result;
}
