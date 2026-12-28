import type { Component } from 'vue';
import type { ComponentManifest, Diagnostic, ValidationResult } from '../../shared/contracts';
import { SUPPORTED_RUNTIME_ABI, validateComponentManifest } from '../../shared/contracts';

export interface ComponentRegistryEntry {
  registryKey: string;
  manifest: ComponentManifest;
  component: Component;
}

export type ComponentResolution =
  | { ok: true; entry: ComponentRegistryEntry }
  | { ok: false; diagnostics: Diagnostic[] };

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
 * 注册组件。先校验 ComponentManifest（字段完整性、ABI 兼容、hash/signature 格式、
 * 网络访问与权限受限、props_schema 合法），再校验实现对象；任何错误都拒绝注册
 * 并返回结构化诊断。
 */
export function registerComponent(manifest: ComponentManifest, component: Component): ValidationResult {
  const raw: unknown = manifest;
  const diagnostics: Diagnostic[] = [];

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
    if (registry.has(key)) {
      diagnostics.push(
        registryDiagnostic('DUPLICATE_COMPONENT', `组件 ${key} 已注册，拒绝重复注册`, '/component_id', key),
      );
    }
  }

  const valid = !diagnostics.some((d) => d.severity === 'error');
  if (valid && key) {
    registry.set(key, {
      registryKey: key,
      manifest: manifest as ComponentManifest,
      component,
    });
  }
  return { valid, diagnostics };
}

/**
 * 解析已注册且 ABI 版本兼容的组件；未知组件或 ABI 不匹配返回结构化诊断，
 * 绝不降级执行未知组件。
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
