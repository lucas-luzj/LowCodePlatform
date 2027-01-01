import { readdirSync, readFileSync } from 'node:fs';
import path from 'node:path';
import { describe, expect, it } from 'vitest';
import { FORBIDDEN_FIELD_NAMES } from '../src/shared/contracts';
import {
  InteractionError,
  evaluateCondition,
  parseInteractionDefinition,
  resolveInputMapping,
  resolveContextPath,
  validateConditionAst,
} from '../src/ui-runtime/interaction-runtime';
import type { ConditionAst, InteractionContext } from '../src/ui-runtime/interaction-runtime';

const REPO_ROOT = path.resolve(process.cwd(), '../..');
const UI_DIR = path.join(REPO_ROOT, 'definitions/schemas/ui');
const SAMPLES_DIR = path.join(UI_DIR, 'samples/interaction');

function readJson(file: string): unknown {
  return JSON.parse(readFileSync(file, 'utf8'));
}

function collectKeys(value: unknown, out: Set<string>): void {
  if (Array.isArray(value)) {
    for (const item of value) {
      collectKeys(item, out);
    }
    return;
  }
  if (typeof value !== 'object' || value === null) {
    return;
  }
  for (const [key, child] of Object.entries(value as Record<string, unknown>)) {
    out.add(key);
    collectKeys(child, out);
  }
}

function collectObjectNodes(
  value: unknown,
  pathParts: string[],
  out: Array<{ path: string; node: Record<string, unknown> }>,
): void {
  if (Array.isArray(value)) {
    value.forEach((item, index) => collectObjectNodes(item, [...pathParts, String(index)], out));
    return;
  }
  if (typeof value !== 'object' || value === null) {
    return;
  }
  const node = value as Record<string, unknown>;
  out.push({ path: pathParts.join('/'), node });
  for (const [key, child] of Object.entries(node)) {
    collectObjectNodes(child, [...pathParts, key], out);
  }
}

function validRawInteraction(): Record<string, unknown> {
  return readJson(path.join(SAMPLES_DIR, 'interaction.valid.json')) as Record<string, unknown>;
}

const CONTEXT: InteractionContext = {
  page: { id: 'sales_order_list', params: { tab: 'all' } },
  record: {
    id: '11111111-1111-4111-8111-111111111111',
    order_no: 'SO-001',
    status: 'draft',
    amount: 100,
    version: 2,
    tags: ['urgent', 'vip'],
  },
  selection: { ids: ['1', '2'], primary: { id: '1', version: 2 } },
  form: { total_amount: 150, enabled: true },
  user: { id: 'u-1' },
  department: { id: 'd-1' },
};

function ast(operator: ConditionAst['operator'], ...args: ConditionAst['arguments']): ConditionAst {
  return { operator, arguments: args };
}

const ctxRef = (path: string): ConditionAst['arguments'][number] => ({ kind: 'context', path });
const lit = (value: string | number | boolean | null): ConditionAst['arguments'][number] => ({
  kind: 'literal',
  value,
});

