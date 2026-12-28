import type { RenderPlan } from '../../shared/contracts';
import type { BreakpointToken } from '../../shared/design-tokens';

export type BreakpointName = BreakpointToken;
export type DeviceClass = 'mobile' | 'tablet' | 'desktop';

export interface BreakpointScale {
  sm: number;
  md: number;
  lg: number;
  xl: number;
}

export interface DeviceThresholds {
  mobileMax: number;
  tabletMin: number;
  tabletMax: number;
  desktopMin: number;
}

export interface BreakpointConfig {
  breakpoints: BreakpointScale;
  devices: DeviceThresholds;
}

export interface ViewportSize {
  width: number;
  height?: number;
}

export type ViewportInput = number | ViewportSize;

export interface ResponsiveViewportInfo {
  width: number;
  height?: number;
  breakpoint: BreakpointName;
  device: DeviceClass;
  isMobile: boolean;
  isTablet: boolean;
  isDesktop: boolean;
}

export interface AppliedOverrideInfo {
  nodeId?: string;
  breakpoint: BreakpointName;
  hidden?: boolean;
  propKeys: string[];
}

export type TableDegradationStrategy = 'cards' | 'contained-scroll';

export interface ResponsiveResolutionInfo extends ResponsiveViewportInfo {
  hiddenNodeIds: string[];
  priorityReordered: boolean;
  mobileDegradationApplied: boolean;
  touchTargetMin: number;
  focusStyle: 'outline';
  tableStrategies: Record<string, TableDegradationStrategy>;
  noForcedHorizontalScroll: boolean;
  appliedOverrides: AppliedOverrideInfo[];
}

export interface ResolveResponsiveOptions {
  breakpoints?: Partial<BreakpointScale>;
  devices?: Partial<DeviceThresholds>;
  /** 大断点覆盖是否向下级联（默认 true，桌面优先覆盖语义）。 */
  cascade?: boolean;
  /** 手机端是否自动应用防横向滚动降级（默认 true）。 */
  degradeMobile?: boolean;
  touchTargetMin?: number;
}

export interface ResponsiveResolution {
  plan: RenderPlan;
  info: ResponsiveResolutionInfo;
}

export interface MediaQueryListLike {
  matches: boolean;
  media?: string;
  addEventListener?: (type: 'change', listener: (event: { matches: boolean }) => void) => void;
  removeEventListener?: (type: 'change', listener: (event: { matches: boolean }) => void) => void;
  addListener?: (listener: (event: { matches: boolean }) => void) => void;
  removeListener?: (listener: (event: { matches: boolean }) => void) => void;
}

export interface WindowLike {
  innerWidth: number;
  innerHeight?: number;
  addEventListener?: (type: 'resize', listener: () => void) => void;
  removeEventListener?: (type: 'resize', listener: () => void) => void;
  matchMedia?: (query: string) => MediaQueryListLike;
}

export interface UseViewportOptions {
  window?: WindowLike | null;
  matchMedia?: ((query: string) => MediaQueryListLike) | null;
  initialWidth?: number;
  initialHeight?: number;
  auto?: boolean;
  listenMatchMedia?: boolean;
  breakpoints?: Partial<BreakpointScale>;
  devices?: Partial<DeviceThresholds>;
}
