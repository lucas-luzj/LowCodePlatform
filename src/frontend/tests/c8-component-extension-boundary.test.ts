import { defineComponent, h } from 'vue';
import { beforeEach, describe, expect, it } from 'vitest';
import type { ComponentManifest } from '../src/shared/contracts';
import {
  BUILTIN_COMPONENT_IDS,
  clearRegistry,
  createBuiltinManifest,
  deterministicPackageHash,
  listBuiltinManifests,
  listComponents,
  registerBuiltinComponents,
  registerComponent,
  registerComponentPackage,
  resolveComponent,
} from '../src/ui-runtime/component-registry';
import type { ComponentPackageDescriptor } from '../src/ui-runtime/component-registry';

const HASH = `sha256:${'a'.repeat(64)}`;

function createPackageManifest(overrides: Partial<ComponentManifest> = {}): ComponentManifest {
  return {
    component_id: 'test.widget',
    version: '1.0.0',
    author: { name: 'test author', organization: 'test-org' },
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
  name: 'BoundaryDummyWidget',
  render() {
    return h('div', 'dummy');
  },
});

function diagnosticCodes(result: { diagnostics: Array<{ code: string }> }): string[] {
  return result.diagnostics.map((diagnostic) => diagnostic.code);
}

describe('BC-FIX-006 组件扩展体系边界', () => {
  beforeEach(() => {
    clearRegistry();
  });

  it('内置组件经白名单注册与解析正常，integrity=builtin-allowlist；ABI 不匹配拒绝', () => {
    registerBuiltinComponents();
    const entries = listComponents();
    expect(entries.length).toBeGreaterThanOrEqual(17);
    expect(entries.every((entry) => entry.source === 'builtin')).toBe(true);
    expect(entries.every((entry) => entry.integrity === 'builtin-allowlist')).toBe(true);

    const resolved = resolveComponent('core.text', '1.0.0', '1.0');
    expect(resolved.ok).toBe(true);
    if (resolved.ok) {
      expect(resolved.entry.manifest.component_id).toBe('core.text');
      expect(resolved.entry.source).toBe('builtin');
      expect(resolved.entry.integrity).toBe('builtin-allowlist');
    }

    const builtin = listBuiltinManifests().find((manifest) => manifest.component_id === 'core.text');
    expect(builtin).toBeDefined();
    if (!builtin) {
      return;
    }
    clearRegistry();
    const incompatible = registerComponent(
      { ...builtin, supported_runtime_abi: '2.0' },
      DummyWidget,
    );
    expect(incompatible.valid).toBe(false);
    expect(diagnosticCodes(incompatible)).toContain('UNSUPPORTED_RUNTIME_ABI');
    expect(listComponents()).toHaveLength(0);

    const abiMismatch = resolveComponent('core.text', '1.0.0', '2.0');
    expect(abiMismatch.ok).toBe(false);
    if (!abiMismatch.ok) {
      expect(abiMismatch.diagnostics[0]?.code).toBe('UNSUPPORTED_ABI');
    }
  });

  it('registerComponent 传入非内置 component_id 被拒绝，注册表不变', () => {
    const emptyResult = registerComponent(createPackageManifest(), DummyWidget);
    expect(emptyResult.valid).toBe(false);
    expect(diagnosticCodes(emptyResult)).toContain('COMPONENT_PACKAGE_UNVERIFIED');
    expect(listComponents()).toHaveLength(0);

    registerBuiltinComponents();
    const before = listComponents().length;
    const nonBuiltin = registerComponent(
      createPackageManifest({ component_id: 'test.non_builtin' }),
      DummyWidget,
    );
    expect(nonBuiltin.valid).toBe(false);
    expect(diagnosticCodes(nonBuiltin)).toContain('COMPONENT_PACKAGE_UNVERIFIED');
    expect(listComponents()).toHaveLength(before);
    expect(listComponents().some((entry) => entry.manifest.component_id === 'test.non_builtin')).toBe(false);
    expect(resolveComponent('test.non_builtin', '1.0.0').ok).toBe(false);
  });

  it('registerComponentPackage 拒绝 external 与未知来源：EXTERNAL_COMPONENT_NOT_ALLOWED', () => {
    const external: ComponentPackageDescriptor = {
      source: 'external',
      manifest: createPackageManifest({ component_id: 'test.external' }),
      component: DummyWidget,
    };
    const externalResult = registerComponentPackage(external, { verify: () => true });
    expect(externalResult.valid).toBe(false);
    expect(diagnosticCodes(externalResult)).toContain('EXTERNAL_COMPONENT_NOT_ALLOWED');
    expect(listComponents()).toHaveLength(0);

    const unknown: ComponentPackageDescriptor = {
      source: 'remote_script',
      manifest: createPackageManifest({ component_id: 'test.remote' }),
      component: DummyWidget,
    };
    const unknownResult = registerComponentPackage(unknown, { verify: () => true });
    expect(unknownResult.valid).toBe(false);
    expect(diagnosticCodes(unknownResult)).toContain('EXTERNAL_COMPONENT_NOT_ALLOWED');
    expect(listComponents()).toHaveLength(0);
  });

  it('registerComponentPackage 校验 verified_package 的 verifier 与 ABI', () => {
    const pkg: ComponentPackageDescriptor = {
      source: 'verified_package',
      manifest: createPackageManifest({ component_id: 'test.verified' }),
      component: DummyWidget,
    };

    const noVerifier = registerComponentPackage(pkg);
    expect(noVerifier.valid).toBe(false);
    expect(diagnosticCodes(noVerifier)).toContain('COMPONENT_PACKAGE_UNVERIFIED');
    expect(listComponents()).toHaveLength(0);

    const verifierFalse = registerComponentPackage(pkg, { verify: () => false });
    expect(verifierFalse.valid).toBe(false);
    expect(diagnosticCodes(verifierFalse)).toContain('COMPONENT_PACKAGE_SIGNATURE_INVALID');
    expect(listComponents()).toHaveLength(0);

    const verifierThrows = registerComponentPackage(pkg, {
      verify: () => {
        throw new Error('verifier failure');
      },
    });
    expect(verifierThrows.valid).toBe(false);
    expect(diagnosticCodes(verifierThrows)).toContain('COMPONENT_PACKAGE_SIGNATURE_INVALID');
    expect(listComponents()).toHaveLength(0);

    const verified = registerComponentPackage(pkg, { verify: () => true });
    expect(verified.valid).toBe(true);
    expect(verified.diagnostics).toEqual([]);
    const resolved = resolveComponent('test.verified', '1.0.0');
    expect(resolved.ok).toBe(true);
    if (resolved.ok) {
      expect(resolved.entry.source).toBe('verified_package');
      expect(resolved.entry.integrity).toBe('verified-package');
    }

    const incompatiblePkg: ComponentPackageDescriptor = {
      source: 'verified_package',
      manifest: createPackageManifest({ component_id: 'test.verified_bad_abi', supported_runtime_abi: '2.0' }),
      component: DummyWidget,
    };
    const incompatible = registerComponentPackage(incompatiblePkg, { verify: () => true });
    expect(incompatible.valid).toBe(false);
    expect(diagnosticCodes(incompatible)).toContain('UNSUPPORTED_RUNTIME_ABI');
    expect(resolveComponent('test.verified_bad_abi', '1.0.0').ok).toBe(false);
  });

  it('builtin 包 author.organization 非 form9 或 package_hash 不匹配被拒绝：COMPONENT_PACKAGE_UNVERIFIED', () => {
    const builtin = listBuiltinManifests().find((manifest) => manifest.component_id === 'core.text');
    expect(builtin).toBeDefined();
    if (!builtin) {
      return;
    }

    const wrongOrg = registerComponentPackage(
      {
        source: 'builtin',
        manifest: { ...builtin, author: { ...builtin.author, organization: 'third-party' } },
        component: DummyWidget,
      },
    );
    expect(wrongOrg.valid).toBe(false);
    expect(diagnosticCodes(wrongOrg)).toContain('COMPONENT_PACKAGE_UNVERIFIED');
    expect(listComponents()).toHaveLength(0);

    const wrongHash = registerComponentPackage({
      source: 'builtin',
      manifest: { ...builtin, package_hash: `sha256:${'0'.repeat(64)}` },
      component: DummyWidget,
    });
    expect(wrongHash.valid).toBe(false);
    expect(diagnosticCodes(wrongHash)).toContain('COMPONENT_PACKAGE_UNVERIFIED');
    expect(listComponents()).toHaveLength(0);

    const nonBuiltinId = registerComponentPackage({
      source: 'builtin',
      manifest: { ...builtin, component_id: 'evil.widget' },
      component: DummyWidget,
    });
    expect(nonBuiltinId.valid).toBe(false);
    expect(diagnosticCodes(nonBuiltinId)).toContain('COMPONENT_PACKAGE_UNVERIFIED');
    expect(listComponents()).toHaveLength(0);

    const validBuiltin = registerComponentPackage({
      source: 'builtin',
      manifest: builtin,
      component: DummyWidget,
    });
    expect(validBuiltin.valid).toBe(true);
    expect(listComponents()).toHaveLength(1);
    const resolved = resolveComponent('core.text', '1.0.0');
    expect(resolved.ok).toBe(true);
    if (resolved.ok) {
      expect(resolved.entry.source).toBe('builtin');
      expect(resolved.entry.integrity).toBe('builtin-allowlist');
    }
  });

  it('network_access.allowed=true 仍被拒绝，不进入注册表', () => {
    const pkg: ComponentPackageDescriptor = {
      source: 'verified_package',
      manifest: createPackageManifest({
        component_id: 'test.network',
        network_access: { allowed: true, endpoints: ['https://example.com'] },
      }),
      component: DummyWidget,
    };
    const result = registerComponentPackage(pkg, { verify: () => true });
    expect(result.valid).toBe(false);
    expect(diagnosticCodes(result)).toContain('NETWORK_ACCESS_FORBIDDEN');
    expect(listComponents()).toHaveLength(0);
    expect(resolveComponent('test.network', '1.0.0').ok).toBe(false);
  });

  it('内置 Manifest 固定 key_id=form9-builtin，确定性摘要仅作内置完整性字段', () => {
    const sample = createBuiltinManifest({
      component_id: 'core.sample',
      description: 'sample',
      capabilities: ['display'],
      props_schema: { type: 'object', properties: {} },
    });
    expect(sample.signature.key_id).toBe('form9-builtin');
    expect(sample.package_hash).toBe(deterministicPackageHash('core.sample@1.0.0'));
    expect(sample.package_hash).toMatch(/^sha256:[a-f0-9]{64}$/);

    for (const manifest of listBuiltinManifests()) {
      expect(manifest.signature.key_id).toBe('form9-builtin');
      expect(manifest.author.organization).toBe('form9');
      expect(BUILTIN_COMPONENT_IDS.has(manifest.component_id)).toBe(true);
    }
  });
});
