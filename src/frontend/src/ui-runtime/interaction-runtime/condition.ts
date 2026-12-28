import type { Diagnostic } from '../../shared/contracts';
import type {
  ConditionAst,
  ConditionOperand,
  ConditionOperator,
  ConditionRef,
  InteractionCondition,
  InteractionContext,
} from './types';
import { InteractionError, createInteractionDiagnostic } from './types';
import { isPlainRecord, parseContextPath, resolveContextPath } from './context';

const CONDITION_OPERATORS: readonly ConditionOperator[] = [
  'eq',
  'ne',
  'gt',
  'gte',
  'lt',
  'lte',
  'and',
  'or',
  'not',
  'in',
  'contains',
];

const MAX_CONDITION_DEPTH = 16;
const MAX_CONDITION_NODES = 200;

function isOperator(value: unknown): value is ConditionOperator {
  return typeof value === 'string' && (CONDITION_OPERATORS as readonly string[]).includes(value);
}

export function isConditionRef(value: unknown): value is ConditionRef {
  return isPlainRecord(value) && typeof value['expression_id'] === 'string';
}

export function isConditionAst(value: unknown): value is ConditionAst {
  return isPlainRecord(value) && typeof value['operator'] === 'string' && Array.isArray(value['arguments']);
}

export function isConditionOperator(value: unknown): value is ConditionOperator {
  return isOperator(value);
}

function requiredArity(operator: ConditionOperator): { min: number; max: number } {
  if (operator === 'not') {
    return { min: 1, max: 1 };
  }
  if (operator === 'and' || operator === 'or') {
    return { min: 1, max: 20 };
  }
  return { min: 2, max: 2 };
}

interface ValidateState {
  diagnostics: Diagnostic[];
  nodes: number;
}

function validateOperand(value: unknown, path: string, depth: number, state: ValidateState): void {
  if (depth > MAX_CONDITION_DEPTH) {
    state.diagnostics.push(
      createInteractionDiagnostic('CONDITION_DEPTH_EXCEEDED', `条件嵌套超过 ${MAX_CONDITION_DEPTH} 层`, path),
    );
    return;
  }
  if (!isPlainRecord(value)) {
    state.diagnostics.push(createInteractionDiagnostic('INVALID_CONDITION', '条件操作数必须为对象', path));
    return;
  }
  const keys = Object.keys(value);
  if (typeof value['operator'] === 'string') {
    validateAst(value, path, depth, state);
    return;
  }
  const kind = value['kind'];
  if (kind === 'context') {
    for (const key of keys) {
      if (key !== 'kind' && key !== 'path') {
        state.diagnostics.push(createInteractionDiagnostic('UNKNOWN_FIELD', `不允许的字段 ${key}`, `${path}/${key}`));
      }
    }
    if (typeof value['path'] !== 'string') {
      state.diagnostics.push(createInteractionDiagnostic('INVALID_CONDITION', '上下文操作数缺少 path', `${path}/path`));
      return;
    }
    try {
      parseContextPath(value['path']);
    } catch (error) {
      const code = error instanceof InteractionError ? error.code : 'INVALID_CONTEXT_PATH';
      const message = error instanceof Error ? error.message : '上下文路径不合法';
      state.diagnostics.push(createInteractionDiagnostic(code, message, `${path}/path`));
    }
    return;
  }
  if (kind === 'literal') {
    for (const key of keys) {
      if (key !== 'kind' && key !== 'value') {
        state.diagnostics.push(createInteractionDiagnostic('UNKNOWN_FIELD', `不允许的字段 ${key}`, `${path}/${key}`));
      }
    }
    const literal = value['value'];
    if (
      literal !== null &&
      typeof literal !== 'string' &&
      typeof literal !== 'number' &&
      typeof literal !== 'boolean'
    ) {
      state.diagnostics.push(
        createInteractionDiagnostic('INVALID_CONDITION', 'literal 操作数必须为标量', `${path}/value`),
      );
    }
    return;
  }
  state.diagnostics.push(
    createInteractionDiagnostic('INVALID_CONDITION', '条件操作数必须为 context/literal 或受限 AST 节点', path),
  );
}

