import type {
  ComponentCapability,
  ComponentManifest,
  ComponentPermission,
  PropsSchema,
} from '../../shared/contracts';
import { SUPPORTED_RUNTIME_ABI } from '../../shared/contracts';

const HEX = '0123456789abcdef';

/**
 * 内置组件确定性摘要（非密码学哈希）。
 *
 * 仅用于为内置组件生成满足 Manifest 完整性字段格式的稳定 `sha256:` 形状字符串，
 * 便于快照/比对；**不是** SHA-256，也不提供任何密码学抗碰撞或防篡改保证。
 * 内置组件的完整性由 `component-registry/builtin-allowlist.ts` 中的白名单保证，
 * 而非由本函数或 Manifest 的 `signature` 字段保证。保留导出名以兼容既有测试。
 */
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
 *
 * 安全声明：`signature` 字段仅为满足 Manifest Schema 的结构要求，固定使用
 * `key_id: 'form9-builtin'`，**不对内置组件做密码学签名验证**；内置组件的完整性
 * 由注册表的内置白名单（component_id + author.organization='form9' + 期望 package_hash）保证。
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
      key_id: 'form9-builtin',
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
