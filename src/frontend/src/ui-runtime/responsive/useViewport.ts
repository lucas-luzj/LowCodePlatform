import { computed, getCurrentInstance, onBeforeUnmount, onMounted, ref } from 'vue';
import type { ComputedRef, Ref } from 'vue';
import { resolveBreakpointConfig, resolveViewportInfo } from './breakpoints';
import type {
  BreakpointName,
  DeviceClass,
  MediaQueryListLike,
  ResponsiveViewportInfo,
  UseViewportOptions,
  WindowLike,
} from './types';

export interface UseViewportReturn {
  width: Ref<number>;
  height: Ref<number>;
  breakpoint: ComputedRef<BreakpointName>;
  device: ComputedRef<DeviceClass>;
  isMobile: ComputedRef<boolean>;
  isTablet: ComputedRef<boolean>;
  isDesktop: ComputedRef<boolean>;
  info: ComputedRef<ResponsiveViewportInfo>;
  refresh: () => void;
  stop: () => void;
  start: () => void;
}

function resolveWindow(options: UseViewportOptions): WindowLike | null {
  if (options.window !== undefined) {
    return options.window;
  }
  if (typeof window !== 'undefined') {
    return window as unknown as WindowLike;
  }
  return null;
}

function readInitialWidth(options: UseViewportOptions, win: WindowLike | null): number {
  if (options.initialWidth !== undefined) {
    return options.initialWidth;
  }
  if (win && Number.isFinite(win.innerWidth)) {
    return win.innerWidth;
  }
  return 1280;
}

function readInitialHeight(options: UseViewportOptions, win: WindowLike | null): number {
  if (options.initialHeight !== undefined) {
    return options.initialHeight;
  }
  if (win && typeof win.innerHeight === 'number' && Number.isFinite(win.innerHeight)) {
    return win.innerHeight;
  }
  return 800;
}

/**
 * 响应式视口 composable：监听 window resize 与 matchMedia（均可注入 mock）。
 * 可在组件 setup 中自动挂载/卸载监听，也可在组件外手动 start()/stop()。
 */
export function useViewport(options: UseViewportOptions = {}): UseViewportReturn {
  const config = resolveBreakpointConfig(options);
  const win = resolveWindow(options);
  const width = ref<number>(readInitialWidth(options, win));
  const height = ref<number>(readInitialHeight(options, win));

  const info = computed<ResponsiveViewportInfo>(() => resolveViewportInfo(width.value, height.value, options));
  const breakpoint = computed<BreakpointName>(() => info.value.breakpoint);
  const device = computed<DeviceClass>(() => info.value.device);
  const isMobile = computed<boolean>(() => info.value.isMobile);
  const isTablet = computed<boolean>(() => info.value.isTablet);
  const isDesktop = computed<boolean>(() => info.value.isDesktop);

  const mediaQueries: MediaQueryListLike[] = [];
  const mediaListeners: Array<{ mql: MediaQueryListLike; listener: (event: { matches: boolean }) => void }> = [];
  let listening = false;
  let resizeListener: (() => void) | null = null;

  const readMatchMedia = (): ((query: string) => MediaQueryListLike) | null => {
    if (options.matchMedia !== undefined) {
      return options.matchMedia;
    }
    if (win && typeof win.matchMedia === 'function') {
      return win.matchMedia.bind(win);
    }
    return null;
  };

  const refreshFromQueries = (): void => {
    // 无可用 window.innerWidth 变化时，根据 matchMedia 结果推断设备宽度。
    if (mediaQueries.length === 0) {
      return;
    }
    const mobile = mediaQueries[0];
    const tablet = mediaQueries[1];
    const desktop = mediaQueries[2];
    if (desktop?.matches) {
      width.value = Math.max(width.value, config.devices.desktopMin);
      return;
    }
    if (tablet?.matches) {
      width.value = config.devices.tabletMin;
      return;
    }
    if (mobile?.matches) {
      width.value = Math.min(width.value, config.devices.mobileMax);
    }
  };

  const refresh = (): void => {
    if (win && options.initialWidth === undefined && Number.isFinite(win.innerWidth)) {
      width.value = win.innerWidth;
      if (typeof win.innerHeight === 'number' && Number.isFinite(win.innerHeight)) {
        height.value = win.innerHeight;
      }
    }
    refreshFromQueries();
  };

  const attachMediaQueries = (): void => {
    if (options.listenMatchMedia === false) {
      return;
    }
    const matchMedia = readMatchMedia();
    if (!matchMedia) {
      return;
    }
    const queries = [
      `(max-width: ${config.devices.mobileMax}px)`,
      `(min-width: ${config.devices.tabletMin}px) and (max-width: ${config.devices.tabletMax}px)`,
      `(min-width: ${config.devices.desktopMin}px)`,
    ];
    for (const query of queries) {
      let mql: MediaQueryListLike;
      try {
        mql = matchMedia(query);
      } catch {
        continue;
      }
      mediaQueries.push(mql);
      const listener = (): void => {
        refresh();
      };
      if (typeof mql.addEventListener === 'function') {
        mql.addEventListener('change', listener);
      } else if (typeof mql.addListener === 'function') {
        mql.addListener(listener);
      }
      mediaListeners.push({ mql, listener });
    }
  };

  const start = (): void => {
    if (listening) {
      return;
    }
    listening = true;
    if (win && typeof win.addEventListener === 'function') {
      resizeListener = () => {
        refresh();
      };
      win.addEventListener('resize', resizeListener);
    }
    attachMediaQueries();
    refresh();
  };

  const stop = (): void => {
    if (!listening) {
      return;
    }
    listening = false;
    if (win && resizeListener && typeof win.removeEventListener === 'function') {
      win.removeEventListener('resize', resizeListener);
    }
    resizeListener = null;
    for (const { mql, listener } of mediaListeners) {
      if (typeof mql.removeEventListener === 'function') {
        mql.removeEventListener('change', listener);
      } else if (typeof mql.removeListener === 'function') {
        mql.removeListener(listener);
      }
    }
    mediaListeners.length = 0;
    mediaQueries.length = 0;
  };

  const auto = options.auto !== false;
  if (auto) {
    if (getCurrentInstance()) {
      onMounted(() => {
        start();
      });
      onBeforeUnmount(() => {
        stop();
      });
    } else {
      start();
    }
  }

  return {
    width,
    height,
    breakpoint,
    device,
    isMobile,
    isTablet,
    isDesktop,
    info,
    refresh,
    stop,
    start,
  };
}