describe('C3 Interaction Schema 与样例', () => {
  const schema = readJson(path.join(UI_DIR, 'interaction.schema.json')) as Record<string, unknown>;

  it('使用 Draft 2020-12，根节点严格，$defs 完整', () => {
    expect(schema['$schema']).toBe('https://json-schema.org/draft/2020-12/schema');
    expect(schema['type']).toBe('object');
    expect(schema['additionalProperties']).toBe(false);
    expect(schema['required']).toEqual(['interaction_id', 'trigger', 'action']);
    const defs = schema['$defs'] as Record<string, unknown>;
    expect(Object.keys(defs)).toEqual(
      expect.arrayContaining([
        'trigger',
        'condition',
        'conditionAst',
        'context',
        'inputMappingEntry',
        'action',
        'commandBinding',
        'navigationAction',
        'selectionAction',
        'presentationAction',
        'compositionAction',
        'resultHandling',
        'feedback',
        'errorHandlingRule',
        'permissionRequirement',
      ]),
    );
    const props = schema['properties'] as Record<string, unknown>;
    expect(Object.keys(props)).toEqual(
      expect.arrayContaining([
        'interaction_id',
        'trigger',
        'condition',
        'context',
        'input_mapping',
        'action',
        'result_handling',
        'navigation',
        'feedback',
        'error_handling',
        'permission_requirements',
      ]),
    );
  });

  it('所有声明 properties 的对象节点 additionalProperties:false', () => {
    const nodes: Array<{ path: string; node: Record<string, unknown> }> = [];
    collectObjectNodes(schema, [], nodes);
    const violations = nodes
      .filter(({ node }) => node['type'] === 'object' && Object.prototype.hasOwnProperty.call(node, 'properties'))
      .filter(({ node }) => node['additionalProperties'] !== false)
      .map(({ path: nodePath }) => nodePath);
    expect(violations).toEqual([]);
  });

  it('command 必须引用 operation_id + operation_version；result_handling 含五分支', () => {
    const defs = schema['$defs'] as Record<string, Record<string, unknown>>;
    const command = defs['commandBinding'];
    expect(command?.['required']).toEqual(['operation_id', 'operation_version']);
    const resultHandling = defs['resultHandling'];
    expect(Object.keys(resultHandling?.['properties'] as Record<string, unknown>)).toEqual(
      expect.arrayContaining(['succeeded', 'rejected', 'failed', 'in_progress', 'outcome_unknown']),
    );
    const action = defs['action'];
    const oneOf = action?.['oneOf'] as Array<{ $ref: string }>;
    expect(oneOf.map((item) => item.$ref)).toEqual(
      expect.arrayContaining([
        '#/$defs/navigationAction',
        '#/$defs/selectionAction',
        '#/$defs/inputAction',
        '#/$defs/commandAction',
        '#/$defs/presentationAction',
        '#/$defs/compositionAction',
      ]),
    );
  });

  it('schema 与合法样例不包含禁止的可执行字段名', () => {
    const keys = new Set<string>();
    collectKeys(schema, keys);
    expect([...keys].filter((key) => FORBIDDEN_FIELD_NAMES.has(key.toLowerCase()))).toEqual([]);
    const validFiles = readdirSync(SAMPLES_DIR).filter((file) => file.endsWith('.valid.json'));
    expect(validFiles.length).toBeGreaterThanOrEqual(2);
    for (const file of validFiles) {
      const sampleKeys = new Set<string>();
      collectKeys(readJson(path.join(SAMPLES_DIR, file)), sampleKeys);
      expect(
        [...sampleKeys].filter((key) => FORBIDDEN_FIELD_NAMES.has(key.toLowerCase())),
        file,
      ).toEqual([]);
    }
  });

  it('合法样例通过解析，非法样例被结构化诊断拒绝', () => {
    for (const file of ['interaction.valid.json', 'interaction.navigation.valid.json']) {
      const result = parseInteractionDefinition(readJson(path.join(SAMPLES_DIR, file)));
      expect(result.diagnostics, file).toEqual([]);
      expect(result.ok, file).toBe(true);
      expect(result.interaction?.interaction_id).toBeTruthy();
    }
    const expected: Record<string, string[]> = {
      'interaction.invalid-unknown-action.json': ['UNKNOWN_ACTION_TYPE', 'FORBIDDEN_FIELD'],
      'interaction.invalid-command-missing-version.json': ['MISSING_FIELD'],
      'interaction.invalid-input-mapping-path.json': ['CONTEXT_PATH_NOT_ALLOWED'],
      'interaction.invalid-script-field.json': ['FORBIDDEN_FIELD'],
      'interaction.invalid-condition-raw.json': ['INVALID_CONDITION'],
    };
    for (const [file, codes] of Object.entries(expected)) {
      const result = parseInteractionDefinition(readJson(path.join(SAMPLES_DIR, file)));
      expect(result.ok, file).toBe(false);
      expect(result.interaction, file).toBeUndefined();
      const actual = result.diagnostics.map((item) => item.code);
      for (const code of codes) {
        expect(actual, file).toContain(code);
      }
      expect(result.diagnostics.every((item) => (item.path ?? '').length > 0), file).toBe(true);
    }
  });
});

