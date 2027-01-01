import { defineComponent, h, type Component } from 'vue';
import { beforeEach, describe, expect, it } from 'vitest';
import type { ComponentManifest, PropsSchema, ValidationResult } from '../src/shared/contracts';
import {
  clearRegistry,
  isAbiCompatible,
  listComponents,
  registerBuiltinComponents,
  registerComponentPackage,
  resolveComponent,
  validateProps,
} from '../src/ui-runtime/component-registry';

const HASH = `sha256:${'a'.repeat(64)}`;

function createManifest(overrides: Partial<ComponentManifest> = {}): ComponentManifest {
  return {
    component_id: 'test.widget',
    version: '1.0.0',
    author: { name: 'test author' },
    package_hash: HASH,
    signature: {
      algorithm: 'ed25519',
      key_id: 'test-key',
      value: 'c2lnbmF0dXJlLWRlbW8tdmFsdWUtMDAwMDAwMDAwMDAw',
    },
    permissions: ['render'],
    capabilities: ['display'],
    network_access: { allowed: false },
    data_bindings: { supported_kinds: [] },
    supported_runtime_abi: '1.0',
    props_schema: {
      type: 'object',
      properties: { text: { type: 'string' } },
      required: ['text'],
    },
    ...overrides,
  };
}

const DummyWidget = defineComponent({
  name: 'DummyWidget',
  render() {
    return h('div', 'dummy');
  },
});

/**
 * BC-FIX-006：registerComponent 仅接受内置白名单组件，非内置测试组件改由
 * registerComponentPackage 的 verified_package 通道注册（测试桩 verifier 恒通过）。
 */
function registerTestComponent(manifest: ComponentManifest, component: Component): ValidationResult {
  return registerComponentPackage(
    { source: 'verified_package', manifest, component },
    { verify: () => true },
  );
}

