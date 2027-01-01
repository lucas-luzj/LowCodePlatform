import type { LayoutNode, RenderPlan, ResponsiveOverride } from '../../shared/contracts';
import { designTokens } from '../../shared/design-tokens';
import { breakpointRank, isBreakpointName, resolveViewportInfo } from './breakpoints';
import type {
  AppliedOverrideInfo,
  BreakpointName,
  ResponsiveResolution,
  ResponsiveResolutionInfo,
  ResolveResponsiveOptions,
  TableDegradationStrategy,
  ViewportInput,
} from './types';

interface MutableNode {
  id?: string;
  type?: string;
  priority?: number;
  span?: number;
  props?: Record<string, unknown>;
  responsive?: ResponsiveOverride[];
  visible_when?: unknown;
  children?: MutableNode[];
  component?: {
    component_id?: string;
    version?: string;
    props?: Record<string, unknown>;
    children?: MutableNode[];
    [key: string]: unknown;
  };
  [key: string]: unknown;
}

const RESERVED_OVERRIDE_KEYS = new Set(['hidden', 'visible', 'priority', 'span']);
const LAYOUT_RESERVED_KEYS = new Set(['hidden', 'visible', 'priority', 'span', 'interaction_id']);
const MOBILE_CARD_COMPONENTS = new Set(['data.data_list', 'data.business_list']);

function clonePlan<T>(value: T): T {
  return JSON.parse(JSON.stringify(value)) as T;
}

function parseViewportInput(input: ViewportInput): { width: number; height?: number } {
  if (typeof input === 'number') {
    return { width: input };
  }
  return {
    width: input.width,
    ...(input.height !== undefined ? { height: input.height } : {}),
  };
}

function matchesBreakpoint(
  overrideBreakpoint: BreakpointName,
  current: BreakpointName,
  cascade: boolean,
): boolean {
  if (overrideBreakpoint === current) {
    return true;
  }
  if (!cascade) {
    return false;
  }
  // 桌面优先覆盖：更大断点的覆盖向下级联到更小视口。
  return breakpointRank(overrideBreakpoint) > breakpointRank(current);
}

function collectOverrideProps(
  node: MutableNode,
  breakpoint: BreakpointName,
  cascade: boolean,
  applied: AppliedOverrideInfo[],
): { props: Record<string, unknown>; hidden?: boolean; visible?: boolean; priority?: number; span?: number; hiddenSet: boolean } {
  const overrides = Array.isArray(node.responsive) ? node.responsive : [];
  const matched = overrides
    .filter((item): item is ResponsiveOverride => {
      return Boolean(item) && isBreakpointName(item.breakpoint) && matchesBreakpoint(item.breakpoint, breakpoint, cascade);
    })
    .sort((a, b) => breakpointRank(b.breakpoint) - breakpointRank(a.breakpoint));

  const merged: Record<string, unknown> = {};
  let hiddenSet = false;
  let hidden: boolean | undefined;
  let visible: boolean | undefined;
  let priority: number | undefined;
  let span: number | undefined;

  for (const override of matched) {
    const propKeys: string[] = [];
    if (override.hidden === true) {
      hidden = true;
      hiddenSet = true;
    } else if (override.hidden === false) {
      hidden = false;
      hiddenSet = true;
    }
    const props = override.props && typeof override.props === 'object' ? override.props : {};
    for (const [key, value] of Object.entries(props)) {
      propKeys.push(key);
      if (key === 'hidden') {
        if (value === true) {
          hidden = true;
          hiddenSet = true;
        } else if (value === false) {
          hidden = false;
          hiddenSet = true;
        }
        continue;
      }
      if (key === 'visible') {
        if (value === false) {
          hidden = true;
          hiddenSet = true;
        } else if (value === true) {
          hidden = false;
          hiddenSet = true;
        }
        visible = value === true;
        continue;
      }
      if (key === 'priority' && typeof value === 'number' && Number.isFinite(value)) {
        priority = value;
        continue;
      }
      if (key === 'span' && typeof value === 'number' && Number.isInteger(value) && value >= 1 && value <= 24) {
        span = value;
        continue;
      }
      merged[key] = value;
    }
    applied.push({
      ...(typeof node.id === 'string' ? { nodeId: node.id } : {}),
      breakpoint: override.breakpoint,
      ...(hidden !== undefined ? { hidden } : {}),
      propKeys,
    });
  }
  return {
    props: merged,
    ...(hidden !== undefined ? { hidden } : {}),
    ...(visible !== undefined ? { visible } : {}),
    ...(priority !== undefined ? { priority } : {}),
    ...(span !== undefined ? { span } : {}),
    hiddenSet,
  };
}

function applyLayoutProps(node: MutableNode, overrideProps: Record<string, unknown>): void {
  const filtered: Record<string, unknown> = {};
  for (const [key, value] of Object.entries(overrideProps)) {
    if (RESERVED_OVERRIDE_KEYS.has(key) || LAYOUT_RESERVED_KEYS.has(key)) {
      continue;
    }
    filtered[key] = value;
  }
  if (Object.keys(filtered).length === 0) {
    return;
  }
  node.props = { ...(node.props ?? {}), ...filtered };
}

