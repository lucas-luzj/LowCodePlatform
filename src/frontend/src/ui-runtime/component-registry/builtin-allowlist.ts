import type { ComponentManifest } from '../../shared/contracts';
import { L1_MANIFESTS } from '../components/l1/manifests';
import { L2_MANIFESTS } from '../components/l2/manifests';

/** 返回全部内置 L1/L2 组件的 Manifest。 */
export function listBuiltinManifests(): ComponentManifest[] {
  return [...L1_MANIFESTS, ...L2_MANIFESTS];
}

/**
 * 内置组件白名单（component_id 集合）。
 * 仅此处列出的 component_id 允许以 source='builtin' 注册；该集合是 v1 内置组件完整性的唯一信任来源。
 */
export const BUILTIN_COMPONENT_IDS: ReadonlySet<string> = new Set(
  listBuiltinManifests().map((manifest) => manifest.component_id),
);

/**
 * 返回内置组件（component_id + version）对应的期望 package_hash。
 * 仅用于白名单一致性校验，不构成密码学签名验证。
 */
export function expectedBuiltinPackageHash(componentId: string, version: string): string | undefined {
  const match = listBuiltinManifests().find(
    (manifest) => manifest.component_id === componentId && manifest.version === version,
  );
  return match?.package_hash;
}