describe('Component Registry 注册与解析', () => {
  beforeEach(() => {
    clearRegistry();
  });

  it('注册合法 Manifest 后可解析并出现在 listComponents 中', () => {
    const manifest = createManifest();
    const result = registerTestComponent(manifest, DummyWidget);
    expect(result.valid).toBe(true);
    expect(result.diagnostics).toEqual([]);

    const entries = listComponents();
    expect(entries).toHaveLength(1);
    expect(entries[0]?.registryKey).toBe('test.widget@1.0.0');

    const resolved = resolveComponent('test.widget', '1.0.0', '1.0');
    expect(resolved.ok).toBe(true);
    if (resolved.ok) {
      expect(resolved.entry.manifest.component_id).toBe('test.widget');
      expect(resolved.entry.component).toBe(DummyWidget);
    }
  });

  it('未知组件与版本不匹配返回结构化诊断且不降级执行', () => {
    const unknown = resolveComponent('core.unknown', '1.0.0', '1.0');
    expect(unknown.ok).toBe(false);
    if (!unknown.ok) {
      expect(unknown.diagnostics[0]?.code).toBe('UNKNOWN_COMPONENT');
      expect(unknown.diagnostics[0]?.severity).toBe('error');
    }

    registerTestComponent(createManifest(), DummyWidget);
    const wrongVersion = resolveComponent('test.widget', '2.0.0', '1.0');
    expect(wrongVersion.ok).toBe(false);
    if (!wrongVersion.ok) {
      expect(wrongVersion.diagnostics[0]?.code).toBe('UNKNOWN_COMPONENT');
    }
  });

  it('ABI 版本不匹配的组件被拒绝注册与解析', () => {
    const manifest = createManifest({ supported_runtime_abi: '2.0' });
    const result = registerTestComponent(manifest, DummyWidget);
    expect(result.valid).toBe(false);
    expect(result.diagnostics.some((d) => d.code === 'UNSUPPORTED_RUNTIME_ABI')).toBe(true);
    expect(listComponents()).toHaveLength(0);

    registerTestComponent(createManifest(), DummyWidget);
    const resolved = resolveComponent('test.widget', '1.0.0', '2.0');
    expect(resolved.ok).toBe(false);
    if (!resolved.ok) {
      expect(resolved.diagnostics[0]?.code).toBe('UNSUPPORTED_ABI');
    }
    expect(isAbiCompatible('1.0')).toBe(true);
    expect(isAbiCompatible('1.1')).toBe(false);
  });

  it('拒绝重复注册与非法组件实现', () => {
    registerTestComponent(createManifest(), DummyWidget);
    const duplicate = registerTestComponent(createManifest(), DummyWidget);
    expect(duplicate.valid).toBe(false);
    expect(duplicate.diagnostics.some((d) => d.code === 'DUPLICATE_COMPONENT')).toBe(true);

    clearRegistry();
    const badImpl = registerTestComponent(
      createManifest({ component_id: 'test.bad' }),
      null as unknown as typeof DummyWidget,
    );
    expect(badImpl.valid).toBe(false);
    expect(badImpl.diagnostics.some((d) => d.code === 'INVALID_COMPONENT_IMPLEMENTATION')).toBe(true);
  });

  it('校验 Manifest 字段完整性、hash/signature 格式、权限与 props_schema', () => {
    const missing = registerTestComponent({} as ComponentManifest, DummyWidget);
    expect(missing.valid).toBe(false);
    expect(missing.diagnostics.some((d) => d.code === 'MISSING_FIELD')).toBe(true);

    const badHash = registerTestComponent(
      createManifest({ component_id: 'test.bad_hash', package_hash: 'md5:123' }),
      DummyWidget,
    );
    expect(badHash.valid).toBe(false);
    expect(badHash.diagnostics.some((d) => d.code === 'INVALID_FORMAT')).toBe(true);

    const badSignature = registerTestComponent(
      createManifest({
        component_id: 'test.bad_sig',
        signature: { algorithm: 'ed25519', key_id: 'k', value: 'short' },
      }),
      DummyWidget,
    );
    expect(badSignature.valid).toBe(false);
    expect(badSignature.diagnostics.some((d) => d.code === 'INVALID_FORMAT')).toBe(true);

    const badPermission = registerTestComponent(
      createManifest({
        component_id: 'test.bad_perm',
        permissions: ['render', 'root_access' as unknown as 'render'],
      }),
      DummyWidget,
    );
    expect(badPermission.valid).toBe(false);
    expect(badPermission.diagnostics.some((d) => d.code === 'INVALID_ENUM')).toBe(true);

    const badSchema = registerTestComponent(
      createManifest({
        component_id: 'test.bad_schema',
        props_schema: {
          type: 'object',
          properties: { tone: { type: 'enum' } as unknown as ComponentManifest['props_schema']['properties'][string] },
        },
      }),
      DummyWidget,
    );
    expect(badSchema.valid).toBe(false);
    expect(badSchema.diagnostics.some((d) => d.code === 'MISSING_FIELD')).toBe(true);

    const unknownField = registerTestComponent(
      createManifest({
        component_id: 'test.extra',
        ...({ source_code: 'export default {}' } as unknown as Partial<ComponentManifest>),
      }),
      DummyWidget,
    );
    expect(unknownField.valid).toBe(false);
    expect(unknownField.diagnostics.some((d) => d.code === 'FORBIDDEN_FIELD')).toBe(true);
  });

  it('拒绝 network_access.allowed=true 与非法 endpoints 声明', () => {
    const allowed = registerTestComponent(
      createManifest({
        component_id: 'test.network',
        network_access: { allowed: true, endpoints: ['https://example.com'] },
      }),
      DummyWidget,
    );
    expect(allowed.valid).toBe(false);
    expect(allowed.diagnostics.some((d) => d.code === 'NETWORK_ACCESS_FORBIDDEN')).toBe(true);

    const violation = registerTestComponent(
      createManifest({
        component_id: 'test.network2',
        network_access: { allowed: false, endpoints: ['https://example.com'] },
      }),
      DummyWidget,
    );
    expect(violation.valid).toBe(false);
    expect(violation.diagnostics.some((d) => d.code === 'NETWORK_ACCESS_VIOLATION')).toBe(true);
    expect(listComponents()).toHaveLength(0);
  });

  it('内置 L1/L2 组件通过 Manifest 注册且可解析', () => {
    registerBuiltinComponents();
    const entries = listComponents();
    expect(entries.length).toBeGreaterThanOrEqual(18);
    expect(entries.every((entry) => isAbiCompatible(entry.manifest.supported_runtime_abi))).toBe(true);

    for (const id of ['core.text', 'core.button', 'core.input', 'core.tabs', 'core.dialog', 'data.data_list', 'data.business_list', 'data.pagination']) {
      const resolved = resolveComponent(id, '1.0.0', '1.0');
      expect(resolved.ok, `${id} 应可解析`).toBe(true);
    }

    const dataList = resolveComponent('data.data_list', '1.0.0', '1.0');
    const businessList = resolveComponent('data.business_list', '1.0.0', '1.0');
    expect(dataList.ok && businessList.ok).toBe(true);
    if (dataList.ok && businessList.ok) {
      expect(businessList.entry.component).toBe(dataList.entry.component);
      expect(businessList.entry.manifest.props_schema).toEqual(dataList.entry.manifest.props_schema);
    }

    clearRegistry();
    expect(listComponents()).toHaveLength(0);
  });
});

