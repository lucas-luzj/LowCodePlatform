import type {
  ComponentCapability,
  ComponentManifest,
  ComponentPermission,
  PropsSchema,
} from '../../shared/contracts';
import { SUPPORTED_RUNTIME_ABI } from '../../shared/contracts';

const HEX = '0123456789abcdef';

/** 为内置组件生成确定性的 sha256 形状包哈希（非加密用途，仅满足 Manifest 完整性字段格式）。 */
export function deterministicPackageHash(seed: string): string {
  let hash = '';
  for (let index = 0; index < 64; index += 1) {
    const code = seed.length > 0 ? seed.charCodeAt(index % seed.length) : 0;
    const value = (code + index * 7 + ((index * index) % 13)) % 16;
    hash += HEX[value] ?? '0';
  }
  return `sha256:${hash}`;
}

export interface BuiltinManifestInput {
  component_id: string;
  description: string;
  capabilities: ComponentCapability[];
  props_schema: PropsSchema;
  permissions?: ComponentPermission[];
  package_hash?: string;
  version?: string;
}

/**
 * 构造内置组件的合法 Manifest：无网络访问、受限权限、固定 ABI 1.0。
 */
export function createBuiltinManifest(input: BuiltinManifestInput): ComponentManifest {
  const version = input.version ?? '1.0.0';
  return {
    component_id: input.component_id,
    version,
    description: input.description,
    author: {
      name: 'form9 core team',
      organization: 'form9',
      contact: 'core@form9.local',
    },
    package_hash: input.package_hash ?? deterministicPackageHash(`${input.component_id}@${version}`),
    signature: {
      algorithm: 'ed25519',
      key_id: 'form9-core-2026',
      value: 'c2lnbmF0dXJlLWRlbW8tdmFsdWUtMDAwMDAwMDAwMDAw',
    },
    permissions: input.permissions ?? ['render'],
    capabilities: input.capabilities,
    network_access: { allowed: false },
    data_bindings: { supported_kinds: [] },
    supported_runtime_abi: SUPPORTED_RUNTIME_ABI,
    props_schema: input.props_schema,
  };
}
