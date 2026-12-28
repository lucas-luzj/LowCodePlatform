import { registerBuiltinComponents } from './builtins';

export {
  clearRegistry,
  isAbiCompatible,
  listComponents,
  registerComponent,
  resolveComponent,
} from './registry';
export type { ComponentRegistryEntry, ComponentResolution } from './registry';
export { applyPropDefaults, validateProps } from './props-validator';
export {
  createBuiltinManifest,
  deterministicPackageHash,
} from './manifest-helpers';
export type { BuiltinManifestInput } from './manifest-helpers';
export { listBuiltinManifests, registerBuiltinComponents } from './builtins';

// 内置 L1/L2 组件通过 Manifest 注册到注册表。
registerBuiltinComponents();
