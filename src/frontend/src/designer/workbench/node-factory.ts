import type {
  ComponentManifest,
  FlexProps,
  GridProps,
  LayoutNode,
  PropTypeDefinition,
  StackProps,
} from '../../shared/contracts';
import { resolveComponent } from '../../ui-runtime/component-registry';

export type LayoutContainerType = 'stack' | 'grid' | 'flex';

export type PaletteNodeSpec =
  | {
      kind: 'layout';
      layoutType: LayoutContainerType;
      id?: string;
      props?: Record<string, unknown>;
      children?: LayoutNode[];
    }
  | {
      kind: 'component';
      componentId: string;
      version?: string;
      id?: string;
      props?: Record<string, unknown>;
      children?: LayoutNode[];
    };

export function defaultLayoutProps(type: LayoutContainerType): StackProps | GridProps | FlexProps {
  if (type === 'grid') {
    return { columns: 2, gap: 16, padding: 16 } satisfies GridProps;
  }
  if (type === 'flex') {
    return { direction: 'row', gap: 8, align: 'center' } satisfies FlexProps;
  }
  return { direction: 'vertical', gap: 16, padding: 16 } satisfies StackProps;
}

export function createLayoutNode(
  type: LayoutContainerType,
  options: { id?: string; props?: Record<string, unknown>; children?: LayoutNode[] } = {},
): LayoutNode {
  const props = { ...defaultLayoutProps(type), ...(options.props ?? {}) };
  const base = {
    ...(options.id ? { id: options.id } : {}),
    type,
    props,
    children: options.children ? [...options.children] : [],
  };
  if (type === 'grid') {
    return base as unknown as LayoutNode;
  }
  if (type === 'flex') {
    return base as unknown as LayoutNode;
  }
  return base as unknown as LayoutNode;
}

function defaultForPropDefinition(def: PropTypeDefinition): unknown {
  if (def.default !== undefined) {
    return def.default;
  }
  switch (def.type) {
    case 'string':
      return '';
    case 'number':
    case 'integer':
      return def.minimum ?? 0;
    case 'boolean':
      return false;
    case 'enum':
      return def.enum && def.enum.length > 0 ? def.enum[0] : null;
    case 'array':
      return [];
    case 'object':
      return {};
    case 'union': {
      const first = def.any_of?.[0];
      return first ? defaultForPropDefinition(first) : null;
    }
    default:
      return null;
  }
}

export function createDefaultComponentProps(manifest: ComponentManifest): Record<string, unknown> {
  const props: Record<string, unknown> = {};
  const schema = manifest.props_schema;
  for (const [name, def] of Object.entries(schema.properties ?? {})) {
    if (def.default !== undefined) {
      props[name] = def.default;
    }
  }
  for (const requiredName of schema.required ?? []) {
    if (props[requiredName] !== undefined) {
      continue;
    }
    const def = schema.properties?.[requiredName];
    if (def) {
      props[requiredName] = defaultForPropDefinition(def);
    }
  }
  return props;
}

export function createComponentNode(
  componentId: string,
  version = '1.0.0',
  props?: Record<string, unknown>,
  options: { id?: string; children?: LayoutNode[] } = {},
): LayoutNode {
  const resolution = resolveComponent(componentId, version);
  const defaults = resolution.ok ? createDefaultComponentProps(resolution.entry.manifest) : {};
  const mergedProps = { ...defaults, ...(props ?? {}) };
  const component: Record<string, unknown> = {
    component_id: componentId,
    version,
    props: mergedProps,
  };
  const children = options.children ?? (resolution.ok && resolution.entry.manifest.capabilities.includes('container') ? [] : undefined);
  if (children !== undefined) {
    component.children = [...children];
  }
  return {
    ...(options.id ? { id: options.id } : {}),
    type: 'component',
    component,
  } as unknown as LayoutNode;
}

export function createNodeFromSpec(spec: PaletteNodeSpec): LayoutNode {
  if (spec.kind === 'layout') {
    return createLayoutNode(spec.layoutType, {
      ...(spec.id ? { id: spec.id } : {}),
      ...(spec.props ? { props: spec.props } : {}),
      ...(spec.children ? { children: spec.children } : {}),
    });
  }
  return createComponentNode(spec.componentId, spec.version ?? '1.0.0', spec.props, {
    ...(spec.id ? { id: spec.id } : {}),
    ...(spec.children ? { children: spec.children } : {}),
  });
}
