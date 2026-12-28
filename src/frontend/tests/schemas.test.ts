import { readdirSync, readFileSync } from 'node:fs';
import path from 'node:path';
import { describe, expect, it } from 'vitest';
import {
  FORBIDDEN_FIELD_NAMES,
  validateComponentAbi,
  validateComponentManifest,
  validateRenderPlan,
  validateUiDefinition,
} from '../src/shared/contracts';
import type { ValidationResult } from '../src/shared/contracts';

const REPO_ROOT = path.resolve(process.cwd(), '../..');
const UI_DIR = path.join(REPO_ROOT, 'definitions/schemas/ui');
const SAMPLES_DIR = path.join(UI_DIR, 'samples');

function readJson(relativePath: string): unknown {
  return JSON.parse(readFileSync(path.join(UI_DIR, relativePath), 'utf8'));
}

function collectObjectNodes(value: unknown, pathParts: string[], out: Array<{ path: string; node: Record<string, unknown> }>): void {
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

const VALIDATORS: Record<string, (input: unknown) => ValidationResult> = {
  'ui-definition': validateUiDefinition,
  'render-plan': validateRenderPlan,
  'component-manifest': validateComponentManifest,
  'component-abi': validateComponentAbi,
};

const EXPECTED_INVALID_CODES: Record<string, string[]> = {
  'ui-definition.invalid-unknown-field.json': ['UNKNOWN_FIELD'],
  'ui-definition.invalid-sql-binding.json': ['FORBIDDEN_FIELD'],
  'ui-definition.invalid-action.json': ['UNKNOWN_ACTION_TYPE'],
  'ui-definition.invalid-raw-script.json': ['FORBIDDEN_FIELD'],
  'ui-definition.invalid-duplicate-view.json': ['DUPLICATE_VIEW_ID'],
  'ui-definition.invalid-command-missing-version.json': ['MISSING_FIELD'],
  'render-plan.invalid-error-diagnostic.json': ['UNRESOLVED_COMPONENT', 'RENDER_PLAN_BLOCKED'],
  'render-plan.invalid-unresolved-component.json': ['UNRESOLVED_COMPONENT'],
  'render-plan.invalid-abi-version.json': ['UNSUPPORTED_ABI'],
  'component-manifest.invalid-abi.json': ['UNSUPPORTED_RUNTIME_ABI'],
  'component-manifest.invalid-network.json': ['NETWORK_ACCESS_VIOLATION'],
  'component-manifest.invalid-source-code.json': ['FORBIDDEN_FIELD'],
  'component-abi.invalid-version.json': ['UNSUPPORTED_ABI'],
  'component-abi.invalid-prop-type.json': ['MISSING_FIELD'],
  'component-abi.invalid-forbidden-field.json': ['FORBIDDEN_FIELD'],
};

describe('UI 协议 Schema 文件', () => {
  const schemaFiles = [
    'ui-definition.schema.json',
    'render-plan.schema.json',
    'component-manifest.schema.json',
    'component-abi.schema.json',
  ];

  it.each(schemaFiles)('%s 使用 Draft 2020-12 且根节点严格', (file) => {
    const schema = readJson(file) as Record<string, unknown>;
    expect(schema['$schema']).toBe('https://json-schema.org/draft/2020-12/schema');
    expect(schema['type']).toBe('object');
    expect(schema['additionalProperties']).toBe(false);
    expect(Array.isArray(schema['required'])).toBe(true);
    expect(schema['$defs']).toBeTruthy();
  });

  it.each(schemaFiles)('%s 中所有声明 properties 的对象节点均 additionalProperties:false', (file) => {
    const schema = readJson(file);
    const nodes: Array<{ path: string; node: Record<string, unknown> }> = [];
    collectObjectNodes(schema, [], nodes);
    const violations = nodes
      .filter(({ node }) => node['type'] === 'object' && Object.prototype.hasOwnProperty.call(node, 'properties'))
      .filter(({ node }) => node['additionalProperties'] !== false)
      .map(({ path: nodePath }) => nodePath);
    expect(violations).toEqual([]);
  });

  it('ui-definition schema 覆盖 Page/View/Layout/Component/Interaction/Binding 必需字段', () => {
    const schema = readJson('ui-definition.schema.json') as {
      required: string[];
      properties: Record<string, unknown>;
      $defs: Record<string, unknown>;
    };
    expect(schema.required).toEqual(
      expect.arrayContaining(['schema_version', 'page_id', 'title', 'version', 'route', 'views', 'layout']),
    );
    expect(Object.keys(schema.properties)).toEqual(
      expect.arrayContaining(['navigation', 'interactions', 'presentation', 'context']),
    );
    expect(Object.keys(schema.$defs)).toEqual(
      expect.arrayContaining([
        'view',
        'dataBinding',
        'commandBinding',
        'interaction',
        'layoutNode',
        'componentReference',
        'context',
        'presentation',
      ]),
    );
    const interactionDef = schema.$defs['interaction'] as { required: string[]; properties: Record<string, unknown> };
    expect(interactionDef.required).toEqual(expect.arrayContaining(['interaction_id', 'trigger', 'action']));
    expect(Object.keys(interactionDef.properties)).toEqual(
      expect.arrayContaining([
        'condition',
        'context',
        'input_mapping',
        'result_handling',
        'navigation',
        'feedback',
        'error_handling',
        'permission_requirements',
      ]),
    );
    const commandDef = schema.$defs['commandBinding'] as { required: string[] };
    expect(commandDef.required).toEqual(['operation_id', 'operation_version']);
  });

  it('render-plan / manifest / abi schema 必需字段齐全', () => {
    const plan = readJson('render-plan.schema.json') as { required: string[] };
    expect(plan.required).toEqual(
      expect.arrayContaining([
        'plan_version',
        'page_id',
        'revision',
        'root_layout',
        'components',
        'bindings',
        'interactions',
        'diagnostics',
      ]),
    );
    const manifest = readJson('component-manifest.schema.json') as { required: string[] };
    expect(manifest.required).toEqual(
      expect.arrayContaining([
        'component_id',
        'version',
        'author',
        'package_hash',
        'signature',
        'permissions',
        'capabilities',
        'network_access',
        'data_bindings',
        'supported_runtime_abi',
        'props_schema',
      ]),
    );
    const abi = readJson('component-abi.schema.json') as {
      required: string[];
      properties: Record<string, { const?: string }>;
    };
    expect(abi.required).toEqual(['abi_version', 'prop_types']);
    expect(abi.properties['abi_version']?.const).toBe('1.0');
  });

  it('schema 与合法样例不包含禁止字段名', () => {
    for (const file of schemaFiles) {
      const keys = new Set<string>();
      collectKeys(readJson(file), keys);
      const forbidden = [...keys].filter((key) => FORBIDDEN_FIELD_NAMES.has(key.toLowerCase()));
      expect(forbidden, `${file} 含禁止字段`).toEqual([]);
    }
    const validSampleFiles = readdirSync(SAMPLES_DIR).filter(
      (file) => file.endsWith('.json') && file.includes('.valid.'),
    );
    for (const file of validSampleFiles) {
      const keys = new Set<string>();
      collectKeys(readJson(path.join('samples', file)), keys);
      const forbidden = [...keys].filter((key) => FORBIDDEN_FIELD_NAMES.has(key.toLowerCase()));
      expect(forbidden, `${file} 含禁止字段`).toEqual([]);
    }
  });
});

describe('Schema 正反样例结构校验', () => {
  const sampleFiles = readdirSync(SAMPLES_DIR).filter((file) => file.endsWith('.json'));

  it('样例目录包含四个契约的正反样例', () => {
    const names = sampleFiles.join('\n');
    for (const contract of Object.keys(VALIDATORS)) {
      expect(names).toContain(`${contract}.valid.json`);
      expect(names).toMatch(new RegExp(`${contract}\\.invalid-[a-z-]+\\.json`));
    }
    expect(sampleFiles.length).toBeGreaterThanOrEqual(12);
  });

  it.each(sampleFiles)('%s 校验结果符合预期', (file) => {
    const contract = file.split('.')[0] ?? '';
    const validator = VALIDATORS[contract];
    expect(validator, `未知契约前缀 ${contract}`).toBeDefined();
    if (!validator) {
      return;
    }
    const result = validator(readJson(path.join('samples', file)));
    const codes = result.diagnostics.map((d) => d.code);
    if (file.includes('.valid.')) {
      expect(result.diagnostics).toEqual([]);
      expect(result.valid).toBe(true);
      return;
    }
    expect(result.valid).toBe(false);
    const expected = EXPECTED_INVALID_CODES[file];
    expect(expected, `${file} 缺少期望诊断码配置`).toBeDefined();
    for (const code of expected ?? []) {
      expect(codes, `${file} 应包含诊断码 ${code}`).toContain(code);
    }
    expect(result.diagnostics.every((d) => (d.path ?? '').length > 0)).toBe(true);
  });
});

describe('校验函数对运行时篡改的防御', () => {
  function loadValid(file: string): Record<string, unknown> {
    return readJson(path.join('samples', file)) as Record<string, unknown>;
  }

  it('拒绝 SQL 字符串字段与原始表达式字段', () => {
    const def = loadValid('ui-definition.valid.json');
    const views = def['views'] as Array<Record<string, unknown>>;
    const dataSource = views[0]?.['data_source'] as Record<string, unknown>;
    dataSource['sql'] = 'SELECT * FROM sales_order';
    const result = validateUiDefinition(def);
    expect(result.valid).toBe(false);
    expect(result.diagnostics.some((d) => d.code === 'FORBIDDEN_FIELD')).toBe(true);

    const def2 = loadValid('ui-definition.valid.json');
    const interactions = def2['interactions'] as Array<Record<string, unknown>>;
    const first = interactions[0];
    expect(first).toBeDefined();
    if (first) {
      first['condition'] = { expression_id: 'x', expression: 'selection.primary != null' };
    }
    const result2 = validateUiDefinition(def2);
    expect(result2.valid).toBe(false);
    expect(result2.diagnostics.some((d) => d.code === 'FORBIDDEN_FIELD')).toBe(true);
  });

  it('拒绝布局中未知动作类型与命令绑定缺失版本', () => {
    const def = loadValid('ui-definition.valid.json');
    const interactions = def['interactions'] as Array<Record<string, unknown>>;
    if (interactions[0]) {
      interactions[0]['action'] = { type: 'http_call', url: 'https://example.com' };
    }
    const result = validateUiDefinition(def);
    expect(result.valid).toBe(false);
    expect(result.diagnostics.some((d) => d.code === 'UNKNOWN_ACTION_TYPE')).toBe(true);

    const def2 = loadValid('ui-definition.valid.json');
    const interactions2 = def2['interactions'] as Array<Record<string, unknown>>;
    if (interactions2[0]) {
      interactions2[0]['action'] = { type: 'command', command: { operation_id: 'submit_sales_order' } };
    }
    const result2 = validateUiDefinition(def2);
    expect(result2.valid).toBe(false);
    expect(result2.diagnostics.some((d) => d.code === 'MISSING_FIELD')).toBe(true);
  });

  it('拒绝超过嵌套上限的布局树', () => {
    let node: Record<string, unknown> = { type: 'stack', children: [] };
    for (let i = 0; i < 40; i += 1) {
      node = { type: 'stack', children: [node] };
    }
    const def = {
      schema_version: '1.0.0',
      page_id: 'deep_page',
      title: '过深页面',
      version: 1,
      route: { path: '/deep' },
      views: [{ view_id: 'main_view', layout: { type: 'stack', children: [] } }],
      layout: node,
    };
    const result = validateUiDefinition(def);
    expect(result.valid).toBe(false);
    expect(result.diagnostics.some((d) => d.code === 'LAYOUT_DEPTH_EXCEEDED')).toBe(true);
  });

  it('Render Plan 拒绝未解析组件、ABI 不匹配与 error 诊断', () => {
    const plan = loadValid('render-plan.valid.json');
    const components = plan['components'] as Array<Record<string, unknown>>;
    if (components[0]) {
      components[0]['abi_version'] = '2.0';
    }
    const abiResult = validateRenderPlan(plan);
    expect(abiResult.valid).toBe(false);
    expect(abiResult.diagnostics.some((d) => d.code === 'UNSUPPORTED_ABI')).toBe(true);

    const plan2 = loadValid('render-plan.valid.json');
    plan2['components'] = [];
    const unresolved = validateRenderPlan(plan2);
    expect(unresolved.valid).toBe(false);
    expect(unresolved.diagnostics.some((d) => d.code === 'UNRESOLVED_COMPONENT')).toBe(true);

    const plan3 = loadValid('render-plan.valid.json');
    plan3['diagnostics'] = [{ severity: 'error', code: 'COMPILE_ERROR', message: 'failed' }];
    const blocked = validateRenderPlan(plan3);
    expect(blocked.valid).toBe(false);
    expect(blocked.diagnostics.some((d) => d.code === 'RENDER_PLAN_BLOCKED')).toBe(true);
  });

  it('Component Manifest 拒绝源码字段、ABI 不匹配与非法网络访问', () => {
    const manifest = loadValid('component-manifest.valid.json');
    manifest['source_code'] = 'export default {}';
    const codeResult = validateComponentManifest(manifest);
    expect(codeResult.valid).toBe(false);
    expect(codeResult.diagnostics.some((d) => d.code === 'FORBIDDEN_FIELD')).toBe(true);

    const manifest2 = loadValid('component-manifest.valid.json');
    manifest2['supported_runtime_abi'] = '9.9';
    const abiResult = validateComponentManifest(manifest2);
    expect(abiResult.valid).toBe(false);
    expect(abiResult.diagnostics.some((d) => d.code === 'UNSUPPORTED_RUNTIME_ABI')).toBe(true);

    const manifest3 = loadValid('component-manifest.valid.json');
    manifest3['network_access'] = { allowed: false, endpoints: ['https://example.com'] };
    const netResult = validateComponentManifest(manifest3);
    expect(netResult.valid).toBe(false);
    expect(netResult.diagnostics.some((d) => d.code === 'NETWORK_ACCESS_VIOLATION')).toBe(true);
  });

  it('Component ABI 拒绝不匹配版本与缺失类型约束', () => {
    const abi = loadValid('component-abi.valid.json');
    abi['abi_version'] = '2.0';
    const versionResult = validateComponentAbi(abi);
    expect(versionResult.valid).toBe(false);
    expect(versionResult.diagnostics.some((d) => d.code === 'UNSUPPORTED_ABI')).toBe(true);

    const abi2 = loadValid('component-abi.valid.json');
    abi2['prop_types'] = { tone: { type: 'enum' }, list: { type: 'array' } };
    const propResult = validateComponentAbi(abi2);
    expect(propResult.valid).toBe(false);
    const codes = propResult.diagnostics.map((d) => d.code);
    expect(codes.filter((code) => code === 'MISSING_FIELD').length).toBeGreaterThanOrEqual(2);
  });
});
