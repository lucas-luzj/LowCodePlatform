import { designTokens } from './tokens';

export type ThemeName = 'light' | 'dark';

export interface ThemeColorTokens {
  bgCanvas: string;
  bgSurface: string;
  bgMuted: string;
  borderSubtle: string;
  borderStrong: string;
  textPrimary: string;
  textSecondary: string;
  textInverse: string;
  primary: string;
  primaryHover: string;
  primarySoft: string;
  danger: string;
  warning: string;
  success: string;
  info: string;
  focusRing: string;
}

export interface ThemeTokens {
  name: ThemeName;
  color: ThemeColorTokens;
  spacing: typeof designTokens.spacing;
  radius: typeof designTokens.radius;
  typography: typeof designTokens.typography;
  density: typeof designTokens.density;
  breakpoints: typeof designTokens.breakpoints;
  devices: typeof designTokens.devices;
  touchTarget: typeof designTokens.touchTarget;
  contrast: typeof designTokens.contrast;
}

const LIGHT_COLORS: ThemeColorTokens = { ...designTokens.color };

const DARK_COLORS: ThemeColorTokens = {
  bgCanvas: '#0f172a',
  bgSurface: '#1e293b',
  bgMuted: '#334155',
  borderSubtle: '#334155',
  borderStrong: '#64748b',
  textPrimary: '#f1f5f9',
  textSecondary: '#cbd5e1',
  textInverse: '#0f172a',
  primary: '#60a5fa',
  primaryHover: '#93c5fd',
  primarySoft: '#1e3a5f',
  danger: '#f87171',
  warning: '#fbbf24',
  success: '#4ade80',
  info: '#38bdf8',
  focusRing: '#93c5fd',
};

export const themes: Record<ThemeName, ThemeTokens> = {
  light: {
    name: 'light',
    color: LIGHT_COLORS,
    spacing: designTokens.spacing,
    radius: designTokens.radius,
    typography: designTokens.typography,
    density: designTokens.density,
    breakpoints: designTokens.breakpoints,
    devices: designTokens.devices,
    touchTarget: designTokens.touchTarget,
    contrast: designTokens.contrast,
  },
  dark: {
    name: 'dark',
    color: DARK_COLORS,
    spacing: designTokens.spacing,
    radius: designTokens.radius,
    typography: designTokens.typography,
    density: designTokens.density,
    breakpoints: designTokens.breakpoints,
    devices: designTokens.devices,
    touchTarget: designTokens.touchTarget,
    contrast: designTokens.contrast,
  },
};

/**
 * 将 UiDefinition 中声明的 theme 名称归一化为受支持主题。
 * 'default' / 未知名称回退到 light，不抛错也不改变业务定义。
 */
export function resolveThemeName(theme?: string | null): ThemeName {
  if (theme === 'dark') {
    return 'dark';
  }
  return 'light';
}

export function getThemeTokens(theme?: string | ThemeName | null): ThemeTokens {
  return themes[resolveThemeName(theme)];
}

export function toKebabCase(value: string): string {
  return value.replace(/([a-z0-9])([A-Z])/g, '$1-$2').toLowerCase();
}

const CSS_VAR_PREFIX = '--f9';

function buildColorVariables(colors: ThemeColorTokens): Record<string, string> {
  const variables: Record<string, string> = {};
  for (const [name, value] of Object.entries(colors)) {
    variables[`${CSS_VAR_PREFIX}-color-${toKebabCase(name)}`] = value;
  }
  return variables;
}

function buildScalarVariables(prefix: string, values: Record<string, number | string>): Record<string, string> {
  const variables: Record<string, string> = {};
  for (const [name, value] of Object.entries(values)) {
    const cssValue = typeof value === 'number' && !prefix.endsWith('line-height') ? `${value}px` : String(value);
    variables[`${CSS_VAR_PREFIX}-${prefix}-${toKebabCase(name)}`] = cssValue;
  }
  return variables;
}

/**
 * 输出主题对应的 CSS 变量集合。仅影响 Presentation 样式，
 * 不修改 UI Definition、业务数据或 Operation 语义。
 */