describe('parseInteractionDefinition 校验与拒绝', () => {
  it('拒绝重复、父子重叠或危险属性段的 input_mapping target', () => {
    const forbidden = validRawInteraction();
    forbidden['input_mapping'] = [
      { target: 'record.constructor', source: 'literal', value: 'unsafe' },
    ];
    const forbiddenResult = parseInteractionDefinition(forbidden);
    expect(forbiddenResult.ok).toBe(false);
    expect(forbiddenResult.diagnostics.map((item) => item.code)).toContain('FORBIDDEN_INPUT_TARGET');

    for (const mapping of [
      [
        { target: 'order_id', source: 'literal', value: 'one' },
        { target: 'order_id', source: 'literal', value: 'two' },
      ],
      [
        { target: 'order', source: 'literal', value: 'one' },
        { target: 'order.id', source: 'literal', value: 'two' },
      ],
    ]) {
      const raw = validRawInteraction();
      raw['input_mapping'] = mapping;
      const parsed = parseInteractionDefinition(raw);
      expect(parsed.ok).toBe(false);
      expect(parsed.diagnostics.map((item) => item.code)).toContain(
        mapping[0]?.target === 'order_id' ? 'DUPLICATE_INPUT_TARGET' : 'CONFLICTING_INPUT_TARGET',
      );
    }
  });

  it('解析合法 command 交互', () => {
    const result = parseInteractionDefinition(validRawInteraction());
    expect(result.ok).toBe(true);
    expect(result.diagnostics).toEqual([]);
    expect(result.interaction?.action.type).toBe('command');
    expect(result.interaction?.input_mapping).toHaveLength(4);
  });

  it('拒绝未知 action type、非法 trigger 与脚本字段', () => {
    const unknownAction = parseInteractionDefinition({
      interaction_id: 'x',
      trigger: { type: 'click' },
      action: { type: 'http_call', url: 'https://example.com' },
    });
    expect(unknownAction.ok).toBe(false);
    expect(unknownAction.diagnostics.map((d) => d.code)).toContain('UNKNOWN_ACTION_TYPE');

    const badTrigger = parseInteractionDefinition({
      interaction_id: 'x',
      trigger: { type: 'hover' },
      action: { type: 'presentation', operation: 'show_toast', message: 'ok' },
    });
    expect(badTrigger.ok).toBe(false);
    expect(badTrigger.diagnostics.map((d) => d.code)).toContain('INVALID_TRIGGER');

    const scriptField = parseInteractionDefinition({
      interaction_id: 'x',
      trigger: { type: 'click' },
      action: { type: 'presentation', operation: 'show_toast', message: 'ok', script: 'alert(1)' },
    });
    expect(scriptField.ok).toBe(false);
    expect(scriptField.diagnostics.map((d) => d.code)).toContain('FORBIDDEN_FIELD');

    const rawExpression = parseInteractionDefinition({
      interaction_id: 'x',
      trigger: { type: 'click' },
      condition: 'record.status === "draft"',
      action: { type: 'presentation', operation: 'show_toast', message: 'ok' },
    });
    expect(rawExpression.ok).toBe(false);
    expect(rawExpression.diagnostics.map((d) => d.code)).toContain('INVALID_CONDITION');
  });

  it('拒绝非白名单 input_mapping 路径与禁止的原型链路径', () => {
    const base = validRawInteraction();
    for (const badPath of [
      'window.secret',
      'globalThis.secret',
      'process.env',
      'record.__proto__.polluted',
      'record.constructor.prototype',
      'record.prototype.x',
    ]) {
      const raw = { ...base, input_mapping: [{ target: 'secret', source: 'context', path: badPath }] };
      const result = parseInteractionDefinition(raw);
      expect(result.ok, badPath).toBe(false);
      const codes = result.diagnostics.map((item) => item.code);
      expect(
        codes.some((code) => code === 'CONTEXT_PATH_NOT_ALLOWED' || code === 'FORBIDDEN_CONTEXT_PATH'),
        badPath,
      ).toBe(true);
    }
    const wrongPrefix = parseInteractionDefinition({
      ...base,
      input_mapping: [{ target: 'x', source: 'form_value', path: 'record.id' }],
    });
    expect(wrongPrefix.ok).toBe(false);
    expect(wrongPrefix.diagnostics.map((d) => d.code)).toContain('CONTEXT_PATH_NOT_ALLOWED');
  });

  it('拒绝未知条件操作符、条件嵌套过深与非法组合动作', () => {
    const badOperator = parseInteractionDefinition({
      interaction_id: 'x',
      trigger: { type: 'click' },
      condition: { operator: 'regex_match', arguments: [{ kind: 'context', path: 'record.status' }, lit('x')] },
      action: { type: 'presentation', operation: 'show_toast', message: 'ok' },
    });
    expect(badOperator.ok).toBe(false);
    expect(badOperator.diagnostics.map((d) => d.code)).toContain('UNKNOWN_CONDITION_OPERATOR');

    let deep: ConditionAst = ast('eq', ctxRef('record.status'), lit('draft'));
    for (let i = 0; i < 20; i += 1) {
      deep = ast('not', deep);
    }
    const deepResult = parseInteractionDefinition({
      interaction_id: 'x',
      trigger: { type: 'click' },
      condition: deep,
      action: { type: 'presentation', operation: 'show_toast', message: 'ok' },
    });
    expect(deepResult.ok).toBe(false);
    expect(deepResult.diagnostics.map((d) => d.code)).toContain('CONDITION_DEPTH_EXCEEDED');

    const badComposition = parseInteractionDefinition({
      interaction_id: 'x',
      trigger: { type: 'click' },
      action: { type: 'composition', steps: [] },
    });
    expect(badComposition.ok).toBe(false);
    expect(badComposition.diagnostics.map((d) => d.code)).toContain('VALUE_OUT_OF_RANGE');
  });

  it('validateConditionAst 产出结构化诊断', () => {
    const diagnostics = validateConditionAst(
      { operator: 'eq', arguments: [{ kind: 'context', path: 'record.__proto__.x' }] },
      '/condition',
    );
    expect(diagnostics.map((item) => item.code)).toContain('FORBIDDEN_CONTEXT_PATH');
  });
});

