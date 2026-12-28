<script setup lang="ts">
import { computed, provide } from 'vue';
import type { UseViewportOptions } from './types';
import { useViewport } from './useViewport';
import { VIEWPORT_CONTEXT_KEY } from './viewport-context';
import type { ViewportContext } from './viewport-context';

const props = withDefaults(
  defineProps<{
    initialWidth?: number;
    initialHeight?: number;
    breakpoints?: UseViewportOptions['breakpoints'];
    devices?: UseViewportOptions['devices'];
    listenMatchMedia?: boolean;
  }>(),
  {},
);

const viewport = useViewport({
  ...(props.initialWidth !== undefined ? { initialWidth: props.initialWidth } : {}),
  ...(props.initialHeight !== undefined ? { initialHeight: props.initialHeight } : {}),
  ...(props.breakpoints ? { breakpoints: props.breakpoints } : {}),
  ...(props.devices ? { devices: props.devices } : {}),
  ...(props.listenMatchMedia !== undefined ? { listenMatchMedia: props.listenMatchMedia } : {}),
});

const context: ViewportContext = {
  width: viewport.width,
  height: viewport.height,
  breakpoint: viewport.breakpoint,
  device: viewport.device,
  isMobile: viewport.isMobile,
  isTablet: viewport.isTablet,
  isDesktop: viewport.isDesktop,
  info: viewport.info,
  refresh: viewport.refresh,
};

provide(VIEWPORT_CONTEXT_KEY, context);

const widthValue = computed(() => viewport.width.value);
const breakpointValue = computed(() => viewport.breakpoint.value);
const deviceValue = computed(() => viewport.device.value);

defineExpose({
  getViewport: () => context.info.value,
  getWidth: () => widthValue.value,
  getBreakpoint: () => breakpointValue.value,
  getDevice: () => deviceValue.value,
  refresh: viewport.refresh,
});
</script>

<template>
  <div
    class="f9-viewport-provider"
    :data-viewport-width="widthValue"
    :data-breakpoint="breakpointValue"
    :data-device="deviceValue"
  >
    <slot :viewport="context.info.value" :breakpoint="breakpointValue" :device="deviceValue" />
  </div>
</template>