describe('组件属性校验（props_schema）', () => {
  const schema: PropsSchema = {
    type: 'object',
    properties: {
      name: { type: 'string', min_length: 2, max_length: 10, pattern: '^[a-z]+$' },
      count: { type: 'integer', minimum: 0, maximum: 10 },
      ratio: { type: 'number', minimum: 0, maximum: 1 },
      enabled: { type: 'boolean' },
      tone: { type: 'enum', enum: ['primary', 'secondary'] },
      tags: { type: 'array', items: { type: 'string', max_length: 5 } },
      nested: {
        type: 'object',
        properties: { id: { type: 'string', format: 'identifier' } },
        required: ['id'],
      },
      free: { type: 'object', properties: {} },
      mixed: { type: 'union', any_of: [{ type: 'string' }, { type: 'number' }] },
      optional_null: { type: 'string', nullable: true },
    },
    required: ['name'],
  };

  it('合法属性通过校验', () => {
    const result = validateProps(
      {
        name: 'abc',
        count: 3,
        ratio: 0.5,
        enabled: true,
        tone: 'primary',
        tags: ['a', 'bb'],
        nested: { id: 'order_id' },
        free: { anything: 1 },
        mixed: 42,
        optional_null: null,
      },
      schema,
    );
    expect(result.valid).toBe(true);
    expect(result.diagnostics).toEqual([]);
  });

  it('未知属性、缺失必填属性被拒绝（additionalProperties:false）', () => {
    const result = validateProps({ extra: 'x' }, schema);
    expect(result.valid).toBe(false);
    const codes = result.diagnostics.map((d) => d.code);
    expect(codes).toContain('UNKNOWN_PROP');
    expect(codes).toContain('MISSING_PROP');
  });

  it('基础类型、整数、枚举、数组、对象、union 非法值产生结构化诊断', () => {
    const result = validateProps(
      {
        name: 'ABCDEFGHIJK',
        count: 1.5,
        ratio: 2,
        enabled: 'yes',
        tone: 'ghost',
        tags: ['toolong', 3],
        nested: { id: '1bad', other: true },
        mixed: false,
        optional_null: 123,
      },
      schema,
    );
    expect(result.valid).toBe(false);
    const codes = result.diagnostics.map((d) => d.code);
    expect(codes).toContain('PROP_VALUE_TOO_LONG');
    expect(codes).toContain('INVALID_PROP_TYPE');
    expect(codes).toContain('PROP_VALUE_OUT_OF_RANGE');
    expect(codes).toContain('INVALID_PROP_ENUM');
    expect(codes).toContain('INVALID_PROP_FORMAT');
    expect(codes).toContain('UNKNOWN_PROP');
    const paths = result.diagnostics.map((d) => d.path);
    expect(paths).toContain('/props/count');
    expect(paths).toContain('/props/tags/1');
    expect(paths).toContain('/props/nested/id');
    expect(paths).toContain('/props/mixed');
    expect(paths).toContain('/props/optional_null');
  });

  it('必填对象字段缺失与字符串长度约束被诊断', () => {
    const result = validateProps({ name: 'a', nested: {} }, schema);
    expect(result.valid).toBe(false);
    const codes = result.diagnostics.map((d) => d.code);
    expect(codes).toContain('PROP_VALUE_TOO_SHORT');
    expect(codes).toContain('MISSING_PROP');
    expect(result.diagnostics.some((d) => d.path === '/props/nested/id')).toBe(true);
  });

  it('非对象 props 被拒绝', () => {
    const result = validateProps('not-an-object', schema);
    expect(result.valid).toBe(false);
    expect(result.diagnostics[0]?.code).toBe('INVALID_PROPS');
  });
});