describe('evaluateCondition 受限 AST 求值', () => {
  it('支持 eq/ne/gt/gte/lt/lte/and/or/not/in/contains', () => {
    expect(evaluateCondition(ast('eq', ctxRef('record.status'), lit('draft')), CONTEXT)).toBe(true);
    expect(evaluateCondition(ast('ne', ctxRef('record.status'), lit('submitted')), CONTEXT)).toBe(true);
    expect(evaluateCondition(ast('gt', ctxRef('record.amount'), lit(50)), CONTEXT)).toBe(true);
    expect(evaluateCondition(ast('gte', ctxRef('record.amount'), lit(100)), CONTEXT)).toBe(true);
    expect(evaluateCondition(ast('lt', ctxRef('record.amount'), lit(200)), CONTEXT)).toBe(true);
    expect(evaluateCondition(ast('lte', ctxRef('record.amount'), lit(100)), CONTEXT)).toBe(true);
    expect(
      evaluateCondition(
        ast(
          'and',
          ast('eq', ctxRef('record.status'), lit('draft')),
          ast('gte', ctxRef('form.total_amount'), lit(100)),
        ),
        CONTEXT,
      ),
    ).toBe(true);
    expect(
      evaluateCondition(
        ast('or', ast('eq', ctxRef('record.status'), lit('submitted')), ast('eq', ctxRef('user.id'), lit('u-1'))),
        CONTEXT,
      ),
    ).toBe(true);
    expect(evaluateCondition(ast('not', ast('eq', ctxRef('record.status'), lit('submitted'))), CONTEXT)).toBe(true);
    expect(evaluateCondition(ast('in', lit('urgent'), ctxRef('record.tags')), CONTEXT)).toBe(true);
    expect(evaluateCondition(ast('contains', ctxRef('record.tags'), lit('vip')), CONTEXT)).toBe(true);
    expect(evaluateCondition(ast('contains', ctxRef('record.status'), lit('raf')), CONTEXT)).toBe(true);
  });

  it('缺失上下文为 false，不执行原始表达式字符串', () => {
    expect(evaluateCondition(ast('eq', ctxRef('record.missing'), lit('x')), CONTEXT)).toBe(false);
    expect(evaluateCondition(undefined, CONTEXT)).toBe(true);
    expect(() => evaluateCondition('record.status === "draft"' as unknown as ConditionAst, CONTEXT)).toThrow(
      InteractionError,
    );
    expect(() =>
      evaluateCondition(
        ast('eq', ctxRef('record.constructor'), lit('x')),
        CONTEXT,
      ),
    ).toThrow(InteractionError);
    expect(() =>
      evaluateCondition({ operator: 'exec' as unknown as ConditionAst['operator'], arguments: [] }, CONTEXT),
    ).toThrow(InteractionError);
  });
});

