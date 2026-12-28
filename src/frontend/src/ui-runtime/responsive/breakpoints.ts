import { designTokens } from '../../shared/design-tokens';
import type {
  BreakpointConfig,
  BreakpointName,
  BreakpointScale,
  DeviceClass,
  DeviceThresholds,
  ResponsiveViewportInfo,
  ResolveResponsiveOptions,
} from './types';

export const DEFAULT_BREAKPOINTS: BreakpointScale = {
  sm: designTokens.breakpoints.sm,
  md: designTokens.breakpoints.md,
  lg: designTokens.breakpoints.lg,
  xl: designTokens.breakpoints.xl,
};

export const DEFAULT_DEVICES: DeviceThresholds = {
  mobileMax: designTokens.devices.mobileMax,
  tabletMin: designTokens.devices.tabletMin,
  tabletMax: designTokens.devices.tabletMax,
  desktopMin: designTokens.devices.desktopMin,
};

const BREAKPOINT_ORDER: BreakpointName[] = ['sm', 'md', 'lg', 'xl'];

export function resolveBreakpointConfig(options: ResolveResponsiveOptions = {}): BreakpointConfig {
  return {
    breakpoints: { ...DEFAULT_BREAKPOINTS, ...(options.breakpoints ?? {}) },
    devices: { ...DEFAULT_DEVICES, ...(options.devices ?? {}) },
  };
}

export function isBreakpointName(value: unknown): value is BreakpointName {
  return typeof value === 'string' && (BREAKPOINT_ORDER as string[]).includes(value);
}

export function breakpointRank(name: BreakpointName): number {
  return BREAKPOINT_ORDER.indexOf(name);
}

/**
 * 依据视口宽度解析当前断点（保持 C0 行为：>= xl 为 xl，>= lg 为 lg，
 * >= md 为 md，其余为 sm）。
 */
export function resolveBreakpoint(
  viewportWidth: number,
  breakpoints: Partial<BreakpointScale> = {},
): BreakpointName {
  const scale = { ...DEFAULT_BREAKPOINTS, ...breakpoints };
  if (viewportWidth >= scale.xl) {
    return 'xl';
  }
  if (viewportWidth >= scale.lg) {
    return 'lg';
  }
  if (viewportWidth >= scale.md) {
    return 'md';
  }
  return 'sm';
}

/**
 * 解析设备类别：mobile < 768px，tablet 768-1023px，desktop >= 1024px（可配置）。
 */
export function resolveDeviceClass(
  viewportWidth: number,
  devices: Partial<DeviceThresholds> = {},
): DeviceClass {
  const thresholds = { ...DEFAULT_DEVICES, ...devices };
  if (viewportWidth <= thresholds.mobileMax) {
    return 'mobile';
  }
  if (viewportWidth >= thresholds.desktopMin) {
    return 'desktop';
  }
  if (viewportWidth >= thresholds.tabletMin && viewportWidth <= thresholds.tabletMax) {
    return 'tablet';
  }
  return viewportWidth < thresholds.tabletMin ? 'mobile' : 'desktop';
}

export function resolveViewportInfo(
  viewportWidth: number,
  viewportHeight?: number,
  options: ResolveResponsiveOptions = {},
): ResponsiveViewportInfo {
  const config = resolveBreakpointConfig(options);
  const width = Number.isFinite(viewportWidth) ? Math.max(0, viewportWidth) : 0;
  const breakpoint = resolveBreakpoint(width, config.breakpoints);
  const device = resolveDeviceClass(width, config.devices);
  return {
    width,
    ...(viewportHeight !== undefined ? { height: viewportHeight } : {}),
    breakpoint,
    device,
    isMobile: device === 'mobile',
    isTablet: device === 'tablet',
    isDesktop: device === 'desktop',
  };
}

export const DEVICE_CLASSES: readonly DeviceClass[] = ['mobile', 'tablet', 'desktop'];