function applyComponentProps(node: MutableNode, overrideProps: Record<string, unknown>): void {
  if (!node.component || typeof node.component !== 'object') {
    return;
  }
  const filtered: Record<string, unknown> = {};
  for (const [key, value] of Object.entries(overrideProps)) {
    if (RESERVED_OVERRIDE_KEYS.has(key)) {
      continue;
    }
    if (key === 'view_mode' && value === 'card') {
      filtered[key] = 'cards';
      continue;
    }
    filtered[key] = value;
  }
  if (Object.keys(filtered).length === 0) {
    return;
  }
  node.component.props = { ...(node.component.props ?? {}), ...filtered };
}

function applyMobileLayoutDegradation(
  node: MutableNode,
  width: number,
  strategy: { applied: boolean },
): void {
  if (node.type === 'stack') {
    const props = { ...(node.props ?? {}) };
    if (props['direction'] === 'horizontal') {
      props['direction'] = 'vertical';
      node.props = props;
      strategy.applied = true;
    }
    return;
  }
  if (node.type === 'grid') {
    const props = { ...(node.props ?? {}) };
    const columns = typeof props['columns'] === 'number' ? props['columns'] : 1;
    let changed = false;
    if (columns > 1) {
      props['columns'] = 1;
      changed = true;
    }
    if (typeof props['min_column_width'] === 'number' && props['min_column_width'] > width) {
      delete props['min_column_width'];
      changed = true;
    }
    if (changed) {
      node.props = props;
      strategy.applied = true;
    }
    return;
  }
  if (node.type === 'flex') {
    const props = { ...(node.props ?? {}) };
    const direction = typeof props['direction'] === 'string' ? props['direction'] : 'row';
    const wrap = typeof props['wrap'] === 'string' ? props['wrap'] : 'nowrap';
    if ((direction === 'row' || direction === 'row-reverse') && wrap === 'nowrap') {
      props['wrap'] = 'wrap';
      node.props = props;
      strategy.applied = true;
    }
  }
}

function applyMobileTableDegradation(
  node: MutableNode,
  tableStrategies: Record<string, TableDegradationStrategy>,
  strategy: { applied: boolean },
): void {
  if (node.type !== 'component' || !node.component) {
    return;
  }
  const componentId = node.component.component_id;
  if (typeof componentId !== 'string' || !MOBILE_CARD_COMPONENTS.has(componentId)) {
    return;
  }
  const props = { ...(node.component.props ?? {}) };
  const mode = props['view_mode'];
  if (mode === undefined || mode === 'auto') {
    props['view_mode'] = 'cards';
    node.component.props = props;
    tableStrategies[node.id ?? componentId] = 'cards';
    strategy.applied = true;
    return;
  }
  if (mode === 'table') {
    tableStrategies[node.id ?? componentId] = 'contained-scroll';
    return;
  }
  if (mode === 'cards' || mode === 'card') {
    if (mode === 'card') {
      props['view_mode'] = 'cards';
      node.component.props = props;
    }
    tableStrategies[node.id ?? componentId] = 'cards';
  }
}

interface WalkContext {
  breakpoint: BreakpointName;
  device: string;
  width: number;
  cascade: boolean;
  degradeMobile: boolean;
  info: ResponsiveResolutionInfo;
  tableStrategies: Record<string, TableDegradationStrategy>;
}

function readRawPriority(node: MutableNode): number | undefined {
  const raw = node['priority'];
  return typeof raw === 'number' && Number.isFinite(raw) ? raw : undefined;
}

function readRawSpan(node: MutableNode): number | undefined {
  const raw = node['span'];
  return typeof raw === 'number' && Number.isInteger(raw) && raw >= 1 && raw <= 24 ? raw : undefined;
}

function sortChildrenByPriority(children: MutableNode[], ctx: WalkContext): MutableNode[] {
  const priorities = children.map((child) => {
    const raw = readRawPriority(child);
    return raw === undefined ? Number.POSITIVE_INFINITY : raw;
  });
  if (priorities.every((value) => value === Number.POSITIVE_INFINITY)) {
    return children;
  }
  const indexed = children.map((child, index) => ({ child, index, priority: priorities[index] ?? Number.POSITIVE_INFINITY }));
  indexed.sort((a, b) => {
    if (a.priority !== b.priority) {
      return a.priority - b.priority;
    }
    return a.index - b.index;
  });
  const reordered = indexed.some((entry, index) => entry.index !== index);
  if (reordered) {
    ctx.info.priorityReordered = true;
  }
  return indexed.map((entry) => entry.child);
}

