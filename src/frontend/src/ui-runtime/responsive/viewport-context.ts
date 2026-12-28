import { inject } from 'vue';
import type { ComputedRef, InjectionKey, Ref } from 'vue';
import type { BreakpointName, DeviceClass, ResponsiveViewportInfo } from './types';

export interface ViewportContext {
  width: Ref<number>;
  height: Ref<number>;
  breakpoint: ComputedRef<BreakpointName>;
  device: ComputedRef<DeviceClass>;
  isMobile: ComputedRef<boolean>;
  isTablet: ComputedRef<boolean>;
  isDesktop: ComputedRef<boolean>;
  info: ComputedRef<ResponsiveViewportInfo>;
  refresh: () => void;
}

export const VIEWPORT_CONTEXT_KEY: InjectionKey<ViewportContext> = Symbol('f9-viewport-context');

export function injectViewportContext(): ViewportContext | undefined {
  return inject(VIEWPORT_CONTEXT_KEY, undefined);
}