function validateAst(value: Record<string, unknown>, path: string, depth: number, state: ValidateState): void {
  state.nodes += 1;
  if (state.nodes > MAX_CONDITION_NODES) {
    state.diagnostics.push(
      createInteractionDiagnostic('CONDITION_NODE_LIMIT_EXCEEDED', `条件节点数超过 ${MAX_CONDITION_NODES}`, path),
    );
    return;
  }
  for (const key of Object.keys(value)) {
    if (key !== 'operator' && key !== 'arguments') {
      state.diagnostics.push(createInteractionDiagnostic('UNKNOWN_FIELD', `不允许的字段 ${key}`, `${path}/${key}`));
    }
  }
  const operator = value['operator'];
  if (!isOperator(operator)) {
    state.diagnostics.push(
      createInteractionDiagnostic('UNKNOWN_CONDITION_OPERATOR', `不支持的条件操作符 ${String(operator)}`, `${path}/operator`),
    );
    return;
  }
  const args = value['arguments'];
  if (!Array.isArray(args)) {
    state.diagnostics.push(
      createInteractionDiagnostic('INVALID_CONDITION', '条件 arguments 必须为数组', `${path}/arguments`),
    );
    return;
  }
  const arity = requiredArity(operator);
  if (args.length < arity.min || args.length > arity.max) {
    state.diagnostics.push(
      createInteractionDiagnostic(
        'INVALID_CONDITION_ARITY',
        `操作符 ${operator} 参数数量必须在 ${arity.min}~${arity.max} 之间`,
        `${path}/arguments`,
      ),
    );
  }
  for (let index = 0; index < args.length; index += 1) {
    validateOperand(args[index], `${path}/arguments/${index}`, depth + 1, state);
  }
}

export function validateConditionAst(input: unknown, path: string): Diagnostic[] {
  const state: ValidateState = { diagnostics: [], nodes: 0 };
  validateOperand(input, path, 0, state);
  return state.diagnostics;
}

function isFiniteNumber(value: unknown): value is number {
  return typeof value === 'number' && Number.isFinite(value);
}

function compareValues(left: unknown, right: unknown, operator: 'gt' | 'gte' | 'lt' | 'lte'): boolean {
  if (isFiniteNumber(left) && isFiniteNumber(right)) {
    if (operator === 'gt') return left > right;
    if (operator === 'gte') return left >= right;
    if (operator === 'lt') return left < right;
    return left <= right;
  }
  if (typeof left === 'string' && typeof right === 'string') {
    if (operator === 'gt') return left > right;
    if (operator === 'gte') return left >= right;
    if (operator === 'lt') return left < right;
    return left <= right;
  }
  return false;
}

function toComparableString(value: unknown): string | null {
  if (typeof value === 'string') return value;
  if (typeof value === 'number' && Number.isFinite(value)) return String(value);
  if (typeof value === 'boolean') return String(value);
  return null;
}

function containsValue(container: unknown, needle: unknown): boolean {
  if (Array.isArray(container)) {
    return container.some((item) => item === needle);
  }
  if (typeof container === 'string') {
    const text = toComparableString(needle);
    return text !== null && container.includes(text);
  }
  if (isPlainRecord(container)) {
    const key = toComparableString(needle);
    return key !== null && Object.prototype.hasOwnProperty.call(container, key);
  }
  return false;
}

function evaluateOperand(operand: ConditionOperand, context: InteractionContext, budget: { nodes: number }): unknown {
  budget.nodes += 1;
  if (budget.nodes > MAX_CONDITION_NODES) {
    throw new InteractionError({
      code: 'CONDITION_NODE_LIMIT_EXCEEDED',
      message: `条件节点数超过 ${MAX_CONDITION_NODES}`,
    });
  }
  if (!isPlainRecord(operand)) {
    throw new InteractionError({ code: 'INVALID_CONDITION', message: '条件操作数必须为对象' });
  }
  const raw = operand as unknown as Record<string, unknown>;
  if (typeof raw['operator'] === 'string') {
    return evaluateAst(raw as unknown as ConditionAst, context, budget, 0);
  }
  if (raw['kind'] === 'context') {
    const path = raw['path'];
    if (typeof path !== 'string') {
      throw new InteractionError({ code: 'INVALID_CONTEXT_PATH', message: '上下文操作数缺少 path' });
    }
    return resolveContextPath(path, context);
  }
  if (raw['kind'] === 'literal') {
    return raw['value'];
  }
  throw new InteractionError({ code: 'INVALID_CONDITION', message: '无法识别的条件操作数' });
}