function transformNode(node: MutableNode, ctx: WalkContext): MutableNode | null {
  if (!node || typeof node !== 'object') {
    return node;
  }
  const isMobile = ctx.device === 'mobile';
  const override = collectOverrideProps(node, ctx.breakpoint, ctx.cascade, ctx.info.appliedOverrides);

  // 先应用手机端基础降级，再应用显式响应式覆盖（显式覆盖优先）。
  if (isMobile && ctx.degradeMobile) {
    const baseDegradation = { applied: false };
    applyMobileLayoutDegradation(node, ctx.width, baseDegradation);
    if (baseDegradation.applied) {
      ctx.info.mobileDegradationApplied = true;
    }
  }

  if (node.type === 'component') {
    applyComponentProps(node, override.props);
  } else {
    applyLayoutProps(node, override.props);
  }

  // 保留 node 级 priority/span（非可枚举 span 避免破坏 Render Plan 校验）。
  const effectivePriority = override.priority ?? readRawPriority(node);
  if (effectivePriority !== undefined) {
    Object.defineProperty(node, 'priority', {
      value: effectivePriority,
      enumerable: false,
      configurable: true,
      writable: true,
    });
  }
  const effectiveSpan = override.span ?? readRawSpan(node);
  if (effectiveSpan !== undefined) {
    Object.defineProperty(node, 'span', {
      value: effectiveSpan,
      enumerable: false,
      configurable: true,
      writable: true,
    });
  }

  if (isMobile && ctx.degradeMobile) {
    const degradation = { applied: false };
    applyMobileTableDegradation(node, ctx.tableStrategies, degradation);
    if (degradation.applied) {
      ctx.info.mobileDegradationApplied = true;
    }
  }

  if (override.hidden === true) {
    if (typeof node.id === 'string') {
      ctx.info.hiddenNodeIds.push(node.id);
    }
    return null;
  }

  if (node.type === 'component') {
    const children = Array.isArray(node.component?.children) ? node.component.children : [];
    const nextChildren: MutableNode[] = [];
    for (const child of children) {
      const transformed = transformNode(child, ctx);
      if (transformed) {
        nextChildren.push(transformed);
      }
    }
    const sorted = sortChildrenByPriority(nextChildren, ctx);
    if (node.component && Array.isArray(node.component.children)) {
      node.component.children = sorted;
    }
    return node;
  }

  const children = Array.isArray(node.children) ? node.children : [];
  const nextChildren: MutableNode[] = [];
  for (const child of children) {
    const transformed = transformNode(child, ctx);
    if (transformed) {
      nextChildren.push(transformed);
    }
  }
  node.children = sortChildrenByPriority(nextChildren, ctx);
  return node;
}

/**
 * 按视口解析响应式 Render Plan：
 * - 断点匹配应用节点上的 responsive 覆盖（layout/component 的 direction/columns/gap/span/
 *   hidden/priority/交互属性等）；
 * - 手机端默认降级（横向 Stack→纵向、Grid 多列→单列、DataList 自动表格→卡片、
 *   Flex 行布局允许换行），避免强制横向滚动；
 * - 只改变 Presentation（布局/可见性/顺序/展示属性），不修改 bindings 与 interactions，
 *   保证 PC 与手机共享同一业务语义。
 */
export function resolveResponsivePlanDetailed(
  plan: RenderPlan,
  viewport: ViewportInput,
  options: ResolveResponsiveOptions = {},
): ResponsiveResolution {
  const { width, height } = parseViewportInput(viewport);
  const viewportInfo = resolveViewportInfo(width, height, options);
  const cascade = options.cascade !== false;
  const degradeMobile = options.degradeMobile !== false;
  const touchTargetMin = options.touchTargetMin ?? designTokens.touchTarget.min;
  const cloned = clonePlan(plan);
  const root = cloned.root_layout as unknown as MutableNode;
  const info: ResponsiveResolutionInfo = {
    ...viewportInfo,
    hiddenNodeIds: [],
    priorityReordered: false,
    mobileDegradationApplied: false,
    touchTargetMin,
    focusStyle: 'outline',
    tableStrategies: {},
    noForcedHorizontalScroll: true,
    appliedOverrides: [],
  };
  const ctx: WalkContext = {
    breakpoint: viewportInfo.breakpoint,
    device: viewportInfo.device,
    width: viewportInfo.width,
    cascade,
    degradeMobile,
    info,
    tableStrategies: info.tableStrategies,
  };
  const transformedRoot = transformNode(root, ctx);
  if (transformedRoot) {
    cloned.root_layout = transformedRoot as unknown as LayoutNode;
  }
  return { plan: cloned, info };
}

export function resolveResponsivePlan(
  plan: RenderPlan,
  viewport: ViewportInput,
  options: ResolveResponsiveOptions = {},
): RenderPlan {
  return resolveResponsivePlanDetailed(plan, viewport, options).plan;
}

/** 判断给定宽度下是否应使用触控友好的最小点击区域。 */
export function getTouchTargetSize(width: number, options: ResolveResponsiveOptions = {}): number {
  const info = resolveViewportInfo(width, undefined, options);
  if (info.isMobile) {
    return options.touchTargetMin ?? designTokens.touchTarget.min;
  }
  return options.touchTargetMin ?? designTokens.touchTarget.compact;
}

export function isTouchTargetSufficient(size: number, minimum = designTokens.touchTarget.min): boolean {
  return Number.isFinite(size) && size >= minimum;
}