describe('resolveInputMapping 白名单上下文', () => {
  it('按来源映射到 Operation input，并支持嵌套 target', () => {
    const input = resolveInputMapping(
      [
        { target: 'order_id', source: 'context', path: 'record.id' },
        { target: 'total_amount', source: 'form_value', path: 'form.total_amount' },
        { target: 'selected_ids', source: 'selection', path: 'selection.ids' },
        { target: 'source', source: 'literal', value: 'list' },
        { target: 'order.no', source: 'context', path: 'record.order_no' },
      ],
      CONTEXT,
    );
    expect(input).toEqual({
      order_id: '11111111-1111-4111-8111-111111111111',
      total_amount: 150,
      selected_ids: ['1', '2'],
      source: 'list',
      order: { no: 'SO-001' },
    });
  });

  it('拒绝非白名单根键、原型链与全局变量路径', () => {
    const forbidden = [
      'window.secret',
      'globalThis.secret',
      'process.env',
      'document.cookie',
      'localStorage.token',
      '__proto__.polluted',
      'record.__proto__.polluted',
      'record.constructor.constructor',
      'user.prototype.x',
    ];
    for (const badPath of forbidden) {
      expect(
        () =>
          resolveInputMapping([{ target: 'x', source: 'context', path: badPath }], CONTEXT),
        badPath,
      ).toThrow(InteractionError);
    }
    expect(() =>
      resolveInputMapping([{ target: '__proto__.polluted', source: 'literal', value: 'x' }], CONTEXT),
    ).toThrow(InteractionError);
    expect(() =>
      resolveInputMapping([{ target: 'x', source: 'form_value', path: 'record.id' }], CONTEXT),
    ).toThrow(InteractionError);
    expect(() =>
      resolveInputMapping([{ target: 'x', source: 'selection', path: 'record.id' }], CONTEXT),
    ).toThrow(InteractionError);
  });

  it('拒绝重复或父子重叠的输入目标，防止映射覆盖', () => {
    const conflicting = [
      [
        { target: 'order_id', source: 'literal' as const, value: 'one' },
        { target: 'order_id', source: 'literal' as const, value: 'two' },
      ],
      [
        { target: 'order', source: 'literal' as const, value: 'one' },
        { target: 'order.id', source: 'literal' as const, value: 'two' },
      ],
    ];
    for (const mapping of conflicting) {
      expect(() => resolveInputMapping(mapping, CONTEXT)).toThrow(InteractionError);
    }
  });

  it('不沿原型链读取上下文，且畸形空上下文不抛出原生异常', () => {
    expect(resolveContextPath('record.id', null as unknown as InteractionContext)).toBeUndefined();
    const inheritedContext = Object.create({ record: { id: 'leaked' } }) as InteractionContext;
    expect(resolveContextPath('record.id', inheritedContext)).toBeUndefined();
    const ownContext: InteractionContext = {
      record: Object.create({ secret: 'leaked' }) as Record<string, unknown>,
    };
    expect(resolveContextPath('record.secret', ownContext)).toBeUndefined();
  });
});
