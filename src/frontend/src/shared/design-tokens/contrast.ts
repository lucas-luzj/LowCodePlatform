import { designTokens } from './tokens';
import type { ThemeColorTokens, ThemeName } from './themes';
import { getThemeTokens, resolveThemeName } from './themes';

export interface RgbColor {
  r: number;
  g: number;
  b: number;
}

function clampChannel(value: number): number {
  return Math.min(255, Math.max(0, Math.round(value)));
}

/**
 * 解析常见颜色格式：#rgb、#rrggbb、rgb()/rgba()。
 * 无法解析时返回 null（调用方应跳过对比度判断，不抛错）。
 */
export function parseColor(input: string): RgbColor | null {
  const value = input.trim();
  const shortHex = /^#([0-9a-fA-F]{3})$/.exec(value);
  if (shortHex && shortHex[1]) {
    const [r, g, b] = shortHex[1].split('').map((char) => parseInt(`${char}${char}`, 16));
    if (r !== undefined && g !== undefined && b !== undefined) {
      return { r, g, b };
    }
  }
  const hex = /^#([0-9a-fA-F]{6})$/.exec(value);
  if (hex && hex[1]) {
    const r = parseInt(hex[1].slice(0, 2), 16);
    const g = parseInt(hex[1].slice(2, 4), 16);
    const b = parseInt(hex[1].slice(4, 6), 16);
    return { r, g, b };
  }
  const rgb = /^rgba?\(\s*(\d{1,3})\s*,\s*(\d{1,3})\s*,\s*(\d{1,3})/i.exec(value);
  if (rgb) {
    const r = Number(rgb[1]);
    const g = Number(rgb[2]);
    const b = Number(rgb[3]);
    if ([r, g, b].every((channel) => Number.isFinite(channel) && channel >= 0 && channel <= 255)) {
      return { r: clampChannel(r), g: clampChannel(g), b: clampChannel(b) };
    }
  }
  return null;
}

function channelLuminance(channel: number): number {
  const normalized = channel / 255;
  return normalized <= 0.03928 ? normalized / 12.92 : ((normalized + 0.055) / 1.055) ** 2.4;
}

export function relativeLuminance(color: string | RgbColor): number | null {
  const rgb = typeof color === 'string' ? parseColor(color) : color;
  if (!rgb) {
    return null;
  }
  return (
    0.2126 * channelLuminance(rgb.r) +
    0.7152 * channelLuminance(rgb.g) +
    0.0722 * channelLuminance(rgb.b)
  );
}

/**
 * WCAG 2.x 对比度：(L1 + 0.05) / (L2 + 0.05)，范围 1~21。
 */
export function contrastRatio(foreground: string, background: string): number | null {
  const fg = relativeLuminance(foreground);
  const bg = relativeLuminance(background);
  if (fg === null || bg === null) {
    return null;
  }
  const lighter = Math.max(fg, bg);
  const darker = Math.min(fg, bg);
  return (lighter + 0.05) / (darker + 0.05);
}

export function meetsContrast(
  foreground: string,
  background: string,
  threshold: number = designTokens.contrast.normalText,
): boolean {
  const ratio = contrastRatio(foreground, background);
  if (ratio === null) {
    return true;
  }
  return ratio >= threshold;
}

const CSS_VAR_PATTERN = /^var\(\s*(--f9-color-[a-z0-9-]+)(?:\s*,\s*[^)]+)?\)$/i;

/**
 * 将 token 名称（camelCase 或 --f9-color-* 变量）解析为颜色值。
 * 支持 'primary'、'textPrimary'、'--f9-color-text-primary'、'var(--f9-color-primary)' 与直接颜色值。
 */
export function resolveTokenColor(value: unknown, theme?: string | ThemeName | null): string | null {
  if (typeof value !== 'string') {
    return null;
  }
  const trimmed = value.trim();
  if (trimmed.length === 0) {
    return null;
  }
  const tokens = getThemeTokens(theme ?? resolveThemeName(undefined));
  const colors = tokens.color as unknown as Record<string, string>;
  if (parseColor(trimmed)) {
    return trimmed;
  }
  if (trimmed in colors) {
    return colors[trimmed] ?? null;
  }
  const varMatch = CSS_VAR_PATTERN.exec(trimmed);
  if (varMatch && varMatch[1]) {
    const varName = varMatch[1].replace(/^--f9-color-/, '');
    const camel = varName.replace(/-([a-z0-9])/g, (_match, char: string) => char.toUpperCase());
    if (camel in colors) {
      return colors[camel] ?? null;
    }
  }
  const directVarName = trimmed.replace(/^--f9-color-/, '');
  if (directVarName !== trimmed) {
    const camel = directVarName.replace(/-([a-z0-9])/g, (_match, char: string) => char.toUpperCase());
    if (camel in colors) {
      return colors[camel] ?? null;
    }
  }
  return null;
}

export interface ContrastCheckResult {
  foreground: string;
  background: string;
  ratio: number;
  threshold: number;
  passes: boolean;
}

export function checkContrast(
  foreground: unknown,
  background: unknown,
  options: { theme?: string | ThemeName | null; threshold?: number } = {},
): ContrastCheckResult | null {
  const fg = resolveTokenColor(foreground, options.theme);
  const bg = resolveTokenColor(background, options.theme);
  if (!fg || !bg) {
    return null;
  }
  const ratio = contrastRatio(fg, bg);
  if (ratio === null) {
    return null;
  }
  const threshold = options.threshold ?? designTokens.contrast.normalText;
  return {
    foreground: fg,
    background: bg,
    ratio,
    threshold,
    passes: ratio >= threshold,
  };
}

export function themeColorPairs(theme?: string | ThemeName | null): Array<{
  name: string;
  foreground: string;
  background: string;
  threshold: number;
}> {
  const colors: ThemeColorTokens = getThemeTokens(theme).color;
  return [
    { name: 'textPrimary/bgSurface', foreground: colors.textPrimary, background: colors.bgSurface, threshold: designTokens.contrast.normalText },
    { name: 'textSecondary/bgSurface', foreground: colors.textSecondary, background: colors.bgSurface, threshold: designTokens.contrast.normalText },
    { name: 'textInverse/primary', foreground: colors.textInverse, background: colors.primary, threshold: designTokens.contrast.normalText },
    { name: 'primary/bgSurface', foreground: colors.primary, background: colors.bgSurface, threshold: designTokens.contrast.uiComponent },
    { name: 'danger/bgSurface', foreground: colors.danger, background: colors.bgSurface, threshold: designTokens.contrast.normalText },
  ];
}
