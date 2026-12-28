import type { Component } from 'vue';
import type { ComponentManifest, Diagnostic, ValidationResult } from '../../shared/contracts';
import { SUPPORTED_RUNTIME_ABI, validateComponentManifest } from '../../shared/contracts';
import { BUILTIN_COMPONENT_IDS, expectedBuiltinPackageHash } from './builtin-allowlist';

/** 组件来源：v1 仅允许内置组件与通过 verifier 校验的组件包，不再支持 external。 */
export type ComponentSource = 'builtin' | 'verified_package';

/** 组件完整性来源：内置组件由白名单保证，受审核组件包由 verifier 保证。 */
export type ComponentIntegrity = 'builtin-allowlist' | 'verified-package';

export interface ComponentRegistryEntry {
  registryKey: string;
  manifest: ComponentManifest;
  component: Component;
  source: ComponentSource;
  integrity: ComponentIntegrity;
}

export type ComponentResolution =
  | { ok: true; entry: ComponentRegistryEntry }
  | { ok: false; diagnostics: Diagnostic[] };

/** 组件包描述：声明来源、Manifest 与实现对象；source 在运行时按 fail-closed 校验。 */
export interface ComponentPackageDescriptor {
  source: string;
  manifest: ComponentManifest;
  component: Component;
}

/** 受审核组件包校验器；仅当返回 true 时才允许注册 verified_package。 */
export interface ComponentPackageVerifier {
  verify(pkg: ComponentPackageDescriptor): boolean;
}

/**
 * ABI 版本必须精确匹配，不匹配时拒绝加载（C1 组件注册表实现）。
 */
export function isAbiCompatible(abiVersion: string, supportedAbi: string = SUPPORTED_RUNTIME_ABI): boolean {
  return abiVersion === supportedAbi;
}

const registry = new Map<string, ComponentRegistryEntry>();

function registryKeyOf(componentId: string, version: string): string {
  return `${componentId}@${version}`;
}

function isRecord(value: unknown): value is Record<string, unknown> {
  return typeof value === 'object' && value !== null && !Array.isArray(value);
}

function registryDiagnostic(code: string, message: string, path: string, relatedRef?: string): Diagnostic {
  return {
    severity: 'error',
    code,
    message,
    path,
    source: 'component-registry',
    ...(relatedRef ? { related_ref: relatedRef } : {}),
  };
}

/**
 * 校验内置白名单：component_id 必须在内置集合中、author.organization 必须为 form9、
 * package_hash 必须与内置期望值一致；任一不满足即视为未校验。
 */
function isBuiltinAllowlisted(manifest: Record<string, unknown>): boolean {
  const componentId = manifest['component_id'];
  const version = manifest['version'];
  if (typeof componentId !== 'string' || typeof version !== 'string') {
    return false;
  }
  if (!BUILTIN_COMPONENT_IDS.has(componentId)) {
    return false;
  }
  const author = manifest['author'];
  if (!isRecord(author) || author['organization'] !== 'form9') {
    return false;
  }
  const packageHash = manifest['package_hash'];
  const expectedHash = expectedBuiltinPackageHash(componentId, version);
  return expectedHash !== undefined && packageHash === expectedHash;
}

/**
 * 注册组件包（唯一注册入口）。
 *
 * - source='builtin'：仅允许内置白名单 component_id + author.organization='form9' +
 *   package_hash 匹配内置期望值，否则 COMPONENT_PACKAGE_UNVERIFIED；
 * - source='verified_package'：必须提供 verifier，缺省/缺失 -> COMPONENT_PACKAGE_UNVERIFIED，
 *   verifier 返回 false 或抛错 -> COMPONENT_PACKAGE_SIGNATURE_INVALID；
 * - source='external' 或未知来源：一律 EXTERNAL_COMPONENT_NOT_ALLOWED。
 *
 * 任何错误都拒绝注册并返回结构化诊断，绝不动态执行远程/未审核组件代码。
 */
