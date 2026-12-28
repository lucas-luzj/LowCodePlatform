export type {
  AppliedOverrideInfo,
  BreakpointConfig,
  BreakpointName,
  BreakpointScale,
  DeviceClass,
  DeviceThresholds,
  MediaQueryListLike,
  ResolveResponsiveOptions,
  ResponsiveResolution,
  ResponsiveResolutionInfo,
  ResponsiveViewportInfo,
  TableDegradationStrategy,
  UseViewportOptions,
  ViewportInput,
  ViewportSize,
  WindowLike,
} from './types';

export {
  DEFAULT_BREAKPOINTS,
  DEFAULT_DEVICES,
  DEVICE_CLASSES,
  breakpointRank,
  isBreakpointName,
  resolveBreakpoint,
  resolveBreakpointConfig,
  resolveDeviceClass,
  resolveViewportInfo,
} from './breakpoints';

export {
  getTouchTargetSize,
  isTouchTargetSufficient,
  resolveResponsivePlan,
  resolveResponsivePlanDetailed,
} from './resolver';

export { useViewport } from './useViewport';
export type { UseViewportReturn } from './useViewport';

export { default as ViewportProvider } from './ViewportProvider.vue';
export { VIEWPORT_CONTEXT_KEY, injectViewportContext } from './viewport-context';
export type { ViewportContext } from './viewport-context';
