export const designTokens = {
  color: {
    bgCanvas: '#f4f6fa',
    bgSurface: '#ffffff',
    bgMuted: '#eef2f7',
    borderSubtle: '#d7dde8',
    borderStrong: '#b6c0d0',
    textPrimary: '#1c2533',
    textSecondary: '#5a6678',
    textInverse: '#ffffff',
    primary: '#2563eb',
    primaryHover: '#1d4ed8',
    primarySoft: '#dbeafe',
    danger: '#dc2626',
    warning: '#d97706',
    success: '#16a34a',
    info: '#0284c7',
    focusRing: '#2563eb',
  },
  spacing: {
    none: 0,
    xs: 4,
    sm: 8,
    md: 12,
    lg: 16,
    xl: 24,
    xxl: 32,
  },
  radius: {
    sm: 4,
    md: 6,
    lg: 10,
  },
  typography: {
    fontFamilyBase: "'Segoe UI', 'PingFang SC', 'Microsoft YaHei', sans-serif",
    fontFamilyMono: "Consolas, 'Courier New', monospace",
    fontSizeXs: 11,
    fontSizeSm: 12,
    fontSizeMd: 14,
    fontSizeLg: 16,
    fontSizeXl: 20,
    lineHeightBase: 1.5,
    fontWeightRegular: 400,
    fontWeightMedium: 500,
    fontWeightBold: 600,
  },
  density: {
    compact: {
      controlHeight: 28,
      rowGap: 4,
      paddingX: 8,
      paddingY: 4,
      minTouchTarget: 44,
    },
    comfortable: {
      controlHeight: 34,
      rowGap: 8,
      paddingX: 12,
      paddingY: 8,
      minTouchTarget: 44,
    },
    spacious: {
      controlHeight: 40,
      rowGap: 12,
      paddingX: 16,
      paddingY: 12,
      minTouchTarget: 44,
    },
  },
  breakpoints: {
    sm: 480,
    md: 768,
    lg: 1024,
    xl: 1280,
  },
  devices: {
    mobileMax: 767,
    tabletMin: 768,
    tabletMax: 1023,
    desktopMin: 1024,
  },
  touchTarget: {
    min: 44,
    compact: 32,
  },
  contrast: {
    normalText: 4.5,
    largeText: 3,
    uiComponent: 3,
  },
} as const;

export type DesignTokens = typeof designTokens;
export type DensityName = keyof typeof designTokens.density;
export type BreakpointToken = keyof typeof designTokens.breakpoints;
export type ColorTokenName = keyof typeof designTokens.color;