export function registerComponentPackage(
  pkg: ComponentPackageDescriptor,
  verifier?: ComponentPackageVerifier,
): ValidationResult {
  const diagnostics: Diagnostic[] = [];

  if (!isRecord(pkg)) {
    diagnostics.push(registryDiagnostic('INVALID_COMPONENT_PACKAGE', '组件包描述必须为对象', '/package'));
    return { valid: false, diagnostics };
  }

  const raw: unknown = pkg.manifest;
  if (!isRecord(raw)) {
    diagnostics.push(registryDiagnostic('INVALID_COMPONENT_MANIFEST', 'Component Manifest 必须为对象', '/manifest'));
    return { valid: false, diagnostics };
  }

  const manifestResult = validateComponentManifest(raw);
  diagnostics.push(...manifestResult.diagnostics);

  const networkAccess = raw['network_access'];
  if (isRecord(networkAccess) && networkAccess['allowed'] === true) {
    diagnostics.push(
      registryDiagnostic(
        'NETWORK_ACCESS_FORBIDDEN',
        'UI Runtime 组件不允许声明 network_access.allowed=true',
        '/network_access',
      ),
    );
  }

  const supportedAbi = raw['supported_runtime_abi'];
  if (typeof supportedAbi === 'string' && !isAbiCompatible(supportedAbi)) {
    if (!diagnostics.some((d) => d.code === 'UNSUPPORTED_RUNTIME_ABI')) {
      diagnostics.push(
        registryDiagnostic(
          'UNSUPPORTED_RUNTIME_ABI',
          `组件 supported_runtime_abi ${supportedAbi} 与运行时 ABI ${SUPPORTED_RUNTIME_ABI} 不兼容`,
          '/supported_runtime_abi',
        ),
      );
    }
  }

  const component = pkg.component;
  if (component === null || (typeof component !== 'object' && typeof component !== 'function')) {
    diagnostics.push(
      registryDiagnostic('INVALID_COMPONENT_IMPLEMENTATION', '组件实现必须为 Vue 组件对象或函数', '/component'),
    );
  }

  const componentId = raw['component_id'];
  const version = raw['version'];
  let key: string | undefined;
  if (typeof componentId === 'string' && typeof version === 'string') {
    key = registryKeyOf(componentId, version);
  }

  const source: unknown = pkg.source;
  if (source === 'builtin') {
    if (!isBuiltinAllowlisted(raw)) {
      diagnostics.push(
        registryDiagnostic(
          'COMPONENT_PACKAGE_UNVERIFIED',
          `内置组件 ${typeof componentId === 'string' ? componentId : '<unknown>'} 未通过内置白名单校验`,
          '/component_id',
          key,
        ),
      );
    }
  } else if (source === 'verified_package') {
    if (!verifier || typeof verifier.verify !== 'function') {
      diagnostics.push(
        registryDiagnostic(
          'COMPONENT_PACKAGE_UNVERIFIED',
          'verified_package 必须提供 ComponentPackageVerifier 校验通过后方可注册',
          '/source',
          key,
        ),
      );
    } else {
      let verified = false;
      try {
        verified = verifier.verify(pkg) === true;
      } catch {
        verified = false;
      }
      if (!verified) {
        diagnostics.push(
          registryDiagnostic(
            'COMPONENT_PACKAGE_SIGNATURE_INVALID',
            '组件包 verifier 校验未通过，拒绝注册',
            '/signature',
            key,
          ),
        );
      }
    }
  } else {
    diagnostics.push(
      registryDiagnostic(
        'EXTERNAL_COMPONENT_NOT_ALLOWED',
        `不允许的组件来源 ${typeof source === 'string' ? source : '<unknown>'}：v1 仅允许内置白名单或受审核组件包`,
        '/source',
        key,
      ),
    );
  }

  if (key && registry.has(key)) {
    diagnostics.push(
      registryDiagnostic('DUPLICATE_COMPONENT', `组件 ${key} 已注册，拒绝重复注册`, '/component_id', key),
    );
  }

  const valid = !diagnostics.some((d) => d.severity === 'error');
  if (valid && key && (source === 'builtin' || source === 'verified_package')) {
    registry.set(key, {
      registryKey: key,
      manifest: pkg.manifest,
      component,
      source,
      integrity: source === 'builtin' ? 'builtin-allowlist' : 'verified-package',
    });
  }
  return { valid, diagnostics };
}