export function themeToCssVariables(theme?: string | ThemeName | null): Record<string, string> {
  const tokens = getThemeTokens(theme);
  return {
    ...buildColorVariables(tokens.color),
    ...buildScalarVariables('space', tokens.spacing),
    ...buildScalarVariables('radius', tokens.radius),
    ...buildScalarVariables('font-size', {
      xs: tokens.typography.fontSizeXs,
      sm: tokens.typography.fontSizeSm,
      md: tokens.typography.fontSizeMd,
      lg: tokens.typography.fontSizeLg,
      xl: tokens.typography.fontSizeXl,
    }),
    '--f9-font-base': tokens.typography.fontFamilyBase,
    '--f9-font-mono': tokens.typography.fontFamilyMono,
    '--f9-line-height-base': String(tokens.typography.lineHeightBase),
    '--f9-font-weight-regular': String(tokens.typography.fontWeightRegular),
    '--f9-font-weight-medium': String(tokens.typography.fontWeightMedium),
    '--f9-font-weight-bold': String(tokens.typography.fontWeightBold),
    '--f9-touch-target-min': `${tokens.touchTarget.min}px`,
    '--f9-touch-target-compact': `${tokens.touchTarget.compact}px`,
    '--f9-contrast-normal-text': String(tokens.contrast.normalText),
    '--f9-contrast-large-text': String(tokens.contrast.largeText),
    '--f9-breakpoint-sm': `${tokens.breakpoints.sm}px`,
    '--f9-breakpoint-md': `${tokens.breakpoints.md}px`,
    '--f9-breakpoint-lg': `${tokens.breakpoints.lg}px`,
    '--f9-breakpoint-xl': `${tokens.breakpoints.xl}px`,
    '--f9-device-mobile-max': `${tokens.devices.mobileMax}px`,
    '--f9-device-tablet-min': `${tokens.devices.tabletMin}px`,
    '--f9-device-tablet-max': `${tokens.devices.tabletMax}px`,
    '--f9-device-desktop-min': `${tokens.devices.desktopMin}px`,
    ...Object.fromEntries(
      Object.entries(tokens.density).flatMap(([density, values]) => [
        [`--f9-density-${density}-control-height`, `${values.controlHeight}px`],
        [`--f9-density-${density}-row-gap`, `${values.rowGap}px`],
        [`--f9-density-${density}-padding-x`, `${values.paddingX}px`],
        [`--f9-density-${density}-padding-y`, `${values.paddingY}px`],
        [`--f9-density-${density}-min-touch-target`, `${values.minTouchTarget}px`],
      ]),
    ),
  };
}

export function themeToCssText(theme?: string | ThemeName | null): string {
  const name = resolveThemeName(theme);
  const variables = themeToCssVariables(name);
  const selector = name === 'dark' ? ":root[data-f9-theme='dark']" : ':root';
  const body = Object.entries(variables)
    .map(([key, value]) => `  ${key}: ${value};`)
    .join('\n');
  return `${selector} {\n${body}\n}`;
}

export interface ThemeTarget {
  style?: { setProperty?: (name: string, value: string) => void };
  setAttribute?: (name: string, value: string) => void;
  dataset?: Record<string, string | undefined>;
}

export interface AppliedTheme {
  theme: ThemeName;
  variables: Record<string, string>;
  cssText: string;
}

function resolveDefaultTarget(): ThemeTarget | null {
  if (typeof document === 'undefined') {
    return null;
  }
  return (document.documentElement as unknown as ThemeTarget) ?? null;
}

/**
 * 应用主题：生成 CSS 变量，并在提供/可解析到 DOM 目标时写入变量与 data-f9-theme。
 * 主题只影响 Presentation，不改变业务定义、数据绑定或 Operation 语义。
 */
export function applyTheme(theme?: string | ThemeName | null, target?: ThemeTarget | null): AppliedTheme {
  const name = resolveThemeName(theme);
  const variables = themeToCssVariables(name);
  const cssText = themeToCssText(name);
  const resolvedTarget = target === undefined ? resolveDefaultTarget() : target;
  if (resolvedTarget) {
    if (resolvedTarget.style && typeof resolvedTarget.style.setProperty === 'function') {
      for (const [key, value] of Object.entries(variables)) {
        resolvedTarget.style.setProperty(key, value);
      }
    }
    if (typeof resolvedTarget.setAttribute === 'function') {
      resolvedTarget.setAttribute('data-f9-theme', name);
    } else if (resolvedTarget.dataset) {
      resolvedTarget.dataset['f9Theme'] = name;
    }
  }
  return { theme: name, variables, cssText };
}