function evaluateAst(
  ast: ConditionAst,
  context: InteractionContext,
  budget: { nodes: number },
  depth: number,
): boolean {
  if (depth > MAX_CONDITION_DEPTH) {
    throw new InteractionError({ code: 'CONDITION_DEPTH_EXCEEDED', message: `条件嵌套超过 ${MAX_CONDITION_DEPTH} 层` });
  }
  if (!isConditionAst(ast) || !isOperator(ast.operator)) {
    throw new InteractionError({ code: 'INVALID_CONDITION', message: '条件 AST 节点不合法' });
  }
  const arity = requiredArity(ast.operator);
  if (ast.arguments.length < arity.min || ast.arguments.length > arity.max) {
    throw new InteractionError({
      code: 'INVALID_CONDITION_ARITY',
      message: `操作符 ${ast.operator} 参数数量不合法`,
    });
  }
  budget.nodes += 1;
  if (budget.nodes > MAX_CONDITION_NODES) {
    throw new InteractionError({
      code: 'CONDITION_NODE_LIMIT_EXCEEDED',
      message: `条件节点数超过 ${MAX_CONDITION_NODES}`,
    });
  }
  const operator = ast.operator;
  if (operator === 'and') {
    return ast.arguments.every((item) => truthyValue(evaluateOperand(item, context, budget)));
  }
  if (operator === 'or') {
    return ast.arguments.some((item) => truthyValue(evaluateOperand(item, context, budget)));
  }
  if (operator === 'not') {
    return !truthyValue(evaluateOperand(ast.arguments[0] as ConditionOperand, context, budget));
  }
  const left = evaluateOperand(ast.arguments[0] as ConditionOperand, context, budget);
  const right = evaluateOperand(ast.arguments[1] as ConditionOperand, context, budget);
  switch (operator) {
    case 'eq':
      return left === right;
    case 'ne':
      return left !== right;
    case 'gt':
      return compareValues(left, right, 'gt');
    case 'gte':
      return compareValues(left, right, 'gte');
    case 'lt':
      return compareValues(left, right, 'lt');
    case 'lte':
      return compareValues(left, right, 'lte');
    case 'in':
      return containsValue(right, left);
    case 'contains':
      return containsValue(left, right);
    default:
      throw new InteractionError({ code: 'UNKNOWN_CONDITION_OPERATOR', message: `不支持的条件操作符 ${String(operator)}` });
  }
}

function truthyValue(value: unknown): boolean {
  if (Array.isArray(value)) {
    return value.length > 0;
  }
  if (isPlainRecord(value)) {
    return Object.keys(value).length > 0;
  }
  return Boolean(value);
}

export interface EvaluateConditionOptions {
  conditionResolver?: (condition: ConditionRef, context: InteractionContext) => boolean;
}

/**
 * 只解释受限表达式 AST（eq/ne/gt/gte/lt/lte/and/or/not/in/contains），不执行任何动态代码。
 * 传入 ConditionRef 时必须提供已注册的 conditionResolver，否则拒绝执行。
 */
export function evaluateCondition(
  condition: InteractionCondition | undefined | null,
  context: InteractionContext,
  options: EvaluateConditionOptions = {},
): boolean {
  if (condition === undefined || condition === null) {
    return true;
  }
  if (!isPlainRecord(condition)) {
    throw new InteractionError({ code: 'INVALID_CONDITION', message: 'condition 必须为受限 AST 或表达式引用对象' });
  }
  if (isConditionRef(condition)) {
    const resolver = options.conditionResolver;
    if (!resolver) {
      throw new InteractionError({
        code: 'CONDITION_UNRESOLVED',
        message: `条件引用 ${condition.expression_id} 未注册解析器，拒绝执行`,
      });
    }
    if (condition.arguments) {
      for (const argPath of Object.values(condition.arguments)) {
        parseContextPath(argPath);
      }
    }
    return Boolean(resolver(condition, context));
  }
  if (!isConditionAst(condition)) {
    throw new InteractionError({ code: 'INVALID_CONDITION', message: 'condition 必须为受限 AST 或表达式引用对象' });
  }
  return evaluateAst(condition, context, { nodes: 0 }, 0);
}