/**
 * 内置组件注册兼容入口。内部走 builtin 白名单校验：非内置 component_id、
 * 非 form9 组织或 package_hash 不匹配一律拒绝（COMPONENT_PACKAGE_UNVERIFIED）。
 */
export function registerComponent(manifest: ComponentManifest, component: Component): ValidationResult {
  return registerComponentPackage({ source: 'builtin', manifest, component });
}

/**
 * 解析已注册且 ABI 版本兼容的组件；未知组件、ABI 不匹配或未通过校验的组件
 * 一律返回结构化诊断，绝不降级执行未知组件（fail-closed）。
 */
export function resolveComponent(
  componentId: string,
  version: string,
  abiVersion: string = SUPPORTED_RUNTIME_ABI,
): ComponentResolution {
  const key = registryKeyOf(componentId, version);
  if (!isAbiCompatible(abiVersion)) {
    return {
      ok: false,
      diagnostics: [
        registryDiagnostic(
          'UNSUPPORTED_ABI',
          `组件 ${key} 请求的 ABI 版本 ${abiVersion} 与运行时 ABI ${SUPPORTED_RUNTIME_ABI} 不匹配`,
          '/abi_version',
          key,
        ),
      ],
    };
  }
  const entry = registry.get(key);
  if (!entry) {
    return {
      ok: false,
      diagnostics: [
        registryDiagnostic('UNKNOWN_COMPONENT', `组件 ${key} 未注册，拒绝渲染`, '/component', key),
      ],
    };
  }
  if (entry.source !== 'builtin' && entry.source !== 'verified_package') {
    return {
      ok: false,
      diagnostics: [
        registryDiagnostic(
          'EXTERNAL_COMPONENT_NOT_ALLOWED',
          `组件 ${key} 来源 ${String(entry.source)} 不被允许，拒绝渲染`,
          '/source',
          key,
        ),
      ],
    };
  }
  const expectedIntegrity: ComponentIntegrity =
    entry.source === 'builtin' ? 'builtin-allowlist' : 'verified-package';
  if (entry.integrity !== expectedIntegrity) {
    return {
      ok: false,
      diagnostics: [
        registryDiagnostic('COMPONENT_PACKAGE_UNVERIFIED', `组件 ${key} 完整性状态不一致，拒绝渲染`, '/integrity', key),
      ],
    };
  }
  if (entry.source === 'builtin') {
    const manifestRecord: unknown = entry.manifest;
    if (!isRecord(manifestRecord) || !isBuiltinAllowlisted(manifestRecord)) {
      return {
        ok: false,
        diagnostics: [
          registryDiagnostic('COMPONENT_PACKAGE_UNVERIFIED', `内置组件 ${key} 未通过白名单复核，拒绝渲染`, '/component_id', key),
        ],
      };
    }
  }
  if (!isAbiCompatible(entry.manifest.supported_runtime_abi, abiVersion)) {
    return {
      ok: false,
      diagnostics: [
        registryDiagnostic(
          'UNSUPPORTED_ABI',
          `组件 ${key} 声明的 ABI ${entry.manifest.supported_runtime_abi} 与请求 ABI ${abiVersion} 不兼容`,
          '/abi_version',
          key,
        ),
      ],
    };
  }
  return { ok: true, entry };
}

/** 列出已注册且版本兼容的组件清单。 */
export function listComponents(): ComponentRegistryEntry[] {
  const result: ComponentRegistryEntry[] = [];
  for (const entry of registry.values()) {
    if (isAbiCompatible(entry.manifest.supported_runtime_abi)) {
      result.push(entry);
    }
  }
  return result;
}

/** 清空注册表（测试用）。 */
export function clearRegistry(): void {
  registry.clear();
}
